using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// The determinism gate applied to output this library produced itself.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="DeterminismTests"/> proves the canonical serializer round-trips eight goldens captured
/// by <b>FamilyForge</b>. Valuable, but it only ever proves we can reproduce someone else's bytes.
/// This fixture is the other direction: a file <c>sRvt.Addin</c> wrote from a live Revit 2024
/// session, which must survive the same gate. If the two ever disagree, the format has forked from
/// its own reference implementation.
/// </para>
/// <para>
/// The capture is still <b>partial</b> — see the warnings it carries and the provenance note in
/// <c>TestData\README.md</c>. Materials and images remain unread, and forms and filled regions lack their
/// sketches; what is read in full is declared so, and <i>its</i> emptiness would be a fact about the
/// family.
/// <see cref="Capture_declares_its_coverage_in_both_directions"/> exists so which is which stays a
/// stated fact rather than a detail someone has to remember.
/// </para>
/// </remarks>
public class CanonicalCaptureTests
{
    private const string FileName = "ME_SingleDuctTerminalUnit_R24.family.json";

    private static string CapturePath => Path.Combine("TestData", "Capture", FileName);

    private static FamilyReference Read() =>
        CanonicalJson.ReadFile<FamilyReference>(CapturePath);

    /// <summary>
    /// The claim that matters: real add-in output re-serializes to exactly the bytes on disk. A
    /// serializer that only reproduces its own synthetic models proves nothing about what Revit
    /// actually produced.
    /// </summary>
    [Fact]
    public void Capture_round_trips_to_identical_json()
    {
        var originalJson = File.ReadAllText(CapturePath);

        var reserialized = CanonicalJson.Serialize(CanonicalJson.Deserialize<FamilyReference>(originalJson));

        reserialized.Should().Be(originalJson,
            "a capture this library wrote must re-serialize to the same bytes, or the writer and " +
            "the reader have drifted apart");
    }

    [Fact]
    public void Capture_is_the_current_schema()
    {
        var captured = Read();

        captured.SchemaVersion.Should().Be(SchemaVersions.Current);
        captured.FamilyName.Should().Be("ME_SingleDuctTerminalUnit_R24");
        captured.RevitVersion.Should().Be("2024");
        captured.Category.Should().Be("Mechanical Equipment");
        captured.CategoryId.Should().Be(-2001140);
    }

    /// <summary>
    /// Locks the shape so a change in the add-in's reader shows up here as a deliberate decision
    /// rather than a silent drift in what "a capture" means.
    /// </summary>
    [Fact]
    public void Capture_has_the_contents_it_was_recorded_with()
    {
        var captured = Read();

        captured.Parameters.Should().HaveCount(55);
        captured.Types.Should().HaveCount(2);

        // 4 connectors (v1) -> 30 (phase 1) -> 43 (phase 2) -> 48 (phase 3). Pinned per category
        // rather than as a total, so losing one kind and gaining another cannot cancel out to a
        // passing count.
        captured.Elements.Should().HaveCount(48);
        captured.Elements.Count(e => e.Category == "Connector").Should().Be(4);
        captured.Elements.Count(e => e.Category == "Family Settings").Should().Be(1);
        captured.Elements.Count(e => e.Category == "Form").Should().Be(4);
        captured.Elements.Count(e => e.Category == "Model Curve").Should().Be(13);
        captured.Elements.Count(e => e.Category == "Nested Family").Should().Be(13);
        captured.Elements.Count(e => e.Category == "Reference Plane").Should().Be(13);

        // This family's only subcategory is <Hidden Lines>, which is built-in. Zero here is the
        // author-intent filter working, not a failure to look - and the coverage warning says so.
        captured.Elements.Count(e => e.Category == "Subcategory").Should().Be(0);

        captured.NestedFamilies.Should().HaveCount(6);
        captured.SharedParameters.Should().HaveCount(34);
        captured.Parameters.Count(p => p.IsShared).Should().Be(34,
            "the typed shared list is derived from the parameters that report IsShared");

        // Phase 3 reads dimensions and alignments, so the split matters as much as the total: 38
        // relations pinned per kind rather than as one count, for the same reason the element
        // categories above are pinned individually.
        captured.Dimensions.Should().HaveCount(38);
        captured.Dimensions.Count(d => d.Kind == "Alignment").Should().Be(13);
        captured.Dimensions.Count(d => d.Kind == "Dimension").Should().Be(25);

        captured.SizeTables.Should().HaveCount(1);
    }

