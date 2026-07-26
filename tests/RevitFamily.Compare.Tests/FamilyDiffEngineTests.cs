namespace RevitFamily.Compare.Tests;

/// <summary>
/// Table-driven coverage for <see cref="FamilyDiffEngine.Compare"/>: the added/removed/changed
/// parameter and type detections, formula-first cell evaluation, and the summary text.
/// </summary>
/// <remarks>
/// Migrated verbatim in substance from FamilyDiff's
/// <c>Tests.Unit\DiffEngine\FamilyDiffEngineTests.cs</c> (NUnit) — same cases, same assertions,
/// expressed in xunit + FluentAssertions.
/// </remarks>
public class FamilyDiffEngineTests
{
    /// <summary>
    /// Throws rather than returning null when the row is absent. The original returned
    /// <c>FirstOrDefault</c> and let a missing row fail as "expected Added, was null"; a throwing
    /// lookup says which row is missing, and — more importantly — makes it impossible to write
    /// <c>Row(r, "x")?.Kind.Should()...</c>, where the null-conditional would swallow the whole
    /// assertion chain and leave the test silently vacuous.
    /// </summary>
    private static ParameterDiffRow Row(FamilyDiffResult result, string name) =>
        result.Rows.FirstOrDefault(x => x.ParameterName == name)
        ?? throw new InvalidOperationException($"No diff row named '{name}'.");

