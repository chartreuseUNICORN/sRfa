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
}
