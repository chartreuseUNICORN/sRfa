using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;

namespace sRvt.Model.Tests;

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

    /// <summary>The real shape hash of the sample's blob: the validator recomputes it.</summary>
    internal const string GeometryHash = "b11bf937c42e5edef44df3280d8ba80f3196d203db86b1dea4cbdebd52ef6e98";

    /// <summary>The real hash of the sample's placement.</summary>
    internal const string PlacementHash = "0784c0a1beecf24043345e480f8b563e3949faab595f0b6b4001a4811e336d19";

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
                        [ValueNode.FromString("Finish"), ValueNode.FromEnum("Autodesk.Revit.DB.MaterialFunctionAssignment", "Structure"), ValueNode.FromRef(LevelId)],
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
                        Spec = "autodesk.spec.aec:length-2.0.0",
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
                },
                Geometry = new NodeGeometry
                {
                    Shapes =
                    {
                        new PlacedShape
                        {
                            Shape = GeometryHash,
                            Placement = new TransformDef
                            {
                                Origin = GeometrySamples.P(10, -20, SampleFamily.DiscriminatingDouble),
                                BasisX = GeometrySamples.P(0, 1, 0),
                                BasisY = GeometrySamples.P(-1, 0, 0),
                                BasisZ = GeometrySamples.P(0, 0, 1),
                                Scale = 1
                            },
                            PlacementHash = PlacementHash,
                            // Six faces and a mesh; the second face has no material.
                            FaceMaterials =
                            [
                                BuiltInRefs.Category("OST_Walls"), null,
                                .. Enumerable.Repeat(BuiltInRefs.Category("OST_Doors"), 5)
                            ]
                        }
                    },
                    Box = new BoxDef { Min = GeometrySamples.P(9.75, -21.5, 0), Max = GeometrySamples.P(10.25, -11.5, 10) }
                }
            },

            [TypeId] = new Node
            {
                Class = "Autodesk.Revit.DB.WallType",
                Category = "OST_Walls",
                Name = "Generic - 200mm",
                Members =
                {
                    ["Kind"] = ValueNode.FromEnum("Autodesk.Revit.DB.WallKind", "Basic"),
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
                Solids = { Shape() },
                Meshes = { GeometrySamples.Triangle() },
                Primitives = { GeometrySamples.Line(GeometrySamples.P(0, 0, 0), GeometrySamples.P(0, 0, 4)) },
                Sat = new SatBlob
                {
                    Format = "acis-sat",
                    Sha256 = SatHash,
                    Data = "QUNJUyBTQVQ="
                }
            }
        },

        // The numbers are made up, like the rest of the sample.
        Types = new Dictionary<string, TypeDef>
        {
            ["Autodesk.Revit.DB.Element"] = new TypeDef(),
            ["Autodesk.Revit.DB.ElementType"] = new TypeDef { Base = "Autodesk.Revit.DB.Element" },
            ["Autodesk.Revit.DB.Level"] = new TypeDef { Base = "Autodesk.Revit.DB.Element" },
            ["Autodesk.Revit.DB.Wall"] = new TypeDef { Base = "Autodesk.Revit.DB.Element" },
            ["Autodesk.Revit.DB.WallType"] = new TypeDef { Base = "Autodesk.Revit.DB.ElementType" },
            ["Autodesk.Revit.DB.WallKind"] = new TypeDef { Values = new Dictionary<string, long> { ["Basic"] = 0 } },
            ["Autodesk.Revit.DB.MaterialFunctionAssignment"] = new TypeDef { Values = new Dictionary<string, long> { ["Structure"] = 1 } },
            ["Autodesk.Revit.DB.BuiltInCategory"] = new TypeDef
            {
                Values = new Dictionary<string, long> { ["OST_Walls"] = -2000011, ["OST_Doors"] = -2000023 }
            },
            ["Autodesk.Revit.DB.BuiltInParameter"] = new TypeDef
            {
                Values = new Dictionary<string, long> { ["WALL_ATTR_WIDTH_PARAM"] = -1001000, ["ELEM_TYPE_PARAM"] = -1002050 }
            }
        },

        Coverage = new CaptureCoverage
        {
            Classes =
            {
                ["Autodesk.Revit.DB.Wall"] = new ClassCoverage { Present = 9, Captured = 1, GeometryOnly = 3 },
                ["Autodesk.Revit.DB.WallType"] = new ClassCoverage { Present = 1, Captured = 1 },
                ["Autodesk.Revit.DB.Level"] = new ClassCoverage { Present = 4, Stub = 1 }
            },
            NotCaptured = { new NotCapturedArea { Area = "family internals", Reason = "A family is a document of its own." } }
        },

        Scope = new CaptureScope
        {
            AllElements = true,
            Geometry = GeometryLevels.Full,
            Selection = new ScopeSelection
            {
                Classes = ["Wall"], Categories = ["OST_Walls"], Views = ["view-unique-id"], UniqueIds = ["element-unique-id"]
            }
        },

        Warnings =
        {
            "Wall 60f91daf-...-0001fd0c: member Secret was disabled by a descriptor."
        }
    };

    /// <summary>A curve or surface with each kind of value, plus a fallback.</summary>
    private static BRepDef Shape()
    {
        var brep = BRepCanonicalizer.Canonicalize(GeometrySamples.EveryKind());
        brep.BuildOrder = Enumerable.Range(0, brep.Faces.Count).Reverse().ToList();
        brep.Fallback = GeometrySamples.Triangle();
        return brep;
    }

    private static BRepDef Solid(DocumentCapture c) => c.Geometry[GeometryHash].Solids[0];

    private static PlacedShape Placed(DocumentCapture c) => Wall(c).Geometry!.Shapes[0];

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
            ["DocumentCapture.Types"] = c => c.Types = null,
            ["DocumentCapture.Coverage"] = c => c.Coverage = null,
            ["DocumentCapture.Scope"] = c => c.Scope = null,

            // CaptureScope
            ["CaptureScope.AllElements"] = c => c.Scope!.AllElements = false,
            ["CaptureScope.Geometry"] = c => c.Scope!.Geometry = GeometryLevels.Summary,
            // Absent in the sample, as in a capture whose shapes were all tested; that keeps the fixture as it was.
            ["CaptureScope.RebuildTested"] = c => c.Scope!.RebuildTested = false,
            ["CaptureScope.RevitWarnings"] = c => c.Scope!.RevitWarnings = true,
            ["CaptureScope.ViewElements"] = c => c.Scope!.ViewElements = true,
            ["CaptureScope.ElementOverrides"] = c => c.Scope!.ElementOverrides = true,
            ["CaptureScope.ScheduleCells"] = c => c.Scope!.ScheduleCells = true,
            ["CaptureScope.Selection"] = c => c.Scope!.Selection = null,
            ["CaptureScope.DrillDepth"] = c => c.Scope!.DrillDepth = 2,
            ["CaptureScope.Members"] = c => c.Scope!.Members = false,
            ["CaptureScope.Parameters"] = c => c.Scope!.Parameters = false,
            ["CaptureScope.Fetched"] = c => c.Scope!.Fetched = new FetchRecord { Direction = "uses" },

            // FetchRecord: a capture of a model has none, so each case gives one with the named member set.
            ["FetchRecord.Direction"] = c => c.Scope!.Fetched = new FetchRecord { Direction = "both" },
            ["FetchRecord.Depth"] = c => c.Scope!.Fetched = new FetchRecord { Depth = 1 },
            ["FetchRecord.Limit"] = c => c.Scope!.Fetched = new FetchRecord { Limit = 10 },
            ["FetchRecord.CutAtDepth"] = c => c.Scope!.Fetched = new FetchRecord { CutAtDepth = 2 },
            ["FetchRecord.SourceSha256"] = c => c.Scope!.Fetched = new FetchRecord { SourceSha256 = new string('a', 64) },
            ["FetchRecord.FromSlice"] = c => c.Scope!.Fetched = new FetchRecord { FromSlice = true },

            // ScopeSelection
            ["ScopeSelection.Classes"] = c => c.Scope!.Selection!.Classes = null,
            ["ScopeSelection.Categories"] = c => c.Scope!.Selection!.Categories!.Add("OST_Doors"),
            ["ScopeSelection.Views"] = c => c.Scope!.Selection!.Views = [],
            ["ScopeSelection.UniqueIds"] = c => c.Scope!.Selection!.UniqueIds![0] = "another",

            // TypeDef
            ["TypeDef.Base"] = c => c.Types!["Autodesk.Revit.DB.Wall"].Base = null,
            ["TypeDef.Values"] = c => c.Types!["Autodesk.Revit.DB.WallKind"].Values!["Basic"] = 7,

            // CaptureCoverage
            ["CaptureCoverage.Classes"] = c => c.Coverage!.Classes.Remove("Autodesk.Revit.DB.Wall"),
            ["CaptureCoverage.NotCaptured"] = c => c.Coverage!.NotCaptured.Clear(),

            // ClassCoverage
            ["ClassCoverage.Present"] = c => c.Coverage!.Classes["Autodesk.Revit.DB.Wall"].Present++,
            ["ClassCoverage.Captured"] = c => c.Coverage!.Classes["Autodesk.Revit.DB.Wall"].Captured++,
            ["ClassCoverage.GeometryOnly"] = c => c.Coverage!.Classes["Autodesk.Revit.DB.Wall"].GeometryOnly++,
            ["ClassCoverage.Stub"] = c => c.Coverage!.Classes["Autodesk.Revit.DB.Level"].Stub++,

            // NotCapturedArea
            ["NotCapturedArea.Area"] = c => c.Coverage!.NotCaptured[0].Area = "another area",
            ["NotCapturedArea.Reason"] = c => c.Coverage!.NotCaptured[0].Reason = "another reason",

            ["NotCapturedArea.Members"] = c => c.Coverage!.NotCaptured[0].Members = ["Autodesk.Revit.DB.Wall.GetExtra"],

            // Node
            ["Node.Class"] = c => Wall(c).Class = "Autodesk.Revit.DB.FamilyInstance",
            ["Node.Category"] = c => Wall(c).Category = "OST_Doors",
            ["Node.Name"] = c => Wall(c).Name = "Curtain Wall",
            ["Node.Stub"] = c => Wall(c).Stub = true,
            ["Node.ElementId"] = c => Wall(c).ElementId = 354127,
            ["Node.Members"] = c => Wall(c).Members["Extra"] = ValueNode.Null(),
            ["Node.Parameters"] = c => Wall(c).Parameters.Add(new ParameterEntry()),
            ["Node.Geometry"] = c => Wall(c).Geometry = null,

            // ParameterEntry
            ["ParameterEntry.Kind"] = c => Wall(c).Parameters[0].Kind = ParameterKinds.Project,
            ["ParameterEntry.Key"] = c => Wall(c).Parameters[0].Key = "WALL_BASE_OFFSET",
            ["ParameterEntry.StorageType"] = c => Wall(c).Parameters[0].StorageType = "String",
            ["ParameterEntry.Spec"] = c => Wall(c).Parameters[0].Spec = "autodesk.spec.aec:sheetLength-2.0.0",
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
            ["GeometryBlob.Solids"] = c => c.Geometry[GeometryHash].Solids.Clear(),
            ["GeometryBlob.Meshes"] = c => c.Geometry[GeometryHash].Meshes.Clear(),
            ["GeometryBlob.Primitives"] = c => c.Geometry[GeometryHash].Primitives.Clear(),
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
            ["SatBlob.Data"] = c => c.Geometry[GeometryHash].Sat!.Data = "ZGlmZmVyZW50",

            // NodeGeometry
            ["NodeGeometry.Shapes"] = c => Wall(c).Geometry!.Shapes.Add(new PlacedShape()),
            ["NodeGeometry.Box"] = c => Wall(c).Geometry!.Box = null,

            // PlacedShape
            ["PlacedShape.Shape"] = c => Placed(c).Shape = "different",
            ["PlacedShape.Placement"] = c => Placed(c).Placement = null,
            ["PlacedShape.PlacementHash"] = c => Placed(c).PlacementHash = "different",
            ["PlacedShape.FaceMaterials"] = c => Placed(c).FaceMaterials![1] = BuiltInRefs.Category("OST_Walls"),

            // TransformDef
            ["TransformDef.Origin"] = c => Placed(c).Placement!.Origin = GeometrySamples.P(7, 7, 7),
            ["TransformDef.BasisX"] = c => Placed(c).Placement!.BasisX = GeometrySamples.P(7, 7, 7),
            ["TransformDef.BasisY"] = c => Placed(c).Placement!.BasisY = GeometrySamples.P(7, 7, 7),
            ["TransformDef.BasisZ"] = c => Placed(c).Placement!.BasisZ = GeometrySamples.P(7, 7, 7),
            ["TransformDef.Scale"] = c => Placed(c).Placement!.Scale = 2,

            // BoxDef
            ["BoxDef.Min"] = c => Wall(c).Geometry!.Box!.Min = null,
            ["BoxDef.Max"] = c => Wall(c).Geometry!.Box!.Max = null,

            // BRepDef
            ["BRepDef.Kind"] = c => Solid(c).Kind = BRepKinds.Solid,
            ["BRepDef.IsVoid"] = c => Solid(c).IsVoid = true,
            ["BRepDef.Edges"] = c => Solid(c).Edges.Add(new EdgeDef()),
            ["BRepDef.Faces"] = c => Solid(c).Faces.Reverse(),
            ["BRepDef.BuildOrder"] = c => Solid(c).BuildOrder!.Reverse(),
            ["BRepDef.Fallback"] = c => Solid(c).Fallback = null,

            // EdgeDef
            ["EdgeDef.Id"] = c => Solid(c).Edges[0].Id = 99,
            ["EdgeDef.Curve"] = c => Solid(c).Edges[0].Curve = null,

            // FaceDef
            ["FaceDef.Surface"] = c => Solid(c).Faces.First(f => f.Surface is not null).Surface = null,
            ["FaceDef.OrientationMatchesSurface"] = c => Solid(c).Faces[0].OrientationMatchesSurface ^= true,
            ["FaceDef.Loops"] = c => Solid(c).Faces[0].Loops.Add(new LoopDef()),
            ["FaceDef.Mesh"] = c => Solid(c).Faces.Single(f => f.Mesh is not null).Mesh = null,

            // LoopDef
            ["LoopDef.CoEdges"] = c => Solid(c).Faces[0].Loops[0].CoEdges.Add(new CoEdgeDef()),

            // CoEdgeDef
            ["CoEdgeDef.EdgeId"] = c => Solid(c).Faces[0].Loops[0].CoEdges[0].EdgeId = 99,
            ["CoEdgeDef.Reversed"] = c => Solid(c).Faces[0].Loops[0].CoEdges[0].Reversed ^= true,

            // MeshDef
            ["MeshDef.Vertices"] = c => c.Geometry[GeometryHash].Meshes[0].Vertices.Add(new PointDef()),
            ["MeshDef.Triangles"] = c => c.Geometry[GeometryHash].Meshes[0].Triangles[0] = 1,

            // PrimitiveDef
            ["PrimitiveDef.Type"] = c => c.Geometry[GeometryHash].Primitives[0].Type = "Autodesk.Revit.DB.Arc",
            ["PrimitiveDef.Members"] = c => c.Geometry[GeometryHash].Primitives[0].Members["IsBound"] = ValueNode.FromBool(true)
        };

    /// <summary>
    /// The types the capture envelope is made of, discovered by walking <see cref="DocumentCapture"/>'s
    /// property types — through <c>Nullable</c>, lists and dictionary values — and keeping every
    /// class in the <c>sRvt</c> namespace. Derived rather than listed so that a type added to the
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
