namespace RevitFamily.Compare.Tests;

/// <summary>
/// Relation-level diff coverage: dimension/alignment constraints. Relations match by UniqueId
/// first, then by a Kind + endpoint-identity signature; each entry carries a nested report whose
/// field rows (Label, Locked, Value, Style, Equal Constraint, Endpoint n) use the "Value"
/// pseudo-column.
/// </summary>
/// <remarks>
/// Migrated from FamilyDiff's <c>Tests.Unit\DiffEngine\RelationDiffTests.cs</c> (NUnit). One case
/// did not come across: <c>PreV4Reference_GatesRelations_AndExcludesV4NewElementCategories</c>
/// asserted the relation-baseline gate, which this engine deliberately does not have. It is
/// replaced by <see cref="CoverageGapOnReference_ReportsAdditions_RatherThanSuppressingThem"/> and
/// <see cref="SchemaVersion_DoesNotInfluenceTheDiff"/>, which pin the opposite behaviour.
/// </remarks>
public class RelationDiffTests
{
    private static (FamilyReference reference, FamilyReference current) CleanPair()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        return (reference, current);
    }

    private static RelationDiffEntry Rel(FamilyDiffResult result, string uid) =>
        result.RelationDiffs.FirstOrDefault(r => r.UniqueId == uid)
        ?? throw new InvalidOperationException($"No relation diff entry with UniqueId '{uid}'.");

    private static CellDiff ValueCell(RelationDiffEntry entry, string rowName) =>
        entry.Report.Rows.Single(r => r.ParameterName == rowName).Cells[FamilyDiffEngine.ElementValueColumn];

    // --- builders ---

    private static DimensionSnapshot Dim(
        string uid,
        string kind = "Dimension",
        string? label = null,
        bool locked = false,
        double? value = null,
        string? valueString = null,
        string? styleType = "Linear",
        bool? equal = null,
        int segmentCount = 1,
        IEnumerable<RelationEndpoint>? endpoints = null)
    {
        return new DimensionSnapshot
        {
            UniqueId = uid,
            Kind = kind,
            Label = label,
            IsLocked = locked,
            Value = value,
            ValueString = valueString,
            StyleType = styleType,
            AreSegmentsEqual = equal,
            SegmentCount = segmentCount,
            Endpoints = endpoints?.ToList() ?? new List<RelationEndpoint>()
        };
    }

    private static RelationEndpoint Ep(
        string stableRef, string elemUid, string name, string category, string refType = "Surface") =>
        new RelationEndpoint
        {
            StableReference = stableRef,
            ElementUniqueId = elemUid,
            ElementName = name,
            ElementCategory = category,
            ReferenceType = refType
        };

    // --- (a) UniqueId-matched label change ---
    [Fact]
    public void UniqueIdMatched_LabelChange_ReportsChangedLabelCell()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("d1", label: "Width",
            endpoints: new[] { Ep("ref-a", "plane-a", "Left", "Reference Plane") }));
        current.Dimensions.Add(Dim("d1", label: "Depth",
            endpoints: new[] { Ep("ref-a", "plane-a", "Left", "Reference Plane") }));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        RelationDiffEntry entry = Rel(result, "d1");
        entry.Kind.Should().Be(RowChangeKind.Unchanged, "matched, not add/remove");
        entry.HasChanges.Should().BeTrue();
        CellDiff cell = ValueCell(entry, "Label");
        cell.Kind.Should().Be(CellChangeKind.Changed);
        cell.ReferenceValue.Should().Be("Width");
        cell.CurrentValue.Should().Be("Depth");
    }

    // --- (b) UniqueId drift, same Kind+endpoint signature -> matched via pass 2 ---
    [Fact]
    public void UniqueIdDrift_SameSignature_MatchesNotAddRemove()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("old-uid", endpoints: new[]
        {
            Ep("r1", "p1", "Left", "Reference Plane"),
            Ep("r2", "p2", "Right", "Reference Plane")
        }));
        current.Dimensions.Add(Dim("new-uid", endpoints: new[]
        {
            Ep("r1", "p1", "Left", "Reference Plane"),
            Ep("r2", "p2", "Right", "Reference Plane")
        }));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.RelationDiffs.Should().HaveCount(1, "paired by signature, not Removed+Added");
        RelationDiffEntry entry = result.RelationDiffs.Single();
        entry.Kind.Should().Be(RowChangeKind.Unchanged);
        entry.HasChanges.Should().BeFalse("identical apart from UniqueId");
        result.HasChanges.Should().BeFalse();
    }

    // --- (c) Unlock: IsLocked true -> false ---
    [Fact]
    public void Unlock_ReportsChangedLockedCell()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("d1", locked: true));
        current.Dimensions.Add(Dim("d1", locked: false));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        CellDiff cell = ValueCell(Rel(result, "d1"), "Locked");
        cell.Kind.Should().Be(CellChangeKind.Changed);
        cell.ReferenceValue.Should().Be("Yes");
        cell.CurrentValue.Should().Be("No");
    }

    // --- (d) Value drift beyond tolerance vs sub-tolerance drift with differing ValueStrings ---
    [Fact]
    public void ValueDrift_DoubleBased_ChangedBeyondTolerance_UnchangedBelow()
    {
        var (reference, current) = CleanPair();
        // Beyond tolerance -> Changed.
        reference.Dimensions.Add(Dim("big", value: 1.0, valueString: "1'"));
        current.Dimensions.Add(Dim("big", value: 1.5, valueString: "1'-6\""));
        // Sub-tolerance drift, but ValueStrings differ: equality is double-based -> Unchanged.
        reference.Dimensions.Add(Dim("small", value: 2.0, valueString: "2'"));
        current.Dimensions.Add(Dim("small", value: 2.0 + 5e-10, valueString: "2.0000000005'"));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ValueCell(Rel(result, "big"), "Value").Kind.Should().Be(CellChangeKind.Changed);
        RelationDiffEntry small = Rel(result, "small");
        ValueCell(small, "Value").Kind.Should().Be(CellChangeKind.Unchanged,
            "double equality within tolerance wins over differing ValueStrings");
        small.HasChanges.Should().BeFalse();
    }

    // --- (e) Current-only dimension -> Added, rows carry Added kind ---
    [Fact]
    public void CurrentOnlyDimension_ReportsAddedKind_AndAddedRows()
    {
        var (reference, current) = CleanPair();
        current.Dimensions.Add(Dim("c-only", label: "New Dim",
            endpoints: new[] { Ep("ra", "pa", "Left", "Reference Plane") }));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        RelationDiffEntry entry = Rel(result, "c-only");
        entry.Kind.Should().Be(RowChangeKind.Added);
        entry.HasChanges.Should().BeTrue();
        entry.Report.Rows.Should().OnlyContain(r => r.Kind == RowChangeKind.Added,
            "one-sided entry keeps its kind on every row");
        ValueCell(entry, "Locked").Kind.Should().Be(CellChangeKind.Added);
    }

    // --- (f) Reference-only dimension -> Removed ---
    [Fact]
    public void ReferenceOnlyDimension_ReportsRemovedKind()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("r-only", label: "Gone Dim",
            endpoints: new[] { Ep("ra", "pa", "Left", "Reference Plane") }));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        RelationDiffEntry entry = Rel(result, "r-only");
        entry.Kind.Should().Be(RowChangeKind.Removed);
        entry.Report.Rows.Should().OnlyContain(r => r.Kind == RowChangeKind.Removed);
        ValueCell(entry, "Locked").Kind.Should().Be(CellChangeKind.Removed);
    }

    // --- (g) Endpoint retarget -> that Endpoint n cell Changed old->new ---
    [Fact]
    public void EndpointRetarget_ReportsChangedEndpointCell()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("d1", endpoints: new[]
        {
            Ep("ref-a", "plane-a", "Left", "Reference Plane"),
            Ep("ref-b", "plane-b", "Right", "Reference Plane")
        }));
        current.Dimensions.Add(Dim("d1", endpoints: new[]
        {
            Ep("ref-a", "plane-a", "Left", "Reference Plane"),
            Ep("ref-c", "plane-c", "Top", "Reference Plane") // retargeted
        }));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        RelationDiffEntry entry = Rel(result, "d1");
        entry.HasChanges.Should().BeTrue();
        ValueCell(entry, "Endpoint 1").Kind.Should().Be(CellChangeKind.Unchanged,
            "identity-matched endpoint unaffected");
        CellDiff changed = ValueCell(entry, "Endpoint 2");
        changed.Kind.Should().Be(CellChangeKind.Changed);
        changed.ReferenceValue.Should().Be("Right (Reference Plane)");
        changed.CurrentValue.Should().Be("Top (Reference Plane)");
    }

    // --- (h) Endpoint pure reorder -> NO changed cells ---
    [Fact]
    public void EndpointReorder_ProducesNoChangedCells()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("d1", endpoints: new[]
        {
            Ep("ref-a", "plane-a", "Left", "Reference Plane"),
            Ep("ref-b", "plane-b", "Right", "Reference Plane")
        }));
        current.Dimensions.Add(Dim("d1", endpoints: new[]
        {
            Ep("ref-b", "plane-b", "Right", "Reference Plane"), // same endpoints, swapped order
            Ep("ref-a", "plane-a", "Left", "Reference Plane")
        }));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        RelationDiffEntry entry = Rel(result, "d1");
        entry.HasChanges.Should().BeFalse("a reorder of identical endpoints is not a change");
        entry.Report.Rows
            .SelectMany(r => r.Cells.Values)
            .Should().OnlyContain(c => c.Kind == CellChangeKind.Unchanged);
        result.HasChanges.Should().BeFalse();
    }

    // --- (i) REPLACES the pre-v4 gating case. See the class remarks. ---

    /// <summary>
    /// The setup FamilyDiff used to prove suppression, asserting the opposite outcome. A reference
    /// captured before a coverage area existed has no dimensions and none of the later element
    /// categories; the current side has both. FamilyDiff suppressed all of it as "no baseline".
    /// This engine reports it, because it analyses the data rather than inferring intent from a
    /// version number — the tradeoff recorded in docs\PLAN.md, phase 2.
    /// </summary>
    [Fact]
    public void CoverageGapOnReference_ReportsAdditions_RatherThanSuppressingThem()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);

        // A connector present unchanged on both sides.
        foreach (FamilyReference side in new[] { reference, current })
        {
            ElementSnapshot conn = SampleFactory.Elem("Connector", "Supply Air", "conn-1");
            conn.Values["Radius"] = SampleFactory.Dbl(0.5);
            side.Elements.Add(conn);
        }
        // Element kinds and a dimension the reference capture never recorded.
        current.Elements.Add(SampleFactory.Elem("Reference Plane", "Center (Left/Right)", "rp-1"));
        current.Elements.Add(SampleFactory.Elem("Geometry", "Extrusion", "geo-1"));
        current.Dimensions.Add(Dim("c1", label: "Width"));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue("a coverage gap surfaces as additions, not as silence");

        RelationDiffEntry rel = Rel(result, "c1");
        rel.Kind.Should().Be(RowChangeKind.Added,
            "the reference has no dimension to match, so the current one is an addition");
        rel.HasChanges.Should().BeTrue();

        result.ElementDiffs.Single(e => e.Category == "Reference Plane").Kind
            .Should().Be(RowChangeKind.Added);
        result.ElementDiffs.Single(e => e.Category == "Geometry").Kind
            .Should().Be(RowChangeKind.Added);
        result.ElementDiffs.Single(e => e.Category == "Connector").Kind
            .Should().Be(RowChangeKind.Unchanged, "unchanged on both sides");
    }

    /// <summary>
    /// SchemaVersion must not reach the diff at all. FamilyDiff branched on it, and this library's
    /// readers promote every legacy version to canonical v1 — so a lingering read of it would be
    /// both meaningless and silent. Identical data under different declared versions must produce
    /// identical output.
    /// </summary>
    [Fact]
    public void SchemaVersion_DoesNotInfluenceTheDiff()
    {
        static (FamilyReference, FamilyReference) Build(int referenceVersion, int currentVersion)
        {
            FamilyReference reference = SampleFactory.Baseline();
            reference.SchemaVersion = referenceVersion;
            FamilyReference current = SampleFactory.Clone(reference);
            current.SchemaVersion = currentVersion;
            current.Elements.Add(SampleFactory.Elem("Reference Plane", "Center", "rp-1"));
            current.Dimensions.Add(Dim("c1", label: "Width"));
            return (reference, current);
        }

        var (oldReference, oldCurrent) = Build(referenceVersion: 3, currentVersion: 4);
        var (newReference, newCurrent) = Build(referenceVersion: 1, currentVersion: 1);

        FamilyDiffResult asLegacy = FamilyDiffEngine.Compare(oldReference, oldCurrent);
        FamilyDiffResult asCurrent = FamilyDiffEngine.Compare(newReference, newCurrent);

        asLegacy.ToDisplayText().Should().Be(asCurrent.ToDisplayText());
        asLegacy.HasChanges.Should().Be(asCurrent.HasChanges);
        asLegacy.RelationDiffs.Count.Should().Be(asCurrent.RelationDiffs.Count);
        asLegacy.ElementDiffs.Count.Should().Be(asCurrent.ElementDiffs.Count);
    }

    // --- (j) Alignment: null Label/Value/AreSegmentsEqual both sides ---
    [Fact]
    public void Alignment_OmitsLabelValueEqualRows_KeepsLocked()
    {
        var (reference, current) = CleanPair();
        RelationEndpoint[] eps =
        {
            Ep("ra", "pa", "Left", "Reference Plane"),
            Ep("rb", "pb", "Wall", "Walls")
        };
        reference.Dimensions.Add(Dim("al1", kind: "Alignment", label: null, value: null,
            valueString: null, styleType: null, equal: null, segmentCount: 0, endpoints: eps));
        current.Dimensions.Add(Dim("al1", kind: "Alignment", label: null, value: null,
            valueString: null, styleType: null, equal: null, segmentCount: 0, endpoints: eps));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        RelationDiffEntry entry = Rel(result, "al1");
        entry.Category.Should().Be("Alignment");
        var rowNames = entry.Report.Rows.Select(r => r.ParameterName).ToList();
        rowNames.Should().NotContain("Label");
        rowNames.Should().NotContain("Value");
        rowNames.Should().NotContain("Equal Constraint");
        rowNames.Should().Contain("Locked");
    }

    // --- (k) Entry Name fallbacks ---
    [Fact]
    public void EntryName_LabeledUsesLabel_UnlabeledJoinsEndpointNames()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("lbl", label: "Overall Width"));
        current.Dimensions.Add(Dim("lbl", label: "Overall Width"));
        RelationEndpoint[] eps =
        {
            Ep("ra", "pa", "Left", "Reference Plane"),
            Ep("rb", "pb", "Right", "Reference Plane")
        };
        reference.Dimensions.Add(Dim("unl", label: null, endpoints: eps));
        current.Dimensions.Add(Dim("unl", label: null, endpoints: eps));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        Rel(result, "lbl").Name.Should().Be("Overall Width");
        Rel(result, "unl").Name.Should().Be("Left <-> Right");
    }

    // --- (l) ToDisplayText surfaces changed relations ---
    [Fact]
    public void ToDisplayText_ListsChangedRelations()
    {
        var (reference, current) = CleanPair();
        reference.Dimensions.Add(Dim("d1", label: "Width"));
        current.Dimensions.Add(Dim("d1", label: "Depth"));

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        string text = result.ToDisplayText();
        text.Should().Contain("1 changed relation(s)");
        text.Should().Contain("Dimension: Depth");
    }
}
