using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// The live check of step G3 in docs/GEOMETRY-PLAN.md: geometry in a project capture. It needs the
/// model to be editable, because it moves one instance inside a transaction that it rolls back.
/// </summary>
public sealed class GeometryCaptureCheck
{
    private const double Foot = 1;

    private readonly Document _document;
    private readonly StringBuilder _details = new();
    private readonly List<string> _failures = new();
    private string _counts = "";

    private GeometryCaptureCheck(Document document)
    {
        _document = document;
    }

    /// <summary>Run the check with the checked-in manifest.</summary>
    /// <param name="document">A project. It is left as it was.</param>
    /// <param name="outputDirectory">Receives the two captures of the unchanged document.</param>
    /// <param name="instance">UniqueId of the instance to move, or null to pick one that nothing depends on.</param>
    /// <returns>A report whose second line starts with PASS or FAIL.</returns>
    public static string Run(Document document, string outputDirectory, string? instance = null)
    {
        if (document is null) throw new ArgumentNullException(nameof(document));

        var check = new GeometryCaptureCheck(document);
        var watch = Stopwatch.StartNew();
        check.Execute(outputDirectory, instance);
        var verdict = (check._failures.Count == 0 ? "PASS: " : "FAIL: " + string.Join(" | ", check._failures) + ". Counts: ") + check._counts;
        return "GEOMETRY IN THE PROJECT CAPTURE" + Environment.NewLine
            + verdict + Environment.NewLine
            + "document: " + document.Title + " (Revit " + document.Application.VersionNumber + "), "
            + (watch.ElapsedMilliseconds / 1000).ToString(CultureInfo.InvariantCulture) + " s" + Environment.NewLine
            + check._details;
    }

    private void Execute(string outputDirectory, string? instance)
    {
        var manifest = ScopeManifest.LoadDefault();
        // This check exists to show that the shapes are right, so each is rebuilt: the default is off, and an
        // untested capture would pass without exercising the rebuild.
        manifest.TestRebuild = true;
        var run = ProjectCaptureRun.Execute(_document, outputDirectory, manifest);
        Expect(run.Identical, "two captures are byte-identical", run.FirstDifference);
        Expect(run.FailedChecks.Count == 0, "every check of the run was made", string.Join("; ", run.FailedChecks));
        Expect(run.Problems.Count == 0, "the validator has no problems", string.Join("; ", run.Problems.Take(5)));
        Expect(run.RootFailures.Count == 0, "no root failed", string.Join("; ", run.RootFailures));

        var text = CanonicalJson.ReadText(run.FirstPath);
        var first = DocumentCaptureFile.Parse(text);
        CheckElements(first);
        CheckShapes(first);
        CheckUnits(first);
        ReportSize(run);

        manifest.Geometry = GeometryLevel.None;
        var off = Capture(first, manifest);
        Expect(off.Geometry.Count == 0 && off.Nodes.Values.All(n => n.Geometry is null), "with geometry off there is none");
        manifest.Geometry = GeometryLevel.Full;

        CheckMove(first, manifest, instance);
        Expect(Serialize(Capture(first, manifest)) == text, "after the rollback the capture is the first one again");
    }

    // ---------------------------------------------------------------- behaviours 1, 2 and 4

