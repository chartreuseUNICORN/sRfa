namespace sRvt.Compare.Tests;

/// <summary>
/// The two <see cref="DiffMode"/>s, and specifically the boundary between them: which differences
/// are identity drift that structure mode must absorb, and which are real changes that it must
/// still report.
/// </summary>
/// <remarks>
/// Nearly every case here asserts BOTH modes on the same pair. That is the point of the suite — a
/// mode that reports nothing is trivially quiet, and a mode that reports everything is trivially
/// complete; only the difference between the two says whether the normalization is doing its job.
/// </remarks>
public class StructureModeTests
{
    /// <summary>
    /// Baseline pair with NO family-parameter differences, so any HasChanges comes from the
    /// elements under test. Mirrors <c>ElementDiffTests.CleanPair</c>.
    /// </summary>
    private static (FamilyReference reference, FamilyReference current) CleanPair()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        return (reference, current);
    }

    private static FamilyDiffResult Structure(FamilyReference r, FamilyReference c) =>
        FamilyDiffEngine.Compare(r, c, DiffMode.Structure);

    private static FamilyDiffResult Literal(FamilyReference r, FamilyReference c) =>
        FamilyDiffEngine.Compare(r, c, DiffMode.Literal);

    // ---- the default, and the back-compatible overload ----

    [Fact]
    public void Two_argument_overload_is_literal()
    {
        var (reference, current) = CleanPair();
        reference.Elements.Add(Nested("inst-uid", "324769", typeId: "1351264"));
        current.Elements.Add(Nested("inst-uid", "998211", typeId: "1351264"));

        FamilyDiffEngine.Compare(reference, current).HasChanges
            .Should().BeTrue("the two-argument overload must keep behaving exactly as it always has");
        Literal(reference, current).HasChanges.Should().BeTrue();
    }

    // ---- id drift vs real retarget: the case the ElementId capture exists for ----

    [Fact]
    public void Renumbered_reference_to_the_same_target_is_drift_in_structure_mode()
    {
        // Same family, rebuilt: the nested instance still points at the same FamilySymbol, but every
        // ElementId in the document was reassigned.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Symbol("_MDSK_Clearance", "sym-uid-a", "1351264"));
        reference.Elements.Add(Nested("inst-uid-a", "324769", typeId: "1351264"));

        current.Elements.Add(Symbol("_MDSK_Clearance", "sym-uid-b", "77001"));
        current.Elements.Add(Nested("inst-uid-b", "77002", typeId: "77001"));

        Structure(reference, current).HasChanges.Should().BeFalse(
            "the id renumbering resolves to the same target element on both sides");
        Literal(reference, current).HasChanges.Should().BeTrue(
            "literal mode compares the raw numbers, which differ");
    }

    [Fact]
    public void Retarget_to_a_different_type_is_reported_in_both_modes()
    {
        // The defect this whole change exists to fix: repointing a nested instance at another type.
        // Both symbols keep the id 1351264, so the instance's Type Id string is IDENTICAL on both
        // sides and only resolution can tell the two apart.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Symbol("_MDSK_Clearance", "sym-uid-a", "1351264"));
        reference.Elements.Add(Nested("inst-uid", "324769", typeId: "1351264"));

        current.Elements.Add(Symbol("_MDSK_Other", "sym-uid-b", "1351264"));
        current.Elements.Add(Nested("inst-uid", "324769", typeId: "1351264"));

        FamilyDiffResult structure = Structure(reference, current);
        structure.HasChanges.Should().BeTrue(
            "the id is unchanged but it now names a different element - this is a real retarget");

        // Assert the CELL, not just HasChanges. The two symbols also fail to pair with each other,
        // so HasChanges alone would be true even if Type Id were wrongly reported as unchanged -
        // this test passed for that wrong reason before the resolution order was fixed.
        structure.ElementDiffs.Single(e => e.Name == "Nested : Instance")
            .Report.Rows.Single(r => r.ParameterName == "Type Id")
            .Cells["Value"].Kind.Should().Be(CellChangeKind.Changed);

        Literal(reference, current).HasChanges.Should().BeTrue();
    }

    [Fact]
    public void Colliding_ids_that_name_different_targets_are_a_change_not_drift()
    {
        // The renumbering rebuild, at its most adversarial: the two type ids SWAPPED. Both sides
        // store Type Id "500", so every string comparison in sight says "identical" - and the
        // instance has genuinely been rewired from TypeA to TypeB. Only resolving the id against
        // each side's own element index can see it.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Symbol("TypeA", "sym-a", "500"));
        reference.Elements.Add(Symbol("TypeB", "sym-b", "600"));
        reference.Elements.Add(Nested("inst-uid-a", "700", typeId: "500"));

        current.Elements.Add(Symbol("TypeA", "sym-c", "600"));
        current.Elements.Add(Symbol("TypeB", "sym-d", "500"));
        current.Elements.Add(Nested("inst-uid-b", "700", typeId: "500"));

        FamilyDiffResult structure = Structure(reference, current);
        structure.HasChanges.Should().BeTrue(
            "identical id strings that resolve to differently-named elements are a retarget");
        structure.ElementDiffs.Single(e => e.Name == "Nested : Instance")
            .Report.Rows.Single(r => r.ParameterName == "Type Id")
            .Cells["Value"].Kind.Should().Be(CellChangeKind.Changed);
    }

    [Fact]
    public void Same_id_with_a_different_display_is_a_change_when_it_cannot_be_resolved()
    {
        // Same number, no captured element carries it, but Revit's own value string disagrees.
        // The display is the only evidence available and it says the target changed.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Leveled("inst-uid", "311", "Level 1"));
        current.Elements.Add(Leveled("inst-uid", "311", "Level 2"));

        Structure(reference, current).HasChanges.Should().BeTrue();
    }

    [Fact]
    public void An_unrecorded_element_id_is_not_a_change_in_either_mode()
    {
        // A capture taken before ElementIds existed, diffed against a current one. A null is "not
        // recorded", not "removed" - otherwise every element of every older capture reads as
        // modified the moment it meets a new one.
        var (reference, current) = CleanPair();
        reference.Elements.Add(SampleFactory.Elem("Material", "Steel", "uid-1"));
        current.Elements.Add(SampleFactory.Elem("Material", "Steel", "uid-1", "500"));

        Literal(reference, current).HasChanges.Should().BeFalse(
            "the older side never made a claim about its element id, so it cannot disagree");
        Structure(reference, current).HasChanges.Should().BeFalse();
    }

    [Fact]
    public void Retarget_that_also_renumbers_is_reported_in_structure_mode()
    {
        var (reference, current) = CleanPair();
        reference.Elements.Add(Symbol("_MDSK_Clearance", "sym-uid-a", "1351264"));
        reference.Elements.Add(Nested("inst-uid-a", "324769", typeId: "1351264"));

        current.Elements.Add(Symbol("_MDSK_Other", "sym-uid-b", "77001"));
        current.Elements.Add(Nested("inst-uid-b", "77002", typeId: "77001"));

        FamilyDiffResult result = Structure(reference, current);
        result.HasChanges.Should().BeTrue();
        result.ElementDiffs.Single(e => e.Name == "Nested : Instance")
            .Report.Rows.Single(r => r.ParameterName == "Type Id")
            .Cells["Value"].Kind.Should().Be(CellChangeKind.Changed);
    }

    // ---- sentinels and built-ins are not drift ----

    [Fact]
    public void Invalid_element_id_sentinel_is_unchanged_in_both_modes()
    {
        // Same element id on both sides, so the only thing under test is the -1 host id itself.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Hosted("inst-uid", "324769", hostId: "-1"));
        current.Elements.Add(Hosted("inst-uid", "324769", hostId: "-1"));

        Structure(reference, current).HasChanges.Should().BeFalse();
        Literal(reference, current).HasChanges.Should().BeFalse();
    }

    [Fact]
    public void An_unhosted_instance_that_is_only_renumbered_is_drift()
    {
        // -1 on both sides is never resolved, so the renumbering of the instance's OWN id is the
        // only difference - and that is exactly what structure mode exists to absorb.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Hosted("inst-uid-a", "324769", hostId: "-1"));
        current.Elements.Add(Hosted("inst-uid-b", "77002", hostId: "-1"));

        Structure(reference, current).HasChanges.Should().BeFalse();
        Literal(reference, current).HasChanges.Should().BeTrue(
            "both the ElementId and the UniqueId drifted, and literal mode records both");
    }

    [Fact]
    public void Gaining_a_host_is_reported_in_structure_mode()
    {
        // -1 means "no host". Going from -1 to a real id is an edit, not renumbering, and no amount
        // of normalization may absorb it.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Hosted("inst-uid", "324769", hostId: "-1"));
        current.Elements.Add(Symbol("Wall A", "wall-uid", "5150"));
        current.Elements.Add(Hosted("inst-uid", "324769", hostId: "5150"));

        Structure(reference, current).HasChanges.Should().BeTrue();
    }

    [Fact]
    public void Built_in_category_ids_compare_literally_in_structure_mode()
    {
        // Negative ids are built-in category/parameter ids: identical in every document, never
        // renumbered, so a difference between two of them is a genuine category change.
        var (reference, current) = CleanPair();
        ElementSnapshot before = SampleFactory.Elem("Nested Family", "Nested : Instance", "inst-uid");
        before.Values["Category"] = SampleFactory.Eid("-2000151", "Generic Models");
        reference.Elements.Add(before);

        ElementSnapshot after = SampleFactory.Elem("Nested Family", "Nested : Instance", "inst-uid");
        after.Values["Category"] = SampleFactory.Eid("-2001040", "Specialty Equipment");
        current.Elements.Add(after);

        Structure(reference, current).HasChanges.Should().BeTrue();
    }

    // ---- unresolvable targets fall back to the display string ----

    [Fact]
    public void Unresolvable_id_with_the_same_display_is_drift()
    {
        // A Level lives outside the family document, so no captured element carries its id.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Leveled("inst-uid", "311", "Level 1"));
        current.Elements.Add(Leveled("inst-uid", "90210", "Level 1"));

        Structure(reference, current).HasChanges.Should().BeFalse(
            "neither id resolves, so the display string is the best structural evidence - and it matches");
        Literal(reference, current).HasChanges.Should().BeTrue();
    }

    [Fact]
    public void Unresolvable_id_with_a_different_display_is_a_change()
    {
        var (reference, current) = CleanPair();
        reference.Elements.Add(Leveled("inst-uid", "311", "Level 1"));
        current.Elements.Add(Leveled("inst-uid", "90210", "Level 2"));

        Structure(reference, current).HasChanges.Should().BeTrue();
    }

    [Fact]
    public void Renumbered_type_id_is_drift_even_when_no_symbol_was_captured()
    {
        // The production shape of Renumbered_reference_to_the_same_target, and the one the golden
        // capture actually has: FamilyDocumentReader emits no FamilySymbol snapshot, so Type Id
        // resolves on NEITHER side, and Revit returns no value string for it, so each display is
        // the raw id echoed back. Comparing those echoes reported all 13 nested instances of a
        // rebuilt family as changed - the exact false positive structure mode exists to remove.
        //
        // Note there is no Symbol() here: adding one is what made the sibling tests pass while the
        // real capture still regressed.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Nested("inst-uid-a", "324769", typeId: "1351264"));
        current.Elements.Add(Nested("inst-uid-b", "77002", typeId: "77001"));

        Structure(reference, current).HasChanges.Should().BeFalse(
            "neither Type Id resolves and neither display says what it names, so the two bare "
            + "numbers are renumbering with no evidence of a retarget");
        Literal(reference, current).HasChanges.Should().BeTrue(
            "literal mode still compares the raw numbers, which differ");
    }

    [Fact]
    public void An_id_echo_against_a_real_display_is_still_a_change()
    {
        // Only one side can say what its id names. That is evidence, and it disagrees with a side
        // that has none - so the suppression above requires BOTH displays to be echoes.
        var (reference, current) = CleanPair();
        reference.Elements.Add(Leveled("inst-uid", "311", "311"));
        current.Elements.Add(Leveled("inst-uid", "90210", "Level 2"));

        Structure(reference, current).HasChanges.Should().BeTrue();
    }

    // ---- the rebuilt-family case: every UniqueId is fresh ----

    [Fact]
    public void All_fresh_unique_ids_pair_by_category_and_name_in_structure_mode()
    {
        var (reference, current) = CleanPair();
        foreach (var (side, suffix) in new[] { (reference, "-old"), (current, "-new") })
        {
            ElementSnapshot conn = SampleFactory.Elem("Connector", "Supply Air", "conn" + suffix);
            conn.Values["Radius"] = SampleFactory.Dbl(0.5);
            side.Elements.Add(conn);

            ElementSnapshot plane = SampleFactory.Elem("Reference Plane", "Center", "plane" + suffix);
            side.Elements.Add(plane);
        }

        FamilyDiffResult structure = Structure(reference, current);
        structure.HasChanges.Should().BeFalse("a rebuild renames nothing structural");
        structure.ElementDiffs.Should().HaveCount(2, "paired, not removed-and-added");
        structure.ElementDiffs.Should().OnlyContain(e => e.Kind == RowChangeKind.Unchanged);

        FamilyDiffResult literal = Literal(reference, current);
        literal.ElementDiffs.Should().HaveCount(2,
            "Category+Name is literal mode's pass 2, so it still pairs them");
        literal.HasChanges.Should().BeTrue("but it reports the UniqueId drift, which is the difference");
    }

    [Fact]
    public void A_real_change_still_surfaces_through_fresh_unique_ids()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot before = SampleFactory.Elem("Connector", "Supply Air", "conn-old");
        before.Values["Radius"] = SampleFactory.Dbl(0.5);
        reference.Elements.Add(before);

        ElementSnapshot after = SampleFactory.Elem("Connector", "Supply Air", "conn-new");
        after.Values["Radius"] = SampleFactory.Dbl(0.75);
        current.Elements.Add(after);

        FamilyDiffResult result = Structure(reference, current);
        result.HasChanges.Should().BeTrue();
        result.ElementDiffs.Single().Report.Rows.Single(r => r.ParameterName == "Radius")
            .Cells["Value"].Kind.Should().Be(CellChangeKind.Changed);
    }

    [Fact]
    public void Structure_mode_never_emits_identity_rows()
    {
        var (reference, current) = CleanPair();
        reference.Elements.Add(SampleFactory.Elem("Material", "Steel", "uid-old", "111"));
        current.Elements.Add(SampleFactory.Elem("Material", "Steel", "uid-new", "222"));

        Structure(reference, current).ElementDiffs.Single().Report.Rows
            .Should().NotContain(r => r.ParameterName == "Element Id" || r.ParameterName == "Element UniqueId");

        Literal(reference, current).ElementDiffs.Single().Report.Rows
            .Select(r => r.ParameterName)
            .Should().Contain(new[] { "Element Id", "Element UniqueId" },
                "literal mode diffs every recorded aspect, and both of these are recorded");
    }

    [Fact]
    public void A_genuinely_removed_element_is_still_removed_in_structure_mode()
    {
        var (reference, current) = CleanPair();
        reference.Elements.Add(SampleFactory.Elem("Material", "Steel", "uid-a", "111"));

        FamilyDiffResult result = Structure(reference, current);
        result.HasChanges.Should().BeTrue();
        result.ElementDiffs.Single().Kind.Should().Be(RowChangeKind.Removed);
    }

    // ---- relations ----

    [Fact]
    public void Dimension_endpoints_pair_through_stable_reference_and_uid_drift()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("dim-old", "a1b2c3:0:SURFACE", "plane-uid-old", "311"));
        current.Dimensions.Add(Dim("dim-new", "z9y8x7:0:SURFACE", "plane-uid-new", "77003"));

        FamilyDiffResult structure = Structure(reference, current);
        structure.RelationDiffs.Should().HaveCount(1, "paired by endpoint category+name");
        structure.RelationDiffs.Single().Kind.Should().Be(RowChangeKind.Unchanged);
        structure.HasChanges.Should().BeFalse();

        FamilyDiffResult literal = Literal(reference, current);
        literal.RelationDiffs.Should().HaveCount(2,
            "neither UniqueId nor the stable-reference signature matches, so it is a remove plus an add");
    }

    [Fact]
    public void A_retargeted_dimension_is_reported_in_structure_mode()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("dim-uid", "a1b2c3:0:SURFACE", "plane-uid", "311"));

        DimensionSnapshot moved = Dim("dim-uid", "a1b2c3:0:SURFACE", "plane-uid", "311");
        moved.Endpoints[0].ElementName = "Center (Front/Back)";
        current.Dimensions.Add(moved);

        Structure(reference, current).HasChanges.Should().BeTrue(
            "the endpoint now lands on a different named plane");
    }

    // ---- builders ----

    private static ElementSnapshot Symbol(string name, string uid, string elementId) =>
        SampleFactory.Elem("Nested Family", name, uid, elementId);

    private static ElementSnapshot Nested(string uid, string elementId, string typeId)
    {
        ElementSnapshot element =
            SampleFactory.Elem("Nested Family", "Nested : Instance", uid, elementId);
        element.Values["Type Id"] = SampleFactory.Eid(typeId);
        return element;
    }

    private static ElementSnapshot Hosted(string uid, string elementId, string hostId)
    {
        ElementSnapshot element =
            SampleFactory.Elem("Nested Family", "Nested : Instance", uid, elementId);
        element.Values["Host Id"] = SampleFactory.Eid(hostId);
        return element;
    }

    private static ElementSnapshot Leveled(string uid, string levelId, string display)
    {
        ElementSnapshot element = SampleFactory.Elem("Nested Family", "Nested : Instance", uid);
        element.Values["Level"] = SampleFactory.Eid(levelId, display);
        return element;
    }

    private static DimensionSnapshot Dim(
        string uid, string stableReference, string endpointUid, string endpointElementId) =>
        new DimensionSnapshot
        {
            UniqueId = uid,
            Kind = "Dimension",
            StyleType = "Linear",
            IsLocked = true,
            SegmentCount = 1,
            Endpoints =
            {
                new RelationEndpoint
                {
                    StableReference = stableReference,
                    ElementUniqueId = endpointUid,
                    ElementId = endpointElementId,
                    ElementName = "Center (Left/Right)",
                    ElementCategory = "Reference Planes",
                    ReferenceType = "Surface"
                }
            }
        };
}
