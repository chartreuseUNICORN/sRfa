using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Reflection.Binding;
using sRvt.Serialization;

namespace sRvt.Geometry;

/// <summary>
/// The in-Revit check of this library (docs/GEOMETRY-PLAN.md, step G2): every element's geometry to
/// JSON text and back to solids, compared with the originals. Changes nothing and opens no transaction.
/// </summary>
public static class GeometryRoundTrip
{
    private const double Tolerance = 1e-6;

    /// <summary>What spike 3 reached on the sample project, of all placed solids; less is a FAIL.</summary>
    private const double RequiredBuilt = 0.987;

    private const double RequiredExact = 0.953;
    private const int NamedPerReason = 5;

    /// <summary>
    /// Read every element of the document that has geometry, twice; rebuild every distinct shape from
    /// its JSON; and report.
    /// </summary>
    /// <param name="document">The document to read. Linked documents are not followed.</param>
    /// <param name="outputPath">The report is written here as well. Overwritten.</param>
    /// <param name="elementLimit">Stop after this many elements with geometry; 0 reads all.</param>
    /// <returns>The report. Its second line starts with <c>PASS</c> or <c>FAIL</c>.</returns>
    public static string Run(Document document, string outputPath, int elementLimit = 0)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));
        if (outputPath is null) throw new ArgumentNullException(nameof(outputPath));

        var report = new Session(document, elementLimit).Execute();
        if (Path.GetDirectoryName(outputPath) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);
        File.WriteAllText(outputPath, report);
        return report;
    }

    /// <summary>Solids of one shape and what they should measure.</summary>
    private sealed class Shape
    {
        public Shape(string json, TransformDef placement, string element, IReadOnlyList<GeometryReader.SolidTest> tests)
        {
            Json = json;
            Placement = placement;
            Element = element;
            Tests = tests;
        }

        public string Json { get; }

        /// <summary>Where the first one is.</summary>
        public TransformDef Placement { get; }

        public string Element { get; }

        /// <summary>What the originals of its solids measure.</summary>
        public IReadOnlyList<GeometryReader.SolidTest> Tests { get; }

        public int Uses { get; set; }
    }

    private sealed class Session
    {
        private readonly Document _document;
        private readonly int _limit;
        private readonly StringBuilder _report = new();
        private readonly Dictionary<string, Shape> _shapes = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _readProblems = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _misses = new(StringComparer.Ordinal);
        private readonly Dictionary<string, ReadDifference.Read> _firstReads = new(StringComparer.Ordinal);
        private readonly List<string> _otherProblems = new();
        private readonly List<string> _reused = new();
        private readonly List<string> _unstable = new();
        private readonly SortedDictionary<string, int> _elementTypes = new(StringComparer.Ordinal);
        private readonly SortedDictionary<string, int> _surfaces = new(StringComparer.Ordinal);

        private long _edgeBytes, _faceBytes, _fallbackBytes, _meshBytes, _primitiveBytes;

        public Session(Document document, int limit)
        {
            _document = document;
            _limit = limit;
        }

        public string Execute()
        {
            var watch = Stopwatch.StartNew();
            var first = ReadAll(record: true);
            var readMs = watch.ElapsedMilliseconds;

            watch.Restart();
            var second = ReadAll(record: false, first);
            var secondMs = watch.ElapsedMilliseconds;
            var unstable = first.Where(e => !second.TryGetValue(e.Key, out var text) || text != e.Value).Select(e => e.Key).ToList();
            unstable.AddRange(second.Keys.Where(k => !first.ContainsKey(k)));

            watch.Restart();
            var rebuilder = new GeometryRebuilder();
            var tally = new Tally();
            foreach (var shape in _shapes.Values)
                Rebuild(rebuilder, shape, tally);
            var rebuildMs = watch.ElapsedMilliseconds;

            var samples = new StringBuilder();
            var sampleFailures = Samples(samples);

            var built = tally.PlacedExact + tally.PlacedSizeDiffers + tally.PlacedMeshBuilt;
            var sound = tally.Failed == 0 && tally.WrongSize == 0 && tally.JsonUnstable == 0 && unstable.Count == 0 && sampleFailures == 0 &&
                        built >= RequiredBuilt * tally.Placed && tally.PlacedExact >= RequiredExact * tally.Placed;
            Say("GEOMETRY ROUND TRIP");
            Say($"{(sound ? "PASS" : "FAIL")}: {tally.Solids} distinct solids, {tally.Exact} exact ({Percent(tally.Exact, tally.Solids)}), " +
                 $"{tally.SizeDiffers} build but their size differs, {tally.Mesh} as mesh, {tally.Failed} failed, {tally.WrongSize} of wrong size; " +
                 $"placed: {tally.PlacedExact} of {tally.Placed} exact ({Percent(tally.PlacedExact, tally.Placed)}), {tally.PlacedSizeDiffers} build but their size differs, {tally.PlacedMesh} as mesh; " +
                 $"{unstable.Count} elements read differently twice; {sampleFailures} sample failures.");
            Say($"PASS means: of the placed solids, at least {RequiredBuilt:P1} build from their exact form and at least {RequiredExact:P1} also match volume and area " +
                $"within {Tolerance:E0}; one that builds with another size is within {RebuildCheck.MaxDistance:E0} ft of its original; every other has a mesh; two reads agree; and every sample round-trips.");
            Say();
            Say($"document              : {_document.Title} (Revit {_document.Application.VersionNumber})" + (_limit > 0 ? $", first {_limit} elements" : ""));
            Say($"elements with geometry: {first.Count}");
            Say($"placed shapes         : {_shapes.Values.Sum(s => s.Uses)}, distinct {_shapes.Count}");
            Say($"JSON of the shapes    : {_shapes.Values.Sum(s => (long)Encoding.UTF8.GetByteCount(s.Json)):N0} bytes");
            Say($"re-serialized unequal : {tally.JsonUnstable}");
            Say($"read differently twice: {unstable.Count}{Names(unstable)}");
            foreach (var difference in _unstable)
                Say("  " + difference);
            Say($"other problems on the second read: {_otherProblems.Count}");
            foreach (var difference in _otherProblems.Take(5))
                Say("  " + difference);
            Say($"reused for a shape that differs below the key's rounding, in both reads: {_reused.Count}");
            foreach (var difference in _reused.Take(5))
                Say("  " + difference);
            Say($"time, with those checks: read {readMs} ms, second read {secondMs} ms, rebuild {rebuildMs} ms");
            Say();
            Say("--- distinct solids by route ---");
            Say($"exact, volume and area match: {tally.Exact}");
            Say($"builds, size differs       : {tally.SizeDiffers}");
            Say($"fallback mesh              : {tally.Mesh}");
            Say($"failed                     : {tally.Failed}");
            Say($"built with converted curves: {tally.Converted}");
            Say($"fallbacks recorded         : {tally.Fallbacks}");
            Say($"in the original's face order: {tally.Ordered}");
            Say($"placed solids whose exact form builds: {built} of {tally.Placed} ({Percent(built, tally.Placed)})");
            Say($"meshes                     : {tally.Meshes}, rebuilt {tally.MeshesBuilt}");
            Say($"free primitives            : {tally.Primitives}, exact {tally.PrimitivesExact}, tessellated {tally.PrimitivesApproximate}");
            Say();
            Say("--- bytes of the distinct shapes ---");
            Say($"edges of the exact forms: {_edgeBytes:N0}");
            Say($"faces of the exact forms: {_faceBytes:N0}");
            Say($"fallback meshes         : {_fallbackBytes:N0}, for {tally.Fallbacks} solids");
            Say($"meshes                  : {_meshBytes:N0}");
            Say($"free primitives         : {_primitiveBytes:N0}");
            Say();
            Reasons("misses when rebuilding, by reason", _misses);
            Reasons("problems when reading, by reason", _readProblems);
            Bindings("primitive types: factory and number recreated from JSON", rebuilder.Bindings, _report);
            Counts("elements by class", _elementTypes);
            Counts("faces of distinct shapes by surface type", _surfaces);
            Say("--- in-memory samples (types this model may not have) ---");
            _report.Append(samples);
            return _report.ToString();
        }

        /// <summary>Element id to the text of its geometry: the node, then each of its shapes.</summary>
        private Dictionary<string, string> ReadAll(bool record, Dictionary<string, string>? first = null)
        {
            // Its own reader, or the second read would reuse the shapes of the first.
            var reader = new GeometryReader(new GeometryReadOptions { TestRebuild = true, ExceptionMessages = true }) { Reused = new List<string>() };
            // By the blob and not its key, because blobs with one key can differ: in noise the key rounds
            // away, in build order and in triangles.
            var jsons = new Dictionary<GeometryBlob, string>();
            var texts = new Dictionary<string, string>(StringComparer.Ordinal);
            using var collector = new FilteredElementCollector(_document).WhereElementIsNotElementType();
            foreach (var element in collector)
            {
                if (_limit > 0 && texts.Count >= _limit)
                    break;

                var id = element.Id.ToString();
                var read = reader.Read(element);
                var now = new ReadDifference.Read(read.Node, read.Blobs, read.Problems);
                if (record)
                {
                    _firstReads.Add(id, now);
                    foreach (var problem in read.Problems)
                        Note(_readProblems, problem, id);
                }
                else if (_firstReads.TryGetValue(id, out var same) && !same.Problems.SequenceEqual(now.Problems))
                {
                    _otherProblems.Add($"{id}: {ReadDifference.Problems(same, now)}");
                }

                if (read.Node is null)
                {
                    if (first?.ContainsKey(id) == true)
                        _unstable.Add($"{id}: {ReadDifference.Describe(_firstReads[id], now)}");
                    continue;
                }

                var text = new StringBuilder(CanonicalJson.Serialize(read.Node));
                foreach (var blob in read.Blobs.OrderBy(b => b.Key, StringComparer.Ordinal))
                {
                    if (!jsons.TryGetValue(blob.Value, out var json))
                        jsons.Add(blob.Value, json = CanonicalJson.Serialize(blob.Value));
                    text.Append('\n').Append(json.Length).Append(' ').Append(Digest(json));

                    if (record && !_shapes.ContainsKey(blob.Key))
                        _shapes.Add(blob.Key, new Shape(json, read.Node.Shapes.First(s => s.Shape == blob.Key).Placement!, id, reader.Tests(blob.Key)));
                }

                texts[id] = text.ToString();
                if (!record)
                {
                    if (_firstReads.TryGetValue(id, out var before) && (!first!.TryGetValue(id, out var was) || texts[id] != was))
                        _unstable.Add($"{id}: {ReadDifference.Describe(before, now)}");
                    continue;
                }

                Count(_elementTypes, element.GetType().Name);
                foreach (var placed in read.Node.Shapes)
                    _shapes[placed.Shape!].Uses++;
            }

            _reused.AddRange(reader.Reused);
            return texts;
        }

        private sealed class Tally
        {
            public int Solids, Exact, SizeDiffers, Converted, Mesh, Failed, WrongSize, Fallbacks, Ordered, Placed, PlacedExact, PlacedSizeDiffers, PlacedMesh, PlacedMeshBuilt, JsonUnstable;
            public int Meshes, MeshesBuilt, Primitives, PrimitivesExact, PrimitivesApproximate;
        }

        private void Rebuild(GeometryRebuilder rebuilder, Shape shape, Tally tally)
        {
            var blob = CanonicalJson.Deserialize<GeometryBlob>(shape.Json);
            if (CanonicalJson.Serialize(blob) != shape.Json)
                tally.JsonUnstable++;
            foreach (var surface in blob.Summary!.FaceSurfaceTypes)
                Count(_surfaces, surface.Key, surface.Value);

            _meshBytes += Bytes(blob.Meshes);
            _primitiveBytes += Bytes(blob.Primitives);
            foreach (var solid in blob.Solids)
            {
                _edgeBytes += Bytes(solid.Edges);
                _faceBytes += Bytes(solid.Faces);
                _fallbackBytes += solid.Fallback is null ? 0 : Bytes(solid.Fallback);
                tally.Ordered += solid.BuildOrder is null ? 0 : 1;
                if (solid.Fallback is not null && rebuilder.Rebuild(Exact(solid)).Route == RebuildRoute.Exact)
                    tally.PlacedMeshBuilt += shape.Uses;
            }

            var rebuilt = rebuilder.Rebuild(blob, shape.Placement).Shapes;
            for (var i = 0; i < blob.Solids.Count; i++)
            {
                var result = rebuilt[i];
                tally.Solids++;
                tally.Placed += shape.Uses;
                if (blob.Solids[i].Fallback is not null)
                    tally.Fallbacks++;

                if (result.Route == RebuildRoute.Exact)
                {
                    if (result.Converted)
                        tally.Converted++;
                    var check = result.Objects is [Solid solid] ? shape.Tests[i].Check(solid, blob.Solids[i].Kind, Tolerance) : null;
                    if (check?.SameSize == true)
                    {
                        tally.Exact++;
                        tally.PlacedExact += shape.Uses;
                    }
                    else if (check is not null && shape.Tests[i].SizeDiffers)
                    {
                        tally.SizeDiffers++;
                        tally.PlacedSizeDiffers += shape.Uses;
                    }
                    else
                    {
                        tally.WrongSize++;
                        Note(_misses, "It rebuilds from JSON with another size, which the reader did not find.", shape.Element);
                    }

                    continue;
                }

                if (result.Route == RebuildRoute.Mesh)
                {
                    tally.Mesh++;
                    tally.PlacedMesh += shape.Uses;
                }
                else
                {
                    tally.Failed++;
                }

                Note(_misses, result.Route + ": " + result.Reason, shape.Element);
            }

            for (var i = blob.Solids.Count; i < rebuilt.Count; i++)
            {
                var mesh = i < blob.Solids.Count + blob.Meshes.Count;
                var route = rebuilt[i].Route;
                if (mesh)
                {
                    tally.Meshes++;
                    tally.MeshesBuilt += route == RebuildRoute.Exact ? 1 : 0;
                }
                else
                {
                    tally.Primitives++;
                    tally.PrimitivesExact += route == RebuildRoute.Exact ? 1 : 0;
                    tally.PrimitivesApproximate += route == RebuildRoute.Mesh ? 1 : 0;
                }

                if (route == RebuildRoute.Failed)
                    tally.Failed++;
                if (route != RebuildRoute.Exact)
                    Note(_misses, $"{(mesh ? "mesh" : "primitive")} {route}: {rebuilt[i].Reason}", shape.Element);
            }
        }

        /// <summary>The same solid without its triangles, which would be used instead of its exact form.</summary>
        private static BRepDef Exact(BRepDef recorded) =>
            new() { Kind = recorded.Kind, IsVoid = recorded.IsVoid, Edges = recorded.Edges, Faces = recorded.Faces, BuildOrder = recorded.BuildOrder };

        private static long Bytes(object value) => Encoding.UTF8.GetByteCount(CanonicalJson.Serialize(value));

        // ---------------------------------------------------------------- samples

        /// <summary>Round-trips objects made here, for types the model does not have. Returns the number that failed.</summary>
        private static int Samples(StringBuilder report)
        {
            var failures = 0;
            var codec = new PrimitiveCodec();
            foreach (var sample in GeometryCatalog.Samples())
            {
                var made = codec.Create(sample);
                if (made.Value is null)
                {
                    failures++;
                    report.AppendLine($"{sample.Type}: the sample itself could not be made: {Short(made.Problem!)}");
                    continue;
                }

                try
                {
                    var json = CanonicalJson.Serialize(codec.Read(made.Value));
                    var again = codec.Create(CanonicalJson.Deserialize<PrimitiveDef>(json));
                    failures += again.Value is null ? 1 : 0;
                    report.AppendLine($"{sample.Type}: {(again.Value is null ? "FAILED: " + Short(again.Problem!) : "ok, " + again.Factory)}" +
                                      (ReferenceEquals(made.Record!.Members, sample.Members) ? "" : $"; the sample itself by {made.Factory}"));

                    // A sample that could only be made by its conversion has tested it already.
                    if (codec.HasConversion(sample) && ReferenceEquals(made.Record!.Members, sample.Members))
                    {
                        var converted = codec.Create(CanonicalJson.Deserialize<PrimitiveDef>(json), converted: true);
                        failures += converted.Value is null ? 1 : 0;
                        report.AppendLine($"{sample.Type}, converted: {(converted.Value is null ? "FAILED: " + Short(converted.Problem!) : "ok, " + converted.Factory)}");
                    }
                }
                catch (Exception exception)
                {
                    failures++;
                    report.AppendLine($"{sample.Type}: FAILED: {ExceptionText.Describe(exception, message: true)}");
                }
            }

            return failures + Loft(report);
        }

        /// <summary>
        /// A loft through three twisted quadrilaterals, whose sides are free-form surfaces. Which type
        /// Revit gives them is reported, not assumed. It is judged by where it is, because
        /// Revit's volume and area of such a solid are too approximate to compare.
        /// </summary>
        private static int Loft(StringBuilder report)
        {
            try
            {
                var rebuilder = new GeometryRebuilder();
                var loops = new List<CurveLoop>();
                for (var level = 0; level < 3; level++)
                {
                    var twist = Transform.CreateRotation(XYZ.BasisZ, 0.3 * level);
                    var size = level == 1 ? 3.0 : 2.0;
                    var corners = new[] { (1, 1), (-1, 1), (-1, -1), (1, -1), (1, 1) }
                        .Select(c => twist.OfPoint(new XYZ(c.Item1 * size, c.Item2 * size, 4 * level)))
                        .ToList();
                    GC.KeepAlive(twist);
                    loops.Add(Held.Call(rebuilder.Segments(corners).OfType<Curve>().ToList(), CurveLoop.Create));
                }

                using var options = new SolidOptions(ElementId.InvalidElementId, ElementId.InvalidElementId);
                var solid = GeometryCreationUtilities.CreateLoftGeometry(loops, options);
                GC.KeepAlive(loops);
                var problems = new List<string>();
                var recorded = new GeometryReader(new GeometryReadOptions { TestRebuild = true, ExceptionMessages = true }).Read(solid, problems);
                var types = string.Join(", ", recorded.Faces.GroupBy(f => f.Surface?.Type ?? "(none)").Select(g => $"{g.Key} x{g.Count()}"));
                var rebuilt = rebuilder.Rebuild(CanonicalJson.Deserialize<BRepDef>(CanonicalJson.Serialize(recorded)));
                var distance = rebuilt.Route == RebuildRoute.Exact && rebuilt.Objects[0] is Solid copy && Boundary.Faces(copy).Count == Boundary.Faces(solid).Count
                    ? SolidDistance.Between(solid, copy)
                    : double.NaN;
                GC.KeepAlive(solid);
                var ok = distance <= Tolerance;
                report.AppendLine($"lofted solid ({types}): " + (rebuilt.Route != RebuildRoute.Exact ? "FAILED: " + Short(rebuilt.Reason!)
                    : $"{(ok ? "ok" : "FAILED")}; at most {distance.ToString("E1", CultureInfo.InvariantCulture)} ft apart"));
                foreach (var problem in problems)
                    report.AppendLine("  " + Short(problem));
                return ok ? 0 : 1;
            }
            catch (Exception exception)
            {
                report.AppendLine("lofted solid: FAILED: " + ExceptionText.Describe(exception, message: true));
                return 1;
            }
        }

        // ---------------------------------------------------------------- text

        private void Say(string text = "") => _report.AppendLine(text);

        private static string Percent(int part, int whole) =>
            whole == 0 ? "-" : (100.0 * part / whole).ToString("F2", CultureInfo.InvariantCulture) + "%";

        private static string Names(List<string> ids) => ids.Count == 0 ? "" : " (" + string.Join(", ", ids.Take(NamedPerReason)) + ")";

        private static void Count(SortedDictionary<string, int> counts, string key, int by = 1)
        {
            counts.TryGetValue(key, out var count);
            counts[key] = count + by;
        }

        private static void Note(Dictionary<string, List<string>> reasons, string reason, string id)
        {
            reason = Short(reason);
            if (!reasons.TryGetValue(reason, out var ids))
                reasons.Add(reason, ids = new List<string>());
            ids.Add(id);
        }

        private static string Short(string text) => text.Length <= 600 ? text : text.Substring(0, 600) + "...";

        /// <summary>Reasons that differ only in their numbers are one reason; the first text stands for them.</summary>
        private void Reasons(string title, Dictionary<string, List<string>> reasons)
        {
            Say($"--- {title} ---");
            if (reasons.Count == 0)
                Say("(none)");
            foreach (var group in reasons
                         .GroupBy(r => new string(r.Key.Where(c => !char.IsDigit(c)).ToArray()).Replace("E+", "E-").Replace("-", "").Replace(".", ""))
                         .OrderByDescending(g => g.Sum(r => r.Value.Count)))
            {
                var ids = group.SelectMany(r => r.Value).ToList();
                Say($"{ids.Count} x {group.First().Key}{Names(ids.Distinct().ToList())}");
            }

            Say();
        }

        private static void Bindings(string title, IReadOnlyDictionary<string, BindingTally> bindings, StringBuilder report)
        {
            report.AppendLine($"--- {title} ---");
            foreach (var type in bindings)
            {
                report.AppendLine(type.Key + (type.Value.Created.Count == 0 ? ": NO WORKING BINDING" : ""));
                foreach (var factory in type.Value.Created)
                    report.AppendLine($"  {factory.Value} by {factory.Key}");
                if (type.Value.Unproven > 0)
                    report.AppendLine($"  {type.Value.Unproven} not fully checked. First: {Short(type.Value.FirstUnproven!)}");
                if (type.Value.Failed > 0)
                    report.AppendLine($"  {type.Value.Failed} not recreated. First: {Short(type.Value.FirstProblem!)}");
            }

            report.AppendLine();
        }

        private void Counts(string title, SortedDictionary<string, int> counts)
        {
            Say($"--- {title} ---");
            foreach (var count in counts)
                Say($"{count.Key} = {count.Value}");
            Say();
        }

        private static string Digest(string text)
        {
            using var sha = System.Security.Cryptography.SHA256.Create();
            return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
        }
    }
}
