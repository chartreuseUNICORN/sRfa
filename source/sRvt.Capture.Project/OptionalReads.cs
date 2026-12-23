using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Electrical;
using sRvt.Reflection;
using sRvt.Reflection.Walker;
using static sRvt.Capture.Project.ReadyMade;

namespace sRvt.Capture.Project;

/// <summary>
/// What a capture has only if the scope manifest asks for it, because it takes long or is large. Off, the members are
/// denied (<see cref="ScopeManifest.DeniedNow"/>), so nothing here runs and the capture says that it was not asked.
/// </summary>
internal static class OptionalReads
{
    /// <summary>
    /// The elements that have graphics in the view. An element beyond the crop or behind another can be among them,
    /// and one that is hidden is not.
    /// </summary>
    /// <remarks>
    /// Revit may have to work out the graphics of a view that was not open yet, which takes long. It does
    /// not change the document.
    /// </remarks>
    public static ValueNode ElementsInView(CaptureContext context, View view)
    {
        using var collector = new FilteredElementCollector(context.Document, view.Id);
        return ObjectWalker.UnorderedListOf(collector.ToElementIds().Select(context.EncodeId));
    }

    /// <summary>Of the elements that the view shows or owns, the settings that are not those of a new object, by element.</summary>
    public static ValueNode ElementOverrides(CaptureContext context, View view)
    {
        // A template shows no elements, and so has none with overrides.
        if (!CanShowElements(context, view))
            return ObjectWalker.MapOf(Array.Empty<KeyValuePair<string, ValueNode>>());

        using var collector = new FilteredElementCollector(context.Document, view.Id);
        var ids = new HashSet<ElementId>(collector.ToElementIds());
        ids.UnionWith(OwnedBy(context, view).Select(e => Held.Call(e, x => x.Id)));
        return MapOver(ids, context.KeyOf, id =>
        {
            using var settings = view.GetElementOverrides(id);
            return context.Views.Overrides(settings);
        });
    }

    /// <summary>
    /// The elements that belong to the view and are hidden in it. A hidden element of the model is not found: no list
    /// has it, and asking each element of the model for each view takes too long.
    /// </summary>
    public static ValueNode HiddenElements(CaptureContext context, View view) =>
        ObjectWalker.UnorderedListOf(OwnedBy(context, view).Where(e => Held.Call(e, x => x.IsHidden(view)))
            .Select(e => context.EncodeId(Held.Call(e, x => x.Id))));

    public static bool CanShowElements(CaptureContext context, View view) =>
        !view.IsTemplate && FilteredElementCollector.IsViewValidForElementIteration(context.Document, view.Id);

    private static List<Element> OwnedBy(CaptureContext context, View view)
    {
        using var collector = new FilteredElementCollector(context.Document);
        using var filter = new ElementOwnerViewFilter(view.Id);
        return Held.Items<Element>(collector.WherePasses(filter));
    }

    /// <summary>
    /// The texts of the cells by section. Revit fills some sections only while the schedule is open, and a capture
    /// refreshes nothing, so a section that says it is out of date is marked instead of read.
    /// </summary>
    public static ValueNode Cells(TableView table)
    {
        TableData data = table switch
        {
            ViewSchedule schedule => schedule.GetTableData(),
            PanelScheduleView panel => panel.GetTableData(),
            _ => throw new NotSupportedException()
        };
        var cells = MapOver(((SectionType[])Enum.GetValues(typeof(SectionType))).Distinct(), s => EnumNames.Canonical(s), type =>
        {
            if (!table.IsValidSectionType(type))
                return null;

            var section = data.GetSectionData(type);
            if (section is null || section.NumberOfRows == 0 || section.NumberOfColumns == 0)
                return null;
            if (section.IsDataOutOfDate())
                return ValueNode.Denied(ValueReasons.OutOfDate);

            var rows = TableCells.Read((section.FirstRowNumber, section.LastRowNumber), (section.FirstColumnNumber, section.LastColumnNumber),
                (row, column) =>
                {
                    using var merge = section.GetMergedCell(row, column);
                    return (merge.Top, merge.Left);
                },
                (row, column) => table.GetCellText(type, row, column));
            GC.KeepAlive(section);
            return rows;
        });
        GC.KeepAlive(data);
        return cells;
    }
}