    /// <summary>Compares each element with what Revit itself returns, without the reader.</summary>
    private void CheckElements(DocumentCapture capture)
    {
        var tally = new GeometryTally(capture);
        List<string> unreadable = new(), wrongType = new();
        var classes = new SortedDictionary<string, int>(StringComparer.Ordinal);
        using var collector = new FilteredElementCollector(_document).WhereElementIsNotElementType();
        foreach (var element in collector)
        {
            var name = element.GetType().Name;
            string key;
            try
            {
                key = element.UniqueId;
            }
            catch (Exception exception)
            {
                unreadable.Add(name + ": " + exception.GetType().Name);
                continue;
            }

            if (!tally.Add(key, name, Count(element)))
                continue;

            classes[name] = classes.TryGetValue(name, out var n) ? n + 1 : 1;
            var type = _document.GetElement(Held.Call(element, e => e.GetTypeId()));
            ValueNode? recorded = null;
            capture.Nodes[key].Members?.TryGetValue(nameof(Element.GetTypeId), out recorded);
            var right = type is null
                ? recorded?.Kind == ValueKinds.Null
                : recorded?.Kind == ValueKinds.Ref && recorded.Ref == type.UniqueId && capture.Nodes.ContainsKey(type.UniqueId);
            GC.KeepAlive(type);
            if (!right)
                wrongType.Add(name + " " + key);
        }

        _counts = tally.Counts();
        Line(_counts);
        Line("captured, by class:");
        foreach (var pair in classes)
            Line($"  {pair.Key}: {pair.Value}");
        Line($"only reported: {tally.OnlyReported.Count}");
        foreach (var element in tally.OnlyReported)
            Line("  " + element);

        Expect(classes.Count > 0, "the document has elements with geometry");
        Expect(unreadable.Count == 0, "every element has a UniqueId", Some(unreadable));
        Expect(tally.Failed.Count == 0, "no element failed", Some(tally.Failed));
        Expect(tally.Absent.Count == 0, "no geometry is reported missing", Some(tally.Absent));
        Expect(tally.OnlyReported.Count == 0, "no element with geometry is only named in a warning", "listed above");
        Expect(tally.Unreported.Count == 0, "no element with geometry is left out without a warning", Some(tally.Unreported));
        Expect(tally.Extra.Count == 0, "no other element has geometry in the capture", Some(tally.Extra));
        Expect(tally.OtherCounts.Count == 0, "each has the solids, meshes and curves that Revit returns", Some(tally.OtherCounts));
        Expect(tally.OtherMaterials.Count == 0, "each has the face materials that Revit shows", Some(tally.OtherMaterials));
        Expect(wrongType.Count == 0, "each of them refers to its type, and the type is in the capture", Some(wrongType));

        var warnings = capture.Warnings.Where(w => w.Contains(": geometry: ")).ToList();
        Line($"geometry warnings that name an element: {warnings.Count}");
        foreach (var kind in warnings.GroupBy(w => w.Substring(w.IndexOf(": geometry: ", StringComparison.Ordinal) + 12)).OrderByDescending(g => g.Count()).Take(20))
            Line($"  {kind.Count()} x {kind.Key}");
        foreach (var summary in capture.Warnings.Where(w => w.StartsWith("geometry: ", StringComparison.Ordinal)))
            Line(summary);
    }

    private RevitGeometry Count(Element element)
    {
        var found = new RevitGeometry();
        using var options = new Options { DetailLevel = ViewDetailLevel.Fine };
        try
        {
            if (element.get_Geometry(options) is { } geometry)
                Count(geometry, ours: true, found);
            GC.KeepAlive(element);
        }
        catch (Exception exception)
        {
            // The capture has to say something about this element.
            found.Failure = exception.GetType().Name;
        }

        return found;
    }

    private void Count(GeometryElement container, bool ours, RevitGeometry found)
    {
        foreach (var item in container)
        {
            switch (item)
            {
                case null:
                    break;
                case GeometryInstance instance:
                    if (instance.GetSymbolGeometry() is { } symbol)
                        Count(symbol, ours && IsOurs(instance), found);
                    break;
                case Solid solid:
                    var faces = Held.Items<Face>(Held.Call(solid, s => s.Faces));
                    if (faces.Count == 0)
                        break;
                    found.Solids++;
                    foreach (var face in faces)
                        AddMaterial(Held.Call(face, f => f.MaterialElementId), ours, found);
                    break;
                case Mesh mesh:
                    found.Meshes++;
                    AddMaterial(Held.Call(mesh, m => m.MaterialElementId), ours, found);
                    break;
                default:
                    found.Curves++;
                    break;
            }

            GC.KeepAlive(item);
        }

        GC.KeepAlive(container);
    }

    private void AddMaterial(ElementId id, bool ours, RevitGeometry found)
    {
        var none = id is null || id == ElementId.InvalidElementId;
        if (!none && !ours)
            found.OthersMaterials++;
        found.Materials.Add(none || !ours || _document.GetElement(id) is not { } material ? null : Held.Call(material, m => m.UniqueId));
    }

