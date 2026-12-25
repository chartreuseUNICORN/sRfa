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

    // ---- geometry ----

    /// <summary>One element with one triangle, of a given height and at a given place.</summary>
    private static FamilyReference WithTriangle(double height, double x)
    {
        FamilyReference family = SampleFactory.Baseline();
        ElementSnapshot form = SampleFactory.Elem("Form", "Extrusion", "uid-1");
        var blob = new GeometryBlob
        {
            Meshes =
            {
                new MeshDef
                {
                    Vertices =
                    {
                        new PointDef { X = 0, Y = 0, Z = 0 }, new PointDef { X = 1, Y = 0, Z = 0 },
                        new PointDef { X = 0, Y = height, Z = 0 }
                    },
                    Triangles = { 0, 1, 2 }
                }
            }
        };
        var placement = new TransformDef
        {
            Origin = new PointDef { X = x, Y = 0, Z = 0 }, BasisX = new PointDef { X = 1, Y = 0, Z = 0 },
            BasisY = new PointDef { X = 0, Y = 1, Z = 0 }, BasisZ = new PointDef { X = 0, Y = 0, Z = 1 }, Scale = 1
        };
        string key = GeometryHasher.Shape(blob);
        family.Geometry = new Dictionary<string, GeometryBlob> { [key] = blob };
        form.Geometry = new NodeGeometry
        {
            Shapes =
            {
                new PlacedShape
                {
                    Shape = key, Placement = placement, PlacementHash = GeometryHasher.Placement(placement)
                }
            }
        };
        family.Elements.Add(form);
        return family;
    }

    private static ParameterDiffRow GeometryRow(ElementDiffEntry entry, string what) =>
        entry.Report.Rows.Single(r => r.ParameterName == "Geometry " + what);

    [Theory]
    [InlineData(1, 0, GeometryChange.Unchanged)]
    [InlineData(1, 3, GeometryChange.Moved)]
    [InlineData(2, 0, GeometryChange.ShapeChanged)]
    [InlineData(2, 3, GeometryChange.ShapeChangedAndMoved)]
    public void MatchedGeometry_TellsMovedFromReshaped(double height, double x, GeometryChange expected)
    {
        FamilyDiffResult result = FamilyDiffEngine.Compare(WithTriangle(1, 0), WithTriangle(height, x));

        ElementDiffEntry entry = Entry(result, "Extrusion");
        entry.Kind.Should().Be(RowChangeKind.Unchanged);
        entry.Geometry.Should().Be(expected);
        entry.HasChanges.Should().Be(expected != GeometryChange.Unchanged);
        GeometryRow(entry, "Shape").Cells.Values.Single().Kind.Should()
            .Be(height == 1 ? CellChangeKind.Unchanged : CellChangeKind.Changed);
        GeometryRow(entry, "Placement").Cells.Values.Single().Kind.Should()
            .Be(x == 0 ? CellChangeKind.Unchanged : CellChangeKind.Changed);
    }

    [Theory]
    [InlineData(false, RowChangeKind.Removed)]
    [InlineData(true, RowChangeKind.Added)]
    public void GeometryOnOneSideOfAMatch_IsGainedOrLost(bool gained, RowChangeKind expected)
    {
        FamilyReference with = WithTriangle(1, 0), without = WithTriangle(1, 0);
        without.Elements[0].Geometry = null;
        without.Geometry!.Clear();

        ElementDiffEntry entry = Entry(
            gained ? FamilyDiffEngine.Compare(without, with) : FamilyDiffEngine.Compare(with, without), "Extrusion");

        entry.Geometry.Should().BeNull();
        entry.HasChanges.Should().BeTrue();
        GeometryRow(entry, "Shape").Kind.Should().Be(expected);
        GeometryRow(entry, "Placement").Kind.Should().Be(expected);
    }

    [Theory]
    [InlineData(true, false, 0, GeometryChange.MaterialsNotCompared)]
    [InlineData(false, true, 0, GeometryChange.MaterialsNotCompared)]
    [InlineData(true, true, 0, GeometryChange.MaterialsNotCompared)]
    [InlineData(false, true, 3, GeometryChange.Moved)]
    public void MaterialsThatASummaryLeftOut_AreReportedAsNotCompared(bool before, bool after, double x, GeometryChange expected)
    {
        FamilyReference reference = WithTriangle(1, 0), current = WithTriangle(1, x);
        reference.Elements[0].Geometry!.Shapes[0].FaceMaterials = before ? [] : ["m1", "m2"];
        current.Elements[0].Geometry!.Shapes[0].FaceMaterials = after ? [] : ["m1", "m3"];

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ElementDiffEntry entry = Entry(result, "Extrusion");
        entry.Geometry.Should().Be(expected);
        GeometryRow(entry, "Materials").Cells.Values.Single().Kind.Should().Be(CellChangeKind.NotCompared);
        GeometryRow(entry, "Shape").Cells.Values.Single().Kind.Should().Be(CellChangeKind.Unchanged);
        (entry.HasChanges, result.HasChanges).Should().Be((true, true));
        result.ToDisplayText().Should().Contain("1 element(s) not fully compared")
            .And.Contain($"{(x == 0 ? 0 : 1)} changed cell(s); not compared: Geometry Materials");
    }

    /// <summary>Every capture from before geometry was read is such a side.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GeometryThatOneCaptureDidNotRead_IsNoDifference(bool oldIsReference)
    {
        FamilyReference now = WithTriangle(1, 0), old = WithTriangle(1, 0);
        old.Elements[0].Geometry = null;
        old.Geometry = null;

        FamilyDiffResult result = oldIsReference ? FamilyDiffEngine.Compare(old, now) : FamilyDiffEngine.Compare(now, old);

        result.HasChanges.Should().BeFalse();
        Entry(result, "Extrusion").Report.Rows.Should().NotContain(r => r.ParameterName!.StartsWith("Geometry"));
    }

    [Fact]
    public void AnAddedElement_ShowsItsGeometry()
    {
        FamilyReference before = WithTriangle(1, 0);
        before.Elements.Clear();

        ElementDiffEntry entry = Entry(FamilyDiffEngine.Compare(before, WithTriangle(1, 0)), "Extrusion");

        entry.Kind.Should().Be(RowChangeKind.Added);
        GeometryRow(entry, "Shape").Cells.Values.Single().Kind.Should().Be(CellChangeKind.Added);
    }

    // ---- combinations ----

    /// <summary>Two forms without geometry, and the combination that has their shape.</summary>
    private static FamilyReference WithCombination(double height, string idSuffix = "")
    {
        FamilyReference family = WithTriangle(height, 0);
        ElementSnapshot combination = family.Elements[0];
        combination.Category = "Geometry Combination";
        combination.Name = "GeomCombination";
        combination.UniqueId = "comb" + idSuffix;
        combination.Members = ["uid-a" + idSuffix, "uid-b" + idSuffix];
        family.Elements.Insert(0, SampleFactory.Elem("Form", "Extrusion", "uid-a" + idSuffix));
        family.Elements.Insert(1, SampleFactory.Elem("Form", "Blend", "uid-b" + idSuffix));
        return family;
    }

    private static ParameterDiffRow? MembersRow(FamilyDiffResult result) =>
        Entry(result, "GeomCombination").Report.Rows.SingleOrDefault(r => r.ParameterName == "Members");

    [Fact]
    public void ReshapingAMember_ReadsOnTheCombination()
    {
        FamilyDiffResult result = FamilyDiffEngine.Compare(WithCombination(1), WithCombination(2));

        Entry(result, "GeomCombination").Geometry.Should().Be(GeometryChange.ShapeChanged);
        MembersRow(result)!.Cells.Values.Single().Kind.Should().Be(CellChangeKind.Unchanged);
    }

    [Theory]
    [InlineData(DiffMode.Literal)]
    [InlineData(DiffMode.Structure)]
    public void AMemberThatLeaves_IsAChange(DiffMode mode)
    {
        FamilyReference after = WithCombination(1);
        after.Elements[2].Members!.RemoveAt(1);

        ParameterDiffRow row = MembersRow(FamilyDiffEngine.Compare(WithCombination(1), after, mode))!;

        row.Cells.Values.Single().Kind.Should().Be(CellChangeKind.Changed);
        row.Cells.Values.Single().ReferenceValue.Should().Be("uid-a, uid-b");
        row.Cells.Values.Single().CurrentValue.Should().Be("uid-a");
    }

    /// <summary>A rebuilt family has new UniqueIds, so its members are the same by category and name.</summary>
    [Fact]
    public void MembersOfARebuiltFamily_AreTheSameInStructureMode()
    {
        FamilyReference rebuilt = WithCombination(1, "-new");

        FamilyDiffEngine.Compare(WithCombination(1), rebuilt, DiffMode.Structure).HasChanges.Should().BeFalse();

        rebuilt.Elements[1].Name = "Sweep";
        MembersRow(FamilyDiffEngine.Compare(WithCombination(1), rebuilt, DiffMode.Structure))!
            .Cells.Values.Single().Kind.Should().Be(CellChangeKind.Changed, "another form is combined");
    }

    [Fact]
    public void MembersThatOneCaptureDidNotRecord_AreNoDifference()
    {
        FamilyReference without = WithCombination(1);
        without.Elements[2].Members = null;

        FamilyDiffResult result = FamilyDiffEngine.Compare(without, WithCombination(1));

        result.HasChanges.Should().BeFalse();
        MembersRow(result).Should().BeNull();
    }
}
