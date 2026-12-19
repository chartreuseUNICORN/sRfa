using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using sRvt.Serialization;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Events;
using Nice3point.Revit.Toolkit.External;

namespace sRvt.Addin.Dev;

/// <summary>
/// Census of an entire family library rather than of one open document. Walks every <c>.rfa</c>
/// under a root, opens each in memory, measures which facets it contains, and appends one JSON
/// object per family to <c>%LOCALAPPDATA%\sRvt\library-census.jsonl</c>.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="InspectDocumentCommand"/> answers "what is in <i>this</i> family". That is the right
/// instrument for depth and the wrong one for breadth: the golden family contains zero
/// <c>Blend</c>, <c>Revolution</c>, <c>Sweep</c>, <c>SweptBlend</c> and <c>Form</c>, so every claim
/// about those facets has been argument rather than measurement. A library sweep converts them into
/// measurements, and — more valuable — reports the <i>distribution</i>: how many families use a
/// facet at all, which is what decides the order of the capture work.
/// </para>
/// <para>
/// <b>Opens documents invisibly.</b> <c>OpenDocumentFile(String)</c> is documented as opening "into
/// memory but not visible to the user in any way", so no view is created and the user's own open
/// documents are untouched. Any path already open is skipped outright rather than opened and closed,
/// because closing it would shut a document the user is working in.
/// </para>
/// <para>
/// <b>Resumable and budgeted.</b> Three thousand families is an hour or more of wall clock, during
/// which Revit's UI is blocked. So the run stops on a time budget, and every completed family is
/// flushed to disk immediately; re-running continues from where it stopped. A crash on family 2,000
/// therefore costs one family, not the whole sweep. That property matters more than speed here —
/// the alternative is a long unattended job whose only failure mode is losing everything.
/// </para>
/// <para>
/// <b>Dialogs are suppressed</b> for the duration. One modal prompt on one malformed family would
/// otherwise stall an unattended sweep indefinitely, and there is no operator present to dismiss it.
/// The subscription is removed in a <c>finally</c>, so a throw cannot leave Revit silently
/// answering the user's own dialogs afterwards.
/// </para>
/// <para>
/// Development-only, never on the ribbon. It writes no transaction and mutates no document.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class LibraryCensusCommand : ExternalCommand
{
    private const string DefaultRoot = @"C:\ProgramData\Autodesk\RVT 2024\Libraries\English";

    /// <summary>
    /// Wall-clock seconds before the sweep stops and asks to be re-run. Deliberately under the
    /// harness shim's own 600s ceiling: at exactly 600 the command returns just after the client has
    /// stopped listening, so a completed chunk is reported as a timeout. The margin is what makes the
    /// exit code mean what it says.
    /// </summary>
    private const int DefaultBudgetSeconds = 480;

    public static string JsonlPath => Path.Combine(DefaultDirectory, "library-census.jsonl");

    public static string LogPath => Path.Combine(DefaultDirectory, "library-census.log");

    private static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sRvt");

    public override void Execute()
    {
        string root = Environment.GetEnvironmentVariable("SRVT_LIBRARY_ROOT") ?? DefaultRoot;
        int budgetSeconds = ReadInt("SRVT_CENSUS_BUDGET_SECONDS", DefaultBudgetSeconds);

        var log = new StringBuilder();
        log.AppendLine("root    : " + root);
        log.AppendLine("budget  : " + budgetSeconds.ToString(CultureInfo.InvariantCulture) + "s");
        log.AppendLine("started : " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));

        if (!Directory.Exists(root))
        {
            log.AppendLine("ABORTED : root does not exist");
            WriteLog(log);
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = "Library root does not exist: " + root;
            return;
        }

        Directory.CreateDirectory(DefaultDirectory);

        List<string> all = Directory
            .GetFiles(root, "*.rfa", SearchOption.AllDirectories)
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();

        HashSet<string> done = LoadCompleted();
        HashSet<string> openAlready = OpenDocumentPaths();

        List<string> pending = all
            .Where(p => !done.Contains(p) && !openAlready.Contains(p))
            .ToList();

        log.AppendLine("found   : " + all.Count.ToString(CultureInfo.InvariantCulture));
        log.AppendLine("done    : " + done.Count.ToString(CultureInfo.InvariantCulture));
        log.AppendLine("skipped : " + all.Count(openAlready.Contains).ToString(CultureInfo.InvariantCulture)
                       + " (already open in this session)");
        log.AppendLine("pending : " + pending.Count.ToString(CultureInfo.InvariantCulture));
        log.AppendLine();

        // One modal prompt on one bad family stalls the whole sweep, and nobody is watching.
        EventHandler<DialogBoxShowingEventArgs> suppress = (_, e) => e.OverrideResult(1);
        Application.DialogBoxShowing += suppress;

        var clock = Stopwatch.StartNew();
        int processed = 0, failed = 0;

        try
        {
            using var writer = new StreamWriter(
                new FileStream(JsonlPath, FileMode.Append, FileAccess.Write, FileShare.Read),
                new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

            foreach (string path in pending)
            {
                if (clock.Elapsed.TotalSeconds > budgetSeconds)
                {
                    log.AppendLine("BUDGET EXHAUSTED - re-run to continue.");
                    break;
                }

                Dictionary<string, object?> record = Measure(path, root, out bool ok);
                if (!ok) failed++;

                writer.WriteLine(Encoding.UTF8.GetString(CanonicalJson.Compact(Encoding.UTF8.GetBytes(CanonicalJson.Serialize(record)))));
                writer.Flush();
                processed++;

                // Heartbeat, so progress is observable from outside a blocked Revit UI.
                if (processed % 25 == 0)
                    Heartbeat(processed, pending.Count, failed, clock);
            }
        }
        catch (Exception ex)
        {
            log.AppendLine("SWEEP ABORTED: " + ex.GetType().Name + ": " + ex.Message);
            log.AppendLine(ex.StackTrace);
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = ex.Message;
        }
        finally
        {
            Application.DialogBoxShowing -= suppress;
        }

        log.AppendLine("processed: " + processed.ToString(CultureInfo.InvariantCulture));
        log.AppendLine("failed   : " + failed.ToString(CultureInfo.InvariantCulture));
        log.AppendLine("remaining: " + (pending.Count - processed).ToString(CultureInfo.InvariantCulture));
        log.AppendLine("elapsed  : " + clock.Elapsed.TotalSeconds.ToString("F1", CultureInfo.InvariantCulture) + "s");
        log.AppendLine("finished : " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        WriteLog(log);
    }

    /// <summary>
    /// Opens one family, measures it, and closes it. Every failure is recorded as a row rather than
    /// thrown: a family that will not open is itself a finding, and losing the sweep to it would be
    /// the worse outcome.
    /// </summary>
    private Dictionary<string, object?> Measure(string path, string root, out bool ok)
    {
        var record = new Dictionary<string, object?>
        {
            ["path"] = path,
            ["rel"] = path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                ? path.Substring(root.Length).TrimStart('\\')
                : path,
            ["bytes"] = SafeLength(path),
        };

        Document? doc = null;
        ok = false;

        try
        {
            doc = Application.Application.OpenDocumentFile(path);

            if (!doc.IsFamilyDocument)
            {
                record["error"] = "not a family document";
                return record;
            }

            Describe(doc, record);
            ok = true;
        }
        catch (Exception ex)
        {
            record["error"] = ex.GetType().Name + ": " + ex.Message;
        }
        finally
        {
            try
            {
                doc?.Close(false);
            }
            catch (Exception ex)
            {
                record["closeError"] = ex.GetType().Name + ": " + ex.Message;
            }
        }

        return record;
    }

    private static void Describe(Document doc, Dictionary<string, object?> record)
    {
        record["category"] = Safe(() => doc.OwnerFamily?.FamilyCategory?.Name);
        record["placementType"] = Safe(() => doc.OwnerFamily.FamilyPlacementType.ToString());
        record["isInPlace"] = SafeBool(() => doc.OwnerFamily.IsInPlace);

        DescribeFamilyManager(doc, record);
        DescribeSizeTables(doc, record);
        DescribeSubcategories(doc, record);
        DescribeElements(doc, record);
    }

    private static void DescribeFamilyManager(Document doc, Dictionary<string, object?> record)
    {
        try
        {
            FamilyManager manager = doc.FamilyManager;
            List<FamilyParameter> parameters = manager.GetParameters().Cast<FamilyParameter>().ToList();

            record["parameters"] = parameters.Count;
            record["types"] = Safe(() => manager.Types.Size.ToString(CultureInfo.InvariantCulture));
            record["shared"] = parameters.Count(p => SafeBool(() => p.IsShared) == true);
            record["instance"] = parameters.Count(p => SafeBool(() => p.IsInstance) == true);

            // Written as null by the current reader on the grounds that it is release-dependent.
            // Counting it across three thousand families settles whether that caution costs anything.
            record["reporting"] = parameters.Count(p => SafeBool(() => p.IsReporting) == true);

            List<string> formulas = parameters
                .Select(p => Safe(() => p.Formula))
                .Where(f => !string.IsNullOrEmpty(f))
                .Select(f => f!)
                .ToList();

            record["formulas"] = formulas.Count;

            // The facet with the sharpest failure mode: the formula text round-trips perfectly while
            // the table it reads does not, so the rebuilt family is silently the wrong size.
            record["sizeLookupFormulas"] = formulas
                .Count(f => f.IndexOf("size_lookup", StringComparison.OrdinalIgnoreCase) >= 0);

            record["associations"] = parameters
                .Count(p => SafeInt(() => p.AssociatedParameters?.Size ?? 0) > 0);
        }
        catch (Exception ex)
        {
            record["familyManagerError"] = ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static void DescribeSizeTables(Document doc, Dictionary<string, object?> record)
    {
        try
        {
            FamilySizeTableManager manager =
                FamilySizeTableManager.GetFamilySizeTableManager(doc, doc.OwnerFamily.Id);

            if (manager is null)
            {
                record["sizeTables"] = 0;
                return;
            }

            List<string> names = manager.GetAllSizeTableNames().ToList();
            record["sizeTables"] = names.Count;

            var shapes = new List<string>();
            foreach (string name in names.OrderBy(n => n, StringComparer.Ordinal))
            {
                shapes.Add(Safe(() =>
                {
                    FamilySizeTable table = manager.GetSizeTable(name);
                    return name + ":" + table.NumberOfRows.ToString(CultureInfo.InvariantCulture)
                           + "x" + table.NumberOfColumns.ToString(CultureInfo.InvariantCulture);
                }) ?? name);
            }

            record["sizeTableShapes"] = shapes;
        }
        catch (Exception ex)
        {
            record["sizeTableError"] = ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static void DescribeSubcategories(Document doc, Dictionary<string, object?> record)
    {
        try
        {
            Category? parent = doc.OwnerFamily?.FamilyCategory;
            if (parent is null)
            {
                record["subcategories"] = 0;
                return;
            }

            var names = new List<string>();
            foreach (Category child in parent.SubCategories)
                names.Add(Safe(() => child.Name) ?? "(null)");

            record["subcategories"] = names.Count;

            // Built-in subcategories are angle-bracketed (<Hidden Lines>, <Overhead>); anything else
            // is author-created, and it is only the author-created ones that carry design intent.
            record["authoredSubcategories"] = names
                .Where(n => !n.StartsWith("<", StringComparison.Ordinal))
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();
        }
        catch (Exception ex)
        {
            record["subcategoryError"] = ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>
    /// The payload: a histogram of every element's runtime class name. Recorded in full rather than
    /// filtered to the classes currently of interest, because the sweep is expensive and questions
    /// not yet asked should not require running it again.
    /// </summary>
    private static void DescribeElements(Document doc, Dictionary<string, object?> record)
    {
        try
        {
            var everything = new LogicalOrFilter(
                new ElementIsElementTypeFilter(false),
                new ElementIsElementTypeFilter(true));

            List<Element> elements = new FilteredElementCollector(doc)
                .WherePasses(everything)
                .ToElements()
                .ToList();

            record["elements"] = elements.Count;

            record["classes"] = elements
                .GroupBy(e => e.GetType().Name, StringComparer.Ordinal)
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

            DescribeForms(elements, record);
        }
        catch (Exception ex)
        {
            record["elementError"] = ex.GetType().Name + ": " + ex.Message;
        }
    }

    private static void DescribeForms(List<Element> elements, Dictionary<string, object?> record)
    {
        try
        {
            List<GenericForm> forms = elements.OfType<GenericForm>().ToList();
            if (forms.Count == 0) return;

            record["formsVoid"] = forms.Count(f => SafeBool(() => f.IsSolid) == false);
            record["formsHidden"] = forms.Count(f => SafeBool(() => f.Visible) == false);
            record["formsWithSubcategory"] = forms.Count(f => Safe(() => f.Subcategory?.Name) is not null);

            // A form whose seven visibility flags are not all set is one an author has deliberately
            // tuned - the clearest available signal that per-element visibility is worth capturing.
            record["formsTunedVisibility"] = forms.Count(f => SafeBool(() =>
            {
                FamilyElementVisibility v = f.GetVisibility();
                return !(v.IsShownInCoarse && v.IsShownInMedium && v.IsShownInFine
                         && v.IsShownInPlanRCPCut && v.IsShownInTopBottom
                         && v.IsShownInFrontBack && v.IsShownInLeftRight);
            }) == true);
        }
        catch (Exception ex)
        {
            record["formError"] = ex.GetType().Name + ": " + ex.Message;
        }
    }

    /// <summary>Paths open in this session. Opening one again would hand back the user's own
    /// document, and closing it would shut a window they are working in.</summary>
    private HashSet<string> OpenDocumentPaths()
    {
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            foreach (Document open in Application.Application.Documents)
            {
                string? path = Safe(() => open.PathName);
                if (!string.IsNullOrEmpty(path)) paths.Add(path!);
            }
        }
        catch
        {
            // An unreadable document set is not worth losing the sweep over; the worst case is that
            // an open family is skipped by the "already recorded" check instead.
        }

        return paths;
    }

    /// <summary>The one property of a recorded row that a re-run needs.</summary>
    private sealed class CompletedRow
    {
        public string? Path { get; set; }
    }

    /// <summary>Paths already recorded, so a re-run resumes rather than repeats.</summary>
    private static HashSet<string> LoadCompleted()
    {
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(JsonlPath)) return done;

        foreach (string line in File.ReadAllLines(JsonlPath))
        {
            if (line.Length == 0) continue;

            try
            {
                if (CanonicalJson.Deserialize<CompletedRow>(line).Path is { } path)
                    done.Add(path);
            }
            catch
            {
                // A truncated final line is expected after a hard stop mid-write. Skipping it costs
                // one family, which the sweep then simply measures again.
            }
        }

        return done;
    }

    private static void Heartbeat(int processed, int total, int failed, Stopwatch clock)
    {
        try
        {
            File.WriteAllText(
                Path.Combine(DefaultDirectory, "library-census.progress"),
                string.Format(
                    CultureInfo.InvariantCulture,
                    "{0}/{1} processed, {2} failed, {3:F1}s elapsed, {4:F2}s/family",
                    processed, total, failed, clock.Elapsed.TotalSeconds,
                    clock.Elapsed.TotalSeconds / Math.Max(processed, 1)));
        }
        catch
        {
            // A heartbeat that cannot be written is not a reason to stop measuring.
        }
    }

    private static void WriteLog(StringBuilder log)
    {
        try
        {
            Directory.CreateDirectory(DefaultDirectory);
            File.WriteAllText(
                LogPath, log.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch
        {
            // Nothing useful left to report to if the log itself will not write.
        }
    }

    private static int ReadInt(string variable, int fallback)
    {
        string? raw = Environment.GetEnvironmentVariable(variable);
        return int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value)
            ? value
            : fallback;
    }

    private static long SafeLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return -1;
        }
    }

    private static string? Safe(Func<string?> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return null;
        }
    }

    private static bool? SafeBool(Func<bool> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return null;
        }
    }

    private static int SafeInt(Func<int> read)
    {
        try
        {
            return read();
        }
        catch
        {
            return 0;
        }
    }
}
