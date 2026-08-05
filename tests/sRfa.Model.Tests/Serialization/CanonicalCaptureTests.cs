using System;
using System.IO;
using System.Linq;
using sRfa.Serialization;

namespace sRfa.Model.Tests.Serialization;

/// <summary>The determinism gate applied to a real add-in capture: TestData\Capture\ME_SingleDuctTerminalUnit_R24.family.json.</summary>
public class CanonicalCaptureTests
{
    private const string FileName = "ME_SingleDuctTerminalUnit_R24.family.json";

    private static string CapturePath => Path.Combine("TestData", "Capture", FileName);

    private static FamilyReference Read() =>
        CanonicalJson.ReadFile<FamilyReference>(CapturePath);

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

    // Warnings come in three kinds: a coverage claim, a "Partial capture" disclaimer naming what
    // was left out, and a caveat on element ids - read in full, but document-scoped and unstable.
    [Fact]
    public void Capture_declares_its_coverage_in_both_directions()
    {
        var captured = Read();

        captured.Warnings.Should().HaveCount(8);

        // Two warnings now claim coverage rather than one, so neither can be selected by being the
        // only "ARE read" any more. Each is picked by what it actually declares - which is stricter
        // than ContainSingle was, because a warning that stopped naming its subject would now fail
        // here instead of quietly satisfying the count.
        captured.Warnings.Should()
            .ContainSingle(w => w.Contains("ARE read") && w.Contains("dimensions and alignments"))
            .Which.Should().Contain("size lookup tables");

        captured.Warnings.Should()
            .ContainSingle(w => w.Contains("ARE read") && w.Contains("explicit built-in lookups"))
            .Which.Should().Contain("Type Id").And.Contain("Host Id");

        captured.Warnings.Should().Contain(w => w.Contains("records its Revit ElementId"),
            "an ElementId is document-scoped, so the capture has to say it is not portable rather "
            + "than leave a reader to assume a number that looks stable actually is");

        captured.Warnings.Where(w => w.Contains("Partial capture")).Should().HaveCount(5);
        captured.Warnings.Should().Contain(w => w.Contains("materials and images were not read"));
        captured.Warnings.Should().Contain(
            w => w.Contains("geometry forms are recorded by identity, subcategory"));
        captured.Warnings.Should().Contain(
            w => w.Contains("filled regions are recorded by identity, type and boundary counts"));

        // The two refusals. Both name a parameter the reader could have guessed an enum member for
        // and deliberately did not, because a wrong guess returns null - and a null is
        // indistinguishable from an absent parameter, which would turn a silent miss into apparent
        // success. Declaring them is what keeps those keys "unknown" rather than "none".
        captured.Warnings.Should().Contain(
            w => w.Contains("Category, Design Option, Family Name, Type Name, Type and Area are NOT read"));
        captured.Warnings.Should().Contain(
            w => w.Contains("System Classification is NOT read for electrical connectors"));

        // The populated collections are now facts about the family, and the coverage warning is
        // what licenses reading them that way.
        captured.NestedFamilies.Should().NotBeEmpty();
        captured.SharedParameters.Should().NotBeEmpty();
        captured.Dimensions.Should().NotBeEmpty();
    }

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

    // Guards the fixture rather than the serializer: reads raw bytes since File.ReadAllText
    // would tolerate git rewriting line endings on checkout.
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
