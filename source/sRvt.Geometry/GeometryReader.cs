using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Reflection.Binding;
using sRvt.Serialization;

namespace sRvt.Geometry;

/// <summary>Settings of a <see cref="GeometryReader"/>.</summary>
public sealed class GeometryReadOptions
{
    /// <summary>Which of an element's representations to read.</summary>
    public ViewDetailLevel DetailLevel { get; set; } = ViewDetailLevel.Fine;

    /// <summary>Also read geometry that is not visible.</summary>
    public bool IncludeNonVisibleObjects { get; set; }

    /// <summary>
    /// Rebuild every solid from its record. Another volume or area gives a problem text; triangles are
    /// added when the solid does not build or is not where the original is. Off, a record may turn
    /// out not to be rebuildable.
    /// </summary>
    public bool TestRebuild { get; set; } = true;

    /// <summary>Largest relative difference in volume or area that is not reported.</summary>
    public double RebuildTolerance { get; set; } = 1e-6;

    /// <summary>
    /// Numbers of <see cref="GeometrySummary"/> and <see cref="NodeGeometry.Box"/> are rounded to this
    /// many decimals, in feet (and square and cubic feet).
    /// </summary>
    public int SummaryDecimals { get; set; } = 6;

    /// <summary>
    /// Whether <see cref="ElementGeometry.Problems"/> give the messages of exceptions, for a person to
    /// read. Off, they give the type alone, so that they can be stored: see <see cref="ExceptionText.Describe"/>.
    /// </summary>
    public bool ExceptionMessages { get; set; }

    /// <summary>
    /// Before reading a part whose objects are all solids, take a fingerprint of it from Revit's own calls: per
    /// solid its volume, area, faces and edges; per face its class, area, orientation, parameter box and three
    /// points of it; per edge its curve class, end parameters and three points. Where an earlier part had the
    /// same fingerprint and its shape's test stands, that shape is used without reading this part.
    /// </summary>
    /// <remarks>
    /// Off by default: an equal fingerprint does not prove an equal record. What it does not see is the inside
    /// of a curve or surface between the points it takes, such as a spline's other control points. The dev
    /// command <c>CaptureProfileCheckRepeatsCommand</c> reads every element both ways and reports any difference.
    /// </remarks>
    public bool RecogniseRepeats { get; set; }
}

/// <summary>What <see cref="GeometryReader.Read(Element)"/> found.</summary>
public sealed class ElementGeometry
{
    /// <summary>Null when the element has no geometry at this level of detail.</summary>
    public NodeGeometry? Node { get; internal set; }

    /// <summary>The shapes <see cref="Node"/> refers to, by key.</summary>
    public Dictionary<string, GeometryBlob> Blobs { get; } = new(StringComparer.Ordinal);

    /// <summary>What could not be read or will not rebuild exactly. The element is not named; the caller knows it.</summary>
    public List<string> Problems { get; } = new();
}

/// <summary>
/// Reads Revit geometry into the recorded model (docs/GEOMETRY-PLAN.md, "Reading"): one procedure for
/// every element and every curve and surface type. It follows the structure of the geometry (an
/// instance around more geometry, a solid, a mesh) and leaves everything else to reflection.
/// </summary>
/// <remarks>
/// <para>
/// Nothing is thrown for geometry that cannot be read. A face without a readable surface is recorded
/// as triangles, as is a whole solid without readable edges, and a problem text says so.
/// </para>
/// <para>
/// Keep one reader for a whole capture: it remembers the shapes it has tested. Needs no transaction.
/// Not thread-safe.
/// </para>
/// </remarks>
public sealed class GeometryReader
{
    /// <summary>Ends of neighbouring edges further apart than this, in feet, do not meet.</summary>
    private const double MeetingTolerance = 1e-6;

    private readonly GeometryReadOptions _options;
    private readonly PrimitiveCodec _codec;
    private readonly GeometryRebuilder _tester;
    private readonly Dictionary<string, (GeometryBlob Blob, List<string> Problems, List<SolidTest> Tests)> _tested = new(StringComparer.Ordinal);

    /// <summary>The records of <see cref="_tested"/> before their tests, kept only for <see cref="Reused"/>.</summary>
    private readonly Dictionary<string, string> _texts = new(StringComparer.Ordinal);

    /// <summary>
    /// What reading the shape in hand created from each record that stayed as it was, by the record itself:
    /// see <see cref="GeometryRebuilder.Known"/>. Holds the objects until the shape's test is done.
    /// </summary>
    private readonly Dictionary<object, BindingResult> _created = new(ReferenceComparer.Instance);

    /// <summary>For <see cref="GeometryReadOptions.RecogniseRepeats"/>: what reading a part with this fingerprint gave.</summary>
    private readonly Dictionary<string, Repeat> _repeats = new(StringComparer.Ordinal);

    /// <param name="Key">The shape's key.</param>
    /// <param name="Order">Its canonical order, which places the materials of the next one.</param>
    /// <param name="Problems">What reading each solid reported.</param>
    private sealed record Repeat(string Key, CanonicalOrder Order, List<List<string>> Problems);

    /// <summary>
    /// For <see cref="GeometryRoundTrip"/>: when set, receives how a shape differs from the equal one
    /// whose record is used for it. That noise is not in the result, so nothing else shows it.
    /// </summary>
    internal List<string>? Reused { get; set; }

