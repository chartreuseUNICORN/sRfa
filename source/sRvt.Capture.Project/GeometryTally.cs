using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using sRvt.Geometry;

namespace sRvt.Capture.Project;

/// <summary>What Revit itself returns for one element, counted without the reader that fills a capture.</summary>
internal sealed class RevitGeometry
{
    public int Solids { get; set; }

    public int Meshes { get; set; }

    /// <summary>Curves, points and anything else that bounds nothing.</summary>
    public int Curves { get; set; }

    /// <summary>The UniqueId of the material of each face of each solid, and of each mesh; null for none.</summary>
    public List<string?> Materials { get; } = new();

    /// <summary>Faces and meshes whose material id belongs to another document. They are null in <see cref="Materials"/>.</summary>
    public int OthersMaterials { get; set; }

    /// <summary>The type of the exception when Revit would not give the geometry.</summary>
    public string? Failure { get; set; }

    public bool Any => Failure is not null || Solids + Meshes + Curves > 0;
}

/// <summary>
/// Compares the geometry in a capture with what Revit returns, element by element, for
/// <see cref="GeometryCaptureCheck"/>. Revit-free, so that it is tested headlessly.
/// </summary>
internal sealed class GeometryTally
{
    private readonly DocumentCapture _capture;
    private readonly ILookup<string, string> _warnings;
    private readonly SortedDictionary<string, int> _allowed = new(StringComparer.Ordinal);
    private int _with, _captured;

    public GeometryTally(DocumentCapture capture)
    {
        const string prefix = "node ", suffix = ": geometry: ";
        _capture = capture;
        _warnings = capture.Warnings
            .Where(w => w.StartsWith(prefix, StringComparison.Ordinal) && w.Contains(suffix))
            .ToLookup(w => w.Substring(prefix.Length, w.IndexOf(suffix, StringComparison.Ordinal) - prefix.Length), StringComparer.Ordinal);
        Failed = capture.Warnings.Where(w => w.Contains(GeometryNodes.Failed)).ToList();
        Absent = capture.Warnings.Where(w => w.Contains(ReadProblems.Missing) || w.Contains(ReadProblems.NoTriangles)).ToList();
    }

    /// <summary>Warnings about elements that are not in the capture because they failed.</summary>
    public List<string> Failed { get; }

    /// <summary>Warnings that say some geometry is not in the capture.</summary>
    public List<string> Absent { get; }

    /// <summary>Elements with geometry that the capture has none for, with the warnings that name them.</summary>
    public List<string> OnlyReported { get; } = new();

    /// <summary>The same, with no warning.</summary>
    public List<string> Unreported { get; } = new();

    /// <summary>Elements without geometry that have some in the capture.</summary>
    public List<string> Extra { get; } = new();

    /// <summary>Elements with another number of solids, meshes or curves than Revit returns.</summary>
    public List<string> OtherCounts { get; } = new();

    /// <summary>Elements whose faces have other materials than Revit shows.</summary>
    public List<string> OtherMaterials { get; } = new();

    /// <summary>Differences that are right, by reason, with how many elements have them.</summary>
    public IReadOnlyDictionary<string, int> Allowed => _allowed;

    /// <param name="key">The element's UniqueId.</param>
    /// <param name="name">What to call it in a text.</param>
    /// <param name="revit">What Revit returns for it.</param>
    /// <returns>Whether the capture has geometry for an element that Revit returns some for.</returns>
    public bool Add(string key, string name, RevitGeometry revit)
    {
        var text = name + " " + key;
        var recorded = _capture.Nodes.TryGetValue(key, out var node) ? node.Geometry : null;
        if (!revit.Any)
        {
            if (recorded is not null)
                Extra.Add(text);
            return false;
        }

        _with++;
        if (recorded is null)
        {
            if (_warnings.Contains(key))
                OnlyReported.Add(text + ": " + string.Join(" ", _warnings[key].Select(w => w.Substring(w.IndexOf(": geometry: ", StringComparison.Ordinal) + 12))));
            else
                Unreported.Add(text);
            return false;
        }

        _captured++;
        if (revit.Failure is not null)
        {
            OtherCounts.Add($"{text}: Revit would not give it again, with {revit.Failure}");
            return true;
        }

        var shapes = recorded.Shapes.Select(s => (Placed: s, Blob: _capture.Geometry[s.Shape!])).ToList();
        var solids = shapes.Sum(s => s.Blob.Solids.Count);
        var meshes = shapes.Sum(s => s.Blob.Meshes.Count);
        var curves = shapes.Sum(s => s.Blob.Primitives.Count);
        if (solids != revit.Solids || meshes != revit.Meshes || curves != revit.Curves)
        {
            OtherCounts.Add(Invariant(
                $"{text}: {solids} solids, {meshes} meshes and {curves} curves instead of {revit.Solids}, {revit.Meshes} and {revit.Curves}"));
        }

        var found = shapes.SelectMany(s => Materials(s.Placed, s.Blob)).OfType<string>().OrderBy(m => m, StringComparer.Ordinal).ToList();
        var shown = revit.Materials.OfType<string>().OrderBy(m => m, StringComparer.Ordinal).ToList();
        if (!found.SequenceEqual(shown, StringComparer.Ordinal))
        {
            OtherMaterials.Add(Invariant(
                $"{text}: {found.Count} faces with a material ({found.Distinct().Count()} materials) instead of {shown.Count} ({shown.Distinct().Count()})"));
        }

        if (revit.OthersMaterials > 0)
        {
            // Such a material has no node here that a ref could name. It is right to leave it out, and to say so.
            if (_warnings[key].Any(w => w.Contains(ReadProblems.OthersMaterials)))
                Allow("materials left out because the geometry belongs to another document");
            else
                OtherMaterials.Add(Invariant($"{text}: {revit.OthersMaterials} faces have another document's material, which no warning says"));
        }

        return true;
    }

    /// <summary>Every count that decides, on one line.</summary>
    public string Counts() => Invariant(
        $"{_with} elements with geometry, {_captured} captured, {OnlyReported.Count} only reported, {Unreported.Count} not even reported, {Extra.Count} extra; ") + Invariant(
        $"{Failed.Count} failed, {Absent.Count} reports of missing geometry, {OtherCounts.Count} with other counts, {OtherMaterials.Count} with other materials; ") +
        "allowed: " + (_allowed.Count == 0 ? "none" : string.Join(", ", _allowed.Select(a => Invariant($"{a.Value} {a.Key}"))));

    private void Allow(string reason) => _allowed[reason] = _allowed.TryGetValue(reason, out var count) ? count + 1 : 1;

    /// <summary>One entry per face and mesh, in the form <see cref="PlacedShape.FaceMaterials"/> abbreviates.</summary>
    private static IEnumerable<string?> Materials(PlacedShape placed, GeometryBlob blob) => placed.FaceMaterials switch
    {
        null => Array.Empty<string?>(),
        { Count: 1 } one => Enumerable.Repeat(one[0], blob.Solids.Sum(s => s.Faces.Count) + blob.Meshes.Count),
        var all => all
    };

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);
}
