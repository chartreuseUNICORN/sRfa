using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;

// System.Windows.Forms.View collides with Autodesk.Revit.DB.View (UseWindowsForms); see ApiSurfaceProbe.
using View = Autodesk.Revit.DB.View;

namespace sRvt.Addin.Dev;

/// <summary>
/// Spike 0.4 of docs\PROJECT-CAPTURE-PLAN.md (geometry Layer 3): is
/// <c>Document.Export(folder, name, viewIds, SATExportOptions)</c> allowed inside a transaction
/// that is then rolled back, and is the SAT body byte-stable across sessions once the header
/// timestamp is normalised? Each run appends one block to <c>%LOCALAPPDATA%\sRvt\sat-spike.txt</c>;
/// the SAT files stay under <c>%LOCALAPPDATA%\sRvt\sat-spike\&lt;timestamp&gt;\</c> for diffing.
/// </summary>
/// <remarks>
/// <para>
/// Attempt A opens a transaction, creates a temporary isometric 3D view (in a project, every other
/// hideable element is hidden so only one <see cref="FamilyInstance"/> remains), exports, and
/// <b>always rolls back</b>. If view creation fails, the export inside the transaction still runs
/// against an existing 3D view, so the in-transaction question is answered either way.
/// </para>
/// <para>
/// Attempt B runs only if A threw, returned false, or wrote nothing: export outside any
/// transaction through an existing, printable, non-template 3D view. No model change at all, but
/// in a project it exports whatever that view shows rather than one isolated type.
/// </para>
/// <para>
/// Attempt A opens a transaction, so under the rvtharness this needs the gate open (exit 8
/// otherwise). Development-only, never on the ribbon, headless.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class SatExportSpike : ExternalCommand
{
    public static string LogPath => Path.Combine(DefaultDirectory, "sat-spike.txt");

    private static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sRvt");

    // ACIS writes a C ctime()-style stamp, e.g. "Tue Dec 17 10:04:12 2026". Assumed, not yet
    // observed: the header lines are recorded verbatim so the first run confirms or corrects this.
    private static readonly Regex Timestamp = new(
        @"(Mon|Tue|Wed|Thu|Fri|Sat|Sun) (Jan|Feb|Mar|Apr|May|Jun|Jul|Aug|Sep|Oct|Nov|Dec) +\d{1,2} \d{2}:\d{2}:\d{2} \d{4}",
        RegexOptions.CultureInvariant);

    private const int HeaderLines = 3;

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;
        if (doc is null)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = "No active document.";
            return;
        }

        string stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        string folder = Path.Combine(DefaultDirectory, "sat-spike", stamp);
        Directory.CreateDirectory(folder);

        var log = new StringBuilder();
        log.AppendLine("=== SAT EXPORT SPIKE " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + " ===");
        log.AppendLine("title         : " + doc.Title);
        log.AppendLine("path          : " + doc.PathName);
        log.AppendLine("family doc    : " + doc.IsFamilyDocument);
        log.AppendLine("revit         : " + doc.Application.VersionNumber);
        log.AppendLine("folder        : " + folder);
        log.AppendLine("doc modifiable: " + doc.IsModifiable + "  (true would mean a transaction is already open)");

        string summary;
        try
        {
            string inTx = AttemptInsideTransaction(doc, Path.Combine(folder, "A-inTx"), log);
            string outsideTx = "not needed";
            if (inTx != "ok")
            {
                outsideTx = AttemptOutsideTransaction(doc, Path.Combine(folder, "B-outsideTx"), log);
            }

            List<string> hashes = AnalyseExports(folder, log);
            summary = $"sat-spike: inTx={inTx} outsideTx={outsideTx} files={hashes.Count} " +
                      $"normalized={string.Join(",", hashes)} -> {LogPath}";
        }
        catch (Exception ex)
        {
            log.AppendLine("SPIKE ABORTED: " + ex.GetType().FullName + ": " + ex.Message);
            log.AppendLine(ex.StackTrace);
            summary = "sat-spike ABORTED: " + ex.GetType().Name + ": " + ex.Message;
            Result = Autodesk.Revit.UI.Result.Failed;
        }

        log.AppendLine("summary       : " + summary);
        log.AppendLine();
        File.AppendAllText(LogPath, log.ToString());
        ErrorMessage = summary.Length > 1000 ? summary.Substring(0, 1000) : summary;
    }

    // ---------------------------------------------------------------- attempt A

    private static string AttemptInsideTransaction(Document doc, string folder, StringBuilder log)
    {
        Directory.CreateDirectory(folder);
        log.AppendLine("--- attempt A: export inside a transaction, then RollBack ---");

        string result;
        using var transaction = new Transaction(doc, "sRvt SAT spike (always rolled back)");
        try
        {
            TransactionStatus started = transaction.Start();
            log.AppendLine("  transaction.Start : " + started);
            if (started != TransactionStatus.Started)
            {
                return "tx-not-started:" + started;
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("  transaction.Start THREW " + Describe(ex));
            return "tx-start-threw:" + ex.GetType().Name;
        }

        try
        {
            View3D? view = null;
            try
            {
                view = CreateIsolatedView(doc, log);
            }
            catch (Exception ex)
            {
                log.AppendLine("  create view THREW " + Describe(ex) + " - falling back to an existing 3D view");
            }

            view ??= FindExisting3DView(doc);
            if (view is null)
            {
                log.AppendLine("  no 3D view available to export");
                return "no-view";
            }

            log.AppendLine("  export view       : " + view.Id + " '" + view.Name + "'");
            try
            {
                bool exported = doc.Export(folder, "inTx", new List<ElementId> { view.Id }, new SATExportOptions());
                int files = Directory.GetFiles(folder, "*.sat").Length;
                log.AppendLine("  Export returned   : " + exported + "  files=" + files);
                result = exported && files > 0 ? "ok" : $"returned-{exported}-files-{files}";
            }
            catch (Exception ex)
            {
                log.AppendLine("  Export THREW      : " + Describe(ex));
                result = "threw:" + ex.GetType().Name;
            }
        }
        finally
        {
            try
            {
                TransactionStatus rolled = transaction.RollBack();
                log.AppendLine("  RollBack          : " + rolled);
            }
            catch (Exception ex)
            {
                log.AppendLine("  RollBack THREW    : " + Describe(ex));
            }
        }

        return result;
    }

    /// <summary>
    /// A fresh isometric 3D view. In a project, every other hideable element is hidden so the view
    /// shows one family instance (plus its nested sub-components); in a family document the view
    /// is left showing the whole family.
    /// </summary>
    private static View3D CreateIsolatedView(Document doc, StringBuilder log)
    {
        ViewFamilyType? type = new FilteredElementCollector(doc)
            .OfClass(typeof(ViewFamilyType))
            .Cast<ViewFamilyType>()
            .FirstOrDefault(t => t.ViewFamily == ViewFamily.ThreeDimensional);

        if (type is null)
        {
            throw new InvalidOperationException("No 3D ViewFamilyType in the document.");
        }

        View3D view = View3D.CreateIsometric(doc, type.Id);
        log.AppendLine("  created view      : " + view.Id + " (type '" + type.Name + "')");

        if (doc.IsFamilyDocument)
        {
            return view;
        }

        FamilyInstance? instance = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilyInstance))
            .Cast<FamilyInstance>()
            .FirstOrDefault(i => i.SuperComponent is null && i.Symbol is not null);

        if (instance is null)
        {
            log.AppendLine("  no FamilyInstance in project; exporting the unisolated view");
            return view;
        }

        log.AppendLine("  isolating         : instance " + instance.Id + " of '" + instance.Symbol.FamilyName +
                       " : " + instance.Symbol.Name + "'");

        doc.Regenerate();
        var keep = new HashSet<ElementId>(instance.GetSubComponentIds()) { instance.Id };
        List<ElementId> hide = new FilteredElementCollector(doc, view.Id)
            .WhereElementIsNotElementType()
            .Where(e => !keep.Contains(e.Id) && e.CanBeHidden(view))
            .Select(e => e.Id)
            .ToList();

        try
        {
            if (hide.Count > 0)
            {
                view.HideElements(hide);
            }

            log.AppendLine("  hidden elements   : " + hide.Count);
        }
        catch (Exception ex)
        {
            log.AppendLine("  HideElements THREW " + Describe(ex) + " - export will not be isolated");
        }

        return view;
    }

    // ---------------------------------------------------------------- attempt B

    private static string AttemptOutsideTransaction(Document doc, string folder, StringBuilder log)
    {
        Directory.CreateDirectory(folder);
        log.AppendLine("--- attempt B: export outside any transaction, existing 3D view ---");

        View3D? view = FindExisting3DView(doc);
        if (view is null)
        {
            log.AppendLine("  no existing printable 3D view");
            return "no-view";
        }

        log.AppendLine("  export view       : " + view.Id + " '" + view.Name + "' (not isolated)");
        try
        {
            bool exported = doc.Export(folder, "outsideTx", new List<ElementId> { view.Id }, new SATExportOptions());
            int files = Directory.GetFiles(folder, "*.sat").Length;
            log.AppendLine("  Export returned   : " + exported + "  files=" + files);
            return exported && files > 0 ? "ok" : $"returned-{exported}-files-{files}";
        }
        catch (Exception ex)
        {
            log.AppendLine("  Export THREW      : " + Describe(ex));
            return "threw:" + ex.GetType().Name;
        }
    }

    private static View3D? FindExisting3DView(Document doc) =>
        new FilteredElementCollector(doc)
            .OfClass(typeof(View3D))
            .Cast<View3D>()
            .Where(v => !v.IsTemplate && v.CanBePrinted)
            .OrderBy(v => v.IsPerspective)
            .ThenBy(v => v.Name, StringComparer.Ordinal)
            .FirstOrDefault();

    // ---------------------------------------------------------------- hashing

    /// <summary>
    /// Three hashes per file: raw bytes; text with any ctime-style timestamp in the first
    /// <see cref="HeaderLines"/> + 2 lines replaced; and the body alone (header lines dropped, line
    /// endings normalised). The second is the plan's test; the third survives a header that turns
    /// out to carry something other than a ctime stamp.
    /// </summary>
    private static List<string> AnalyseExports(string folder, StringBuilder log)
    {
        log.AppendLine("--- exported files ---");
        var normalizedHashes = new List<string>();

        foreach (string path in Directory.GetFiles(folder, "*.sat", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            byte[] bytes = File.ReadAllBytes(path);
            log.AppendLine("  file          : " + path.Substring(folder.Length).TrimStart('\\', '/'));
            log.AppendLine("  bytes         : " + bytes.Length);
            log.AppendLine("  sha256 raw    : " + Sha256(bytes));

            if (Array.IndexOf(bytes, (byte)0) >= 0)
            {
                log.AppendLine("  BINARY SAT (contains NUL); only the raw hash applies");
                normalizedHashes.Add("binary");
                continue;
            }

            string[] lines = Encoding.UTF8.GetString(bytes).Split('\n').Select(l => l.TrimEnd('\r')).ToArray();
            int scan = Math.Min(lines.Length, HeaderLines + 2);
            for (int i = 0; i < scan; i++)
            {
                bool stamped = Timestamp.IsMatch(lines[i]);
                log.AppendLine($"  header[{i}]{(stamped ? "*" : " ")}    : {lines[i]}");
            }

            var normalized = (string[])lines.Clone();
            int stampedLines = 0;
            for (int i = 0; i < scan; i++)
            {
                if (Timestamp.IsMatch(normalized[i]))
                {
                    normalized[i] = Timestamp.Replace(normalized[i], "<TIMESTAMP>");
                    stampedLines++;
                }
            }

            string normalizedHash = Sha256(Encoding.UTF8.GetBytes(string.Join("\n", normalized)));
            string bodyHash = Sha256(Encoding.UTF8.GetBytes(string.Join("\n", lines.Skip(HeaderLines))));
            log.AppendLine("  stamped lines : " + stampedLines + (stampedLines == 0 ? "  (NO ctime stamp found - inspect header above)" : "  (marked * above)"));
            log.AppendLine("  sha256 norm   : " + normalizedHash);
            log.AppendLine("  sha256 body   : " + bodyHash + "  (lines " + HeaderLines + "+)");
            normalizedHashes.Add(normalizedHash.Substring(0, 12));
        }

        if (normalizedHashes.Count == 0)
        {
            log.AppendLine("  (no .sat files written)");
        }

        return normalizedHashes;
    }

    private static string Describe(Exception ex) => ex.GetType().FullName + ": " + ex.Message;

    private static string Sha256(byte[] bytes)
    {
        using var sha = SHA256.Create();
        return string.Concat(sha.ComputeHash(bytes).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }
}
