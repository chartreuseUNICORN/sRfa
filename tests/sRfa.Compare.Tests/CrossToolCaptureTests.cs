using System.IO;
using sRfa.Legacy;
using sRfa.Serialization;

namespace sRfa.Compare.Tests;

/// <summary>
/// The same <c>.rfa</c>, captured by two independently written extractors (FamilyDiff's
/// <c>.famref.json</c> and sRfa.Addin's canonical capture), diffed against each other.
/// </summary>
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

    // Both tools found exactly the same 55 parameters, by name.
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

    [Fact]
    public void BothTools_FindTheSameTypes()
    {
        var fromFamRef = ReadFamRef().Types.Select(t => t.Name).ToList();
        var fromCapture = ReadCapture().Types.Select(t => t.Name).ToList();

        fromCapture.Should().HaveCount(2);
        fromCapture.Should().BeEquivalentTo(fromFamRef);
    }

    // The known coverage divergence between the two extractors, stated precisely: neither
    // side is a strict subset of the other.
    [Fact]
    public void TheElementGap_IsExactlyWhatTheCaptureWarnsAbout()
    {
        FamilyReference famref = ReadFamRef();
        FamilyReference capture = ReadCapture();

        capture.Elements.Select(e => e.Category).Distinct().Should()
            .BeEquivalentTo(new[]
            {
                "Connector", "Family Settings", "Form", "Model Curve", "Nested Family", "Reference Plane"
            });

        var captureLacks = famref.Elements.Select(e => e.Category).Distinct()
            .Except(capture.Elements.Select(e => e.Category).Distinct()).ToList();
        captureLacks.Should().BeEquivalentTo(new[] { "Material", "Geometry" },
            "materials and images are the only categories the add-in still leaves unread");

        var famrefLacks = capture.Elements.Select(e => e.Category).Distinct()
            .Except(famref.Elements.Select(e => e.Category).Distinct()).ToList();
        famrefLacks.Should().BeEquivalentTo(new[] { "Family Settings", "Form", "Model Curve" },
            "phase 2 and phase 3 read linework, geometry forms and family settings that "
            + "FamilyDiff's extractor never captured");

        // 76 - 48 = 28 = (42 materials + 4 geometry) - (13 model curves + 4 forms + 1 family
        // settings). The totals only reconcile once both directions are counted, which is the
        // point of this assertion.
        (famref.Elements.Count - capture.Elements.Count).Should()
            .Be(famref.Elements.Count(e => e.Category is "Material" or "Geometry")
                - capture.Elements.Count(e => e.Category is "Model Curve" or "Form" or "Family Settings"));

        famref.Dimensions.Should().NotBeEmpty();

        capture.Warnings.Should().Contain(
            w => w.Contains("ARE read"), "dimensions and family settings are now among them");
        capture.Warnings.Should().Contain(w => w.Contains("materials and images were not read"));
        capture.Warnings.Should().Contain(
            w => w.Contains("geometry forms are recorded by identity, subcategory"));
        capture.Warnings.Should().Contain(
            w => w.Contains("filled regions are recorded by identity, type and boundary counts"));
    }

    // FamilyDiff's "Geometry" elements and sRfa's "Form" elements are the identical four
    // elements, by UniqueId; the tools disagree only on what to call the category.
    [Fact]
    public void BothTools_FindTheSameFormsUnderDifferentCategoryNames()
    {
        var fromFamRef = ReadFamRef().Elements
            .Where(e => e.Category == "Geometry").Select(e => e.UniqueId).ToList();
        var fromCapture = ReadCapture().Elements
            .Where(e => e.Category == "Form").Select(e => e.UniqueId).ToList();

        fromCapture.Should().HaveCount(4);
        fromCapture.Should().BeEquivalentTo(fromFamRef,
            "the two independently written extractors found the identical four elements and "
            + "disagreed only on what to call the category");
    }

    // FamilyDiff's 23 dimensions are a strict subset of sRfa's 38.
    [Fact]
    public void TheCapture_FindsEveryDimensionFamilyDiffFound_AndFifteenMore()
    {
        var fromFamRefIds = ReadFamRef().Dimensions.Select(d => d.UniqueId).ToList();
        var fromCapture = ReadCapture().Dimensions.ToList();

        fromFamRefIds.Should().HaveCount(23);
        fromCapture.Should().HaveCount(38);

        var famrefOnly = fromFamRefIds.Except(fromCapture.Select(d => d.UniqueId)).ToList();
        famrefOnly.Should().BeEmpty("every dimension FamilyDiff found, sRfa must also have found");

        var captureOnly = fromCapture.Where(d => !fromFamRefIds.Contains(d.UniqueId)).ToList();
        captureOnly.Should().HaveCount(15);
        captureOnly.Should().OnlyContain(d => d.Kind == "Dimension",
            "none of the fifteen sRfa-only relations are alignments");
        captureOnly.Count(d => d.Label != null).Should().Be(6,
            "six of the dimensions FamilyDiff missed are labelled, and a labelled dimension binds "
            + "a family parameter to geometry");
    }

    // On the 23 dimensions both tools captured, Kind, Label and SegmentCount agree in every case.
    [Fact]
    public void WhereBothToolsSawADimension_TheyAgreeOnWhatItIs()
    {
        var fromFamRef = ReadFamRef().Dimensions.ToDictionary(d => d.UniqueId!);
        var fromCapture = ReadCapture().Dimensions.ToDictionary(d => d.UniqueId!);

        var shared = fromFamRef.Keys.Intersect(fromCapture.Keys).ToList();
        shared.Should().HaveCount(23);

        var mismatches = shared.Where(id =>
            fromFamRef[id].Kind != fromCapture[id].Kind
            || fromFamRef[id].Label != fromCapture[id].Label
            || fromFamRef[id].SegmentCount != fromCapture[id].SegmentCount).ToList();

        mismatches.Should().BeEmpty(
            "two independently written extractors reading the same .rfa must classify every "
            + "shared dimension identically, or at least one of them is wrong about the family");
    }

    // Both extractors independently find the same 13 reference planes, by name.
    [Fact]
    public void BothTools_FindTheSameReferencePlanes()
    {
        static List<string?> Planes(FamilyReference reference) =>
            reference.Elements
                .Where(e => e.Category == "Reference Plane")
                .Select(e => e.Name)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

        List<string?> fromCapture = Planes(ReadCapture());

        fromCapture.Should().HaveCount(13);
        fromCapture.Should().BeEquivalentTo(Planes(ReadFamRef()),
            "two independently written extractors reading the same .rfa must agree on the "
            + "reference planes, or at least one of them is wrong about the family");
    }

    [Fact]
    public void BothTools_FindTheSameNestedFamilyInstances()
    {
        static List<string?> Nested(FamilyReference reference) =>
            reference.Elements
                .Where(e => e.Category == "Nested Family")
                .Select(e => e.Name)
                .OrderBy(n => n, StringComparer.Ordinal)
                .ToList();

        List<string?> fromCapture = Nested(ReadCapture());

        fromCapture.Should().HaveCount(13);
        fromCapture.Should().BeEquivalentTo(Nested(ReadFamRef()));
    }

    // The typed lists only the add-in's reader populates: nested family definitions and
    // shared-parameter bindings. FamilyDiff's famref schema has no slot for either.
    [Fact]
    public void TheTypedLists_ArePopulatedOnlyByTheAddinReader()
    {
        FamilyReference capture = ReadCapture();
        FamilyReference famref = ReadFamRef();

        capture.NestedFamilies.Should().HaveCount(6,
            "seven Family elements less the document's own OwnerFamily");
        capture.SharedParameters.Should().HaveCount(34);
        capture.SharedParameters.Select(s => s.Guid).Should().OnlyHaveUniqueItems();
        capture.SharedParameters.Should().BeInAscendingOrder(s => s.Guid, StringComparer.Ordinal);
        capture.SharedParameters.Should()
            .HaveSameCount(capture.Parameters.Where(p => p.IsShared));

        famref.NestedFamilies.Should().BeEmpty("the famref schema has no slot for these");
        famref.SharedParameters.Should().BeEmpty();

        capture.Warnings.Should().Contain(w => w.Contains("ARE read"),
            "an empty typed list now means the family has none, and only the capture says so");
    }

    // IsReporting is recorded rather than written as an unconditional null.
    [Fact]
    public void IsReporting_IsMeasuredRatherThanLeftUnrecorded()
    {
        FamilyReference capture = ReadCapture();

        capture.Parameters.Should().HaveCount(55);
        capture.Parameters.Should().OnlyContain(p => p.IsReporting != null,
            "null means 'not recorded', and the reader now records it");
        capture.Parameters.Should().OnlyContain(p => p.IsReporting == false,
            "this family uses no reporting parameters - measured, not assumed");

        ReadFamRef().Parameters.Should().OnlyContain(p => p.IsReporting == null,
            "the famref schema never carried the flag, so null there is honest");
    }

    // Diffing the partial capture against the fuller one reports the gap honestly: removals
    // for what famref exclusively covers (materials), additions for what sRfa's dimension
    // coverage now exceeds famref on.
    [Fact]
    public void DiffingTheFullerCaptureAgainstThePartialOne_SurfacesTheGap()
    {
        FamilyDiffResult result = FamilyDiffEngine.Compare(ReadFamRef(), ReadCapture());

        result.HasChanges.Should().BeTrue();
        result.ElementDiffs.Should().Contain(e => e.Kind == RowChangeKind.Removed,
            "elements the partial reader never read must show up, not be silently dropped");

        result.RelationDiffs.Should().NotBeEmpty()
            .And.OnlyContain(
                r => r.Kind == RowChangeKind.Added || r.Kind == RowChangeKind.Unchanged,
                "sRfa's dimension coverage is now the fuller side: the 23 dimensions both tools "
                + "found come back unchanged, and the 15 sRfa alone found come back as additions - "
                + "never as removals, because famref has no dimension sRfa lacks");
        result.RelationDiffs.Should().Contain(r => r.Kind == RowChangeKind.Added,
            "the 15 dimensions only sRfa read must show up as additions, not be silently dropped");
    }

    // With the coverage gap (elements/dimensions one tool reads and the other does not) set
    // aside, the two captures are indistinguishable: 55 parameter rows, all unchanged.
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
