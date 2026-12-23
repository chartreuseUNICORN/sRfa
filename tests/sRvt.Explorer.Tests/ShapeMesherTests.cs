using sRvt.Explorer.Shapes;
using sRvt.Serialization;
using static sRvt.Model.Tests.GeometrySamples;

namespace sRvt.Explorer.Tests;

/// <summary>Triangles from recorded faces. What says they are right is the size of the solid, and that nothing is open.</summary>
public sealed class ShapeMesherTests
{
    private static readonly PointDef X = P(1, 0, 0), Y = P(0, 1, 0), Z = P(0, 0, 1), O = P(0, 0, 0), Down = P(0, 0, -1), Left = P(-1, 0, 0);

    /// <summary>The only shapes in the repository that Revit gave, with the volumes that Revit measured.</summary>
    [Fact]
    public void Shapes_captured_from_Revit_have_the_volume_and_area_that_Revit_gives()
    {
        var family = CanonicalJson.Deserialize<FamilyReference>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Capture", "ME_SingleDuctTerminalUnit_R24.family.json")));

        family.Geometry.Should().HaveCount(6);
        foreach (var shape in family.Geometry!.Values)
        {
            var mesh = ShapeMesher.Mesh(shape);
            ShouldBeClosed(mesh);
            mesh.Volume().Should().BeApproximately(shape.Summary!.Volume, shape.Summary.Volume * 0.01);
            mesh.Area().Should().BeApproximately(shape.Summary.SurfaceArea, shape.Summary.SurfaceArea * 0.01);
            mesh.Lines.Should().HaveCount(shape.Solids.Sum(s => s.Edges.Count));
        }
    }

    [Fact]
    public void Flat_faces_keep_their_holes()
    {
        var mesh = Mesh(CubeWithHole());

        ShouldBeClosed(mesh);
        mesh.Volume().Should().BeApproximately(6, 1e-9);
        // 4 sides, 4 inner sides, and top and bottom without the hole.
        mesh.Area().Should().BeApproximately(4 * 4 + 4 * 2 + 2 * 3, 1e-9);
    }

    /// <summary>Revit keeps the parts of one plane together as one face, in any order, and they can touch in a corner.</summary>
    [Fact]
    public void A_face_can_be_in_several_parts_that_touch_and_have_parts_in_their_holes()
    {
        var edges = new List<PrimitiveDef>();
        var loops = new List<LoopDef>();
        void Square(double x, double y, double side, bool hole)
        {
            PointDef[] corners = [P(x, y, 0), P(x + side, y, 0), P(x + side, y + side, 0), P(x, y + side, 0)];
            if (hole) Array.Reverse(corners);
            loops.Add(Loop([.. corners.Select((c, i) => { edges.Add(Line(c, corners[(i + 1) % 4])); return Use(edges.Count - 1); })]));
        }

        Square(12, 0, 1, false); // apart from the others
        Square(0, 0, 10, false);
        Square(2, 2, 4, true);
        Square(3, 3, 1, false); // in that hole
        Square(6, 6, 2, true); // touches the other hole in a corner
        Square(8, 0, 2, true); // has two sides in common with the outline

        var mesh = Mesh(Solid([.. edges], Face(Plane(O, X, Y, Z), [.. loops])));

        mesh.Problems.Should().BeEmpty();
        mesh.Area().Should().BeApproximately(1 + 100 - 16 + 1 - 4 - 4, 1e-6);
        mesh.Volume().Should().BeApproximately(0, 1e-9);
    }

    /// <summary>With the 32 sides that a circle has otherwise, two that are not divided at the same places cross.</summary>
    [Fact]
    public void A_wall_thinner_than_the_drawing_is_close_is_drawn_more_closely()
    {
        PointDef Turned(double angle) => P(Math.Cos(angle), Math.Sin(angle), 0);
        var mesh = Mesh(Solid([Circle(O, 1), Circle(O, 0.998, Turned(0.1), Turned(0.1 + Math.PI / 2))], Face(Plane(O, X, Y, Z), Loop(Use(0)), Loop(Use(1, true)))));

        mesh.Problems.Should().BeEmpty();
        mesh.Area().Should().BeApproximately(Math.PI * (1 - 0.998 * 0.998), 0.0003);
    }

