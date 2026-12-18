using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace sRvt.Model.Tests;

/// <summary>
/// The capture comparer is the oracle for every capture round-trip assertion, so it is tested
/// before it is trusted — the same suite <see cref="FamilyReferenceComparerTests"/> runs.
/// </summary>
public class DocumentCaptureComparerTests
{
    private static readonly DocumentCaptureComparer Comparer = DocumentCaptureComparer.Instance;

    public static TheoryData<string> MutationCases
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var key in SampleCapture.Mutations.Keys)
            {
                data.Add(key);
            }

            return data;
        }
    }

    [Fact]
    public void A_capture_equals_itself()
    {
        var capture = SampleCapture.Populated();

        Comparer.Equals(capture, capture).Should().BeTrue();
    }

    [Fact]
    public void Two_independently_built_identical_captures_are_equal()
    {
        var a = SampleCapture.Populated();
        var b = SampleCapture.Populated();

        ReferenceEquals(a, b).Should().BeFalse();
        Comparer.Equals(a, b).Should().BeTrue();
        Comparer.GetHashCode(a).Should().Be(Comparer.GetHashCode(b));
    }

    /// <summary>One case per member of every envelope type, including every <see cref="ValueNode"/> slot.</summary>
    [Theory]
    [MemberData(nameof(MutationCases))]
    public void Changing_any_single_member_breaks_equality(string member)
    {
        var original = SampleCapture.Populated();
        var mutated = SampleCapture.Populated();

        SampleCapture.Mutations[member](mutated);

        Comparer.Equals(original, mutated).Should().BeFalse(
            $"the comparer must notice a change to {member}");
    }

    [Fact]
    public void Every_model_property_has_a_mutation_case()
    {
        var declared = SampleCapture.ModelTypes
            .SelectMany(type => type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToList();

        declared.Should().BeEquivalentTo(SampleCapture.Mutations.Keys,
            "every envelope property needs a mutation case proving the comparer inspects it");
    }

    [Fact]
    public void Nulls_compare_as_expected()
    {
        Comparer.Equals(null, null).Should().BeTrue();
        Comparer.Equals(SampleCapture.Populated(), null).Should().BeFalse();
        Comparer.Equals(null, SampleCapture.Populated()).Should().BeFalse();
    }

    /// <summary>
    /// CapturedUtc is compared, not ignored, because <see cref="FamilyReferenceComparer"/> compares
    /// its equivalent: the oracle answers "same bytes", and the timestamp is bytes. Kind included.
    /// </summary>
    [Fact]
    public void CapturedUtc_and_its_kind_are_part_of_the_comparison()
    {
        var a = SampleCapture.Populated();
        var b = SampleCapture.Populated();

        b.CapturedUtc = DateTime.SpecifyKind(a.CapturedUtc!.Value, DateTimeKind.Unspecified);

        Comparer.Equals(a, b).Should().BeFalse();
    }

    [Fact]
    public void Node_and_member_insertion_order_is_ignored()
    {
        var a = SampleCapture.Populated();
        var b = SampleCapture.Populated();

        b.Nodes = b.Nodes.Reverse().ToDictionary(kvp => kvp.Key, kvp => kvp.Value);
        var wall = b.Nodes[SampleCapture.WallId];
        wall.Members = wall.Members.Reverse().ToDictionary(kvp => kvp.Key, kvp => kvp.Value);

        b.Nodes.Keys.Should().NotEqual(a.Nodes.Keys, "the two dictionaries must enumerate differently");
        Comparer.Equals(a, b).Should().BeTrue();
    }

    [Fact]
    public void Ordered_list_order_is_significant()
    {
        var a = SampleCapture.Populated();
        var b = SampleCapture.Populated();

        b.Nodes[SampleCapture.WallId].Members["Layers"].Items!.Reverse();

        Comparer.Equals(a, b).Should().BeFalse();
    }

    [Fact]
    public void Parameter_order_is_significant()
    {
        var a = SampleCapture.Populated();
        var b = SampleCapture.Populated();

        b.Nodes[SampleCapture.WallId].Parameters.Reverse();

        Comparer.Equals(a, b).Should().BeFalse();
    }

    [Fact]
    public void Null_entries_inside_collections_do_not_throw()
    {
        var a = SampleCapture.Populated();
        var b = SampleCapture.Populated();

        a.Nodes["nulled"] = null!;
        b.Nodes["nulled"] = null!;
        a.Nodes[SampleCapture.WallId].Members["Layers"].Items!.Add(null!);
        b.Nodes[SampleCapture.WallId].Members["Layers"].Items!.Add(null!);

        Comparer.Equals(a, b).Should().BeTrue();

        b.Nodes["nulled"] = new Node();
        Comparer.Equals(a, b).Should().BeFalse();
    }

    [Fact]
    public void GetHashCode_rejects_null()
    {
        var act = () => Comparer.GetHashCode(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
