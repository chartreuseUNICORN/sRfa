using System.Globalization;

namespace sRvt.Compare.Tests;

/// <summary>
/// Builders for representative <see cref="FamilyReference"/> graphs used across the diff-engine
/// cases. Migrated from FamilyDiff's <c>Tests.Unit\DiffEngine\SampleFactory.cs</c> so the ported
/// cases keep exercising the same shapes. ForgeTypeId strings mirror the real TypeId format but are
/// opaque to the POCOs.
/// </summary>
/// <remarks>
/// Two deliberate changes from the original. <c>FamilyReference.CurrentSchemaVersion</c> became
/// <see cref="SchemaVersions.Current"/>, and the numeric display strings are formatted with
/// <see cref="CultureInfo.InvariantCulture"/> — the original used the ambient culture, which is
/// harmless while every value is compared against another value formatted the same way, but makes
/// the suite's behaviour depend on the machine running it.
/// </remarks>
internal static class SampleFactory
{
    public const string LengthSpec = "autodesk.spec.aec:length-2.0.0";
    public const string NumberSpec = "autodesk.spec:spec.number-2.0.0";
    public const string TextSpec = "autodesk.spec:spec.string-2.0.0";
    public const string YesNoSpec = "autodesk.spec:spec.bool.yesno-2.0.0";
    public const string DimensionsGroup = "autodesk.parameter.group:dimensions-1.0.0";
    public const string DataGroup = "autodesk.parameter.group:general-1.0.0";

    public static ParameterDef Param(
        string name, string dataTypeId, string storage,
        string group = DimensionsGroup, bool isInstance = false, string? formula = null,
        bool isShared = false, string? sharedGuid = null, string? builtInId = null)
    {
        return new ParameterDef
        {
            Name = name,
            DataTypeId = dataTypeId,
            GroupTypeId = group,
            IsInstance = isInstance,
            Formula = formula,
            StorageType = storage,
            IsShared = isShared,
            SharedGuid = sharedGuid,
            BuiltInId = builtInId
        };
    }

    public static ParameterValue Dbl(double v) =>
        new ParameterValue { AsDouble = v, Display = v.ToString("R", CultureInfo.InvariantCulture) };

    public static ParameterValue Int(int v) =>
        new ParameterValue { AsInteger = v, Display = v.ToString(CultureInfo.InvariantCulture) };

    public static ParameterValue Str(string v) => new ParameterValue { AsString = v, Display = v };

    /// <summary>
    /// An id-valued parameter value. <paramref name="display"/> defaults to the id itself, which is
    /// what a capture records when Revit has no value string for the target; pass it explicitly to
    /// model the usual case, where the display is the target's name ("Level 1").
    /// </summary>
    public static ParameterValue Eid(string id, string? display = null) =>
        new ParameterValue { AsElementId = id, Display = display ?? id };

    /// <summary>Element snapshot builder.</summary>
    public static ElementSnapshot Elem(
        string category, string name, string? uid = null, string? elementId = null) =>
        new ElementSnapshot
        {
            Category = category,
            Name = name,
            UniqueId = uid ?? category + ":" + name,
            ElementId = elementId
        };

