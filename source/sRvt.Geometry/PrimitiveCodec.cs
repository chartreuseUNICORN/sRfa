using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Capture.Project;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Binding;
using sRvt.Reflection.Walker;

namespace sRvt.Geometry;

/// <summary>
/// Any curve, surface, point or polyline to a <see cref="PrimitiveDef"/> by reflection, and back
/// through <see cref="ObjectBinder"/>. Not thread-safe.
/// </summary>
internal sealed class PrimitiveCodec
{
    private readonly ObjectWalker _walker;
    private readonly ObjectBinder _binder;

    /// <param name="exceptionMessages">See <see cref="GeometryReadOptions.ExceptionMessages"/>.</param>
    /// <param name="doubleZeroed">See <see cref="GeometryReadOptions.DoubleZeroed"/>.</param>
    public PrimitiveCodec(bool exceptionMessages = true, Action<string>? doubleZeroed = null)
    {
        var options = new WalkerOptions
        {
            // Splines have as many points as they have; a cut-off list could not be rebuilt.
            MaxCollectionSize = 1_000_000,
            DoubleZeroed = doubleZeroed,
            TypeResolver = (value, level) => level == typeof(Curve) ? new CurveEnds((Curve)value!) : null!,
            DeterminismDenyList = new HashSet<string>(GeometryCatalog.Denied, StringComparer.Ordinal)
        };
        // No id is part of a shape.
        options.Converters.Add(new RevitValueConverter(_ => ValueNode.Denied(ValueReasons.Unsupported)));
        _walker = new ObjectWalker(options);
        _binder = new ObjectBinder(new BinderOptions(ReadNode, ResolveType)
        {
            Catalog = GeometryCatalog.Create(),
            ExceptionMessages = exceptionMessages,
            // The walker above reads a bool property as it is: no converter or descriptor gives one.
            QuickReject = true
        });
    }

    /// <summary>What became of every primitive recreated so far, by recorded type name.</summary>
    public IReadOnlyDictionary<string, BindingTally> Tallies => _binder.Tallies;

    /// <summary>What the binder did, for a profile.</summary>
    public BinderCounts Counts
    {
        get => _binder.Counts;
        set => _binder.Counts = value;
    }

    /// <summary>The object's type and every member policy allows and that did not throw.</summary>
    public PrimitiveDef Read(object value)
    {
        var node = ReadNode(value);
        if (node.Kind != ValueKinds.Object)
            throw new InvalidOperationException($"{value.GetType().FullName} reads as {node.Kind}.");
        return new PrimitiveDef { Type = node.TypeName, Members = node.Members! };
    }

    public ValueNode ReadNode(object value)
    {
        var node = _walker.Walk(value);
        Prune(node);
        return node;
    }

    /// <summary>Recreate the recorded object. Does not throw.</summary>
    /// <param name="converted">Take the catalog's conversion where there is one.</param>
    public BindingResult Create(PrimitiveDef primitive, bool converted = false)
    {
        var node = ValueNode.FromObject(primitive.Type ?? "", primitive.Members);
        return converted && HasConversion(primitive) ? _binder.CreateConverted(node) : _binder.Create(node);
    }

    public BindingResult Create(ValueNode node) => _binder.Create(node);

    public bool HasConversion(PrimitiveDef primitive) => _binder.HasConversion(primitive.Type);

    /// <summary>Drops members that are denied or threw, and those left with nothing by it. List items stay, as their positions count.</summary>
    private static void Prune(ValueNode node)
    {
        foreach (var children in new[] { node.Members, node.Entries })
        {
            if (children is null)
                continue;

            foreach (var name in children.Keys.ToList())
            {
                var child = children[name];
                var size = (child.Members ?? child.Entries)?.Count;
                Prune(child);
                if (child.Kind is ValueKinds.Denied or ValueKinds.Error || (size > 0 && (child.Members ?? child.Entries)!.Count == 0))
                    children.Remove(name);
            }
        }

        foreach (var item in node.Items ?? new List<ValueNode>())
            Prune(item);
    }

    /// <summary>A recorded name may come from a file, so nothing but Revit's own value types is created from one.</summary>
    /// <remarks>Asked about ten times for each curve the binder makes; the answer depends on the name alone.</remarks>
    private Type? ResolveType(string name)
    {
        if (_types.TryGetValue(name, out var known))
            return known;

        var type = typeof(XYZ).Assembly.GetType(name);
        return _types[name] = type is null || type.Namespace != typeof(XYZ).Namespace || typeof(Element).IsAssignableFrom(type) ? null : type;
    }

    private readonly Dictionary<string, Type?> _types = new(StringComparer.Ordinal);

    /// <summary>The two members of a curve that take an index, for every curve type.</summary>
    private sealed class CurveEnds : Descriptor, IDescriptorConfigurator
    {
        private readonly Curve _curve;

        public CurveEnds(Curve curve)
        {
            _curve = curve;
        }

        public void Configure(IMemberConfigurator configuration)
        {
            configuration.Member(nameof(Curve.GetEndPoint)).Resolve(() => Both(i => _curve.GetEndPoint(i)));
            configuration.Member(nameof(Curve.GetEndParameter)).Resolve(() => Both(i => _curve.GetEndParameter(i)));
        }

        private IVariant Both(Func<int, object> read)
        {
            // Both throw for an unbound curve, and every curve the binder makes through
            // Line.CreateUnbound is read once unbound. An error is pruned, so its text never reaches a record.
            var bound = _curve.IsBound;
            var ends = Variants.Values<object>(2);
            for (var i = 0; i < 2; i++)
            {
                object value;
                try
                {
                    value = bound ? read(i) : ValueNode.Error(typeof(InvalidOperationException).FullName!);
                }
                catch (Exception exception)
                {
                    // An unbound curve has no ends.
                    value = ValueNode.Error(exception.GetType().FullName ?? exception.GetType().Name);
                }

                ends.Add(value, i == 0 ? "0" : "1");
            }

            return ends.Consume();
        }
    }
}
