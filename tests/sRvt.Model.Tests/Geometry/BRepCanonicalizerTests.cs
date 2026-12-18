using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;
using static sRvt.Model.Tests.GeometrySamples;

namespace sRvt.Model.Tests;

/// <summary>docs/GEOMETRY-PLAN.md, "Order": Revit's face and edge order must not reach the stored bytes or the hash.</summary>
public class BRepCanonicalizerTests
{
    private const int Iterations = 200;

    private static string Hash(params BRepDef[] solids) => GeometryHasher.Shape(new GeometryBlob { Solids = solids.ToList() });

    private static BRepDef Sample(string name) => name switch
    {
        "cube" => Cube(),
        "cube with hole" => CubeWithHole(),
        "every kind" => EveryKind(),
        "coincident cubes" => Union(Cube(), Cube(), Cube()),
        "coincident cubes, one face differs" => CoincidentCubesThatDiffer(),
        "ring" => Ring(6),
        "two rings" => Union(Ring(3), Ring(3)),
        "ring, one face differs" => RingThatDiffers(),
        "nothing" => new BRepDef { Kind = BRepKinds.Solid },
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };

    /// <summary>Ten of the twelve faces tie, and which is which depends on the neighbour that differs.</summary>
    private static BRepDef CoincidentCubesThatDiffer()
    {
        var other = Cube();
        other.Faces[1].OrientationMatchesSurface = false;
        return Union(Cube(), other);
    }

    private static BRepDef RingThatDiffers()
    {
        var ring = Ring(6);
        ring.Faces[0].OrientationMatchesSurface = false;
        return ring;
    }

    public static TheoryData<string> Samples => new TheoryData<string>
    {
        "cube", "cube with hole", "every kind", "coincident cubes", "coincident cubes, one face differs",
        "ring", "two rings", "ring, one face differs", "nothing"
    };

