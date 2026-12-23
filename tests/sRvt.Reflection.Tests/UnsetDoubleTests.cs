using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Walker;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

public class UnsetDoubleTests
{
    private const long Negative = unchecked((long)0x8000000000000000);

    private static double Of(long bits) => BitConverter.Int64BitsToDouble(bits);

    private static long Bits(double value) => BitConverter.DoubleToInt64Bits(value);

    [Theory]
    [InlineData(0x0000000000000001)] // the smallest subnormal
    [InlineData(0x0000000000000020)] // 1.58E-322, as Revit gave it
    [InlineData(0x000FFFFFFFFFFFFF)] // the largest
    [InlineData(Negative | 0x0000000000000001)]
    [InlineData(Negative | 0x000FFFFFFFFFFFFF)]
    public void A_subnormal_becomes_plus_0(long bits)
    {
        var told = new List<string>();

        Bits(UnsetDouble.ToZero(Of(bits))).Should().Be(0);
        Bits(UnsetDouble.ToZero(Of(bits), "M", told.Add)).Should().Be(0);
        told.Should().Equal("M");
    }

    [Theory]
    [InlineData(0x0000000000000000)]
    [InlineData(Negative)] // -0.0
    [InlineData(0x0010000000000000)] // the smallest normal, 2.2250738585072014E-308
    [InlineData(Negative | 0x0010000000000000)]
    [InlineData(0x3FF0000000000000)]
    [InlineData(0x7FEFFFFFFFFFFFFF)] // double.MaxValue
    [InlineData(0x7FF0000000000000)] // the infinities
    [InlineData(Negative | 0x7FF0000000000000)]
    [InlineData(0x7FF8000000000000)] // NaN, and two others
    [InlineData(0x7FF8000000000001)]
    [InlineData(Negative | 0x7FF8000000000000)]
    public void Any_other_number_keeps_its_bits(long bits)
    {
        var told = new List<string>();

        Bits(UnsetDouble.ToZero(Of(bits))).Should().Be(bits);
        Bits(UnsetDouble.ToZero(Of(bits), "M", told.Add)).Should().Be(bits);
        told.Should().BeEmpty();
    }

    public sealed class Point
    {
        public double X { get; set; }
    }

    public sealed class Spot
    {
        public double Value { get; set; }
        public double? Maybe { get; set; }
        public double Smallest => Of(0x0010000000000000);
        public Point At { get; set; } = new();
        public List<Point> Path { get; set; } = [];
        public HashSet<double> Group { get; set; } = [];
        public Dictionary<double, double> Map { get; set; } = [];
    }

    /// <summary>As the Revit converter does: a composite the walker does not go into, with a map and a list in it.</summary>
    private sealed class PointConverter : IValueConverter
    {
        public bool TryConvert(object value, [NotNullWhen(true)] out ValueNode? node)
        {
            node = value is Point p
                ? ValueNode.FromObject("Point", new Dictionary<string, ValueNode>
                {
                    ["X"] = ValueNode.FromDouble(p.X),
                    ["Map"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["0"] = ValueNode.FromDouble(p.X) }),
                    ["List"] = ValueNode.FromList([ValueNode.FromDouble(p.X)], ordered: true)
                })
                : null;
            return node is not null;
        }
    }

    private sealed class Boxed(double unset)
    {
        public Point GetBox(object? view) => new() { X = view is null ? unset : 1 };
        public Point Read() => GetBox(null);
    }

    private sealed class BoxedDescriptor(Boxed boxed) : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration) => configuration.Member(nameof(Boxed.GetBox)).Resolve(boxed.Read);
    }

    /// <summary>The box of an element: a member that needs an argument, read by a descriptor and written by a converter.</summary>
    [Fact]
    public void What_a_descriptor_reads_and_a_converter_writes_is_zeroed_under_the_name_of_the_member()
    {
        var told = new List<string>();
        var options = new WalkerOptions
        {
            DoubleZeroed = told.Add,
            TypeResolver = (value, level) => value is Boxed boxed && level == typeof(Boxed) ? new BoxedDescriptor(boxed) : null!
        };
        options.Converters.Add(new PointConverter());

        var node = new ObjectWalker(options).Walk(new Boxed(Of(0x20)));

        node.Members!["GetBox"].Members!["X"].AsDouble.Should().Be(0);
        told.Should().NotBeEmpty().And.OnlyContain(m => m.EndsWith("Boxed.GetBox"));
    }

    private static Spot Read(double unset) => new()
    {
        Value = unset, Maybe = unset, At = new Point { X = unset }, Path = [new Point { X = 1 }, new Point { X = unset }],
        Group = [2, unset], Map = new Dictionary<double, double> { [unset] = unset }
    };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Reads_of_one_unset_value_give_the_same_text_and_only_the_callback_tells(bool converted)
    {
        var told = new List<string>();
        var options = new WalkerOptions { DoubleZeroed = told.Add };
        if (converted)
            options.Converters.Add(new PointConverter());
        var walker = new ObjectWalker(options);

        var real = CanonicalJson.Serialize(walker.Walk(Read(0)));
        told.Should().BeEmpty();

        foreach (var bits in new long[] { 0x20, 0x000001FFFFFFFFFF, Negative | 1 })
            CanonicalJson.Serialize(walker.Walk(Read(Of(bits)))).Should().Be(real);
        real.Should().Contain("2.2250738585072014E-308");

        told.Select(m => m.Substring(m.LastIndexOf('.') + 1)).Distinct().Should().BeEquivalentTo(
            converted ? ["Value", "Maybe", "At", "Path", "Group", "Map"] : new[] { "Value", "Maybe", "X", "Group", "Map" });
        told.Should().OnlyContain(m => m.StartsWith("sRvt.Reflection.Tests.UnsetDoubleTests"));
    }

    [Fact]
    public void A_root_without_a_member_is_told_by_its_type()
    {
        var told = new List<string>();

        new ObjectWalker(new WalkerOptions { DoubleZeroed = told.Add }).Walk(double.Epsilon).AsDouble.Should().Be(0);

        told.Should().Equal("System.Double");
    }
}
