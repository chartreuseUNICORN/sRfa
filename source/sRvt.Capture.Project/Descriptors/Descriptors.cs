using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Visual;
using sRvt.Reflection;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;

namespace sRvt.Capture.Project.Descriptors;

/// <summary>
/// Maps (object, hierarchy level) to the descriptor for that level: the
/// <see cref="sRvt.Reflection.Walker.WalkerOptions.TypeResolver"/> of the project capture.
/// </summary>
internal static class RevitDescriptorResolver
{
    public static Descriptor Resolve(object? value, Type? level, CaptureContext context)
    {
        if (value is null || level is null)
            return null!;

        if (level == typeof(Element) && value is Element element)
            return new ElementDescriptor(element, context);
        if (level == typeof(Category) && value is Category category)
            return new CategoryDescriptor(category);
        if (level == typeof(Document) && value is Document)
            return new DocumentDescriptor(context);
        if (level == typeof(Units) && value is Units units)
            return new UnitsDescriptor(units, context.SpecProblems);
        if (level == typeof(AssetProperties) && value is AssetProperties properties)
            return new AssetPropertiesDescriptor(properties);
        if (level == typeof(AssetProperty) && value is AssetProperty property)
            return new AssetPropertyDescriptor(property);
        if (level == typeof(Curve) && value is Curve curve)
            return new CurveDescriptor(curve);
        if (level == typeof(Connector) && value is Connector connector)
            return new ConnectorDescriptor(connector, context);
        if (level == typeof(ScheduleDefinition) && value is ScheduleDefinition schedule)
            return new ScheduleDefinitionDescriptor(schedule);
        if (level == typeof(ScheduleField) && value is ScheduleField)
            return new ScheduleFieldDescriptor();

        if (level == typeof(View) && value is View view)
            return new ViewDescriptor(view, context);
        if (level == typeof(TableView) && value is TableView table)
            return new TableViewDescriptor(table);
        if (level == typeof(DatumPlane) && value is DatumPlane datum)
            return new DatumPlaneDescriptor(datum, context);
        if (level == typeof(PlanViewRange) && value is PlanViewRange range)
            return new PlanViewRangeDescriptor(range, context);
        if (level == typeof(ViewCropRegionShapeManager) && value is ViewCropRegionShapeManager crop)
            return new ViewCropDescriptor(crop, context);
        if (level == typeof(PhaseFilter) && value is PhaseFilter filter)
            return new PhaseFilterDescriptor(filter, context);
        if (level == typeof(SpatialElement) && value is SpatialElement space)
            return new SpatialElementDescriptor(space, context);
        if (level == typeof(RoutingPreferenceManager) && value is RoutingPreferenceManager routing)
            return new RoutingPreferenceManagerDescriptor(routing, context);
        if (level == typeof(RoutingPreferenceRule) && value is RoutingPreferenceRule rule)
            return new RoutingPreferenceRuleDescriptor(rule);

        return null!;
    }
}

/// <summary>Keyed variants that keep a null result and record a throwing key as an error, per key.</summary>
internal static class Keyed
{
    public static IVariant Build(IEnumerable<KeyValuePair<string, Func<object?>>> sources)
    {
        var values = Variants.Values<object>(8);
        foreach (var source in sources)
        {
            object value;
            try
            {
                value = source.Value() switch
                {
                    null => ValueNode.Null(),
                    // The vendored collection drops an empty collection; keep it as an empty list.
                    ICollection { Count: 0 } => ValueNode.FromList(new List<ValueNode>(), ordered: true),
                    var result => result
                };
            }
            catch (Exception exception)
            {
                value = ValueNode.Error(exception.GetType().FullName ?? exception.GetType().Name);
            }

            values.Add(value, source.Key);
        }

        return values.Consume();
    }

    public static KeyValuePair<string, Func<object?>> Entry(string key, Func<object?> source) => new(key, source);
}