    /// <summary>Receives where the time goes. Null, the default, measures nothing.</summary>
    public GeometryStages? Stages
    {
        get => _stages;
        set
        {
            _stages = _tester.Stages = value;
            _codec.Counts = value?.Binder(GeometryStages.ReadBinder) ?? new BinderCounts();
            _tester.Counts = value?.Binder(GeometryStages.TestBinder) ?? new BinderCounts();
        }
    }

    private GeometryStages? _stages;

    /// <param name="options">Null for the defaults: fine detail, visible objects, tested.</param>
    public GeometryReader(GeometryReadOptions? options = null)
    {
        _options = options ?? new GeometryReadOptions();
        _codec = new PrimitiveCodec(_options.ExceptionMessages);
        _tester = new GeometryRebuilder(_options.ExceptionMessages)
        {
            Known = record => _created.TryGetValue(record, out var known) ? known : null
        };
    }

    // ---------------------------------------------------------------- elements

    /// <summary>
    /// Every shape of an element of any class and where it is: one per geometry instance, nested ones
    /// included, and one for geometry under no instance, stored relative to its box's minimum.
    /// </summary>
    public ElementGeometry Read(Element element)
    {
        if (element is null) throw new ArgumentNullException(nameof(element));

        var result = new ElementGeometry();
        var alive = new List<object>();
        if (Stages is not null)
            Stages.ElementsAsked++;
        try
        {
            using var options = new Options
            {
                DetailLevel = _options.DetailLevel,
                IncludeNonVisibleObjects = _options.IncludeNonVisibleObjects,
                ComputeReferences = false
            };
            GeometryElement root;
            Document document;
            List<(GeometryElement Container, Transform Transform, bool Ours)> parts;
            using (Stage(GeometryStages.Parts))
            {
                root = element.get_Geometry(options);
                if (root is null)
                    return result;

                document = element.Document;
                parts = Parts(root, document, result.Problems, alive);
            }

            var shapes = new List<PlacedShape>();
            foreach (var part in parts)
            {
                var placement = part.Transform;
                var container = part.Container;
                List<GeometryObject> own;
                using (Stage(GeometryStages.PartObjects))
                {
                    if (ReferenceEquals(container, root))
                    {
                        var corner = Box(Own(root))?.Min ?? XYZ.Zero;
                        placement = Transform.CreateTranslation(corner);
                        container = Moved(root, Transform.CreateTranslation(-corner));
                        alive.Add(container);
                    }

                    own = Own(container);
                }

                (string Key, GeometryBlob Blob, List<string?>? Materials)? read;
                using (Stage(GeometryStages.Shape))
                    read = ReadObjects(own, part.Ours ? id => UniqueId(document, id) : LeaveOut, result.Problems);
                if (read is null)
                    continue;

                using (Stage(GeometryStages.Placement))
                {
                    var recorded = ToDef(placement);
                    result.Blobs[read.Value.Key] = read.Value.Blob;
                    shapes.Add(new PlacedShape
                    {
                        Shape = read.Value.Key,
                        Placement = recorded,
                        PlacementHash = GeometryHasher.Placement(recorded),
                        FaceMaterials = read.Value.Materials
                    });
                }
            }

            if (shapes.Count > 0)
            {
                using (Stage(GeometryStages.Placement, counted: false))
                    result.Node = new NodeGeometry { Shapes = GeometryHasher.Order(shapes), Box = NodeBox(root) };
                if (Stages is not null)
                    Stages.ElementsWithShapes++;
            }
        }
        catch (Exception exception)
        {
            result.Problems.Add($"The geometry {ReadProblems.Missing}: " + Describe(exception));
        }

        GC.KeepAlive(alive);
        GC.KeepAlive(element);

        return result;

        static string? UniqueId(Document document, ElementId id)
        {
            var found = document.GetElement(id);
            var name = found?.UniqueId;
            GC.KeepAlive(found);
            GC.KeepAlive(document);
            return name;
        }

        // A material ref names an element of the document that is read. An id of another document would
        // name whichever element has that id here, and the other document's ref would name nothing.
        string? LeaveOut(ElementId id)
        {
            if (!result.Problems.Contains(ReadProblems.OthersMaterials))
                result.Problems.Add(ReadProblems.OthersMaterials);
            return null;
        }
    }

    /// <summary>All of it as one shape, nested instances flattened with their transforms, in the element's coordinates.</summary>
    /// <param name="geometry">Geometry of any origin.</param>
    /// <param name="problems">Receives what could not be read or will not rebuild exactly.</param>
    /// <returns>In canonical order; <see cref="GeometryHasher.Shape"/> is its key. Empty when there is no geometry.</returns>
    public GeometryBlob Read(GeometryElement geometry, ICollection<string> problems)
    {
        if (geometry is null) throw new ArgumentNullException(nameof(geometry));
        if (problems is null) throw new ArgumentNullException(nameof(problems));

        var alive = new List<object>();
        var placed = Parts(geometry, null, problems, alive)
            .Select(p => p.Transform.IsIdentity ? p.Container : Moved(p.Container, p.Transform))
            .ToList();
        var blob = ReadObjects(placed.SelectMany(Own).ToList(), null, problems)?.Blob;
        GC.KeepAlive(placed);
        GC.KeepAlive(alive);
        return blob ?? new GeometryBlob { Summary = new GeometrySummary() };
    }

