namespace RevitFamily.Compare.Tests;

/// <summary>
/// Coverage for the leading "Family Category" row: a change in the family document's category is
/// surfaced as a synthesized row prepended to <see cref="FamilyDiffResult.Rows"/>, present in every
/// type column. Null on either side is treated as unknown and never reported as a change.
/// </summary>
/// <remarks>
/// Migrated from FamilyDiff's <c>Tests.Unit\DiffEngine\CategoryDiffTests.cs</c>. One case did not
/// come across: <c>CategoryRow_ViewModel_HasNoDefinition_SoNoChevron</c> asserted against
/// <c>DiffRowViewModel</c> and <c>ParameterNameCue</c>, which are FamilyDiff UI types. It covers the
/// UI's reaction to this row rather than the row itself, so it stays with the UI it tests.
/// </remarks>
public class CategoryDiffTests
{
    [Fact]
    public void CategoryChanged_PrependsFamilyCategoryRow_WithChangedCellInEveryType()
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Category = "Doors";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Category = "Windows";

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.HasChanges.Should().BeTrue();
        ParameterDiffRow row = result.Rows[0];
        row.ParameterName.Should().Be("Family Category");
        row.Kind.Should().Be(RowChangeKind.DefinitionChanged);
        row.ReferenceDefinition.Should().BeNull();
        row.CurrentDefinition.Should().BeNull();

        var typeNames = reference.Types.Select(t => t.Name)
            .Concat(current.Types.Select(t => t.Name)).Distinct();
        foreach (string? typeName in typeNames)
        {
            CellDiff cell = row.Cells[typeName!];
            cell.Kind.Should().Be(CellChangeKind.Changed);
            cell.ReferenceValue.Should().Be("Doors");
            cell.CurrentValue.Should().Be("Windows");
        }
    }

    [Fact]
    public void CategoryChanged_ToDisplayText_MentionsFamilyCategory()
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Category = "Doors";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Category = "Windows";

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.ToDisplayText().Should().Contain("Family Category");
    }

    [Fact]
    public void CategoryEqual_NoRow_NoChanges()
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Category = "Doors";
        FamilyReference current = SampleFactory.Clone(reference);
        current.Category = "Doors";

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.Rows.Any(r => r.ParameterName == "Family Category").Should().BeFalse();
        result.HasChanges.Should().BeFalse();
    }

    [Theory]
    [InlineData(null, "Doors")]
    [InlineData("Doors", null)]
    [InlineData(null, null)]
    public void CategoryNullOnEitherSide_TreatedAsUnknown_NoRow(string? refCategory, string? curCategory)
    {
        FamilyReference reference = SampleFactory.Baseline();
        reference.Category = refCategory;
        FamilyReference current = SampleFactory.Clone(reference);
        current.Category = curCategory;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.Rows.Any(r => r.ParameterName == "Family Category").Should().BeFalse();
        result.HasChanges.Should().BeFalse();
    }
}