    /// <summary>Whether the ids in an instance's geometry are this document's. Those behind a link are the linked document's.</summary>
    private bool IsOurs(GeometryInstance instance)
    {
#if REVIT2023_OR_GREATER
        var owner = instance.GetDocument();
        var symbol = owner?.GetElement(Held.Call(instance.GetSymbolGeometryId(), i => i.SymbolId));
#else
        var symbol = instance.Symbol;
        var owner = symbol?.Document;
#endif
        var ours = symbol is not null && _document.Equals(owner) && !symbol.IsExternalFileReference() && !symbol.RefersToExternalResourceReferences();
        GC.KeepAlive(symbol);
        GC.KeepAlive(owner);
        return ours;
    }

    // ---------------------------------------------------------------- behaviour 3

    private void CheckShapes(DocumentCapture capture)
    {
        var placed = capture.Nodes.Values.Where(n => n.Geometry is not null).SelectMany(n => n.Geometry!.Shapes).ToList();
        var used = new HashSet<string>(placed.Select(s => s.Shape!), StringComparer.Ordinal);
        Line($"placed shapes: {placed.Count}, distinct: {capture.Geometry.Count}");
        Expect(used.SetEquals(capture.Geometry.Keys), "the shape table holds each shape in use once and no other");

        var materials = placed.SelectMany(s => s.FaceMaterials ?? new List<string?>()).OfType<string>().Distinct().ToList();
        Line($"materials on faces: {materials.Count}");
        Expect(materials.TrueForAll(m => capture.Nodes.ContainsKey(m) && _document.GetElement(m) is Material),
            "each face material is a material of the document and is in the capture");
    }

    private void CheckUnits(DocumentCapture capture)
    {
        var keys = capture.Nodes.Values
            .Select(n => n.Members is not null && n.Members.TryGetValue(nameof(Units.GetFormatOptions), out var v) ? v.Entries : null)
            .OfType<Dictionary<string, ValueNode>>()
            .SelectMany(e => e.Keys)
            .ToList();
        var collisions = capture.Warnings.Where(w => w.StartsWith("units: ", StringComparison.Ordinal)).ToList();
        var versioned = keys.Count(k => TypeIds.WithoutVersion(k) != k);
        Line($"format options: {keys.Count} keys, {versioned} with a version, {collisions.Count} collisions reported");
        foreach (var collision in collisions)
            Line("  " + collision);
        Expect(keys.Count > 0 && (versioned == 0) == (collisions.Count == 0), "specs are keyed without a version unless a warning says why");
        Expect(keys.Contains(TypeIds.WithoutVersion(SpecTypeId.ElectricalPower.TypeId)), "SpecTypeId.ElectricalPower finds its format options");
    }

    private void ReportSize(ProjectCaptureRun run)
    {
        var size = CaptureSize.Of(File.ReadAllBytes(run.FirstPath));
        Line(string.Format(CultureInfo.InvariantCulture,
            "size in bytes: as written {0:N0}, without indentation {1:N0}, zipped {2:N0}, without indentation and zipped {3:N0}",
            size.Indented, size.Compact, size.IndentedZipped, size.CompactZipped));
        Line($"capture: {run.FirstCaptureMs} ms, {run.SecondCaptureMs} ms; both with writing and validation: {run.TotalMs} ms");
    }

    // ---------------------------------------------------------------- behaviour 5: one moved instance

    private void CheckMove(DocumentCapture before, ScopeManifest manifest, string? chosen)
    {
        const string What = "moving one instance changes only its placement";
        string key;
        Node old;
        DocumentCapture after;
        using (var transaction = new Transaction(_document, "sRvt geometry check, rolled back"))
        {
            transaction.Start();
            try
            {
                var instance = chosen is null ? Candidate(before) : _document.GetElement(chosen) as FamilyInstance;
                if (instance is null && chosen is null && (instance = FreeCopy()) is not null)
                {
                    Line("nothing in the model stands alone, so a copy of an instance is moved");
                    before = Capture(before, manifest);
                }

                if (instance is null)
                {
                    Expect(false, What, chosen is null
                        ? "no instance was found that nothing depends on, and none could be copied; select one and run again"
                        : "the chosen element is not a family instance");
                    return;
                }

                key = instance.UniqueId;
                Line($"moved: {instance.Name} {key}");
                if (!before.Nodes.TryGetValue(key, out old!) || old.Geometry is null)
                {
                    Expect(false, What, "the instance has no geometry in the capture");
                    return;
                }

                ElementTransformUtils.MoveElement(_document, instance.Id, new XYZ(Foot, Foot / 2, 0));
                _document.Regenerate();
                after = Capture(before, manifest);
            }
            finally
            {
                transaction.RollBack();
            }
        }

        var changed = CaptureDifference.Nodes(before, after);
        var shapes = CaptureDifference.Shapes(before, after);
        Expect(changed.Count == 1 && changed[0] == key, "only the moved instance's node differs", $"{changed.Count} differ: {Some(changed)}");
        Expect(shapes.Count == 0, "no shape differs", Some(shapes));
        var warnings = CaptureDifference.Warnings(before, after);
        Expect(warnings.Count == 0, "no warning differs", Some(warnings));
        var besides = after.Nodes.TryGetValue(key, out var moved) ? CaptureDifference.BesidesPlacement(old, moved) : "its node is gone";
        Expect(besides is null, What, besides);
    }