    /// <summary>Everything that holds geometry of its own, with its transform to the root's coordinates.</summary>
    /// <param name="root">Where to start.</param>
    /// <param name="document">What the root belongs to, for <c>Ours</c>: whether the ids in a part belong to it too. Null when that does not matter.</param>
    /// <param name="problems">Receives instances that could not be read.</param>
    /// <param name="alive">
    /// Receives every container, instance and transform on the way, also those without objects of their
    /// own. What Revit hands out may depend on what it came from, so the caller keeps them until it is
    /// done. See also <see cref="Held"/>.
    /// </param>
    private List<(GeometryElement Container, Transform Transform, bool Ours)> Parts(
        GeometryElement root, Document? document, ICollection<string> problems, List<object> alive)
    {
        var parts = new List<(GeometryElement, Transform, bool)>();
        Visit(root, Transform.Identity, document is not null);
        return parts;

        void Visit(GeometryElement container, Transform transform, bool ours)
        {
            alive.Add(container);
            alive.Add(transform);
            if (Own(container).Count > 0)
                parts.Add((container, transform, ours));

            foreach (var instance in container.OfType<GeometryInstance>())
            {
                alive.Add(instance);
                try
                {
                    // Includes the instance's own context, such as its material.
                    if (instance.GetSymbolGeometry() is { } symbol)
                    {
                        var own = instance.Transform;
                        alive.Add(own);
                        Visit(symbol, transform.Multiply(own), ours && IsFrom(instance, document!));
                    }
                }
                catch (Exception exception)
                {
                    problems.Add($"A geometry instance {ReadProblems.Missing}: " + Describe(exception));
                }
            }
        }
    }

