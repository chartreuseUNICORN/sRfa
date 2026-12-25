using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// Fetch (docs/SCHEMA-V2-RELATIONAL.md, "Fetch"): a node with its dependency chain as a valid, self-contained capture.
/// </summary>
public class CaptureFetchTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sRvtTests", Guid.NewGuid().ToString("N"));

    public CaptureFetchTests() => Directory.CreateDirectory(_root);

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

    private const string Category = "BuiltInCategory.OST_Walls";

    private static GeometryBlob Blob1() => new()
    {
        Primitives = { new PrimitiveDef { Type = "Autodesk.Revit.DB.Line", Members = { ["GraphicsStyleId"] = ValueNode.FromRef("g1") } } }
    };

    private static GeometryBlob Blob2() => new() { Primitives = { new PrimitiveDef { Type = "Autodesk.Revit.DB.Arc" } } };

    private static GeometryBlob Blob3() => new() { Primitives = { new PrimitiveDef { Type = "Autodesk.Revit.DB.Line" } } };

    private static readonly string S1 = GeometryHasher.Shape(Blob1());
    private static readonly string S2 = GeometryHasher.Shape(Blob2());
    private static readonly string S3 = GeometryHasher.Shape(Blob3());

    private static Node Of(string type, params (string Member, ValueNode Value)[] members)
    {
        var node = new Node { Class = type, Category = "OST_Walls", Name = type + " node" };
        foreach (var (member, value) in members) node.Members[member] = value;
        return node;
    }

    /// <summary>
    /// w1 uses t1, l1, a category node, s1 (whose edge uses g1) with material m1; t1 uses w1 back, m1 and the source stub
    /// x1; l1 uses p1; w2 uses l1 and the shape s2 by a value of kind geometry. A built-in parameter has no node.
    /// </summary>
    private static DocumentCapture Graph()
    {
        var w1 = Of("Autodesk.Revit.DB.Wall", ("Type", ValueNode.FromRef("t1")),
            ("Location", new ValueNode { Kind = ValueKinds.Object, TypeName = "L", Members = new() { ["Level"] = ValueNode.FromRef("l1") } }),
            ("Category", ValueNode.FromRef(Category)), ("Width", ValueNode.FromRef("BuiltInParameter.WALL_ATTR_WIDTH_PARAM")));
        var identity = new TransformDef
        {
            Origin = GeometrySamples.P(0, 0, 0), BasisX = GeometrySamples.P(1, 0, 0), BasisY = GeometrySamples.P(0, 1, 0),
            BasisZ = GeometrySamples.P(0, 0, 1), Scale = 1
        };
        w1.Geometry = new NodeGeometry
        {
            Shapes = { new PlacedShape { Shape = S1, FaceMaterials = ["m1"], Placement = identity, PlacementHash = GeometryHasher.Placement(identity) } }
        };
        var w2 = Of("Autodesk.Revit.DB.Wall", ("Level", ValueNode.FromRef("l1")), ("Curve", ValueNode.FromGeometry(S2)));
        return new DocumentCapture
        {
            Source = "fetch.rvt",
            RevitVersion = "2024",
            Nodes =
            {
                ["w1"] = w1,
                ["w2"] = w2,
                ["t1"] = Of("Autodesk.Revit.DB.WallType", ("Back", ValueNode.FromRef("w1")), ("Material", ValueNode.FromRef("m1")),
                    ("Other", ValueNode.FromRef("x1"))),
                ["l1"] = Of("Autodesk.Revit.DB.Level", ("Phase", ValueNode.FromRef("p1"))),
                ["p1"] = Of("Autodesk.Revit.DB.Phase"),
                ["m1"] = Of("Autodesk.Revit.DB.Material"),
                ["g1"] = Of("Autodesk.Revit.DB.GraphicsStyle"),
                ["x1"] = new Node { Class = "Autodesk.Revit.DB.Group", Name = "x", Stub = true },
                [Category] = new Node { Class = "Autodesk.Revit.DB.Category", Name = "Walls" }
            },
            Geometry = { [S1] = Blob1(), [S2] = Blob2(), [S3] = Blob3() },
            Types = new Dictionary<string, TypeDef>
            {
                ["Autodesk.Revit.DB.Wall"] = new() { Base = "Autodesk.Revit.DB.Element" },
                ["Autodesk.Revit.DB.Element"] = new(),
                ["Autodesk.Revit.DB.Unused"] = new() { Base = "Autodesk.Revit.DB.Element" }
            },
            Scope = new CaptureScope { AllElements = true, Geometry = GeometryLevels.Full },
            Warnings = { "a source warning" }
        };
    }

    private static DocumentCapture Fetched(IReadOnlyCollection<string> starts, FetchOptions options, DocumentCapture? source = null)
    {
        using var result = CaptureFetch.Fetch(CaptureSources.Of(source ?? Graph()), starts, options);
        var capture = result.ToCapture();
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();
        return capture;
    }

    private static string[] Stubs(DocumentCapture capture) => capture.Nodes.Keys.Except(capture.Scope!.Selection!.UniqueIds!)
        .OrderBy(k => k, StringComparer.Ordinal).ToArray();

    [Fact]
    public void The_graph_is_a_valid_capture() => DocumentCaptureValidator.Validate(Graph()).Should().BeEmpty();

    [Fact]
    public void Depth_0_takes_the_start_and_stubs_what_it_refers_to()
    {
        var result = Fetched(["w1"], new FetchOptions { Depth = 0 });

        result.Scope!.Selection!.UniqueIds.Should().Equal("w1");
        Stubs(result).Should().Equal(Category, "g1", "l1", "m1", "t1");
        result.Nodes["t1"].Should().BeEquivalentTo(new Node { Class = "Autodesk.Revit.DB.WallType", Category = "OST_Walls", Name = "Autodesk.Revit.DB.WallType node", Stub = true });
        result.Geometry.Keys.Should().Equal(S1);
    }

    [Fact]
    public void Each_depth_takes_one_step_more_and_a_cycle_ends_where_it_meets_a_node_taken()
    {
        var one = Fetched(["w1"], new FetchOptions { Depth = 1 });
        one.Scope!.Selection!.UniqueIds.Should().Equal(Category, "g1", "l1", "m1", "t1", "w1");
        Stubs(one).Should().Equal("p1", "x1");
        one.Nodes["x1"].Name.Should().Be("x", "a stub in the source stays as it is");

        var all = Fetched(["w1"], new FetchOptions());
        // x1 is a stub in the source: taken, and still a stub, so it is not one of the full nodes the slice lists.
        all.Scope!.Selection!.UniqueIds.Should().Equal(Category, "g1", "l1", "m1", "p1", "t1", "w1");
        Stubs(all).Should().Equal("x1");
    }

    [Fact]
    public void Used_by_follows_references_in_and_both_follows_both()
    {
        var usedBy = Fetched(["l1"], new FetchOptions { Depth = 1, Direction = FetchDirection.UsedBy });
        usedBy.Scope!.Selection!.UniqueIds.Should().Equal("l1", "w1", "w2");
        Stubs(usedBy).Should().Equal(Category, "g1", "m1", "p1", "t1");
        usedBy.Geometry.Keys.Should().BeEquivalentTo(S1, S2);

        var both = Fetched(["l1"], new FetchOptions { Depth = 1, Direction = FetchDirection.Both });
        both.Scope!.Selection!.UniqueIds.Should().Equal("l1", "p1", "w1", "w2");
    }

    [Fact]
    public void Given_reverse_references_are_used_as_they_are()
    {
        using var result = CaptureFetch.Fetch(CaptureSources.Of(Graph()), ["l1"], new FetchOptions { Depth = 1, Direction = FetchDirection.UsedBy },
            target => target == "l1" ? ["w2"] : []);

        result.Envelope.Scope!.Selection!.UniqueIds.Should().Equal("l1", "w2");
    }

    [Fact]
    public void The_limit_takes_nodes_in_key_order_and_says_that_it_cut()
    {
        var result = Fetched(["l1"], new FetchOptions { Direction = FetchDirection.UsedBy, Limit = 2 });

        result.Scope!.Selection!.UniqueIds.Should().Equal("l1", "w1");
        result.Warnings.Should().Contain(w => w.StartsWith("fetch: the limit of 2 full nodes cut the result at depth 1, where 1 more", StringComparison.Ordinal));
        Fetched(["w1"], new FetchOptions()).Warnings.Should().NotContain(w => w.StartsWith("fetch: the limit", StringComparison.Ordinal));
    }

    [Fact]
    public void A_class_to_stop_at_is_a_stub_and_not_expanded()
    {
        var options = new FetchOptions();
        options.StopAt.Add("Autodesk.Revit.DB.Level");

        var result = Fetched(["w1"], options);

        Stubs(result).Should().Equal("l1", "x1");
        result.Nodes.Should().NotContainKey("p1");
        result.Warnings.Last().Should().Contain("; stop at Autodesk.Revit.DB.Level");
    }

    [Fact]
    public void The_result_says_that_it_is_a_slice_and_keeps_only_the_types_it_uses()
    {
        var sha = new string('a', 63) + "c";
        var options = new FetchOptions { Depth = 1, SourceSha256 = sha };
        var result = Fetched(["w1", "w1"], options);

        result.Warnings.Should().Equal("a source warning", $"fetched: w1; direction uses; depth 1; limit none; from a capture of sha256 {sha}.");
        result.Scope.Should().BeEquivalentTo(new CaptureScope
        {
            AllElements = true, Geometry = GeometryLevels.Full, Selection = new ScopeSelection { UniqueIds = result.Scope!.Selection!.UniqueIds },
            // What makes it a slice is in its structure, not only in a warning a hand can delete.
            Fetched = new FetchRecord { Direction = "uses", Depth = 1, SourceSha256 = sha }
        });
        CaptureFetch.IsFetchedSlice(result).Should().BeTrue();
        result.Types!.Keys.Should().BeEquivalentTo("Autodesk.Revit.DB.Wall", "Autodesk.Revit.DB.Element");
        result.Source.Should().Be("fetch.rvt");
    }

    [Fact]
    public void A_start_that_is_not_a_node_is_an_error()
    {
        FluentActions.Invoking(() => CaptureFetch.Fetch(CaptureSources.Of(Graph()), ["w1", Category + "X"], new FetchOptions()))
            .Should().Throw<ArgumentException>().WithMessage("'BuiltInCategory.OST_WallsX' is not a node of the capture.*");
        FluentActions.Invoking(() => CaptureFetch.Fetch(CaptureSources.Of(Graph()), [], new FetchOptions())).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => CaptureFetch.Fetch(CaptureSources.Of(Graph()), ["w1"], new FetchOptions { Limit = 0 }))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    private static byte[] Bytes(SpooledCapture capture)
    {
        using var stream = new MemoryStream();
        capture.Write(stream, CaptureLayout.Lines);
        return stream.ToArray();
    }

    [Fact]
    public void Every_source_and_every_order_of_the_file_give_the_same_bytes()
    {
        var options = new FetchOptions { Depth = 1, Direction = FetchDirection.Both };
        using var expected = CaptureFetch.Fetch(CaptureSources.Of(Graph()), ["w1"], options);
        var bytes = Bytes(expected);

        var reversed = Graph();
        reversed.Nodes = reversed.Nodes.Reverse().ToDictionary(p => p.Key, p => p.Value);
        using (var result = CaptureFetch.Fetch(CaptureSources.Of(reversed), ["w1"], options)) Bytes(result).Should().Equal(bytes);

        using (var spooled = SpooledCapture.Of(Graph(), NodeSpool.OnDisk(_root)))
        using (var result = CaptureFetch.Fetch(CaptureSources.Of(spooled), ["w1"], options))
            Bytes(result).Should().Equal(bytes);

        foreach (var (name, layout) in new[] { ("lines.project.json", CaptureLayout.Lines), ("indented.project.json", CaptureLayout.Indented), ("zipped.project.json.gz", CaptureLayout.Lines), ("package.project.zip", CaptureLayout.Lines) })
        {
            var path = Path.Combine(_root, name);
            DocumentCaptureFile.Save(Graph(), path, layout);
            using var file = CaptureFileSource.Open(path, _root);
            file.Converted.Should().Be(name is not ("lines.project.json" or "package.project.zip"));
            using var result = CaptureFetch.Fetch(file, ["w1"], options);
            Bytes(result).Should().Equal(bytes, name);
        }

        Directory.GetFiles(_root, "sRvt-*").Should().BeEmpty("a temporary copy goes away with its source");
    }

    [Fact]
    public void A_line_file_source_reads_each_node_and_shape_as_the_file_reader_does()
    {
        var path = Path.Combine(_root, "graph.project.json");
        var capture = Graph();
        capture.Nodes["no-class"] = new Node { Name = "loose", Members = { ["To"] = ValueNode.FromRef("w1") } };
        DocumentCaptureFile.Save(capture, path);
        var read = DocumentCaptureFile.Read(path);

        using var source = CaptureFileSource.Open(path);

        source.Converted.Should().BeFalse();
        source.Keys().Should().BeEquivalentTo(read.Nodes.Keys);
        foreach (var key in read.Nodes.Keys)
            CanonicalJson.Serialize(source.Node(key)).Should().Be(CanonicalJson.Serialize(read.Nodes[key]), key);
        foreach (var hash in read.Geometry.Keys)
            CanonicalJson.Serialize(source.Shape(hash)).Should().Be(CanonicalJson.Serialize(read.Geometry[hash]), hash);
        source.Node("nope").Should().BeNull();
        source.Envelope.Nodes.Should().BeEmpty();
        source.Envelope.Warnings.Should().Equal("a source warning");
        source.Envelope.Types.Should().ContainKey("Autodesk.Revit.DB.Unused");
    }
}