/// <summary>
/// sRvt's own. <see cref="Element"/>-level policy. The document and the collections of parameters are denied
/// in the scope manifest, because a marker for each of them would be on every element.
/// </summary>
/// <remarks>
/// The three external-reference getters are disabled on an element that is not an external file
/// reference: on the Snowdon Towers capture each threw InvalidOperationException on every walked
/// element (885 error values, no information).
/// <c>BoundingBox</c> takes a view, so it needs a descriptor to be read at all.
/// </remarks>
internal sealed class ElementDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly Element _element;
    private readonly CaptureContext _context;

    public ElementDescriptor(Element element, CaptureContext context)
    {
        _element = element;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        if (!IsExternalFileReference())
        {
            configuration.Member(nameof(Element.GetExternalFileReference)).Disable();
            configuration.Member(nameof(Element.GetExternalResourceReferences)).Disable();
            // A string, not nameof: Revit 2022's Element has no GetExternalResourceReferencesExpanded.
            configuration.Member("GetExternalResourceReferencesExpanded").Disable();
        }

        // A string, not nameof, which C# does not allow for a property with a parameter and a name.
        configuration.Member("BoundingBox").Resolve(ReadBoundingBox);

        // Only where there is one: most elements have none.
        if (HoldsEntities())
            configuration.Member(nameof(Element.GetEntity)).Resolve(() => (object)StoredEntities.Of(_context, _element));
    }

    /// <summary>
    /// The box in the view that owns the element, or in the model for an element that no view owns. Null
    /// when Revit has none.
    /// </summary>
    private object? ReadBoundingBox()
    {
        var view = _element.ViewSpecific
            ? Held.Call(_element.Document, d => d.GetElement(_element.OwnerViewId)) as View
            : null;
        var box = _element.get_BoundingBox(view);
        GC.KeepAlive(view);
        GC.KeepAlive(_element);
        return box;
    }

    private bool HoldsEntities()
    {
        try
        {
            return _element.GetEntitySchemaGuids().Count > 0;
        }
        catch (Exception)
        {
            // Unknown: the same call then gives the error in its place.
            return true;
        }
    }

    private bool IsExternalFileReference()
    {
        try
        {
            return _element.IsExternalFileReference();
        }
        catch (Exception)
        {
            // Unknown: leave the getters enabled, so whatever they do is recorded.
            return true;
        }
    }
}

/// <summary>
/// sRvt's own. The members of the node <see cref="DocumentRecord.Key"/> that the walker cannot read by itself.
/// The title is the name that the capture has as its source, so that every copy of a workshared document gives the same.
/// </summary>
internal sealed class DocumentDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly CaptureContext _context;

    public DocumentDescriptor(CaptureContext context)
    {
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(Document.Title)).Resolve(() => (object)ProjectCapture.StableSource(_context.Document));
        configuration.Member(nameof(Document.ParameterBindings)).Resolve(() => (object)DocumentRecord.ParameterBindings(_context));
        // Denied, and so not read, unless the scope manifest asks for it.
        configuration.Member(nameof(Document.GetWarnings)).Resolve(() => (object)DocumentRecord.Warnings(_context));
    }
}

/// <summary>
/// Ported from RevitLookup <c>CategoryDescriptor</c> (see THIRD-PARTY.md): the three
/// <see cref="GraphicsStyleType"/>-parametric members, expanded over projection and cut and keyed
/// by the enum member name instead of display text. The active-view members
/// (<c>Visible</c>, <c>AllowsVisibilityControl</c>) are not ported: they depend on UI state.
/// </summary>
internal sealed class CategoryDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly Category _category;

    public CategoryDescriptor(Category category)
    {
        _category = category;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(Category.GetLineWeight)).Resolve(() => OverStyleTypes(t => _category.GetLineWeight(t)));
        configuration.Member(nameof(Category.GetLinePatternId)).Resolve(() => OverStyleTypes(t => _category.GetLinePatternId(t)));
        configuration.Member(nameof(Category.GetGraphicsStyle)).Resolve(() => OverStyleTypes(t => _category.GetGraphicsStyle(t)));
    }

    private static IVariant OverStyleTypes(Func<GraphicsStyleType, object?> read) =>
        Keyed.Build(new[]
        {
            Keyed.Entry(nameof(GraphicsStyleType.Projection), () => read(GraphicsStyleType.Projection)),
            Keyed.Entry(nameof(GraphicsStyleType.Cut), () => read(GraphicsStyleType.Cut))
        });
}

/// <summary>
/// Ported from RevitLookup <c>UnitsDescriptor</c> (see THIRD-PARTY.md):
/// <see cref="Units.GetFormatOptions"/> expanded over specs, keyed by the spec's
/// <see cref="ForgeTypeId.TypeId"/> without its version (<see cref="SpecKeys"/>). Upstream enumerates the static properties of
/// <c>SpecTypeId</c>; this uses <see cref="UnitUtils.GetAllMeasurableSpecs"/>, the set the plan
/// names, which is the API's own list rather than whatever properties a version declares.
/// </summary>
internal sealed class UnitsDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly Units _units;
    private readonly ICollection<string> _problems;

    public UnitsDescriptor(Units units, ICollection<string> problems)
    {
        _units = units;
        _problems = problems;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(Units.GetFormatOptions)).Resolve(() =>
        {
            var entries = new List<KeyValuePair<string, Func<object?>>>();
            foreach (var spec in SpecKeys.Assign(UnitUtils.GetAllMeasurableSpecs(), s => s.TypeId, _problems))
                entries.Add(Keyed.Entry(spec.Key, () => _units.GetFormatOptions(spec.Value)));

            return Keyed.Build(entries);
        });
    }
}

