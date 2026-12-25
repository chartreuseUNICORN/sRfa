using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// Version 2 keeps its nodes in a table per class (docs/SCHEMA-V2-RELATIONAL.md, layout T1): a row is a node without its
/// <c>class</c>, which is the table's name. Each reader, the whole text, a file an entry at a time and the validator, must
/// agree on what is a fault.
/// </summary>
public class NodeTablesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"));

    public NodeTablesTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort, as in StreamingCaptureTests.
        }

        GC.SuppressFinalize(this);
    }

    private static string Written(DocumentCapture capture, CaptureLayout layout = CaptureLayout.Lines)
    {
        using var stream = new MemoryStream();
        DocumentCaptureFile.Write(capture, stream, layout);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static JsonObject Root(string text) => JsonNode.Parse(text)!.AsObject();

    private string FileOf(string text)
    {
        var path = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".project.json");
        File.WriteAllText(path, text);
        return path;
    }

    /// <summary>
    /// The problems of the validator. A file as sRvt writes one is read an entry at a time; one with a fault of its
    /// tables may be read whole instead, and the two must agree.
    /// </summary>
    private List<string> Problems(string text, bool streams = true)
    {
        var path = FileOf(text);
        var parse = typeof(DocumentCaptureFile).GetMethod("ParseForValidation", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
        var whole = DocumentCaptureValidator.Validate((DocumentCapture)parse.Invoke(null, [text])!, text);
        if (DocumentCaptureValidator.TryValidateFile(path, out var streamed)) streamed.Should().Equal(whole);
        else streams.Should().BeFalse("a file as sRvt writes it is validated an entry at a time");
        DocumentCaptureValidator.ValidateFile(path).Should().Equal(whole);
        return whole;
    }

    private static DocumentCapture WithClassless()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes["no-class"] = new Node { Name = "Loose" };
        return capture;
    }

    [Fact]
    public void Nodes_are_written_as_rows_of_a_table_per_class()
    {
        var root = Root(Written(SampleCapture.Populated()));

        root.ContainsKey("nodes").Should().BeFalse("every node of the sample has a class");
        var tables = root["tables"]!.AsObject();
        tables.Select(t => t.Key).Should().BeInAscendingOrder(StringComparer.Ordinal);
        tables["Autodesk.Revit.DB.Wall"]!.AsObject().Select(r => r.Key).Should().Equal(SampleCapture.WallId);
        tables.SelectMany(t => t.Value!.AsObject()).Should().OnlyContain(row => !row.Value!.AsObject().ContainsKey("class"));
        tables.Sum(t => t.Value!.AsObject().Count).Should().Be(SampleCapture.Populated().Nodes.Count);
    }

    [Fact]
    public void A_node_without_a_class_stays_in_nodes()
    {
        var text = Written(WithClassless());
        var root = Root(text);

        root["nodes"]!.AsObject().Select(n => n.Key).Should().Equal("no-class");
        root.Select(m => m.Key).Should().ContainInOrder("kind", "nodes", "revitVersion", "tables");
        DocumentCaptureFile.Parse(text).Nodes["no-class"].Name.Should().Be("Loose");
        DocumentCaptureFile.Read(FileOf(text)).Nodes["no-class"].Class.Should().BeNull();
        Problems(text).Should().BeEmpty();
    }

    [Fact]
    public void An_empty_capture_has_empty_tables()
    {
        Root(Written(new DocumentCapture()))["tables"]!.ToJsonString().Should().Be("{}");
    }

    [Theory]
    [InlineData(CaptureLayout.Lines)]
    [InlineData(CaptureLayout.Indented)]
    public void Each_row_reads_back_with_its_table_as_its_class(CaptureLayout layout)
    {
        var capture = WithClassless();
        var text = Written(capture, layout);
        var expected = CanonicalJson.Serialize(capture);

        CanonicalJson.Serialize(DocumentCaptureFile.Parse(text)).Should().Be(expected);
        CanonicalJson.Serialize(DocumentCaptureFile.Read(FileOf(text))).Should().Be(expected);
    }

    [Fact]
    public void The_long_form_with_classes_in_nodes_is_read_and_written_as_tables()
    {
        // Version 2 text that puts every node in nodes with its class, as CanonicalJson writes the model.
        var capture = SampleCapture.Populated();
        var text = CanonicalJson.Serialize(capture);
        Root(text)["schemaVersion"]!.GetValue<int>().Should().Be(2);

        Problems(text).Should().BeEmpty();
        CanonicalJson.Serialize(DocumentCaptureFile.Read(FileOf(text))).Should().Be(text);

        var out1 = Path.Combine(_root, "out.project.json");
        DocumentCaptureFile.SaveText(text, out1);
        File.ReadAllText(out1).Should().Be(Written(capture));
    }

    [Fact]
    public void A_file_with_tables_in_any_order_is_written_in_order()
    {
        var text = Written(WithClassless());
        var root = Root(text);
        var tables = root["tables"]!.AsObject();
        var reversed = new JsonObject();
        foreach (var table in tables.Reverse().ToList())
        {
            var rows = new JsonObject();
            foreach (var row in table.Value!.AsObject().Reverse().ToList()) rows[row.Key] = row.Value!.DeepClone();
            reversed[table.Key] = rows;
        }

        root["tables"] = reversed;
        var shuffled = root.ToJsonString();
        shuffled.Should().NotBe(text);

        var fromText = Path.Combine(_root, "text.project.json");
        DocumentCaptureFile.SaveText(shuffled, fromText);
        File.ReadAllText(fromText).Should().Be(text);

        var fromFile = Path.Combine(_root, "file.project.json");
        DocumentCaptureFile.SaveFile(FileOf(shuffled), fromFile);
        File.ReadAllText(fromFile).Should().Be(text);
    }

    // ---- faults ----

    private static string Mutated(Action<JsonObject> change)
    {
        var root = Root(Written(WithClassless()));
        change(root);
        return root.ToJsonString();
    }

    private static JsonObject Table(JsonObject root, string name) => root["tables"]![name]!.AsObject();

    private static JsonNode Wall(JsonObject root) => Table(root, "Autodesk.Revit.DB.Wall")[SampleCapture.WallId]!;

    public static TheoryData<string, string> Faults() => new()
    {
        { "row with class", $"has a member 'class'; a row's class is the name of its table." },
        { "table not object", "tables['Autodesk.Revit.DB.Wall'] is " }
    };

    /// <summary>A key in two places is refused by the checks of the text, so every reader and both validators refuse it, naming where it is.</summary>
    [Theory]
    [InlineData("two tables", "in $['tables']['Autodesk.Revit.DB.WallType'] at byte *, and in another table of $['tables'] before it; a key is in one place only*")]
    [InlineData("table and nodes", "in $['tables']['Autodesk.Revit.DB.Wall'] at byte *, and in $['nodes'] before it; a key is in one place only*")]
    public void A_key_in_two_places_is_refused_by_every_reader(string fault, string message)
    {
        var text = FaultText(fault);
        var path = FileOf(text);
        var expected = $"The document gives the key '{SampleCapture.WallId}' {message}";

        FluentActions.Invoking(() => DocumentCaptureValidator.ValidateText(text)).Should().Throw<JsonException>().WithMessage(expected);
        FluentActions.Invoking(() => DocumentCaptureValidator.ValidateFile(path)).Should().Throw<JsonException>().WithMessage(expected);
        FluentActions.Invoking(() => DocumentCaptureFile.Parse(text)).Should().Throw<JsonException>().WithMessage(expected);
        FluentActions.Invoking(() => DocumentCaptureFile.Read(path)).Should().Throw<JsonException>().WithMessage(expected);
        FluentActions.Invoking(() => DocumentCaptureFile.SaveFile(path, Path.Combine(_root, "out.project.json")))
            .Should().Throw<JsonException>().WithMessage(expected);
        FluentActions.Invoking(() => CaptureFileSource.Open(path, _root).Dispose()).Should().Throw<JsonException>().WithMessage(expected);
    }

    private static string FaultText(string fault) => fault switch
    {
        "two tables" => Mutated(root => Table(root, "Autodesk.Revit.DB.WallType")[SampleCapture.WallId] = Wall(root).DeepClone()),
        "table and nodes" => Mutated(root => root["nodes"]![SampleCapture.WallId] = Wall(root).DeepClone()),
        "row with class" => Mutated(root => Wall(root)["class"] = "Autodesk.Revit.DB.Wall"),
        "table not object" => Mutated(root => root["tables"]!["Autodesk.Revit.DB.Wall"] = new JsonArray()),
        _ => throw new ArgumentOutOfRangeException(nameof(fault))
    };

    [Theory]
    [MemberData(nameof(Faults))]
    public void A_fault_of_the_tables_is_reported_and_refused(string fault, string message)
    {
        var text = FaultText(fault);

        Problems(text, streams: false).Should().Contain(p => p.Contains(message, StringComparison.Ordinal));
        FluentActions.Invoking(() => DocumentCaptureFile.Parse(text)).Should().Throw<JsonException>();
        FluentActions.Invoking(() => DocumentCaptureFile.Read(FileOf(text))).Should().Throw<JsonException>();
    }

    /// <summary>A version 1 reader ignores a member it does not know; an upgrade does not guess what it meant.</summary>
    [Fact]
    public void A_version_1_file_with_tables_is_not_upgraded()
    {
        var text = File.ReadAllText(Path.Combine("TestData", "ProjectCapture", "Versions", "v1.capture.json"));
        var root = Root(text);
        root["tables"] = new JsonObject { ["X"] = new JsonObject { ["k"] = new JsonObject { ["name"] = "n" } } };
        text = root.ToJsonString();

        FluentActions.Invoking(() => DocumentCaptureFile.SaveText(text, Path.Combine(_root, "up.project.json")))
            .Should().Throw<JsonException>().WithMessage("This v1 project capture has a 'tables' member, which only v2 may have.");
    }
}
