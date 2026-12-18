using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace sRfa.Model.Tests;

/// <summary>
/// A project capture with <b>every</b> member of every envelope type populated to a distinctive,
/// non-default value — <see cref="SampleFamily"/>'s rule, applied to <see cref="DocumentCapture"/>.
/// Every <see cref="ValueKinds"/> kind appears at least once, and refs appear nested in an object
/// member, a list item, a map entry and a parameter value, so the validator's walk is exercised
/// everywhere a ref can hide.
/// </summary>
/// <remarks>
/// Completeness is enforced: <c>DocumentCaptureComparerTests.Every_model_property_has_a_mutation_case</c>
/// reflects over <see cref="ModelTypes"/> and fails if a property has no case in <see cref="Mutations"/>.
/// </remarks>
internal static class SampleCapture
{
    internal static readonly DateTime CapturedUtc = SampleFamily.CapturedUtc;

    internal const string WallId = "60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0c";
    internal const string TypeId = "60f91daf-3dd7-4283-a86d-24137b73f3da-0001fd0b";
    internal const string LevelId = "a1b2c3d4-0000-4000-8000-000000000001-00000137";

    internal const string GeometryHash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
    internal const string SatHash = "60303ae22b998861bce3b28f33eec1be758a213c86c93c076dbe9f558c11c752";

    internal const string SharedGuid = "3f2504e0-4f89-11d3-9a0c-0305e82c3301";

    internal static DocumentCapture Populated() => new DocumentCapture
    {
        Kind = DocumentKinds.Project,
        SchemaVersion = SchemaVersions.DocumentCaptureCurrent,
        Source = @"C:\projects\small.rvt",
        RevitVersion = "2025",
        CapturedUtc = CapturedUtc,
        ScopeManifestHash = "c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00c0ffee00",

        Nodes =
        {
            [WallId] = new Node
            {
                Class = "Autodesk.Revit.DB.Wall",
                Category = "OST_Walls",
                Name = "Basic Wall",
                Members =
                {
                    ["WallType"] = ValueNode.FromRef(TypeId),
                    ["Width"] = ValueNode.FromDouble(SampleFamily.DiscriminatingDouble),
                    ["Flipped"] = ValueNode.FromBool(true),
                    ["Location"] = ValueNode.FromObject("Autodesk.Revit.DB.LocationCurve", new Dictionary<string, ValueNode>
                    {
                        ["JoinCount"] = ValueNode.FromInteger(2),
                        ["Level"] = ValueNode.FromRef(LevelId)
                    }),
                    ["Geometry"] = ValueNode.FromGeometry(GeometryHash),
                    ["Layers"] = ValueNode.FromList(
                        [ValueNode.FromString("Finish"), ValueNode.FromEnum("Structure"), ValueNode.FromRef(LevelId)],
                        ordered: true),
                    ["Overrides"] = ValueNode.FromMap(new Dictionary<string, ValueNode>
                    {
                        ["OST_Walls"] = ValueNode.FromTypeId("autodesk.unit.unit:millimeters-1.0.1"),
                        ["Category"] = ValueNode.FromRef(BuiltInRefs.Category("OST_Walls"))
                    }),
                    ["Broken"] = ValueNode.Error("System.InvalidOperationException"),
                    ["Secret"] = ValueNode.Denied(ValueReasons.Disabled),
                    ["Many"] = ValueNode.Truncated(ValueReasons.MaxCollectionSize, 5000),
                    ["Nothing"] = ValueNode.Null()
                },
                Parameters =
                {
                    new ParameterEntry
                    {
                        Kind = ParameterKinds.BuiltIn,
                        Key = "WALL_ATTR_WIDTH_PARAM",
                        StorageType = "Double",
                        Value = ValueNode.FromDouble(0.65616797900262469),
                        Display = "200 mm"
                    },
                    new ParameterEntry
                    {
                        Kind = ParameterKinds.BuiltIn,
                        Key = "ELEM_TYPE_PARAM",
                        StorageType = "ElementId",
                        Value = ValueNode.FromRef(TypeId)
                    },
                    new ParameterEntry
                    {
                        Kind = ParameterKinds.Shared,
                        Key = SharedGuid,
                        StorageType = "Integer",
                        Value = ValueNode.FromInteger(3)
                    },
                    new ParameterEntry
                    {
                        Kind = ParameterKinds.Project,
                        Key = "Fire Rating",
                        StorageType = "String",
                        Value = ValueNode.FromString("1 hr")
                    }
                }
            },

            [TypeId] = new Node
            {
                Class = "Autodesk.Revit.DB.WallType",
                Category = "OST_Walls",
                Name = "Generic - 200mm",
                Members =
                {
                    ["Kind"] = ValueNode.FromEnum("Basic"),
                    ["WidthParameter"] = ValueNode.FromRef(BuiltInRefs.Parameter("WALL_ATTR_WIDTH_PARAM"))
                }
            },

            [LevelId] = new Node
            {
                Class = "Autodesk.Revit.DB.Level",
                Category = null,
                Name = "Level 1",
                Stub = true
            }
        },

        Geometry =
        {
            [GeometryHash] = new GeometryBlob
            {
                Summary = new GeometrySummary
                {
                    SolidCount = 1,
                    Volume = 12.5,
                    SurfaceArea = 60.25,
                    BoundingBoxMin = new PointDef { X = -1.5, Y = -0.25, Z = 0 },
                    BoundingBoxMax = new PointDef { X = 8.5, Y = 0.25, Z = 10 },
                    Centroid = new PointDef { X = 3.5, Y = SampleFamily.DiscriminatingDouble, Z = 5 },
                    FaceCount = 6,
                    EdgeCount = 12,
                    FaceSurfaceTypes = { ["Plane"] = 6 }
                },
                Brep = ValueNode.FromObject("BRepDef (placeholder until step 7)", new Dictionary<string, ValueNode>
                {
                    ["FaceCount"] = ValueNode.FromInteger(6)
                }),
                Sat = new SatBlob
                {
                    Format = "acis-sat",
                    Sha256 = SatHash,
                    Data = "QUNJUyBTQVQ="
                }
            }
        },

        Warnings =
        {
            "Wall 60f91daf-...-0001fd0c: member Secret was disabled by a descriptor."
        }
    };

