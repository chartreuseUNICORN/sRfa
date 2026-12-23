using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using static sRvt.Capture.Project.ReadyMade;

namespace sRvt.Capture.Project;

/// <summary>
/// The settings of a view that the API gives for one category, filter, link or workset at a time. Each is a map that
/// has only what differs from the default, so a view without settings costs a few bytes.
/// </summary>
/// <remarks>
/// The maps are ready-made values, so the budget for collections does not cut them: a part of one would look as if
/// the rest had the default.
/// </remarks>
internal static class ViewRecord
{
    public static ValueNode HiddenCategories(CaptureContext context, View view) => MapOver(context.Views.Hideable(view), context.KeyOf,
        id => view.GetCategoryHidden(id) ? ValueNode.FromBool(true) : null);

    public static ValueNode CategoryOverrides(CaptureContext context, View view) => MapOver(context.Views.Overridable(view), context.KeyOf, id =>
    {
        using var settings = view.GetCategoryOverrides(id);
        return context.Views.Overrides(settings);
    });

    public static ValueNode FilterOverrides(CaptureContext context, View view) => MapOver(view.GetOrderedFilters(), context.KeyOf, id =>
    {
        using var settings = view.GetFilterOverrides(id);
        return context.Views.Overrides(settings);
    });

    public static ValueNode FilterVisibility(CaptureContext context, View view) => MapOver(view.GetOrderedFilters(), context.KeyOf,
        id => view.GetFilterVisibility(id) ? null : ValueNode.FromBool(false));

    public static ValueNode FiltersEnabled(CaptureContext context, View view) => MapOver(view.GetOrderedFilters(), context.KeyOf,
        id => view.GetIsFilterEnabled(id) ? null : ValueNode.FromBool(false));

    public static ValueNode WorksetVisibilities(CaptureContext context, View view) => MapOver(context.Views.Worksets, w => w.Key, workset =>
    {
        var visibility = view.GetWorksetVisibility(workset.Id);
        return visibility == WorksetVisibility.UseGlobalSetting ? null : context.Encode(visibility);
    });

    public static ValueNode ColorFillSchemes(CaptureContext context, View view) => MapOver(view.SupportedColorFillCategoryIds(), context.KeyOf, id =>
    {
        var scheme = view.GetColorFillSchemeId(id);
        return scheme == ElementId.InvalidElementId ? null : context.EncodeId(scheme);
    });

#if REVIT2024_OR_GREATER
    /// <summary>By the link's type or by one instance of it, as they are set.</summary>
    public static ValueNode LinkOverrides(CaptureContext context, View view) => MapOver(context.Views.Links, context.KeyOf, id =>
    {
        try
        {
            using var settings = view.GetLinkOverrides(id);
            return settings is null ? null : context.Views.Overrides(id, settings);
        }
        catch (Autodesk.Revit.Exceptions.InvalidOperationException)
        {
            // The API has no check to ask first: this is how it says that such a view has none.
            return null;
        }
    });
#endif
}

/// <summary>
/// What the views of a document are asked about, worked out once for each document or for each type of view.
/// </summary>
internal sealed class ViewArguments
{
    private readonly CaptureContext _context;
    private readonly Lazy<List<ElementId>> _categories;
    private readonly Lazy<List<(WorksetId Id, string Key)>> _worksets;
    private readonly Lazy<List<View>> _drawn;
    private readonly Dictionary<(ViewType, bool), List<ElementId>> _hideable = new();
    private readonly Dictionary<(ViewType, bool), List<ElementId>> _overridable = new();
    private readonly Lazy<Differences<OverrideGraphicSettings>> _overrides = new(() =>
    {
        using var standard = new OverrideGraphicSettings();
        return new Differences<OverrideGraphicSettings>(standard, new SameColor());
    });

    public ViewArguments(CaptureContext context)
    {
        _context = context;
        _categories = new(() => Categories(context.Document));
        _worksets = new(() => DocumentRecord.Worksets(context.Document).Select(w => (Held.Call(w, x => x.Id), DocumentRecord.WorksetKey(w))).ToList());
        _drawn = new(() => Drawing(context.Document));
#if REVIT2024_OR_GREATER
        _links = new(() => OfClass(context.Document, typeof(RevitLinkType)).Concat(OfClass(context.Document, typeof(RevitLinkInstance))).ToList());
#endif
    }

