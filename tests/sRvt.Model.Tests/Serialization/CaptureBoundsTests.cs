using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// Every byte of a capture belongs to a unit with a limit: a token (a text, a number, a word, a run of white space) or
/// an entry, row or member. Every reader refuses what breaks one in the same words, and the writer never writes what a
/// reader would refuse (docs/FORMAT.md, "Limits").
/// </summary>
public sealed class CaptureBoundsTests : IDisposable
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

    private const string Wall = "11111111-2222-4333-8444-555555555555-00000001";
    private const string Level = "11111111-2222-4333-8444-555555555555-00000002";

    private string Write(string name, string text)
    {
        var path = PathFor(name);
        File.WriteAllText(path, text, new UTF8Encoding(false));
        return path;
    }

    private string WriteBytes(string name, byte[] bytes)
    {
        var path = PathFor(name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static string Edit(string text, string from, string to)
    {
        text.Should().Contain(from, "the edit must find what it changes");
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return text.Substring(0, at) + to + text.Substring(at + from.Length);
    }

    /// <summary>Every reader of a file, each by its name.</summary>
    private Dictionary<string, Action> Readers(string path)
    {
        var output = PathFor("out.json");
        return new Dictionary<string, Action>
        {
            ["ReadText"] = () => CanonicalJson.ReadText(path),
            ["Read"] = () => DocumentCaptureFile.Read(path),
            ["Parse"] = () => DocumentCaptureFile.Parse(Encoding.UTF8.GetString(File.ReadAllBytes(path))),
            ["ValidateFile"] = () => DocumentCaptureValidator.ValidateFile(path),
            ["TryValidateFile"] = () => DocumentCaptureValidator.TryValidateFile(path, out _),
            ["SaveFile"] = () => DocumentCaptureFile.SaveFile(path, output),
            ["Open for fetch"] = () => CaptureFileSource.Open(path, _root).Dispose(),
            ["Checked stream"] = () => Drain(CaptureLimits.Checked(File.OpenRead(path))),
        };
    }

    /// <summary>Every reader refuses the file, as a <see cref="JsonException"/> whose message matches, and writes nothing.</summary>
    /// <param name="except">Readers left out: <see cref="DocumentCaptureFile.Parse"/> takes text, so it never sees bytes.</param>
    private void EveryReaderRefuses(string path, string message, params string[] except)
    {
        foreach (var (reader, read) in Readers(path).Where(r => !except.Contains(r.Key)))
        {
            FluentActions.Invoking(read).Should().Throw<JsonException>(reader).WithMessage(message, reader);
        }

        File.Exists(PathFor("out.json")).Should().BeFalse();
    }

    // ---- 1. a number is a token with a limit ----

    private static readonly string LongNumber = "1" + new string('0', CaptureLimits.MaxNumberBytes);

    public static TheoryData<string> NumberPlaces() => new(NumberCases.Keys.OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>A number one byte over the limit, in each kind of place: the reviewer's 200 MB ones were in the first four.</summary>
    private static readonly Dictionary<string, Func<string>> NumberCases = new()
    {
        ["v2 nodes"] = () => Edit(V2, "\"kind\":\"project\",", $"\"kind\":\"project\",\n\"nodes\":{LongNumber},"),
        ["v2 tables"] = () => Edit(V2, "\"tables\":{", $"\"tables\":{LongNumber},\"x\":{{"),
        ["v2 geometry"] = () => Edit(V2, "\"geometry\":{", $"\"geometry\":{LongNumber},\"x\":{{"),
        ["v2 nodes array"] = () => Edit(V2, "\"kind\":\"project\",", $"\"kind\":\"project\",\n\"nodes\":[{LongNumber}],"),
        ["v2 row member"] = () => Edit(V2, "\"name\":\"Level 1\"", $"\"name\":{LongNumber}"),
        ["v2 envelope"] = () => Edit(V2, "\"schemaVersion\":2", $"\"schemaVersion\":{LongNumber}"),
        ["v2 negative exponent"] = () => Edit(V2, "\"schemaVersion\":2", "\"schemaVersion\":-2e" + new string('0', CaptureLimits.MaxNumberBytes)),
        ["v1 node member"] = () => Edit(V1, "\"stub\": true", $"\"stub\": {LongNumber}"),
    };

    [Theory]
    [MemberData(nameof(NumberPlaces))]
    public void A_number_longer_than_the_limit_is_refused_by_every_reader_wherever_it_is(string place)
    {
        var path = Write("number.json", NumberCases[place]());
        EveryReaderRefuses(path, $"A number in the document is longer than {CaptureLimits.MaxNumberBytes} bytes at byte *");
    }

    [Fact]
    public void A_number_at_the_limit_is_read_and_the_numbers_sRvt_writes_are_far_below_it()
    {
        // As long as a number may be: read as JSON, and refused only for what it is.
        var exact = "0." + new string('1', CaptureLimits.MaxNumberBytes - 2);
        Drain(CaptureLimits.Checked(new MemoryStream(Encoding.UTF8.GetBytes("{\"a\":" + exact + "}"))));
        var path = Write("exact.json", Edit(V2, "\"surfaceArea\":6", "\"surfaceArea\":" + exact));
        DocumentCaptureFile.Read(path).Geometry.Values.Single().Summary!.SurfaceArea.Should().BeApproximately(0.111111, 1e-6);

        // The longest a double or a long is written: a double in its shortest round-trip form, and a long in full.
        var longest = new[] { -1.7976931348623157E+308, -2.2250738585072014E-308, -4.9406564584124654E-324, -0.00012345678901234567 }
            .Select(d => JsonDocument.Parse(CanonicalJson.Serialize(ValueNode.FromDouble(d))).RootElement.GetProperty("asDouble").GetRawText())
            .Concat([JsonDocument.Parse(CanonicalJson.Serialize(ValueNode.FromInteger(long.MinValue))).RootElement.GetProperty("asInteger").GetRawText()]);
        foreach (var text in longest)
            text.Length.Should().BeInRange(20, CaptureLimits.MaxNumberBytes - 32, text);
    }

    [Fact]
    public void A_number_of_200_MB_is_refused_as_its_first_bytes_arrive()
    {
        foreach (var prefix in new[] { "{\"nodes\":", "{\"tables\":", "{\"geometry\":", "{\"nodes\":[", "{\"nodes\":{\"a\":{\"m\":[" })
        {
            var read = () => Drain(CaptureLimits.Checked(new Generated(prefix, (byte)'1', 200L << 20, "}")));
            read.Should().Throw<JsonException>(prefix).WithMessage($"A number in the document is longer than {CaptureLimits.MaxNumberBytes} bytes at byte {prefix.Length}*");
        }
    }

    // ---- 2. a run of white space is a token with a limit ----

    public static TheoryData<string> WhiteSpacePlaces() => new(["after the root", "before a colon", "after a colon", "in a row", "before the end", "after the end"]);

    private static string WithSpace(string place, int length)
    {
        var space = new string(' ', length - 1) + "\n";
        return place switch
        {
            "after the root" => Edit(V2, "{\n\"capturedUtc\"", "{" + space + "\"capturedUtc\""),
            "before a colon" => Edit(V2, "\"kind\":", "\"kind\"" + space + ":"),
            "after a colon" => Edit(V2, "\"kind\":", "\"kind\":" + space),
            "in a row" => Edit(V2, "\"name\":\"Level 1\"", "\"name\":" + space + "\"Level 1\""),
            "before the end" => Edit(V2, "]\n}", "]" + space + "}"),
            _ => V2.TrimEnd() + space
        };
    }

    [Theory]
    [MemberData(nameof(WhiteSpacePlaces))]
    public void A_run_of_white_space_over_the_limit_is_refused_wherever_it_is(string place)
    {
        var path = Write("space.json", WithSpace(place, CaptureLimits.MaxWhitespaceBytes + 1));
        EveryReaderRefuses(path, $"The document has more than {CaptureLimits.MaxWhitespaceBytes} bytes of white space in a row at byte *");

        // At the limit it is white space as any other.
        var exact = Write("exact.json", WithSpace(place, CaptureLimits.MaxWhitespaceBytes));
        DocumentCaptureValidator.ValidateFile(exact).Should().BeEmpty(place);
    }

    [Fact]
    public void White_space_of_200_MB_is_refused_as_it_arrives()
    {
        var read = () => Drain(CaptureLimits.Checked(new Generated("{", (byte)' ', 200L << 20, "}")));
        read.Should().Throw<JsonException>().WithMessage($"The document has more than {CaptureLimits.MaxWhitespaceBytes} bytes of white space in a row at byte 4097,*", "the place is that of the byte over the limit");

        // The indented layout writes far less in a row than the limit.
        DocumentCaptureFile.SaveText(V2, PathFor("indented.json"), CaptureLayout.Indented);
        LongestSpace(File.ReadAllText(PathFor("indented.json"))).Should().BeLessThan(CaptureLimits.MaxWhitespaceBytes / 16);
    }

    private static int LongestSpace(string text)
    {
        int longest = 0, run = 0;
        foreach (var c in text)
        {
            run = c is ' ' or '\n' or '\r' or '\t' ? run + 1 : 0;
            longest = Math.Max(longest, run);
        }

        return longest;
    }

    // ---- 3, 5 and 8e. a name given twice, at any level, and a known name in another case ----

    public static TheoryData<string> Repeats() => new(RepeatCases.Keys.OrderBy(k => k, StringComparer.Ordinal));

    private static readonly Dictionary<string, (Func<string> Text, string Message)> RepeatCases = new()
    {
        ["tables twice"] = (() => Edit(V2, "\"kind\":\"project\",", "\"kind\":\"project\",\n\"tables\":{},"),
            "The document gives the name 'tables' twice in one object, at byte *"),
        ["nodes twice"] = (() => Edit(V2, "\"kind\":\"project\",", "\"kind\":\"project\",\n\"nodes\":{},\n\"nodes\":{},"),
            "The document gives the name 'nodes' twice in one object, at byte *"),
        ["kind twice"] = (() => Edit(V2, "\"kind\":\"project\",", "\"kind\":\"project\",\n\"kind\":\"project\","),
            "The document gives the name 'kind' twice in one object, at byte *"),
        ["row twice in a table"] = (() => Edit(V2, $"\"{Level}\":{{\"members\":{{}},\"name\":\"Level 1\",\"parameters\":[],\"stub\":true}}\n",
                $"\"{Level}\":{{\"members\":{{}},\"name\":\"Level 1\",\"parameters\":[],\"stub\":true}},\n\"{Level}\":{{\"members\":{{}},\"name\":\"Level 1\",\"parameters\":[],\"stub\":true}}\n"),
            $"The document gives the key '{Level}' twice in $['tables']['Autodesk.Revit.DB.Level'], at byte *"),
        ["member twice in a row"] = (() => Edit(V2, "\"name\":\"Level 1\"", "\"name\":\"Level 1\",\"name\":\"Level 2\""),
            "The document gives the name 'name' twice in one object, at byte *"),
        ["declared class twice"] = (() => Edit(V2, "\"types\":{\n", "\"types\":{\n\"Autodesk.Revit.DB.Wall\":{},\n"),
            "The document gives the name 'Autodesk.Revit.DB.Wall' twice in one object, at byte *"),
        ["table twice"] = (() => Edit(V2, "\"tables\":{\n", "\"tables\":{\n\"Autodesk.Revit.DB.Wall\":{},\n"),
            "The document names the table 'Autodesk.Revit.DB.Wall' twice in $['tables'], at byte *"),
        ["v1 node twice"] = (() => Edit(V1, $"\"{Level}\": {{", $"\"{Level}\": {{}},\n    \"{Level}\": {{"),
            $"The document gives the key '{Level}' twice in $['nodes'], at byte *"),
    };

    [Theory]
    [MemberData(nameof(Repeats))]
    public void A_name_given_twice_is_refused_by_every_reader_at_its_place(string name)
    {
        var (text, message) = RepeatCases[name];
        var path = Write("twice.json", text());
        EveryReaderRefuses(path, message);
        FluentActions.Invoking(() => DocumentCaptureValidator.ValidateText(text())).Should().Throw<JsonException>().WithMessage(message);
    }

    public static TheoryData<string> Cases() => new(["Tables", "NODES", "Geometry", "SchemaVersion"]);

    [Theory]
    [MemberData(nameof(Cases))]
    public void A_known_top_level_name_in_another_case_is_reported_by_both_validators_and_refused_by_every_reader(string name)
    {
        var known = name.ToLowerInvariant() == "schemaversion" ? "schemaVersion" : name.ToLowerInvariant();
        var text = name == "SchemaVersion"
            ? Edit(V2, "\"schemaVersion\":2", "\"SchemaVersion\":2")
            : Edit(V2, "\"kind\":\"project\",", $"\"kind\":\"project\",\n\"{name}\":{{}},");
        var path = Write("case.json", text);
        var problem = $"The top-level name '{name}' is '{known}' in another case; a name is read as it is written*";

        DocumentCaptureValidator.ValidateFile(path).Should().Contain(p => p.StartsWith($"The top-level name '{name}' is '{known}' in another case", StringComparison.Ordinal));
        DocumentCaptureValidator.ValidateText(text).Should().Contain(p => p.StartsWith($"The top-level name '{name}' is '{known}' in another case", StringComparison.Ordinal));
        if (DocumentCaptureValidator.TryValidateFile(path, out var streamed))
            streamed.Should().Equal(DocumentCaptureValidator.ValidateText(text));

        foreach (var (reader, read) in new Dictionary<string, Action>
                 {
                     ["Read"] = () => DocumentCaptureFile.Read(path), ["Parse"] = () => DocumentCaptureFile.Parse(text),
                     ["SaveFile"] = () => DocumentCaptureFile.SaveFile(path, PathFor("out.json")),
                     ["Open for fetch"] = () => CaptureFileSource.Open(path, _root).Dispose()
                 })
        {
            FluentActions.Invoking(read).Should().Throw<JsonException>(reader).WithMessage(problem, reader);
        }
    }

    [Fact]
    public void A_key_given_twice_in_a_file_for_fetch_is_refused_in_the_words_of_every_reader()
    {
        // The line layout, which fetch reads by itself; before, the refusal of the scan was swallowed and the file
        // was read again by a reader that crashed on the duplicate.
        foreach (var (name, (text, message)) in RepeatCases.Where(c => !c.Key.StartsWith("v1", StringComparison.Ordinal)))
        {
            var path = Write("twice.json", text());
            File.ReadAllBytes(path).Take(3).Should().Equal((byte)'{', (byte)'\n', (byte)'"');
            FluentActions.Invoking(() => CaptureFileSource.Open(path, _root).Dispose()).Should().Throw<JsonException>(name).WithMessage(message, name);
        }

        Directory.GetFiles(_root, "sRvt-*").Should().BeEmpty("no copy of the input is left");
    }

    // ---- 4. invalid UTF-8 in a file for fetch ----

    public static TheoryData<string> BadUtf8() => new(["\xff", "overlong", "CESU-8", "truncated"]);

    [Theory]
    [MemberData(nameof(BadUtf8))]
    public void Bytes_that_are_not_UTF8_are_refused_by_every_reader_also_in_the_line_layout(string kind)
    {
        var bytes = kind switch
        {
            "overlong" => new byte[] { 0xC0, 0xAF },
            "CESU-8" => new byte[] { 0xED, 0xA0, 0x80, 0xED, 0xB0, 0x80 },
            "truncated" => new byte[] { 0xE2, 0x82 },
            _ => new byte[] { 0xFF }
        };

        foreach (var place in new[] { "\"name\":\"Level", $"\"{Wall}" })
        {
            var text = Encoding.UTF8.GetBytes(V2);
            var at = V2.IndexOf(place, StringComparison.Ordinal) + place.Length - 2;
            var path = WriteBytes("bad.json", text.Take(at).Concat(bytes).Concat(text.Skip(at)).ToArray());
            EveryReaderRefuses(path, "The document is not valid UTF-8 at byte *", "Parse");
        }
    }

    // ---- 8b. UTF-16 and UTF-32 ----

    public static TheoryData<string> Encodings() => new(["UTF-16LE", "UTF-16BE", "UTF-32LE", "UTF-32BE", "UTF-16LE without a mark"]);

    [Theory]
    [MemberData(nameof(Encodings))]
    public void A_file_in_UTF16_or_UTF32_is_refused_by_every_reader(string name)
    {
        var encoding = name switch
        {
            "UTF-16BE" => (Encoding)new UnicodeEncoding(true, true),
            "UTF-32LE" => new UTF32Encoding(false, true),
            "UTF-32BE" => new UTF32Encoding(true, true),
            "UTF-16LE without a mark" => new UnicodeEncoding(false, false),
            _ => new UnicodeEncoding(false, true)
        };

        var path = WriteBytes("wide.json", encoding.GetPreamble().Concat(encoding.GetBytes(V2)).ToArray());
        EveryReaderRefuses(path, "The document is not UTF-8: it * as UTF-16 or UTF-32 text does. A capture is UTF-8*", "Parse");
    }

    // ---- 8f. NaN and Infinity as bare words ----

    [Theory]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-Infinity")]
    public void A_bare_NaN_or_Infinity_is_reported_at_its_place_in_sRvt_words(string word)
    {
        var path = Write("nan.json", Edit(V2, "\"surfaceArea\":6", "\"surfaceArea\":" + word));
        EveryReaderRefuses(path, "The document holds NaN or Infinity as a bare word at byte *, which is not JSON; a capture writes a number that is not finite as the string \"NaN\", \"Infinity\" or \"-Infinity\".");
    }

    // ---- 6. the writer writes only what a reader takes ----

    [Fact]
    public void A_text_of_control_characters_is_written_as_escapes_and_read_back()
    {
        // Three million U+0001 are 18 MB as escapes, and 3 MB of text: the limit counts the text, so it is read.
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.WallId].Name = new string('\u0001', 3_000_000);
        var path = PathFor("control.project.json");

        DocumentCaptureFile.Save(capture, path);

        new FileInfo(path).Length.Should().BeGreaterThan(CaptureLimits.MaxStringBytes);
        DocumentCaptureFile.Read(path).Nodes[SampleCapture.WallId].Name.Should().Be(capture.Nodes[SampleCapture.WallId].Name);
        DocumentCaptureValidator.ValidateFile(path).Should().BeEmpty();
    }

    [Fact]
    public void A_text_over_the_limit_is_not_written()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.WallId].Name = new string('a', CaptureLimits.MaxStringBytes + 1);
        var path = PathFor("long.project.json");

        var save = () => DocumentCaptureFile.Save(capture, path);
        save.Should().Throw<JsonException>().WithMessage("The capture is not written, because no reader would take the text back: A text in the document is longer than 16 MiB at byte *");
        File.Exists(path).Should().BeFalse();
        Directory.GetFiles(_root).Should().BeEmpty("the temporary file is deleted too");

        // At the limit it is written and read.
        capture.Nodes[SampleCapture.WallId].Name = new string('\u00e9', CaptureLimits.MaxStringBytes / 2);
        DocumentCaptureFile.Save(capture, path);
        DocumentCaptureFile.Read(path).Nodes[SampleCapture.WallId].Name!.Length.Should().Be(CaptureLimits.MaxStringBytes / 2);
    }

    [Fact]
    public void An_entry_over_the_limit_is_not_written()
    {
        // Nine texts of 15 MiB, one instance each time, so the model is small and the entry is not.
        var capture = SampleCapture.Populated();
        var text = new string('a', 15 << 20);
        for (var i = 0; i < 9; i++)
            capture.Nodes[SampleCapture.TypeId].Members["M" + i] = ValueNode.FromString(text);
        var path = PathFor("large.project.json");

        var save = () => DocumentCaptureFile.Save(capture, path);
        save.Should().Throw<JsonException>().WithMessage("The capture is not written, because no reader would take the text back: * is longer than 128 MiB at byte *");
        File.Exists(path).Should().BeFalse();
    }

    /// <summary>Every double property of the model, and a way to set it, in each place it can be.</summary>
    private static readonly Dictionary<string, (string Property, Action<DocumentCapture, double> Set)> DoublePlaces = new()
    {
        ["summary volume"] = ("GeometrySummary.Volume", (c, d) => Summary(c).Volume = d),
        ["summary area"] = ("GeometrySummary.SurfaceArea", (c, d) => Summary(c).SurfaceArea = d),
        ["summary centroid"] = ("PointDef.X", (c, d) => Summary(c).Centroid!.X = d),
        ["summary box"] = ("PointDef.Y", (c, d) => Summary(c).BoundingBoxMin!.Y = d),
        ["node box"] = ("PointDef.Z", (c, d) => c.Nodes[SampleCapture.WallId].Geometry!.Box!.Max!.Z = d),
        ["mesh vertex"] = ("PointDef.X", (c, d) => c.Geometry[SampleCapture.GeometryHash].Meshes[0].Vertices[0].X = d),
        ["placement"] = ("PointDef.Y", (c, d) => c.Nodes[SampleCapture.WallId].Geometry!.Shapes[0].Placement!.Origin!.Y = d),
        ["placement scale"] = ("TransformDef.Scale", (c, d) => c.Nodes[SampleCapture.WallId].Geometry!.Shapes[0].Placement!.Scale = d),
        ["member"] = ("ValueNode.AsDouble", (c, d) => c.Nodes[SampleCapture.WallId].Members["Width"].AsDouble = d),
        ["parameter"] = ("ValueNode.AsDouble", (c, d) => c.Nodes[SampleCapture.WallId].Parameters[0].Value!.AsDouble = d),
        ["primitive member"] = ("ValueNode.AsDouble", (c, d) => c.Geometry[SampleCapture.GeometryHash].Solids[0].Edges
            .First(e => e.Curve?.Members?.ContainsKey("Radius") == true).Curve!.Members!["Radius"].AsDouble = d),
    };

    private static GeometrySummary Summary(DocumentCapture c) => c.Geometry[SampleCapture.GeometryHash].Summary!;

    [Fact]
    public void Every_double_of_the_model_has_a_place_in_the_test_of_numbers_that_are_not_finite()
    {
        var declared = SampleCapture.ModelTypes.SelectMany(type => type
                .GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType == typeof(double) || p.PropertyType == typeof(double?))
                .Select(p => $"{type.Name}.{p.Name}"))
            .ToList();

        declared.Should().BeEquivalentTo(DoublePlaces.Values.Select(p => p.Property).Distinct());
    }

    public static TheoryData<string, double> NonFinite()
    {
        var data = new TheoryData<string, double>();
        foreach (var place in DoublePlaces.Keys.OrderBy(k => k, StringComparer.Ordinal))
        foreach (var value in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            data.Add(place, value);
        return data;
    }

    [Theory]
    [MemberData(nameof(NonFinite))]
    public void A_number_that_is_not_finite_is_written_in_its_documented_form_or_not_at_all(string place, double value)
    {
        var capture = SampleCapture.Populated();
        DoublePlaces[place].Set(capture, value);
        var path = PathFor("nonfinite.project.json");
        var save = () => DocumentCaptureFile.Save(capture, path);

        if (DoublePlaces[place].Property == "ValueNode.AsDouble")
        {
            // A value has its own form, which ValueNode.FromDouble makes; a raw one is refused in words, not by a crash.
            save.Should().Throw<JsonException>().WithMessage("A double that is not finite (*) has no JSON number, so it is not written.*ValueNode.FromDouble*");
            File.Exists(path).Should().BeFalse();
            FluentActions.Invoking(() => CanonicalJson.Serialize(capture)).Should().Throw<JsonException>();
            return;
        }

        save();
        var text = File.ReadAllText(path);
        text.Should().Contain(value is double.NaN ? "\"NaN\"" : value > 0 ? "\"Infinity\"" : "\"-Infinity\"");
        CanonicalJson.Serialize(DocumentCaptureFile.Read(path)).Should().Be(CanonicalJson.Serialize(capture));
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void A_value_that_is_not_finite_made_as_documented_round_trips(double value)
    {
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.WallId].Members["Width"] = ValueNode.FromDouble(value);
        var path = PathFor("value.project.json");

        DocumentCaptureFile.Save(capture, path);

        CanonicalJson.Serialize(DocumentCaptureFile.Read(path)).Should().Be(CanonicalJson.Serialize(capture));
    }

    /// <summary>A capture records none (<c>UnsetDouble</c>), but a file that has one keeps it.</summary>
    [Theory]
    [InlineData(0x0000000000000001)]
    [InlineData(0x000FFFFFFFFFFFFF)]
    [InlineData(unchecked((long)0x8000000000000001))]
    public void A_subnormal_number_in_a_file_keeps_its_bits_when_read_and_written(long bits)
    {
        var value = BitConverter.Int64BitsToDouble(bits);
        var capture = SampleCapture.Populated();
        var wall = capture.Nodes[SampleCapture.WallId];
        wall.Members["Width"] = ValueNode.FromDouble(value);
        wall.Parameters[0].Value = ValueNode.FromDouble(value);
        capture.Geometry[SampleCapture.GeometryHash].Summary!.Centroid!.X = value;
        var (first, second, older) = (PathFor("first.project.json"), PathFor("second.project.json"), PathFor("older.json"));

        DocumentCaptureFile.Save(capture, first);
        var read = DocumentCaptureFile.Read(first);
        DocumentCaptureFile.Save(read, second);
        File.WriteAllText(older, CanonicalJson.Serialize(capture));

        foreach (var found in new[] { read, DocumentCaptureFile.Read(second), DocumentCaptureFile.Read(older) })
        {
            var node = found.Nodes[SampleCapture.WallId];
            new[] { node.Members["Width"].AsDouble!.Value, node.Parameters[0].Value!.AsDouble!.Value, found.Geometry[SampleCapture.GeometryHash].Summary!.Centroid!.X }
                .Select(BitConverter.DoubleToInt64Bits).Should().Equal(bits, bits, bits);
        }

        File.ReadAllBytes(second).Should().Equal(File.ReadAllBytes(first));
    }

    // ---- 8a. the limit of an entry counts its value, in the line layout as anywhere ----

    [Fact]
    public void An_entry_of_exactly_the_limit_is_read_by_fetch_and_one_byte_more_is_refused_by_every_reader()
    {
        var path = PathFor("entry.project.json");
        WriteWithEntry(path, CaptureLimits.MaxEntryBytes);

        using (var source = CaptureFileSource.Open(path, _root))
        {
            source.Converted.Should().BeFalse("the line layout is read as it is");
            source.Node(Level)!.Name.Should().Be("Level 1");
        }

        Drain(CaptureLimits.Checked(File.OpenRead(path)));

        WriteWithEntry(path, CaptureLimits.MaxEntryBytes + 1);
        foreach (var read in new Action[] { () => CaptureFileSource.Open(path, _root).Dispose(), () => Drain(CaptureLimits.Checked(File.OpenRead(path))) })
            read.Should().Throw<JsonException>().WithMessage("* is longer than 128 MiB at byte *");
    }

    /// <summary>The frozen version 2 sample with one more node, whose value is <paramref name="length"/> bytes.</summary>
    private static void WriteWithEntry(string path, int length)
    {
        const string Key = "big";
        var head = Edit(V2, "\"kind\":\"project\",\n", "\"kind\":\"project\",\n\"nodes\":{\n\"" + Key + "\":");
        var at = head.IndexOf("\"" + Key + "\":", StringComparison.Ordinal) + Key.Length + 3;
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20);
        var before = Encoding.UTF8.GetBytes(head.Substring(0, at));
        file.Write(before, 0, before.Length);

        // An object of texts of 8 MiB, the last cut to make the value exactly the length.
        var chunk = new byte[8 << 20];
        chunk.AsSpan().Fill((byte)'a');
        file.WriteByte((byte)'{');
        var written = 1L;
        for (var i = 0; written < length; i++)
        {
            var name = Encoding.UTF8.GetBytes((i == 0 ? "" : ",") + "\"m" + i + "\":\"");
            var room = length - written - name.Length - 2;
            var take = (int)Math.Min(chunk.Length, room);
            file.Write(name, 0, name.Length);
            file.Write(chunk, 0, take);
            file.Write("\"}"u8.ToArray(), 0, take == room ? 2 : 1);
            written += name.Length + take + (take == room ? 2 : 1);
        }

        var after = Encoding.UTF8.GetBytes("\n},\n" + head.Substring(at).TrimStart());
        file.Write(after, 0, after.Length);
    }

    // ---- 9. a slice says so in its structure ----

    [Fact]
    public void A_slice_whose_warning_is_deleted_is_still_a_slice_and_one_without_its_record_is_warned_of()
    {
        var path = PathFor("model.project.json");
        DocumentCaptureFile.Save(SampleCapture.Populated(), path);
        using var result = CaptureFetch.Fetch(CaptureSources.Of(DocumentCaptureFile.Read(path)), [SampleCapture.WallId], new FetchOptions { Depth = 0 });
        var slice = result.ToCapture();

        slice.Scope!.Fetched.Should().BeEquivalentTo(new FetchRecord { Direction = "uses", Depth = 0 });
        slice.Warnings.RemoveAll(w => w.StartsWith("fetch", StringComparison.Ordinal));
        CaptureFetch.IsFetchedSlice(slice).Should().BeTrue("the record says so");
        DocumentCaptureValidator.Warnings(slice).Should().BeEmpty();

        // Without the record too, the file looks like a whole capture, and the validator says that it may not be.
        slice.Scope.Fetched = null;
        CaptureFetch.IsFetchedSlice(slice).Should().BeFalse();
        var saved = PathFor("slice.project.json");
        DocumentCaptureFile.Save(slice, saved);
        DocumentCaptureValidator.Warnings(slice).Should().ContainSingle().Which.Should().Contain("scope.fetched is not there");
        DocumentCaptureValidator.TryValidateFile(saved, out var problems, out _, out var warnings).Should().BeTrue();
        problems.Should().BeEmpty();
        warnings.Should().Equal(DocumentCaptureValidator.Warnings(slice));

        // A whole capture is no slice and gets no warning.
        DocumentCaptureValidator.Warnings(SampleCapture.Populated()).Should().BeEmpty();
    }

    [Fact]
    public void A_record_of_a_fetch_that_does_not_fit_is_a_problem()
    {
        var capture = SampleCapture.Populated();
        capture.Scope!.Fetched = new FetchRecord { Direction = "sideways", Depth = -1, Limit = 0, CutAtDepth = 0 };
        capture.Scope.Selection!.UniqueIds = null;

        DocumentCaptureValidator.Validate(capture).Should().Contain(p => p.Contains("scope.fetched.direction"))
            .And.Contain(p => p.Contains("scope.fetched.depth")).And.Contain(p => p.Contains("scope.fetched.limit"))
            .And.Contain(p => p.Contains("scope.fetched.cutAtDepth")).And.Contain(p => p.Contains("scope.selection.uniqueIds is not"));
    }

    [Theory]
    [InlineData("\"sourceSha256\":\"abc\"", "scope.fetched.sourceSha256 is not 64 lowercase hexadecimal digits; it is the SHA-256 of the file fetched from.")]
    [InlineData("\"sourceSha256\":\"ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789\"", "scope.fetched.sourceSha256 is not 64 lowercase hexadecimal digits; it is the SHA-256 of the file fetched from.")]
    [InlineData("\"fromSlice\":false", "scope.fetched.fromSlice is false; it is true or absent.")]
    public void A_record_of_a_fetch_with_a_sha256_or_a_fromSlice_the_schema_forbids_is_a_problem_to_both_validators(string member, string problem)
    {
        // As the schema says (docs/schema/project-capture.v2.schema.json, FetchRecord): both validators took them.
        var path = Write("fetched.json", Edit(V2, "\"scopeManifestHash\":\"c0ffee\",",
            $"\"scope\":{{\"fetched\":{{\"direction\":\"uses\",{member}}},\"geometry\":\"summary\",\"selection\":{{\"uniqueIds\":[\"{Wall}\"]}}}},\n\"scopeManifestHash\":\"c0ffee\","));

        DocumentCaptureValidator.ValidateFile(path).Should().Contain(problem);
        DocumentCaptureValidator.TryValidateFile(path, out var streamed).Should().BeTrue();
        streamed.Should().Contain(problem);

        // As fetch writes it, it is no problem; and fetch is not given one it would write wrong.
        var good = Write("good.json", Edit(V2, "\"scopeManifestHash\":\"c0ffee\",",
            $"\"scope\":{{\"fetched\":{{\"direction\":\"uses\",\"fromSlice\":true,\"sourceSha256\":\"{new string('a', 64)}\"}},\"geometry\":\"summary\",\"selection\":{{\"uniqueIds\":[\"{Wall}\"]}}}},\n\"scopeManifestHash\":\"c0ffee\","));
        DocumentCaptureValidator.ValidateFile(good).Should().BeEmpty();
        var options = new FetchOptions { SourceSha256 = new string('A', 64) };
        FluentActions.Invoking(() => CaptureFetch.Fetch(CaptureSources.Of(SampleCapture.Populated()), [SampleCapture.WallId], options))
            .Should().Throw<ArgumentException>().WithMessage("The sha256 of the source is 64 lowercase hexadecimal digits.*");
    }

    // ---- 10. nesting: an entry of nodes one level less, as version 2 writes it one level deeper ----

    /// <summary>
    /// The member <c>Location</c> of the wall of the version 1 sample as lists in lists around its value, nested
    /// <paramref name="depth"/> levels from the document: the member is at level 5, and each list takes two.
    /// </summary>
    private static string V1NestedTo(int depth)
    {
        var lists = (depth - 5) / 2;
        var value = (depth - 5) % 2 == 0 ? "{\"kind\":\"denied\",\"reason\":\"disabled\"}" : "{\"kind\":\"list\",\"items\":[]}";
        for (var i = 0; i < lists; i++) value = "{\"kind\":\"list\",\"items\":[" + value + "]}";
        return Edit(V1, "\"Location\": {\n          \"kind\": \"denied\",\n          \"reason\": \"disabled\"\n        }", "\"Location\": " + value);
    }

    [Fact]
    public void A_version_1_node_nested_63_deep_validates_upgrades_and_converts_and_one_level_more_is_refused_by_every_reader()
    {
        var path = Write("deep63.json", V1NestedTo(CaptureLimits.MaxDepth - 1));
        DocumentCaptureValidator.ValidateFile(path).Should().BeEmpty();
        DocumentCaptureFile.SaveFile(path, PathFor("deep63.v2.json"));
        DocumentCaptureFile.SaveFile(path, PathFor("deep63.indented.json"), CaptureLayout.Indented);
        // Version 2 has the same node one level deeper, as a row of a table: at the limit, and read back.
        var written = File.ReadAllText(PathFor("deep63.v2.json"));
        DocumentCaptureValidator.ValidateFile(PathFor("deep63.v2.json")).Should().BeEmpty();
        FluentActions.Invoking(() => JsonDocument.Parse(written, new JsonDocumentOptions { MaxDepth = CaptureLimits.MaxDepth - 1 }).Dispose())
            .Should().Throw<JsonException>("the row is one level deeper than the node was");
        DocumentCaptureFile.Read(PathFor("deep63.indented.json")).Nodes.Should().HaveCount(2);

        // Validation took it before, and upgrade and convert then refused it as text no reader would take back, at byte 0.
        var tooDeep = Write("deep64.json", V1NestedTo(CaptureLimits.MaxDepth));
        EveryReaderRefuses(tooDeep, $"The document nests objects and arrays deeper than {CaptureLimits.MaxDepth - 1} levels in an entry of nodes at byte *, the most a reader takes there, because version 2 writes a node one level deeper, in a table (docs/FORMAT.md, \"Limits\").");
        FluentActions.Invoking(() => DocumentCaptureFile.Read(tooDeep)).Should().Throw<JsonException>().Which.Message.Should().NotContain("at byte 0,");
    }

    [Fact]
    public void The_one_level_less_is_for_entries_of_nodes_only()
    {
        // A top-level member and a shape keep the whole limit, as a row of a table does.
        var array = new string('[', CaptureLimits.MaxDepth - 1) + new string(']', CaptureLimits.MaxDepth - 1);
        Drain(CaptureLimits.Checked(new MemoryStream(Encoding.UTF8.GetBytes("{\"warnings\":" + array + "}"))));
        Drain(CaptureLimits.Checked(new MemoryStream(Encoding.UTF8.GetBytes("{\"geometry\":{\"a\":" + new string('[', CaptureLimits.MaxDepth - 2) + new string(']', CaptureLimits.MaxDepth - 2) + "}}"))));
        var node = () => Drain(CaptureLimits.Checked(new MemoryStream(Encoding.UTF8.GetBytes("{\"nodes\":{\"a\":" + new string('[', CaptureLimits.MaxDepth - 2) + new string(']', CaptureLimits.MaxDepth - 2) + "}}"))));
        node.Should().Throw<JsonException>().WithMessage("* in an entry of nodes at byte *");
        // The limit is the whole one again after the entry.
        Drain(CaptureLimits.Checked(new MemoryStream(Encoding.UTF8.GetBytes("{\"nodes\":{\"a\":1},\"warnings\":" + array + "}"))));
    }

    /// <summary>The member <c>Width</c> of the sample wall as lists in lists, <paramref name="lists"/> of them.</summary>
    private static DocumentCapture ModelNestedIn(int lists)
    {
        var capture = SampleCapture.Populated();
        var value = new ValueNode { Kind = ValueKinds.List, Items = [] };
        for (var i = 1; i < lists; i++) value = new ValueNode { Kind = ValueKinds.List, Items = [value] };
        capture.Nodes[SampleCapture.WallId].Members["Width"] = value;
        return capture;
    }

    [Fact]
    public void A_model_nested_too_deep_is_not_written_and_is_refused_in_sRvt_words()
    {
        // About 70 levels: System.Text.Json refused it as "a possible object cycle", in its own words and limit.
        var capture = ModelNestedIn(35);
        var path = PathFor("deep.project.json");
        const string Words = "The capture is not written, because no reader would take the text back: a value in it nests objects and arrays deeper than 64 levels, the most a reader takes, or holds itself (docs/FORMAT.md, \"Limits\").";

        FluentActions.Invoking(() => DocumentCaptureFile.Save(capture, path)).Should().Throw<JsonException>().WithMessage(Words);
        FluentActions.Invoking(() =>
        {
            using var spooled = SpooledCapture.Of(capture, NodeSpool.OnDisk(_root));
            spooled.Save(path);
        }).Should().Throw<JsonException>().WithMessage(Words);
        File.Exists(path).Should().BeFalse();
    }

    [Fact]
    public void A_model_one_level_too_deep_is_refused_at_its_byte_and_not_at_byte_0()
    {
        // The refusal of the text written: the writer, disposed after it, flushed what it held into the refused check.
        var capture = ModelNestedIn(30);
        var path = PathFor("deep.project.json");

        var save = () => DocumentCaptureFile.Save(capture, path);
        save.Should().Throw<JsonException>()
            .WithMessage($"The capture is not written, because no reader would take the text back: The document nests objects and arrays deeper than {CaptureLimits.MaxDepth} levels at byte *")
            .Which.Message.Should().NotContain("at byte 0,");
        File.Exists(path).Should().BeFalse();

        // A level less is written and read back.
        DocumentCaptureFile.Save(ModelNestedIn(29), path);
        DocumentCaptureFile.Read(path).Nodes[SampleCapture.WallId].Members["Width"].Items.Should().ContainSingle();
    }

    // ---- 11. the read ahead tells the reader of every failure ----

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    public async Task A_stream_that_fails_reaches_the_reader_as_its_failure_and_never_as_a_wait(int failingRead)
    {
        var stream = new Failing(new Generated("{\"a\":\"", (byte)'x', 1 << 20, "\"}"), failingRead);
        var read = Task.Run(() => Drain(CaptureLimits.Checked(stream)));

        (await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(30)))).Should().BeSameAs(read, "a failure ends the read");
        read.Exception!.InnerException.Should().BeOfType<IOException>().Which.Message.Should().Be("The disk is gone.");
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(1 << 17)]
    public async Task A_stream_that_gives_an_impossible_count_is_refused_and_never_waited_for(int count)
    {
        var read = Task.Run(() => Drain(CaptureLimits.Checked(new Lying(count))));

        (await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(30)))).Should().BeSameAs(read, "a failure ends the read");
        read.Exception!.InnerException.Should().BeOfType<IOException>()
            .Which.Message.Should().Be($"The stream gave {count} bytes for a read of 65536, which no stream may.");
    }

    [Fact]
    public void A_node_refused_by_its_check_leaves_the_next_node_read_as_it_is()
    {
        // The check of a node's text is kept for the next: a refusal half way through must not carry over.
        var declarations = CaptureDeclarations.Parse("{}");
        var refused = () => declarations.ReadNode("a", "{\"name\":\"x\",\"name\":\"y\"}");
        refused.Should().Throw<JsonException>().WithMessage("The document gives the name 'name' twice in one object*");
        FluentActions.Invoking(() => declarations.ReadNode("a", new string('[', 40))).Should().Throw<JsonException>();
        declarations.ReadNode("b", "{\"name\":\"y\",\"members\":{}}").Name.Should().Be("y");
    }

    // ---- helpers ----

    /// <summary>The bytes of another stream, until the read numbered <paramref name="failingRead"/>, which throws.</summary>
    private sealed class Failing(Stream inner, int failingRead) : Stream
    {
        private int _reads;

        public override int Read(byte[] buffer, int offset, int count)
        {
            if (++_reads == failingRead) throw new IOException("The disk is gone.");
            return inner.Read(buffer, offset, count);
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>A stream that says it read <paramref name="count"/> bytes, which no stream may.</summary>
    private sealed class Lying(int count) : Stream
    {
        public override int Read(byte[] buffer, int offset, int length) => count;

        public override void Write(byte[] buffer, int offset, int length) => throw new NotSupportedException();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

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
    internal sealed class Generated(string prefix, byte fill, long length, string suffix) : Stream
    {
        private readonly byte[] _prefix = Encoding.UTF8.GetBytes(prefix);
        private readonly byte[] _suffix = Encoding.UTF8.GetBytes(suffix);
        private long _at;

        public override int Read(byte[] buffer, int offset, int count)
        {
            var total = _prefix.Length + length + _suffix.Length;
            var n = 0;
            while (n < count && _at < total)
            {
                var at = _at;
                buffer[offset + n++] = at < _prefix.Length ? _prefix[at]
                    : at < _prefix.Length + length ? fill
                    : _suffix[at - _prefix.Length - length];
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
