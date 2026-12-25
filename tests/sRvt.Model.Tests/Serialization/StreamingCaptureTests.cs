using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Reflection;
using System.Text;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// Issue 20: a capture written from a <see cref="NodeSpool"/> on disk, validated from its file and laid out from a
/// file must give the same bytes and the same problems as the whole-graph path, which defines them.
/// </summary>
public class StreamingCaptureTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"));

    public StreamingCaptureTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort, as in CanonicalJsonFileTests.
        }

        GC.SuppressFinalize(this);
    }

    private string PathFor(string name) => Path.Combine(_root, name);

    // ---- captures ----

    public static TheoryData<string> Captures()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.GetFiles(Path.Combine("TestData", "ProjectCapture"), "*.json", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            data.Add(path);
        }

        data.Add("sample");
        foreach (var key in SampleCapture.Mutations.Keys.OrderBy(k => k, StringComparer.Ordinal))
            data.Add("mutation:" + key);
        return data;
    }

    private static DocumentCapture Capture(string name)
    {
        if (name == "sample") return SampleCapture.Populated();
        if (name.StartsWith("mutation:", StringComparison.Ordinal))
        {
            var capture = SampleCapture.Populated();
            SampleCapture.Mutations[name.Substring("mutation:".Length)](capture);
            return capture;
        }

        return DocumentCaptureFile.Parse(CanonicalJson.ReadText(name));
    }

    private static byte[] Whole(DocumentCapture capture, bool indented)
    {
        using var stream = new MemoryStream();
        CanonicalJson.Write(capture, stream, indented);
        return stream.ToArray();
    }

    private static readonly MethodInfo EncodeExpanded = typeof(DocumentCaptureFile).Assembly.GetType("sRvt.Serialization.CaptureCodec", throwOnError: true)!
        .GetMethod("EncodeExpanded", BindingFlags.NonPublic | BindingFlags.Static)!;

    /// <summary>
    /// What the writers must give: the codec's encoding of the whole capture's canonical text, whatever its kind. Null
    /// when it has none.
    /// </summary>
    private static byte[]? Encoded(DocumentCapture capture, CaptureLayout layout)
    {
        try
        {
            using var document = System.Text.Json.JsonDocument.Parse(CanonicalJson.Serialize(capture));
            using var output = new MemoryStream();
            EncodeExpanded.Invoke(null, [document.RootElement, output, layout]);
            return output.ToArray();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static readonly MethodInfo EncodeText = typeof(DocumentCaptureFile).Assembly.GetType("sRvt.Serialization.CaptureCodec", throwOnError: true)!
        .GetMethod("Encode", BindingFlags.Public | BindingFlags.Static, null, [typeof(string), typeof(CaptureLayout)], null)!;

    /// <summary>What the writers of a text must give: the codec's encoding of the text as one tree. Null when it has none.</summary>
    private static byte[]? EncodedText(string json, CaptureLayout layout)
    {
        try
        {
            return Encoding.UTF8.GetBytes((string)EncodeText.Invoke(null, [json, layout])!);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is System.Text.Json.JsonException)
        {
            return null;
        }
    }

    private static readonly CaptureLayout[] Layouts = [CaptureLayout.Lines, CaptureLayout.Indented];

    /// <summary>
    /// The nodes into a spool on disk, every other one with its geometry set after it was added, as the project
    /// capture does when the geometry pass finds a node's shapes. The shapes stay in the envelope, or go to the spool in
    /// reverse key order, each after another one that it replaces.
    /// </summary>
    private SpooledCapture Spool(DocumentCapture capture, bool shapes = false)
    {
        var spool = NodeSpool.OnDisk(_root);
        var late = new List<KeyValuePair<string, NodeGeometry>>();
        var i = 0;
        foreach (var pair in capture.Nodes)
        {
            if (pair.Value?.Geometry is { } geometry && i++ % 2 == 0)
            {
                pair.Value.Geometry = null;
                spool.Add(pair.Key, pair.Value);
                pair.Value.Geometry = geometry;
                late.Add(new KeyValuePair<string, NodeGeometry>(pair.Key, geometry));
            }
            else
            {
                spool.Add(pair.Key, pair.Value!);
            }
        }

        foreach (var pair in late)
            spool.TrySetGeometry(pair.Key, pair.Value).Should().BeTrue();

        var envelope = SpooledCapture.Of(capture).Envelope;
        if (shapes && capture.Geometry is not null)
        {
            envelope.Geometry = new Dictionary<string, GeometryBlob>();
            foreach (var pair in capture.Geometry.OrderByDescending(p => p.Key, StringComparer.Ordinal))
            {
                spool.PrepareShapes([new(pair.Key, new GeometryBlob { Summary = new GeometrySummary { Volume = 12345 } })])();
                spool.PrepareShapes([pair])();
            }
        }

        return new SpooledCapture(envelope, spool);
    }

    private static void SameBytes(byte[] expected, byte[] actual)
    {
        if (!actual.AsSpan().SequenceEqual(expected))
            Encoding.UTF8.GetString(actual).Should().Be(Encoding.UTF8.GetString(expected));
    }

    // ---- writing ----

    [Theory]
    [MemberData(nameof(Captures))]
    public void A_spool_on_disk_writes_the_bytes_of_the_whole_capture(string name) => WritesTheBytesOfTheWhole(name, shapes: false);

    [Theory]
    [MemberData(nameof(Captures))]
    public void A_spool_on_disk_with_the_shapes_too_writes_the_bytes_of_the_whole_capture(string name) => WritesTheBytesOfTheWhole(name, shapes: true);

    private void WritesTheBytesOfTheWhole(string name, bool shapes)
    {
        var capture = Capture(name);
        // A spool takes nodes, not nulls, and writes only the current version, as Save does.
        if (capture.Nodes.Values.Any(n => n is null) || capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent) return;

        using var spooled = Spool(capture, shapes);
        spooled.Nodes.IsOnDisk.Should().BeTrue();
        spooled.Nodes.ShapeCount.Should().Be(shapes ? capture.Geometry?.Count ?? 0 : 0);
        spooled.ShapeCount.Should().Be(capture.Geometry?.Count ?? 0);

        foreach (var layout in Layouts)
        {
            using var stream = new MemoryStream();
            using var whole = new MemoryStream();
            if (Encoded(capture, layout) is not { } expected)
            {
                // A JSON null where a value belongs has no version 2 encoding, whichever way it is written.
                FluentActions.Invoking(() => spooled.Write(stream, layout)).Should().Throw<System.Text.Json.JsonException>();
                FluentActions.Invoking(() => DocumentCaptureFile.Write(capture, whole, layout)).Should().Throw<System.Text.Json.JsonException>();
                continue;
            }

            spooled.Write(stream, layout);
            SameBytes(expected, stream.ToArray());
            DocumentCaptureFile.Write(capture, whole, layout);
            SameBytes(expected, whole.ToArray());
        }

        SameBytes(Whole(capture, false), Whole(spooled.ToCapture(), false));
    }

    [Theory]
    [MemberData(nameof(Captures))]
    public void A_spool_saves_the_file_that_Save_writes_plain_and_zipped(string name)
    {
        var capture = Capture(name);
        if (capture.Nodes.Values.Any(n => n is null) || capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent) return;

        using var spooled = Spool(capture);
        using var shapesToo = Spool(capture, shapes: true);
        if (Encoded(capture, CaptureLayout.Lines) is null) return;
        foreach (var extension in new[] { ".json", ".json.gz", ".zip" })
        {
            DocumentCaptureFile.Save(capture, PathFor("whole" + extension));
            foreach (var each in new[] { spooled, shapesToo })
            {
                each.Save(PathFor("spooled" + extension));
                SameBytes(Bytes(PathFor("whole" + extension)), Bytes(PathFor("spooled" + extension)));
            }
        }
    }

    [Fact]
    public void A_spool_in_memory_holds_the_nodes_themselves()
    {
        var capture = SampleCapture.Populated();
        using var spooled = SpooledCapture.Of(capture);

        spooled.Nodes.IsOnDisk.Should().BeFalse();
        spooled.ToCapture().Nodes[SampleCapture.WallId].Should().BeSameAs(capture.Nodes[SampleCapture.WallId]);
        capture.Nodes.Should().NotBeEmpty("Of does not change the capture it is given");
    }

    [Fact]
    public void A_node_key_twice_is_refused_on_disk_as_in_memory()
    {
        using var disk = NodeSpool.OnDisk(_root);
        using var memory = NodeSpool.InMemory();
        disk.Add("a", new Node());
        memory.Add("a", new Node());

        FluentActions.Invoking(() => disk.Add("a", new Node())).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => memory.Add("a", new Node())).Should().Throw<ArgumentException>();
        disk.TrySetGeometry("b", new NodeGeometry()).Should().BeFalse();
    }

    [Fact]
    public void A_spool_leaves_no_file_once_disposed()
    {
        var spool = NodeSpool.OnDisk(_root);
        spool.Add("a", new Node { Class = "Autodesk.Revit.DB.Wall" });
        Directory.GetFiles(_root).Should().ContainSingle();

        spool.Dispose();
        Directory.GetFiles(_root).Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Captures))]
    public void A_spool_in_memory_writes_the_bytes_of_one_on_disk(string name)
    {
        var capture = Capture(name);
        if (capture.Nodes.Values.Any(n => n is null) || capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent) return;

        using var disk = SpooledCapture.Of(capture, NodeSpool.OnDisk(_root));
        using var memory = SpooledCapture.Of(capture);
        foreach (var layout in Layouts)
        {
            if (Encoded(capture, layout) is not { } expected) continue;

            using var fromDisk = new MemoryStream();
            using var fromMemory = new MemoryStream();
            disk.Write(fromDisk, layout);
            memory.Write(fromMemory, layout);
            SameBytes(expected, fromDisk.ToArray());
            SameBytes(expected, fromMemory.ToArray());
        }
    }

    /// <summary>Notes the temporary files made between its own start and the first bytes, and then fails if told to.</summary>
    private sealed class WatchingStream(string folder, bool fail) : MemoryStream
    {
        private readonly string[] _before = Directory.GetFiles(folder, "sRvt-*.spool");

        public string[]? Files { get; private set; }

        public override void Write(byte[] buffer, int offset, int count)
        {
            Files ??= Directory.GetFiles(folder, "sRvt-*.spool").Except(_before).ToArray();
            if (fail) throw new IOException("The disk is full.");
            base.Write(buffer, offset, count);
        }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Writing_a_spool_on_disk_leaves_only_its_file(bool fail, bool shapes)
    {
        using var spooled = Spool(SampleCapture.Populated(), shapes);
        var nodes = Directory.GetFiles(_root).Should().ContainSingle().Subject;

        using var stream = new WatchingStream(_root, fail);
        var write = FluentActions.Invoking(() => spooled.Write(stream, CaptureLayout.Lines));
        if (fail) write.Should().Throw<IOException>();
        else write.Should().NotThrow();

        if (shapes) stream.Files.Should().BeEmpty("the shapes are in the file of the nodes and need no copy");
        else stream.Files.Should().ContainSingle("the shapes of the envelope wait in the folder that was chosen for the nodes");
        Directory.GetFiles(_root).Should().Equal(nodes);
        spooled.Dispose();
        Directory.GetFiles(_root).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Writing_a_capture_in_memory_leaves_no_temporary_file(bool fail)
    {
        using var stream = new WatchingStream(Path.GetTempPath(), fail);
        var write = FluentActions.Invoking(() => DocumentCaptureFile.Write(SampleCapture.Populated(), stream, CaptureLayout.Lines));
        if (fail) write.Should().Throw<IOException>();
        else write.Should().NotThrow();

        // Tests beside this one make files of their own there, which go away as they end.
        stream.Files.Should().HaveCountGreaterThanOrEqualTo(2);
        System.Threading.SpinWait.SpinUntil(() => !stream.Files!.Any(File.Exists), TimeSpan.FromSeconds(20)).Should().BeTrue();
    }

    [Fact]
    public void A_value_that_cannot_be_converted_leaves_no_temporary_file()
    {
        using var spooled = Spool(SampleCapture.Populated());
        var nodes = Directory.GetFiles(_root).Should().ContainSingle().Subject;

        // The last shape in key order nests deeper than a reader takes, so those before it are in the file by then.
        spooled.Envelope.Geometry![new string('z', 64)] = TooDeep();

        FluentActions.Invoking(() => spooled.Write(new MemoryStream(), CaptureLayout.Lines)).Should().Throw<System.Text.Json.JsonException>();
        Directory.GetFiles(_root).Should().Equal(nodes);
    }

    private static GeometryBlob TooDeep()
    {
        var deep = ValueNode.FromDouble(1);
        for (var i = 0; i < 70; i++) deep = ValueNode.FromList([deep], ordered: true);
        return new GeometryBlob
        {
            Primitives = [new PrimitiveDef { Type = "Autodesk.Revit.DB.Line", Members = new Dictionary<string, ValueNode> { ["deep"] = deep } }]
        };
    }

    // ---- shapes in the spool ----

    private static GeometryBlob Shape(double volume) => new() { Summary = new GeometrySummary { Volume = volume } };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shapes_are_in_the_spool_from_the_second_step_and_a_later_one_replaces_an_earlier(bool disk)
    {
        using var spool = disk ? NodeSpool.OnDisk(_root) : NodeSpool.InMemory();
        spool.Add("a", new Node { Class = "Autodesk.Revit.DB.Wall" });

        var keep = spool.PrepareShapes([new("s", Shape(1)), new("t", Shape(2))]);
        spool.ShapeCount.Should().Be(0);
        spool.Shape("s").Should().BeNull();

        keep();
        spool.PrepareShapes([new("s", Shape(3))])();

        spool.ShapeCount.Should().Be(2);
        spool.ShapeKeys.Should().BeEquivalentTo("s", "t");
        spool.ContainsShape("t").Should().BeTrue();
        spool.ContainsShape("a").Should().BeFalse("a node is not a shape");
        spool.Shape("s")!.Summary!.Volume.Should().Be(3);
        spool.Shape("t")!.Summary!.Volume.Should().Be(2);
        ReferenceEquals(spool.Shape("t"), spool.Shape("t")).Should().Be(!disk, "one on disk is not held");
        Directory.GetFiles(_root).Should().HaveCount(disk ? 1 : 0, "nodes and shapes share one file");
        spool.Node("a")!.Class.Should().Be("Autodesk.Revit.DB.Wall");
    }

    [Fact]
    public void Of_puts_the_shapes_on_disk_with_the_nodes_and_leaves_them_in_the_envelope_in_memory()
    {
        var capture = SampleCapture.Populated();
        using var disk = SpooledCapture.Of(capture, NodeSpool.OnDisk(_root));
        using var memory = SpooledCapture.Of(capture);

        disk.Envelope.Geometry.Should().BeEmpty();
        disk.Nodes.ShapeCount.Should().Be(capture.Geometry.Count).And.BePositive();
        memory.Envelope.Geometry.Should().BeSameAs(capture.Geometry);
        memory.Nodes.ShapeCount.Should().Be(0);
        foreach (var spooled in new[] { disk, memory })
        {
            spooled.ShapeCount.Should().Be(capture.Geometry.Count);
            CanonicalJson.Serialize(spooled.Shape(SampleCapture.GeometryHash)).Should().Be(CanonicalJson.Serialize(capture.Geometry[SampleCapture.GeometryHash]));
            spooled.Shape("nope").Should().BeNull();
            spooled.ToCapture().Geometry.Keys.Should().BeEquivalentTo(capture.Geometry.Keys);
        }
    }

    [Fact]
    public void Shapes_put_into_a_spool_in_memory_are_written()
    {
        var capture = SampleCapture.Populated();
        var envelope = SpooledCapture.Of(capture).Envelope;
        envelope.Geometry = new Dictionary<string, GeometryBlob>();
        using var spooled = new SpooledCapture(envelope, NodeSpool.InMemory(capture.Nodes, capture.Geometry));

        using var stream = new MemoryStream();
        spooled.Write(stream, CaptureLayout.Lines);

        SameBytes(Encoded(capture, CaptureLayout.Lines)!, stream.ToArray());
        spooled.ToCapture().Geometry.Should().BeSameAs(capture.Geometry);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Shapes_in_two_places_are_refused(bool disk)
    {
        NodeSpool WithShape()
        {
            var spool = disk ? NodeSpool.OnDisk(_root) : NodeSpool.InMemory();
            spool.PrepareShapes([new("s", Shape(1))])();
            return spool;
        }

        using var first = WithShape();
        FluentActions.Invoking(() => new SpooledCapture(new DocumentCapture { Geometry = { ["t"] = Shape(1) } }, first)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => new SpooledCapture(new DocumentCapture { Geometry = null! }, first)).Should().Throw<ArgumentException>();

        // The envelope can change later. Then nothing is written rather than a part of the shapes.
        using var spooled = new SpooledCapture(new DocumentCapture(), WithShape());
        spooled.Envelope.Geometry["t"] = Shape(1);
        FluentActions.Invoking(() => spooled.Write(new MemoryStream(), CaptureLayout.Lines)).Should().Throw<InvalidOperationException>();
        FluentActions.Invoking(() => spooled.ToCapture()).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void A_shape_key_with_a_lone_surrogate_takes_the_whole_path_too()
    {
        var capture = SampleCapture.Populated();
        capture.Geometry["odd\uD800key"] = Shape(1);
        capture.Geometry["odd\uE000key"] = Shape(2);
        using var spooled = Spool(capture, shapes: true);

        foreach (var layout in Layouts)
        {
            using var stream = new MemoryStream();
            spooled.Write(stream, layout);
            SameBytes(Encoded(capture, layout)!, stream.ToArray());
        }
    }

    [Fact]
    public void A_shape_without_json_leaves_the_spool_as_it_was()
    {
        using var spool = NodeSpool.OnDisk(_root);
        spool.PrepareShapes([new("s", Shape(1))])();

        FluentActions.Invoking(() => spool.PrepareShapes([new("s", Shape(2)), new("t", TooDeep())])).Should().Throw<System.Text.Json.JsonException>();

        spool.ShapeKeys.Should().Equal("s");
        spool.Shape("s")!.Summary!.Volume.Should().Be(1);
    }

    [Fact]
    public void A_temporary_file_that_cannot_be_made_has_an_exception_of_its_own()
    {
        using var spool = NodeSpool.OnDisk(PathFor("no such folder"));

        FluentActions.Invoking(() => spool.Add("a", new Node())).Should().Throw<SpoolFileException>().WithInnerException<DirectoryNotFoundException>();
        FluentActions.Invoking(() => spool.PrepareShapes([new("s", Shape(1))])).Should().Throw<SpoolFileException>();
        spool.Count.Should().Be(0);
        spool.ShapeCount.Should().Be(0);
    }

    [Fact]
    public void A_spool_at_another_version_is_not_written()
    {
        var capture = SampleCapture.Populated();
        capture.SchemaVersion = 99;
        using var spooled = Spool(capture);

        FluentActions.Invoking(() => spooled.Write(new MemoryStream(), CaptureLayout.Lines)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void A_key_with_a_lone_surrogate_takes_the_whole_path_and_gives_its_bytes()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes["odd\uD800key"] = new Node { Class = "Autodesk.Revit.DB.Element" };
        using var spooled = Spool(capture);

        foreach (var layout in Layouts)
        {
            using var stream = new MemoryStream();
            spooled.Write(stream, layout);
            SameBytes(Encoded(capture, layout)!, stream.ToArray());
        }
    }

    // ---- layout from a file ----

    [Theory]
    [MemberData(nameof(Captures))]
    public void Laying_out_from_a_file_gives_what_laying_out_the_text_gives(string name)
    {
        var compact = Whole(Capture(name), indented: false);
        File.WriteAllBytes(PathFor("source.json"), compact);
        var text = CanonicalJson.ReadText(PathFor("source.json"));

        var expected = EncodedText(text, CaptureLayout.Lines);
        foreach (var extension in new[] { ".json", ".json.gz" })
        {
            if (expected is null)
            {
                FluentActions.Invoking(() => DocumentCaptureFile.SaveText(text, PathFor("text" + extension))).Should().Throw<System.Text.Json.JsonException>();
                FluentActions.Invoking(() => DocumentCaptureFile.SaveFile(PathFor("source.json"), PathFor("file" + extension))).Should().Throw<System.Text.Json.JsonException>();
                continue;
            }

            DocumentCaptureFile.SaveText(text, PathFor("text" + extension));
            DocumentCaptureFile.SaveFile(PathFor("source.json"), PathFor("file" + extension));
            SameBytes(Bytes(PathFor("text" + extension)), Bytes(PathFor("file" + extension)));
        }

        if (expected is not null) SameBytes(expected, Bytes(PathFor("file.json")));
    }

    // ---- validating a file ----

    [Theory]
    [MemberData(nameof(Captures))]
    public void Validating_a_file_finds_what_validating_its_text_finds(string name)
    {
        var path = PathFor("capture.json");
        File.WriteAllBytes(path, Whole(Capture(name), indented: true));

        AssertSameProblems(path);
    }

    public static TheoryData<string> Broken() => new(BrokenCases.Keys.OrderBy(k => k, StringComparer.Ordinal));

    /// <summary>Text edits of the indented sample, each a kind of problem, or a file the streaming reader must give up on.</summary>
    private static readonly Dictionary<string, Func<string, string>> BrokenCases = new()
    {
        ["dangling ref"] = t => t.Replace($"\"{SampleCapture.LevelId}\": {{", "\"a1b2c3d4-0000-4000-8000-000000000001-99999999\": {"),
        ["duplicate key in a node"] = t => t.Replace("\"class\": \"Autodesk.Revit.DB.Wall\",", "\"class\": \"Autodesk.Revit.DB.Wall\", \"Class\": \"x\","),
        ["duplicate key in a shape"] = t => t.Replace("\"solids\": [", "\"Meshes\": [], \"solids\": ["),
        ["duplicate key in the scope"] = t => t.Replace("\"geometry\": \"full\"", "\"geometry\": \"full\", \"Geometry\": \"full\""),
        ["keys that differ by case"] = t => t.Replace($"\"{SampleCapture.WallId}\": {{", $"\"{SampleCapture.WallId.ToUpperInvariant()}\": {{\"class\": \"x\"}}, \"{SampleCapture.WallId}\": {{"),
        ["a missing shape"] = t => t.Replace($"\"{SampleCapture.GeometryHash}\": {{", "\"0000000000000000000000000000000000000000000000000000000000000000\": {"),
        ["a null node"] = t => t.Replace($"\"{SampleCapture.LevelId}\": {{", "\"zz\": null, \"" + SampleCapture.LevelId + "\": {"),
        ["a stub with members"] = t => t.Replace("\"class\": \"Autodesk.Revit.DB.Wall\",", "\"class\": \"Autodesk.Revit.DB.Wall\", \"stub\": true,"),
        ["kind elsewhere"] = t => t.Replace("\"kind\": \"project\"", "\"kind\": \"family\""),
        ["a local time"] = t => t.Replace("Z\",", "+02:00\","),
        ["names in another case"] = t => t.Replace("\"nodes\": {", "\"Nodes\": {"),
        ["a top-level name twice"] = t => t.Replace("\"kind\": \"project\",", "\"kind\": \"project\", \"kind\": \"project\","),
        ["a node key twice"] = t => t.Replace($"\"{SampleCapture.WallId}\": {{", $"\"{SampleCapture.WallId}\": {{}}, \"{SampleCapture.WallId}\": {{"),
        ["unknown top-level name"] = t => t.Replace("\"kind\": \"project\",", "\"kind\": \"project\", \"extra\": 1,"),
        ["nodes null"] = t => t.Replace("\"nodes\": {", "\"nodes\": null, \"x\": {"),
        ["a byte-order mark"] = t => "\uFEFF" + t,
    };

    [Theory]
    [MemberData(nameof(Broken))]
    public void Validating_a_broken_file_finds_what_validating_its_text_finds(string name)
    {
        var capture = SampleCapture.Populated();
        capture.Scope = new CaptureScope { Geometry = GeometryLevels.Full };
        var text = Encoding.UTF8.GetString(Whole(capture, indented: true));
        var broken = BrokenCases[name](text);
        broken.Should().NotBe(text, "the edit must find what it changes");

        var path = PathFor("broken.json");
        File.WriteAllText(path, broken, new UTF8Encoding(false));
        AssertSameProblems(path);
    }

    [Theory]
    [MemberData(nameof(Captures))]
    public void A_file_this_library_writes_is_validated_an_entry_at_a_time(string name)
    {
        var capture = Capture(name);
        if (capture.Kind != DocumentKinds.Project || capture.SchemaVersion != SchemaVersions.DocumentCaptureCurrent) return;

        var path = PathFor("capture.json.gz");
        CanonicalJson.WriteFile(capture, path, indented: false);
        TryStreaming(path).Should().BeTrue("a file as this library writes it should not need reading whole");
    }

    [Fact]
    public void A_dangling_ref_is_found_an_entry_at_a_time()
    {
        var path = PathFor("dangling.json");
        File.WriteAllText(path, BrokenCases["dangling ref"](Encoding.UTF8.GetString(Whole(SampleCapture.Populated(), indented: true))));

        TryStreaming(path).Should().BeTrue();
        DocumentCaptureValidator.ValidateFile(path).Should().NotBeEmpty();
    }

    /// <summary>Only a fault of the file goes back to reading the whole text; running out of memory does not.</summary>
    [Fact]
    public void Running_out_of_memory_is_not_answered_by_reading_the_whole_text()
    {
        FluentActions.Invoking(() => TryStreaming(() => throw new OutOfMemoryException()))
            .Should().Throw<TargetInvocationException>().WithInnerException<OutOfMemoryException>();
        TryStreaming(() => throw new IOException()).Should().BeFalse("a file that cannot be read is the fallback's to report");
        // Text that is not JSON is refused by the checks of the text, which the whole text meets in the same words.
        FluentActions.Invoking(() => TryStreaming(() => new MemoryStream(Encoding.UTF8.GetBytes("{ not json"))))
            .Should().Throw<TargetInvocationException>().WithInnerException<System.Text.Json.JsonException>().WithMessage("The document is not JSON*");
    }

    private static void AssertSameProblems(string path)
    {
        List<string>? expected = null;
        Type? expectedError = null;
        try
        {
            expected = DocumentCaptureValidator.ValidateText(CanonicalJson.ReadText(path));
        }
        catch (Exception ex)
        {
            expectedError = ex.GetType();
        }

        if (expectedError is not null)
        {
            FluentActions.Invoking(() => DocumentCaptureValidator.ValidateFile(path)).Should().Throw<Exception>()
                .Which.GetType().Should().Be(expectedError);
            return;
        }

        DocumentCaptureValidator.ValidateFile(path).Should().Equal(expected);
    }

    private static bool TryStreaming(string path) => TryStreaming(() => CanonicalJson.OpenRead(path));

    private static bool TryStreaming(Func<Stream> open)
    {
        var type = typeof(DocumentCaptureValidator).Assembly.GetType("sRvt.CaptureFileValidation", throwOnError: true)!;
        var method = type.GetMethod("TryValidate", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic)!;
        return (bool)method.Invoke(null, new object?[] { open, null })!;
    }

    private static byte[] Bytes(string path)
    {
        if (!path.EndsWith(".gz", StringComparison.Ordinal)) return File.ReadAllBytes(path);
        using var gzip = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var bytes = new MemoryStream();
        gzip.CopyTo(bytes);
        return bytes.ToArray();
    }
}