    [Theory]
    [MemberData(nameof(Samples))]
    public void Canonicalizing_twice_changes_nothing(string sample)
    {
        var once = BRepCanonicalizer.Canonicalize(Sample(sample));

        CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(once)).Should().Be(CanonicalJson.Serialize(once));
    }

    [Theory]
    [MemberData(nameof(Samples))]
    public void The_order_of_the_input_does_not_matter(string sample)
    {
        var random = new Random(20261218);
        var brep = Sample(sample);
        var bytes = CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(brep));
        var hash = Hash(brep);

        for (var i = 0; i < Iterations; i++)
        {
            var shuffled = Shuffle(brep, random);

            CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(shuffled)).Should().Be(bytes);
            Hash(shuffled).Should().Be(hash);
        }
    }

    /// <summary>
    /// Random incidence over very few distinct curves and surfaces, so ties are the rule. Each edge
    /// has at most two uses, opposite ways, and no face runs along coincident edges twice the
    /// same way: the bounds the canonicalizer documents.
    /// </summary>
    [Fact]
    public void The_order_of_the_input_does_not_matter_for_random_tied_shapes()
    {
        var random = new Random(13);
        for (var i = 0; i < 1500; i++)
        {
            var brep = RandomTied(random);
            var bytes = CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(brep));

            for (var j = 0; j < 4; j++)
                CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(Shuffle(brep, random))).Should().Be(bytes, $"shape {i}");
        }
    }

    private static BRepDef RandomTied(Random random)
    {
        var brep = new BRepDef { Kind = BRepKinds.OpenShell };
        var faces = random.Next(2, 9);
        var curves = random.Next(1, 4);
        var used = new HashSet<(int Face, int Curve, bool Reversed)>();

        for (var i = 0; i < faces; i++)
        {
            brep.Faces.Add(Face(Plane(P(0, 0, random.Next(5) == 0 ? 1 : 0), P(1, 0, 0), P(0, 1, 0), P(0, 0, 1)), Loop()));
        }

        for (var attempt = 0; attempt < faces * 3; attempt++)
        {
            int a = random.Next(faces), b = random.Next(faces), curve = random.Next(curves);
            if (used.Contains((a, curve, false)) || used.Contains((b, curve, true))) continue;

            used.Add((a, curve, false));
            used.Add((b, curve, true));
            var id = brep.Edges.Count;
            brep.Edges.Add(new EdgeDef { Id = id, Curve = Line(P(0, 0, 0), P(curve + 1, 0, 0)) });
            Insert(brep.Faces[a].Loops[0], Use(id));
            Insert(brep.Faces[b].Loops[0], Use(id, reversed: true));
        }

        return brep;

        void Insert(LoopDef loop, CoEdgeDef coEdge) => loop.CoEdges.Insert(random.Next(loop.CoEdges.Count + 1), coEdge);
    }

    /// <summary>Equal contents, different sharing: six faces in one ring are not two rings of three.</summary>
    [Fact]
    public void Identical_faces_joined_differently_are_different_shapes()
    {
        Hash(Ring(6)).Should().NotBe(Hash(Union(Ring(3), Ring(3))));
    }

    [Fact]
    public void Faces_with_one_surface_and_different_loops_are_different()
    {
        var a = Ring(1);
        var b = Ring(1);
        b.Edges[0].Curve = Line(P(0, 0, 0), P(1.5, 0, 0));

        Hash(a).Should().NotBe(Hash(b));
    }

    [Fact]
    public void The_result_is_numbered_by_first_use()
    {
        var canonical = BRepCanonicalizer.Canonicalize(Shuffle(CubeWithHole(), new Random(1)));

        canonical.Edges.Select(e => e.Id).Should().Equal(Enumerable.Range(0, 24));
        canonical.Faces.SelectMany(f => f.Loops).SelectMany(l => l.CoEdges).Select(c => c.EdgeId).Distinct()
            .Should().Equal(Enumerable.Range(0, 24));
    }

    [Fact]
    public void Nothing_is_lost_and_the_input_is_not_changed()
    {
        var brep = Shuffle(EveryKind(), new Random(2));
        brep.Fallback = Triangle();
        brep.Edges.Add(new EdgeDef { Id = 7, Curve = Line(P(8, 8, 8), P(9, 9, 9)) });
        var before = CanonicalJson.Serialize(brep);

        var canonical = BRepCanonicalizer.Canonicalize(brep);

        CanonicalJson.Serialize(brep).Should().Be(before);
        canonical.Kind.Should().Be(brep.Kind);
        canonical.Edges.Select(e => e.Curve).Should().BeEquivalentTo(brep.Edges.Select(e => e.Curve));
        canonical.Edges.Last().Curve.Should().BeSameAs(brep.Edges.Last().Curve, "an unused edge goes last");
        canonical.Faces.Should().HaveCount(brep.Faces.Count);
        canonical.Faces.Should().OnlyContain(
            f => f.Surface == null || brep.Faces.Any(b => ReferenceEquals(b.Surface, f.Surface)),
            "a caller finds a face again by its surface object");
        CanonicalJson.Serialize(canonical.Fallback!).Should().Be(CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(brep.Fallback)));
    }

    [Fact]
    public void The_build_order_names_the_same_faces_after_they_are_sorted()
    {
        var brep = CubeWithHole();
        brep.BuildOrder = new List<int> { 3, 0, 9, 1, 2, 8, 4, 7, 5, 6 };
        brep.IsVoid = true;
        var wanted = brep.BuildOrder.Select(i => brep.Faces[i].Surface).ToList();

        var canonical = BRepCanonicalizer.Canonicalize(brep);

        canonical.IsVoid.Should().BeTrue();

        canonical.Faces.Select(f => f.Surface).Should().NotEqual(brep.Faces.Select(f => f.Surface), "else this shows nothing");
        canonical.BuildOrder!.Select(i => canonical.Faces[i].Surface).Should().Equal(wanted);
    }

    [Fact]
    public void The_fallback_is_stored_in_one_order_and_decides_between_equal_solids()
    {
        var random = new Random(4);
        string? bytes = null;

        for (var i = 0; i < Iterations; i++)
        {
            var triangle = Cube();
            triangle.Fallback = ShuffleMesh(Triangle(), random);
            var square = Cube();
            square.Fallback = ShuffleMesh(Square(), random);

            var json = CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(
                new GeometryBlob { Solids = Shuffled(new[] { Cube(), triangle, square }, random) }));
            bytes ??= json;
            json.Should().Be(bytes);
            CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(square).Fallback!)
                .Should().Be(CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(Square())));
        }
    }

    [Fact]
    public void A_blob_is_ordered_throughout()
    {
        var random = new Random(3);
        var solids = new[] { Cube(), Cube(3), CubeWithHole() };
        var meshes = new[] { Triangle(), Square() };
        string? bytes = null;

        for (var i = 0; i < Iterations; i++)
        {
            var blob = new GeometryBlob
            {
                Solids = Shuffled(solids.Select(s => Shuffle(s, random)), random),
                Meshes = Shuffled(meshes.Select(m => ShuffleMesh(m, random)), random),
                Primitives = Shuffled(EveryKind().Edges.Select(e => e.Curve!), random)
            };

            var json = CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(blob));
            bytes ??= json;
            json.Should().Be(bytes);
        }
    }

    private static MeshDef Square() => new MeshDef
    {
        Vertices = { P(0, 0, 0), P(1, 0, 0), P(1, 1, 0), P(0, 1, 0) },
        Triangles = { 0, 1, 2, 0, 2, 3 }
    };

    private static MeshDef ShuffleMesh(MeshDef mesh, Random random)
    {
        var order = Shuffled(Enumerable.Range(0, mesh.Vertices.Count), random);
        var triangles = Enumerable.Range(0, mesh.Triangles.Count / 3).Select(t =>
        {
            var start = random.Next(3);
            return Enumerable.Range(0, 3).Select(i => order.IndexOf(mesh.Triangles[t * 3 + (start + i) % 3]));
        });

        return new MeshDef
        {
            Vertices = order.Select(i => mesh.Vertices[i]).ToList(),
            Triangles = Shuffled(triangles, random).SelectMany(t => t).ToList()
        };
    }

    [Fact]
    public void Malformed_shapes_are_refused()
    {
        var dangling = Cube();
        dangling.Faces[0].Loops[0].CoEdges[0].EdgeId = 99;
        var repeated = Cube();
        repeated.Edges[1].Id = 0;
        var missing = Cube();
        missing.Edges[0].Curve = null;
        var mesh = Triangle();
        mesh.Triangles[0] = 3;

        foreach (var brep in new[] { dangling, repeated, missing })
            brep.Invoking(b => BRepCanonicalizer.Canonicalize(b)).Should().Throw<ArgumentException>();
        mesh.Invoking(m => BRepCanonicalizer.Canonicalize(m)).Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_malformed_value_is_an_argument_error_that_names_it()
    {
        var brep = EveryKind();
        At(brep.Edges[2].Curve!, "CtrlPoints").Items![1] = null!;
        Message(brep).Should().Be("edges[2].curve.members['CtrlPoints'].items[1] is null.");

        brep = EveryKind();
        At(brep.Faces[2].Surface!, "GetProfileCurve", "GetEndPoint", "1", "Z").AsDouble = null;
        Message(brep).Should().Be(
            "faces[2].surface.members['GetProfileCurve'].members['GetEndPoint'].entries['1'].members['Z'] has kind 'double' but no value.");

        brep = EveryKind();
        brep.Edges[0].Curve!.Type = "";
        Message(brep).Should().Be("edges[0].curve has no type.");

        static string Message(BRepDef brep) =>
            brep.Invoking(b => BRepCanonicalizer.Canonicalize(b)).Should().Throw<ArgumentException>().Which.Message;
    }

    /// <summary>Materials are kept outside the blob, so they have to be able to follow it.</summary>
    [Fact]
    public void The_order_says_where_every_solid_face_and_mesh_came_from()
    {
        var random = new Random(5);
        for (var i = 0; i < 50; i++)
        {
            var blob = new GeometryBlob
            {
                Solids = Shuffled(new[] { Cube(), Cube(3), CubeWithHole(), EveryKind() }, random).Select(s => Shuffle(s, random)).ToList(),
                Meshes = Shuffled(new[] { Triangle(), Other() }, random)
            };

            var canonical = BRepCanonicalizer.Canonicalize(blob, out var order);

            order.Solids.Should().BeEquivalentTo(Enumerable.Range(0, 4));
            for (var s = 0; s < canonical.Solids.Count; s++)
            {
                var source = blob.Solids[order.Solids[s]];
                order.Faces[s].Should().BeEquivalentTo(Enumerable.Range(0, source.Faces.Count));
                for (var f = 0; f < canonical.Solids[s].Faces.Count; f++)
                {
                    CanonicalJson.Serialize(new FaceDef { Surface = canonical.Solids[s].Faces[f].Surface })
                        .Should().Be(CanonicalJson.Serialize(new FaceDef { Surface = source.Faces[order.Faces[s][f]].Surface }));
                }
            }

            for (var m = 0; m < canonical.Meshes.Count; m++)
            {
                CanonicalJson.Serialize(canonical.Meshes[m])
                    .Should().Be(CanonicalJson.Serialize(BRepCanonicalizer.Canonicalize(blob.Meshes[order.Meshes[m]])));
            }
        }

        static MeshDef Other()
        {
            var mesh = Triangle();
            mesh.Vertices[0] = P(9, 9, 9);
            return mesh;
        }
    }
}
