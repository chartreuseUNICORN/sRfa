namespace sRvt.Compare.Tests;

/// <summary>
/// Element-level diff coverage: materials, images, nested families, connectors. Elements are
/// matched by UniqueId first, then Category+Name; each entry carries a nested report whose cells use
/// the "Value"/"Association" pseudo-column keys.
/// </summary>
/// <remarks>
/// Migrated from FamilyDiff's <c>Tests.Unit\DiffEngine\ElementDiffTests.cs</c> (NUnit).
/// </remarks>
public class ElementDiffTests
{
    /// <summary>
    /// Baseline pair with NO family-parameter differences, so any HasChanges comes from the
    /// elements under test.
    /// </summary>
    private static (FamilyReference reference, FamilyReference current) CleanPair()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        return (reference, current);
    }

    private static ElementDiffEntry Entry(FamilyDiffResult result, string name) =>
        result.ElementDiffs.FirstOrDefault(e => e.Name == name)
        ?? throw new InvalidOperationException($"No element diff entry named '{name}'.");

    [Fact]
    public void IdenticalElements_NoChanges()
    {
        var (reference, current) = CleanPair();
        foreach (FamilyReference side in new[] { reference, current })
        {
            ElementSnapshot conn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
            conn.Values["Radius"] = SampleFactory.Dbl(0.5);
            conn.Associations["Radius"] = "Width";
            side.Elements.Add(conn);
        }

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeFalse();
        Entry(result, "Supply Air").HasChanges.Should().BeFalse();
        Entry(result, "Supply Air").Kind.Should().Be(RowChangeKind.Unchanged);
    }

    [Fact]
    public void ChangedElementValue_MatchedByUniqueId_ReportsChangedValueCell()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        reference.Elements.Add(refConn);
        // Renamed AND changed: UniqueId keeps them matched.
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air Renamed", "uid-1");
        curConn.Values["Radius"] = SampleFactory.Dbl(0.75);
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        ElementDiffEntry entry = Entry(result, "Supply Air Renamed"); // current-side identity wins
        entry.Kind.Should().Be(RowChangeKind.Unchanged, "matched, not add/remove");
        entry.HasChanges.Should().BeTrue();
        CellDiff cell = entry.Report.Rows.Single(r => r.ParameterName == "Radius").Cells["Value"];
        cell.Kind.Should().Be(CellChangeKind.Changed);
        cell.ReferenceValue.Should().Be("0.5");
        cell.CurrentValue.Should().Be("0.75");
    }

    [Fact]
    public void AddedElement_ReportsAddedKind_AndAddedRows()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot mat = SampleFactory.Elem("Material", "Steel", "uid-m1");
        mat.Values["Transparency"] = SampleFactory.Int(0);
        current.Elements.Add(mat);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        ElementDiffEntry entry = Entry(result, "Steel");
        entry.Kind.Should().Be(RowChangeKind.Added);
        entry.HasChanges.Should().BeTrue();
        ParameterDiffRow row = entry.Report.Rows.Single();
        row.Kind.Should().Be(RowChangeKind.Added, "sage full-row fill in the grid");
        row.Cells["Value"].Kind.Should().Be(CellChangeKind.Added);
    }

    [Fact]
    public void RemovedElement_ReportsRemovedKind()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot img = SampleFactory.Elem("Image", "Logo", "uid-i1");
        img.Values["Path"] = SampleFactory.Str(@"C:\img\logo.png");
        reference.Elements.Add(img);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        ElementDiffEntry entry = Entry(result, "Logo");
        entry.Kind.Should().Be(RowChangeKind.Removed);
        entry.Report.Rows.Single().Kind.Should().Be(RowChangeKind.Removed);
        entry.Report.Rows.Single().Cells["Value"].Kind.Should().Be(CellChangeKind.Removed);
    }

    [Fact]
    public void AssociationRetargeted_ValueUnchanged_ReportsChangedAssociationCell()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        refConn.Associations["Radius"] = "Width";
        reference.Elements.Add(refConn);
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        curConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        curConn.Associations["Radius"] = "Height"; // retargeted to a different family parameter
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        ParameterDiffRow row = Entry(result, "Supply Air").Report.Rows.Single();
        row.Cells["Value"].Kind.Should().Be(CellChangeKind.Unchanged);
        CellDiff assoc = row.Cells["Association"];
        assoc.Kind.Should().Be(CellChangeKind.Changed);
        assoc.ReferenceValue.Should().Be("Width");
        assoc.CurrentValue.Should().Be("Height");
    }

    [Fact]
    public void AssociationRemoved_ReportsRemovedAssociationCell()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        refConn.Associations["Radius"] = "Width";
        reference.Elements.Add(refConn);
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        curConn.Values["Radius"] = SampleFactory.Dbl(0.5); // same value, association gone
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        CellDiff assoc = Entry(result, "Supply Air").Report.Rows.Single().Cells["Association"];
        assoc.Kind.Should().Be(CellChangeKind.Removed);
    }

    [Fact]
    public void UnassociatedParameter_GetsNoAssociationCell()
    {
        var (reference, current) = CleanPair();
        foreach (FamilyReference side in new[] { reference, current })
        {
            ElementSnapshot conn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
            conn.Values["Radius"] = SampleFactory.Dbl(0.5);
            side.Elements.Add(conn);
        }

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ParameterDiffRow row = Entry(result, "Supply Air").Report.Rows.Single();
        row.Cells.ContainsKey("Association").Should().BeFalse(
            "no Association pseudo-column when no side has an association");
    }

    [Fact]
    public void SameNameDifferentUniqueId_MatchesByCategoryAndName_NotAddRemove()
    {
        // Delete + recreate with the same name: UniqueId differs, Category+Name pairs them.
        var (reference, current) = CleanPair();
        ElementSnapshot refMat = SampleFactory.Elem("Material", "Steel", "uid-old");
        refMat.Values["Transparency"] = SampleFactory.Int(0);
        reference.Elements.Add(refMat);
        ElementSnapshot curMat = SampleFactory.Elem("Material", "Steel", "uid-new");
        curMat.Values["Transparency"] = SampleFactory.Int(40);
        current.Elements.Add(curMat);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.ElementDiffs.Should().HaveCount(1, "paired, not Removed+Added");
        ElementDiffEntry entry = Entry(result, "Steel");
        entry.Kind.Should().Be(RowChangeKind.Unchanged);
        entry.Report.Rows.Single(r => r.ParameterName == "Transparency")
            .Cells["Value"].Kind.Should().Be(CellChangeKind.Changed);

        // Literal mode reports the recreation itself, not just its consequences: the pair only
        // reached Category+Name matching BECAUSE the UniqueId changed, and that change is recorded
        // in the capture, so leaving it unreported would be the silent half of a real edit.
        entry.Report.Rows.Single(r => r.ParameterName == "Element UniqueId")
            .Cells["Value"].Should().Match<CellDiff>(c =>
                c.ReferenceValue == "uid-old" && c.CurrentValue == "uid-new" &&
                c.Kind == CellChangeKind.Changed);
    }

    [Fact]
    public void SameCategoryName_DifferentCategory_NotMatched()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refElem = SampleFactory.Elem("Material", "Shared Name", "uid-a");
        reference.Elements.Add(refElem);
        ElementSnapshot curElem = SampleFactory.Elem("Image", "Shared Name", "uid-b");
        current.Elements.Add(curElem);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.ElementDiffs.Should().HaveCount(2);
        result.ElementDiffs.Single(e => e.Category == "Material").Kind
            .Should().Be(RowChangeKind.Removed);
        result.ElementDiffs.Single(e => e.Category == "Image").Kind
            .Should().Be(RowChangeKind.Added);
    }

    [Fact]
    public void ToDisplayText_ListsChangedElements()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        reference.Elements.Add(refConn);
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        curConn.Values["Radius"] = SampleFactory.Dbl(0.75);
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        string text = result.ToDisplayText();
        text.Should().Contain("1 changed element(s)");
        text.Should().Contain("Connector: Supply Air");
    }

    [Fact]
    public void RenamedElement_SameUniqueId_NoOtherChange_SurfacesElementNameRow()
    {
        // A pure rename must NOT be silent: the entry leads with an "Element Name" row.
        var (reference, current) = CleanPair();
        ElementSnapshot refMat = SampleFactory.Elem("Material", "Steel", "uid-1");
        refMat.Values["Transparency"] = SampleFactory.Int(0);
        reference.Elements.Add(refMat);
        ElementSnapshot curMat = SampleFactory.Elem("Material", "Weathered Steel", "uid-1");
        curMat.Values["Transparency"] = SampleFactory.Int(0);
        current.Elements.Add(curMat);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue("a rename is a difference");
        ElementDiffEntry entry = Entry(result, "Weathered Steel");
        entry.HasChanges.Should().BeTrue();
        ParameterDiffRow nameRow = entry.Report.Rows.First();
        nameRow.ParameterName.Should().Be("Element Name");
        nameRow.Cells["Value"].ReferenceValue.Should().Be("Steel");
        nameRow.Cells["Value"].CurrentValue.Should().Be("Weathered Steel");
        nameRow.Cells["Value"].Kind.Should().Be(CellChangeKind.Changed);
        entry.Report.Rows.Single(r => r.ParameterName == "Transparency")
            .Cells["Value"].Kind.Should().Be(CellChangeKind.Unchanged);
    }

    [Fact]
    public void OrphanAssociation_WithoutValueEntry_StillGetsARow()
    {
        // Robustness for hand-edited/older graphs: an association key absent from Values must
        // not vanish - it gets a row with only an Association cell.
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Associations["Radius"] = "Width"; // no Values["Radius"]
        reference.Elements.Add(refConn);
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        ParameterDiffRow row = Entry(result, "Supply Air").Report.Rows.Single();
        row.ParameterName.Should().Be("Radius");
        row.Cells.ContainsKey("Value").Should().BeFalse("no value on either side");
        row.Cells["Association"].Kind.Should().Be(CellChangeKind.Removed);
        row.Kind.Should().Be(RowChangeKind.Removed,
            "association only on reference side is itself a removal -> full-row fill");
    }

    [Fact]
    public void MatchedElement_ParamOnlyOnCurrent_RowKindAdded()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        reference.Elements.Add(refConn);
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        curConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        curConn.Values["Flow Direction"] = SampleFactory.Int(1); // present only on current
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ElementDiffEntry entry = Entry(result, "Supply Air");
        entry.Kind.Should().Be(RowChangeKind.Unchanged, "matched element");
        entry.HasChanges.Should().BeTrue();
        ParameterDiffRow row = entry.Report.Rows.Single(r => r.ParameterName == "Flow Direction");
        row.Kind.Should().Be(RowChangeKind.Added);
        row.Cells["Value"].Kind.Should().Be(CellChangeKind.Added);
    }

    [Fact]
    public void MatchedElement_ParamOnlyOnReference_RowKindRemoved()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        refConn.Values["Flow Direction"] = SampleFactory.Int(1); // present only on reference
        reference.Elements.Add(refConn);
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        curConn.Values["Radius"] = SampleFactory.Dbl(0.5);
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ElementDiffEntry entry = Entry(result, "Supply Air");
        entry.Kind.Should().Be(RowChangeKind.Unchanged, "matched element");
        entry.HasChanges.Should().BeTrue();
        ParameterDiffRow row = entry.Report.Rows.Single(r => r.ParameterName == "Flow Direction");
        row.Kind.Should().Be(RowChangeKind.Removed);
        row.Cells["Value"].Kind.Should().Be(CellChangeKind.Removed);
    }

    [Fact]
    public void MatchedElement_ValueOnOneSide_AssociationOnOther_RowStaysUnchanged()
    {
        var (reference, current) = CleanPair();
        ElementSnapshot refConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        refConn.Values["Radius"] = SampleFactory.Dbl(0.5); // no association
        reference.Elements.Add(refConn);
        ElementSnapshot curConn = SampleFactory.Elem("Connector", "Supply Air", "uid-1");
        curConn.Associations["Radius"] = "Width"; // no value
        current.Elements.Add(curConn);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ParameterDiffRow row = Entry(result, "Supply Air").Report.Rows.Single(r => r.ParameterName == "Radius");
        row.Kind.Should().Be(RowChangeKind.Unchanged, "present on both sides");
        row.Cells["Value"].Kind.Should().Be(CellChangeKind.Removed);
        row.Cells["Association"].Kind.Should().Be(CellChangeKind.Added);
    }

    [Fact]
    public void NullElementLists_CompareCleanly()
    {
        // A hand-edited or legacy graph can carry a null (not empty) element list. The model
        // pre-initializes the collection and the readers replace explicit nulls, but the engine
        // must not depend on either having happened. `null!` is deliberate: it forces the case the
        // engine's `?? new List<>()` guards exist for.
        var (reference, current) = CleanPair();
        reference.Elements = null!;
        current.Elements = null!;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeFalse();
        result.ElementDiffs.Should().BeEmpty();
    }
}
