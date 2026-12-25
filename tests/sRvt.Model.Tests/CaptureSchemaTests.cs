using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Json.Schema;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>The published schema accepts what sRvt writes, refuses what is broken, and names everything the model has.</summary>
public class CaptureSchemaTests
{
    private static readonly string SchemaText = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema", "project-capture.v2.schema.json"));

    private static readonly JsonSchema Schema = JsonSchema.FromText(SchemaText);

    /// <summary>Version 1's schema, which stays published for the files already written.</summary>
    private static readonly JsonSchema SchemaV1 = JsonSchema.FromText(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "schema", "project-capture.v1.schema.json")));

    /// <summary>The definitions version 2 added, which have no type of the model: the file's encoding, not its content.</summary>
    private static readonly string[] EncodingDefinitions = ["placedValue", "compactParameter", "declaredShape", "parameterDefinition", "declarations", "row"];

    private static readonly JsonObject Document = JsonNode.Parse(SchemaText)!.AsObject();

    /// <summary>The definition that describes each type of the model.</summary>
    private static readonly Dictionary<string, string> Definitions = new()
    {
        ["DocumentCapture"] = "", ["Node"] = "node", ["ParameterEntry"] = "parameter", ["ValueNode"] = "value",
        ["GeometryBlob"] = "shape", ["GeometrySummary"] = "shapeSummary", ["PointDef"] = "point", ["SatBlob"] = "sat",
        ["NodeGeometry"] = "nodeGeometry", ["PlacedShape"] = "placedShape", ["TransformDef"] = "transform", ["BoxDef"] = "box",
        ["BRepDef"] = "brep", ["EdgeDef"] = "edge", ["FaceDef"] = "face", ["LoopDef"] = "loop", ["CoEdgeDef"] = "coEdge",
        ["MeshDef"] = "mesh", ["PrimitiveDef"] = "primitive", ["TypeDef"] = "type", ["CaptureCoverage"] = "coverage",
        ["ClassCoverage"] = "classCoverage", ["NotCapturedArea"] = "notCapturedArea", ["CaptureScope"] = "scope",
        ["ScopeSelection"] = "selection", ["FetchRecord"] = "fetched"
    };

    public static TheoryData<string> Fixtures() =>
        new(Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture"), "*.json", SearchOption.AllDirectories));

    public static TheoryData<string> ModelTypes() => new(SampleCapture.ModelTypes.Select(t => t.Name));

    private static JsonObject Definition(string type) =>
        Definitions[type] is { Length: > 0 } name ? Document["$defs"]![name]!.AsObject() : Document;

    private static void Accepts(JsonNode? json, JsonSchema? schema = null)
    {
        var result = (schema ?? Schema).Evaluate(json, new EvaluationOptions { OutputFormat = OutputFormat.List });
        result.IsValid.Should().BeTrue(string.Join("\n",
            result.Details.Where(d => d.HasErrors).Select(d => d.InstanceLocation + ": " + string.Join("; ", d.Errors!.Values))));
    }

    internal static string Description(string type, string property) => (string)Definition(type)["properties"]![property]!["description"]!;

    private static JsonNode Sample() => JsonNode.Parse(CanonicalJson.Serialize(SampleCapture.Populated()))!;

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Every_checked_in_capture_is_accepted(string path)
    {
        var json = JsonNode.Parse(File.ReadAllText(path));
        Accepts(json, (int)json!["schemaVersion"]! == 1 ? SchemaV1 : Schema);
    }

    [Fact]
    public void A_capture_this_library_writes_is_accepted()
    {
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".project.json");
        try
        {
            DocumentCaptureFile.Write(SampleCapture.Populated(), path);
            Accepts(JsonNode.Parse(File.ReadAllText(path)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(GeometryLevel.Full)]
    [InlineData(GeometryLevel.Summary)]
    [InlineData(GeometryLevel.None)]
    public void A_capture_with_everything_in_it_is_accepted(GeometryLevel level)
    {
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.WallId].Members["NaN"] = ValueNode.FromDouble(double.NaN);
        capture = DocumentCaptureFile.Parse(GeometryReduction.Reduce(CanonicalJson.Serialize(capture), capture, level, out _));

        Accepts(JsonNode.Parse(CanonicalJson.Serialize(capture)));
        Accepts(JsonNode.Parse(CanonicalJson.Serialize(CaptureRedactor.Redact(capture))));
    }

    [Fact]
    public void What_a_reader_does_not_know_is_accepted()
    {
        var json = Sample();
        var wall = json["nodes"]![SampleCapture.WallId]!;
        json["later"] = 1;
        wall["later"] = new JsonObject();
        wall["members"]!["New"] = new JsonObject { ["kind"] = "later", ["asLater"] = 1 };

        Accepts(json);
    }

    public static IReadOnlyDictionary<string, Action<JsonNode>> Breakages { get; } = new Dictionary<string, Action<JsonNode>>
    {
        ["no kind"] = j => j.AsObject().Remove("kind"),
        ["family kind"] = j => j["kind"] = "family",
        ["no version"] = j => j.AsObject().Remove("schemaVersion"),
        ["newer version"] = j => j["schemaVersion"] = 3,
        ["older version"] = j => j["schemaVersion"] = 1,
        ["time with an offset"] = j => j["capturedUtc"] = "2026-12-20T10:00:00+01:00",
        ["nodes as a list"] = j => j["nodes"] = new JsonArray(),
        ["tables as a list"] = j => j["tables"] = new JsonArray(),
        ["table as a list"] = j => j["tables"] = new JsonObject { ["Autodesk.Revit.DB.Wall"] = new JsonArray() },
        ["row with a class"] = j => j["tables"] = new JsonObject
        {
            ["Autodesk.Revit.DB.Wall"] = new JsonObject { ["k"] = new JsonObject { ["class"] = "Autodesk.Revit.DB.Wall" } }
        },
        ["null in place of absent"] = j => Wall(j)["name"] = null,
        ["stub false"] = j => Wall(j)["stub"] = false,
        // Without a kind it would be a bare value, which only the declarations can judge; srvt validate does.
        ["value whose kind is not text"] = j => Member(j, "Width")["kind"] = 1,
        ["compact parameter of one element"] = j => Wall(j)["parameters"]![0] = new JsonArray("WALL_USER_HEIGHT_PARAM"),
        ["compact parameter with a display that is no text"] = j => Wall(j)["parameters"]![0] = new JsonArray("P", 1, 2),
        ["shape outside the grammar"] = j => j["declarations"] = new JsonObject { ["types"] = new JsonObject { ["T"] = new JsonObject { ["m"] = "number" } } },
        ["any as a whole shape"] = j => j["declarations"] = new JsonObject { ["types"] = new JsonObject { ["T"] = new JsonObject { ["m"] = "any" } } },
        ["definition without a key"] = j => j["declarations"] = new JsonObject { ["parameters"] = new JsonObject { ["P"] = new JsonObject { ["kind"] = "builtIn" } } },
        ["double without a number"] = j => Member(j, "Width").Remove("asDouble"),
        ["double as other text"] = j => { Member(j, "Width").Remove("asDouble"); Member(j, "Width")["asString"] = "wide"; },
        ["int without a number"] = j => Member(j, "Location")["members"]!["JoinCount"]!.AsObject().Remove("asInteger"),
        ["ref without a target"] = j => Member(j, "WallType").Remove("ref"),
        ["geometry that is no hash"] = j => Member(j, "Geometry")["ref"] = "shape 1",
        ["list without items"] = j => Member(j, "Layers").Remove("items"),
        ["broken value in a map"] = j => Member(j, "Overrides")["entries"]!["OST_Walls"]!.AsObject().Remove("asString"),
        ["denied without a reason"] = j => Member(j, "Secret").Remove("reason"),
        ["unknown parameter kind"] = j => Wall(j)["parameters"]![0]!["kind"] = "global",
        ["spec that is a path"] = j => Wall(j)["parameters"]![0]!["spec"] = @"C:\Users\someone\secret.rvt",
        ["parameter without a value"] = j => Wall(j)["parameters"]![0]!.AsObject().Remove("value"),
        ["shape key that is no hash"] = j => j["geometry"]!["abc"] = new JsonObject(),
        ["placement without an origin's x"] = j => Wall(j)["geometry"]!["shapes"]![0]!["placement"]!["origin"]!.AsObject().Remove("x"),
        ["box without max"] = j => Wall(j)["geometry"]!["box"]!.AsObject().Remove("max"),
        ["face without a surface or mesh"] = j => Solid(j)["faces"]!.AsArray().First(f => f!["surface"] is not null)!.AsObject().Remove("surface"),
        ["unknown solid kind"] = j => Solid(j)["kind"] = "Blob",
        ["negative count"] = j => j["coverage"]!["classes"]!["Autodesk.Revit.DB.Wall"]!["present"] = -1,
        ["unknown geometry level"] = j => j["scope"]!["geometry"] = "some",
        ["selection of nothing"] = j => j["scope"]!["selection"] = new JsonObject(),
        ["enum number as text"] = j => j["types"]!["Autodesk.Revit.DB.WallKind"]!["values"]!["Basic"] = "0"
    };

    public static TheoryData<string> BreakageNames() => new(Breakages.Keys);

    [Theory]
    [MemberData(nameof(BreakageNames))]
    public void A_broken_capture_is_refused(string name)
    {
        var json = Sample();
        Breakages[name](json);

        Schema.Evaluate(json).IsValid.Should().BeFalse(name);
    }

    [Theory]
    [InlineData("autodesk.spec.aec:length-2.0.0")]
    [InlineData("autodesk.spec:spec.number")]
    [InlineData("other.vendor_1.spec:flow2D-10.2-beta.1")]
    [InlineData("")]
    [InlineData("autodesk:length")]
    [InlineData("autodesk.spec.aec:length-Acme")]
    [InlineData("C:/Users/someone/secret.rvt")]
    public void The_schema_and_the_validator_accept_the_same_specs(string spec)
    {
        var json = Sample();
        Wall(json)["parameters"]![0]!["spec"] = spec;

        Schema.Evaluate(json).IsValid.Should().Be(TypeIds.IsWellFormed(spec));
    }

    private static JsonObject Wall(JsonNode json) => json["nodes"]![SampleCapture.WallId]!.AsObject();

    private static JsonObject Member(JsonNode json, string name) => Wall(json)["members"]![name]!.AsObject();

    private static JsonNode Solid(JsonNode json) => json["geometry"]![SampleCapture.GeometryHash]!["solids"]![0]!;

    /// <summary>Fails when a property is added to the model and not to the schema, and the other way round.</summary>
    [Theory]
    [MemberData(nameof(ModelTypes))]
    public void The_schema_has_exactly_the_properties_of_the_model(string type)
    {
        var properties = SampleCapture.ModelTypes.Single(t => t.Name == type)
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Select(p => char.ToLowerInvariant(p.Name[0]) + p.Name[1..]);

        Definitions.Should().ContainKey(type, "a new type needs a definition in docs/schema");
        if (type == "DocumentCapture") properties = properties.Append("declarations").Append("tables"); // the file's, not the model's
        Definition(type)["properties"]!.AsObject().Select(p => p.Key).Should().BeEquivalentTo(properties);
    }

    [Fact]
    public void Every_definition_and_property_has_a_description_and_allows_what_it_does_not_know()
    {
        var definitions = Document["$defs"]!.AsObject().Select(d => (d.Key, Value: d.Value!)).Append(("capture", Document));
        foreach (var (name, definition) in definitions)
        {
            ((string?)definition["description"]).Should().NotBeNullOrWhiteSpace(name);
            definition["additionalProperties"].Should().BeNull(name);
            foreach (var property in definition["properties"]?.AsObject().ToList() ?? [])
                ((string?)property.Value!["description"]).Should().NotBeNullOrWhiteSpace($"{name}.{property.Key}");
        }

        ((string?)Document["$comment"]).Should().Contain("Unknown properties are allowed");
        Document["$defs"]!.AsObject().Select(d => d.Key).Should().BeEquivalentTo(
            Definitions.Values.Where(v => v != "").Append("number").Concat(EncodingDefinitions));
    }

    [Fact]
    public void The_schema_names_every_kind_of_value()
    {
        static IEnumerable<string> Constants(Type type) =>
            type.GetFields(BindingFlags.Public | BindingFlags.Static).Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!);
        var value = Definition("ValueNode")["properties"]!;

        value["kind"]!["examples"]!.AsArray().Select(k => (string)k!).Should().BeEquivalentTo(Constants(typeof(ValueKinds)));
        foreach (var reason in Constants(typeof(ValueReasons)).Append(CaptureRedactor.Redacted))
            ((string)value["reason"]!["description"]!).Should().Contain(reason);
    }
}