    /// <summary>
    /// Reference planes carry the three points <c>NewReferencePlane</c> needs, as numbers rather
    /// than as a formatted string — so a diff can report that one ordinate moved, and no double
    /// round-trips through text.
    /// </summary>
    [Fact]
    public void Reference_planes_carry_their_creation_geometry()
    {
        var planes = Read().Elements.Where(e => e.Category == "Reference Plane").ToList();

        foreach (var axis in new[] { "X", "Y", "Z" })
        {
            foreach (var point in new[] { "Bubble End", "Free End", "Normal" })
            {
                planes.Should().OnlyContain(p => p.Values.ContainsKey($"{point} {axis}"),
                    $"every reference plane must record {point} {axis}");
            }
        }

        planes.SelectMany(p => p.Values
                  .Where(v => v.Key.StartsWith("Bubble End", StringComparison.Ordinal))
                  .Select(v => v.Value))
              .Should().OnlyContain(v => v.AsDouble != null,
                  "the ordinates are numbers, not preformatted strings");
    }

    /// <summary>
    /// Phase 2's curves carry what the rebuild calls demand: <c>Line.CreateBound(start, end)</c>,
    /// <c>Arc.Create(centre, radius, ..., xAxis, yAxis)</c>, and the sketch plane both need.
    /// </summary>
    /// <remarks>
    /// The plane is not optional detail. <c>NewModelCurve</c> takes a <c>SketchPlane</c>, so a curve
    /// recorded to full precision but without its plane still cannot be placed.
    /// </remarks>
    [Fact]
    public void Curves_carry_what_a_rebuild_would_need()
    {
        var curves = Read().Elements.Where(e => e.Category == "Model Curve").ToList();

        curves.Should().HaveCount(13);
        curves.Select(c => c.Values["Curve Type"].AsString).Should()
            .BeEquivalentTo(Enumerable.Repeat("Line", 12).Append("Arc"),
                "the census counted 12 ModelLine and 1 ModelArc in this family");

        curves.Should().OnlyContain(c =>
            c.Values.ContainsKey("Plane Origin X") && c.Values.ContainsKey("Plane Normal X"),
            "a curve without its sketch plane cannot be placed by NewModelCurve");

        // Endpoints exist only on a bound curve. This family's single arc is a full circle, and
        // asking an unbound curve for GetEndPoint throws - so "Is Bound" is what decides which
        // fields are meaningful, and its absence would make the record ambiguous rather than sparse.
        curves.Should().OnlyContain(c => c.Values.ContainsKey("Is Bound"));

        var bound = curves.Where(c => c.Values["Is Bound"].AsString == "True").ToList();
        bound.Should().HaveCount(12).And.OnlyContain(c =>
            c.Values.ContainsKey("Start X") && c.Values.ContainsKey("End X"));

        var unbound = curves.Where(c => c.Values["Is Bound"].AsString == "False").ToList();
        unbound.Should().ContainSingle().Which.Values.Should()
            .NotContainKey("Start X", "an unbound curve has no endpoint to record");

        var theArc = curves.Single(c => c.Values["Curve Type"].AsString == "Arc");
        foreach (var key in new[] { "Centre X", "Radius", "X Axis X", "Y Axis X" })
            theArc.Values.Should().ContainKey(key, "Arc.Create needs {0}", key);

        curves.Where(c => c.Values["Curve Type"].AsString == "Line")
              .Should().OnlyContain(c => !c.Values.ContainsKey("Radius"),
                  "a line has no radius, and an absent key is how the model says so");
    }

