using System;
using System.Collections.Generic;

namespace sRfa.Model.Tests;

/// <summary>A schema v1 model with every member populated to a distinctive, non-default value.</summary>
internal static class SampleFamily
{
    /// <summary>Sub-second precision matching a real capture, to catch truncation.</summary>
    internal static readonly DateTime CapturedUtc =
        new DateTime(2026, 7, 23, 12, 57, 58, DateTimeKind.Utc).AddTicks(2_860_283);

    /// <summary>A double where G17 and shortest-round-trip formatting disagree ("0.10000000000000001" vs "0.1").</summary>
    internal const double DiscriminatingDouble = 0.1;

    internal static FamilyReference Populated() => new FamilyReference
    {
        SchemaVersion = SchemaVersions.Current,
        FamilyName = "ME_SingleDuctTerminalUnit_R24",
        SourcePath = @"C:\families\ME_SingleDuctTerminalUnit_R24.rfa",
        RevitVersion = "2024",
        Category = "Mechanical Equipment",
        CategoryId = -2001140,
        CapturedUtc = CapturedUtc,

        Parameters =
        {
            new ParameterDef
            {
                Name = "Width",
                DataTypeId = "autodesk.spec.aec:length-2.0.0",
                GroupTypeId = "autodesk.parameter.group:dimensions-1.0.0",
                IsInstance = true,
                Formula = "Height * 2",
                StorageType = "Double",
                IsShared = true,
                SharedGuid = "3f2504e0-4f89-11d3-9a0c-0305e82c3301",
                BuiltInId = "FAMILY_WIDTH_PARAM",
                IsReporting = true
            }
        },

        Types =
        {
            new FamilyTypeSnapshot
            {
                Name = "Standard",
                Values =
                {
                    ["Width"] = new ParameterValue
                    {
                        AsDouble = DiscriminatingDouble,
                        AsInteger = 7,
                        AsString = "seven",
                        AsElementId = "1351264",
                        Display = "0' - 1 1/5\""
                    }
                }
            }
        },

        Elements =
        {
            new ElementSnapshot
            {
                Category = "Connector",
                Name = "Supply Air 1",
                UniqueId = "8a5f0b1c-0000-0000-0000-000000000001-0014a3f2",
                ElementId = "324769",
                Values =
                {
                    // Key has a space and a slash; camelCase naming must not touch it.
                    ["Visibility/Graphics Overrides"] = new ParameterValue
                    {
                        AsInteger = 57406,
                        Display = "Visible"
                    },
                    ["Domain"] = new ParameterValue { AsString = "Air", Display = "Air" }
                },
                Associations =
                {
                    ["Duct Width"] = "Width"
                }
            }
        },

        Dimensions =
        {
            new DimensionSnapshot
            {
                UniqueId = "8a5f0b1c-0000-0000-0000-000000000002-0014a3f3",
                ElementId = "324770",
                Kind = "Dimension",
                StyleType = "Linear",
                Label = "Width",
                IsLocked = true,
                AreSegmentsEqual = false,
                SegmentCount = 1,
                Value = DiscriminatingDouble,
                ValueString = "0' - 1 1/5\"",
                Endpoints =
                {
                    new RelationEndpoint
                    {
                        StableReference = "a1b2c3:0:SURFACE",
                        ElementUniqueId = "8a5f0b1c-0000-0000-0000-000000000003-0014a3f4",
                        ElementId = "311",
                        ElementName = "Reference Plane : Center (Left/Right)",
                        ElementCategory = "Reference Planes",
                        ReferenceType = "Surface"
                    }
                }
            }
        },

        NestedFamilies =
        {
            new NestedFamilyRef { Name = "z_EE_ControlModule", Category = "Electrical Equipment" }
        },

        SharedParameters =
        {
            new SharedParameterRef
            {
                Name = "FD_Manufacturer",
                Guid = "3f2504e0-4f89-11d3-9a0c-0305e82c3302",
                DataType = "autodesk.spec:spec.string-2.0.0",
                ParameterGroup = "autodesk.parameter.group:data-1.0.0"
            }
        },

        Warnings =
        {
            "Connector 2 has no description; named by domain and index."
        }
    };

