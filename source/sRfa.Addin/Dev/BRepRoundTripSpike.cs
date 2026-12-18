using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.Attributes;
using Autodesk.Revit.DB;
using Nice3point.Revit.Toolkit.External;

namespace sRfa.Addin.Dev;

/// <summary>
/// Spike 0.3 of docs\PROJECT-CAPTURE-PLAN.md: can every solid in the active document be read into
/// an exact, data-only B-rep and rebuilt through <see cref="BRepBuilder"/> with the same volume and
/// area, and is the canonical form of that B-rep byte-stable across two reads? Report goes to
/// <c>%LOCALAPPDATA%\sRfa\brep-spike.txt</c>.
/// </summary>
/// <remarks>
/// <para>
/// <b>No transaction and no model change.</b> <see cref="BRepBuilder.GetResult()"/> returns the
/// built <see cref="GeometryObject"/> directly (XML docs: "Get the Geometry object built by this
/// BRepBuilder"; the only precondition is <see cref="BRepBuilder.Finish"/> returning Success), so a
/// rebuilt solid is compared in memory and never inserted.
/// </para>
/// <para>
/// The in-memory B-rep deliberately holds <b>data, not Revit objects</b>: curves are reduced to their
/// defining numbers and recreated (<c>Line.CreateBound</c>, <c>Arc.Create</c>,
/// <c>Ellipse.CreateCurve</c>, <c>NurbSpline.CreateCurve</c>), surfaces likewise. That is the point
/// of the spike - a rebuild from the original <see cref="Surface"/> objects would prove nothing about
/// a serialized form. The one exception is a curve kind with no data path here
/// (<c>CylindricalHelix</c>, anything unknown), which is carried as a clone and counted as
/// "passthrough" so it cannot pass silently.
/// </para>
/// <para>
/// Development-only, never on the ribbon, and headless: no dialogs, it overwrites its output.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class BRepRoundTripSpike : ExternalCommand
{
    private const double RelativeTolerance = 1e-6;
    private const int DetailLineCap = 400;

    public static string ReportPath => Path.Combine(DefaultDirectory, "brep-spike.txt");

    /// <summary>One line per run, so canonical hashes can be compared across Revit sessions.</summary>
    public static string HashLogPath => Path.Combine(DefaultDirectory, "brep-spike-hashes.txt");

    private static string DefaultDirectory =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "sRfa");

    public override void Execute()
    {
        Document? doc = Application.ActiveUIDocument?.Document;
        if (doc is null)
        {
            Result = Autodesk.Revit.UI.Result.Failed;
            ErrorMessage = "No active document.";
            return;
        }

        var report = new StringBuilder();
        var stats = new Stats();
        string summary;

        try
        {
            report.AppendLine("=== BREP ROUND-TRIP SPIKE ===");
            report.AppendLine("title    : " + doc.Title);
            report.AppendLine("path     : " + doc.PathName);
            report.AppendLine("family   : " + doc.IsFamilyDocument);
            report.AppendLine("revit    : " + doc.Application.VersionNumber);
            report.AppendLine("captured : " + DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
            report.AppendLine("tolerance: relative " + RelativeTolerance.ToString("R", CultureInfo.InvariantCulture));
            report.AppendLine();

            List<SolidRecord> first = CollectSolids(doc, stats, countStats: true);
            List<SolidRecord> second = CollectSolids(doc, stats, countStats: false);

            report.AppendLine("--- per solid (element | path | faces | edges | outcome | dVol | dArea) ---");
            int detail = 0;
            foreach (SolidRecord record in first)
            {
                RoundTrip(record, stats);
                if (detail++ < DetailLineCap || !record.Passed)
                {
                    report.AppendLine(record.DetailLine());
                }
            }

            report.AppendLine();
            WriteDeterminism(first, second, stats, report);
            WriteStats(stats, report);

            string aggregate = Sha256(string.Join("\n", first.Select(r => r.CanonicalHash)));
            report.AppendLine("aggregate canonical sha256: " + aggregate);
            AppendHashLog(doc, first.Count, aggregate);

            summary =
                $"brep-spike: solids={stats.Solids} rebuilt={stats.RebuiltOk} " +
                $"withinTol={stats.WithinTolerance} unsupportedFaces={stats.UnsupportedFaces} " +
                $"deterministic={(stats.CanonicalMismatches == 0 && first.Count == second.Count ? "yes" : "NO")} " +
                $"-> {ReportPath}";
        }
        catch (Exception ex)
        {
            report.AppendLine();
            report.AppendLine("SPIKE ABORTED: " + ex.GetType().Name + ": " + ex.Message);
            report.AppendLine(ex.StackTrace);
            summary = "brep-spike ABORTED: " + ex.GetType().Name + ": " + ex.Message;
            Result = Autodesk.Revit.UI.Result.Failed;
        }

        Directory.CreateDirectory(DefaultDirectory);
        File.WriteAllText(ReportPath, report.ToString());

        // ErrorMessage is the only string channel an ExternalCommand has back to its caller (the
        // harness relays it as "message"); capped at 1023 characters, so keep it to one line.
        ErrorMessage = summary.Length > 1000 ? summary.Substring(0, 1000) : summary;
    }

    // ---------------------------------------------------------------- collection

    private static List<SolidRecord> CollectSolids(Document doc, Stats stats, bool countStats)
    {
        var options = new Options { DetailLevel = ViewDetailLevel.Fine, ComputeReferences = false };
        var records = new List<SolidRecord>();

        foreach (Element element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
        {
            GeometryElement? geometry;
            try
            {
                geometry = element.get_Geometry(options);
            }
            catch (Exception ex)
            {
                if (countStats)
                {
                    stats.Exception("geometry", ex);
                }

                continue;
            }

            if (geometry is null)
            {
                continue;
            }

            Walk(geometry, element.Id.ToString(), "g", records, stats, countStats);
        }

        return records;
    }

    private static void Walk(
        GeometryElement geometry, string elementId, string path, List<SolidRecord> records, Stats stats,
        bool countStats)
    {
        int index = 0;
        foreach (GeometryObject obj in geometry)
        {
            string here = path + "/" + index.ToString(CultureInfo.InvariantCulture);
            index++;

            if (obj is GeometryInstance instance)
            {
                GeometryElement? nested = instance.GetInstanceGeometry();
                if (nested is not null)
                {
                    Walk(nested, elementId, here + "i", records, stats, countStats);
                }

                continue;
            }

            if (obj is not Solid solid)
            {
                continue;
            }

            if (solid.Faces.Size == 0)
            {
                if (countStats)
                {
                    stats.EmptySolids++;
                }

                continue;
            }

            var record = new SolidRecord(elementId, here, solid);
            try
            {
                record.BRep = BRepReader.Read(solid, countStats ? stats : null);
                record.Canonical = BRepWriter.Serialize(record.BRep, canonical: true, out int ties);
                record.Raw = BRepWriter.Serialize(record.BRep, canonical: false, out _);
                record.CanonicalHash = Sha256(record.Canonical);
                if (countStats)
                {
                    stats.SortTies += ties;
                }
            }
            catch (Exception ex)
            {
                record.Failure = "read: " + ex.GetType().Name + ": " + ex.Message;
                if (countStats)
                {
                    stats.Exception("read", ex);
                }
            }

            records.Add(record);
        }
    }

    // ---------------------------------------------------------------- rebuild + compare

    private static void RoundTrip(SolidRecord record, Stats stats)
    {
        stats.Solids++;
        if (record.BRep is null)
        {
            return;
        }

        int unsupported = record.BRep.Faces.Count(f => f.Surface.Kind == SurfaceKind.Unsupported);
        if (unsupported > 0)
        {
            record.Failure = $"not rebuildable: {unsupported} unsupported face(s)";
            stats.NotRebuildable++;
            return;
        }

        try
        {
            var builder = new BRepBuilder(BRepType.Solid);
            var edgeIds = new List<BRepBuilderGeometryId>();
            foreach (EdgeData edge in record.BRep.Edges)
            {
                Curve edgeCurve = CurveCodec.Rebuild(edge.Curve);
                edgeIds.Add(builder.AddEdge(BRepBuilderEdgeGeometry.Create(edgeCurve)));
            }

            foreach (FaceData face in record.BRep.Faces)
            {
                BRepBuilderSurfaceGeometry surface = SurfaceCodec.Rebuild(face.Surface, stats);
                BRepBuilderGeometryId faceId = builder.AddFace(surface, !face.OrientationMatchesSurface);
                foreach (List<CoEdgeData> loop in face.Loops)
                {
                    BRepBuilderGeometryId loopId = builder.AddLoop(faceId);
                    foreach (CoEdgeData coEdge in loop)
                    {
                        builder.AddCoEdge(loopId, edgeIds[coEdge.Edge], coEdge.Reversed);
                    }

                    builder.FinishLoop(loopId);
                }

                builder.FinishFace(faceId);
            }

            BRepBuilderOutcome outcome = builder.Finish();
            record.Outcome = outcome.ToString();
            stats.Count(stats.Outcomes, outcome.ToString());

            if (outcome != BRepBuilderOutcome.Success || !builder.IsResultAvailable())
            {
                record.Failure = "builder outcome " + outcome;
                return;
            }

            GeometryObject built = builder.GetResult();
            if (built is not Solid rebuilt)
            {
                record.Failure = "GetResult returned " + built?.GetType().Name;
                return;
            }

            stats.RebuiltOk++;
            record.VolumeDelta = Relative(rebuilt.Volume, record.OriginalVolume);
            record.AreaDelta = Relative(rebuilt.SurfaceArea, record.OriginalArea);
            record.Passed = record.VolumeDelta <= RelativeTolerance && record.AreaDelta <= RelativeTolerance;
            if (record.Passed)
            {
                stats.WithinTolerance++;
            }
        }
        catch (Exception ex)
        {
            record.Failure = "rebuild: " + ex.GetType().Name + ": " + ex.Message;
            stats.Exception("rebuild", ex);
        }
    }

    private static double Relative(double actual, double expected) =>
        Math.Abs(actual - expected) / Math.Max(Math.Abs(expected), 1e-12);

    // ---------------------------------------------------------------- report

    private static void WriteDeterminism(
        List<SolidRecord> first, List<SolidRecord> second, Stats stats, StringBuilder report)
    {
        report.AppendLine("--- determinism (two independent reads) ---");
        report.AppendLine("solids read 1/2       : " + first.Count + " / " + second.Count);

        int rawMismatches = 0;
        for (int i = 0; i < Math.Min(first.Count, second.Count); i++)
        {
            SolidRecord a = first[i];
            SolidRecord b = second[i];
            if (!string.Equals(a.Canonical, b.Canonical, StringComparison.Ordinal))
            {
                stats.CanonicalMismatches++;
                report.AppendLine($"  canonical MISMATCH at {a.ElementId} {a.Path} vs {b.ElementId} {b.Path}");
            }

            if (!string.Equals(a.Raw, b.Raw, StringComparison.Ordinal))
            {
                rawMismatches++;
            }
        }

        report.AppendLine("canonical mismatches  : " + stats.CanonicalMismatches);
        report.AppendLine("raw-order mismatches  : " + rawMismatches + "  (Revit's own face/edge order; informational)");
        report.AppendLine("face sort-key ties    : " + stats.SortTies + "  (ties make canonical order depend on read order)");
        report.AppendLine();
    }

    private static void WriteStats(Stats stats, StringBuilder report)
    {
        report.AppendLine("--- totals ---");
        report.AppendLine("solids                : " + stats.Solids);
        report.AppendLine("empty solids skipped  : " + stats.EmptySolids);
        report.AppendLine("not rebuildable       : " + stats.NotRebuildable);
        report.AppendLine("rebuilt (Solid)       : " + stats.RebuiltOk);
        report.AppendLine("within tolerance      : " + stats.WithinTolerance);
        report.AppendLine("unsupported faces     : " + stats.UnsupportedFaces);
        report.AppendLine("following-face misses : " + stats.FollowingFaceMismatches +
                          "  (AsCurveFollowingFace start != co-edge start implied by IsFlippedOnFace)");
        report.AppendLine("curve rebuild misses  : " + stats.CurveRebuildMismatches + "  (endpoint drift > 1e-9 ft)");
        report.AppendLine();
        WriteCounts("faces by surface type (read)", stats.FacesBySurface, report);
        WriteCounts("unsupported faces by Revit type", stats.UnsupportedBySurface, report);
        WriteCounts("edges by curve kind (read)", stats.EdgesByCurve, report);
        WriteCounts("surface rebuild route", stats.SurfaceRoutes, report);
        WriteCounts("BRepBuilder.Finish outcome", stats.Outcomes, report);
        WriteCounts("exceptions (stage:type)", stats.Exceptions, report);
    }

    private static void WriteCounts(string title, Dictionary<string, int> counts, StringBuilder report)
    {
        report.AppendLine(title + ":");
        if (counts.Count == 0)
        {
            report.AppendLine("  (none)");
        }

        foreach (KeyValuePair<string, int> pair in counts.OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            report.AppendLine("  " + pair.Key + " = " + pair.Value);
        }

        report.AppendLine();
    }

    private static void AppendHashLog(Document doc, int solids, string aggregate)
    {
        Directory.CreateDirectory(DefaultDirectory);
        File.AppendAllText(HashLogPath,
            DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture) + "\t" +
            doc.Application.VersionNumber + "\t" + doc.Title + "\tsolids=" + solids + "\t" + aggregate +
            Environment.NewLine);
    }

    private static string Sha256(string text)
    {
        using var sha = SHA256.Create();
        byte[] hash = sha.ComputeHash(Encoding.UTF8.GetBytes(text));
        return string.Concat(hash.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
    }

    // ================================================================ in-memory B-rep

    private enum SurfaceKind
    {
        Plane,
        Cylinder,
        Cone,
        Revolved,
        Ruled,
        Nurbs,
        Unsupported,
    }

    private sealed class CurveData
    {
        public string Kind = "";
        public XYZ[] Points = Array.Empty<XYZ>();
        public double[] Numbers = Array.Empty<double>();
        public double[] Knots = Array.Empty<double>();
        public double[] Weights = Array.Empty<double>();
        public int Degree;
        public Curve? Passthrough;
        public XYZ Start = XYZ.Zero;
        public XYZ End = XYZ.Zero;
    }

    private sealed class NurbsData
    {
        public int DegreeU;
        public int DegreeV;
        public bool Rational;
        public bool Reverse;
        public double[] KnotsU = Array.Empty<double>();
        public double[] KnotsV = Array.Empty<double>();
        public XYZ[] ControlPoints = Array.Empty<XYZ>();
        public double[] Weights = Array.Empty<double>();
    }

    private sealed class SurfaceData
    {
        public SurfaceKind Kind;
        public string RevitType = "";
        public XYZ Origin = XYZ.Zero;
        public XYZ BasisX = XYZ.BasisX;
        public XYZ BasisY = XYZ.BasisY;
        public XYZ BasisZ = XYZ.BasisZ;
        public double Radius;
        public double HalfAngle;
        public CurveData? Profile;
        public CurveData? Rail1;
        public CurveData? Rail2;
        public XYZ? Point1;
        public XYZ? Point2;
        public NurbsData? Nurbs;
        public int Triangles;
    }

    // Not a record struct: positional records need IsExternalInit, which net48 lacks.
    private readonly struct CoEdgeData
    {
        public CoEdgeData(int edge, bool reversed)
        {
            Edge = edge;
            Reversed = reversed;
        }

        public int Edge { get; }
        public bool Reversed { get; }
    }

    private sealed class EdgeData
    {
        public CurveData Curve = new();
    }

    private sealed class FaceData
    {
        public SurfaceData Surface = new();
        public bool OrientationMatchesSurface;
        public double Area;
        public List<List<CoEdgeData>> Loops = new();
    }

    private sealed class BRepData
    {
        public List<EdgeData> Edges = new();
        public List<FaceData> Faces = new();
    }

    // ================================================================ read

    private static class BRepReader
    {
        public static BRepData Read(Solid solid, Stats? stats)
        {
            var brep = new BRepData();
            var edgeIndex = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (Face face in solid.Faces)
            {
                var faceData = new FaceData
                {
                    Surface = SurfaceCodec.Read(face, stats),
                    OrientationMatchesSurface = face.OrientationMatchesSurfaceOrientation,
                    Area = face.Area,
                };

                foreach (EdgeArray loop in face.EdgeLoops)
                {
                    var coEdges = new List<CoEdgeData>();
                    foreach (Edge edge in loop)
                    {
                        Curve parametric = edge.AsCurve();
                        string key = EdgeKey(parametric);
                        if (!edgeIndex.TryGetValue(key, out int index))
                        {
                            index = brep.Edges.Count;
                            edgeIndex.Add(key, index);
                            CurveData curve = CurveCodec.Read(parametric, stats);
                            brep.Edges.Add(new EdgeData { Curve = curve });
                            stats?.Count(stats.EdgesByCurve, curve.Kind);
                        }

                        bool reversed = edge.IsFlippedOnFace(face);
                        coEdges.Add(new CoEdgeData(index, reversed));

                        if (stats is not null)
                        {
                            XYZ expected = reversed ? parametric.GetEndPoint(1) : parametric.GetEndPoint(0);
                            XYZ following = edge.AsCurveFollowingFace(face).GetEndPoint(0);
                            if (following.DistanceTo(expected) > 1e-9)
                            {
                                stats.FollowingFaceMismatches++;
                            }
                        }
                    }

                    faceData.Loops.Add(coEdges);
                }

                brep.Faces.Add(faceData);
            }

            return brep;
        }

        /// <summary>
        /// Identity of an edge across the two faces that use it. Revit hands out a fresh wrapper per
        /// access, so reference equality is not usable; the parametric curve is the same from either
        /// face, and start/mid/end at 1e-9 ft cannot collide for distinct edges of a valid solid.
        /// </summary>
        private static string EdgeKey(Curve curve) =>
            Key(curve.GetEndPoint(0)) + "|" + Key(curve.Evaluate(0.5, true)) + "|" + Key(curve.GetEndPoint(1));

        private static string Key(XYZ p) =>
            string.Join(",",
                Math.Round(p.X, 9).ToString("R", CultureInfo.InvariantCulture),
                Math.Round(p.Y, 9).ToString("R", CultureInfo.InvariantCulture),
                Math.Round(p.Z, 9).ToString("R", CultureInfo.InvariantCulture));
    }

    private static class SurfaceCodec
    {
        public static SurfaceData Read(Face face, Stats? stats)
        {
            Surface surface = face.GetSurface();
            var data = new SurfaceData { RevitType = surface.GetType().Name };

            switch (surface)
            {
                case Plane plane:
                    data.Kind = SurfaceKind.Plane;
                    data.Origin = plane.Origin;
                    data.BasisX = plane.XVec;
                    data.BasisY = plane.YVec;
                    data.BasisZ = plane.Normal;
                    break;

                case CylindricalSurface cylinder:
                    data.Kind = SurfaceKind.Cylinder;
                    data.Origin = cylinder.Origin;
                    data.BasisX = cylinder.XDir;
                    data.BasisY = cylinder.YDir;
                    data.BasisZ = cylinder.Axis;
                    data.Radius = cylinder.Radius;
                    break;

                case ConicalSurface cone:
                    data.Kind = SurfaceKind.Cone;
                    data.Origin = cone.Origin;
                    data.BasisX = cone.XDir;
                    data.BasisY = cone.YDir;
                    data.BasisZ = cone.Axis;
                    data.HalfAngle = cone.HalfAngle;
                    break;

                case RevolvedSurface revolved:
                    data.Kind = SurfaceKind.Revolved;
                    data.Origin = revolved.Origin;
                    data.BasisX = revolved.XDir;
                    data.BasisY = revolved.YDir;
                    data.BasisZ = revolved.Axis;
                    // World coordinates: RevolvedSurface.Create(Frame, Curve) documents the profile
                    // as lying "on the xz plane of the frame", which reads as world space. If the
                    // rebuild disagrees, the volume delta will say so.
                    data.Profile = CurveCodec.Read(revolved.GetProfileCurveInWorldCoordinates(), null);
                    break;

                case RuledSurface ruled:
                    data.Kind = SurfaceKind.Ruled;
                    if (ruled.HasFirstProfilePoint())
                    {
                        data.Point1 = ruled.GetFirstProfilePoint();
                    }
                    else
                    {
                        data.Rail1 = CurveCodec.Read(ruled.GetFirstProfileCurve(), null);
                    }

                    if (ruled.HasSecondProfilePoint())
                    {
                        data.Point2 = ruled.GetSecondProfilePoint();
                    }
                    else
                    {
                        data.Rail2 = CurveCodec.Read(ruled.GetSecondProfileCurve(), null);
                    }

                    // Also carry the NURBS form, so a ruled surface BRepBuilder will not accept
                    // analytically can still be rebuilt exactly.
                    data.Nurbs = TryNurbs(surface, stats);
                    break;

                case HermiteSurface:
                    // No point/tangent accessors exist on HermiteSurface; the NURBS conversion is
                    // the only exact read path. Failure falls to Unsupported below.
                    data.Nurbs = TryNurbs(surface, stats);
                    data.Kind = data.Nurbs is null ? SurfaceKind.Unsupported : SurfaceKind.Nurbs;
                    break;

                default:
                    data.Kind = SurfaceKind.Unsupported;
                    break;
            }

            if (data.Kind == SurfaceKind.Unsupported)
            {
                // What the capture would fall back to: the tessellation.
                data.Triangles = face.Triangulate().NumTriangles;
                if (stats is not null)
                {
                    stats.UnsupportedFaces++;
                    stats.Count(stats.UnsupportedBySurface, data.RevitType);
                }
            }

            stats?.Count(stats.FacesBySurface, data.RevitType);
            return data;
        }

        private static NurbsData? TryNurbs(Surface surface, Stats? stats)
        {
            try
            {
                NurbsSurfaceData nurbs = ExportUtils.GetNurbsSurfaceDataForSurface(surface);
                return new NurbsData
                {
                    DegreeU = nurbs.DegreeU,
                    DegreeV = nurbs.DegreeV,
                    Rational = nurbs.IsRational,
                    Reverse = nurbs.ReverseOrientation,
                    KnotsU = nurbs.GetKnotsU().ToArray(),
                    KnotsV = nurbs.GetKnotsV().ToArray(),
                    ControlPoints = nurbs.GetControlPoints().ToArray(),
                    Weights = nurbs.GetWeights().ToArray(),
                };
            }
            catch (Exception ex)
            {
                stats?.Exception("nurbs-read", ex);
                return null;
            }
        }

        public static BRepBuilderSurfaceGeometry Rebuild(SurfaceData data, Stats stats)
        {
            Frame Frame() => new Frame(data.Origin, data.BasisX, data.BasisY, data.BasisZ);

            Surface? analytic = data.Kind switch
            {
                SurfaceKind.Plane => Plane.Create(Frame()),
                SurfaceKind.Cylinder => CylindricalSurface.Create(Frame(), data.Radius),
                SurfaceKind.Cone => ConicalSurface.Create(Frame(), data.HalfAngle),
                SurfaceKind.Revolved => RevolvedSurface.Create(Frame(), CurveCodec.Rebuild(data.Profile!)),
                SurfaceKind.Ruled => RebuildRuled(data),
                _ => null,
            };

            if (analytic is not null && BRepBuilder.IsPermittedSurfaceType(analytic))
            {
                stats.Count(stats.SurfaceRoutes, data.Kind + "->analytic:" + analytic.GetType().Name);
                return BRepBuilderSurfaceGeometry.Create(analytic, null);
            }

            if (data.Nurbs is { } n)
            {
                stats.Count(stats.SurfaceRoutes, data.Kind + "->nurbs");
                return n.Rational
                    ? BRepBuilderSurfaceGeometry.CreateNURBSSurface(
                        n.DegreeU, n.DegreeV, n.KnotsU, n.KnotsV, n.ControlPoints, n.Weights, n.Reverse, null)
                    : BRepBuilderSurfaceGeometry.CreateNURBSSurface(
                        n.DegreeU, n.DegreeV, n.KnotsU, n.KnotsV, n.ControlPoints, n.Reverse, null);
            }

            stats.Count(stats.SurfaceRoutes, data.Kind + "->none");
            throw new InvalidOperationException(
                $"No rebuild route for {data.RevitType} (analytic {analytic?.GetType().Name ?? "null"} not permitted, no NURBS)");
        }

        private static Surface RebuildRuled(SurfaceData data)
        {
            if (data.Rail1 is not null && data.Rail2 is not null)
            {
                return RuledSurface.Create(CurveCodec.Rebuild(data.Rail1), CurveCodec.Rebuild(data.Rail2));
            }

            // Create(Curve, XYZ) only exists curve-first; a point-first original is rebuilt with its
            // rails swapped, which may flip parameterisation. Counted via the route string.
            if (data.Rail1 is not null && data.Point2 is not null)
            {
                return RuledSurface.Create(CurveCodec.Rebuild(data.Rail1), data.Point2);
            }

            if (data.Rail2 is not null && data.Point1 is not null)
            {
                return RuledSurface.Create(CurveCodec.Rebuild(data.Rail2), data.Point1);
            }

            throw new InvalidOperationException("Ruled surface with two point profiles.");
        }
    }

    private static class CurveCodec
    {
        public static CurveData Read(Curve curve, Stats? stats)
        {
            var data = new CurveData { Start = curve.GetEndPoint(0), End = curve.GetEndPoint(1) };

            switch (curve)
            {
                case Line:
                    data.Kind = "Line";
                    data.Points = new[] { data.Start, data.End };
                    break;

                case Arc arc:
                {
                    // Angles from the endpoints in the arc's own X/Y frame (the arc is
                    // C + r(cos t X + sin t Y)), rather than trusting raw parameters' units.
                    XYZ c = arc.Center;
                    XYZ x = arc.XDirection;
                    XYZ y = arc.YDirection;
                    double a0 = Angle(data.Start - c, x, y);
                    double a1 = Angle(data.End - c, x, y);
                    while (a1 <= a0 + 1e-12)
                    {
                        a1 += 2 * Math.PI;
                    }

                    data.Kind = "Arc";
                    data.Points = new[] { c, x, y };
                    data.Numbers = new[] { arc.Radius, a0, a1 };
                    break;
                }

                case Ellipse ellipse:
                    data.Kind = "Ellipse";
                    data.Points = new[] { ellipse.Center, ellipse.XDirection, ellipse.YDirection };
                    data.Numbers = new[]
                    {
                        ellipse.RadiusX, ellipse.RadiusY, curve.GetEndParameter(0), curve.GetEndParameter(1),
                    };
                    break;

                case NurbSpline nurbs:
                    ReadNurbs(nurbs, data);
                    data.Kind = "NurbSpline";
                    break;

                case HermiteSpline hermite:
                    // PHASE-4: Hermite knot data is not a creation argument; carry the NURBS form.
                    ReadNurbs(NurbSpline.Create(hermite), data);
                    data.Kind = "HermiteAsNurbs";
                    break;

                default:
                    data.Kind = "Passthrough:" + curve.GetType().Name;
                    data.Passthrough = curve.Clone();
                    break;
            }

            if (stats is not null)
            {
                Curve rebuilt = Rebuild(data);
                if (rebuilt.GetEndPoint(0).DistanceTo(data.Start) > 1e-9 ||
                    rebuilt.GetEndPoint(1).DistanceTo(data.End) > 1e-9)
                {
                    stats.CurveRebuildMismatches++;
                }
            }

            return data;
        }

        private static void ReadNurbs(NurbSpline nurbs, CurveData data)
        {
            data.Degree = nurbs.Degree;
            data.Points = nurbs.CtrlPoints.ToArray();
            data.Knots = nurbs.Knots.Cast<double>().ToArray();
            data.Weights = nurbs.Weights.Cast<double>().ToArray();
        }

        private static double Angle(XYZ v, XYZ x, XYZ y) => Math.Atan2(v.DotProduct(y), v.DotProduct(x));

        public static Curve Rebuild(CurveData data)
        {
            switch (data.Kind)
            {
                case "Line":
                    return Line.CreateBound(data.Points[0], data.Points[1]);
                case "Arc":
                    return Arc.Create(data.Points[0], data.Numbers[0], data.Numbers[1], data.Numbers[2],
                        data.Points[1], data.Points[2]);
                case "Ellipse":
                    return Ellipse.CreateCurve(data.Points[0], data.Numbers[0], data.Numbers[1],
                        data.Points[1], data.Points[2], data.Numbers[2], data.Numbers[3]);
                case "NurbSpline":
                case "HermiteAsNurbs":
                    return NurbSpline.CreateCurve(data.Degree, data.Knots, data.Points, data.Weights);
                default:
                    return data.Passthrough ?? throw new InvalidOperationException("No curve for " + data.Kind);
            }
        }
    }

    // ================================================================ canonical serialization

    private static class BRepWriter
    {
        /// <summary>
        /// Canonical: faces sorted by (surface kind, rounded loop-vertex centroid, rounded area),
        /// each loop rotated to start at its lowest-keyed co-edge, loops within a face sorted by that
        /// key, edges renumbered in first-use order. Raw: Revit's own order, for comparison only.
        /// Doubles at full precision ("R"); only the sort keys round.
        /// </summary>
        public static string Serialize(BRepData brep, bool canonical, out int ties)
        {
            ties = 0;
            IEnumerable<FaceData> faces = brep.Faces;
            Func<List<CoEdgeData>, List<CoEdgeData>> arrange = l => l;
            Func<List<List<CoEdgeData>>, IEnumerable<List<CoEdgeData>>> orderLoops = ls => ls;

            if (canonical)
            {
                List<(FaceData Face, string Key)> keyed =
                    brep.Faces.Select(f => (f, FaceKey(f, brep))).ToList();
                ties = keyed.GroupBy(k => k.Key).Sum(g => g.Count() - 1);
                faces = keyed.OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Face);
                arrange = l => Rotate(l, brep);
                orderLoops = ls => ls.Select(l => Rotate(l, brep))
                    .OrderBy(l => l.Count == 0 ? "" : CoEdgeKey(l[0], brep), StringComparer.Ordinal);
            }

            var renumber = new Dictionary<int, int>();
            var faceText = new StringBuilder();
            foreach (FaceData face in faces)
            {
                faceText.Append("F ").Append(Surface(face.Surface))
                    .Append(" match=").Append(face.OrientationMatchesSurface ? "1" : "0").Append('\n');
                foreach (List<CoEdgeData> loop in orderLoops(face.Loops))
                {
                    faceText.Append("  L");
                    foreach (CoEdgeData coEdge in arrange(loop))
                    {
                        if (!renumber.TryGetValue(coEdge.Edge, out int n))
                        {
                            n = canonical ? renumber.Count : coEdge.Edge;
                            renumber.Add(coEdge.Edge, n);
                        }

                        faceText.Append(' ').Append(n.ToString(CultureInfo.InvariantCulture))
                            .Append(coEdge.Reversed ? "r" : "f");
                    }

                    faceText.Append('\n');
                }
            }

            var text = new StringBuilder();
            text.Append("BREP faces=").Append(brep.Faces.Count).Append(" edges=").Append(brep.Edges.Count).Append('\n');
            foreach (KeyValuePair<int, int> pair in renumber.OrderBy(p => p.Value))
            {
                text.Append("E ").Append(pair.Value.ToString(CultureInfo.InvariantCulture)).Append(' ')
                    .Append(Curve(brep.Edges[pair.Key].Curve)).Append('\n');
            }

            text.Append(faceText);
            return text.ToString();
        }

        private static string FaceKey(FaceData face, BRepData brep)
        {
            var starts = face.Loops.SelectMany(l => l).Select(c => Start(c, brep)).ToList();
            double n = Math.Max(starts.Count, 1);
            double cx = starts.Sum(p => p.X) / n;
            double cy = starts.Sum(p => p.Y) / n;
            double cz = starts.Sum(p => p.Z) / n;
            return ((int)face.Surface.Kind).ToString("D2", CultureInfo.InvariantCulture) + "|" +
                   Round6(cx) + "|" + Round6(cy) + "|" + Round6(cz) + "|" + Round6(face.Area);
        }

        private static List<CoEdgeData> Rotate(List<CoEdgeData> loop, BRepData brep)
        {
            if (loop.Count == 0)
            {
                return loop;
            }

            int best = 0;
            string bestKey = CoEdgeKey(loop[0], brep);
            for (int i = 1; i < loop.Count; i++)
            {
                string key = CoEdgeKey(loop[i], brep);
                if (string.CompareOrdinal(key, bestKey) < 0)
                {
                    best = i;
                    bestKey = key;
                }
            }

            return loop.Skip(best).Concat(loop.Take(best)).ToList();
        }

        private static string CoEdgeKey(CoEdgeData coEdge, BRepData brep)
        {
            CurveData curve = brep.Edges[coEdge.Edge].Curve;
            XYZ s = coEdge.Reversed ? curve.End : curve.Start;
            XYZ e = coEdge.Reversed ? curve.Start : curve.End;
            return Round6(s.X) + "," + Round6(s.Y) + "," + Round6(s.Z) + ">" +
                   Round6(e.X) + "," + Round6(e.Y) + "," + Round6(e.Z);
        }

        private static XYZ Start(CoEdgeData coEdge, BRepData brep)
        {
            CurveData curve = brep.Edges[coEdge.Edge].Curve;
            return coEdge.Reversed ? curve.End : curve.Start;
        }

        // Fixed-width so ordinal string order is numeric order for the sort key.
        private static string Round6(double v) =>
            Math.Round(v, 6).ToString("+000000000.000000;-000000000.000000", CultureInfo.InvariantCulture);

        private static string Surface(SurfaceData s)
        {
            var b = new StringBuilder(s.Kind.ToString());
            b.Append(" o=").Append(P(s.Origin)).Append(" x=").Append(P(s.BasisX))
                .Append(" y=").Append(P(s.BasisY)).Append(" z=").Append(P(s.BasisZ));
            switch (s.Kind)
            {
                case SurfaceKind.Cylinder:
                    b.Append(" r=").Append(D(s.Radius));
                    break;
                case SurfaceKind.Cone:
                    b.Append(" half=").Append(D(s.HalfAngle));
                    break;
                case SurfaceKind.Revolved:
                    b.Append(" profile=[").Append(Curve(s.Profile!)).Append(']');
                    break;
                case SurfaceKind.Ruled:
                    b.Append(" a=").Append(s.Rail1 is null ? P(s.Point1!) : "[" + Curve(s.Rail1) + "]");
                    b.Append(" b=").Append(s.Rail2 is null ? P(s.Point2!) : "[" + Curve(s.Rail2) + "]");
                    break;
                case SurfaceKind.Nurbs:
                    NurbsData n = s.Nurbs!;
                    b.Append(" du=").Append(n.DegreeU).Append(" dv=").Append(n.DegreeV)
                        .Append(" rat=").Append(n.Rational ? 1 : 0).Append(" rev=").Append(n.Reverse ? 1 : 0)
                        .Append(" ku=").Append(Ds(n.KnotsU)).Append(" kv=").Append(Ds(n.KnotsV))
                        .Append(" cp=").Append(string.Join(";", n.ControlPoints.Select(P)))
                        .Append(" w=").Append(Ds(n.Weights));
                    break;
                case SurfaceKind.Unsupported:
                    b.Append(" revit=").Append(s.RevitType).Append(" tris=").Append(s.Triangles);
                    break;
            }

            return b.ToString();
        }

        private static string Curve(CurveData c) =>
            c.Kind + " deg=" + c.Degree + " p=" + string.Join(";", c.Points.Select(P)) +
            " n=" + Ds(c.Numbers) + " k=" + Ds(c.Knots) + " w=" + Ds(c.Weights) +
            (c.Passthrough is null ? "" : " s=" + P(c.Start) + " e=" + P(c.End));

        private static string P(XYZ p) => "(" + D(p.X) + "," + D(p.Y) + "," + D(p.Z) + ")";

        private static string Ds(IEnumerable<double> values) => string.Join(",", values.Select(D));

        private static string D(double v) => v.ToString("R", CultureInfo.InvariantCulture);
    }

    // ================================================================ bookkeeping

    private sealed class SolidRecord
    {
        public SolidRecord(string elementId, string path, Solid solid)
        {
            ElementId = elementId;
            Path = path;
            OriginalVolume = solid.Volume;
            OriginalArea = solid.SurfaceArea;
        }

        public string ElementId { get; }
        public string Path { get; }
        public double OriginalVolume { get; }
        public double OriginalArea { get; }
        public BRepData? BRep { get; set; }
        public string Canonical { get; set; } = "";
        public string Raw { get; set; } = "";
        public string CanonicalHash { get; set; } = "";
        public string Outcome { get; set; } = "-";
        public string? Failure { get; set; }
        public double VolumeDelta { get; set; } = double.NaN;
        public double AreaDelta { get; set; } = double.NaN;
        public bool Passed { get; set; }

        public string DetailLine() =>
            $"  {ElementId} | {Path} | {BRep?.Faces.Count ?? 0} | {BRep?.Edges.Count ?? 0} | {Outcome} | " +
            $"{VolumeDelta.ToString("E3", CultureInfo.InvariantCulture)} | " +
            $"{AreaDelta.ToString("E3", CultureInfo.InvariantCulture)}" +
            (Passed ? "" : "  FAIL" + (Failure is null ? " (out of tolerance)" : ": " + Failure));
    }

    private sealed class Stats
    {
        public int Solids;
        public int EmptySolids;
        public int NotRebuildable;
        public int RebuiltOk;
        public int WithinTolerance;
        public int UnsupportedFaces;
        public int FollowingFaceMismatches;
        public int CurveRebuildMismatches;
        public int CanonicalMismatches;
        public int SortTies;
        public readonly Dictionary<string, int> FacesBySurface = new();
        public readonly Dictionary<string, int> UnsupportedBySurface = new();
        public readonly Dictionary<string, int> EdgesByCurve = new();
        public readonly Dictionary<string, int> SurfaceRoutes = new();
        public readonly Dictionary<string, int> Outcomes = new();
        public readonly Dictionary<string, int> Exceptions = new();

        public void Count(Dictionary<string, int> counts, string key) =>
            counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;

        public void Exception(string stage, Exception ex) => Count(Exceptions, stage + ":" + ex.GetType().Name);
    }
}