    /// <summary>Two rings of one cylinder, with nothing between them.</summary>
    [Fact]
    public void A_cylinder_can_be_in_two_parts()
    {
        var mesh = Mesh(Solid([.. new[] { 0, 1, 2, 3 }.Select(z => Circle(P(0, 0, z), 2))], Face(Cylinder(2), Loop(Use(2)), Loop(Use(1, true)), Loop(Use(0)), Loop(Use(3, true)))));

        mesh.Problems.Should().BeEmpty();
        mesh.Area().Should().BeApproximately(2 * Math.Tau * 2, 0.2);
    }

    /// <summary>Three windows, one above the other, that leave no straight way from rim to rim.</summary>
    [Fact]
    public void A_cylinder_can_have_windows_at_every_angle()
    {
        const double Wide = 2.5;
        PointDef At(double angle, double z) => P(2 * Math.Cos(angle), 2 * Math.Sin(angle), z);
        var edges = new List<PrimitiveDef> { Circle(O, 2), Circle(P(0, 0, 8), 2) };
        var loops = new List<LoopDef> { Loop(Use(0)), Loop(Use(1, true)) };
        for (var i = 0; i < 3; i++)
        {
            var (from, z, first) = (i * Math.Tau / 3, 1 + 2 * i, edges.Count);
            edges.AddRange([Arc(P(0, 0, z), 2, from, from + Wide), Line(At(from + Wide, z), At(from + Wide, z + 1)), Arc(P(0, 0, z + 1), 2, from, from + Wide), Line(At(from, z), At(from, z + 1))]);
            loops.Add(Loop(Use(first + 3), Use(first + 2), Use(first + 1, true), Use(first, true)));
        }

        var mesh = Mesh(Solid([.. edges], Face(Cylinder(2), [.. loops])));

        mesh.Problems.Should().BeEmpty();
        var area = 2 * (Math.Tau * 8 - 3 * Wide);
        mesh.Area().Should().BeApproximately(area, area * 0.01);
    }

    [Fact]
    public void A_boundary_that_crosses_itself_is_said()
    {
        PointDef[] corners = [P(0, 0, 0), P(2, 2, 0), P(2, 0, 0), P(0, 3, 0)];
        var mesh = Mesh(Solid([.. corners.Select((c, i) => Line(c, corners[(i + 1) % 4]))], Face(Plane(O, X, Y, Z), Loop(Use(0), Use(1), Use(2), Use(3)))));

        mesh.Rough.Should().Be(1);
        mesh.Problems.Should().ContainSingle().Which.Key.Should().Contain("crosses itself");
    }

    [Theory]
    [InlineData(8, 24, 0)]
    [InlineData(8.1, 24.2, 0)]
    [InlineData(9, 24, 1)]
    [InlineData(8, 30, 1)]
    public void A_drawing_without_the_size_that_Revit_measured_is_said(double volume, double area, int problems)
    {
        var mesh = ShapeMesher.Mesh(new GeometryBlob { Solids = { Cube() }, Summary = new GeometrySummary { Volume = volume, SurfaceArea = area } });

        mesh.IsOff.Should().Be(problems > 0);
        mesh.Problems.Should().HaveCount(problems);
    }

