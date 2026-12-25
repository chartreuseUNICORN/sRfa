using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace sRvt.Addin;

/// <summary>
/// What a person asked for in <see cref="FolderCaptureDialog"/>. Like the rest of this file it is free of Revit and of
/// WinForms, so the headless tests compile it in.
/// </summary>
internal sealed class FolderCaptureRequest
{
    public string Source { get; set; } = "";
    public string Destination { get; set; } = "";
    public bool Families { get; set; } = true;
    public bool Projects { get; set; } = true;

    /// <summary>Why this cannot be carried out, or null.</summary>
    public string? Problem
    {
        get
        {
            if (Source.Trim().Length == 0) return "Choose the source directory.";
            if (!IsFullPath(Source.Trim())) return "The source must be a full path, such as C:\\Families.";
            if (!Directory.Exists(Source.Trim())) return "The source directory does not exist.";
            if (Destination.Trim().Length == 0) return "Choose the destination directory.";
            if (!IsFullPath(Destination.Trim())) return "The destination must be a full path, such as C:\\Captures.";
            if (File.Exists(Destination.Trim())) return "The destination is a file.";
            return Families || Projects ? null : "Tick at least one kind of file.";
        }
    }

    /// <summary>
    /// Whether the path says where it is by itself. "captures", "\captures" and "C:captures" depend on the current directory of Revit.
    /// </summary>
    private static bool IsFullPath(string path)
    {
        try
        {
            _ = Path.GetFullPath(path); // throws for what cannot be a path
            string root = Path.GetPathRoot(path) ?? "";
            return Path.DirectorySeparatorChar == '/' ? root == "/"
                : root.StartsWith(@"\\", StringComparison.Ordinal) || (root.Length == 3 && root[1] == ':');
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

/// <summary>One file to capture.</summary>
internal sealed class FolderCaptureFile
{
    public FolderCaptureFile(string path, string name, string target, bool isProject)
    {
        Path = path;
        Name = name;
        Target = target;
        IsProject = isProject;
    }

    public string Path { get; }

    /// <summary>The path from the source directory.</summary>
    public string Name { get; }

    /// <summary>Where the capture goes: the same place under the destination.</summary>
    public string Target { get; }

    public bool IsProject { get; }
}

/// <summary>The files a <see cref="FolderCaptureRequest"/> means, found before any is opened.</summary>
internal sealed class FolderCapturePlan
{
    /// <summary>The name Revit gives a backup: the file's own, a number of four digits and the extension.</summary>
    private static readonly Regex Backup = new(@"\.\d{4}\.(rfa|rvt)$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private FolderCapturePlan(string destination) => Destination = destination;

    public string Destination { get; }

    /// <summary>Sorted by name, folder by folder.</summary>
    public List<FolderCaptureFile> Files { get; } = new();

    /// <summary>How many backups of Revit were passed over.</summary>
    public int Backups { get; private set; }

    /// <summary>Folders whose contents could not be listed, each with the reason.</summary>
    public List<string> Unreadable { get; } = new();

    /// <summary>The files whose capture is there already.</summary>
    public List<FolderCaptureFile> Existing => Files.Where(f => File.Exists(f.Target)).ToList();

    public static FolderCapturePlan Find(FolderCaptureRequest request)
    {
        string source = Path.GetFullPath(request.Source.Trim());
        var plan = new FolderCapturePlan(Path.GetFullPath(request.Destination.Trim()));
        plan.Add(source, "", request);
        return plan;
    }

    /// <summary>
    /// Not <c>SearchOption.AllDirectories</c>, which gives up on the whole tree at the first folder that may not be read.
    /// </summary>
    private void Add(string folder, string relative, FolderCaptureRequest request)
    {
        string[] files, folders;
        try
        {
            files = Directory.GetFiles(folder);
            folders = Directory.GetDirectories(folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Unreadable.Add((relative.Length == 0 ? folder : relative) + ": " + ex.Message);
            return;
        }

        foreach (string path in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            string extension = Path.GetExtension(path);
            bool project = string.Equals(extension, ".rvt", StringComparison.OrdinalIgnoreCase);
            bool family = string.Equals(extension, ".rfa", StringComparison.OrdinalIgnoreCase);
            if (!(project && request.Projects) && !(family && request.Families)) continue;
            if (Backup.IsMatch(path))
            {
                Backups++;
                continue;
            }

            string target = Path.Combine(Destination, relative,
                Path.GetFileNameWithoutExtension(path) + (project ? ProjectFileName.Extension : FamilyExtension));
            Files.Add(new FolderCaptureFile(path, Path.Combine(relative, Path.GetFileName(path)), target, project));
        }

        foreach (string inner in folders.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            Add(inner, Path.Combine(relative, Path.GetFileName(inner)), request);
    }

    public const string FamilyExtension = ".family.json";
}

internal enum FolderCaptureOutcome
{
    Captured,
    Skipped,
    Failed
}

/// <summary>What became of one file.</summary>
internal sealed class FolderCaptureResult
{
    public FolderCaptureResult(FolderCaptureOutcome outcome, string? detail = null)
    {
        Outcome = outcome;
        Detail = detail;
    }

    public FolderCaptureOutcome Outcome { get; }

    /// <summary>The reason, or for a captured file what is worth knowing about it.</summary>
    public string? Detail { get; }
}

/// <summary>
/// Captures the files of a plan one at a time. The caller decides when to go on, so that a window can answer between
/// two files. A file that fails costs only itself.
/// </summary>
internal sealed class FolderCaptureRun
{
    /// <summary>The name of the full report, in the destination.</summary>
    public const string ReportName = "sRvt-folder-capture.txt";

    private const int Shown = 10;

    private readonly FolderCapturePlan _plan;
    private readonly bool _keepExisting;
    private readonly Func<FolderCaptureFile, FolderCaptureResult> _capture;
    private readonly string? _what;
    private readonly List<KeyValuePair<FolderCaptureFile, FolderCaptureResult>> _results = new();

    /// <param name="plan">What to capture.</param>
    /// <param name="keepExisting">Whether a file whose capture is there already is skipped. Otherwise that is replaced.</param>
    /// <param name="capture">Opens, captures and closes one file.</param>
    /// <param name="what">What was read of each file, for the report.</param>
    public FolderCaptureRun(FolderCapturePlan plan, bool keepExisting, Func<FolderCaptureFile, FolderCaptureResult> capture, string? what = null)
    {
        _what = what;
        _plan = plan;
        _keepExisting = keepExisting;
        _capture = capture;
    }

    public int Total => _plan.Files.Count;
    public int Done => _results.Count;

    /// <summary>The file that <see cref="Step"/> does next, or null after the last.</summary>
    public FolderCaptureFile? Next => Done < Total ? _plan.Files[Done] : null;

    /// <summary>Do <see cref="Next"/>. Does not throw for anything the capture throws.</summary>
    public void Step()
    {
        if (Next is not { } file) return;

        FolderCaptureResult result;
        if (_keepExisting && File.Exists(file.Target))
        {
            result = new FolderCaptureResult(FolderCaptureOutcome.Skipped, "its capture was there already");
        }
        else
        {
            try
            {
                result = _capture(file);
            }
            catch (Exception ex)
            {
                result = new FolderCaptureResult(FolderCaptureOutcome.Failed, ExceptionText.For(ex));
            }
        }

        _results.Add(new KeyValuePair<FolderCaptureFile, FolderCaptureResult>(file, result));
    }

    public string Instruction =>
        Done < Total ? $"Stopped after {Count(Done)} of {Count(Total)} files"
        : Of(FolderCaptureOutcome.Failed) > 0 ? "Finished, but some files failed"
        : "Finished";

    /// <summary>The full report, which <see cref="WriteReport"/> writes.</summary>
    public string FullReport => Report(int.MaxValue, firstLineOnly: false);

    /// <summary>A report short enough for a dialog.</summary>
    public string ShortReport => Report(Shown, firstLineOnly: true);

    /// <returns>Where the full report is, or why it could not be written, as a sentence.</returns>
    public string WriteReport()
    {
        string path = Path.Combine(_plan.Destination, ReportName);
        try
        {
            Directory.CreateDirectory(_plan.Destination);
            File.WriteAllText(path, FullReport, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
            return "The full report is in " + path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "The full report could not be written: " + ex.Message;
        }
    }

    private int Of(FolderCaptureOutcome outcome) => _results.Count(r => r.Value.Outcome == outcome);

    private string Report(int limit, bool firstLineOnly)
    {
        var report = new StringBuilder();
        report.Append("Captured ").Append(Count(Of(FolderCaptureOutcome.Captured))).Append(" of ").Append(Count(Total))
              .Append(" files to ").AppendLine(_plan.Destination);
        if (Of(FolderCaptureOutcome.Captured) > 0)
            report.AppendLine("Nothing was removed. The captures can hold client names, addresses and file paths.");
        if (_what is not null)
            report.AppendLine(_what);
        if (_plan.Backups > 0)
            report.Append("Left out ").Append(Count(_plan.Backups)).AppendLine(" backup file(s) of Revit, such as name.0001.rfa.");

        Section(report, "Failed", Lines(FolderCaptureOutcome.Failed, firstLineOnly), limit);
        Section(report, "Skipped", Lines(FolderCaptureOutcome.Skipped, firstLineOnly), limit);
        Section(report, "Not reached", _plan.Files.Skip(Done).Select(f => f.Name).ToList(), limit);
        Section(report, "Folders that could not be read", _plan.Unreadable, limit);
        if (firstLineOnly)
            Section(report, "Captured, with a note", Lines(FolderCaptureOutcome.Captured, true, notedOnly: true), limit);
        else
            Section(report, "Captured", Lines(FolderCaptureOutcome.Captured, false), limit);
        return report.ToString();
    }

    private List<string> Lines(FolderCaptureOutcome outcome, bool firstLineOnly, bool notedOnly = false) => _results
        .Where(r => r.Value.Outcome == outcome && !(notedOnly && r.Value.Detail is null))
        .Select(r => r.Value.Detail is not { } detail ? r.Key.Name
            : r.Key.Name + ": " + (firstLineOnly ? FirstLine(detail) : detail.Trim().Replace("\r\n", "\n").Replace("\n", Environment.NewLine + "      ")))
        .ToList();

    private static string FirstLine(string text) => text.Trim().Split('\r', '\n')[0];

    private static void Section(StringBuilder report, string title, List<string> lines, int limit)
    {
        if (lines.Count == 0) return;

        report.AppendLine().Append(title).Append(" (").Append(Count(lines.Count)).AppendLine("):");
        foreach (string line in lines.Take(limit))
            report.Append("  ").AppendLine(line);
        if (lines.Count > limit)
            report.Append("  and ").Append(Count(lines.Count - limit)).AppendLine(" more");
    }

    private static string Count(int value) => value.ToString(CultureInfo.InvariantCulture);
}