    [Fact]
    public void IdenticalSnapshots_NoChanges_EmptyRowsSemantics()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeFalse();
        // No-change must produce an explicitly empty result the UI shows as "no differences".
        result.Rows.Should().OnlyContain(row => row.Kind == RowChangeKind.Unchanged);
        result.AddedTypes.Should().BeEmpty();
        result.RemovedTypes.Should().BeEmpty();
    }

    [Fact]
    public void AddedParameter_ReportedAsAddedRow()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.Add(SampleFactory.Param("Depth", SampleFactory.LengthSpec, "Double"));
        foreach (FamilyTypeSnapshot t in current.Types) t.Values["Depth"] = SampleFactory.Dbl(0.5);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Depth").Kind.Should().Be(RowChangeKind.Added);
    }

    [Fact]
    public void RemovedParameter_ReportedAsRemovedRow()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.RemoveAll(p => p.Name == "Height");
        foreach (FamilyTypeSnapshot t in current.Types) t.Values.Remove("Height");

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Height").Kind.Should().Be(RowChangeKind.Removed);
    }

    [Fact]
    public void AddedType_ReportedInAddedTypes()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.Add(new FamilyTypeSnapshot
        {
            Name = "C",
            Values =
            {
                { "Width", SampleFactory.Dbl(5.0) },
                { "Height", SampleFactory.Dbl(6.0) }
            }
        });

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        result.AddedTypes.Should().Contain("C");
        result.RemovedTypes.Should().BeEmpty();
    }

    [Fact]
    public void RemovedType_ReportedInRemovedTypes()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.RemoveAll(t => t.Name == "B");

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        result.RemovedTypes.Should().Contain("B");
        result.AddedTypes.Should().BeEmpty();
    }

    [Fact]
    public void ChangedValue_ReportedAsChangedCellInThatType()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.First(t => t.Name == "A").Values["Width"] = SampleFactory.Dbl(9.0);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        CellDiff cell = Row(result, "Width").Cells["A"];
        cell.Kind.Should().Be(CellChangeKind.Changed);
        // The other type's cell for the same parameter is unchanged.
        Row(result, "Width").Cells["B"].Kind.Should().Be(CellChangeKind.Unchanged);
    }

    // --- Formula-first evaluation: when either side has a formula, cells compare and display
    // the formula ("= <formula>"); per-type values are only compared when neither side has one.
    // A formula is family-wide, so a formula change surfaces in EVERY type cell of the row.

    [Fact]
    public void FormulaAdded_DefinitionChangedRow_AndCellsShowFormulaVsValue()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Height").Formula = "Width * 3";

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Height").Kind.Should().Be(RowChangeKind.DefinitionChanged);
        CellDiff cell = Row(result, "Height").Cells["A"];
        cell.Kind.Should().Be(CellChangeKind.Changed);
        cell.ReferenceValue.Should().Be("2"); // no formula on the reference side: raw value
        cell.CurrentValue.Should().Be("= Width * 3");
    }

    [Fact]
    public void FormulaChanged_EveryTypeCellShowsOldAndNewFormula()
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Parameters.First(p => p.Name == "Height").Formula = "Width * 2";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Height").Formula = "Width * 3";

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Height").Kind.Should().Be(RowChangeKind.DefinitionChanged);
        foreach (string typeName in new[] { "A", "B" })
        {
            CellDiff cell = Row(result, "Height").Cells[typeName];
            cell.Kind.Should().Be(CellChangeKind.Changed, "type " + typeName);
            cell.ReferenceValue.Should().Be("= Width * 2");
            cell.CurrentValue.Should().Be("= Width * 3");
        }
    }

    [Fact]
    public void FormulaRemoved_CellsShowFormulaVsValue()
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Parameters.First(p => p.Name == "Height").Formula = "Width * 2";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Height").Formula = null;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Height").Kind.Should().Be(RowChangeKind.DefinitionChanged);
        CellDiff cell = Row(result, "Height").Cells["B"];
        cell.Kind.Should().Be(CellChangeKind.Changed);
        cell.ReferenceValue.Should().Be("= Width * 2");
        cell.CurrentValue.Should().Be("4"); // formula gone: raw value
    }

    [Fact]
    public void SameFormula_DerivedValueDriftIsIgnored()
    {
        // The formula didn't change, only its computed result (driven by input parameters,
        // which flag their own rows). Formula-first: the cell must read Unchanged.
        FamilyReference reference = SampleFactory.Baseline();
        reference.Parameters.First(p => p.Name == "Height").Formula = "Width * 2";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.First(t => t.Name == "A").Values["Height"] = SampleFactory.Dbl(99.0);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        Row(result, "Height").Kind.Should().Be(RowChangeKind.Unchanged);
        Row(result, "Height").Cells["A"].Kind.Should().Be(CellChangeKind.Unchanged);
        Row(result, "Height").Cells["A"].ReferenceValue.Should().Be("= Width * 2");
        result.HasChanges.Should().BeFalse("an unchanged formula alone must not flag the family");
    }

    [Fact]
    public void WhitespaceFormula_TreatedAsNoFormula_ValuesCompared()
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Parameters.First(p => p.Name == "Height").Formula = "   ";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.First(t => t.Name == "A").Values["Height"] = SampleFactory.Dbl(99.0);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        CellDiff cell = Row(result, "Height").Cells["A"];
        cell.Kind.Should().Be(CellChangeKind.Changed);
        cell.CurrentValue.Should().Be("99", "blank formula must not hijack the display");
    }

    [Fact]
    public void FormulaOnRemovedTypeCell_KeepsRemovedKind()
    {
        // Removed/added CELLS keep their kind; formula-first only affects present-vs-present cells.
        FamilyReference reference = SampleFactory.Baseline();
        reference.Parameters.First(p => p.Name == "Height").Formula = "Width * 2";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.First(t => t.Name == "A").Values.Remove("Height");

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        CellDiff cell = Row(result, "Height").Cells["A"];
        cell.Kind.Should().Be(CellChangeKind.Removed);
        cell.ReferenceValue.Should().Be("= Width * 2");
        cell.CurrentValue.Should().BeNull();
    }

    [Fact]
    public void ChangedDataType_ReportedAsDefinitionChangedRow()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Width").DataTypeId = SampleFactory.NumberSpec;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Width").Kind.Should().Be(RowChangeKind.DefinitionChanged);
    }

    [Fact]
    public void ChangedGroup_ReportedAsDefinitionChangedRow()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Width").GroupTypeId = SampleFactory.DataGroup;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Width").Kind.Should().Be(RowChangeKind.DefinitionChanged);
    }

    [Fact]
    public void ChangedInstanceFlag_ReportedAsDefinitionChangedRow()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Width").IsInstance = true;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Width").Kind.Should().Be(RowChangeKind.DefinitionChanged);
    }

    [Fact]
    public void ValueRemovedFromOneType_ReportedAsRemovedCell_AndCountedInSummary()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.First(t => t.Name == "A").Values.Remove("Width");

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        // The parameter still exists in both snapshots: the row survives, only the cell changes.
        Row(result, "Width").Kind.Should().Be(RowChangeKind.Unchanged);
        Row(result, "Width").Cells["A"].Kind.Should().Be(CellChangeKind.Removed);
        result.ToDisplayText().Should().Contain("1 changed value(s)");
    }

    [Fact]
    public void ValueAddedToOneType_ReportedAsAddedCell_AndCountedInSummary()
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Types.First(t => t.Name == "A").Values.Remove("Width");
        FamilyReference current = SampleFactory.Baseline();

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Width").Kind.Should().Be(RowChangeKind.Unchanged);
        Row(result, "Width").Cells["A"].Kind.Should().Be(CellChangeKind.Added);
        result.ToDisplayText().Should().Contain("1 changed value(s)");
    }

    [Fact]
    public void ChangedStorageType_ReportedAsDefinitionChangedRow()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Width").StorageType = "String";

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        Row(result, "Width").Kind.Should().Be(RowChangeKind.DefinitionChanged);
    }

    [Fact]
    public void ToDisplayText_NonEmpty_WhenChangesExist()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Types.First(t => t.Name == "A").Values["Width"] = SampleFactory.Dbl(9.0);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.ToDisplayText().Should().NotBeNullOrEmpty();
    }
}
