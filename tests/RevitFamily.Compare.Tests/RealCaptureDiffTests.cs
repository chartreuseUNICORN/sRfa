using System.IO;
using RevitFamily.Legacy;

namespace RevitFamily.Compare.Tests;

/// <summary>
/// Diffs real captured families, read from disk through <see cref="FamRefReader"/>.
/// </summary>
/// <remarks>
/// <para>
/// This class exists because every other test in this project — and every test in FamilyDiff's
/// suite that these were migrated from — constructs its <see cref="FamilyReference"/> graphs in
/// memory. That leaves the reader-to-engine seam completely uncovered, and it is a seam where
/// things genuinely break: the relation-baseline gate this engine dropped would have failed here
/// and nowhere else, because it keyed off a schema version that only a file has and that the
/// reader rewrites on the way in.
/// </para>
/// <para>
/// Fixtures are linked from <c>RevitFamily.Model.Tests\TestData\FamRef\</c>; their provenance is
/// in that directory's README.
/// </para>
/// </remarks>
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

    /// <summary>
    /// The strongest available invariant: a capture diffed against itself reports nothing. It
    /// exercises every matching path — parameters, types, all 76 elements, all 23 relations — over
    /// real data, and any identity, ordering or equality defect in the engine breaks it. The two
    /// sides are read separately so they are independent object graphs rather than the same
    /// references compared to themselves.
    /// </summary>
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

    /// <summary>
    /// The same family captured under famref v1 and under v4. v1 predates element and dimension
    /// coverage entirely, so the v4 side carries 76 elements and 23 relations the v1 side never
    /// recorded.
    /// </summary>
    /// <remarks>
    /// This is the case FamilyDiff suppressed: it read the reference's declared version, concluded
    /// there was no baseline, and reported nothing. This engine reports the additions, per the
    /// decision recorded in docs\PLAN.md phase 2. The assertion is deliberately on the shape of the
    /// output rather than on exact counts — the point is that the coverage gap is <i>visible</i>.
    /// </remarks>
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

    /// <summary>
    /// Both captures promote to canonical v1 on read, so the declared version of the file on disk
    /// is not visible to the engine. Pins the reader half of
    /// <c>RelationDiffTests.SchemaVersion_DoesNotInfluenceTheDiff</c> — that test sets the field
    /// directly, this one proves the reader is what erases it.
    /// </summary>
    [Fact]
    public void BothCaptures_PromoteToCanonicalV1_OnRead()
    {
        Read(V1Golden).SchemaVersion.Should().Be(SchemaVersions.Current);
        Read(V4Golden).SchemaVersion.Should().Be(SchemaVersions.Current);
    }

    /// <summary>
    /// Two different families diff without throwing and report differences throughout. Guards the
    /// paths where nothing matches on either side — a shape the same-family cases never reach.
    /// </summary>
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
