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
            return new ElementDescriptor(element);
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
/// sRvt's own. <see cref="Element"/>-level policy: the document is never walked, and the
/// parameter collections are disabled because parameters are captured as the node's own
/// <c>parameters</c> list (docs/PROJECT-CAPTURE-PLAN.md, "Parameters").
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

    public ElementDescriptor(Element element)
    {
        _element = element;
    }

    public void Configure(IMemberConfigurator configuration)
    {
        configuration.Member(nameof(Element.Document)).Disable();
        configuration.Member(nameof(Element.Parameters)).Disable();
        configuration.Member(nameof(Element.ParametersMap)).Disable();
        configuration.Member(nameof(Element.GetOrderedParameters)).Disable();

        if (!IsExternalFileReference())
        {
            configuration.Member(nameof(Element.GetExternalFileReference)).Disable();
            configuration.Member(nameof(Element.GetExternalResourceReferences)).Disable();
            // A string, not nameof: Revit 2022's Element has no GetExternalResourceReferencesExpanded.
            configuration.Member("GetExternalResourceReferencesExpanded").Disable();
        }

        // A string, not nameof, which C# does not allow for a property with a parameter and a name.
        configuration.Member("BoundingBox").Resolve(ReadBoundingBox);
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