    /// <summary>
    /// Domain and System Classification on every connector — the two facts that exist only as typed
    /// <c>ConnectorElement</c> members and that the parameter API cannot reach.
    /// </summary>
    /// <remarks>
    /// The split encoding is the assertion, not an accident of it. Duct and pipe connectors answer
    /// to <c>RBS_DUCT_</c>/<c>RBS_PIPE_CONNECTOR_SYSTEM_CLASSIFICATION_PARAM</c>, so the reader
    /// leaves their integer alone and fills only what the parameter passes left empty; no
    /// BuiltInParameter reaches the electrical domain at all, so those two come from the typed
    /// property as a locale-stable enum member name. Pinning the storage slots is what stops a
    /// later change from quietly converting the duct rows to strings — which is a real option that
    /// was considered and deliberately not taken, and which nothing else here would catch.
    /// </remarks>
    [Fact]
    public void Every_connector_records_its_domain_and_system_classification()
    {
        var connectors = Read().Elements.Where(e => e.Category == "Connector").ToList();

        connectors.Should().HaveCount(4);
        connectors.Should().OnlyContain(c => c.Values.ContainsKey("Domain"))
                  .And.OnlyContain(c => c.Values.ContainsKey("System Classification"));

        connectors.Select(c => c.Values["Domain"].AsString).Should().BeEquivalentTo(
            new[] { "DomainHvac", "DomainHvac", "DomainElectrical", "DomainElectrical" },
            "Domain is recorded as the enum member name, which is stable across locales");

        connectors.Where(c => c.Values["Domain"].AsString == "DomainHvac")
                  .Should().HaveCount(2)
                  .And.OnlyContain(c => c.Values["System Classification"].AsInteger != null,
                      "the duct built-in already answers here, so the typed read must not displace "
                      + "it - the pseudo-value is written only where the key is absent");

        connectors.Where(c => c.Values["Domain"].AsString == "DomainElectrical")
                  .Select(c => c.Values["System Classification"].AsString)
                  .Should().BeEquivalentTo(new[] { "PowerUnBalanced", "Controls" },
                      "no BuiltInParameter exposes System Classification in the electrical domain, "
                      + "so only ConnectorElement.SystemClassification reaches these two");
    }

