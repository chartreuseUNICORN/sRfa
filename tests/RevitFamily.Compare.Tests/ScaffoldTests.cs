namespace RevitFamily.Compare.Tests;

/// <summary>
/// Proves the harness is wired before any engine code exists: this project resolves
/// RevitFamily.Compare, and the schema v1 model reaches it transitively through Compare's
/// project reference rather than needing a direct reference of its own. Replaced by the
/// migrated diff coverage as the engine lands.
/// </summary>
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
