using System.IO;
using RevitFamily.Legacy;
using RevitFamily.Serialization;

namespace RevitFamily.Compare.Tests;

/// <summary>
/// The same <c>.rfa</c>, captured by two independently written extractors, diffed against each other.
/// </summary>
/// <remarks>
/// <para>
/// <c>ME_SingleDuctTerminalUnit_R24</c> is the anchor family: FamilyDiff captured it to
/// <c>.famref.json</c>, and <c>RevitFamily.Addin</c> captured it to canonical v1 from a live Revit
/// 2024 session. Neither tool's authors saw the other's code. Where they agree, the agreement is
/// evidence about Revit rather than about either implementation — which is the strongest thing this
/// suite can say about the extraction being right.
/// </para>
/// <para>
/// Where they disagree, the disagreement is <b>known and one-directional</b>: the add-in's reader is
/// deliberately partial and says so in three warnings it carries. These tests pin both halves, so a
/// future change to that reader either keeps the agreement or fails here.
/// </para>
/// </remarks>
public class CrossToolCaptureTests
{
    private static FamilyReference ReadFamRef() =>
        FamRefReader.ReadFile(Fixture("FamRef", "ME_SingleDuctTerminalUnit_R24.famref.json"));

    private static FamilyReference ReadCapture() =>
        CanonicalJson.ReadFile<FamilyReference>(
            Fixture("Capture", "ME_SingleDuctTerminalUnit_R24.family.json"));

    private static string Fixture(string folder, string fileName)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "TestData", folder, fileName);
        File.Exists(path).Should().BeTrue(
            "the linked fixture must reach the output directory, or this class would be asserting "
            + "against files that are not there");
        return path;
    }

    /// <summary>
    /// The headline result: both tools found exactly the same 55 parameters, by name, with no
    /// difference in either direction. Asserted as set equality rather than as a count, because two
    /// tools finding 55 different parameters each would satisfy a count and prove nothing.
    /// </summary>
    [Fact]
    public void BothTools_FindTheSameParameters()
    {
        var fromFamRef = ReadFamRef().Parameters.Select(p => p.Name).ToList();
        var fromCapture = ReadCapture().Parameters.Select(p => p.Name).ToList();

        fromCapture.Should().HaveCount(55);
        fromCapture.Should().BeEquivalentTo(fromFamRef,
            "two independently written extractors reading the same .rfa must agree on the "
            + "parameter set, or at least one of them is wrong about the family");
    }

    /// <summary>
    /// Types agree too — both tools see the family's two types.
    /// </summary>
    [Fact]
    public void BothTools_FindTheSameTypes()
    {
        var fromFamRef = ReadFamRef().Types.Select(t => t.Name).ToList();
        var fromCapture = ReadCapture().Types.Select(t => t.Name).ToList();

        fromCapture.Should().HaveCount(2);
        fromCapture.Should().BeEquivalentTo(fromFamRef);
    }

    /// <summary>
    /// The known divergence, stated precisely. FamilyDiff records every element category; the
    /// add-in's reader records connectors only. The famref side is therefore a strict superset here,
    /// and the difference is coverage rather than disagreement.
    /// </summary>
    [Fact]
    public void TheElementGap_IsExactlyWhatTheCaptureWarnsAbout()
    {
        FamilyReference famref = ReadFamRef();
        FamilyReference capture = ReadCapture();

        capture.Elements.Should().OnlyContain(e => e.Category == "Connector");
        famref.Elements.Should().Contain(e => e.Category != "Connector",
            "the famref capture covers categories the add-in's reader does not read yet");

        famref.Elements.Count.Should().BeGreaterThan(capture.Elements.Count);
        capture.Dimensions.Should().BeEmpty();
        famref.Dimensions.Should().NotBeEmpty();

        capture.Warnings.Should().Contain(w => w.Contains("Elements contains connectors only"));
        capture.Warnings.Should().Contain(w => w.Contains("Dimensions is empty"));
    }

    /// <summary>
    /// Diffing the partial capture against the fuller one reports the gap as removals rather than
    /// hiding it — the same decision recorded for the v1-to-v4 case in
    /// <see cref="RealCaptureDiffTests.V1ToV4_ReportsTheCoverageGapAsAdditions"/>.
    /// </summary>
    /// <remarks>
    /// This is precisely the comparison the capture's third warning tells you not to interpret as
    /// deletions. The test exists to prove the engine <i>surfaces</i> the difference — reading it
    /// correctly is the human's job, and the warning travelling inside the file is what makes that
    /// possible.
    /// </remarks>
    [Fact]
    public void DiffingTheFullerCaptureAgainstThePartialOne_SurfacesTheGap()
    {
        FamilyDiffResult result = FamilyDiffEngine.Compare(ReadFamRef(), ReadCapture());

        result.HasChanges.Should().BeTrue();
        result.ElementDiffs.Should().Contain(e => e.Kind == RowChangeKind.Removed,
            "elements the partial reader never read must show up, not be silently dropped");
        result.RelationDiffs.Should().NotBeEmpty()
            .And.OnlyContain(r => r.Kind == RowChangeKind.Removed);
    }

    /// <summary>
    /// The result this whole class exists for. Set aside the coverage gap — the elements and
    /// dimensions one tool reads and the other does not — and the two captures are
    /// <b>indistinguishable</b>: 55 parameter rows, every one unchanged, not a single differing cell
    /// across either family type.
    /// </summary>
    /// <remarks>
    /// Agreeing on parameter <i>names</i> would already be meaningful. This is agreement on every
    /// name, every per-type value, and every definition field, reached by two codebases that share
    /// nothing but the Revit API and the family they read. Whatever else is uncertain about this
    /// library, the parameter extraction is not guesswork.
    /// </remarks>
    [Fact]
    public void WithTheCoverageGapSetAside_TheTwoCapturesAreIndistinguishable()
    {
        FamilyReference famref = ReadFamRef();
        FamilyReference capture = ReadCapture();

        foreach (FamilyReference side in new[] { famref, capture })
        {
            side.Elements.Clear();
            side.Dimensions.Clear();
        }

        FamilyDiffResult result = FamilyDiffEngine.Compare(famref, capture);

        result.HasChanges.Should().BeFalse(
            "two independently written extractors read the same .rfa; once the known coverage gap "
            + "is removed there is nothing left for them to disagree about");
        result.ToDisplayText().Should().Be("No differences.");

        result.Rows.Should().HaveCount(55);
        result.Rows.Should().OnlyContain(r => r.Kind == RowChangeKind.Unchanged);
        result.Rows.SelectMany(r => r.Cells.Values)
              .Should().OnlyContain(c => c.Kind == CellChangeKind.Unchanged);

        result.AddedTypes.Should().BeEmpty();
        result.RemovedTypes.Should().BeEmpty();
    }
}