    /// <summary>
    /// The capture states its coverage in <b>both</b> directions, which is what phase 1 made
    /// necessary.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Before phase 1 every collection this reader left empty was declared unread, so "empty" always
    /// meant "unknown" and one kind of warning sufficed. Phase 3 finishes what phase 1 started:
    /// <c>Dimensions</c> is no longer one of the collections the coverage warning disclaims. It is
    /// read now, and its emptiness would be a fact about the family, exactly like
    /// <c>SharedParameters</c> before it. Identical bytes, opposite claims - still the point, just
    /// with one more collection on the "read" side of the line.
    /// </para>
    /// <para>
    /// What remains genuinely unread has shrunk to materials and images; forms and filled regions
    /// are read but only partially - their resulting geometry, not the sketches it comes from - and each
    /// says exactly what it left out. So a reader that fills a collection must also say it filled
    /// it, and a reader that reads something incompletely must say what is missing.
    /// </para>
    /// <para>
    /// Element ids added a third kind of warning that is neither. The ids <i>are</i> read, so it is
    /// not a "Partial capture"; but an ElementId is document-scoped, so declaring it read without
    /// declaring it unstable would invite exactly the wrong comparison across a reload or a rebuild.
    /// A caveat on something fully read is its own category, and the count here is what stops a
    /// future warning from being dropped into the file without a matching claim about what it means.
    /// </para>
    /// <para>
    /// The connector warning is now in that third kind too, and it moved there from the refusal
    /// side: Domain and the electrical System Classification used to be declared unread, and are
    /// read now. What it has to caveat is the encoding rather than the coverage — the same key
    /// carries an integer on duct and pipe connectors and an enum member name on the rest — because
    /// a consumer comparing storage slots instead of display strings would read that as a
    /// difference where there is none. The count going 5-refusals-to-4 with the total held at 8 is
    /// the record of the move.
    /// </para>
    /// <para>
    /// Geometry added two, for 10: one line of counts, and one caveat on what was read, because
    /// geometry is that of one family type and includes forms no view shows.
    /// </para>
    /// </remarks>
    [Fact]
    public void Capture_declares_its_coverage_in_both_directions()
    {
        var captured = Read();

        captured.Warnings.Should().HaveCount(10);

        // Three warnings now claim coverage rather than one, so none can be selected by being the
        // only "ARE read" any more. Each is picked by what it actually declares - which is stricter
        // than ContainSingle was, because a warning that stopped naming its subject would now fail
        // here instead of quietly satisfying the count.
        captured.Warnings.Should()
            .ContainSingle(w => w.Contains("ARE read") && w.Contains("dimensions and alignments"))
            .Which.Should().Contain("size lookup tables").And.Contain("geometry combinations");

        captured.Warnings.Should()
            .ContainSingle(w => w.Contains("ARE read") && w.Contains("explicit built-in lookups"))
            .Which.Should().Contain("Type Id").And.Contain("Host Id");

        captured.Warnings.Should().Contain(w => w.Contains("records its Revit ElementId"),
            "an ElementId is document-scoped, so the capture has to say it is not portable rather "
            + "than leave a reader to assume a number that looks stable actually is");

        captured.Warnings.Where(w => w.Contains("Partial capture")).Should().HaveCount(4);
        captured.Warnings.Should().Contain(w => w.Contains("materials and images were not read"));
        captured.Warnings.Should().Contain(
            w => w.Contains("geometry forms are recorded by identity, subcategory, visibility and resulting geometry"));
        captured.Warnings.Should().Contain(
            w => w.Contains("filled regions are recorded by identity, type, boundary counts and resulting geometry"));
        captured.Warnings.Should()
            .ContainSingle(w => w.Contains("the geometry of every element in Elements IS read"))
            .Which.Should().Contain("('SingleDuctTerminalUnit')", "geometry is that of the type that was current")
            .And.Contain("Is Solid").And.Contain("Form Visible")
            .And.Contain("the Geometry Combination that lists it in members has the resulting shape");
        captured.Warnings.Should().ContainSingle(w => w.StartsWith("geometry: 6 of the 48 elements"));

        // The refusal. It names parameters the reader could have guessed an enum member for and
        // deliberately did not, because a wrong guess returns null - and a null is indistinguishable
        // from an absent parameter, which would turn a silent miss into apparent success. Declaring
        // it is what keeps those keys "unknown" rather than "none".
        captured.Warnings.Should().Contain(
            w => w.Contains("Category, Design Option, Family Name, Type Name, Type and Area are NOT read"));

        // This one used to be the second refusal, and is now a coverage claim: the electrical
        // System Classification gap was closed by reading the typed ConnectorElement members
        // instead of hunting for a BuiltInParameter that does not exist. It still has to declare
        // the shape it produces, because the key is not encoded the same way on every connector.
        captured.Warnings.Should()
            .ContainSingle(w => w.Contains("ARE read on every connector"))
            .Which.Should().Contain("locale-stable enum member name")
            .And.Contain("compare it as a display string");

        // The populated collections are now facts about the family, and the coverage warning is
        // what licenses reading them that way.
        captured.NestedFamilies.Should().NotBeEmpty();
        captured.SharedParameters.Should().NotBeEmpty();
        captured.Dimensions.Should().NotBeEmpty();
    }

    /// <summary>Real Revit solids, in the shape a project capture has: what a viewer needs is in the file.</summary>
    [Fact]
    public void Every_form_has_valid_geometry_that_builds_exactly()
    {
        var captured = Read();

        DocumentCaptureValidator.ValidateGeometry(captured).Should().BeEmpty("every key and placement hash is recomputed");
        captured.Geometry.Should().HaveCount(6);
        var recorded = captured.Elements.Where(e => e.Geometry != null).ToList();
        recorded.GroupBy(e => e.Category).ToDictionary(g => g.Key!, g => g.Count()).Should().BeEquivalentTo(
            new Dictionary<string, int> { ["Form"] = 4, ["Nested Family"] = 2 });

        foreach (var element in recorded)
        {
            var placed = element.Geometry!.Shapes.Should().ContainSingle().Subject;
            var blob = captured.Geometry![placed.Shape!];
            blob.Solids.Should().ContainSingle().Which.Fallback.Should().BeNull("the reader rebuilt it from its exact form");
            blob.Summary!.Volume.Should().BePositive("none of them is a void");
        }
    }

