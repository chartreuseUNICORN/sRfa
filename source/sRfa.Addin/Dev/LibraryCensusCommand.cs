using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI.Events;
using Nice3point.Revit.Toolkit.External;

namespace sRfa.Addin.Dev;

/// <summary>
/// Dev-only command: walks every <c>.rfa</c> under a root, opens each invisibly in memory, measures
/// which facets it contains, and appends one JSON object per family to
/// <c>%LOCALAPPDATA%\sRfa\library-census.jsonl</c>. Resumable and time-budgeted; suppresses modal
/// dialogs for the duration. Not on the ribbon; opens no transaction and mutates no document.
/// </summary>
[Transaction(TransactionMode.Manual)]
public class LibraryCensusCommand : ExternalCommand
{
    private const string DefaultRoot = @"C:\ProgramData\Autodesk\RVT 2024\Libraries\English";

    /// <summary>Wall-clock seconds before the sweep stops and asks to be re-run. Kept under the harness's 600s ceiling.</summary>
    private const int DefaultBudgetSeconds = 480;

    public static string JsonlPath => Path.Combine(DefaultDirectory, "library-census.jsonl");

    public static string LogPath => Path.Combine(DefaultDirectory, "library-census.log");

    private static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sRfa");

    public override void Execute()
    {
        string root = Environment.GetEnvironmentVariable("SRFA_LIBRARY_ROOT") ?? DefaultRoot;
        int budgetSeconds = ReadInt("SRFA_CENSUS_BUDGET_SECONDS", DefaultBudgetSeconds);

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

                writer.WriteLine(JsonSerializer.Serialize(record));
                writer.Flush();
                processed++;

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

    /// <summary>Opens one family, measures it, and closes it. Failures are recorded as a row rather than thrown.</summary>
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

            record["reporting"] = parameters.Count(p => SafeBool(() => p.IsReporting) == true);

            List<string> formulas = parameters
                .Select(p => Safe(() => p.Formula))
                .Where(f => !string.IsNullOrEmpty(f))
                .Select(f => f!)
                .ToList();

            record["formulas"] = formulas.Count;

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

            // Built-in subcategories are angle-bracketed (<Hidden Lines>, <Overhead>); others are author-created.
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

    /// <summary>A histogram of every element's runtime class name, recorded in full.</summary>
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

            // A form whose visibility flags are not all set has been tuned by the author.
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

    /// <summary>Paths already open in this session, so they are skipped rather than reopened and closed.</summary>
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
            // Ignored; worst case an open family is skipped by the "already recorded" check instead.
        }

        return paths;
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
                using JsonDocument parsed = JsonDocument.Parse(line);
                if (parsed.RootElement.TryGetProperty("path", out JsonElement path))
                    done.Add(path.GetString() ?? string.Empty);
            }
            catch
            {
                // A truncated final line is expected after a hard stop mid-write; skipped.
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
            // Ignored; a heartbeat failure does not stop the sweep.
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
            // Ignored.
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
