using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Geometry;
using sRvt.Model.Tests;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>What a <see cref="GeometryReader"/> keeps of the shapes it tested. The reader itself needs Revit.</summary>
public class TestedShapesTests
{
    private readonly TestedShapes<int> _tested = new();

    private static GeometryBlob Blob(double? fallback = null)
    {
        var solid = GeometrySamples.Cube(2);
        solid.Fallback = fallback is { } height
            ? new MeshDef { Vertices = { GeometrySamples.P(0, 0, 0), GeometrySamples.P(1, 0, 0), GeometrySamples.P(0, height, 0) }, Triangles = { 0, 1, 2 } }
            : null;
        return new GeometryBlob { Solids = { solid } };
    }

    private Dictionary<string, GeometryBlob> Given(params string[] keys)
    {
        var blobs = new Dictionary<string, GeometryBlob>();
        _tested.Start();
        foreach (var key in keys)
            _tested.Give(key, blobs);
        return blobs;
    }

    [Fact]
    public void A_recorded_shape_is_let_go_and_what_its_test_found_stays()
    {
        _tested.Add("k", Blob(), ["p"], [7], proven: true);
        Given("k", "k").Should().ContainKey("k");

        _tested.Recorded();

        _tested["k"].Blob.Should().BeNull();
        _tested["k"].Stands.Should().BeTrue();
        _tested["k"].Problems.Should().Equal("p");
        _tested["k"].Tests.Should().Equal(7);
        Given("k").Should().BeEmpty("the caller has it already");
    }

    [Fact]
    public void A_shape_of_an_element_that_was_not_recorded_is_given_again()
    {
        var blob = Blob();
        _tested.Add("k", blob, [], [], proven: true);
        _tested.Add("other", Blob(), [], [], proven: true);
        Given("k");

        Given("other");
        _tested.Recorded();

        Given("k")["k"].Should().BeSameAs(blob, "only the last element was recorded");
    }

    [Fact]
    public void Only_a_proven_shape_without_triangles_stands_for_another()
    {
        _tested.Find("k").Should().BeNull();
        _tested.Add("k", Blob(), [], [], proven: true).Stands.Should().BeTrue();
        _tested.Add("k", Blob(), [], [], proven: false).Stands.Should().BeFalse();
        _tested.Add("k", Blob(fallback: 1), [], [], proven: true).Stands.Should().BeFalse();
        _tested.Find("k").Should().BeSameAs(_tested["k"]);
    }

    /// <summary>
    /// The reader's steps for a shape, over elements that share one key with other triangles, or fail: the capture on
    /// disk, whose reader lets go, is the one of a reader that holds everything.
    /// </summary>
    [Theory]
    [InlineData("1 2 - -")]
    [InlineData("2 1 - - 3")]
    [InlineData("- 1 -")]
    [InlineData("-! - -")]
    [InlineData("1! 2 -! - 1")]
    [InlineData("2 1! -! 3 -")]
    public void Letting_go_does_not_change_the_capture(string elements)
    {
        string Captured(bool letGo, out int offered)
        {
            offered = 0;
            var tested = new TestedShapes<int>();
            var warnings = new List<string>();
            using var nodes = letGo ? NodeSpool.OnDisk() : NodeSpool.InMemory();
            var geometry = new GeometryNodes(nodes, warnings);
            var i = 0;
            foreach (var element in elements.Split(' '))
            {
                var key = "e" + i++;
                var height = element.TrimEnd('!') is "-" ? (double?)null : double.Parse(element.TrimEnd('!'));
                var blobs = new Dictionary<string, GeometryBlob>();
                geometry.Add(() => key, () =>
                {
                    var blob = Blob(height);
                    var shape = GeometryHasher.Shape(blob);
                    tested.Start();
                    if (tested.Find(shape) is not { Stands: true })
                        tested.Add(shape, blob, [], [], proven: true);
                    tested.Give(shape, blobs);
                    return new GeometryReading(new NodeGeometry { Shapes = { new PlacedShape { Shape = shape, Placement = new TransformDef(), PlacementHash = "p" } } }, blobs, []);
                }, () => element.EndsWith("!", StringComparison.Ordinal) ? throw new InvalidOperationException() : new Node { Class = "C" }, out var recorded);
                offered += blobs.Count;
                if (letGo && recorded)
                    tested.Recorded();
            }

            warnings.Add(geometry.Summary());
            using var capture = new SpooledCapture(new DocumentCapture { Warnings = warnings }, nodes);
            return CanonicalJson.Serialize(capture.ToCapture());
        }

        var held = Captured(false, out var all);
        Captured(true, out var some).Should().Be(held);
        some.Should().BeLessThan(all, "shapes that stand are given once");
    }
}