    /// <summary>The first instance, by UniqueId, whose move should affect nothing else.</summary>
    private FamilyInstance? Candidate(DocumentCapture capture)
    {
        using var collector = new FilteredElementCollector(_document).OfClass(typeof(FamilyInstance));
        return collector.Cast<FamilyInstance>()
            .Where(i => capture.Nodes.TryGetValue(i.UniqueId, out var node) && node.Geometry is not null)
            .OrderBy(i => i.UniqueId, StringComparer.Ordinal)
            .FirstOrDefault(StandsAlone);
    }

    /// <summary>
    /// A copy that stands alone, as it has none of its original's connections. It exists only in the
    /// caller's transaction.
    /// </summary>
    private FamilyInstance? FreeCopy()
    {
        using var collector = new FilteredElementCollector(_document).OfClass(typeof(FamilyInstance));
        foreach (var original in collector.Cast<FamilyInstance>()
                     .Where(i => i.Location is LocationPoint && Count(i).Any)
                     .OrderBy(i => i.UniqueId, StringComparer.Ordinal).Take(20).ToList())
        {
            try
            {
                var copies = ElementTransformUtils.CopyElement(_document, original.Id, new XYZ(0, 0, 100 * Foot));
                _document.Regenerate();
                if (copies.Count == 1 && _document.GetElement(copies.First()) is FamilyInstance copy && StandsAlone(copy))
                    return copy;
                _document.Delete(copies);
            }
            catch (Autodesk.Revit.Exceptions.ApplicationException)
            {
                // Not every instance can be copied; the next may be.
            }
        }

        return null;
    }

    private static bool StandsAlone(FamilyInstance instance) =>
        instance.Location is LocationPoint
        && !instance.Pinned
        && (instance.Host is null || instance.Host is Level)
        && instance.SuperComponent is null
        && instance.GroupId == ElementId.InvalidElementId
        && instance.AssemblyInstanceId == ElementId.InvalidElementId
        && !instance.HasModifiedGeometry()
        && !IsConnected(instance)
        && instance.GetDependentElements(null).All(id => id == instance.Id);

    private static bool IsConnected(FamilyInstance instance) =>
        Held.Call(instance, i => i.MEPModel) is { } model
        && Held.Call(model, m => m.ConnectorManager) is { } manager
        && Held.Items<Connector>(Held.Call(manager, m => m.Connectors))
            .Any(c => Held.Call(c, x => x.ConnectorType != ConnectorType.Logical && x.IsConnected));

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// As read back from its text, like the first one, and with the first one's time, so that only the
    /// content can differ.
    /// </summary>
    private DocumentCapture Capture(DocumentCapture first, ScopeManifest manifest) =>
        DocumentCaptureFile.Parse(Serialize(ProjectCapture.Capture(_document, manifest, first.CapturedUtc!.Value, out _, out _)));

    private static string Serialize(DocumentCapture capture) => CanonicalJson.Serialize(capture);

    private void Expect(bool condition, string what, string? otherwise = null)
    {
        Line((condition ? "ok     " : "FAILED ") + what + (condition || string.IsNullOrEmpty(otherwise) ? "" : ": " + otherwise));
        if (!condition)
            _failures.Add(what);
    }

    private static string Some(List<string> items) =>
        string.Join(", ", items.Take(5)) + (items.Count > 5 ? $" and {items.Count - 5} more" : "");

    private void Line(string text) => _details.AppendLine(text);
}