/// <summary>
/// Ported from RevitLookup <c>AssetPropertiesDescriptor</c> (see THIRD-PARTY.md):
/// <see cref="AssetProperties.Get(int)"/> expanded over <see cref="AssetProperties.Size"/>, keyed
/// by each property's <see cref="AssetProperty.Name"/> instead of its index, so a reordering of
/// the asset's properties is not a change. Upstream's <c>FindByName</c> resolution (the same
/// range again) is dropped: it would duplicate every property.
/// </summary>
/// <remarks>
/// <see cref="DeniedPropertyNames"/> are written as <c>denied/determinism</c>: the
/// <c>thumbnail</c> string of an appearance asset is the path of a PNG in the temp folder of
/// whoever last rendered the material's preview (on Snowdon Towers, 24 values of the form
/// <c>C:/Users/&lt;someone&gt;/AppData/Local/Temp/MaterialThumbnails_PID_&lt;pid&gt;/&lt;hash&gt;.png</c>):
/// machine- and process-local, not design data, and personal.
/// </remarks>
internal sealed class AssetPropertiesDescriptor : Descriptor, IDescriptorConfigurator
{
    /// <summary>Asset property names denied for determinism, matched ordinally.</summary>
    public static readonly IReadOnlyCollection<string> DeniedPropertyNames = new[] { "thumbnail" };

    private readonly AssetProperties _properties;

    public AssetPropertiesDescriptor(AssetProperties properties)
    {
        _properties = properties;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(AssetProperties.Get)).Resolve(() =>
        {
            var entries = new List<KeyValuePair<string, Func<object?>>>();
            for (var i = 0; i < _properties.Size; i++)
            {
                var property = _properties.Get(i);
                var name = property?.Name ?? "#" + i;
                if (property is not null && ((ICollection<string>)DeniedPropertyNames).Contains(name))
                    entries.Add(Keyed.Entry(name, () => ValueNode.Denied(ValueReasons.Determinism)));
                else
                    entries.Add(Keyed.Entry(name, () => property));
            }

            return Keyed.Build(entries);
        });
    }
}

/// <summary>
/// sRvt's own. <see cref="AssetProperty"/>-level policy, from the first Snowdon Towers capture:
/// <c>IsEditable</c> threw InvalidOperationException on every property of every asset read
/// outside an <c>AppearanceAssetEditScope</c> (4,909 error values, no information), and
/// <c>GetSingleConnectedAsset</c> repeats the first item of <c>GetAllConnectedProperties</c>,
/// doubling every connected texture asset.
/// </summary>
internal sealed class AssetPropertyDescriptor : Descriptor, IDescriptorConfigurator
{
    public AssetPropertyDescriptor(AssetProperty property)
    {
        _ = property;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(AssetProperty.IsEditable)).Disable();
        configuration.Member(nameof(AssetProperty.GetSingleConnectedAsset)).Disable();
    }
}

/// <summary>
/// sRvt's own. The ends of a bound curve, as the geometry records them: without them a line has only a
/// length. An unbound curve has no ends.
/// </summary>
internal sealed class CurveDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly Curve _curve;

    public CurveDescriptor(Curve curve)
    {
        _curve = curve;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        if (!_curve.IsBound)
            return;

        configuration.Member(nameof(Curve.GetEndPoint)).Resolve(() => OverEnds(i => _curve.GetEndPoint(i)));
        configuration.Member(nameof(Curve.GetEndParameter)).Resolve(() => OverEnds(i => _curve.GetEndParameter(i)));
    }

    private static IVariant OverEnds(Func<int, object?> read) =>
        Keyed.Build(new[] { Keyed.Entry("0", () => read(0)), Keyed.Entry("1", () => read(1)) });
}

