using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Binding;
using sRvt.Reflection.Walker;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>
/// <see cref="BinderOptions.QuickReject"/> leaves out a read-back and changes nothing else: the same factory,
/// object, doubts and problem text as without it.
/// </summary>
public class QuickRejectTests
{
    public sealed class Vec(double x, double y)
    {
        public double X { get; } = x;
        public double Y { get; } = y;
    }

    /// <summary>Like a Revit curve: made unbound, bound afterwards, and its ends throw while it is unbound.</summary>
    public abstract class Span
    {
        private double _start = double.NegativeInfinity;
        private double _end = double.PositiveInfinity;

        public bool IsBound => !double.IsInfinity(_start);

        public double GetEnd(int index) => IsBound ? index == 0 ? _start : _end : throw new InvalidOperationException("unbound");

        public void Bound(double start, double end)
        {
            if (end <= start)
                throw new InvalidOperationException("The end is before the start.");
            (_start, _end) = (start, end);
        }
    }

    public sealed class Ray : Span
    {
        private Ray(Vec origin, Vec direction) => (Origin, Direction) = (origin, direction);

        public Vec Origin { get; }
        public Vec Direction { get; }

        public static Ray Unbound(Vec origin, Vec direction) => new(origin, direction);
    }

    /// <summary>Its flag throws, so it tells nothing and the read-back decides.</summary>
    public sealed class Moody : Span
    {
        private Moody(Vec origin) => Origin = origin;

        public Vec Origin { get; }
        public bool IsShy => throw new InvalidOperationException("shy");

        public static Moody Unbound(Vec origin) => new(origin);
    }

    private sealed class SpanDescriptor(Span span) : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration) =>
            configuration.Member(nameof(Span.GetEnd)).Resolve(() =>
            {
                var ends = Variants.Values<object>(2);
                for (var i = 0; i < 2; i++)
                    ends.Add(span.IsBound ? span.GetEnd(i) : ValueNode.Error("unbound"), i == 0 ? "0" : "1");
                return ends.Consume();
            });
    }

    private static readonly ObjectWalker Walker = new(new WalkerOptions
    {
        TypeResolver = (value, level) => level == typeof(Span) ? new SpanDescriptor((Span)value!) : null!
    });

    /// <summary>As the geometry codec reads: errors left out.</summary>
    private static ValueNode Read(object value)
    {
        var node = Walker.Walk(value);
        Prune(node);
        return node;

        static void Prune(ValueNode node)
        {
            foreach (var children in new[] { node.Members, node.Entries })
            {
                if (children is null)
                    continue;
                foreach (var name in children.Keys.ToList())
                {
                    Prune(children[name]);
                    if (children[name].Kind is ValueKinds.Error || children[name].Members is { Count: 0 } || children[name].Entries is { Count: 0 })
                        children.Remove(name);
                }
            }
        }
    }

    private static ObjectBinder Binder(bool quick, bool adjust = true)
    {
        var catalog = new BindingCatalog();
        if (adjust)
            catalog.Adjustments[typeof(Span).FullName!] = new BindingAdjustment(nameof(Span.Bound), "GetEnd/0", "GetEnd/1");
        return new ObjectBinder(new BinderOptions(Read, name => typeof(QuickRejectTests).Assembly.GetType(name)) { Catalog = catalog, QuickReject = quick });
    }

    private static Span Bounded(Span span, double start, double end)
    {
        span.Bound(start, end);
        return span;
    }

    private static ValueNode WithEnds(ValueNode record, double start, double end)
    {
        record.Members![nameof(Span.GetEnd)] = ValueNode.FromMap(new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        {
            ["0"] = ValueNode.FromDouble(start),
            ["1"] = ValueNode.FromDouble(end)
        });
        return record;
    }

    public static IEnumerable<object[]> Records()
    {
        // Bound: the unbound object contradicts IsBound, and the adjustment makes it match.
        yield return new object[] { "bound", Read(Bounded(Ray.Unbound(new Vec(1, 2), new Vec(0, 1)), 0.5, 3)) };
        // Unbound: nothing contradicts the record, so it is read back first, as before.
        yield return new object[] { "unbound", Read(Ray.Unbound(new Vec(1, 2), new Vec(0, 1))) };
        // The adjustment throws: the same exception text.
        yield return new object[] { "ends reversed", WithEnds(Read(Bounded(Ray.Unbound(new Vec(1, 2), new Vec(0, 1)), 0.5, 3)), 3, 0.5) };
        // The adjustment has no argument: the text of the read-back of the unbound object.
        yield return new object[] { "no ends", Without(Read(Bounded(Ray.Unbound(new Vec(1, 2), new Vec(0, 1)), 0.5, 3)), nameof(Span.GetEnd)) };
        // Bound, but another origin: adjusted, and still no match.
        yield return new object[] { "other origin", Changed(Read(Bounded(Ray.Unbound(new Vec(1, 2), new Vec(0, 1)), 0.5, 3))) };
        yield return new object[] { "flag throws", Read(Bounded(Moody.Unbound(new Vec(4, 5)), 1, 2)) };
    }

    private static ValueNode Without(ValueNode record, string member)
    {
        record.Members!.Remove(member);
        return record;
    }

    private static ValueNode Changed(ValueNode record)
    {
        record.Members!["Origin"].Members!["X"] = ValueNode.FromDouble(9);
        return record;
    }

    private static string Describe(BindingResult result) => string.Join("\n",
        result.Factory ?? "-", result.Problem ?? "-", result.Unproven ?? "-", result.Incomplete.ToString(),
        result.Value is null ? "-" : CanonicalJson.Serialize(Read(result.Value)),
        result.Record is null ? "-" : CanonicalJson.Serialize(result.Record));

    [Theory]
    [MemberData(nameof(Records))]
    public void The_result_is_the_same_with_or_without_it(string name, ValueNode record)
    {
        foreach (var adjust in new[] { true, false })
        {
            var slow = Binder(quick: false, adjust).Create(record);
            var quick = Binder(quick: true, adjust).Create(record);
            Describe(quick).Should().Be(Describe(slow), name);
        }
    }

    [Fact]
    public void A_bound_record_is_adjusted_without_reading_the_unbound_object()
    {
        var record = Read(Bounded(Ray.Unbound(new Vec(1, 2), new Vec(0, 1)), 0.5, 3));
        var slow = Binder(quick: false);
        var quick = Binder(quick: true);

        slow.Create(record).Problem.Should().BeNull();
        quick.Create(record).Problem.Should().BeNull();

        // Two vectors, then the ray: read once unbound and once bound, or only bound.
        slow.Counts.ReadBacks.Should().Be(4);
        quick.Counts.ReadBacks.Should().Be(3);
        quick.Counts.ReadsSkipped.Should().Be(1);
        (slow.Counts.Adjusted, quick.Counts.Adjusted).Should().Be((1, 1));
        (quick.Counts.Creates, quick.Counts.Proven, quick.Counts.Nested, quick.Counts.Tried).Should().Be((1, 1, 2, 3));
    }

    [Fact]
    public void Without_an_adjustment_it_reads_back_as_before()
    {
        var record = Read(Bounded(Ray.Unbound(new Vec(1, 2), new Vec(0, 1)), 0.5, 3));
        var quick = Binder(quick: true, adjust: false);

        quick.Create(record).Value.Should().BeNull();
        quick.Counts.ReadsSkipped.Should().Be(0);
        (quick.Counts.Failed, quick.Counts.Rejected).Should().Be((1, 1));
    }
}
