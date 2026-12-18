using System.IO;
using sRvt.Legacy;
using sRvt.Serialization;

namespace sRvt.Compare.Tests;

/// <summary>
/// The same <c>.rfa</c>, captured by two independently written extractors, diffed against each other.
/// </summary>
/// <remarks>
/// <para>
/// <c>ME_SingleDuctTerminalUnit_R24</c> is the anchor family: FamilyDiff captured it to
/// <c>.famref.json</c>, and <c>sRvt.Addin</c> captured it to canonical v1 from a live Revit
/// 2024 session. Neither tool's authors saw the other's code. Where they agree, the agreement is
/// evidence about Revit rather than about either implementation — which is the strongest thing this
/// suite can say about the extraction being right.
/// </para>
/// <para>
/// Where they disagree, the disagreement is <b>known and one-directional</b>: the add-in's reader is
/// deliberately partial and says so in the warnings it carries. These tests pin both halves, so a
/// future change to that reader either keeps the agreement or fails here — which is exactly what
/// happened when phase 1 added reference planes and nested families, and the pinned expectations had
/// to be re-measured rather than merely relaxed.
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
    /// The known divergence, stated precisely — and after phase 2 it runs in <b>both</b> directions.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Through phase 1 the famref side was a strict superset: it read everything the add-in did,
    /// plus materials and geometry. Phase 2 ended that. The add-in now reads 13 model curves that
    /// FamilyDiff's extractor does not capture at all, so neither side contains the other.
    /// </para>
    /// <para>
    /// That matters for how a diff between them reads. Neither "removals" nor "additions" can be
    /// dismissed as coverage any more — each direction has to be checked against the specific
    /// categories below, which is exactly why they are asserted as exact sets rather than as
    /// "fewer than".
    /// </para>
    /// </remarks>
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
            w => w.Contains("filled regions are recorded by identity, type, boundary counts and resulting geometry"));
    }

    /// <summary>
    /// FamilyDiff's "Geometry" elements and sRvt's "Form" elements are the identical four elements,
    /// by <c>UniqueId</c> - two independently written extractors found the same objects and
    /// disagreed only on what to call the category.
    /// </summary>
    /// <remarks>
    /// sRvt keeps "Form" deliberately. It records identity, subcategory and visibility but
    /// explicitly <b>not</b> geometry - the coverage warnings say so - so calling the category
    /// "Geometry" would name something the capture does not contain. The divergence in naming is
    /// documented by this test rather than hidden behind a rename that would overstate what sRvt
    /// reads.
    /// </remarks>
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

    /// <summary>
    /// FamilyDiff's 23 dimensions are a strict subset of sRvt's 38 - the first time this cross-tool
    /// oracle catches a gap in FamilyDiff rather than in sRvt.
    /// </summary>
    /// <remarks>
    /// Six of the fifteen dimensions FamilyDiff's extractor missed carry a family parameter label.
    /// A labelled dimension binds a family parameter to geometry, so those six are load-bearing
    /// rather than decorative: this is not FamilyDiff skipping cosmetic annotation, it is FamilyDiff
    /// missing constraints a rebuild needs.
    /// </remarks>
    [Fact]
    public void TheCapture_FindsEveryDimensionFamilyDiffFound_AndFifteenMore()
    {
        var fromFamRefIds = ReadFamRef().Dimensions.Select(d => d.UniqueId).ToList();
        var fromCapture = ReadCapture().Dimensions.ToList();

        fromFamRefIds.Should().HaveCount(23);
        fromCapture.Should().HaveCount(38);

        var famrefOnly = fromFamRefIds.Except(fromCapture.Select(d => d.UniqueId)).ToList();
        famrefOnly.Should().BeEmpty("every dimension FamilyDiff found, sRvt must also have found");

        var captureOnly = fromCapture.Where(d => !fromFamRefIds.Contains(d.UniqueId)).ToList();
        captureOnly.Should().HaveCount(15);
        captureOnly.Should().OnlyContain(d => d.Kind == "Dimension",
            "none of the fifteen sRvt-only relations are alignments");
        captureOnly.Count(d => d.Label != null).Should().Be(6,
            "six of the dimensions FamilyDiff missed are labelled, and a labelled dimension binds "
            + "a family parameter to geometry");
    }

    /// <summary>
    /// On the 23 dimensions both tools captured, Kind, Label and SegmentCount agree in every case.
    /// </summary>
    /// <remarks>
    /// This independently confirms the alignment-vs-dimension rule. Revit reports
    /// <c>NumberOfSegments == 0</c> for a single-segment dimension as well as for an alignment, so
    /// the reader separates them by whether a <c>Value</c> is present rather than by segment count
    /// alone. Two codebases sharing nothing but the Revit API classify all 23 shared dimensions
    /// identically, which is the strongest evidence available that the rule is right rather than an
    /// artifact of one reader's assumptions.
    /// </remarks>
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

    /// <summary>
    /// Phase 1's headline cross-tool result: both extractors independently find the <b>same 13
    /// reference planes, by name</b> — including the two the author never named, which both tools
    /// render as Revit's default "Reference Plane".
    /// </summary>
    /// <remarks>
    /// This is the strongest evidence available for the phase 1 work being right, and it is worth
    /// more than the count. Reference planes are the anchor every reconstructible dimension attaches
    /// to, so agreement here is what makes the later dimension work trustworthy. Asserted as a
    /// multiset (the duplicate name is meaningful) rather than as a set.
    /// </remarks>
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

    /// <summary>
    /// Nested family instances agree too — both tools see the same 13, by "Family : Type" name.
    /// </summary>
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

    /// <summary>
    /// The typed lists only the add-in's reader populates: nested family <i>definitions</i> and
    /// shared-parameter bindings. FamilyDiff's famref schema has no slot for either, so there is
    /// nothing to cross-check against — which is exactly why the capture states positively that it
    /// read them.
    /// </summary>
    /// <remarks>
    /// The 34 shared bindings are the family parameters that report <c>IsShared</c>, not the 45
    /// <c>SharedParameterElement</c> definitions the document happens to know about. The 11-entry
    /// difference is definitions the document carries but this family does not bind, and the
    /// distinction is deliberate: a rebuild needs the bindings.
    /// </remarks>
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

    /// <summary>
    /// <c>IsReporting</c> is recorded rather than written as an unconditional null.
    /// </summary>
    /// <remarks>
    /// The reader previously wrote null on the grounds that the member exists "only on some
    /// releases". Building all ten configurations disproves that — it compiles on R22 through R26 —
    /// and a census of all 3,232 families in the Revit 2024 library read it without one failure.
    /// This family has no reporting parameters, so every value is a measured <c>false</c>; the
    /// distinction from null is the whole point, since null means "not recorded".
    /// </remarks>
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

    /// <summary>
    /// Diffing the partial capture against the fuller one reports the gap honestly rather than
    /// hiding it — as removals for the ground famref still exclusively covers (materials), and as
    /// additions for the ground that has flipped in phase 3: sRvt's dimension coverage is now the
    /// fuller side.
    /// </summary>
    /// <remarks>
    /// Through phase 2, dimensions were exclusively famref's ground - the reference (famref) was
    /// always fuller there, so every relation diff came back <c>Removed</c>. Phase 3 flips that:
    /// sRvt's 38 dimensions are now a superset of famref's 23 (see
    /// <see cref="TheCapture_FindsEveryDimensionFamilyDiffFound_AndFifteenMore"/>), so the relation
    /// gap this diff reports is <c>Added</c> rows, not <c>Removed</c> ones — the same decision
    /// recorded for the v1-to-v4 case in
    /// <see cref="RealCaptureDiffTests.V1ToV4_ReportsTheCoverageGapAsAdditions"/>, just now true of
    /// dimensions as well as elements. The test exists to prove the engine <i>surfaces</i> whichever
    /// direction the gap runs in — reading it correctly is the human's job, and the warning
    /// travelling inside the file is what makes that possible.
    /// </remarks>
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
                "sRvt's dimension coverage is now the fuller side: the 23 dimensions both tools "
                + "found come back unchanged, and the 15 sRvt alone found come back as additions - "
                + "never as removals, because famref has no dimension sRvt lacks");
        result.RelationDiffs.Should().Contain(r => r.Kind == RowChangeKind.Added,
            "the 15 dimensions only sRvt read must show up as additions, not be silently dropped");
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