    /// <summary>
    /// Every array in a capture must be in a deterministic order, and this is the only place that
    /// can be checked without Revit.
    /// </summary>
    /// <remarks>
    /// <para>
    /// This exists because the ordering was once wrong and the failure was nearly invisible. The
    /// same unchanged family, captured twice on Revit 2024 ninety minutes apart across a session
    /// restart, produced two files of <b>identical length</b> containing identical data whose
    /// <c>types</c> array had simply swapped — <c>FamilyManager.Types</c> gives no ordering
    /// guarantee. Nothing about either file looked wrong; only diffing them revealed it.
    /// </para>
    /// <para>
    /// It defeats the whole premise of the format. The serializer sorts object keys but preserves
    /// array order on purpose, so determinism has to be established by the capture itself.
    /// <c>FamilyDocumentReader</c> now sorts types and parameters by name and connectors by
    /// <c>UniqueId</c> — the last because this family has two connectors both named "Global", so a
    /// name is not a unique key. That reader needs Revit to run; this fixture is its proxy.
    /// </para>
    /// </remarks>
    [Fact]
    public void Capture_arrays_are_in_deterministic_order()
    {
        var captured = Read();

        captured.Types.Select(t => t.Name)
            .Should().BeInAscendingOrder(StringComparer.Ordinal,
                "types are sorted by name; Revit's own enumeration order varies between sessions");

        captured.Parameters.Select(p => p.Name)
            .Should().BeInAscendingOrder(StringComparer.Ordinal);

        // Phase 1 put three element kinds in this array, so the key is (Category, UniqueId) rather
        // than UniqueId alone. Category first keeps each kind contiguous; UniqueId remains the
        // tiebreak because two connectors share the name "Global", so a name is not a unique key.
        captured.Elements.Select(e => e.Category + "" + e.UniqueId)
            .Should().BeInAscendingOrder(StringComparer.Ordinal,
                "elements are ordered by category then UniqueId, so adding a future element kind "
                + "cannot silently reorder the array and break byte-identity");

        captured.Elements.GroupBy(e => e.Category).Should()
            .OnlyContain(g => g.Select(e => e.UniqueId).SequenceEqual(
                g.Select(e => e.UniqueId).OrderBy(u => u, StringComparer.Ordinal)),
                "and within each category UniqueId is still ascending");

        captured.SharedParameters.Select(s => s.Guid)
            .Should().BeInAscendingOrder(StringComparer.Ordinal,
                "the GUID is a shared parameter's identity; two may share a name");

        captured.NestedFamilies.Select(n => n.Name)
            .Should().BeInAscendingOrder(StringComparer.Ordinal);

        captured.Dimensions.Select(d => d.UniqueId)
            .Should().BeInAscendingOrder(StringComparer.Ordinal,
                "a dimension's UniqueId is its identity; dimensions have no name to sort by");

        captured.SizeTables.Select(t => t.Name)
            .Should().BeInAscendingOrder(StringComparer.Ordinal);
    }

    /// <summary>
    /// Every dimension endpoint says what it landed on, and the family's own faces prove why "what
    /// kind of reference it is" and "whether it can be rebuilt" are not the same question.
    /// </summary>
    /// <remarks>
    /// A capture that classified endpoints by <c>ReferenceType</c> alone would put reference
    /// planes, extrusion faces and nested-family instances in one <c>REFERENCE_TYPE_SURFACE</c>
    /// bucket - all three report that same reference type. The resolved element is the only thing
    /// that separates a re-derivable reference plane from a face that will not exist, under the same
    /// stable-reference identity, until its solid is rebuilt. This test is what stops someone
    /// "simplifying" the classifier back to the reference type: it asserts <c>REFERENCE_TYPE_SURFACE</c>
    /// occurs under all three anchor values, so collapsing <c>Anchor</c> into <c>ReferenceType</c>
    /// would silently lose information this family actually has.
    /// </remarks>
    [Fact]
    public void Dimensions_record_whether_each_endpoint_could_be_re_derived()
    {
        var captured = Read();

        captured.Dimensions.Should().HaveCount(38);

        var endpoints = captured.Dimensions.SelectMany(d => d.Endpoints).ToList();
        endpoints.Should().HaveCount(81);

        endpoints.Should().OnlyContain(e => e.Anchor != null,
            "every endpoint must say what it is anchored to, or a rebuild cannot know whether the "
            + "reference can be re-derived");

        endpoints.Count(e => e.Anchor == "ReferencePlane").Should().Be(39);
        endpoints.Count(e => e.Anchor == "Geometry").Should().Be(34);
        endpoints.Count(e => e.Anchor == "NamedElement").Should().Be(8);
        endpoints.Count(e => e.Anchor == "Unresolved").Should().Be(0);

        // The assertion that carries the real weight: REFERENCE_TYPE_SURFACE shows up under every
        // anchor value, so the anchor is not a restatement of the reference type - it is the only
        // field that tells a reference plane, an extrusion face and a nested instance apart.
        endpoints.Where(e => e.ReferenceType == "REFERENCE_TYPE_SURFACE")
            .Select(e => e.Anchor).Distinct().Should()
            .BeEquivalentTo(new[] { "ReferencePlane", "Geometry", "NamedElement" },
                "REFERENCE_TYPE_SURFACE must occur under all three anchor values, or Anchor would "
                + "be redundant with ReferenceType instead of disambiguating it");
    }

