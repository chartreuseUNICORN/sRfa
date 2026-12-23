using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using static sRvt.Capture.Project.ReadyMade;

namespace sRvt.Capture.Project;

/// <summary>
/// How one level, grid or reference plane is drawn in the views: a map by view, on the node of the datum. Only views that
/// differ are in it, so the many views in which a datum has its extents in the model cost nothing.
/// </summary>
/// <remarks>
/// On the datum and not on the view, because the API has the getters there, and because a reader who places a level or
/// a grid needs its views and not the other way round. One is made for each datum: the members share what it found.
/// </remarks>
internal sealed class DatumRecord
{
    private static readonly DatumEnds[] Ends = ((DatumEnds[])Enum.GetValues(typeof(DatumEnds))).Distinct().ToArray();

    private readonly CaptureContext _context;
    private readonly DatumPlane _datum;
    private List<View>? _views;
    private ValueNode? _extents;

    public DatumRecord(CaptureContext context, DatumPlane datum)
    {
        _context = context;
        _datum = datum;
    }

    /// <summary>The views that the datum can be seen in. That is by its direction only: it can still be out of the crop.</summary>
    private List<View> Views => _views ??= _context.Views.Drawn.Where(v => _datum.CanBeVisibleInView(v)).ToList();

    /// <summary>The ends whose extent belongs to the view, by view. An end that is not there follows the model.</summary>
    public ValueNode Extents() => _extents ??= ByView((end, view) =>
    {
        var type = _datum.GetDatumExtentTypeInView(end, view);
        return type == DatumExtentType.Model ? null : _context.Encode(type);
    });

    /// <summary>The curves that the datum has in the views of <see cref="Extents"/>.</summary>
    public ValueNode Curves()
    {
        var own = Extents().Entries!;
        return MapOver(Views.Where(v => own.ContainsKey(v.UniqueId)), v => _context.KeyOf(v.Id), view =>
            ValueNode.FromList(_datum.GetCurvesInView(DatumExtentType.ViewSpecific, view).Select(c => _context.Encode(c)).ToList(), ordered: true));
    }

    /// <summary>The ends that show their bubble, by view.</summary>
    public ValueNode Bubbles() => WhereSupported((end, view) =>
        _datum.IsBubbleVisibleInView(end, view) ? ValueNode.FromBool(true) : null);

    /// <summary>The leaders of the ends that have one, by view.</summary>
    public ValueNode Leaders() => WhereSupported((end, view) =>
        _datum.GetLeader(end, view) is { } leader ? _context.Encode(leader) : null);

    private ValueNode ByView(Func<DatumEnds, View, ValueNode?> read) => MapOver(Views, v => _context.KeyOf(v.Id),
        view => OrNothing(MapOver(Ends, end => EnumNames.Canonical(end), end => read(end, view))));

    /// <summary>
    /// A kind of datum that has no bubbles or leaders, as a reference plane has none, says so by an exception, and the
    /// API has no other way to ask. It would be the same in every view, so the first one ends it.
    /// </summary>
    private ValueNode WhereSupported(Func<DatumEnds, View, ValueNode?> read)
    {
        var supported = true;
        return ByView((end, view) =>
        {
            if (!supported) return null;
            try
            {
                return read(end, view);
            }
            catch (Autodesk.Revit.Exceptions.InvalidOperationException)
            {
                supported = false;
                return null;
            }
        });
    }
}