    private static Node Wall(DocumentCapture c) => c.Nodes[WallId];

    private static ValueNode Member(DocumentCapture c, string name) => Wall(c).Members[name];

    private static GeometrySummary Summary(DocumentCapture c) => c.Geometry[GeometryHash].Summary!;

    /// <summary>
    /// Keyed <c>Type.Property</c>. Each changes exactly the named member of <see cref="Populated"/>.
    /// </summary>
    internal static IReadOnlyDictionary<string, Action<DocumentCapture>> Mutations { get; } =
        new Dictionary<string, Action<DocumentCapture>>
        {
            // DocumentCapture
            ["DocumentCapture.Kind"] = c => c.Kind = "family",
            ["DocumentCapture.SchemaVersion"] = c => c.SchemaVersion = 99,
            ["DocumentCapture.Source"] = c => c.Source = @"D:\other.rvt",
            ["DocumentCapture.RevitVersion"] = c => c.RevitVersion = "2024",
            ["DocumentCapture.CapturedUtc"] = c => c.CapturedUtc = CapturedUtc.AddTicks(1),
            ["DocumentCapture.ScopeManifestHash"] = c => c.ScopeManifestHash = "different",
            ["DocumentCapture.Nodes"] = c => c.Nodes["another-unique-id"] = new Node(),
            ["DocumentCapture.Geometry"] = c => c.Geometry["another-hash"] = new GeometryBlob(),
            ["DocumentCapture.Warnings"] = c => c.Warnings.Add("another warning"),

            // Node
            ["Node.Class"] = c => Wall(c).Class = "Autodesk.Revit.DB.FamilyInstance",
            ["Node.Category"] = c => Wall(c).Category = "OST_Doors",
            ["Node.Name"] = c => Wall(c).Name = "Curtain Wall",
            ["Node.Stub"] = c => Wall(c).Stub = true,
            ["Node.Members"] = c => Wall(c).Members["Extra"] = ValueNode.Null(),
            ["Node.Parameters"] = c => Wall(c).Parameters.Add(new ParameterEntry()),

            // ParameterEntry
            ["ParameterEntry.Kind"] = c => Wall(c).Parameters[0].Kind = ParameterKinds.Project,
            ["ParameterEntry.Key"] = c => Wall(c).Parameters[0].Key = "WALL_BASE_OFFSET",
            ["ParameterEntry.StorageType"] = c => Wall(c).Parameters[0].StorageType = "String",
            ["ParameterEntry.Value"] = c => Wall(c).Parameters[0].Value = ValueNode.FromDouble(0.2),
            ["ParameterEntry.Display"] = c => Wall(c).Parameters[0].Display = "300 mm",

            // ValueNode
            ["ValueNode.Kind"] = c => Member(c, "Flipped").Kind = ValueKinds.String,
            ["ValueNode.AsDouble"] = c => Member(c, "Width").AsDouble = 0.2,
            ["ValueNode.AsInteger"] = c => Member(c, "Location").Members!["JoinCount"].AsInteger = 3,
            ["ValueNode.AsBool"] = c => Member(c, "Flipped").AsBool = false,
            ["ValueNode.AsString"] = c => Member(c, "Layers").Items![0].AsString = "Core",
            ["ValueNode.Ref"] = c => Member(c, "WallType").Ref = LevelId,
            ["ValueNode.TypeName"] = c => Member(c, "Broken").TypeName = "System.ArgumentException",
            ["ValueNode.Members"] = c => Member(c, "Location").Members!["Extra"] = ValueNode.Null(),
            ["ValueNode.Items"] = c => Member(c, "Layers").Items!.Add(ValueNode.Null()),
            ["ValueNode.Ordered"] = c => Member(c, "Layers").Ordered = false,
            ["ValueNode.Entries"] = c => Member(c, "Overrides").Entries!["OST_Doors"] = ValueNode.Null(),
            ["ValueNode.Reason"] = c => Member(c, "Secret").Reason = ValueReasons.Deferred,
            ["ValueNode.Count"] = c => Member(c, "Many").Count = 5001,

            // GeometryBlob
            ["GeometryBlob.Summary"] = c => c.Geometry[GeometryHash].Summary = null,
            ["GeometryBlob.Brep"] = c => c.Geometry[GeometryHash].Brep = null,
            ["GeometryBlob.Sat"] = c => c.Geometry[GeometryHash].Sat = null,

            // GeometrySummary
            ["GeometrySummary.SolidCount"] = c => Summary(c).SolidCount = 2,
            ["GeometrySummary.Volume"] = c => Summary(c).Volume = 12.75,
            ["GeometrySummary.SurfaceArea"] = c => Summary(c).SurfaceArea = 61,
            ["GeometrySummary.BoundingBoxMin"] = c => Summary(c).BoundingBoxMin = null,
            ["GeometrySummary.BoundingBoxMax"] = c => Summary(c).BoundingBoxMax = null,
            ["GeometrySummary.Centroid"] = c => Summary(c).Centroid = null,
            ["GeometrySummary.FaceCount"] = c => Summary(c).FaceCount = 7,
            ["GeometrySummary.EdgeCount"] = c => Summary(c).EdgeCount = 13,
            ["GeometrySummary.FaceSurfaceTypes"] = c => Summary(c).FaceSurfaceTypes["CylindricalSurface"] = 1,

            // PointDef
            ["PointDef.X"] = c => Summary(c).Centroid!.X = 3.75,
            ["PointDef.Y"] = c => Summary(c).Centroid!.Y = 0.2,
            ["PointDef.Z"] = c => Summary(c).Centroid!.Z = 5.5,

            // SatBlob
            ["SatBlob.Format"] = c => c.Geometry[GeometryHash].Sat!.Format = "acis-sab",
            ["SatBlob.Sha256"] = c => c.Geometry[GeometryHash].Sat!.Sha256 = "different",
            ["SatBlob.Data"] = c => c.Geometry[GeometryHash].Sat!.Data = "ZGlmZmVyZW50"
        };

    /// <summary>
    /// The types the capture envelope is made of, discovered by walking <see cref="DocumentCapture"/>'s
    /// property types — through <c>Nullable</c>, lists and dictionary values — and keeping every
    /// class in the <c>sRfa</c> namespace. Derived rather than listed so that a type added to the
    /// envelope later is covered by the mutation-completeness check without anyone remembering to
    /// add it here.
    /// </summary>
    internal static readonly Type[] ModelTypes = DiscoverModelTypes(typeof(DocumentCapture));

    private static Type[] DiscoverModelTypes(Type root)
    {
        var found = new List<Type>();
        var pending = new Queue<Type>();
        pending.Enqueue(root);

        while (pending.Count > 0)
        {
            var type = pending.Dequeue();
            if (found.Contains(type)) continue;
            found.Add(type);

            foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                foreach (var candidate in Unwrap(property.PropertyType))
                {
                    if (candidate.IsClass && candidate.Namespace == root.Namespace && !found.Contains(candidate))
                        pending.Enqueue(candidate);
                }
            }
        }

        return found.ToArray();
    }

    private static IEnumerable<Type> Unwrap(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (!type.IsGenericType)
            return [type];

        return type.GetGenericArguments().SelectMany(Unwrap);
    }
}
