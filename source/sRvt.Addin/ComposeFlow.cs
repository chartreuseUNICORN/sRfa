using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using sRvt.Compose;

namespace sRvt.Addin;

/// <summary>What the person chose to create.</summary>
internal sealed class ComposeChoices
{
    public ComposeChoices(IReadOnlyCollection<string> keys, bool createDependencies)
    {
        Keys = keys;
        CreateDependencies = createDependencies;
    }

    public IReadOnlyCollection<string> Keys { get; }

    /// <summary>As <see cref="ComposeRequest.CreateDependencies"/>.</summary>
    public bool CreateDependencies { get; }
}

/// <summary>
/// The project half of Create From Serialized, in order: choose a file, read it, choose elements, create, report.
/// <see cref="ComposeRunner"/> supplies Revit and the dialogs, and the headless tests supply their own.
/// </summary>
internal sealed class ComposeFlow
{
    /// <summary>A dialog cannot scroll, so a long report has to end.</summary>
    internal const int LongestReport = 25;

    private readonly Func<string?> _askFile;
    private readonly Func<string, DocumentCapture> _read;
    private readonly Func<ComposeCatalog, ComposeChoices?> _choose;
    private readonly Func<ComposeRequest, ComposeResult> _compose;
    private readonly Action<string, string> _show;

    /// <param name="askFile">Null when the person cancelled.</param>
    /// <param name="read">As <see cref="ComposeSource.Read"/>.</param>
    /// <param name="choose">Null when the person cancelled.</param>
    /// <param name="compose">Creates in the open document.</param>
    /// <param name="show">Shows an instruction and a text.</param>
    public ComposeFlow(Func<string?> askFile, Func<string, DocumentCapture> read, Func<ComposeCatalog, ComposeChoices?> choose,
        Func<ComposeRequest, ComposeResult> compose, Action<string, string> show)
    {
        _askFile = askFile;
        _read = read;
        _choose = choose;
        _compose = compose;
        _show = show;
    }

    /// <summary>Throws only what the dialogs throw.</summary>
    public void Run()
    {
        if (_askFile() is not { } path) return; // cancelled

        ComposeCatalog catalog;
        try
        {
            catalog = new ComposeCatalog(_read(path));
        }
        catch (Exception ex)
        {
            _show("Could not read the file", "The file could not be read as a project capture.\n\n" + ExceptionText.For(ex));
            return;
        }

        if (catalog.Count == 0)
        {
            _show("Nothing to create",
                $"The capture has {Count(catalog.CountOthers(""))} elements, but none of a kind that sRvt can create yet.");
            return;
        }

        if (_choose(catalog) is not { } choices || choices.Keys.Count == 0) return; // cancelled

        ComposeResult result;
        try
        {
            result = _compose(new ComposeRequest(catalog.Source, choices.Keys) { CreateDependencies = choices.CreateDependencies });
        }
        catch (Exception ex)
        {
            _show("Creating failed", "Revit stopped the work. Check the Undo list to see whether anything was left behind.\n\n" + ExceptionText.For(ex));
            return;
        }

        _show(Headline(result), Report(result));
    }

    internal static string Headline(ComposeResult result)
    {
        if (result.RolledBack) return "Nothing was changed";

        int created = result.Entries.Count(e => e.Outcome is ComposeOutcome.Created or ComposeOutcome.CreatedWithDifferences);
        int failed = result.Entries.Count(e => e.Outcome == ComposeOutcome.NotCreated);
        return created == 0 && failed == 0 ? "Nothing to create: the document has them all"
            : $"{Count(created)} created" + (failed > 0 ? $", {Count(failed)} not created" : "");
    }

    /// <summary>What needs a look comes first.</summary>
    internal static string Report(ComposeResult result)
    {
        var report = new StringBuilder();
        var shown = 0;
        foreach (var (outcome, title) in new[]
                 {
                     (ComposeOutcome.NotCreated, "Not created"),
                     (ComposeOutcome.CreatedWithDifferences, "Created, but not the same as in the capture"),
                     (ComposeOutcome.Created, "Created"),
                     (ComposeOutcome.Updated, "Updated"),
                     (ComposeOutcome.Reused, "Already in the document and left alone")
                 })
        {
            var entries = result.Entries.Where(e => e.Outcome == outcome).ToList();
            if (entries.Count == 0) continue;

            report.Append(title).Append(" (").Append(Count(entries.Count)).AppendLine("):");
            var listed = entries.Take(Math.Max(0, LongestReport - shown)).ToList();
            foreach (ComposeEntry entry in listed)
                Append(report, entry);
            shown += listed.Count;
            if (listed.Count < entries.Count)
                report.Append("  … and ").Append(Count(entries.Count - listed.Count)).AppendLine(" more");
            report.AppendLine();
        }

        return report.ToString().TrimEnd();
    }

    private static void Append(StringBuilder report, ComposeEntry entry)
    {
        report.Append("  ").Append(ComposeCatalog.ShortClass(entry.Class)).Append(" '").Append(entry.Name ?? entry.SourceKey).Append('\'');
        if (!entry.Chosen) report.Append(", needed by another");
        report.AppendLine();
        if (entry.Reason is { } reason)
            report.Append("      ").AppendLine(reason);
        if (entry.Differences.Count > 0)
            report.Append("      different: ").AppendLine(Some(entry.Differences.Select(d => d.Path)));
        if (entry.UnmetReferences.Count > 0)
            report.Append("      refers to what the document lacks: ").AppendLine(Some(entry.UnmetReferences.Select(u => u.Path)));
        foreach (string warning in entry.Warnings.Take(2))
            report.Append("      Revit: ").AppendLine(warning);
    }

    private static string Some(IEnumerable<string> paths)
    {
        const int Most = 4;
        var all = paths.Distinct(StringComparer.Ordinal).ToList();
        return string.Join(", ", all.Take(Most)) + (all.Count > Most ? $" and {Count(all.Count - Most)} more" : "");
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}
