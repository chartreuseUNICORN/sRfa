using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>A capture as a package: a ZIP with a part for each class (docs/FORMAT.md, "Packages").</summary>
public sealed class CapturePackageTests : IDisposable
{
    private readonly string _root = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private string PathFor(string name) => Path.Combine(_root, name);

    private string Plain => PathFor("a.project.json");

    private string Package => PathFor("a.project.zip");

    public static TheoryData<string> Fixtures()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture");
        var data = new TheoryData<string>();
        foreach (var file in Directory.GetFiles(folder, "*.json", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal))
            data.Add(Path.GetRelativePath(folder, file));
        return data;
    }

    private static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "TestData", "ProjectCapture", name);

    private static Node Named(string type, string name, double width = 1.5) =>
        new() { Class = type, Name = name, Members = { ["Width"] = ValueNode.FromDouble(width) } };

    /// <summary>Classes with awkward names, a node without a class, and keys that need escapes.</summary>
    private static DocumentCapture Awkward()
    {
        var capture = SampleCapture.Populated();
        capture.Nodes["loose"] = new Node { Name = "no class", Members = { ["Of"] = ValueNode.FromString("a\nb") } };
        capture.Nodes["loose \"2\"\\"] = new Node { Name = "none either" };
        capture.Nodes["c1"] = Named("Company.Wall", "one");
        capture.Nodes["c2"] = Named("company.wall", "two");
        capture.Nodes["c3"] = Named("../../Evil/\"é\"\\", "three");
        capture.Nodes["c4"] = Named(new string('L', 500), "four");
        capture.Nodes["\"geometry\":{}"] = Named("geometry", "{");
        capture.Nodes["é\t"] = Named("nodes", "}");
        return capture;
    }

    private static Dictionary<string, string> Unzipped(string path)
    {
        using var zip = ZipFile.OpenRead(path);
        return zip.Entries.ToDictionary(e => e.FullName, e =>
        {
            using var reader = new StreamReader(e.Open());
            return reader.ReadToEnd();
        });
    }

    /// <summary>The same package with the text of one entry changed, or the entry left out for null.</summary>
    private static void Rewrite(string path, string entry, Func<string, string?> change)
    {
        var parts = Unzipped(path);
        parts.Should().ContainKey(entry);
        File.Delete(path);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var part in parts)
        {
            if ((part.Key == entry ? change(part.Value) : part.Value) is not { } text) continue;
            using var stream = zip.CreateEntry(part.Key).Open();
            stream.Write(Encoding.UTF8.GetBytes(text));
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void The_text_of_a_package_is_the_plain_file(string fixture)
    {
        DocumentCaptureFile.SaveFile(Fixture(fixture), Plain);
        DocumentCaptureFile.SaveFile(Fixture(fixture), Package);

        CanonicalJson.ReadText(Package).Should().Be(File.ReadAllText(Plain));
        DocumentCaptureValidator.ValidateFile(Package).Should().Equal(DocumentCaptureValidator.ValidateFile(Plain));
        CanonicalJson.Serialize(DocumentCaptureFile.Read(Package)).Should().Be(CanonicalJson.Serialize(DocumentCaptureFile.Read(Plain)));
    }

    [Fact]
    public void Every_writer_writes_the_same_package()
    {
        var capture = Awkward();
        DocumentCaptureFile.Save(capture, Plain);
        var text = File.ReadAllText(Plain);
        DocumentCaptureFile.Save(capture, Package);
        CanonicalJson.ReadText(Package).Should().Be(text);
        var bytes = File.ReadAllBytes(Package);

        var writers = new Dictionary<string, Action<string>>
        {
            ["SaveText"] = path => DocumentCaptureFile.SaveText(text, path),
            ["SaveFile"] = path => DocumentCaptureFile.SaveFile(Plain, path),
            ["CopyFile"] = path => DocumentCaptureFile.CopyFile(Plain, path),
            ["CopyFile of a package"] = path => DocumentCaptureFile.CopyFile(Package, path),
            ["Spooled in memory"] = path => { using var spooled = SpooledCapture.Of(capture); spooled.Save(path); },
            ["Spooled on disk"] = path => { using var spooled = SpooledCapture.Of(capture, NodeSpool.OnDisk(_root)); spooled.Save(path); }
        };
        foreach (var (name, write) in writers)
        {
            write(PathFor("other.zip"));
            File.ReadAllBytes(PathFor("other.zip")).Should().Equal(bytes, name);
        }

        DocumentCaptureFile.CopyFile(Package, PathFor("back.json"));
        File.ReadAllText(PathFor("back.json")).Should().Be(text);
    }

    [Fact]
    public void A_part_is_json_of_its_own_and_a_class_has_one()
    {
        var capture = Awkward();
        DocumentCaptureFile.Save(capture, Package);
        var parts = Unzipped(Package);
        using var package = CapturePackage.Open(Package);

        package.Parts.Select(p => p.Path).Append("manifest.json").Should().BeEquivalentTo(parts.Keys);
        parts.Keys.Should().OnlyHaveUniqueItems().And.OnlyContain(p => p.Length < 140 && p.All(c => c < 128) && !p.Contains("..json"));
        parts.Keys.Select(p => p.ToUpperInvariant()).Should().OnlyHaveUniqueItems("Windows does not tell case apart");
        parts.Keys.Where(p => p.StartsWith("tables/", StringComparison.Ordinal)).Should().OnlyContain(p => p.IndexOf('/', 7) < 0);

        var tables = package.Parts.Where(p => p.Kind == CapturePartKind.Table).ToDictionary(p => p.Class!);
        tables.Keys.Should().BeEquivalentTo(capture.Nodes.Values.Select(n => n.Class).Where(c => c is not null).Distinct());
        foreach (var part in package.Parts.Where(p => p.Count > 0))
        {
            var rows = JsonNode.Parse(parts[part.Path])!.AsObject();
            rows.Count.Should().Be(part.Count);
            if (part.Kind == CapturePartKind.Table)
                rows.Select(r => r.Key).Should().BeEquivalentTo(capture.Nodes.Where(n => n.Value.Class == part.Class).Select(n => n.Key));
            using var stream = package.OpenPart(part);
            new StreamReader(stream).ReadToEnd().Should().Be(parts[part.Path]);
        }

        foreach (var (key, found) in package.ReadObjects())
        {
            var bytes = Encoding.UTF8.GetBytes(parts[found.Part.Path]);
            var row = JsonNode.Parse(parts[found.Part.Path])![key]!;
            JsonNode.DeepEquals(JsonNode.Parse(bytes.AsSpan((int)found.Offset, found.Length)), row).Should().BeTrue(key);
        }
    }

    [Fact]
    public void A_source_reads_a_package_without_writing_it_again()
    {
        var capture = Awkward();
        DocumentCaptureFile.Save(capture, Plain);
        DocumentCaptureFile.Save(capture, Package);
        using var plain = CaptureFileSource.Open(Plain);
        using (var source = CaptureFileSource.Open(Package, _root))
        {
            source.Converted.Should().BeFalse();
            source.Keys().Should().BeEquivalentTo(capture.Nodes.Keys);
            foreach (var key in capture.Nodes.Keys)
            {
                CanonicalJson.Serialize(source.Node(key)).Should().Be(CanonicalJson.Serialize(plain.Node(key)), key);
                source.ContentHash(key).Should().Be(plain.ContentHash(key)).And.MatchRegex("^[0-9a-f]{32}$");
            }

            capture.Geometry.Should().NotBeEmpty();
            foreach (var hash in capture.Geometry.Keys)
                CanonicalJson.Serialize(source.Shape(hash)).Should().Be(CanonicalJson.Serialize(plain.Shape(hash)), hash);
            source.Node("nope").Should().BeNull();
            source.ContentHash("nope").Should().BeNull();
            source.Shape("").Should().BeNull();
            source.Shape("zzz").Should().BeNull();
            CanonicalJson.Serialize(source.Envelope).Should().Be(CanonicalJson.Serialize(plain.Envelope));
        }

        Directory.GetFiles(_root, "sRvt-*").Should().BeEmpty();
    }

    [Fact]
    public void Reading_a_node_opens_the_part_of_its_class_only()
    {
        DocumentCaptureFile.Save(Awkward(), Package);
        string other;
        using (var package = CapturePackage.Open(Package))
            other = package.Parts.Single(p => p.Class == "company.wall").Path;
        Rewrite(Package, other, text => text.Replace("two", "TWO"));

        using var source = CaptureFileSource.Open(Package, _root);
        source.Node("c1")!.Name.Should().Be("one");
        source.Invoking(s => s.Node("c2")).Should().Throw<IOException>().WithMessage("*truncated or corrupt*");
        FluentActions.Invoking(() => CanonicalJson.ReadText(Package)).Should().Throw<IOException>().WithMessage("*truncated or corrupt*");
    }

    [Fact]
    public void A_content_hash_depends_on_the_node_and_on_nothing_else()
    {
        var first = new DocumentCapture { Nodes = { ["a"] = Named("X", "a"), ["b"] = Named("X", "b") } };
        DocumentCaptureFile.Save(first, Plain);
        var rowBefore = File.ReadLines(Plain).Single(l => l.StartsWith("\"a\":", StringComparison.Ordinal));

        // Another node with text where a had a number: the member is now mixed, and a's row is written another way.
        first.Nodes["b"].Members["Width"] = ValueNode.FromString("wide");
        DocumentCaptureFile.Save(first, Package);
        CanonicalJson.ReadText(Package).Split('\n').Single(l => l.StartsWith("\"a\":", StringComparison.Ordinal)).Should().NotBe(rowBefore);

        using var before = CaptureFileSource.Open(Plain);
        using var after = CaptureFileSource.Open(Package);
        after.ContentHash("a").Should().Be(before.ContentHash("a"));
        after.ContentHash("b").Should().NotBe(before.ContentHash("b"));

        first.Nodes["a"].Class = "Y";
        DocumentCaptureFile.Save(first, PathFor("c.zip"));
        using var moved = CaptureFileSource.Open(PathFor("c.zip"));
        moved.ContentHash("a").Should().NotBe(before.ContentHash("a"), "the class is part of what a node says");
    }

    /// <summary>The documented recipe, by hand, so that the hash cannot change without a change of its prefix.</summary>
    [Fact]
    public void A_content_hash_is_what_the_format_says()
    {
        DocumentCaptureFile.Save(new DocumentCapture { Nodes = { ["a"] = Named("X", "a") } }, Package);
        const string expanded = "srvt-node-1\n{\"class\":\"X\",\"members\":{\"Width\":{\"asDouble\":1.5,\"kind\":\"double\"}},\"name\":\"a\",\"parameters\":[]}";
        var expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(expanded))).ToLowerInvariant()[..32];

        using var source = CaptureFileSource.Open(Package);
        source.ContentHash("a").Should().Be(expected);
    }

    [Fact]
    public void Shapes_are_in_parts_of_a_size_and_one_unpacks_no_other()
    {
        var capture = new DocumentCapture();
        for (var i = 0; i < 40; i++)
        {
            // Text that does not compress to nothing, about 300 KB a shape.
            var random = new Random(i);
            var mesh = new MeshDef();
            for (var v = 0; v < 5000; v++) mesh.Vertices.Add(new PointDef { X = random.NextDouble(), Y = random.NextDouble(), Z = random.NextDouble() });
            capture.Geometry[i.ToString("x64")] = new GeometryBlob { Meshes = [mesh] };
        }

        DocumentCaptureFile.Save(capture, Plain);
        DocumentCaptureFile.Save(capture, Package);

        CanonicalJson.ReadText(Package).Should().Be(File.ReadAllText(Plain));
        List<CapturePart> parts;
        using (var package = CapturePackage.Open(Package))
            parts = package.Parts.Where(p => p.Kind == CapturePartKind.Geometry).ToList();
        parts.Should().HaveCountGreaterThan(2);
        parts.Sum(p => p.Count).Should().Be(40);
        Rewrite(Package, parts[0].Path, text => text.Replace('1', '2'));
        using var source = CaptureFileSource.Open(Package);
        source.Shape(parts[1].First!).Should().NotBeNull();
        CanonicalJson.Serialize(source.Shape(39.ToString("x64"))).Should().Be(CanonicalJson.Serialize(capture.Geometry[39.ToString("x64")]));
        source.Invoking(s => s.Shape(parts[0].First!)).Should().Throw<IOException>();
    }

    [Fact]
    public void Validation_checks_the_index()
    {
        DocumentCaptureFile.Save(Awkward(), Package);
        DocumentCaptureValidator.ValidateFile(Package).Should().BeEmpty();
        string hash;
        using (var source = CaptureFileSource.Open(Package)) hash = source.ContentHash("c1")!;

        Rewrite(Package, "objects.json", text => text.Replace(hash, new string('0', 32)));
        RestateHash("objects.json");

        DocumentCaptureValidator.ValidateFile(Package).Should().ContainSingle().Which.Should().Contain("'c1'").And.Contain(hash);
    }

    [Fact]
    public void A_place_that_is_not_the_nodes_is_refused()
    {
        var capture = new DocumentCapture { Nodes = { ["a"] = Named("X", "a"), ["b"] = Named("X", "b") } };
        DocumentCaptureFile.Save(capture, Package);
        CaptureObject a, b;
        using (var package = CapturePackage.Open(Package))
        {
            var objects = package.ReadObjects();
            (a, b) = (objects["a"], objects["b"]);
        }

        Rewrite(Package, "objects.json", text => text.Replace($"\"{a.Hash}\",{a.Offset},", $"\"{a.Hash}\",{b.Offset},"));
        RestateHash("objects.json");

        using (var source = CaptureFileSource.Open(Package))
            source.Invoking(s => s.Node("a")).Should().Throw<JsonException>().WithMessage("*wrong place for 'a'*");
        DocumentCaptureValidator.ValidateFile(Package).Should().ContainSingle().Which.Should().Contain("place of 'a'");
    }

    private void RestateHash(string entry)
    {
        var bytes = Encoding.UTF8.GetBytes(Unzipped(Package)[entry]);
        Rewrite(Package, "manifest.json", text =>
        {
            var manifest = JsonNode.Parse(text)!;
            var part = manifest["parts"]!.AsArray().Single(p => (string?)p!["path"] == entry)!;
            part["sha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
            part["length"] = bytes.Length;
            manifest["partsSha256"] = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(manifest["parts"]!.ToJsonString()))).ToLowerInvariant();
            return manifest.ToJsonString();
        });
    }

    [Fact]
    public void What_is_not_a_package_is_refused_with_the_reason()
    {
        File.WriteAllText(PathFor("json.zip"), "{}");
        Refused("json.zip", "*named .zip but is not a ZIP*");

        using (var zip = ZipFile.Open(PathFor("other.zip"), ZipArchiveMode.Create)) zip.CreateEntry("readme.txt");
        Refused("other.zip", "*not a package of a capture*");

        DocumentCaptureFile.Save(Awkward(), Package);
        File.Copy(Package, PathFor("newer.zip"));
        Rewrite(PathFor("newer.zip"), "manifest.json", text => text.Replace("\"formatVersion\":1", "\"formatVersion\":2"));
        FluentActions.Invoking(() => DocumentCaptureFile.Read(PathFor("newer.zip"))).Should().Throw<NotSupportedException>().WithMessage("*version 2*version 1*");

        foreach (var entry in Unzipped(Package).Keys)
        {
            File.Copy(Package, PathFor("missing.zip"), overwrite: true);
            Rewrite(PathFor("missing.zip"), entry, _ => null);
            Refused("missing.zip", entry == "manifest.json" ? "*not a package*" : "*truncated or corrupt*");
        }

        void Refused(string name, string message)
        {
            FluentActions.Invoking(() => CanonicalJson.ReadText(PathFor(name))).Should().Throw<IOException>().WithMessage(message);
            FluentActions.Invoking(() => CaptureFileSource.Open(PathFor(name), _root)).Should().Throw<IOException>().WithMessage(message);
        }
    }

    /// <summary>No reader takes a damaged package for a sound one with other content, or fails in a way it does not document.</summary>
    [Fact]
    public void A_damaged_package_reads_the_same_or_is_refused()
    {
        DocumentCaptureFile.Save(Awkward(), Package);
        var bytes = File.ReadAllBytes(Package);
        var text = CanonicalJson.ReadText(Package);
        var path = PathFor("damaged.zip");
        var random = new Random(7);
        var refused = 0;
        for (var i = 0; i < 1500; i++)
        {
            var damaged = i % 5 == 0 ? bytes[..random.Next(bytes.Length)] : (byte[])bytes.Clone();
            if (i % 5 != 0) damaged[random.Next(damaged.Length)] ^= (byte)(1 << random.Next(8));
            File.WriteAllBytes(path, damaged);
            try
            {
                CanonicalJson.ReadText(path).Should().Be(text);
            }
            catch (Exception exception) when (exception is IOException or JsonException or NotSupportedException)
            {
                refused++;
            }

            try
            {
                using var source = CaptureFileSource.Open(path, _root);
                foreach (var key in source.Keys().ToList()) source.Node(key);
            }
            catch (Exception exception) when (exception is IOException or JsonException or NotSupportedException)
            {
            }
        }

        refused.Should().BeGreaterThan(1000);
        Directory.GetFiles(_root, "sRvt-*").Should().BeEmpty();
    }

    /// <summary>A kind changed by one letter would drop its part, and a class would name it wrong.</summary>
    [Fact]
    public void A_changed_character_of_the_manifest_does_not_go_unnoticed()
    {
        DocumentCaptureFile.Save(new DocumentCapture { Nodes = { ["a"] = Named("X", "a"), ["b"] = new Node { Name = "b" } } }, Package);
        var text = CanonicalJson.ReadText(Package);
        var manifest = Unzipped(Package)["manifest.json"];
        for (var i = 0; i < manifest.Length; i++)
        {
            var changed = manifest[..i] + (manifest[i] == 'x' ? 'y' : 'x') + manifest[(i + 1)..];
            File.Copy(Package, PathFor("changed.zip"), overwrite: true);
            Rewrite(PathFor("changed.zip"), "manifest.json", _ => changed);
            FluentActions.Invoking(() => CanonicalJson.ReadText(PathFor("changed.zip"))).Should().Throw<IOException>(changed);
        }

        CanonicalJson.ReadText(Package).Should().Be(text);
    }

    [Fact]
    public void A_write_that_fails_leaves_the_file_that_was_there()
    {
        DocumentCaptureFile.Save(Awkward(), Package);
        var before = File.ReadAllBytes(Package);
        var bad = Awkward();
        bad.Nodes["c3"].Members["Bad"] = new ValueNode { Kind = "double", AsDouble = double.NaN };

        FluentActions.Invoking(() => DocumentCaptureFile.Save(bad, Package)).Should().Throw<JsonException>();
        FluentActions.Invoking(() => DocumentCaptureFile.Save(Awkward(), Package, CaptureLayout.Indented)).Should().Throw<ArgumentException>();
        File.WriteAllText(Plain, "{\n\"kind\":\"project\"\n}\n");
        FluentActions.Invoking(() => DocumentCaptureFile.CopyFile(Plain, Package)).Should().Throw<JsonException>().WithMessage("*line layout*");
        FluentActions.Invoking(() => DocumentCaptureFile.CopyFile(Fixture("small.capture.json"), Package)).Should().Throw<JsonException>().WithMessage("*line layout*");

        File.ReadAllBytes(Package).Should().Equal(before);
        Directory.GetFiles(_root).Should().BeEquivalentTo([Plain, Package]);
    }
}