    /// <summary>
    /// The family's one size lookup table travels as its column headers and cell values, not as a
    /// reference to the file it was authored in.
    /// </summary>
    /// <remarks>
    /// A rebuild that restores the <c>size_lookup(...)</c> formula text but not the table it reads
    /// produces a family that loads, flexes, passes every parameter comparison, and is silently the
    /// wrong size. The formula round-trips perfectly; the data it reads does not - unless the cells
    /// travel here in full, which is what this test pins.
    /// </remarks>
    [Fact]
    public void Size_table_travels_as_values_rather_than_a_file_reference()
    {
        var table = Read().SizeTables.Should().ContainSingle().Which;

        table.Name.Should().Be("97_ME_SingleDuctTerminalUnit_2017");

        table.Columns.Should().HaveCount(8);
        table.Columns.Select(c => c.Name).Should().Equal(
            "", "inDia", "L", "W", "H", "outW", "outH", "cpOff");

        table.Columns[0].SpecTypeId.Should().BeNullOrEmpty(
            "the lookup-key column has no unit of its own");
        table.Columns[0].UnitTypeId.Should().BeNullOrEmpty();

        table.Columns.Skip(1).Should().OnlyContain(
            c => c.SpecTypeId == "autodesk.spec.aec:length-1.0.0"
                && c.UnitTypeId == "autodesk.unit.unit:inches-1.0.1",
            "every dimensioned column shares the same length spec and inch unit");

        table.Rows.Should().HaveCount(7);
        table.Rows.Should().OnlyContain(r => r.Count == 8,
            "every row must supply exactly one cell per column");

        table.Rows[0].Should().Equal(
            "4", "4.000000", "22.125000", "12.000000", "8.000000", "12.000000", "8.000000", "3.812500");
    }

    /// <summary>
    /// The single "Family Settings" element carries the document-level flags that decide how the
    /// family behaves once loaded and placed, not just what its parameters compute.
    /// </summary>
    /// <remarks>
    /// These are invisible to every parameter comparison: no family parameter reports whether the
    /// family is work-plane-based, always-vertical, or has a room calculation point. A rebuild that
    /// gets every parameter value right but skips these flags produces a family that loads
    /// successfully and then misbehaves - placing itself wrong, refusing to rotate, or omitting its
    /// room-calculation point - with no parameter diff to point at.
    /// </remarks>
    [Fact]
    public void Family_settings_carry_what_changes_behaviour_after_loading()
    {
        var settings = Read().Elements.Should()
            .ContainSingle(e => e.Category == "Family Settings").Which;

        settings.Name.Should().Be("ME_SingleDuctTerminalUnit_R24");

        // 17 document-level flags, plus the three identity built-ins the second pass recovers.
        // Type Id, Family and Family and Type resolve on every element rather than only on nested
        // instances, so they land on this one too - measured, not assumed.
        settings.Values.Should().HaveCount(20);

        settings.Values["Family Placement Type"].AsString.Should().Be("OneLevelBased");

        settings.Values.Should().ContainKey("Shared");
        settings.Values.Should().ContainKey("Work Plane-Based");
        settings.Values.Should().ContainKey("Always vertical");
        settings.Values.Should().ContainKey("Part Type");
        settings.Values.Should().ContainKey("Room Calculation Point");
    }

