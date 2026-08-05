namespace sRfa.Compare.Tests;

/// <summary>
/// Pins the relation-signature delimiters: NUL (0x00) separates the Kind from the endpoint list,
/// SOH (0x01) separates endpoint identities, so concatenation cannot collide two signatures.
/// </summary>
public class DelimiterTests
{
    // "ab"+"c" and "a"+"bc" both flatten to "abc" without a delimiter; with one, the
    // signatures differ and neither relation matches the other.
    [Fact]
    public void Endpoint_identities_that_concatenate_alike_do_not_match()
    {
        var reference = new FamilyReference
        {
            Dimensions =
            {
                Relation("reference-uid", "ab", "c")
            }
        };
        var current = new FamilyReference
        {
            Dimensions =
            {
                Relation("current-uid", "a", "bc")
            }
        };

        var result = FamilyDiffEngine.Compare(reference, current);

        result.RelationDiffs.Should().HaveCount(2,
            "the two relations have different endpoint identities, so neither should match the "
            + "other - a single entry here means the signature delimiter collapsed and the engine "
            + "paired unrelated relations");
        result.RelationDiffs.Select(r => r.Kind).Should().BeEquivalentTo(
            new[] { RowChangeKind.Removed, RowChangeKind.Added });
    }

    [Fact]
    public void Identical_endpoint_identities_match_across_different_unique_ids()
    {
        var reference = new FamilyReference
        {
            Dimensions = { Relation("reference-uid", "ab", "c") }
        };
        var current = new FamilyReference
        {
            Dimensions = { Relation("current-uid", "ab", "c") }
        };

        var result = FamilyDiffEngine.Compare(reference, current);

        result.RelationDiffs.Should().ContainSingle(
            "the endpoint identities are identical, so pass 2 should pair them despite the "
            + "differing UniqueIds")
            .Which.Kind.Should().Be(RowChangeKind.Unchanged);
    }

    [Fact]
    public void Kind_is_delimited_from_the_endpoint_list()
    {
        var reference = new FamilyReference
        {
            Dimensions = { Relation("reference-uid", "X") }
        };
        var current = new FamilyReference
        {
            Dimensions = { Relation("current-uid") }
        };
        current.Dimensions[0].Kind = "DimensionX";

        var result = FamilyDiffEngine.Compare(reference, current);

        result.RelationDiffs.Should().HaveCount(2,
            "'Dimension' with endpoint 'X' must not match kind 'DimensionX' with no endpoints");
    }

    private static DimensionSnapshot Relation(string uniqueId, params string[] endpointRefs)
    {
        var snapshot = new DimensionSnapshot
        {
            UniqueId = uniqueId,
            Kind = "Dimension"
        };
        foreach (string reference in endpointRefs)
        {
            snapshot.Endpoints.Add(new RelationEndpoint { StableReference = reference });
        }
        return snapshot;
    }
}
