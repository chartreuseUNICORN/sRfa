using sRvt.Explorer.Shapes;
using static sRvt.Model.Tests.GeometrySamples;

namespace sRvt.Explorer.Tests;

/// <summary>Shapes in their places, as the page gets them.</summary>
public sealed class PreviewTests
{
    private static readonly GeometryBlob Box = new() { Solids = { Cube() } };

    [Fact]
    public void An_object_is_drawn_around_its_middle_wherever_it_is()
    {
        var far = Place(P(1e6, 2e6, 30));
        var preview = Preview.Of(new NodeGeometry { Shapes = { far, Place(P(1e6 + 10, 2e6, 30)) } }, _ => Box)!;

        preview.Center.Should().Equal(1e6 + 6, 2e6 + 1, 31);
        preview.Size.Should().Equal(12, 2, 2);
        preview.Points.Should().HaveCount(2 * 6 * 4 * 3).And.OnlyContain(n => Math.Abs(n) <= 6);
        preview.Triangles.Should().HaveCount(2 * 12 * 3);
        preview.Lines.Should().HaveCount(2 * 12 * 6);
        preview.Problems.Should().BeEmpty();
        Volume(preview).Should().BeApproximately(16, 1e-3);
    }

    /// <summary>The page highlights a part by these numbers, and opens it by its path.</summary>
    [Fact]
    public void Every_solid_face_and_edge_knows_its_triangles_and_lines_in_the_picture()
    {
        var two = new GeometryBlob { Solids = { Cube(), CubeWithHole() } };
        var empty = new GeometryBlob { Summary = new GeometrySummary() };

        var preview = Preview.Of(new NodeGeometry { Shapes = { Place(O, "empty"), Place(P(9, 0, 0)), Place(O) } }, hash => hash == "empty" ? empty : two)!;

        // One that cannot be drawn keeps its number.
        preview.Shapes.Should().Equal(new PreviewShape("box", 1), new PreviewShape("box", 2));
        var solids = preview.Parts.Where(p => p.Kind == "solid").ToList();
        solids.Select(p => (p.Shape, p.Path[1])).Should().Equal((0, 0), (0, 1), (1, 0), (1, 1));
        solids.Sum(p => p.Triangles[1]).Should().Be(preview.Triangles.Length / 3);
        solids.Sum(p => p.Lines[1]).Should().Be(preview.Lines.Length / 6);
        solids[2].Size.Should().BeApproximately(24, 1e-9);
        foreach (var solid in solids)
        {
            var own = preview.Parts.Where(p => p.Shape == solid.Shape && p.Path.Count == 4 && p.Path[1].Equals(solid.Path[1])).ToList();
            var (faces, edges) = (own.Where(p => p.Kind == "face").ToList(), own.Where(p => p.Kind == "edge").ToList());
            faces.Sum(f => f.Size).Should().BeApproximately(solid.Size, 1e-9);
            faces.SelectMany(f => Enumerable.Range(f.Triangles[0], f.Triangles[1])).Should().Equal(Enumerable.Range(solid.Triangles[0], solid.Triangles[1]));
            edges.SelectMany(e => Enumerable.Range(e.Lines[0], e.Lines[1])).Should().Equal(Enumerable.Range(solid.Lines[0], solid.Lines[1]));
            faces.Should().OnlyContain(f => f.Type == "Plane" && f.Problem == null);
        }

        var first = preview.Parts.First(p => p.Kind == "edge");
        first.Path.Should().Equal("solids", 0, "edges", 0);
        (first.Type, first.Size).Should().Be(("Line", 2.0));
    }

    /// <summary>Revit places a flipped instance with a mirroring transform, which turns triangles inside out.</summary>
    [Fact]
    public void A_mirrored_and_turned_shape_still_faces_out()
    {
        var mirrored = Place(P(5, 0, 0));
        (mirrored.Placement!.BasisX, mirrored.Placement.BasisY) = (P(0, 1, 0), P(1, 0, 0));

        var preview = Preview.Of(new NodeGeometry { Shapes = { mirrored } }, _ => Box)!;

        Volume(preview).Should().BeApproximately(8, 1e-3);
        for (var i = 0; i < preview.Points.Length; i += 3)
            (preview.Points[i] * preview.Normals[i] + preview.Points[i + 1] * preview.Normals[i + 1] + preview.Points[i + 2] * preview.Normals[i + 2]).Should().BePositive();
    }

    [Fact]
    public void A_shape_that_is_only_a_summary_is_counted_beside_one_that_can_be_drawn()
    {
        var summary = new GeometryBlob { Summary = new GeometrySummary() };
        var both = new NodeGeometry { Shapes = { Place(O, "box"), Place(O, "summary") } };

        Preview.Of(both, hash => hash == "box" ? Box : summary)!.Problems.Should().ContainSingle().Which.Count.Should().Be(1);
        Preview.Of(both, _ => summary).Should().BeNull();
        Preview.Of(both, _ => null).Should().BeNull();
    }

    /// <summary>The report is made to be passed on, so nothing of the model may be in it.</summary>
    [Fact]
    public async Task The_check_counts_shapes_that_are_right_and_wrong_and_names_nothing()
    {
        var folder = Directory.CreateTempSubdirectory("srvt-shape-check").FullName;
        try
        {
            GeometryBlob Measured(double side, double volume) => new() { Solids = { Cube(side) }, Summary = new GeometrySummary { SolidCount = 1, FaceCount = 6, EdgeCount = 12, Volume = volume, SurfaceArea = 6 * side * side, FaceSurfaceTypes = { ["Plane"] = 6 } } };
            var capture = new DocumentCapture { Source = "Secret tower", RevitVersion = "2024" };
            foreach (var (shape, i) in new[] { Measured(2, 8), Measured(3, 5) }.Select((s, i) => (s, i)))
            {
                var place = Place(O, GeometryHasher.Shape(shape));
                place.PlacementHash = GeometryHasher.Placement(place.Placement!);
                capture.Geometry[place.Shape!] = shape;
                capture.Nodes[$"a1b2c3d4-0000-4000-8000-0000000000ff-0000000{i}"] = new Node { Class = "Autodesk.Revit.DB.Wall", Name = "Secret wall", Geometry = new NodeGeometry { Shapes = { place } } };
            }

            var path = Path.Combine(folder, "a.project.json");
            DocumentCaptureFile.Save(capture, path);
            using var workspace = new Workspace(Path.Combine(folder, "work"));
            workspace.TryOpen(path, workspace.NewWorkFolder());
            await workspace.Opened();

            var report = workspace.With(ShapeCheck.Run)!;

            report.Should().StartWith("2 shapes: 0 with nothing to draw, 0 failed, 24 triangles").And.MatchRegex(@"Plane +1 +1 +0   of 2").And.NotContain("Secret");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static readonly PointDef O = P(0, 0, 0);

    private static PlacedShape Place(PointDef origin, string shape = "box") =>
        new() { Shape = shape, Placement = new TransformDef { Origin = origin, BasisX = P(1, 0, 0), BasisY = P(0, 1, 0), BasisZ = P(0, 0, 1), Scale = 1 } };

    private static double Volume(Preview preview)
    {
        Vec At(int i) => new(preview.Points[3 * i], preview.Points[3 * i + 1], preview.Points[3 * i + 2]);
        return preview.Triangles.Chunk(3).Sum(t => At(t[0]).Dot(At(t[1]).Cross(At(t[2])))) / 6;
    }
}
