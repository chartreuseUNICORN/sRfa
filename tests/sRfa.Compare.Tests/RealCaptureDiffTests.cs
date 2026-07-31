using System.IO;
using sRfa.Legacy;

namespace sRfa.Compare.Tests;

/// <summary>
/// Diffs real captured families, read from disk through <see cref="FamRefReader"/>. Fixtures are
/// linked from <c>sRfa.Model.Tests\TestData\FamRef\</c>.
/// </summary>
public class RealCaptureDiffTests
{
    private const string V4Golden = "ME_SingleDuctTerminalUnit_R24.famref.json";
    private const string V1Golden = "ME_SingleDuctTerminalUnit_R24.0001.famref.json";

    private static FamilyReference Read(string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", "FamRef", fileName);
        File.Exists(path).Should().BeTrue(
            "the linked fixture must reach the output directory, or this class would be asserting "
            + "against files that are not there");
        return FamRefReader.ReadFile(path);
    }

    // The two sides are read separately so they are independent object graphs rather than
    // the same references compared to themselves.
    [Fact]
    public void RealCapture_DiffedAgainstItself_ReportsNoDifferences()
    {
        FamilyReference reference = Read(V4Golden);
        FamilyReference current = Read(V4Golden);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeFalse();
        result.ToDisplayText().Should().Be("No differences.");
        result.AddedTypes.Should().BeEmpty();
        result.RemovedTypes.Should().BeEmpty();
        result.ElementDiffs.Should().OnlyContain(e => !e.HasChanges);
        result.RelationDiffs.Should().OnlyContain(r => !r.HasChanges);
    }

    // The same family captured under famref v1 and under v4; v1 predates element and
    // dimension coverage, so this engine must report the gap as additions rather than
    // suppressing it.
    [Fact]
    public void V1ToV4_ReportsTheCoverageGapAsAdditions()
    {
        FamilyReference reference = Read(V1Golden);
        FamilyReference current = Read(V4Golden);

        reference.Elements.Should().BeEmpty("famref v1 predates element coverage");
        reference.Dimensions.Should().BeEmpty("famref v1 predates dimension coverage");
        current.Elements.Should().NotBeEmpty();
        current.Dimensions.Should().NotBeEmpty();

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        result.ElementDiffs.Should().NotBeEmpty()
            .And.OnlyContain(e => e.Kind == RowChangeKind.Added,
                "nothing on the v1 side can match, so every current element is an addition");
        result.RelationDiffs.Should().NotBeEmpty()
            .And.OnlyContain(r => r.Kind == RowChangeKind.Added);

        result.ElementDiffs.Should().HaveCount(current.Elements.Count);
        result.RelationDiffs.Should().HaveCount(current.Dimensions.Count);
    }

    // Both captures promote to canonical v1 on read, so the declared version of the file on
    // disk is not visible to the engine.
    [Fact]
    public void BothCaptures_PromoteToCanonicalV1_OnRead()
    {
        Read(V1Golden).SchemaVersion.Should().Be(SchemaVersions.Current);
        Read(V4Golden).SchemaVersion.Should().Be(SchemaVersions.Current);
    }

    [Fact]
    public void UnrelatedCaptures_DiffCleanly()
    {
        FamilyReference reference = Read("small.famref.json");
        FamilyReference current = Read("large-many-types.famref.json");

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        result.ToDisplayText().Should().NotBeNullOrEmpty();
        // 1 type on the reference, 25 on the current: the type universe is genuinely disjoint.
        result.AddedTypes.Should().NotBeEmpty();
    }
}
