using System;
using System.Collections.Generic;
using sRvt.Geometry;
using sRvt.Model.Tests;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>
/// The table as the family reader uses it, with elements that exist before their geometry is read.
/// <see cref="GeometryNodesTests"/> covers the rest of it through the project capture.
/// </summary>
public class GeometryTableTests
{
    private readonly FamilyReference _family = new()
    {
        Geometry = new(),
        Elements = { new ElementSnapshot { UniqueId = "a" }, new ElementSnapshot { UniqueId = "b" }, new ElementSnapshot { UniqueId = "c" } }
    };

    private readonly GeometryTable _table;

    public GeometryTableTests()
    {
        _table = new GeometryTable("element", _family.Geometry!, _family.Warnings);
    }

    private static GeometryReading Cube(double x, params string[] problems)
    {
        var blob = new GeometryBlob { Solids = { GeometrySamples.Cube() } };
        var placement = new TransformDef
        {
            Origin = GeometrySamples.P(x, 0, 0), BasisX = GeometrySamples.P(1, 0, 0),
            BasisY = GeometrySamples.P(0, 1, 0), BasisZ = GeometrySamples.P(0, 0, 1), Scale = 1
        };
        var key = GeometryHasher.Shape(blob);
        return new GeometryReading(
            new NodeGeometry { Shapes = { new PlacedShape { Shape = key, Placement = placement, PlacementHash = GeometryHasher.Placement(placement) } } },
            new Dictionary<string, GeometryBlob> { [key] = blob },
            problems);
    }

    private void Add(int element, Func<GeometryReading> read)
    {
        var snapshot = _family.Elements[element];
        _table.Add(() => snapshot.UniqueId!, read, _ => node => snapshot.Geometry = node);
    }

    [Fact]
    public void Equal_shapes_of_family_elements_are_stored_once()
    {
        Add(0, () => Cube(0));
        Add(1, () => Cube(5, "p"));
        Add(2, () => new GeometryReading(null, new Dictionary<string, GeometryBlob>(), Array.Empty<string>()));

        _family.Geometry.Should().ContainSingle();
        _family.Elements[1].Geometry!.Shapes[0].Shape.Should().Be(_family.Elements[0].Geometry!.Shapes[0].Shape);
        _family.Elements[2].Geometry.Should().BeNull();
        _family.Warnings.Should().Equal("element b: geometry: p");
        _table.Elements.Should().Be(2);
        _table.Summary("x").Should().Be("geometry: x; 2 placed shapes, 1 distinct; 1 problems reported by the reader; 0 elements failed.");
        DocumentCaptureValidator.ValidateGeometry(_family).Should().BeEmpty();
    }

    [Fact]
    public void An_element_that_fails_keeps_its_snapshot_without_geometry_and_without_the_message()
    {
        Add(0, () => throw new InvalidOperationException("secret"));
        _table.Add(() => "b", () => Cube(0), _ => throw new InvalidOperationException("secret"));

        _family.Geometry.Should().BeEmpty();
        _family.Elements[0].Geometry.Should().BeNull();
        _family.Warnings.Should().Equal(
            "element a: geometry: not captured, it failed with System.InvalidOperationException.",
            "element b: geometry: not captured, it failed with System.InvalidOperationException.");
    }

    // ---- over a spool ----

    private static MeshDef Triangle(double height) => new()
    {
        Vertices = { GeometrySamples.P(0, 0, 0), GeometrySamples.P(1, 0, 0), GeometrySamples.P(0, height, 0) },
        Triangles = { 0, 1, 2 }
    };

    private static GeometryReading CubeWith(double height)
    {
        var reading = Cube(0);
        foreach (var blob in reading.Blobs.Values)
            blob.Solids[0].Fallback = Triangle(height);
        return reading;
    }

    [Theory]
    [InlineData(1, 2)]
    [InlineData(2, 1)]
    public void A_spool_on_disk_keeps_the_same_one_of_two_shapes_as_a_dictionary(double first, double second)
    {
        var shapes = new Dictionary<string, GeometryBlob>();
        List<string> inMemory = [], onDisk = [];
        using var spool = NodeSpool.OnDisk();
        foreach (var table in new[] { new GeometryTable("node", shapes, inMemory), new GeometryTable("node", spool, onDisk) })
        {
            table.Add(() => "a", () => CubeWith(first), _ => _ => { }).Should().BeTrue();
            table.Add(() => "b", () => CubeWith(second), _ => _ => { }).Should().BeTrue();
        }

        var pair = shapes.Should().ContainSingle().Subject;
        spool.ShapeKeys.Should().Equal(pair.Key);
        CanonicalJson.Serialize(spool.Shape(pair.Key)).Should().Be(CanonicalJson.Serialize(pair.Value));
        onDisk.Should().ContainSingle().And.Equal(inMemory);
    }

    [Fact]
    public void A_shape_the_table_has_already_may_be_left_out()
    {
        using var spool = NodeSpool.OnDisk();
        var table = new GeometryTable("node", spool, _family.Warnings);
        table.Add(() => "a", () => Cube(0), _ => _ => { });

        table.Add(() => "b", () => new GeometryReading(Cube(5).Node, new Dictionary<string, GeometryBlob>(), []), _ => _ => { }).Should().BeTrue();

        spool.ShapeCount.Should().Be(1);
        _family.Warnings.Should().BeEmpty();
        table.Summary("x").Should().Contain("2 placed shapes, 1 distinct");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_shapes_of_an_element_whose_recording_fails_are_not_kept(bool disk)
    {
        using var spool = disk ? NodeSpool.OnDisk() : NodeSpool.InMemory();
        var table = new GeometryTable("node", spool, _family.Warnings);

        table.Add(() => "a", () => Cube(0), _ => _ => throw new InvalidOperationException("secret")).Should().BeFalse();

        spool.ShapeCount.Should().Be(0);
        table.Elements.Should().Be(0);
        _family.Warnings.Should().Equal("node a: geometry: not captured, it failed with System.InvalidOperationException.");
        table.Add(() => "b", () => Cube(0), _ => _ => { }).Should().BeTrue();
        spool.ShapeCount.Should().Be(1);
    }

    /// <summary>As a warning of each element, a full disk would give a capture that looks complete.</summary>
    [Fact]
    public void A_temporary_file_that_fails_is_not_the_failure_of_an_element()
    {
        using var spool = NodeSpool.OnDisk(System.IO.Path.Combine(System.IO.Path.GetTempPath(), Guid.NewGuid().ToString("N"), "missing"));
        var table = new GeometryTable("node", spool, _family.Warnings);
        var recorded = false;

        FluentActions.Invoking(() => table.Add(() => "a", () => Cube(0), _ => _ => recorded = true)).Should().Throw<SpoolFileException>();

        recorded.Should().BeFalse("the shapes are written first");
        _family.Warnings.Should().BeEmpty();
    }
}