    /// <summary>Revit's equation of a ruled surface has no end along its lines, so a face can go past the curves.</summary>
    [Fact]
    public void A_ruled_face_can_go_past_the_curves_of_its_surface()
    {
        // From a curve at height 1 to one at height 2, and the face from 0 to 3.
        PrimitiveDef Curve(double z) => Spline([P(0, 0, z), P(1, 2, z), P(2, 0, z)]);
        var surface = Primitive("Autodesk.Revit.DB.RuledSurface", ("GetFirstProfileCurve", V(Curve(1))), ("GetSecondProfileCurve", V(Curve(2))));
        var mesh = Mesh(Solid([Curve(0), Line(P(2, 0, 0), P(2, 0, 3)), Curve(3), Line(P(0, 0, 0), P(0, 0, 3))], Face(surface, Loop(Use(0), Use(1), Use(2, true), Use(3, true)))));

        mesh.Problems.Should().BeEmpty();
        mesh.Vertices.Max(v => v.Z).Should().Be(3);
        // The length of the curve is 2.9579.
        mesh.Area().Should().BeApproximately(3 * 2.9579, 0.05);
    }

    [Fact]
    public void A_face_near_its_surface_is_drawn_between_its_edges()
    {
        PointDef[] corners = [P(2, 0, 0), P(0, 2, 0), P(0, 2, 3), P(2, 0, 3)];
        // Straight from corner to corner, where the cylinder bulges.
        var mesh = Mesh(Solid([.. corners.Select((c, i) => Line(c, corners[(i + 1) % 4]))], Face(Cylinder(2), Loop(Use(0), Use(1), Use(2), Use(3)))));

        mesh.Problems.Should().ContainSingle().Which.Key.Should().Contain("between its edges");
        mesh.Area().Should().BeApproximately(Math.Sqrt(8) * 3, 1e-6);
    }

    [Fact]
    public void The_volume_of_an_open_shell_is_not_compared()
    {
        var shell = Cube();
        shell.Kind = BRepKinds.OpenShell;

        ShapeMesher.Mesh(new GeometryBlob { Solids = { shell }, Summary = new GeometrySummary { Volume = 3, SurfaceArea = 24 } }).IsOff.Should().BeFalse();
        ShapeMesher.Mesh(new GeometryBlob { Solids = { shell }, Summary = new GeometrySummary { Volume = 3, SurfaceArea = 30 } }).IsOff.Should().BeTrue();
    }

    /// <summary>An arc that is one straight piece at first, beside a line that makes the shape large.</summary>
    [Fact]
    public void A_shape_without_the_measured_size_is_drawn_more_closely()
    {
        const double Half = 0.14;
        var (a, b, c) = (P(Math.Sin(-Half), Math.Cos(Half), 0), P(Math.Sin(Half), Math.Cos(Half), 0), P(0, Math.Cos(Half) - 0.005, 0));
        var solid = Solid([Arc(O, 1, Math.PI / 2 - Half, Math.PI / 2 + Half), Line(a, c), Line(c, b), Line(O, P(60, 0, 0))], Face(Plane(O, X, Y, Z), Loop(Use(0), Use(1), Use(2))));
        var area = (2 * Half - Math.Sin(2 * Half)) / 2 + Math.Sin(Half) * 0.005;

        Mesh(solid).Area().Should().BeLessThan(area / 2);
        var mesh = ShapeMesher.Mesh(new GeometryBlob { Solids = { solid }, Summary = new GeometrySummary { SurfaceArea = area } });

        mesh.IsOff.Should().BeFalse();
        mesh.Area().Should().BeApproximately(area, area * 0.1);
    }

    /// <summary>The rims have no point in common, so the side of the cylinder has to be cut open.</summary>
    [Fact]
    public void A_cylinder_between_two_whole_circles_is_closed()
    {
        var solid = Solid([Circle(O, 2), Circle(P(0, 0, 3), 2)],
            Face(Cylinder(2), Loop(Use(0)), Loop(Use(1, true))), Face(Plane(O, Y, X, Down), Loop(Use(0, true))), Face(Plane(P(0, 0, 3), X, Y, Z), Loop(Use(1))));

        Check(solid, Math.PI * 4 * 3);
        // Two for each of 64 sides, and 62 for each end: nothing on a straight side needs more.
        Mesh(solid).Triangles.Should().HaveCount(3 * (128 + 62 + 62));
    }