    /// <summary>
    /// Whether what an instance shows belongs to a document. Not when its symbol stands for an
    /// external file: the symbol itself is then in the document, but its geometry may not be.
    /// </summary>
    private static bool IsFrom(GeometryInstance instance, Document document)
    {
        try
        {
#if REVIT2023_OR_GREATER
            var owner = instance.GetDocument();
            var symbol = owner?.GetElement(Held.Call(instance.GetSymbolGeometryId(), i => i.SymbolId));
#else
            var symbol = instance.Symbol;
            var owner = symbol?.Document;
#endif
            var isFrom = owner is not null && owner.Equals(document) && symbol is not null &&
                         !symbol.IsExternalFileReference() && !symbol.RefersToExternalResourceReferences();
            GC.KeepAlive(symbol);
            GC.KeepAlive(owner);
            GC.KeepAlive(document);
            GC.KeepAlive(instance);
            return isFrom;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// A transformed copy. Without holding the transform it can come back unmoved: see <see cref="Held"/>.
    /// </summary>
    private static GeometryElement Moved(GeometryElement container, Transform transform)
    {
        var moved = container.GetTransformed(transform);
        GC.KeepAlive(transform);
        GC.KeepAlive(container);
        return moved;
    }

    /// <summary>What a container holds beside instances. Revit returns empty solids; they are skipped.</summary>
    private static List<GeometryObject> Own(GeometryElement container) =>
        container.Where(o => o is not null and not GeometryInstance && !(o is Solid solid && FaceCount(solid) == 0)).ToList();

    private static int FaceCount(Solid solid) => Held.Call(Held.Call(solid, s => s.Faces), f => f.Size);

    // ---------------------------------------------------------------- one shape

    private (string Key, GeometryBlob Blob, List<string?>? Materials)? ReadObjects(
        List<GeometryObject> objects, Func<ElementId, string?>? materialRef, ICollection<string> problems)
    {
        _created.Clear();
        try
        {
            return ReadShape(objects, materialRef, problems);
        }
        finally
        {
            _created.Clear();
        }
    }

    private (string Key, GeometryBlob Blob, List<string?>? Materials)? ReadShape(
        List<GeometryObject> objects, Func<ElementId, string?>? materialRef, ICollection<string> problems)
    {
        string? fingerprint = null;
        if (_options.RecogniseRepeats && Reused is null && objects.Count > 0 && objects.TrueForAll(o => o is Solid))
        {
            using (Stage(GeometryStages.Fingerprint))
                fingerprint = Fingerprint(objects);
            if (fingerprint is not null && _repeats.TryGetValue(fingerprint, out var repeat) && Stands(_tested[repeat.Key]))
                return Repeated(repeat);
        }

        var blob = new GeometryBlob();
        var solids = new List<Solid>();
        var solidMaterials = new List<List<string?>>();
        var meshMaterials = new List<string?>();
        var solidProblems = new List<List<string>>();
        var failed = false;
        foreach (var item in objects)
        {
            try
            {
                switch (item)
                {
                    case Solid solid:
                        List<string?> materials;
                        using (Stage(GeometryStages.Materials))
                            materials = Boundary.Faces(solid).Select(f => Material(Held.Call(f, x => x.MaterialElementId))).ToList();
                        var own = new List<string>();
                        try
                        {
                            blob.Solids.Add(ReadSolid(solid, own));
                        }
                        finally
                        {
                            // In the order they were found: nothing else adds to them meanwhile.
                            foreach (var problem in own)
                                problems.Add(problem);
                        }

                        solids.Add(solid);
                        solidMaterials.Add(materials);
                        solidProblems.Add(own);
                        break;
                    case Mesh mesh:
                        string? material;
                        using (Stage(GeometryStages.Materials))
                            material = Material(mesh.MaterialElementId);
                        using (Stage(GeometryStages.Free))
                            blob.Meshes.Add(ToDef(mesh));
                        meshMaterials.Add(material);
                        break;
                    default:
                        using (Stage(GeometryStages.Free))
                            blob.Primitives.Add(ReadFree(item, problems));
                        break;
                }
            }
            catch (Exception exception)
            {
                failed = true;
                problems.Add($"A {item.GetType().Name} {ReadProblems.Missing}: {Describe(exception)}");
            }
        }

        if (blob.Solids.Count + blob.Meshes.Count + blob.Primitives.Count == 0)
            return null;

        using (Stage(GeometryStages.Summary))
            blob.Summary = Summarize(objects, solids);
        CanonicalOrder order;
        List<string?>? faceMaterials;
        using (Stage(GeometryStages.Canonicalize))
        {
            blob = BRepCanonicalizer.Canonicalize(blob, out order);
            var all = order.Solids.SelectMany((solid, i) => order.Faces[i].Select(face => solidMaterials[solid][face]))
                .Concat(order.Meshes.Select(m => meshMaterials[m]))
                .ToList();
            faceMaterials = all.TrueForAll(m => m is null) ? null
                : all.TrueForAll(m => m == all[0]) ? all.GetRange(0, 1)
                : all;
        }

        // The key covers all of a record but its triangles, to 1e-9. So an earlier test stands for this
        // shape only where the record alone was shown to give the shape. Otherwise this one is tested
        // itself, and gets its own triangles.
        string key;
        using (Stage(GeometryStages.ShapeHash))
            key = GeometryHasher.Shape(blob);
        Stages?.ShapeRead(key);
        var text = Reused is null ? null : CanonicalJson.Serialize(blob);
        if (_tested.TryGetValue(key, out var tested) && Stands(tested))
        {
            if (Stages is not null)
                Stages.TestsReused++;
            if (text is not null && text != _texts[key])
                Reused!.Add(ReadDifference.Lines(_texts[key], text));
        }
        else
        {
            if (Stages is not null)
                Stages.ShapesTested++;
            if (text is not null)
                _texts[key] = text;
            var found = new List<string>();
            var tests = blob.Solids.Select((s, i) => Test(s, solids[order.Solids[i]], order.Faces[i], found)).ToList();
            _tested[key] = tested = (blob, found, tests);
        }

        if (fingerprint is not null && !failed)
            _repeats[fingerprint] = new Repeat(key, order, solidProblems);

        foreach (var problem in tested.Problems)
            problems.Add(problem);
        GC.KeepAlive(objects);
        return (key, tested.Blob, faceMaterials);

        string? Material(ElementId id) => id is null || id == ElementId.InvalidElementId ? null : materialRef?.Invoke(id);

        // What the steps above give for a part like an earlier one, in the same order: materials and
        // problems of each solid, then the tested shape.
        (string, GeometryBlob, List<string?>?) Repeated(Repeat earlier)
        {
            var materials = new List<List<string?>>();
            for (var i = 0; i < objects.Count; i++)
            {
                using (Stage(GeometryStages.Materials))
                    materials.Add(Boundary.Faces((Solid)objects[i]).Select(f => Material(Held.Call(f, x => x.MaterialElementId))).ToList());
                foreach (var problem in earlier.Problems[i])
                    problems.Add(problem);
            }

            var all = earlier.Order.Solids.SelectMany((solid, i) => earlier.Order.Faces[i].Select(face => materials[solid][face])).ToList();
            var faceMaterials = all.TrueForAll(m => m is null) ? null
                : all.TrueForAll(m => m == all[0]) ? all.GetRange(0, 1)
                : all;
            Stages?.ShapeRead(earlier.Key);
            if (Stages is not null)
            {
                Stages.TestsReused++;
                Stages.RepeatsRecognised++;
            }

            var tested = _tested[earlier.Key];
            foreach (var problem in tested.Problems)
                problems.Add(problem);
            GC.KeepAlive(objects);
            return (earlier.Key, tested.Blob, faceMaterials);
        }
    }

    /// <summary>Whether the test of a shape stands for another with its key: see <see cref="ReadShape"/>.</summary>
    private static bool Stands((GeometryBlob Blob, List<string> Problems, List<SolidTest> Tests) tested) =>
        tested.Blob.Solids.TrueForAll(s => s.Fallback is null) && tested.Tests.TrueForAll(t => t.Unproven is null);

    /// <summary>See <see cref="GeometryReadOptions.RecogniseRepeats"/>. Null when a call throws.</summary>
    private static string? Fingerprint(List<GeometryObject> solids)
    {
        var text = new System.Text.StringBuilder();
        var alive = new List<object>();
        try
        {
            foreach (Solid solid in solids)
            {
                var faces = Boundary.Faces(solid);
                var edges = Boundary.Edges(solid);
                alive.Add(faces);
                alive.Add(edges);
                text.Append("S ").Append(faces.Count).Append(' ').Append(edges.Count).Append(' ')
                    .Append(Number(solid.Volume)).Append(' ').Append(Number(solid.SurfaceArea)).Append('\n');
                foreach (var face in faces)
                {
                    var box = Held.Call(face, f => f.GetBoundingBox());
                    var (min, max) = (Held.Call(box, b => b.Min), Held.Call(box, b => b.Max));
                    alive.Add(box);
                    text.Append("F ").Append(face.GetType().FullName).Append(' ').Append(Number(Held.Call(face, f => f.Area)))
                        .Append(Held.Call(face, f => f.OrientationMatchesSurfaceOrientation) ? " + " : " - ")
                        .Append(Number(min.U)).Append(' ').Append(Number(min.V)).Append(' ').Append(Number(max.U)).Append(' ').Append(Number(max.V));
                    foreach (var at in new[] { min, max, new UV((min.U + max.U) / 2, (min.V + max.V) / 2) })
                        Point(Held.Call(face, f => f.Evaluate(at)));
                    text.Append('\n');
                }

                foreach (var edge in edges)
                {
                    var curve = Held.Call(edge, e => e.AsCurve());
                    alive.Add(curve);
                    text.Append("E ").Append(curve.GetType().FullName);
                    if (curve.IsBound)
                        text.Append(' ').Append(Number(curve.GetEndParameter(0))).Append(' ').Append(Number(curve.GetEndParameter(1)));
                    foreach (var at in new[] { 0.0, 0.5, 1.0 })
                        Point(Held.Call(edge, e => e.Evaluate(at)));
                    text.Append('\n');
                }
            }
        }
        catch (Exception)
        {
            return null;
        }
        finally
        {
            GC.KeepAlive(alive);
            GC.KeepAlive(solids);
        }

        return text.ToString();

        void Point(XYZ p) => text.Append(' ').Append(Number(p.X)).Append(' ').Append(Number(p.Y)).Append(' ').Append(Number(p.Z));

        static string Number(double value) => value.ToString("R", CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Finds out how a record rebuilds. Adds the solid's own face order where <see cref="RebuildChoice"/>
    /// prefers it to the canonical one, and triangles where the exact form builds in neither or is not
    /// where the original is.
    /// </summary>
    /// <param name="recorded">In canonical order.</param>
    /// <param name="solid">What it was read from.</param>
    /// <param name="faces">For each recorded face, its position in the solid.</param>
    /// <param name="problems">Receives a size that differs, and why triangles are used.</param>
    private SolidTest Test(BRepDef recorded, Solid solid, IReadOnlyList<int> faces, List<string> problems)
    {
        using var stage = Stage(GeometryStages.Test);
        var test = new SolidTest(solid.Volume, solid.SurfaceArea);
        if (recorded.Faces.Exists(f => f.Surface is null))
        {
            problems.Add("A solid does not rebuild exactly: a face has no exact form.");
            AddTriangles();
            return test;
        }

        if (!_options.TestRebuild)
            return test;

        var orders = new List<List<int>?> { null };
        var own = Enumerable.Range(0, faces.Count).OrderBy(i => faces[i]).ToList();
        if (own.Where((face, i) => face != i).Any())
            orders.Add(own);

        var choice = RebuildChoice.Make(orders, Rebuild, Check, Distance);
        recorded.BuildOrder = choice.Order;
        test.SizeDiffers = choice.SizeDiffers;
        if (choice.Problem is not null)
            problems.Add(choice.Problem);
        if (choice.UseTriangles)
            AddTriangles();
        else if (test.Unproven is not null)
            problems.Add("The exact form of a solid could not be fully checked: " + test.Unproven);

        GC.KeepAlive(solid);
        return test;

        (Solid? Built, string? Why) Rebuild(List<int>? order)
        {
            recorded.BuildOrder = order;
            RebuiltShape result;
            using (Stage(GeometryStages.Rebuild))
                result = _tester.Rebuild(recorded);
            var built = result.Route == RebuildRoute.Exact && result.Objects.Count == 1 ? result.Objects[0] as Solid : null;
            test.Unproven ??= result.Unproven;
            return (built, built is not null ? null : result.Reason ?? "it rebuilds as something other than one solid.");
        }

        RebuildCheck Check(Solid rebuilt)
        {
            using (Stage(GeometryStages.SizeCheck))
                return test.Check(rebuilt, recorded.Kind, _options.RebuildTolerance);
        }

        double Distance(Solid rebuilt)
        {
            using (Stage(GeometryStages.DistanceCheck))
                return SolidDistance.Between(solid, rebuilt);
        }

        void AddTriangles()
        {
            using var timing = Stage(GeometryStages.Triangles);
            if (Stages is not null)
                Stages.SolidsWithTriangles++;
            try
            {
                recorded.Fallback = BRepCanonicalizer.Canonicalize(
                    GeometryRebuilder.Merge(Boundary.Faces(solid).Select(Triangles)));
            }
            catch (Exception exception)
            {
                problems.Add(ReadProblems.NoTriangles + ": " + Describe(exception));
            }
        }
    }

    /// <summary>What a recorded solid's original measures, which the record does not carry.</summary>
    internal sealed class SolidTest
    {
        private readonly double _volume;
        private readonly double _area;

        public SolidTest(double volume, double area)
        {
            _volume = volume;
            _area = area;
        }

        /// <summary>It builds, but not with the original's volume and area.</summary>
        public bool SizeDiffers { get; set; }

        /// <summary><see cref="RebuiltShape.Unproven"/> of the first rebuild that had one.</summary>
        public string? Unproven { get; set; }

        public RebuildCheck Check(Solid rebuilt, string? kind, double tolerance) =>
            new(kind, Held.Call(rebuilt, s => s.Volume), Held.Call(rebuilt, s => s.SurfaceArea), _volume, _area, tolerance);
    }

    /// <summary>The last tests of a shape this reader has read, one per solid of its blob.</summary>
    internal IReadOnlyList<SolidTest> Tests(string shape) => _tested[shape].Tests;

    // ---------------------------------------------------------------- solids

    /// <summary>
    /// One solid or open shell in its own coordinates, in canonical order, tested as the options say.
    /// </summary>
    public BRepDef Read(Solid solid, ICollection<string> problems)
    {
        if (solid is null) throw new ArgumentNullException(nameof(solid));
        if (problems is null) throw new ArgumentNullException(nameof(problems));

        _created.Clear();
        try
        {
            var blob = BRepCanonicalizer.Canonicalize(new GeometryBlob { Solids = { ReadSolid(solid, problems) } }, out var order);
            var recorded = blob.Solids[0];
            var found = new List<string>();
            Test(recorded, solid, order.Faces[0], found);
            foreach (var problem in found)
                problems.Add(problem);
            GC.KeepAlive(solid);
            return recorded;
        }
        finally
        {
            _created.Clear();
        }
    }

    private BRepDef ReadSolid(Solid solid, ICollection<string> problems)
    {
        using var stage = Stage(GeometryStages.SolidRest);
        BRepDef brep;
        try
        {
            brep = ReadBoundary(solid, problems);
            brep.IsVoid = brep.Kind == BRepKinds.Solid && solid.Volume < 0 ? true : null;
        }
        catch (Exception exception)
        {
            // Without its edges a solid has no exact form, but every face still has its triangles.
            problems.Add("The edges of a solid could not be read, so it is recorded as triangles: " + Describe(exception));
            using var triangles = Stage(GeometryStages.Triangles);
            if (Stages is not null)
                Stages.SolidsWithTriangles++;
            brep = new BRepDef
            {
                Kind = BRepKinds.Solid,
                IsVoid = solid.Volume < 0 ? true : null,
                Faces = Boundary.Faces(solid)
                    .Select(f => new FaceDef { OrientationMatchesSurface = true, Mesh = Triangles(f) })
                    .ToList()
            };
        }

        if (Stages is not null)
        {
            Stages.Solids++;
            Stages.Faces += brep.Faces.Count;
        }

        return brep;
    }

    private BRepDef ReadBoundary(Solid solid, ICollection<string> problems)
    {
        var brep = new BRepDef();
        var uses = new Dictionary<string, List<EdgeUse>>(StringComparer.Ordinal);
        foreach (var face in Boundary.Faces(solid))
        {
            FaceDef recorded;
            using (Stage(GeometryStages.Surfaces))
                recorded = ReadFace(face, problems);
            using var edges = Stage(GeometryStages.Edges);
            foreach (var loop in Held.Items<EdgeArray>(Held.Call(face, f => f.EdgeLoops)))
            {
                var curves = Held.Items<Edge>(loop).Select(e => (Curve: Held.Call(e, x => x.AsCurve()), Reversed: Held.Call(e, x => x.IsFlippedOnFace(face)))).ToList();
                if (curves.Count == 0)
                    continue;

                var reversed = Directions(curves);
                recorded.Loops.Add(new LoopDef
                {
                    CoEdges = curves.Select((c, i) => Use(brep, uses, c.Curve, reversed[i])).ToList()
                });
                GC.KeepAlive(curves);
            }

            GC.KeepAlive(face);
            brep.Faces.Add(recorded);
        }

        // Every edge of a closed boundary has a face on both sides.
        brep.Kind = uses.Values.SelectMany(u => u).Any(u => u.Count == 1) ? BRepKinds.OpenShell : BRepKinds.Solid;
        return brep;
    }

    /// <summary>One recorded edge while its solid is being read.</summary>
    private sealed class EdgeUse
    {
        public int Id;
        public int Count;
        public bool FirstReversed;
    }

    /// <summary>
    /// One use of the edge a curve belongs to. Revit gives a new object at every access, so an edge is
    /// known by its curve. One that already has both its uses, or one in this direction, is another
    /// edge in the same place: a solid can touch itself along an edge, and <c>BRepBuilder</c> wants
    /// one edge per pair of faces.
    /// </summary>
    private CoEdgeDef Use(BRepDef brep, Dictionary<string, List<EdgeUse>> uses, Curve curve, bool reversed)
    {
        var key = Key(curve.GetEndPoint(0)) + "|" + Key(curve.Evaluate(0.5, true)) + "|" + Key(curve.GetEndPoint(1));
        if (!uses.TryGetValue(key, out var known))
            uses.Add(key, known = new List<EdgeUse>());

        var edge = known.Find(u => u.Count == 1 && u.FirstReversed != reversed);
        if (edge is null)
        {
            known.Add(edge = new EdgeUse { Id = brep.Edges.Count, FirstReversed = reversed });
            brep.Edges.Add(new EdgeDef { Id = edge.Id, Curve = ReadEdge(curve) });
        }

        edge.Count++;
        return new CoEdgeDef { EdgeId = edge.Id, Reversed = reversed };
    }

    /// <summary>
    /// An edge's curve. One whose members do not recreate it gets its points as well: without them the
    /// record, and so the key, would be equal for different curves.
    /// </summary>
    private PrimitiveDef ReadEdge(Curve curve)
    {
        PrimitiveDef recorded;
        using (Stage(GeometryStages.EdgeCurve))
            recorded = _codec.Read(curve);
        BindingResult created;
        using (Stage(GeometryStages.EdgeCheck))
            created = _codec.Create(recorded);
        if (Suffices(created))
            _created[recorded] = created;
        else
            AddPoints(recorded, curve);
        return recorded;
    }

    /// <summary>To 1e-9, with no negative zero.</summary>
    private static string Key(XYZ p) => string.Format(CultureInfo.InvariantCulture, "{0:R},{1:R},{2:R}",
        Math.Round(p.X, 9) + 0.0, Math.Round(p.Y, 9) + 0.0, Math.Round(p.Z, 9) + 0.0);

    /// <summary>
    /// Which edges a loop runs against. Revit's own answer is used when it makes the loop close.
    /// Otherwise the edges are joined end to end, which settles edges that a face uses on both sides.
    /// </summary>
    private static bool[] Directions(List<(Curve Curve, bool Reversed)> loop)
    {
        var given = loop.Select(e => e.Reversed).ToArray();
        var ends = loop.Select(e => new[] { e.Curve.GetEndPoint(0), e.Curve.GetEndPoint(1) }).ToList();
        var best = given;
        var bestGap = Gap(given);
        foreach (var first in new[] { given[0], !given[0] })
        {
            if (bestGap <= MeetingTolerance)
                break;

            var chained = new bool[loop.Count];
            chained[0] = first;
            for (var i = 1; i < chained.Length; i++)
            {
                var from = End(i - 1, chained[i - 1]);
                chained[i] = ends[i][1].DistanceTo(from) < ends[i][0].DistanceTo(from);
            }

            var gap = Gap(chained);
            if (gap < bestGap)
                (best, bestGap) = (chained, gap);
        }

        return best;

        XYZ Start(int i, bool reversed) => ends[i][reversed ? 1 : 0];

        XYZ End(int i, bool reversed) => ends[i][reversed ? 0 : 1];

        double Gap(bool[] reversed) => Enumerable.Range(0, reversed.Length)
            .Select(i => (From: i, To: (i + 1) % reversed.Length))
            .Max(p => End(p.From, reversed[p.From]).DistanceTo(Start(p.To, reversed[p.To])));
    }

    private FaceDef ReadFace(Face face, ICollection<string> problems)
    {
        string? problem;
        try
        {
            if (ReadSurface(face.GetSurface(), out problem) is { } surface)
                return new FaceDef { Surface = surface, OrientationMatchesSurface = Held.Call(face, f => f.OrientationMatchesSurfaceOrientation) };
        }
        catch (Exception exception)
        {
            problem = Describe(exception);
        }

        problems.Add($"The surface of a {face.GetType().Name} could not be read: {problem}");
        using (Stage(GeometryStages.Triangles))
            return new FaceDef { OrientationMatchesSurface = true, Mesh = Triangles(face) };
    }

    // ---------------------------------------------------------------- primitives

    /// <summary>A surface, with its NURBS form added when its own members cannot recreate it for a face.</summary>
    /// <returns>
    /// Null when neither describes it. A record that left this out would be equal for different surfaces,
    /// so the face is recorded as triangles instead.
    /// </returns>
    private PrimitiveDef? ReadSurface(Surface surface, out string? problem)
    {
        problem = null;
        var recorded = _codec.Read(surface);
        var created = _codec.Create(recorded);
        // The rebuild test creates the record again unless a NURBS form is added below.
        _created[recorded] = created;
        var complete = Suffices(created);
        if (complete && Held.Call((Surface)created.Value!, BRepBuilder.IsPermittedSurfaceType))
            return recorded;

        string? second;
        try
        {
            var node = _codec.ReadNode(Held.Call(surface, ExportUtils.GetNurbsSurfaceDataForSurface));
            var form = _codec.Create(node);
            if (Suffices(form))
            {
                _created.Remove(recorded);
                _created[node] = form;
                recorded.Members[GeometryCatalog.NurbsMember] = node;
                return recorded;
            }

            second = form.Problem ?? form.Unproven;
        }
        catch (Exception exception)
        {
            second = Describe(exception);
        }

        // Revit has no NURBS form of most types. Where the members suffice, the test rebuild reports the solid.
        if (complete)
            return recorded;
        problem = $"{created.Problem ?? created.Unproven} Its NURBS form: {second}";
        return null;
    }

    /// <summary>A curve, point or anything else that bounds nothing.</summary>
    private PrimitiveDef ReadFree(GeometryObject item, ICollection<string> problems)
    {
        var recorded = _codec.Read(item);
        var created = _codec.Create(recorded);
        if (created.Unproven is not null && !created.Incomplete)
            problems.Add($"A {item.GetType().Name} could not be fully checked: {created.Unproven}");
        if (Suffices(created))
            return recorded;

        problems.Add($"A {item.GetType().Name} does not rebuild exactly: {created.Problem ?? created.Unproven}");
        if (item is Curve curve)
            AddPoints(recorded, curve);
        return recorded;
    }

    /// <summary>Whether the record alone gives the object.</summary>
    private static bool Suffices(BindingResult created) => created.Value is not null && !created.Incomplete;

    private void AddPoints(PrimitiveDef recorded, Curve curve) =>
        recorded.Members[GeometryCatalog.TessellationMember] =
            ValueNode.FromList(Held.Call(curve, c => c.Tessellate()).Select(p => _codec.ReadNode(p)).ToList(), ordered: true);

    // ---------------------------------------------------------------- summary and boxes

    private GeometrySummary Summarize(List<GeometryObject> objects, List<Solid> solids)
    {
        var summary = new GeometrySummary
        {
            SolidCount = solids.Count,
            Volume = Round(solids.Sum(s => s.Volume)),
            SurfaceArea = Round(solids.Sum(s => s.SurfaceArea)),
            FaceCount = solids.Sum(FaceCount),
            EdgeCount = solids.Sum(s => Held.Call(Held.Call(s, x => x.Edges), e => e.Size))
        };

        if (Box(objects) is { } box)
            (summary.BoundingBoxMin, summary.BoundingBoxMax) = (Rounded(box.Min), Rounded(box.Max));

        foreach (var face in solids.SelectMany(Boundary.Faces))
        {
            string name;
            try
            {
                name = Held.Call(face, f => f.GetSurface()).GetType().Name;
            }
            catch (Exception)
            {
                name = face.GetType().Name;
            }

            summary.FaceSurfaceTypes.TryGetValue(name, out var count);
            summary.FaceSurfaceTypes[name] = count + 1;
        }

        try
        {
            var enclosing = solids.Where(s => s.Volume > 0).ToList();
            if (enclosing.Count > 0)
            {
                var moment = enclosing.Aggregate(XYZ.Zero, (sum, s) => sum + s.ComputeCentroid() * s.Volume);
                summary.Centroid = Rounded(moment / enclosing.Sum(s => s.Volume));
            }
        }
        catch (Exception)
        {
            // Not every boundary has a centroid; the summary then has none.
        }

        GC.KeepAlive(solids);
        GC.KeepAlive(objects);
        return summary;
    }

    private BoxDef? NodeBox(GeometryElement root) =>
        Held.Call(root, r => r.GetBoundingBox()) is { } box && Bounds(Corners(box)) is { } bounds
            ? new BoxDef { Min = Rounded(bounds.Min), Max = Rounded(bounds.Max) }
            : null;

    private static (XYZ Min, XYZ Max)? Box(IEnumerable<GeometryObject> objects) => Bounds(objects.SelectMany(Extent));

    private static (XYZ Min, XYZ Max)? Bounds(IEnumerable<XYZ> points)
    {
        (XYZ Min, XYZ Max)? box = null;
        foreach (var p in points)
        {
            var (min, max) = box ?? (p, p);
            box = (new XYZ(Math.Min(min.X, p.X), Math.Min(min.Y, p.Y), Math.Min(min.Z, p.Z)),
                new XYZ(Math.Max(max.X, p.X), Math.Max(max.Y, p.Y), Math.Max(max.Z, p.Z)));
        }

        return box;
    }

    /// <summary>Points whose box is the object's. None for one that is endless.</summary>
    private static IEnumerable<XYZ> Extent(GeometryObject item) => item switch
    {
        Solid solid => Corners(Held.Call(solid, s => s.GetBoundingBox())),
        Mesh mesh => Held.Call(mesh, m => m.Vertices),
        Curve curve => Held.Call(curve, c => !c.IsBound && !c.IsCyclic ? Array.Empty<XYZ>() : c.Tessellate()),
        _ => GeometryCatalog.Points(item)?.Read(item) ?? Array.Empty<XYZ>()
    };

    private static List<XYZ> Corners(BoundingBoxXYZ box)
    {
        var (min, max, transform) = (box.Min, box.Max, box.Transform);
        var corners = (from x in new[] { min.X, max.X }
            from y in new[] { min.Y, max.Y }
            from z in new[] { min.Z, max.Z }
            select transform.OfPoint(new XYZ(x, y, z))).ToList();
        GC.KeepAlive(transform);
        GC.KeepAlive(box);
        return corners;
    }

    /// <summary>Adding zero turns a negative zero into a plain one.</summary>
    private double Round(double value) => Math.Round(value, _options.SummaryDecimals) + 0.0;

    private PointDef Rounded(XYZ p) => new() { X = Round(p.X), Y = Round(p.Y), Z = Round(p.Z) };

    // ---------------------------------------------------------------- values

    /// <summary>Record a Revit transform.</summary>
    public static TransformDef ToDef(Transform transform)
    {
        if (transform is null) throw new ArgumentNullException(nameof(transform));
        var recorded = new TransformDef
        {
            Origin = ToDef(transform.Origin),
            BasisX = ToDef(transform.BasisX),
            BasisY = ToDef(transform.BasisY),
            BasisZ = ToDef(transform.BasisZ),
            // Scale throws for any other.
            Scale = transform.IsConformal ? transform.Scale : null
        };
        GC.KeepAlive(transform);
        return recorded;
    }

    /// <summary>The Revit transform of a record.</summary>
    /// <exception cref="ArgumentException">A part of it is missing; the message names it.</exception>
    public static Transform ToTransform(TransformDef transform)
    {
        if (transform is null) throw new ArgumentNullException(nameof(transform));

        var result = Transform.Identity;
        result.Origin = Part(transform.Origin, nameof(transform.Origin));
        result.BasisX = Part(transform.BasisX, nameof(transform.BasisX));
        result.BasisY = Part(transform.BasisY, nameof(transform.BasisY));
        result.BasisZ = Part(transform.BasisZ, nameof(transform.BasisZ));
        return result;

        static XYZ Part(PointDef? point, string name) =>
            point is null ? throw new ArgumentException($"The placement has no {name}.") : ToXyz(point);
    }

    internal static XYZ ToXyz(PointDef point) => new(point.X, point.Y, point.Z);

    private static PointDef ToDef(XYZ p) => new() { X = p.X + 0.0, Y = p.Y + 0.0, Z = p.Z + 0.0 };

    private static MeshDef Triangles(Face face) => ToDef(Held.Call(face, f => f.Triangulate()));

    private static MeshDef ToDef(Mesh mesh)
    {
        var result = new MeshDef { Vertices = mesh.Vertices.Select(ToDef).ToList() };
        for (var i = 0; i < mesh.NumTriangles; i++)
        {
            var triangle = mesh.get_Triangle(i);
            for (var corner = 0; corner < 3; corner++)
                result.Triangles.Add((int)triangle.get_Index(corner));
        }

        GC.KeepAlive(mesh);
        return result;
    }

    private string Describe(Exception exception) => ExceptionText.Describe(exception, _options.ExceptionMessages);

    /// <summary>A stage of <see cref="Stages"/>; without them, one that does nothing.</summary>
    private GeometryStage Stage(string stage, bool counted = true) => GeometryStages.Enter(Stages, stage, counted);

    private sealed class ReferenceComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceComparer Instance = new();

        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
    }
}