    /// <summary>Mutation cases keyed "Type.Property", each changing one member of Populated() to a different value.</summary>
    internal static IReadOnlyDictionary<string, Action<FamilyReference>> Mutations { get; } =
        new Dictionary<string, Action<FamilyReference>>
        {
            // FamilyReference
            ["FamilyReference.SchemaVersion"] = r => r.SchemaVersion = 99,
            ["FamilyReference.FamilyName"] = r => r.FamilyName = "other",
            ["FamilyReference.SourcePath"] = r => r.SourcePath = @"D:\other.rfa",
            ["FamilyReference.RevitVersion"] = r => r.RevitVersion = "2026",
            ["FamilyReference.Category"] = r => r.Category = "Generic Models",
            ["FamilyReference.CategoryId"] = r => r.CategoryId = -2000151,
            ["FamilyReference.CapturedUtc"] = r => r.CapturedUtc = CapturedUtc.AddTicks(1),
            ["FamilyReference.Parameters"] = r => r.Parameters.Add(new ParameterDef()),
            ["FamilyReference.Types"] = r => r.Types.Add(new FamilyTypeSnapshot()),
            ["FamilyReference.Elements"] = r => r.Elements.Add(new ElementSnapshot()),
            ["FamilyReference.Dimensions"] = r => r.Dimensions.Add(new DimensionSnapshot()),
            ["FamilyReference.NestedFamilies"] = r => r.NestedFamilies.Add(new NestedFamilyRef()),
            ["FamilyReference.SharedParameters"] = r => r.SharedParameters.Add(new SharedParameterRef()),
            ["FamilyReference.SizeTables"] = r => r.SizeTables.Add(new SizeTableSnapshot()),
            ["FamilyReference.Warnings"] = r => r.Warnings.Add("another warning"),

            // ParameterDef
            ["ParameterDef.Name"] = r => r.Parameters[0].Name = "Height",
            ["ParameterDef.DataTypeId"] = r => r.Parameters[0].DataTypeId = "autodesk.spec:spec.string-2.0.0",
            ["ParameterDef.GroupTypeId"] = r => r.Parameters[0].GroupTypeId = "autodesk.parameter.group:data-1.0.0",
            ["ParameterDef.IsInstance"] = r => r.Parameters[0].IsInstance = false,
            ["ParameterDef.Formula"] = r => r.Parameters[0].Formula = "Height * 3",
            ["ParameterDef.StorageType"] = r => r.Parameters[0].StorageType = "String",
            ["ParameterDef.IsShared"] = r => r.Parameters[0].IsShared = false,
            ["ParameterDef.SharedGuid"] = r => r.Parameters[0].SharedGuid = null,
            ["ParameterDef.BuiltInId"] = r => r.Parameters[0].BuiltInId = null,
            ["ParameterDef.IsReporting"] = r => r.Parameters[0].IsReporting = false,
            ["ParameterDef.Order"] = r => r.Parameters[0].Order = 3,

            // FamilyTypeSnapshot
            ["FamilyTypeSnapshot.Name"] = r => r.Types[0].Name = "Alternate",
            ["FamilyTypeSnapshot.Values"] = r => r.Types[0].Values["Height"] = new ParameterValue(),

            // ParameterValue
            ["ParameterValue.AsDouble"] = r => r.Types[0].Values["Width"].AsDouble = 0.2,
            ["ParameterValue.AsInteger"] = r => r.Types[0].Values["Width"].AsInteger = 8,
            ["ParameterValue.AsString"] = r => r.Types[0].Values["Width"].AsString = "eight",
            ["ParameterValue.AsElementId"] = r => r.Types[0].Values["Width"].AsElementId = "1351265",
            ["ParameterValue.Display"] = r => r.Types[0].Values["Width"].Display = "different",

            // ElementSnapshot
            ["ElementSnapshot.Category"] = r => r.Elements[0].Category = "Material",
            ["ElementSnapshot.Name"] = r => r.Elements[0].Name = "Return Air 1",
            ["ElementSnapshot.UniqueId"] = r => r.Elements[0].UniqueId = "different-unique-id",
            ["ElementSnapshot.ElementId"] = r => r.Elements[0].ElementId = "998211",
            ["ElementSnapshot.Values"] = r => r.Elements[0].Values["Domain"].AsString = "Piping",
            ["ElementSnapshot.Associations"] = r => r.Elements[0].Associations["Duct Width"] = "Height",

            // DimensionSnapshot
            ["DimensionSnapshot.UniqueId"] = r => r.Dimensions[0].UniqueId = "different-unique-id",
            ["DimensionSnapshot.ElementId"] = r => r.Dimensions[0].ElementId = "998213",
            ["DimensionSnapshot.Kind"] = r => r.Dimensions[0].Kind = "Alignment",
            ["DimensionSnapshot.StyleType"] = r => r.Dimensions[0].StyleType = "Angular",
            ["DimensionSnapshot.Label"] = r => r.Dimensions[0].Label = "Height",
            ["DimensionSnapshot.IsLocked"] = r => r.Dimensions[0].IsLocked = false,
            ["DimensionSnapshot.AreSegmentsEqual"] = r => r.Dimensions[0].AreSegmentsEqual = true,
            ["DimensionSnapshot.SegmentCount"] = r => r.Dimensions[0].SegmentCount = 2,
            ["DimensionSnapshot.Value"] = r => r.Dimensions[0].Value = 0.2,
            ["DimensionSnapshot.ValueString"] = r => r.Dimensions[0].ValueString = "different",
            ["DimensionSnapshot.Endpoints"] = r => r.Dimensions[0].Endpoints.Add(new RelationEndpoint()),

            // RelationEndpoint
            ["RelationEndpoint.StableReference"] = r => r.Dimensions[0].Endpoints[0].StableReference = "z9y8x7:0:SURFACE",
            ["RelationEndpoint.ElementUniqueId"] = r => r.Dimensions[0].Endpoints[0].ElementUniqueId = "different-unique-id",
            ["RelationEndpoint.ElementId"] = r => r.Dimensions[0].Endpoints[0].ElementId = "998212",
            ["RelationEndpoint.ElementName"] = r => r.Dimensions[0].Endpoints[0].ElementName = "Reference Plane : Center (Front/Back)",
            ["RelationEndpoint.ElementCategory"] = r => r.Dimensions[0].Endpoints[0].ElementCategory = "Lines",
            ["RelationEndpoint.ReferenceType"] = r => r.Dimensions[0].Endpoints[0].ReferenceType = "Linear",
            ["RelationEndpoint.Anchor"] = r => r.Dimensions[0].Endpoints[0].Anchor = "SolidGeometry",

            // NestedFamilyRef
            ["NestedFamilyRef.Name"] = r => r.NestedFamilies[0].Name = "z_GM_ControlPoint",
            ["NestedFamilyRef.Category"] = r => r.NestedFamilies[0].Category = "Generic Models",

            // SharedParameterRef
            ["SharedParameterRef.Name"] = r => r.SharedParameters[0].Name = "FD_Model",
            ["SharedParameterRef.Guid"] = r => r.SharedParameters[0].Guid = "3f2504e0-4f89-11d3-9a0c-0305e82c3303",
            ["SharedParameterRef.DataType"] = r => r.SharedParameters[0].DataType = "autodesk.spec.aec:length-2.0.0",
            ["SharedParameterRef.ParameterGroup"] = r => r.SharedParameters[0].ParameterGroup = "autodesk.parameter.group:constraints-1.0.0"
        };

    /// <summary>The model types schema v1 is made of. Used to check the mutation set is complete.</summary>
    internal static readonly Type[] ModelTypes =
    [
        typeof(FamilyReference),
        typeof(ParameterDef),
        typeof(FamilyTypeSnapshot),
        typeof(ParameterValue),
        typeof(ElementSnapshot),
        typeof(DimensionSnapshot),
        typeof(RelationEndpoint),
        typeof(NestedFamilyRef),
        typeof(SharedParameterRef)
    ];
}