    /// <summary>
    /// Every form carries its own pseudo-values ("Form Type", "Is Solid", "Form Visible", the seven
    /// "Shown In ..." view-visibility flags) <b>alongside</b> Revit's own "Visible" parameter, in
    /// the same dictionary, without either overwriting the other.
    /// </summary>
    /// <remarks>
    /// Pseudo-values and real Revit parameters share one dictionary, and the parameter read runs
    /// last. An unprefixed "Visible" pseudo-value was being silently overwritten by Revit's own
    /// "Visible" parameter - caught by a live capture, not by inspection, because both are
    /// legitimately named "Visible" and the collision only shows up once real Revit data replaces a
    /// synthetic model. The "Form " prefix is what keeps the subcategory <b>name</b> a rebuild needs
    /// from being silently replaced by Revit's own ElementId form of the same concept.
    /// </remarks>
    [Fact]
    public void Forms_carry_visibility_and_subcategory_without_their_geometry()
    {
        var forms = Read().Elements.Where(e => e.Category == "Form").ToList();

        forms.Should().HaveCount(4);
        forms.Should().OnlyContain(f => f.Name == "Extrusion");

        foreach (var key in new[]
                 {
                     "Form Type", "Is Solid", "Form Visible",
                     "Shown In Coarse", "Shown In Medium", "Shown In Fine",
                     "Shown In Plan RCP Cut", "Shown In Top Bottom", "Shown In Front Back",
                     "Shown In Left Right"
                 })
        {
            forms.Should().OnlyContain(f => f.Values.ContainsKey(key), $"every form must record {key}");
        }

        // The collision guard, which is the point of this test: "Form Visible" (the pseudo-value)
        // and "Visible" (Revit's own parameter) are different entries in the same dictionary, and
        // both must survive.
        forms.Should().OnlyContain(f =>
            f.Values["Form Visible"].AsString == "True" && f.Values["Visible"].AsInteger == 1,
            "the pseudo-value and Revit's own parameter must both survive, distinctly");
    }

    /// <summary>
    /// Every parameter's authored <c>Order</c> is recorded, the full 0..54 range is used exactly
    /// once, and it does not simply mirror the name sort the array is stored in.
    /// </summary>
    /// <remarks>
    /// Determinism comes from the name sort this capture applies to the array; parity with the
    /// family's authored order comes from this field. If <c>Order</c> merely reproduced the name
    /// sort's own output, it would be ascending in array position and would tell a rebuild nothing
    /// the sort did not already provide. It is not ascending here - that is the proof this field
    /// records the family's own parameter order rather than the sort's.
    /// </remarks>
    [Fact]
    public void Parameter_order_is_recorded_alongside_the_name_sort()
    {
        var parameters = Read().Parameters;

        parameters.Should().HaveCount(55);
        parameters.Should().OnlyContain(p => p.Order != null,
            "every parameter's authored order must be recorded");

        parameters.Select(p => p.Order!.Value).Should()
            .BeEquivalentTo(Enumerable.Range(0, 55),
                "Order values must be exactly 0..54, one apiece");

        parameters.Select(p => p.Order!.Value).Should().NotBeInAscendingOrder(
            "the array is sorted by name for determinism; Order reproducing that same sequence "
            + "would prove nothing about the family's own authored order");
    }

    [Fact]
    public void Capture_has_lf_line_endings()
    {
        File.ReadAllText(CapturePath).Should().NotContain("\r\n");
    }

    [Fact]
    public void Capture_ends_with_newline()
    {
        File.ReadAllText(CapturePath).Should().EndWith("\n");
    }

    /// <summary>
    /// Guards the fixture rather than the serializer, for the reason spelled out in
    /// <see cref="DeterminismTests.Golden_file_bytes_are_unmodified_on_disk"/>: the assertions above
    /// read through <c>File.ReadAllText</c> and would pass just as happily against bytes git had
    /// rewritten on checkout.
    /// </summary>
    [Fact]
    public void Capture_bytes_are_unmodified_on_disk()
    {
        var bytes = File.ReadAllBytes(CapturePath);

        bytes.Should().NotBeEmpty();
        bytes[0].Should().NotBe(0xEF, "the capture has no UTF-8 BOM");
        bytes[bytes.Length - 1].Should().Be((byte)'\n', "the capture ends with a single LF");

        for (var i = 1; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\n')
            {
                bytes[i - 1].Should().NotBe((byte)'\r',
                    $"{FileName} must be LF-only on disk — a CR at offset {i - 1} means git " +
                    "rewrote the file and this gate is no longer testing real bytes");
            }
        }
    }
}