/// <summary>
/// sRvt's own. What a connector is connected to is named by owner and id. Walked as connectors, the set
/// leads through the whole network, with new objects at each step that the cycle guard cannot know.
/// </summary>
internal sealed class ConnectorDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly Connector _connector;
    private readonly CaptureContext _context;

    public ConnectorDescriptor(Connector connector, CaptureContext context)
    {
        _connector = connector;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(Connector.ConnectorManager)).Disable();
        configuration.Member(nameof(Connector.AllRefs)).Resolve(() =>
            (object)Held.Items<Connector>(_connector.AllRefs).Select(Named).ToList());
    }

    private ValueNode Named(Connector connector)
    {
        var owner = Held.Call(connector, c => c.Owner);
        return ValueNode.FromObject(typeof(Connector).FullName!, new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        {
            [nameof(Connector.Id)] = ValueNode.FromInteger(Held.Call(connector, c => c.Id)),
            [nameof(Connector.Owner)] = owner is null ? ValueNode.Null() : ValueNode.FromRef(_context.NodeKey(owner)!)
        });
    }
}

/// <summary>sRvt's own. The columns of a schedule, keyed by their index, which is their order.</summary>
internal sealed class ScheduleDefinitionDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly ScheduleDefinition _schedule;

    public ScheduleDefinitionDescriptor(ScheduleDefinition schedule)
    {
        _schedule = schedule;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(ScheduleDefinition.GetField)).Resolve(() => Keyed.Build(
            Enumerable.Range(0, _schedule.GetFieldCount()).Select(i =>
                Keyed.Entry(i.ToString(CultureInfo.InvariantCulture), () => _schedule.GetField(i)))));
    }
}

/// <summary>sRvt's own. The way back to the definition would walk it again for every field.</summary>
internal sealed class ScheduleFieldDescriptor : Descriptor, IDescriptorConfigurator
{
    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(ScheduleField.Definition)).Disable();
    }
}

/// <summary>
/// sRvt's own. The settings of a view that take an argument (<see cref="ViewRecord"/>), and what a capture has only
/// when it is asked for (<see cref="OptionalReads"/>).
/// </summary>
internal sealed class ViewDescriptor : Descriptor, IDescriptorConfigurator
{
    /// <summary>The names of what no single member of the API gives. The <c>#</c> cannot be in the name of one.</summary>
    public const string ElementsInView = "#elementsInView", HiddenElements = "#hiddenElements";

    private readonly View _view;
    private readonly CaptureContext _context;

    public ViewDescriptor(View view, CaptureContext context)
    {
        _view = view;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(View.GetCategoryHidden)).Resolve(() => (object)ViewRecord.HiddenCategories(_context, _view));
        configuration.Member(nameof(View.GetCategoryOverrides)).Resolve(() => (object)ViewRecord.CategoryOverrides(_context, _view));
        configuration.Member(nameof(View.GetFilterOverrides)).Resolve(() => (object)ViewRecord.FilterOverrides(_context, _view));
        configuration.Member(nameof(View.GetFilterVisibility)).Resolve(() => (object)ViewRecord.FilterVisibility(_context, _view));
        configuration.Member(nameof(View.GetIsFilterEnabled)).Resolve(() => (object)ViewRecord.FiltersEnabled(_context, _view));
        configuration.Member(nameof(View.GetWorksetVisibility)).Resolve(() => (object)ViewRecord.WorksetVisibilities(_context, _view));
        configuration.Member(nameof(View.GetColorFillSchemeId)).Resolve(() => (object)ViewRecord.ColorFillSchemes(_context, _view));
#if REVIT2024_OR_GREATER
        configuration.Member(nameof(View.GetLinkOverrides)).Resolve(() => (object)ViewRecord.LinkOverrides(_context, _view));
#endif

        // Denied, and so not read, unless the scope manifest asks for them.
        configuration.Member(nameof(View.GetElementOverrides)).Resolve(() => (object)OptionalReads.ElementOverrides(_context, _view));
        if (!OptionalReads.CanShowElements(_context, _view))
            return;
        configuration.Extension(ElementsInView).Register(() => (object)OptionalReads.ElementsInView(_context, _view));
        configuration.Extension(HiddenElements).Register(() => (object)OptionalReads.HiddenElements(_context, _view));
    }
}

/// <summary>sRvt's own. The cells, denied and so not read unless the scope manifest asks for them.</summary>
internal sealed class TableViewDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly TableView _table;

    public TableViewDescriptor(TableView table)
    {
        _table = table;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(TableView.GetCellText)).Resolve(() => (object)OptionalReads.Cells(_table));
    }
}

