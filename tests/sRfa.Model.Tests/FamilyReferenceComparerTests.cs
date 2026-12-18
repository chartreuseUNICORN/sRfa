using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace sRfa.Model.Tests;

/// <summary>
/// The comparer is the oracle every round-trip assertion in this library leans on, so it is
/// tested before it is trusted. A comparer that quietly ignores a member would make
/// <c>Deserialize(Serialize(x)) == x</c> pass while the serializer dropped that member on the
/// floor — the round-trip test would be green and meaningless.
/// </summary>
public class FamilyReferenceComparerTests
{
    private static readonly FamilyReferenceComparer Comparer = FamilyReferenceComparer.Instance;

    public static TheoryData<string> MutationCases
    {
        get
        {
            var data = new TheoryData<string>();
            foreach (var key in SampleFamily.Mutations.Keys)
            {
                data.Add(key);
            }

            return data;
        }
    }

    [Fact]
    public void A_model_equals_itself()
    {
        var model = SampleFamily.Populated();

        Comparer.Equals(model, model).Should().BeTrue();
    }

    [Fact]
    public void Two_independently_built_identical_models_are_equal()
    {
        var a = SampleFamily.Populated();
        var b = SampleFamily.Populated();

        // Reference equality would also make this pass, so confirm they really are two objects.
        ReferenceEquals(a, b).Should().BeFalse();
        Comparer.Equals(a, b).Should().BeTrue();
        Comparer.GetHashCode(a).Should().Be(Comparer.GetHashCode(b),
            "equal models must hash equally or the comparer is unusable in a dictionary or set");
    }

    /// <summary>
    /// One case per member of every schema v1 type. If the comparer stops looking at a member,
    /// exactly one of these turns red and names it.
    /// </summary>
    [Theory]
    [MemberData(nameof(MutationCases))]
    public void Changing_any_single_member_breaks_equality(string member)
    {
        var original = SampleFamily.Populated();
        var mutated = SampleFamily.Populated();

        SampleFamily.Mutations[member](mutated);

        Comparer.Equals(original, mutated).Should().BeFalse(
            $"the comparer must notice a change to {member}");
    }

    /// <summary>
    /// Keeps the mutation set honest as the schema grows. Adding a property to any v1 type
    /// without adding a mutation case for it fails here, rather than silently weakening every
    /// round-trip test in the suite.
    /// </summary>
    [Fact]
    public void Every_model_property_has_a_mutation_case()
    {
        var declared = SampleFamily.ModelTypes
            .SelectMany(type => type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => $"{type.Name}.{property.Name}"))
            .ToList();

        declared.Should().BeEquivalentTo(SampleFamily.Mutations.Keys,
            "every schema v1 property needs a mutation case proving the comparer inspects it");
    }

    [Fact]
    public void Nulls_compare_as_expected()
    {
        Comparer.Equals(null, null).Should().BeTrue();
        Comparer.Equals(SampleFamily.Populated(), null).Should().BeFalse();
        Comparer.Equals(null, SampleFamily.Populated()).Should().BeFalse();
    }

    /// <summary>
    /// <c>-0.0 == 0.0</c> is true in IEEE arithmetic; the comparer still tells them apart by bit
    /// pattern. The writer now prints both as "0" (cross-runtime determinism), so this is the one
    /// place the comparer is deliberately stricter than the bytes — strict-but-safe for an oracle.
    /// </summary>
    [Fact]
    public void Negative_zero_differs_from_positive_zero()
    {
        var a = SampleFamily.Populated();
        var b = SampleFamily.Populated();

        a.Types[0].Values["Width"].AsDouble = 0.0;
        b.Types[0].Values["Width"].AsDouble = -0.0;

        (0.0 == -0.0).Should().BeTrue("this test is only interesting because IEEE says they are equal");
        Comparer.Equals(a, b).Should().BeFalse("the comparer compares bit patterns");
    }

    /// <summary>
    /// Kind decides whether the writer emits "Z" or a numeric offset, so it is part of the value
    /// as far as byte identity is concerned.
    /// </summary>
    [Fact]
    public void DateTime_kind_is_part_of_the_comparison()
    {
        var a = SampleFamily.Populated();
        var b = SampleFamily.Populated();

        b.CapturedUtc = DateTime.SpecifyKind(a.CapturedUtc!.Value, DateTimeKind.Unspecified);

        b.CapturedUtc!.Value.Ticks.Should().Be(a.CapturedUtc.Value.Ticks, "only the kind differs");
        Comparer.Equals(a, b).Should().BeFalse();
    }

    /// <summary>
    /// The canonical writer sorts every object's keys, so a dictionary's insertion order cannot
    /// survive a round trip. Treating it as significant would fail every round-trip assertion.
    /// </summary>
    [Fact]
    public void Dictionary_insertion_order_is_ignored()
    {
        var a = SampleFamily.Populated();
        var b = SampleFamily.Populated();

        a.Elements[0].Values.Keys.Should().HaveCountGreaterThan(1);

        var reversed = new Dictionary<string, ParameterValue>();
        foreach (var kvp in b.Elements[0].Values.Reverse())
        {
            reversed[kvp.Key] = kvp.Value;
        }

        b.Elements[0].Values = reversed;

        b.Elements[0].Values.Keys.Should().NotEqual(a.Elements[0].Values.Keys,
            "the point of the test is that the two dictionaries enumerate differently");
        Comparer.Equals(a, b).Should().BeTrue();
    }

    /// <summary>
    /// Lists are the opposite case: array order is preserved verbatim by the canonical format, so
    /// reordering one is a real difference.
    /// </summary>
    [Fact]
    public void List_order_is_significant()
    {
        var a = SampleFamily.Populated();
        var b = SampleFamily.Populated();

        a.Warnings.Add("second warning");
        b.Warnings.Add("second warning");
        b.Warnings.Reverse();

        Comparer.Equals(a, b).Should().BeFalse();
    }

    /// <summary>
    /// Legacy files carry explicit <c>null</c> in slots later schemas made mandatory, and
    /// System.Text.Json will place those nulls inside lists and dictionaries. A comparer that
    /// throws on the data the legacy readers exist to accept would be useless for testing them.
    /// </summary>
    [Fact]
    public void Null_entries_inside_collections_do_not_throw()
    {
        var a = SampleFamily.Populated();
        var b = SampleFamily.Populated();

        a.Parameters.Add(null!);
        b.Parameters.Add(null!);
        a.Types[0].Values["Nulled"] = null!;
        b.Types[0].Values["Nulled"] = null!;

        Comparer.Equals(a, b).Should().BeTrue();

        b.Parameters[b.Parameters.Count - 1] = new ParameterDef { Name = "NotNull" };
        Comparer.Equals(a, b).Should().BeFalse();
    }

    [Fact]
    public void GetHashCode_rejects_null()
    {
        var act = () => Comparer.GetHashCode(null!);

        act.Should().Throw<ArgumentNullException>();
    }
}
