namespace RevitFamily.Compare.Tests;

/// <summary>
/// Pins the relation-signature delimiters.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="FamilyDiffEngine"/> matches unpaired relations in its second pass by a signature
/// built from the relation's Kind and the sorted multiset of its endpoint identities. Those parts
/// are joined with control characters, which is not decoration: a printable separator could occur
/// inside a stable-reference string, and an <b>empty</b> separator makes the signature ambiguous,
/// because concatenation loses the boundaries between identities.
/// </para>
/// <para>
/// FamilyDiff has no test for this. The characters are embedded raw in its source, so they are
/// invisible in an editor and the file reads as binary to grep and diff — porting it to this repo
/// silently replaced them with a space and an empty string, which no other test in the migrated
/// suite would have caught. This class exists so that cannot happen again.
/// </para>
/// </remarks>
public class DelimiterTests
{
    /// <summary>
    /// Two relations whose endpoint identities are <i>different</i> but whose naive concatenation
    /// is <i>identical</i>: "ab" + "c" and "a" + "bc" both flatten to "abc". With a real delimiter
    /// their signatures differ and neither matches the other, so the pair reads as one removed and
    /// one added. With an empty delimiter they collide and the engine pairs two unrelated
    /// relations.
    /// </summary>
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

    /// <summary>
    /// The complementary case: identical endpoint identities under different UniqueIds must still
    /// match on signature, so the delimiter is not simply defeating all pass-2 matching. Without
    /// this, a delimiter bug that made every signature unique would pass the test above.
    /// </summary>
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

    /// <summary>
    /// The Kind is separated from the endpoint list by its own delimiter, so a Kind cannot borrow
    /// characters from the first endpoint identity to impersonate another relation. "Dimension"
    /// + "X" and "DimensionX" + "" differ only in where that boundary falls.
    /// </summary>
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