/// <summary>sRvt's own. How a level, a grid or a reference plane is drawn in the views (<see cref="DatumRecord"/>).</summary>
internal sealed class DatumPlaneDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly DatumRecord _record;

    public DatumPlaneDescriptor(DatumPlane datum, CaptureContext context)
    {
        _record = new DatumRecord(context, datum);
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(DatumPlane.GetDatumExtentTypeInView)).Resolve(() => (object)_record.Extents());
        configuration.Member(nameof(DatumPlane.GetCurvesInView)).Resolve(() => (object)_record.Curves());
        configuration.Member(nameof(DatumPlane.IsBubbleVisibleInView)).Resolve(() => (object)_record.Bubbles());
        configuration.Member(nameof(DatumPlane.GetLeader)).Resolve(() => (object)_record.Leaders());
    }
}

/// <summary>sRvt's own. The level and the offset of each plane.</summary>
internal sealed class PlanViewRangeDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly PlanViewRange _range;
    private readonly CaptureContext _context;

    public PlanViewRangeDescriptor(PlanViewRange range, CaptureContext context)
    {
        _range = range;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(PlanViewRange.GetLevelId)).Resolve(() => (object)ArgumentRecord.RangeLevels(_context, _range));
        configuration.Member(nameof(PlanViewRange.GetOffset)).Resolve(() => (object)ArgumentRecord.RangeOffsets(_range));
    }
}

/// <summary>sRvt's own. The parts of a split crop. The scope manifest reads them only where the crop is split.</summary>
internal sealed class ViewCropDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly ViewCropRegionShapeManager _crop;
    private readonly CaptureContext _context;

    public ViewCropDescriptor(ViewCropRegionShapeManager crop, CaptureContext context)
    {
        _crop = crop;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(ViewCropRegionShapeManager.GetSplitRegionMinimum)).Resolve(() =>
            (object)ArgumentRecord.CropParts(_crop, i => ValueNode.FromDouble(_crop.GetSplitRegionMinimum(i))));
        configuration.Member(nameof(ViewCropRegionShapeManager.GetSplitRegionMaximum)).Resolve(() =>
            (object)ArgumentRecord.CropParts(_crop, i => ValueNode.FromDouble(_crop.GetSplitRegionMaximum(i))));
        configuration.Member(nameof(ViewCropRegionShapeManager.GetSplitRegionOffset)).Resolve(() =>
            (object)ArgumentRecord.CropParts(_crop, i => _context.Encode(_crop.GetSplitRegionOffset(i))));
    }
}

/// <summary>sRvt's own. How the filter shows each phase status.</summary>
internal sealed class PhaseFilterDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly PhaseFilter _filter;
    private readonly CaptureContext _context;

    public PhaseFilterDescriptor(PhaseFilter filter, CaptureContext context)
    {
        _filter = filter;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(PhaseFilter.GetPhaseStatusPresentation)).Resolve(() => (object)ArgumentRecord.Presentations(_context, _filter));
    }
}

/// <summary>sRvt's own. What bounds a room, a space or an area.</summary>
internal sealed class SpatialElementDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly SpatialElement _space;
    private readonly CaptureContext _context;

    public SpatialElementDescriptor(SpatialElement space, CaptureContext context)
    {
        _space = space;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(SpatialElement.GetBoundarySegments)).Resolve(() => (object)ArgumentRecord.Boundary(_context, _space));
    }
}

/// <summary>sRvt's own. The rules by group.</summary>
internal sealed class RoutingPreferenceManagerDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly RoutingPreferenceManager _manager;
    private readonly CaptureContext _context;

    public RoutingPreferenceManagerDescriptor(RoutingPreferenceManager manager, CaptureContext context)
    {
        _manager = manager;
        _context = context;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(RoutingPreferenceManager.GetRule)).Resolve(() => (object)ArgumentRecord.RoutingRules(_context, _manager));
    }
}

/// <summary>sRvt's own. The criteria of a rule. The way back to the manager would walk every rule again for each rule.</summary>
internal sealed class RoutingPreferenceRuleDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly RoutingPreferenceRule _rule;

    public RoutingPreferenceRuleDescriptor(RoutingPreferenceRule rule)
    {
        _rule = rule;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(RoutingPreferenceRule.RoutingPreferenceManager)).Disable();
        configuration.Member(nameof(RoutingPreferenceRule.GetCriterion)).Resolve(() =>
            (object)Enumerable.Range(0, _rule.NumberOfCriteria).Select(i => _rule.GetCriterion(i)).ToList());
    }
}
