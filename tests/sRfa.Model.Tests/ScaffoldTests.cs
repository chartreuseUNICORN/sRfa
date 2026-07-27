namespace sRfa.Model.Tests;

/// <summary>
/// Proves the harness is wired: the test project resolves the library and the schema
/// constants are what the plan says they are. Replaced by real coverage as the model lands.
/// </summary>
public class ScaffoldTests
{
    [Fact]
    public void Current_schema_version_is_2()
    {
        SchemaVersions.Current.Should().Be(2,
            "v2 is where an empty collection became a positive claim that the family has none of "
            + "that thing, rather than uniformly meaning the reader never looked");
        SchemaVersions.FirstCanonical.Should().Be(1);
    }

    [Fact]
    public void Legacy_format_versions_are_declared()
    {
        SchemaVersions.LegacyFamRefMax.Should().Be(4);
        SchemaVersions.LegacyForgeManifest.Should().Be("0.1.0");
    }
}