    [Fact]
    public void A_cylinder_with_a_seam_is_closed()
    {
        var solid = Solid([Circle(O, 2), Circle(P(0, 0, 3), 2), Line(P(2, 0, 0), P(2, 0, 3))],
            Face(Cylinder(2), Loop(Use(0), Use(2), Use(1, true), Use(2, true))), Face(Plane(O, Y, X, Down), Loop(Use(0, true))), Face(Plane(P(0, 0, 3), X, Y, Z), Loop(Use(1))));

        Check(solid, Math.PI * 4 * 3);
    }

    /// <summary>Wherever the window is, also over the place where the angle jumps.</summary>
    [Theory]
    [InlineData(-0.3)]
    [InlineData(0.4)]
    [InlineData(2.9)]
    [InlineData(5.5)]
    public void A_window_in_a_cylinder_is_left_out(double from)
    {
        const double Wide = 0.8;
        PointDef At(double angle, double z) => P(2 * Math.Cos(angle), 2 * Math.Sin(angle), z);
        var solid = Solid([Circle(O, 2), Circle(P(0, 0, 3), 2), Arc(P(0, 0, 1), 2, from, from + Wide), Line(At(from + Wide, 1), At(from + Wide, 2)), Arc(P(0, 0, 2), 2, from, from + Wide), Line(At(from, 1), At(from, 2))],
            Face(Cylinder(2), Loop(Use(0)), Loop(Use(1, true)), Loop(Use(5), Use(4), Use(3, true), Use(2, true))));

        var mesh = Mesh(solid);

        mesh.Problems.Should().BeEmpty();
        var area = 2 * (Math.Tau * 3 - Wide * 1);
        mesh.Area().Should().BeApproximately(area, area * 0.01);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_cone_goes_to_its_tip(bool seam)
    {
        // The tip is at the origin and the rim above it, as Revit's cone has it.
        var side = seam ? Loop(Use(0, true), Use(1, true), Use(1)) : Loop(Use(0, true));
        var solid = Solid([Circle(P(0, 0, 3), 3), Line(O, P(3, 0, 3))], Face(Cone(Math.PI / 4), side), Face(Plane(P(0, 0, 3), X, Y, Z), Loop(Use(0))));

        Check(solid, Math.PI * 9 * 3 / 3);
    }

    /// <summary>A part of a cone over more than half a turn, whose way back at the tip is longer than the way on.</summary>
    [Fact]
    public void Three_quarters_of_a_cone_are_closed()
    {
        var solid = Solid([Arc(P(0, 0, 3), 3, 0, 1.5 * Math.PI), Line(O, P(3, 0, 3)), Line(O, P(0, -3, 3)), Line(P(0, 0, 3), P(3, 0, 3)), Line(P(0, 0, 3), P(0, -3, 3)), Line(O, P(0, 0, 3))],
            Face(Cone(Math.PI / 4), Loop(Use(0, true), Use(1, true), Use(2))), Face(Plane(P(0, 0, 3), X, Y, Z), Loop(Use(0), Use(4, true), Use(3))),
            Face(Plane(O, X, Z, P(0, -1, 0)), Loop(Use(1), Use(3, true), Use(5, true))), Face(Plane(O, Y, Z, X), Loop(Use(5), Use(4), Use(2, true))));

        Check(solid, Math.PI * 9 * 3 / 3 * 0.75);
    }

    /// <summary>One circle bounds both parts of a sphere, and only the direction says which is meant.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_side_of_a_circle_on_a_sphere_that_the_face_is_on_is_drawn(bool larger)
    {
        // At height 1 on a sphere of radius 2: a cap of height 1, or the rest.
        var sphere = Revolved(Arc(O, 2, -Math.PI / 2, Math.PI / 2, X, Z));
        var rim = Math.Sqrt(3);
        var solid = Solid([Circle(P(0, 0, 1), rim)],
            Face(sphere, Loop(Use(0, larger))), Face(larger ? Plane(P(0, 0, 1), X, Y, Z) : Plane(P(0, 0, 1), Y, X, Down), Loop(Use(0, !larger))));
        // Turning the arc about Z by its own parameter gives a normal that points in or out by the frame alone.
        solid.Faces[0].OrientationMatchesSurface = true;

        var cap = Math.PI * 1 * (3 * 2 - 1) / 3;
        Check(solid, larger ? Math.PI * 32 / 3 - cap : cap);
    }

    /// <summary>A part of a ring, whose two ends are whole circles: the side goes round in its other parameter, and either way round fits.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void An_elbow_is_closed(bool larger)
    {
        var torus = Revolved(Circle(P(5, 0, 0), 1, X, Z));
        var solid = Solid([Circle(P(5, 0, 0), 1, X, Z), Circle(P(0, 5, 0), 1, Y, Z)],
            Face(torus, Loop(Use(0, !larger)), Loop(Use(1, larger))), Face(Plane(P(5, 0, 0), X, Z, P(0, larger ? 1 : -1, 0)), Loop(Use(0, larger))),
            Face(Plane(P(0, 5, 0), Z, Y, larger ? X : Left), Loop(Use(1, !larger))));

        Check(solid, Math.PI * (Math.PI / 2 * 5) * (larger ? 3 : 1));
    }

    public static TheoryData<string> Tops => new("nurbs, u first", "nurbs, v first", "hermite", "ruled", "ruled, turned");

    /// <summary>A block whose top is the arch 1 + x (1 - x), by every kind of curved surface that can say so.</summary>
    [Theory]
    [MemberData(nameof(Tops))]
    public void A_block_with_an_arched_top_is_closed(string top)
    {
        PointDef[] front = [P(0, 0, 1), P(0.5, 0, 1.5), P(1, 0, 1)], back = [P(0, 1, 1), P(0.5, 1, 1.5), P(1, 1, 1)];
        var (first, second) = top == "hermite" ? (Hermite(0), Hermite(1)) : (Spline(front), Spline(back));
        var surface = top switch
        {
            "nurbs, u first" => Nurbs(front.Zip(back, (a, b) => new[] { a, b }).SelectMany(p => p).ToArray()),
            "nurbs, v first" or "hermite" => Nurbs([.. front, .. back]),
            "ruled" => Primitive("Autodesk.Revit.DB.RuledSurface", ("GetFirstProfileCurve", V(first)), ("GetSecondProfileCurve", V(second))),
            _ => Primitive("Autodesk.Revit.DB.RuledSurface", ("GetFirstProfileCurve", V(first)), ("GetSecondProfileCurve", V(Spline([.. back.Reverse()]))))
        };
        PointDef a = O, b = X, c = P(1, 1, 0), d = Y, e = front[0], f = front[2], g = back[2], h = back[0];
        var solid = Solid([Line(a, b), Line(b, c), Line(c, d), Line(d, a), first, Line(f, g), second, Line(h, e), Line(a, e), Line(b, f), Line(c, g), Line(d, h)],
            Face(Plane(O, Y, X, Down), Loop(Use(3, true), Use(2, true), Use(1, true), Use(0, true))), Face(surface, Loop(Use(4), Use(5), Use(6, true), Use(7))),
            Face(Plane(O, X, Z, P(0, -1, 0)), Loop(Use(0), Use(9), Use(4, true), Use(8, true))), Face(Plane(b, Y, Z, X), Loop(Use(1), Use(10), Use(5, true), Use(9, true))),
            Face(Plane(c, Left, Z, Y), Loop(Use(2), Use(11), Use(6), Use(10, true))), Face(Plane(d, P(0, -1, 0), Z, Left), Loop(Use(3), Use(8), Use(7, true), Use(11, true))));

        Check(solid, 1 + 1 / 6.0);
    }

    /// <summary>The middle of a face can rise where its edges are straight.</summary>
    [Fact]
    public void A_bump_inside_straight_edges_is_drawn()
    {
        var points = new List<PointDef>();
        for (var i = 0; i < 3; i++) for (var j = 0; j < 3; j++) points.Add(P(i / 2.0, j / 2.0, i == 1 && j == 1 ? 2 : 0));
        var solid = Solid([Line(O, X), Line(X, P(1, 1, 0)), Line(P(1, 1, 0), Y), Line(Y, O)], Face(Nurbs([.. points], 2), Loop(Use(0), Use(1), Use(2), Use(3))));

        var mesh = Mesh(solid);

        mesh.Problems.Should().BeEmpty();
        // The middle point has the weight 2 u (1 - u) * 2 v (1 - v), at most 1/4.
        mesh.Vertices.Max(v => v.Z).Should().BeApproximately(0.5, 0.01);
        mesh.Normals.Should().OnlyContain(n => Math.Abs(n.Length - 1) < 1e-9 && n.Z > 0);
    }

    [Fact]
    public void An_unknown_surface_is_drawn_flat_and_said()
    {
        var solid = Cube();
        solid.Faces[1].Surface = Primitive("Another.Product.Blob");

        var mesh = Mesh(solid);

        mesh.Problems.Should().ContainSingle().Which.Key.Should().Contain("Another.Product.Blob");
        ShouldBeClosed(mesh, problems: 1);
        mesh.Volume().Should().BeApproximately(8, 1e-9);
    }

    [Fact]
    public void Triangles_that_the_capture_has_are_used_in_place_of_a_solid_that_does_not_build()
    {
        var solid = Cube();
        solid.Fallback = Triangle();

        var mesh = Mesh(solid);

        mesh.Triangles.Should().HaveCount(3);
        mesh.Lines.Should().HaveCount(3);
    }

    /// <summary>The fixture has every kind of value and no real shape, and none of it may stop the preview.</summary>
    [Fact]
    public void Nonsense_is_counted_and_does_not_throw()
    {
        Mesh(EveryKind()).Problems.Should().NotBeEmpty();
        Mesh(Ring(5)).Problems.Should().NotBeEmpty();
        var broken = Cube();
        broken.Edges.RemoveAt(0);
        broken.Faces[2].Loops.Clear();
        broken.Faces[3].Surface = null;
        Mesh(broken).Problems.Should().NotBeEmpty();
    }

    [Fact]
    public void A_summary_has_nothing_to_draw()
    {
        ShapeMesher.CanDraw(new GeometryBlob { Summary = new GeometrySummary() }).Should().BeFalse();
        ShapeMesher.CanDraw(new GeometryBlob { Solids = { Cube() } }).Should().BeTrue();
    }

    // ---- shapes ----

    private static BRepDef Solid(PrimitiveDef[] edges, params FaceDef[] faces) =>
        new() { Kind = BRepKinds.Solid, Edges = edges.Select((c, i) => new EdgeDef { Id = i, Curve = c }).ToList(), Faces = [.. faces] };

    private static PrimitiveDef Circle(PointDef center, double radius, PointDef? x = null, PointDef? y = null) => Arc(center, radius, 0, Math.Tau, x, y);

    private static PrimitiveDef Arc(PointDef center, double radius, double from, double to, PointDef? x = null, PointDef? y = null) => Primitive("Autodesk.Revit.DB.Arc",
        ("Center", V(center)), ("Radius", V(radius)), ("XDirection", V(x ?? X)), ("YDirection", V(y ?? Y)), ("GetEndParameter", Indexed(V(from), V(to))));

    private static PrimitiveDef Cylinder(double radius) => Primitive("Autodesk.Revit.DB.CylindricalSurface",
        ("Origin", V(O)), ("Axis", V(Z)), ("XDir", V(X)), ("YDir", V(Y)), ("Radius", V(radius)));

    private static PrimitiveDef Cone(double half) => Primitive("Autodesk.Revit.DB.ConicalSurface",
        ("Origin", V(O)), ("Axis", V(Z)), ("XDir", V(X)), ("YDir", V(Y)), ("HalfAngle", V(half)));

    private static PrimitiveDef Revolved(PrimitiveDef profile) => Primitive("Autodesk.Revit.DB.RevolvedSurface",
        ("Origin", V(O)), ("Axis", V(Z)), ("GetProfileCurveInWorldCoordinates", V(profile)));

    private static PrimitiveDef Spline(PointDef[] points) => Primitive("Autodesk.Revit.DB.NurbSpline",
        ("Degree", ValueNode.FromInteger(2)), ("CtrlPoints", V(points)), ("Knots", V(0, 0, 0, 1, 1, 1)), ("Weights", V(1, 1, 1)));

    private static PrimitiveDef Hermite(double y) => Primitive("Autodesk.Revit.DB.HermiteSpline",
        ("ControlPoints", V(P(0, y, 1), P(1, y, 1))), ("Tangents", V(P(1, 0, 1), P(1, 0, -1))), ("Parameters", V(0, 1)));

    private static PrimitiveDef Nurbs(PointDef[] points, int degreeV = 1) => Primitive("Autodesk.Revit.DB.HermiteSurface",
        ("GetNurbsSurfaceDataForSurface", ValueNode.FromObject("Autodesk.Revit.DB.NurbsSurfaceData", new Dictionary<string, ValueNode>
        {
            ["DegreeU"] = ValueNode.FromInteger(2), ["DegreeV"] = ValueNode.FromInteger(degreeV), ["GetKnotsU"] = V(0, 0, 0, 1, 1, 1),
            ["GetKnotsV"] = degreeV == 1 ? V(0, 0, 1, 1) : V(0, 0, 0, 1, 1, 1), ["GetControlPoints"] = V(points)
        })));

    // ---- checks ----

    private static ShapeMesh Mesh(BRepDef solid) => ShapeMesher.Mesh(new GeometryBlob { Solids = { solid } });

    private static void Check(BRepDef solid, double volume)
    {
        var mesh = Mesh(solid);
        ShouldBeClosed(mesh);
        mesh.Volume().Should().BeApproximately(volume, volume * 0.015);
    }

    /// <summary>Every side of a triangle has another triangle on it that runs the other way, and every normal agrees with its triangles.</summary>
    private static void ShouldBeClosed(ShapeMesh mesh, int problems = 0)
    {
        mesh.Problems.Should().HaveCount(problems);
        var away = 0;
        var sides = new Dictionary<((double, double, double), (double, double, double)), int>();
        for (var i = 0; i < mesh.Triangles.Count; i += 3)
        {
            var corners = mesh.Triangles.Skip(i).Take(3).ToArray();
            var points = corners.Select(c => mesh.Vertices[c]).ToArray();
            var normal = (points[1] - points[0]).Cross(points[2] - points[0]).Unit();
            if (!corners.All(c => mesh.Normals[c].Dot(normal) > 0.5)) away++;
            for (var j = 0; j < 3; j++)
            {
                var (a, b) = (Key(points[j]), Key(points[(j + 1) % 3]));
                sides[(a, b)] = sides.GetValueOrDefault((a, b)) + 1;
                sides[(b, a)] = sides.GetValueOrDefault((b, a)) - 1;
            }
        }

        away.Should().Be(0);
        sides.Where(s => s.Value != 0).Should().BeEmpty();

        static (double, double, double) Key(Vec p) => (Math.Round(p.X, 5) + 0.0, Math.Round(p.Y, 5) + 0.0, Math.Round(p.Z, 5) + 0.0);
    }
}
