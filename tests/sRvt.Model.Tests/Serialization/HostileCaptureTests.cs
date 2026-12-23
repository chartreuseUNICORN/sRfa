using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// Captures can come from anyone: every reader refuses a hostile file cleanly, in the same words, and the two
/// validators (an entry at a time, and the whole text) agree on every structural fault (docs/FORMAT.md, "Limits").
/// </summary>
public sealed class HostileCaptureTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort, as in StreamingCaptureTests.
        }
    }

    private string PathFor(string name) => Path.Combine(_root, name);

    private static readonly string Versions = Path.Combine("TestData", "ProjectCapture", "Versions");

    private static string V1 => File.ReadAllText(Path.Combine(Versions, "v1.capture.json"));

    private static string V2 => File.ReadAllText(Path.Combine(Versions, "v2.capture.json"));

    private static string V2Geometry => File.ReadAllText(Path.Combine(Versions, "v2-geometry.capture.json"));

    private const string Wall = "11111111-2222-4333-8444-555555555555-00000001";
    private const string Level = "11111111-2222-4333-8444-555555555555-00000002";

    private string Write(string name, string text)
    {
        var path = PathFor(name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private static string Edit(string text, string from, string to)
    {
        text.Should().Contain(from, "the edit must find what it changes");
        return text.Replace(from, to);
    }

    // ---- 1. half of a surrogate pair ----

    public static TheoryData<string> Surrogates() => new(SurrogateCases.Keys.OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>A lone surrogate written as an escape, which is valid JSON and not valid text, in each kind of place.</summary>
    private static readonly Dictionary<string, Func<string>> SurrogateCases = new()
    {
        ["v1 name"] = () => Edit(V1, "\"Frozen wall\"", "\"Frozen \\ud800wall\""),
        ["v1 node key"] = () => Edit(V1, $"\"{Level}\": {{", $"\"{Level}\\udc00\": {{"),
        ["v1 kind"] = () => Edit(V1, "\"kind\": \"project\"", "\"kind\": \"pro\\ud800ject\""),
        ["v2 name"] = () => Edit(V2, "\"Frozen wall\"", "\"Frozen \\ud800wall\""),
        ["v2 row key"] = () => Edit(V2, $"\"{Wall}\":{{", $"\"{Wall}\\ud800\":{{"),
        ["v2 table name"] = () => Edit(V2, "\"Autodesk.Revit.DB.Level\":{", "\"Autodesk.Revit.DB.Level\\ud800\":{"),
        ["v2 declared member"] = () => Edit(V2, "{\"Geometry\":\"geometry\",", "{\"Geometry\\udfff\":\"geometry\","),
        ["v2 member name"] = () => Edit(V2, "\"Location\":{\"kind\"", "\"Loc\\ud800ation\":{\"kind\""),
        ["v2 kind"] = () => Edit(V2, "\"kind\":\"project\"", "\"kind\":\"\\ud800\""),
        ["v2 two highs"] = () => Edit(V2, "\"Frozen wall\"", "\"Frozen \\ud800\\ud800wall\""),
    };

    [Theory]
    [MemberData(nameof(Surrogates))]
    public void Half_of_a_surrogate_pair_is_refused_by_every_reader_in_the_same_words(string name)
    {
        var text = SurrogateCases[name]();
        var path = Write("capture.json", text);
        var output = PathFor("out.json");

        var readers = new Dictionary<string, Action>
        {
            ["ReadText"] = () => CanonicalJson.ReadText(path),
            ["Read"] = () => DocumentCaptureFile.Read(path),
            ["Parse"] = () => DocumentCaptureFile.Parse(text),
            ["DetectKind"] = () => DocumentCaptureFile.DetectKind(text),
            ["ValidateFile"] = () => DocumentCaptureValidator.ValidateFile(path),
            ["TryValidateFile"] = () => DocumentCaptureValidator.TryValidateFile(path, out _),
            ["ValidateText"] = () => DocumentCaptureValidator.ValidateText(text),
            ["SaveFile"] = () => DocumentCaptureFile.SaveFile(path, output),
            ["SaveText"] = () => DocumentCaptureFile.SaveText(text, output),
            ["Open for fetch"] = () => CaptureFileSource.Open(path, _root).Dispose(),
            ["Checked stream"] = () => CanonicalJson.ReadText(path),
        };

        foreach (var (reader, read) in readers)
        {
            FluentActions.Invoking(read).Should().Throw<JsonException>(reader)
                .WithMessage("The document holds a text that is not valid Unicode: half of a surrogate pair, at byte *", reader);
        }

        File.Exists(output).Should().BeFalse();
    }

    [Fact]
    public void Half_of_a_surrogate_pair_in_declarations_read_on_their_own_is_refused()
    {
        var act = () => CaptureDeclarations.Parse("{\"types\":{\"A\\ud800\":{\"X\":\"int\"}}}");
        act.Should().Throw<JsonException>().WithMessage("*half of a surrogate pair*");
    }

    [Fact]
    public void A_whole_surrogate_pair_is_text_and_reads_as_it_did()
    {
        var path = Write("capture.json", Edit(V2, "\"Frozen wall\"", "\"Frozen \\ud83d\\ude00wall\""));

        DocumentCaptureFile.Read(path).Nodes[Wall].Name.Should().Be("Frozen \U0001F600wall");
        DocumentCaptureValidator.TryValidateFile(path, out var problems).Should().BeTrue();
        problems.Should().BeEmpty();
    }

    // ---- 2. the validators agree on every structural fault ----

    public static TheoryData<string> Faults() => new(FaultCases().Keys.OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>
    /// The wrong JSON type at each level of tables, declarations, nodes and geometry, null, an array for an object,
    /// and keys given twice. Each is also written indented, which the readers take another way.
    /// </summary>
    private static Dictionary<string, Func<string>> FaultCases()
    {
        var cases = new Dictionary<string, Func<string>>(StringComparer.Ordinal);
        string[] wrong = ["null", "[]", "1", "\"x\"", "true", "{}"];

        void At(string label, Func<string> source, string[] path, bool add = false)
        {
            foreach (var value in wrong)
                cases[$"{label} is {value}"] = () => Replace(source(), path, value, add);
        }

        var table = new[] { "tables", "Autodesk.Revit.DB.Wall" };
        var row = new[] { "tables", "Autodesk.Revit.DB.Wall", Wall };
        At("tables", () => V2, ["tables"]);
        At("a table", () => V2, ["tables", "Autodesk.Revit.DB.Level"]);
        At("a row", () => V2, row);
        At("a stub row", () => V2, ["tables", "Autodesk.Revit.DB.Level", Level]);
        At("a row's members", () => V2, [.. row, "members"]);
        At("a row's parameters", () => V2, [.. row, "parameters"]);
        At("a compact parameter", () => V2, [.. row, "parameters", "0"]);
        At("a bare ref", () => V2, [.. row, "members", "LevelId"]);
        At("a bare geometry hash", () => V2, [.. row, "members", "Geometry"]);
        At("a new table", () => V2, [.. table[..1], "Autodesk.Revit.DB.Floor"], add: true);
        At("declarations", () => V2, ["declarations"]);
        At("declarations.types", () => V2, ["declarations", "types"]);
        At("a declared type", () => V2, ["declarations", "types", "Autodesk.Revit.DB.Wall"]);
        At("a declared member", () => V2, ["declarations", "types", "Autodesk.Revit.DB.Wall", "LevelId"]);
        At("declarations.parameters", () => V2, ["declarations", "parameters"]);
        At("a declared parameter", () => V2, ["declarations", "parameters", "WALL_USER_HEIGHT_PARAM"]);
        At("a declared parameter's shape", () => V2, ["declarations", "parameters", "WALL_USER_HEIGHT_PARAM", "value"]);
        At("nodes", () => V2, ["nodes"], add: true);
        At("a node", () => V2, ["nodes", "zz"], add: true);
        At("geometry", () => V2Geometry, ["geometry"]);
        At("a shape", () => V2, ["geometry", "0f0e0d0c0b0a09080706050403020100ffeeddccbbaa99887766554433221100"]);
        At("a summary", () => V2, ["geometry", "0f0e0d0c0b0a09080706050403020100ffeeddccbbaa99887766554433221100", "summary"]);

        var levelTable = $"\"Autodesk.Revit.DB.Level\":{{\n\"{Level}\":{{\"members\":{{}},\"name\":\"Level 1\",\"parameters\":[],\"stub\":true}}\n}},";
        cases["a table named twice"] = () => Edit(V2, levelTable, levelTable + levelTable);
        cases["a table named twice in another case"] = () => Edit(V2, levelTable, levelTable + levelTable.Replace("DB.Level", "DB.level"));
        cases["a row twice in its table"] = () => Edit(V2, $"\"{Level}\":{{\"members\":{{}}", $"\"{Level}\":{{\"members\":{{}},\"name\":\"x\",\"parameters\":[],\"stub\":true}},\n\"{Level}\":{{\"members\":{{}}");
        cases["a row in two tables"] = () => Edit(V2, levelTable, levelTable.Replace("DB.Level", "DB.Grid"));
        cases["a row that is also a node"] = () => Edit(V2, "\"kind\":\"project\",", $"\"kind\":\"project\",\n\"nodes\":{{\"{Level}\":{{\"class\":\"Autodesk.Revit.DB.Level\",\"members\":{{}},\"name\":\"L\",\"parameters\":[],\"stub\":true}}}},");
        cases["a declared type twice"] = () => Edit(V2, "\"types\":{\n", "\"types\":{\n\"Autodesk.Revit.DB.Wall\":{\"LevelId\":\"ref\"},\n");
        cases["a declared member twice"] = () => Edit(V2, "{\"Geometry\":\"geometry\",", "{\"Geometry\":\"geometry\",\"Geometry\":\"ref\",");
        cases["a declared parameter twice"] = () => Edit(V2, "\"parameters\":{\n", "\"parameters\":{\n\"WALL_USER_HEIGHT_PARAM\":{\"key\":\"WALL_USER_HEIGHT_PARAM\",\"kind\":\"builtIn\",\"storageType\":\"Integer\",\"value\":\"int\"},\n");
        cases["declarations twice"] = () => Edit(V2, "\"geometry\":{", "\"declarations\":{},\n\"geometry\":{");
        cases["tables twice"] = () => Edit(V2, "\"warnings\":[", "\"tables\":{},\n\"warnings\":[");
        cases["a shape twice"] = () => Edit(V2, "\"geometry\":{\n", "\"geometry\":{\n\"0f0e0d0c0b0a09080706050403020100ffeeddccbbaa99887766554433221100\":{\"summary\":{}},\n");
        cases["a member twice in a row"] = () => Edit(V2, "\"Location\":{\"kind\"", "\"LevelId\":null,\"Location\":{\"kind\"");
        cases["a type name with a control character"] = () => Edit(V2, "\"Autodesk.Revit.DB.Level\":{", "\"Autodesk.Revit.DB.Level\\u0007\":{");
        return cases;
    }

    private static string Replace(string text, string[] path, string value, bool add)
    {
        var root = JsonNode.Parse(text)!.AsObject();
        JsonNode parent = root;
        foreach (var step in path[..^1])
        {
            parent = parent is JsonArray array ? array[int.Parse(step, System.Globalization.CultureInfo.InvariantCulture)]!
                : parent[step] ?? (add ? parent[step] = new JsonObject() : throw new InvalidOperationException(step));
        }

        var replacement = JsonNode.Parse(value);
        var last = path[^1];
        if (parent is JsonArray items)
        {
            items[int.Parse(last, System.Globalization.CultureInfo.InvariantCulture)] = replacement;
        }
        else
        {
            var target = parent.AsObject();
            if (!add) target.ContainsKey(last).Should().BeTrue($"the path {string.Join("/", path)} must exist");
            target[last] = replacement;
        }

        return root.ToJsonString();
    }

    [Theory]
    [MemberData(nameof(Faults))]
    public void Both_validators_and_the_readers_agree_on_a_structural_fault(string name)
    {
        var text = FaultCases()[name]();
        foreach (var (layout, written) in new[] { ("as written", text), ("indented", Indented(text)) })
        {
            var path = Write("fault.json", written);
            var whole = Outcome(() => DocumentCaptureValidator.ValidateText(CanonicalJson.ReadText(path)));

            Outcome(() => DocumentCaptureValidator.ValidateFile(path)).Should().Be(whole, $"{layout}: the file is validated as its text is");

            string? streamed;
            try
            {
                streamed = DocumentCaptureValidator.TryValidateFile(path, out var problems) ? Outcome(() => problems) : null;
            }
            catch (Exception ex)
            {
                streamed = $"throws {ex.GetType().Name}: {ex.Message}";
            }

            if (streamed is not null)
                streamed.Should().Be(whole, $"{layout}: an entry at a time, the same problems as the whole text");

            // A file the validators cannot read at all, no reader reads, and each says why in the same words.
            if (whole.StartsWith("throws ", StringComparison.Ordinal))
            {
                var message = whole.Substring(whole.IndexOf(": ", StringComparison.Ordinal) + 2);
                FluentActions.Invoking(() => DocumentCaptureFile.Read(path)).Should().Throw<Exception>()
                    .Which.Message.Should().Be(message, layout);
            }
        }
    }

    private static string Indented(string text)
    {
        // Not JsonNode, which keeps only the last of two keys: a writer that copies the tokens as they are.
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(text));
        using var bytes = new MemoryStream();
        using (var writer = new Utf8JsonWriter(bytes, new JsonWriterOptions { Indented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            while (reader.Read())
            {
                switch (reader.TokenType)
                {
                    case JsonTokenType.StartObject: writer.WriteStartObject(); break;
                    case JsonTokenType.EndObject: writer.WriteEndObject(); break;
                    case JsonTokenType.StartArray: writer.WriteStartArray(); break;
                    case JsonTokenType.EndArray: writer.WriteEndArray(); break;
                    case JsonTokenType.PropertyName: writer.WritePropertyName(reader.GetString()!); break;
                    default: writer.WriteRawValue(reader.ValueSpan, skipInputValidation: true); break;
                }
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string Outcome(Func<List<string>> validate)
    {
        try
        {
            return "problems: " + string.Join(" | ", validate());
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException)
        {
            return $"throws {ex.GetType().Name}: {ex.Message}";
        }
    }

    [Fact]
    public void A_null_table_is_refused_by_every_reader_and_both_validators()
    {
        var path = Write("null-table.json", Edit(V2,
            $"\"Autodesk.Revit.DB.Level\":{{\n\"{Level}\":{{\"members\":{{}},\"name\":\"Level 1\",\"parameters\":[],\"stub\":true}}\n}}",
            "\"Autodesk.Revit.DB.Level\":null"));
        const string Message = "tables['Autodesk.Revit.DB.Level'] is null; a table is an object of rows.";

        // The validators report it, in the words the readers refuse it with; an entry at a time leaves it to the whole text.
        var problems = DocumentCaptureValidator.ValidateFile(path);
        problems.Should().Contain(Message);
        if (DocumentCaptureValidator.TryValidateFile(path, out var streamed))
            streamed.Should().Equal(problems);
        FluentActions.Invoking(() => DocumentCaptureFile.Read(path)).Should().Throw<JsonException>().WithMessage(Message);
        FluentActions.Invoking(() => CaptureFileSource.Open(path, _root).Dispose()).Should().Throw<JsonException>().WithMessage(Message);
        FluentActions.Invoking(() => DocumentCaptureFile.SaveFile(path, PathFor("out.json"))).Should().Throw<JsonException>().WithMessage(Message);
    }

    // ---- 3 and 4. limits ----

    [Fact]
    public void A_text_longer_than_the_limit_is_refused_as_it_arrives()
    {
        var prefix = "{\"kind\":\"project\",\"schemaVersion\":2,\"source\":\"";
        var act = () => Drain(CaptureLimits.Checked(new Generated(prefix, (byte)'x', CaptureLimits.MaxStringBytes + 10, "\"}")));
        act.Should().Throw<JsonException>().WithMessage("A text in the document is longer than 16 MiB at byte *docs/FORMAT.md, \"Limits\"*");

        // Exactly the limit is taken.
        Drain(CaptureLimits.Checked(new Generated(prefix, (byte)'x', CaptureLimits.MaxStringBytes, "\"}")));
    }

    [Fact]
    public void An_entry_longer_than_the_limit_is_refused_before_it_is_held()
    {
        // Short strings, so only the entry is too long: as a node, a row and a top-level member.
        var cases = new Dictionary<string, (string Prefix, string Suffix)>
        {
            ["An entry of nodes or geometry"] = ("{\"nodes\":{\"a\":[", "1]}}"),
            ["A row of tables"] = ("{\"tables\":{\"T\":{\"r\":[", "1]}}}"),
            ["A top-level member"] = ("{\"warnings\":[", "1]}"),
        };

        foreach (var (unit, (prefix, suffix)) in cases)
        {
            var act = () => Drain(CaptureLimits.Checked(new Generated(prefix, "\"ab\",", CaptureLimits.MaxEntryBytes + 64, suffix)));
            act.Should().Throw<JsonException>(unit).WithMessage($"{unit} is longer than 128 MiB at byte *", unit);
        }
    }

    [Fact]
    public void A_text_longer_than_the_limit_in_a_file_is_refused_by_every_reader_in_the_same_words()
    {
        var path = Write("long-name.json", Edit(V2, "\"Frozen wall\"", "\"" + new string('x', CaptureLimits.MaxStringBytes + 1) + "\""));
        const string Message = "A text in the document is longer than 16 MiB at byte *, the most a reader takes (docs/FORMAT.md, \"Limits\").";

        foreach (var (name, read) in new (string, Action)[]
                 {
                     ("Read", () => DocumentCaptureFile.Read(path)),
                     ("ValidateFile", () => DocumentCaptureValidator.ValidateFile(path)),
                     ("TryValidateFile", () => DocumentCaptureValidator.TryValidateFile(path, out _)),
                     ("Open", () => CaptureFileSource.Open(path, _root).Dispose()),
                     ("SaveFile", () => DocumentCaptureFile.SaveFile(path, PathFor("out.json"))),
                 })
            FluentActions.Invoking(read).Should().Throw<JsonException>(name).WithMessage(Message, name);
    }

    [Fact]
    public void Declarations_longer_than_their_limit_are_refused()
    {
        var act = () => Drain(CaptureLimits.Checked(new Generated("{\"declarations\":{\"types\":{\"A\":[", "\"ab\",", CaptureLimits.MaxDeclarationsBytes + 64, "1]}}}")));
        act.Should().Throw<JsonException>().WithMessage("declarations is longer than 16 MiB at byte *");
    }

    [Fact]
    public void Nesting_deeper_than_the_limit_is_refused_by_every_reader()
    {
        // The name of a row is at the fourth level: the document, tables, the table and the row.
        string Nested(int depth) => V2.Replace("\"Frozen wall\"", new string('[', depth - 4) + new string(']', depth - 4));

        var path = Write("deep.json", Nested(CaptureLimits.MaxDepth + 1));
        foreach (var read in new Action[] { () => CanonicalJson.ReadText(path), () => DocumentCaptureValidator.ValidateFile(path), () => CaptureFileSource.Open(path, _root).Dispose() })
            FluentActions.Invoking(read).Should().Throw<JsonException>().WithMessage("The document nests objects and arrays deeper than 64 levels at byte *");

        // At the limit the text is read, and the reader reports what is wrong with it.
        CanonicalJson.ReadText(Write("deep64.json", Nested(CaptureLimits.MaxDepth)));
    }

    [Fact]
    public void A_line_longer_than_the_limit_is_refused_by_fetch_without_holding_it()
    {
        // One row of 129 MiB on one line of the line layout: refused when the line passes 128 MiB.
        var path = PathFor("long-line.json");
        var text = V2;
        var cut = text.IndexOf("\"name\":\"Frozen wall\"", StringComparison.Ordinal);
        using (var file = new FileStream(path, FileMode.Create))
        {
            var head = Encoding.UTF8.GetBytes(text.Substring(0, cut) + "\"extra\":[");
            file.Write(head, 0, head.Length);
            var block = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("\"abcdefghijklmn\",", 1 << 14)));
            for (long written = 0; written < CaptureLimits.MaxEntryBytes + (1 << 20); written += block.Length)
                file.Write(block, 0, block.Length);
            var tail = Encoding.UTF8.GetBytes("1]," + text.Substring(cut));
            file.Write(tail, 0, tail.Length);
        }

        var before = GC.GetAllocatedBytesForCurrentThread();
        var act = () => CaptureFileSource.Open(path, _root).Dispose();
        act.Should().Throw<JsonException>().WithMessage("*longer than 128 MiB*");
        // The buffer doubles up to the limit, and no further: about three times the limit in all, where a longer
        // line had no bound.
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(4L * CaptureLimits.MaxEntryBytes);
    }

    [Fact]
    public void A_shape_longer_than_the_limit_is_refused_at_once()
    {
        // 200,000 words took 93 s when the shape was parsed by copying what was left of it at each word.
        var shape = string.Concat(Enumerable.Repeat("list ", 200_000)) + "int";
        var watch = Stopwatch.StartNew();
        var act = () => CaptureDeclarations.Parse($"{{\"types\":{{\"A\":{{\"X\":\"{shape}\"}}}}}}");
        act.Should().Throw<JsonException>().WithMessage($"declarations.types['A']['X'] is a shape of {shape.Length} characters; a shape is at most 4096*");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public void A_shape_at_the_limit_is_parsed_in_linear_time()
    {
        var shape = string.Concat(Enumerable.Repeat("list ", (CaptureLimits.MaxShapeLength - 3) / 5)) + "int";
        shape.Length.Should().BeLessThanOrEqualTo(CaptureLimits.MaxShapeLength);

        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 1000; i++)
            CaptureDeclarations.Parse($"{{\"types\":{{\"A\":{{\"X\":\"{shape}\"}}}}}}");
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void More_shapes_than_the_limit_are_refused()
    {
        var members = string.Join(",", Enumerable.Range(0, CaptureLimits.MaxDeclaredShapes + 1).Select(i => $"\"m{i}\":\"int\""));
        var act = () => CaptureDeclarations.Parse($"{{\"types\":{{\"A\":{{{members}}}}}}}");
        act.Should().Throw<JsonException>().WithMessage("declarations holds more than 262144 shapes*");
    }

    [Fact]
    public void A_fault_in_a_large_declaration_is_quoted_short()
    {
        var path = Write("big-shape.json", Edit(V2, "\"LevelId\":\"ref\"", $"\"LevelId\":[{string.Join(",", Enumerable.Repeat("1", 10_000))}]"));
        var problems = DocumentCaptureValidator.ValidateFile(path);
        problems.Should().ContainSingle(p => p.Contains("['LevelId'] is [1,1,", StringComparison.Ordinal))
            .Which.Length.Should().BeLessThan(400);
    }

    // ---- 5. a bare value that does not fit its shape ----

    public static TheoryData<string> Bare() => new(BareCases.Keys.OrderBy(k => k, StringComparer.Ordinal));

    private static readonly Dictionary<string, (string Shape, string Value)> BareCases = new()
    {
        ["a fraction for an int"] = ("int", "2.5"),
        ["2.0 for an int"] = ("int", "2.0"),
        ["an int too large for a long"] = ("int", "1e30"),
        ["a string for an int"] = ("int", "\"2\""),
        ["a double too large for a double"] = ("double", "1e400"),
        ["a string for a double"] = ("double", "\"x\""),
        ["a fraction for an enum"] = ("enum A.B", "1.5"),
        ["an array for an object"] = ("object A.B", "[1]"),
        ["an object for a list"] = ("list int", "{}"),
        ["a number for a bool"] = ("bool", "1"),
    };

    [Theory]
    [MemberData(nameof(Bare))]
    public void A_bare_value_that_does_not_fit_is_a_problem_at_its_place(string name)
    {
        var (shape, value) = BareCases[name];
        var text = Edit(Edit(V2, "{\"Geometry\":\"geometry\",", $"{{\"Count\":\"{shape}\",\"Geometry\":\"geometry\","),
            "\"members\":{\"Geometry\"", $"\"members\":{{\"Count\":{value},\"Geometry\"");
        var path = Write("bare.json", text);
        var place = $"tables['Autodesk.Revit.DB.Wall']['{Wall}'].members['Count']";

        DocumentCaptureValidator.ValidateFile(path).Should().ContainSingle()
            .Which.Should().StartWith($"{place} is a bare ").And.Contain($"which does not fit its shape '{shape}'");
        DocumentCaptureValidator.TryValidateFile(path, out var streamed).Should().BeTrue();
        streamed.Should().Equal(DocumentCaptureValidator.ValidateText(text));
        FluentActions.Invoking(() => DocumentCaptureFile.Read(path)).Should().Throw<JsonException>()
            .WithMessage($"{place} is a bare *").Which.Message.Should().NotContain("System.");
    }

    [Fact]
    public void A_compact_parameter_value_that_does_not_fit_is_a_problem_at_its_place()
    {
        var text = Edit(Edit(V2, "\"storageType\":\"Double\",\"value\":\"double\"", "\"storageType\":\"Integer\",\"value\":\"int\""),
            "9.8425196850393704", "9.5");
        var path = Write("param.json", text);

        DocumentCaptureValidator.ValidateFile(path).Should().ContainSingle()
            .Which.Should().StartWith($"tables['Autodesk.Revit.DB.Wall']['{Wall}'].parameters[0].value is a bare number");
        FluentActions.Invoking(() => DocumentCaptureFile.Read(path)).Should().Throw<JsonException>().Which.Message.Should().NotContain("System.");
    }

    [Fact]
    public void Ints_and_doubles_that_fit_still_read_bare()
    {
        var text = Edit(Edit(V2, "{\"Geometry\":\"geometry\",", "{\"Count\":\"int\",\"Geometry\":\"geometry\",\"Ratio\":\"double\","),
            "\"members\":{\"Geometry\"", "\"members\":{\"Count\":-9223372036854775808,\"Geometry\"");
        text = Edit(text, "\"Location\":{\"kind\"", "\"Ratio\":1e300,\"Location\":{\"kind\"");
        var members = DocumentCaptureFile.Parse(text).Nodes[Wall].Members;
        members["Count"].AsInteger.Should().Be(long.MinValue);
        members["Ratio"].AsDouble.Should().Be(1e300);
    }

    // ---- 6. a byte-order mark ----

    [Theory]
    [InlineData("v1.capture.json")]
    [InlineData("v2.capture.json")]
    [InlineData("v2-geometry.capture.json")]
    public void A_byte_order_mark_is_read_past_by_every_reader_and_never_written(string fixture)
    {
        var text = File.ReadAllText(Path.Combine(Versions, fixture));
        var plain = Write("plain.json", text);
        var marked = PathFor("marked.json");
        File.WriteAllText(marked, text, new UTF8Encoding(true));
        File.ReadAllBytes(marked).Take(3).Should().Equal(0xEF, 0xBB, 0xBF);

        DocumentCaptureValidator.ValidateFile(marked).Should().Equal(DocumentCaptureValidator.ValidateFile(plain));
        if (fixture.StartsWith("v2", StringComparison.Ordinal))
            DocumentCaptureValidator.TryValidateFile(marked, out _).Should().BeTrue("a mark is no reason to read the whole text");

        DocumentCaptureFile.SaveFile(marked, PathFor("from-marked.json"));
        DocumentCaptureFile.SaveFile(plain, PathFor("from-plain.json"));
        File.ReadAllBytes(PathFor("from-marked.json")).Should().Equal(File.ReadAllBytes(PathFor("from-plain.json")));
        File.ReadAllBytes(PathFor("from-marked.json")).Take(1).Should().Equal((byte)'{');
    }

    // ---- 7. a summary that does not fit its shape ----

    [Theory]
    [InlineData("solidCount")]
    [InlineData("faceCount")]
    [InlineData("faceSurfaceTypes")]
    public void A_summary_count_that_does_not_fit_the_recorded_solids_is_a_problem(string field)
    {
        var capture = WithCountedSummary();
        var summary = capture.Geometry.Values.Single().Summary!;
        switch (field)
        {
            case "solidCount": summary.SolidCount++; break;
            case "faceCount": summary.FaceCount++; summary.FaceSurfaceTypes["Plane"]++; break;
            default: summary.FaceSurfaceTypes["Plane"]--; break;
        }

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle()
            .Which.Should().Contain($".summary.{field}");

        // The same from a file, an entry at a time.
        var path = PathFor("summary.json");
        DocumentCaptureFile.Save(capture, path);
        DocumentCaptureValidator.TryValidateFile(path, out var streamed).Should().BeTrue();
        streamed.Should().ContainSingle().Which.Should().Contain($".summary.{field}");
    }

    /// <summary>Faces moved from one surface type to another leave the total as it was; the faces themselves tell.</summary>
    [Fact]
    public void Faces_counted_under_the_wrong_surface_type_are_a_problem()
    {
        var capture = WithCountedSummary();
        var types = capture.Geometry.Values.Single().Summary!.FaceSurfaceTypes;
        var other = types.Keys.First(k => k != "Plane");
        types[other]--;
        types["Plane"]++;

        DocumentCaptureValidator.Validate(capture).Should().ContainSingle()
            .Which.Should().Contain($".summary.faceSurfaceTypes counts {types[other]} face(s) of type '{other}'");

        var path = PathFor("swapped.json");
        DocumentCaptureFile.Save(capture, path);
        DocumentCaptureValidator.TryValidateFile(path, out var streamed).Should().BeTrue();
        streamed.Should().Equal(DocumentCaptureValidator.Validate(capture));
    }

    [Fact]
    public void What_only_Revit_can_measure_is_not_checked()
    {
        var capture = WithCountedSummary();
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();

        var summary = capture.Geometry.Values.Single().Summary!;
        summary.EdgeCount += 5;
        summary.Volume *= 2;
        summary.SurfaceArea += 1;
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty("Revit counts edges otherwise than the edge list, and measures the rest");
    }

    /// <summary>The sample with its shape's SAT left out, which is the only kind of shape whose counts are checked.</summary>
    private static DocumentCapture WithCountedSummary()
    {
        var capture = SampleCapture.Populated();
        var (key, blob) = capture.Geometry.Single();
        blob.Sat = null;
        capture.Geometry.Remove(key);
        var hash = GeometryHasher.Shape(blob);
        capture.Geometry[hash] = blob;
        foreach (var node in capture.Nodes.Values)
            Retarget(node.Members, key, hash);
        foreach (var shape in capture.Nodes.Values.SelectMany(n => n.Geometry?.Shapes ?? []).Where(s => s.Shape == key))
            shape.Shape = hash;

        // The faces by type as Revit counts them: by the short name of each surface. A face whose surface could not
        // be read is counted as a plane, which it may be.
        var types = blob.Summary!.FaceSurfaceTypes;
        types.Clear();
        foreach (var face in blob.Solids.SelectMany(s => s.Faces))
        {
            var type = face.Surface?.Type is { } full ? full.Substring(full.LastIndexOfAny(['.', '+']) + 1) : "Plane";
            types[type] = types.TryGetValue(type, out var count) ? count + 1 : 1;
        }

        types.Should().ContainKey("Plane");
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty("the sample is valid without its SAT");
        return capture;
    }

    private static void Retarget(Dictionary<string, ValueNode>? members, string from, string to)
    {
        foreach (var value in members?.Values ?? Enumerable.Empty<ValueNode>())
        {
            if (value is null) continue;
            if (value.Kind == ValueKinds.Geometry && value.Ref == from) value.Ref = to;
            Retarget(value.Members, from, to);
        }
    }

    // ---- helpers ----

    private static void Drain(Stream stream)
    {
        using (stream)
        {
            var buffer = new byte[1 << 16];
            while (stream.Read(buffer, 0, buffer.Length) > 0)
            {
            }
        }
    }

    /// <summary>A prefix, a fill repeated to a length, and a suffix, made as it is read: large input, no large array.</summary>
    private sealed class Generated : Stream
    {
        private readonly byte[] _prefix;
        private readonly byte[] _fill;
        private readonly long _fillLength;
        private readonly byte[] _suffix;
        private long _at;

        public Generated(string prefix, byte fill, long length, string suffix)
            : this(prefix, new[] { fill }, length, suffix)
        {
        }

        public Generated(string prefix, string fill, long length, string suffix)
            : this(prefix, Encoding.UTF8.GetBytes(fill), length, suffix)
        {
        }

        private Generated(string prefix, byte[] fill, long length, string suffix)
        {
            _prefix = Encoding.UTF8.GetBytes(prefix);
            _fill = fill;
            _fillLength = length / fill.Length * fill.Length;
            _suffix = Encoding.UTF8.GetBytes(suffix);
        }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var total = _prefix.Length + _fillLength + _suffix.Length;
            var n = 0;
            while (n < count && _at < total)
            {
                var at = _at;
                buffer[offset + n++] = at < _prefix.Length ? _prefix[at]
                    : at < _prefix.Length + _fillLength ? _fill[(at - _prefix.Length) % _fill.Length]
                    : _suffix[at - _prefix.Length - _fillLength];
                _at++;
            }

            return n;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _at; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