    public IReadOnlyList<(WorksetId Id, string Key)> Worksets => _worksets.Value;

    /// <summary>The views that can show elements, without the templates. A schedule or a template shows none.</summary>
    public IReadOnlyList<View> Drawn => _drawn.Value;

    /// <summary>
    /// The categories that a view of this type can hide. The API says that this depends on the type of the view, so
    /// one view of each type is asked. A template may allow another set than the views it is for, so it counts as a type.
    /// </summary>
    public IReadOnlyList<ElementId> Hideable(View view) => ByType(_hideable, view, view.CanCategoryBeHidden);

    /// <summary>The categories that a view of this type can override, worked out as <see cref="Hideable"/> is.</summary>
    public IReadOnlyList<ElementId> Overridable(View view) => ByType(_overridable, view, view.IsCategoryOverridable);

    private List<ElementId> ByType(Dictionary<(ViewType, bool), List<ElementId>> known, View view, Func<ElementId, bool> allows)
    {
        var type = (view.ViewType, view.IsTemplate);
        if (!known.TryGetValue(type, out var ids))
            known[type] = ids = _categories.Value.Where(allows).ToList();
        return ids;
    }

    /// <summary>What the settings have that new ones do not, or null when there is nothing.</summary>
    public ValueNode? Overrides(OverrideGraphicSettings settings) =>
        _overrides.Value.Of(settings, _context.Encode) is { } members ? ValueNode.FromObject(typeof(OverrideGraphicSettings).FullName!, members) : null;

#if REVIT2024_OR_GREATER
    private readonly Lazy<List<ElementId>> _links;

    private readonly Lazy<Differences<RevitLinkGraphicsSettings>> _linkOverrides = new(() =>
    {
        using var standard = new RevitLinkGraphicsSettings();
        return new Differences<RevitLinkGraphicsSettings>(standard);
    });

    /// <summary>The types and the instances of the links.</summary>
    public IReadOnlyList<ElementId> Links => _links.Value;

    /// <summary>The view, the phase and the phase filter in the settings are of the linked document.</summary>
    public ValueNode? Overrides(ElementId link, RevitLinkGraphicsSettings settings) =>
        _linkOverrides.Value.Of(settings, v => v is ElementId id ? _context.EncodeLinkedId(link, id) : _context.Encode(v)) is { } members ? ValueNode.FromObject(typeof(RevitLinkGraphicsSettings).FullName!, members) : null;

    private static ICollection<ElementId> OfClass(Document document, Type type)
    {
        using var collector = new FilteredElementCollector(document);
        return Held.Call(collector.OfClass(type), c => c.ToElementIds());
    }
#endif

    /// <summary>The categories and their subcategories, as the node of each category lists them.</summary>
    private static List<ElementId> Categories(Document document)
    {
        var ids = new List<ElementId>();
        var settings = Held.Call(document, d => d.Settings);
        foreach (var category in Held.Items<Category>(Held.Call(settings, s => s.Categories)))
        {
            ids.Add(Held.Call(category, c => c.Id));
            ids.AddRange(Held.Items<Category>(Held.Call(category, c => c.SubCategories)).Select(sub => Held.Call(sub, c => c.Id)));
        }

        return ids;
    }

    private static List<View> Drawing(Document document)
    {
        using var collector = new FilteredElementCollector(document);
        return Held.Items<View>(collector.OfClass(typeof(View)))
            .Where(v => !v.IsTemplate && FilteredElementCollector.IsViewValidForElementIteration(document, v.Id)).ToList();
    }

    /// <summary>A color says neither whether it equals another nor, when it is invalid, what its parts are.</summary>
    private sealed class SameColor : IEqualityComparer<Color>
    {
        public bool Equals(Color? x, Color? y)
        {
            if (x is null || y is null) return ReferenceEquals(x, y);
            var valid = x.IsValid;
            var same = valid == y.IsValid && (!valid || (x.Red == y.Red && x.Green == y.Green && x.Blue == y.Blue));
            GC.KeepAlive(x);
            GC.KeepAlive(y);
            return same;
        }

        public int GetHashCode(Color color) => 0;
    }
}
