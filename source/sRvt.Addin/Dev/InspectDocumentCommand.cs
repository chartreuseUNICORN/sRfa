using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;

namespace sRvt.Addin.Dev;

/// <summary>
/// Census of everything in the open family document, written to
/// <c>%LOCALAPPDATA%\sRvt\census.txt</c>. Measures the gap between what the document contains and
/// what <see cref="sRvt.Capture.FamilyDocumentReader"/> currently captures.
/// </summary>
/// <remarks>
/// <para>
/// <b>Deliberately built from the narrowest possible API surface.</b> It touches only
/// <c>FilteredElementCollector</c>, the two element-type filters, and base <see cref="Element"/>
/// members (<c>Id</c>, <c>UniqueId</c>, <c>Name</c>, <c>Category</c>) — every one verified against
/// the 2024 reference before it was written. Runtime class names come from .NET reflection, not from
/// Revit type checks. That is the point: a probe whose job is to discover which types are present
/// must not itself presume which types are present, and an invented signature here would fail inside
/// Revit where it is most expensive to find.
/// </para>
/// <para>
/// So the sequence is census first, then verify the specific API for whatever it actually reports.
/// Anything richer than a count belongs in the extractor, not in the instrument that sizes the job.
/// </para>
/// <para>
/// Development-only, and never on the ribbon: it overwrites its output without asking.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class InspectDocumentCommand : ExternalCommand
{
    /// <summary>Sample identities printed per class+category group. Enough to recognise, not a dump.</summary>
    private const int SamplesPerGroup = 6;

    public static string CensusPath => Path.Combine(DefaultDirectory, "census.txt");

    private static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sRvt");

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;

        if (doc is null)
        {
            Fail("No active document. Open a family (.rfa) before running this command.");
            return;
        }

        if (!doc.IsFamilyDocument)
        {
            Fail("The active document is a project, not a family (.rfa).");
            return;
        }

        var report = new StringBuilder();

        try
        {
            WriteEnvelope(doc, report);
            WriteFamilySettings(doc, report);
            WriteSizeTables(doc, report);
            WriteSubcategories(doc, report);
            WriteFamilyManagerSection(doc, report);
            List<Element> elements = WriteElementCensus(doc, report);
            WriteAuthoredDetail(elements, report);
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("CENSUS ABORTED: " + ex.GetType().Name + ": " + ex.Message);
            report.AppendLine(ex.StackTrace);
        }

        Write(report.ToString());
    }

    private static void WriteEnvelope(Document doc, StringBuilder report)
    {
        report.AppendLine("=== DOCUMENT ===");
        report.AppendLine("title          : " + Safe(() => doc.Title));
        report.AppendLine("path           : " + Safe(() => doc.PathName));
        report.AppendLine("revit          : " + Safe(() => doc.Application.VersionNumber));
        report.AppendLine("category       : " + Safe(() => doc.OwnerFamily?.FamilyCategory?.Name));
        report.AppendLine("captured       : " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        report.AppendLine();
    }

    /// <summary>
    /// Family parameters as <c>FamilyManager</c> sees them, including the two flags the current
    /// reader does not record: <c>IsReporting</c> (written as null unconditionally) and the count of
    /// element parameters bound to each family parameter, which is the association graph seen from
    /// the other end.
    /// </summary>
    private static void WriteFamilyManagerSection(Document doc, StringBuilder report)
    {
        FamilyManager manager = doc.FamilyManager;

        List<FamilyParameter> parameters = manager.GetParameters().Cast<FamilyParameter>().ToList();
        List<FamilyType> types = manager.Types.Cast<FamilyType>().ToList();

        report.AppendLine("=== FAMILY MANAGER ===");
        report.AppendLine("parameters     : " + parameters.Count.ToString(CultureInfo.InvariantCulture));
        report.AppendLine("types          : " + types.Count.ToString(CultureInfo.InvariantCulture));
        report.AppendLine("type names     : " + string.Join(", ", types.Select(t => Safe(() => t.Name))));
        report.AppendLine();

        report.AppendLine("--- parameters (name | storage | inst | shared | reporting | formula | assoc) ---");
        foreach (FamilyParameter parameter in parameters
                     .OrderBy(p => Safe(() => p.Definition?.Name), StringComparer.Ordinal))
        {
            string name = Safe(() => parameter.Definition?.Name);
            string storage = Safe(() => parameter.StorageType.ToString());
            string instance = Safe(() => parameter.IsInstance.ToString());
            string shared = Safe(() => parameter.IsShared.ToString());

            // Verified present on the 2024 reference. The reader currently writes null here on the
            // grounds that it is release-dependent - recording what it actually returns is the
            // cheapest way to find out whether that caution is still warranted.
            string reporting = Safe(() => parameter.IsReporting.ToString());

            string formula = Safe(() => parameter.Formula) is { Length: > 0 } f ? f : "-";
            string associated = Safe(() => parameter.AssociatedParameters?.Size.ToString(CultureInfo.InvariantCulture));

            report.AppendLine(
                $"  {name} | {storage} | {instance} | {shared} | {reporting} | {formula} | {associated}");
        }

        report.AppendLine();
    }

    /// <summary>
    /// Every element in the document, instances and types alike, grouped by runtime class and
    /// category.
    /// </summary>
    /// <remarks>
    /// A collector with no filter applied throws, so the "everything" query is expressed as an OR of
    /// <c>ElementIsElementTypeFilter(false)</c> and <c>ElementIsElementTypeFilter(true)</c> — the two
    /// halves of the document. Filtering by class here would presuppose the answer.
    /// </remarks>
    /// <summary>
    /// Settings that live on <c>doc.OwnerFamily</c> rather than on any element. They decide how the
    /// family behaves once loaded - work-plane-based, always-vertical, shared, part type, room
    /// calculation point - and none of them are in the schema. A family rebuilt without these loads
    /// successfully and then misbehaves, which no parameter diff would explain.
    /// </summary>
    private static void WriteFamilySettings(Document doc, StringBuilder report)
    {
        report.AppendLine("=== FAMILY SETTINGS (doc.OwnerFamily) ===");

        try
        {
            Family family = doc.OwnerFamily;
            report.AppendLine("placementType  : " + Safe(() => family.FamilyPlacementType.ToString()));
            report.AppendLine("isInPlace      : " + Safe(() => family.IsInPlace.ToString()));
            report.AppendLine("categoryId     : " + Safe(() => ElementIdToLong(family.FamilyCategoryId).ToString(CultureInfo.InvariantCulture)));
            report.AppendLine("symbolIds      : " + Safe(() => family.GetFamilySymbolIds().Count.ToString(CultureInfo.InvariantCulture)));
            report.AppendLine();

            report.AppendLine("--- family parameters (name | storage | value) ---");
            foreach (Parameter parameter in family.GetOrderedParameters()
                         .OrderBy(p => Safe(() => p.Definition?.Name), StringComparer.Ordinal))
            {
                string name = Safe(() => parameter.Definition?.Name);
                string storage = Safe(() => parameter.StorageType.ToString());
                report.AppendLine($"  {name} | {storage} | {DescribeValue(parameter)}");
            }
        }
        catch (Exception ex)
        {
            report.AppendLine("  (section failed: " + ex.GetType().Name + ": " + ex.Message + ")");
        }

        report.AppendLine();
    }

    /// <summary>
    /// Size lookup tables. This family's formulas call
    /// <c>size_lookup(LookupTableName, "H", 18", InletSize)</c> eleven times, so an embedded CSV
    /// drives its dimensions. Nothing in the schema records it, and a rebuild without it would
    /// produce a family whose sizes silently fall back to the formula defaults.
    /// </summary>
    private static void WriteSizeTables(Document doc, StringBuilder report)
    {
        report.AppendLine("=== SIZE LOOKUP TABLES ===");

        try
        {
            FamilySizeTableManager manager =
                FamilySizeTableManager.GetFamilySizeTableManager(doc, doc.OwnerFamily.Id);

            if (manager is null)
            {
                report.AppendLine("  (no FamilySizeTableManager on this family)");
                report.AppendLine();
                return;
            }

            report.AppendLine("tables         : " + Safe(() => manager.NumberOfSizeTables.ToString(CultureInfo.InvariantCulture)));

            foreach (string name in manager.GetAllSizeTableNames().OrderBy(n => n, StringComparer.Ordinal))
            {
                report.AppendLine("  [" + name + "]");
                try
                {
                    FamilySizeTable table = manager.GetSizeTable(name);
                    int rows = table.NumberOfRows;
                    int columns = table.NumberOfColumns;
                    report.AppendLine($"    rows={rows} columns={columns}");

                    for (int c = 0; c < columns; c++)
                    {
                        FamilySizeTableColumn column = table.GetColumnHeader(c);
                        report.AppendLine(
                            $"    col {c}: {Safe(() => column.Name)}"
                            + $" | spec={Safe(() => column.GetSpecTypeId()?.TypeId)}"
                            + $" | unit={Safe(() => column.GetUnitTypeId()?.TypeId)}");
                    }

                    // First two rows only - enough to show the shape without dumping the table.
                    for (int r = 0; r < Math.Min(rows, 2); r++)
                    {
                        var cells = new List<string>();
                        for (int c = 0; c < columns; c++)
                        {
                            int row = r, col = c;
                            cells.Add(Safe(() => table.AsValueString(row, col)));
                        }

                        report.AppendLine($"    row {r}: " + string.Join(" | ", cells));
                    }
                }
                catch (Exception ex)
                {
                    report.AppendLine("    (failed: " + ex.Message + ")");
                }
            }
        }
        catch (Exception ex)
        {
            report.AppendLine("  (section failed: " + ex.GetType().Name + ": " + ex.Message + ")");
        }

        report.AppendLine();
    }

    /// <summary>
    /// Subcategories of the family's own category. Most of the 1,442 GraphicsStyle elements are
    /// template furniture, but the ones an author creates carry line weight, pattern and material,
    /// and every piece of geometry points at one.
    /// </summary>
    private static void WriteSubcategories(Document doc, StringBuilder report)
    {
        report.AppendLine("=== SUBCATEGORIES (family category) ===");

        try
        {
            Category? parent = doc.OwnerFamily?.FamilyCategory;
            if (parent is null)
            {
                report.AppendLine("  (no family category)");
                report.AppendLine();
                return;
            }

            var children = new List<Category>();
            foreach (Category child in parent.SubCategories)
                children.Add(child);

            report.AppendLine("count          : " + children.Count.ToString(CultureInfo.InvariantCulture));
            report.AppendLine("--- (name | id | weightProjection | weightCut | materialId) ---");

            foreach (Category child in children.OrderBy(c => Safe(() => c.Name), StringComparer.Ordinal))
            {
                report.AppendLine(
                    $"  {Safe(() => child.Name)}"
                    + $" | {Safe(() => ElementIdToLong(child.Id).ToString(CultureInfo.InvariantCulture))}"
                    + $" | {Safe(() => child.GetLineWeight(GraphicsStyleType.Projection)?.ToString(CultureInfo.InvariantCulture))}"
                    + $" | {Safe(() => child.GetLineWeight(GraphicsStyleType.Cut)?.ToString(CultureInfo.InvariantCulture))}"
                    + $" | {Safe(() => child.Material?.Name)}");
            }
        }
        catch (Exception ex)
        {
            report.AppendLine("  (section failed: " + ex.GetType().Name + ": " + ex.Message + ")");
        }

        report.AppendLine();
    }

    /// <summary>
    /// Per-element facets an author sets deliberately and a parameter-only capture cannot see:
    /// solid/void, subcategory assignment, and the seven visibility flags on every form and
    /// symbolic curve.
    /// </summary>
    private static void WriteAuthoredDetail(List<Element> elements, StringBuilder report)
    {
        report.AppendLine("=== FORM / CURVE VISIBILITY AND SUBCATEGORY ===");

        try
        {
            List<GenericForm> forms = elements.OfType<GenericForm>().ToList();
            report.AppendLine("generic forms  : " + forms.Count.ToString(CultureInfo.InvariantCulture));
            report.AppendLine("--- (name | solid | visible | subcategory | coarse/medium/fine | plancut/topbot/frontback/leftright) ---");

            foreach (GenericForm form in forms
                         .OrderBy(f => Safe(() => f.UniqueId), StringComparer.Ordinal))
            {
                string flags = Safe(() =>
                {
                    FamilyElementVisibility v = form.GetVisibility();
                    return $"{v.IsShownInCoarse}/{v.IsShownInMedium}/{v.IsShownInFine}"
                           + $" | {v.IsShownInPlanRCPCut}/{v.IsShownInTopBottom}"
                           + $"/{v.IsShownInFrontBack}/{v.IsShownInLeftRight}";
                });

                report.AppendLine(
                    $"  {Safe(() => form.Name)} | {Safe(() => form.IsSolid.ToString())}"
                    + $" | {Safe(() => form.Visible.ToString())}"
                    + $" | {Safe(() => form.Subcategory?.Name)} | {flags}");
            }

            List<SymbolicCurve> curves = elements.OfType<SymbolicCurve>().ToList();
            report.AppendLine();
            report.AppendLine("symbolic curves: " + curves.Count.ToString(CultureInfo.InvariantCulture));

            var controls = elements
                .Where(e => e is Autodesk.Revit.DB.Control)
                .ToList();
            report.AppendLine("controls       : " + controls.Count.ToString(CultureInfo.InvariantCulture));
            foreach (Element control in controls.OrderBy(e => Safe(() => e.UniqueId), StringComparer.Ordinal))
                report.AppendLine($"  {Safe(() => control.Name)} | {Safe(() => control.UniqueId)}");
        }
        catch (Exception ex)
        {
            report.AppendLine("  (section failed: " + ex.GetType().Name + ": " + ex.Message + ")");
        }

        report.AppendLine();
    }

    /// <summary>Compact invariant rendering of a parameter's value for the census.</summary>
    private static string DescribeValue(Parameter parameter)
    {
        return Safe(() =>
        {
            if (!parameter.HasValue) return "(unset)";

            switch (parameter.StorageType)
            {
                case StorageType.Double:
                    return parameter.AsValueString()
                           ?? parameter.AsDouble().ToString("R", CultureInfo.InvariantCulture);
                case StorageType.Integer:
                    return parameter.AsInteger().ToString(CultureInfo.InvariantCulture);
                case StorageType.String:
                    return parameter.AsString();
                case StorageType.ElementId:
                    return ElementIdToLong(parameter.AsElementId()).ToString(CultureInfo.InvariantCulture);
                default:
                    return "(none)";
            }
        });
    }

    private static List<Element> WriteElementCensus(Document doc, StringBuilder report)
    {
        var everything = new LogicalOrFilter(
            new ElementIsElementTypeFilter(false),
            new ElementIsElementTypeFilter(true));

        List<Element> elements = new FilteredElementCollector(doc)
            .WherePasses(everything)
            .ToElements()
            .ToList();

        report.AppendLine("=== ELEMENT CENSUS ===");
        report.AppendLine("total elements : " + elements.Count.ToString(CultureInfo.InvariantCulture));
        report.AppendLine();

        var groups = elements
            .GroupBy(e => new
            {
                Class = e.GetType().Name,
                Category = Safe(() => e.Category?.Name) is { Length: > 0 } c ? c : "(no category)",
                IsType = Safe(() => (e is ElementType).ToString()),
            })
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key.Class, StringComparer.Ordinal)
            .ToList();

        report.AppendLine("--- by class + category (count | class | category | isElementType) ---");
        foreach (var group in groups)
        {
            report.AppendLine(
                $"  {group.Count(),5} | {group.Key.Class} | {group.Key.Category} | {group.Key.IsType}");
        }

        report.AppendLine();
        report.AppendLine("--- samples per group (id | uniqueId | name) ---");
        foreach (var group in groups)
        {
            report.AppendLine($"[{group.Key.Class} / {group.Key.Category}] x{group.Count()}");
            foreach (Element element in group
                         .OrderBy(e => Safe(() => e.UniqueId), StringComparer.Ordinal)
                         .Take(SamplesPerGroup))
            {
                string id = Safe(() => ElementIdToLong(element.Id).ToString(CultureInfo.InvariantCulture));
                string uniqueId = Safe(() => element.UniqueId);
                string name = Safe(() => element.Name);
                report.AppendLine($"    {id} | {uniqueId} | {name}");
            }

            if (group.Count() > SamplesPerGroup)
                report.AppendLine($"    … and {group.Count() - SamplesPerGroup} more");
        }

        report.AppendLine();
        WriteCoverageComparison(groups.Select(g => new GroupCount(g.Key.Class, g.Count())).ToList(), report);

        return elements;
    }

    private sealed class GroupCount
    {
        public GroupCount(string className, int count)
        {
            ClassName = className;
            Count = count;
        }

        public string ClassName { get; }
        public int Count { get; }
    }

    /// <summary>
    /// The gap, stated in one place: how many elements of each class the document holds, against
    /// whether the current reader records them at all.
    /// </summary>
    /// <remarks>
    /// Matched on runtime class NAME rather than on <c>is</c> checks, deliberately — a name match
    /// cannot fail to compile against a release whose type set differs, and this table only has to
    /// be indicative. The extractor that follows will use real type checks.
    /// </remarks>
    private static void WriteCoverageComparison(List<GroupCount> groups, StringBuilder report)
    {
        // Class name -> the schema v1 slot it would populate, per docs/PLAN.md.
        var targets = new (string ClassName, string Slot)[]
        {
            ("ConnectorElement", "Elements[Connector]      CAPTURED"),
            ("Dimension", "Dimensions[]             gap"),
            ("ReferencePlane", "Elements[Reference Plane] gap"),
            ("FamilyInstance", "Elements[Nested Family] + NestedFamilies[] gap"),
            ("Material", "Elements[Material]       gap"),
            ("ImageType", "Elements[Image]          gap"),
            ("Extrusion", "Elements[Geometry]       gap"),
            ("Blend", "Elements[Geometry]       gap"),
            ("Revolution", "Elements[Geometry]       gap"),
            ("Sweep", "Elements[Geometry]       gap"),
            ("SweptBlend", "Elements[Geometry]       gap"),
            ("Form", "Elements[Geometry]       gap"),
            ("FamilySymbol", "(nested family type)     gap"),
            ("SharedParameterElement", "SharedParameters[]       gap"),
        };

        report.AppendLine("--- coverage: document content vs current reader ---");
        foreach ((string className, string slot) in targets)
        {
            int count = groups.Where(g => g.ClassName == className).Sum(g => g.Count);
            report.AppendLine($"  {count,5} | {className,-24} | {slot}");
        }

        report.AppendLine();
        report.AppendLine("Classes present in the document but NOT in the table above:");
        var known = new HashSet<string>(targets.Select(t => t.ClassName), StringComparer.Ordinal);
        foreach (GroupCount group in groups
                     .Where(g => !known.Contains(g.ClassName))
                     .OrderByDescending(g => g.Count))
        {
            report.AppendLine($"  {group.Count,5} | {group.ClassName}");
        }
    }

    private static long ElementIdToLong(ElementId id)
    {
#if REVIT2024_OR_GREATER
        return id.Value;
#else
        return id.IntegerValue;
#endif
    }

    /// <summary>
    /// Evaluates a probe expression, substituting a marker for whatever it throws. A census must
    /// survive every element it meets — one property that throws on one element is a data point,
    /// not a reason to lose the whole measurement.
    /// </summary>
    private static string Safe(Func<string?> read)
    {
        try
        {
            return read() ?? "(null)";
        }
        catch (Exception ex)
        {
            return "(threw " + ex.GetType().Name + ")";
        }
    }

    private void Write(string content)
    {
        try
        {
            if (!Directory.Exists(DefaultDirectory))
                Directory.CreateDirectory(DefaultDirectory);

            File.WriteAllText(
                CensusPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }
        catch (Exception ex)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = "Could not write the census: " + ex.Message;
        }
    }

    private void Fail(string message)
    {
        Write(message);
        Result = Autodesk.Revit.UI.Result.Failed;
        ErrorMessage = message;
    }
}
