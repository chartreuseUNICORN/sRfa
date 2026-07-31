namespace sRfa.Compare.Tests;

/// <summary>Proves this project resolves sRfa.Compare and its transitive model reference.</summary>
public class ScaffoldTests
{
    [Fact]
    public void Model_types_are_reachable_through_the_compare_reference()
    {
        var family = new FamilyReference { FamilyName = "scaffold" };

        family.SchemaVersion.Should().Be(SchemaVersions.Current);
        family.Parameters.Should().BeEmpty();
    }
}