    /// <summary>
    /// A representative snapshot: 5 params (formula + null formula, shared + built-in origin,
    /// all four value-slot kinds) across 3 types.
    /// </summary>
    public static FamilyReference RepresentativeReference()
    {
        var reference = new FamilyReference
        {
            SchemaVersion = SchemaVersions.Current,
            FamilyName = "Widget",
            SourcePath = @"C:\Families\Widget.rfa",
            RevitVersion = "2024",
            Category = "Air Terminals",
            CapturedUtc = new DateTime(2026, 7, 20, 12, 0, 0, DateTimeKind.Utc),
            Parameters = new List<ParameterDef>
            {
                Param("Width", LengthSpec, "Double"),
                Param("Height", LengthSpec, "Double", formula: "Width * 2"),      // has formula
                Param("Count", NumberSpec, "Integer", group: DataGroup),
                Param("Manufacturer", TextSpec, "String", group: DataGroup,
                      isShared: true, sharedGuid: "11111111-2222-3333-4444-555555555555"),
                Param("Material", TextSpec, "ElementId", group: DataGroup,
                      builtInId: "STRUCTURAL_MATERIAL_PARAM"),
            }
        };

        reference.Types.Add(TypeSnap("Small", 1.0, 2.0, 2, "Acme", "100"));
        reference.Types.Add(TypeSnap("Medium", 2.0, 4.0, 4, "Acme", "100"));
        reference.Types.Add(TypeSnap("Large", 3.0, 6.0, 6, "Globex", "200"));

        // Element coverage: a connector with a parameter association, plus a material.
        ElementSnapshot connector = Elem("Connector", "Supply Air", "conn-uid-1");
        connector.Values["Radius"] = Dbl(0.5);
        connector.Values["Flow Direction"] = Int(1);
        connector.Associations["Radius"] = "Width";
        reference.Elements.Add(connector);

        ElementSnapshot material = Elem("Material", "Steel", "mat-uid-1");
        material.Values["Color"] = Str("192 192 192");
        material.Values["Transparency"] = Int(0);
        reference.Elements.Add(material);
        return reference;
    }

    private static FamilyTypeSnapshot TypeSnap(
        string name, double width, double height, int count, string mfr, string materialId)
    {
        return new FamilyTypeSnapshot
        {
            Name = name,
            Values = new Dictionary<string, ParameterValue>
            {
                { "Width", Dbl(width) },
                { "Height", Dbl(height) },
                { "Count", Int(count) },
                { "Manufacturer", Str(mfr) },
                { "Material", Eid(materialId) },
            }
        };
    }

    /// <summary>
    /// A minimal two-parameter / two-type snapshot the diff-engine cases mutate copy-wise.
    /// </summary>
    public static FamilyReference Baseline()
    {
        var reference = new FamilyReference
        {
            FamilyName = "Base",
            RevitVersion = "2024",
            Parameters = new List<ParameterDef>
            {
                Param("Width", LengthSpec, "Double"),
                Param("Height", LengthSpec, "Double"),
            }
        };
        reference.Types.Add(new FamilyTypeSnapshot
        {
            Name = "A",
            Values = new Dictionary<string, ParameterValue> { { "Width", Dbl(1.0) }, { "Height", Dbl(2.0) } }
        });
        reference.Types.Add(new FamilyTypeSnapshot
        {
            Name = "B",
            Values = new Dictionary<string, ParameterValue> { { "Width", Dbl(3.0) }, { "Height", Dbl(4.0) } }
        });
        return reference;
    }

    /// <summary>Deep-ish clone (independent object graph) so a case can mutate one side freely.</summary>
    public static FamilyReference Clone(FamilyReference src)
    {
        var copy = new FamilyReference
        {
            SchemaVersion = src.SchemaVersion,
            FamilyName = src.FamilyName,
            SourcePath = src.SourcePath,
            RevitVersion = src.RevitVersion,
            Category = src.Category,
            CapturedUtc = src.CapturedUtc,
        };
        foreach (ParameterDef p in src.Parameters)
        {
            copy.Parameters.Add(new ParameterDef
            {
                Name = p.Name, DataTypeId = p.DataTypeId, GroupTypeId = p.GroupTypeId,
                IsInstance = p.IsInstance, Formula = p.Formula, StorageType = p.StorageType,
                IsShared = p.IsShared, SharedGuid = p.SharedGuid, BuiltInId = p.BuiltInId
            });
        }
        foreach (FamilyTypeSnapshot t in src.Types)
        {
            var ts = new FamilyTypeSnapshot { Name = t.Name };
            foreach (KeyValuePair<string, ParameterValue> kv in t.Values)
            {
                ts.Values[kv.Key] = new ParameterValue
                {
                    AsDouble = kv.Value.AsDouble, AsInteger = kv.Value.AsInteger,
                    AsString = kv.Value.AsString, AsElementId = kv.Value.AsElementId,
                    Display = kv.Value.Display
                };
            }
            copy.Types.Add(ts);
        }
        return copy;
    }
}
