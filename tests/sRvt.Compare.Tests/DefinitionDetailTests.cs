namespace sRvt.Compare.Tests;

/// <summary>
/// Coverage for the definition-detail surface: per-row <see cref="ParameterDef"/> references on
/// <see cref="ParameterDiffRow"/>, <see cref="FamilyDiffEngine.GetDefinitionChanges"/>, and the
/// resulting <see cref="FamilyDiffResult.ToDisplayText"/> rendering.
/// </summary>
/// <remarks>
/// Migrated from FamilyDiff's <c>Tests.Unit\DiffEngine\DefinitionDetailTests.cs</c> (NUnit).
/// </remarks>
public class DefinitionDetailTests
{
    private static ParameterDiffRow Row(FamilyDiffResult result, string name) =>
        result.Rows.FirstOrDefault(x => x.ParameterName == name)
        ?? throw new InvalidOperationException($"No diff row named '{name}'.");

    // --- ParameterDiffRow.ReferenceDefinition / CurrentDefinition population ---

    [Fact]
    public void UnchangedRow_CarriesBothDefinitions()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ParameterDiffRow row = Row(result, "Width");
        row.ReferenceDefinition.Should().NotBeNull();
        row.CurrentDefinition.Should().NotBeNull();
    }

    [Fact]
    public void DefinitionChangedRow_CarriesBothDefinitions()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Width").DataTypeId = SampleFactory.NumberSpec;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ParameterDiffRow row = Row(result, "Width");
        row.Kind.Should().Be(RowChangeKind.DefinitionChanged);
        row.ReferenceDefinition.Should().NotBeNull();
        row.CurrentDefinition.Should().NotBeNull();
        row.ReferenceDefinition.DataTypeId.Should().Be(SampleFactory.LengthSpec);
        row.CurrentDefinition.DataTypeId.Should().Be(SampleFactory.NumberSpec);
    }

    [Fact]
    public void AddedRow_NullReferenceDefinition_NonNullCurrentDefinition()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.Add(SampleFactory.Param("Depth", SampleFactory.LengthSpec, "Double"));
        foreach (FamilyTypeSnapshot t in current.Types) t.Values["Depth"] = SampleFactory.Dbl(0.5);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ParameterDiffRow row = Row(result, "Depth");
        row.Kind.Should().Be(RowChangeKind.Added);
        row.ReferenceDefinition.Should().BeNull();
        row.CurrentDefinition.Should().NotBeNull();
    }

    [Fact]
    public void RemovedRow_NonNullReferenceDefinition_NullCurrentDefinition()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.RemoveAll(p => p.Name == "Height");
        foreach (FamilyTypeSnapshot t in current.Types) t.Values.Remove("Height");

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ParameterDiffRow row = Row(result, "Height");
        row.Kind.Should().Be(RowChangeKind.Removed);
        row.ReferenceDefinition.Should().NotBeNull();
        row.CurrentDefinition.Should().BeNull();
    }

    [Fact]
    public void ElementReportRows_BothDefinitionsStayNull()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        ElementSnapshot refElem = SampleFactory.Elem("Material", "Steel", "mat-1");
        refElem.Values["Color"] = SampleFactory.Str("Grey");
        reference.Elements.Add(refElem);
        ElementSnapshot curElem = SampleFactory.Elem("Material", "Steel", "mat-1");
        curElem.Values["Color"] = SampleFactory.Str("Red");
        current.Elements.Add(curElem);

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        ElementDiffEntry entry = result.ElementDiffs.First(e => e.UniqueId == "mat-1");
        entry.Report.Rows.Should().NotBeEmpty();
        foreach (ParameterDiffRow row in entry.Report.Rows)
        {
            row.ReferenceDefinition.Should().BeNull();
            row.CurrentDefinition.Should().BeNull();
        }
    }

    // --- FamilyDiffEngine.GetDefinitionChanges ---

    [Fact]
    public void GetDefinitionChanges_DataTypeIdDiffers_ReportsField()
    {
        ParameterDef a = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double");
        ParameterDef b = SampleFactory.Param("Width", SampleFactory.NumberSpec, "Double");

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("DataTypeId");
        changes[0].ReferenceValue.Should().Be(SampleFactory.LengthSpec);
        changes[0].CurrentValue.Should().Be(SampleFactory.NumberSpec);
    }

    [Fact]
    public void GetDefinitionChanges_GroupTypeIdDiffers_ReportsField()
    {
        ParameterDef a = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double", group: SampleFactory.DimensionsGroup);
        ParameterDef b = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double", group: SampleFactory.DataGroup);

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("GroupTypeId");
        changes[0].ReferenceValue.Should().Be(SampleFactory.DimensionsGroup);
        changes[0].CurrentValue.Should().Be(SampleFactory.DataGroup);
    }

    [Fact]
    public void GetDefinitionChanges_IsInstanceDiffers_RendersTypeAndInstance()
    {
        ParameterDef a = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double", isInstance: false);
        ParameterDef b = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double", isInstance: true);

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("IsInstance");
        changes[0].ReferenceValue.Should().Be("Type");
        changes[0].CurrentValue.Should().Be("Instance");
    }

    [Fact]
    public void GetDefinitionChanges_FormulaDiffers_ReportsField()
    {
        ParameterDef a = SampleFactory.Param("Height", SampleFactory.LengthSpec, "Double");
        ParameterDef b = SampleFactory.Param("Height", SampleFactory.LengthSpec, "Double", formula: "Width * 2");

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("Formula");
        changes[0].ReferenceValue.Should().BeNull();
        changes[0].CurrentValue.Should().Be("Width * 2");
    }

    [Fact]
    public void GetDefinitionChanges_StorageTypeDiffers_ReportsField()
    {
        ParameterDef a = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double");
        ParameterDef b = SampleFactory.Param("Width", SampleFactory.LengthSpec, "String");

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("StorageType");
        changes[0].ReferenceValue.Should().Be("Double");
        changes[0].CurrentValue.Should().Be("String");
    }

    [Fact]
    public void GetDefinitionChanges_IsSharedDiffers_RendersBoolStrings()
    {
        ParameterDef a = SampleFactory.Param("Manufacturer", SampleFactory.TextSpec, "String", isShared: false);
        ParameterDef b = SampleFactory.Param("Manufacturer", SampleFactory.TextSpec, "String", isShared: true);

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("IsShared");
        changes[0].ReferenceValue.Should().Be("False");
        changes[0].CurrentValue.Should().Be("True");
    }

    [Fact]
    public void GetDefinitionChanges_SharedGuidDiffers_NullToGuid()
    {
        ParameterDef a = SampleFactory.Param("Manufacturer", SampleFactory.TextSpec, "String", sharedGuid: null);
        ParameterDef b = SampleFactory.Param("Manufacturer", SampleFactory.TextSpec, "String",
            sharedGuid: "11111111-2222-3333-4444-555555555555");

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("SharedGuid");
        changes[0].ReferenceValue.Should().BeNull();
        changes[0].CurrentValue.Should().Be("11111111-2222-3333-4444-555555555555");
    }

    [Fact]
    public void GetDefinitionChanges_BuiltInIdDiffers_BuiltinToNull()
    {
        ParameterDef a = SampleFactory.Param("Material", SampleFactory.TextSpec, "ElementId", builtInId: "STRUCTURAL_MATERIAL_PARAM");
        ParameterDef b = SampleFactory.Param("Material", SampleFactory.TextSpec, "ElementId", builtInId: null);

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(1);
        changes[0].FieldName.Should().Be("BuiltInId");
        changes[0].ReferenceValue.Should().Be("STRUCTURAL_MATERIAL_PARAM");
        changes[0].CurrentValue.Should().BeNull();
    }

    [Fact]
    public void GetDefinitionChanges_MultipleFieldsDiffer_ReturnsBothInFieldOrder()
    {
        ParameterDef a = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double");
        ParameterDef b = SampleFactory.Param("Width", SampleFactory.NumberSpec, "String");

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().HaveCount(2);
        changes[0].FieldName.Should().Be("DataTypeId");
        changes[1].FieldName.Should().Be("StorageType");
    }

    [Fact]
    public void GetDefinitionChanges_IdenticalDefinitions_ReturnsEmpty()
    {
        ParameterDef a = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double");
        ParameterDef b = SampleFactory.Param("Width", SampleFactory.LengthSpec, "Double");

        List<DefinitionFieldChange> changes = FamilyDiffEngine.GetDefinitionChanges(a, b);

        changes.Should().BeEmpty();
    }

    // --- ToDisplayText rendering ---

    [Fact]
    public void ToDisplayText_IsInstanceFlip_RendersFieldDetail()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        current.Parameters.First(p => p.Name == "Width").IsInstance = true;

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        result.ToDisplayText().Should().Contain("DefinitionChanged: IsInstance Type->Instance");
    }

    [Fact]
    public void ToDisplayText_TwoFieldChange_ListsBoth()
    {
        FamilyReference reference = SampleFactory.Baseline();
        FamilyReference current = SampleFactory.Clone(reference);
        ParameterDef widthDef = current.Parameters.First(p => p.Name == "Width");
        widthDef.DataTypeId = SampleFactory.NumberSpec;
        widthDef.StorageType = "String";

        FamilyDiffResult result = FamilyDiffEngine.Compare(reference, current);

        string text = result.ToDisplayText();
        text.Should().Contain(
            "DefinitionChanged: DataTypeId " + SampleFactory.LengthSpec + "->" + SampleFactory.NumberSpec +
            ", StorageType Double->String");
    }

    [Fact]
    public void GetDefinitionChanges_AnotherVersionOfTheSameIds_IsNoChange()
    {
        ParameterDef a = SampleFactory.Param("Width", "autodesk.spec.aec:length-2.0.0", "Double", group: "autodesk.parameter.group:geometry-1.0.0");
        ParameterDef b = SampleFactory.Param("Width", "autodesk.spec.aec:length-2.0.1", "Double", group: "autodesk.parameter.group:geometry-1.0.1");

        FamilyDiffEngine.GetDefinitionChanges(a, b).Should().BeEmpty();
    }
}
