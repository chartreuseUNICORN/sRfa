using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using static sRvt.Capture.Project.ReadyMade;

namespace sRvt.Capture.Project;

/// <summary>
/// Small getters that take an argument with few values, asked for each of them: the planes of a view range, the
/// statuses of a phase filter, the groups of routing preferences, the parts of a split crop and the loops of a boundary.
/// </summary>
internal static class ArgumentRecord
{
    /// <summary>The members of an enum, once each: an alias is the same argument.</summary>
    private static IEnumerable<T> Members<T>() where T : struct, Enum => ((T[])Enum.GetValues(typeof(T))).Distinct();

    /// <summary>The level of each plane, or which of the relations of the API stands in its place, such as LevelAbove.</summary>
    public static ValueNode RangeLevels(CaptureContext context, PlanViewRange range) =>
        MapOver(Members<PlanViewPlane>(), p => EnumNames.Canonical(p), plane =>
        {
            var id = range.GetLevelId(plane);
            var relation = id == PlanViewRange.Current ? nameof(PlanViewRange.Current)
                : id == PlanViewRange.LevelAbove ? nameof(PlanViewRange.LevelAbove)
                : id == PlanViewRange.LevelBelow ? nameof(PlanViewRange.LevelBelow)
                : id == PlanViewRange.Unlimited ? nameof(PlanViewRange.Unlimited)
                : null;
            return relation is null ? context.EncodeId(id) : ValueNode.FromString(relation);
        });

    public static ValueNode RangeOffsets(PlanViewRange range) =>
        MapOver(Members<PlanViewPlane>(), p => EnumNames.Canonical(p), plane => ValueNode.FromDouble(range.GetOffset(plane)));

    /// <summary>The API takes only some of the statuses, and says so by an exception; the others are not in the map.</summary>
    public static ValueNode Presentations(CaptureContext context, PhaseFilter filter) =>
        MapOver(Members<ElementOnPhaseStatus>(), s => EnumNames.Canonical(s), status =>
        {
            try
            {
                return context.Encode(filter.GetPhaseStatusPresentation(status));
            }
            catch (Autodesk.Revit.Exceptions.ArgumentException)
            {
                return null;
            }
        });

    /// <summary>The rules of each group in the order in which Revit tries them. A group without rules is not in the map.</summary>
    public static ValueNode RoutingRules(CaptureContext context, RoutingPreferenceManager manager) =>
        MapOver(Members<RoutingPreferenceRuleGroupType>().Where(g => g != RoutingPreferenceRuleGroupType.Undefined), g => EnumNames.Canonical(g), group =>
        {
            var count = manager.GetNumberOfRules(group);
            return count == 0 ? null : ValueNode.FromList(Enumerable.Range(0, count)
                .Select(i => Guarded(() => context.Encode(manager.GetRule(group, i)))).ToList(), ordered: true);
        });

    /// <summary>One value for each part of a split crop, by its index.</summary>
    public static ValueNode CropParts(ViewCropRegionShapeManager crop, Func<int, ValueNode> read) =>
        MapOver(Enumerable.Range(0, crop.NumberOfSplitRegions), i => i.ToString(CultureInfo.InvariantCulture), read);

    /// <summary>
    /// The loops around a room, a space or an area, at the finish of what bounds it. The settings of the document can
    /// have areas computed at another place, so this is one choice for all documents and not the one of the user.
    /// </summary>
    public static ValueNode Boundary(CaptureContext context, SpatialElement space)
    {
        using var options = new SpatialElementBoundaryOptions { SpatialElementBoundaryLocation = SpatialElementBoundaryLocation.Finish };
        var loops = space.GetBoundarySegments(options);
        return loops is null ? ValueNode.Null() : ValueNode.FromList(loops.Select(loop => ValueNode.FromList(
            loop.Select(s => Guarded(() => Segment(context, s))).ToList(), ordered: true)).ToList(), ordered: true);
    }

    private static ValueNode Segment(CaptureContext context, BoundarySegment segment)
    {
        var node = ValueNode.FromObject(typeof(BoundarySegment).FullName!, ReadyMade.Members(
            (nameof(BoundarySegment.ElementId), Guarded(() => context.EncodeId(segment.ElementId))),
            (nameof(BoundarySegment.LinkElementId), Guarded(() => context.EncodeLinkedId(segment.ElementId, segment.LinkElementId))),
            (nameof(BoundarySegment.GetCurve), Guarded(() => context.Encode(segment.GetCurve())))));
        GC.KeepAlive(segment);
        return node;
    }
}
