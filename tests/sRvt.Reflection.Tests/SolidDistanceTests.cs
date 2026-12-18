using System;
using Autodesk.Revit.DB;
using sRvt.Geometry;

namespace sRvt.Reflection.Tests;

public class SolidDistanceTests
{
    private sealed class OtherRevitException : Exception;

    /// <summary>One edge, and one face for every change.</summary>
    private static Solid Plate(params Action<Face>[] changes)
    {
        var solid = new Solid { Edges = { new Edge(new Curve()) } };
        foreach (var change in changes)
        {
            var face = new Face();
            change(face);
            solid.Faces.Add(face);
        }

        return solid;
    }

    private static double Distance(Solid b)
    {
        var a = Plate(_ => { });
        var distance = SolidDistance.Between(a, b);
        SolidDistance.Between(b, a).Should().Be(distance);
        return distance;
    }

    [Fact]
    public void The_furthest_sampled_point_counts()
    {
        Distance(Plate(_ => { })).Should().Be(0);
        Distance(Plate(f => f.OnEvaluate = at => new XYZ(at.U, at.V, at.U >= 7 ? 0.25 : 0))).Should().Be(0.25);
    }

    [Fact]
    public void A_point_that_measures_not_a_number_makes_it_unmeasurable() =>
        Distance(Plate(f => f.OnEvaluate = at => new XYZ(at.U, at.V, at.U.Equals(3) ? double.NaN : 0))).Should().Be(double.PositiveInfinity);

    [Fact]
    public void Any_exception_makes_it_unmeasurable()
    {
        Distance(Plate(f => f.OnProject = _ => throw new OtherRevitException())).Should().Be(double.PositiveInfinity);
        Distance(Plate(f => f.OnEvaluate = _ => throw new OtherRevitException())).Should().Be(double.PositiveInfinity);

        var edge = new Edge(new Curve { OnDistance = _ => throw new OtherRevitException() });
        Distance(new Solid { Edges = { edge }, Faces = { new Face { OnProject = _ => null } } }).Should().Be(double.PositiveInfinity);
    }

    [Fact]
    public void Another_face_may_still_be_measured_to() =>
        Distance(Plate(f => f.OnProject = _ => throw new OtherRevitException(), _ => { })).Should().Be(0);

    [Fact]
    public void A_face_without_a_point_to_sample_makes_it_unmeasurable() =>
        Distance(Plate(_ => { }, f => f.OnIsInside = _ => false)).Should().Be(double.PositiveInfinity);
}
