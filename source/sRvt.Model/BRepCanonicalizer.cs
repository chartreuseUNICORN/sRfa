using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace sRvt;

/// <summary>
/// Puts recorded geometry into one order, whatever order Revit gave it in (docs/GEOMETRY-PLAN.md,
/// "Order"): faces sorted by their full rounded content, loops started at their lowest co-edge and
/// sorted, edges numbered by first use. Pure: the input is not changed, though the result shares
/// its curves, surfaces and other leaves.
/// </summary>
/// <remarks>
/// <para>
/// <b>Ties.</b> Two faces with identical content may still use different edges, shared with
/// different neighbours, so which goes first can show in the edge numbers. Equal faces are
/// therefore told apart by their neighbours, repeatedly, until nothing more separates. If faces
/// are still tied, then for each connected part of the B-rep every member of the first tied group
/// is tried as the first face, and the order with the lowest text wins. Connected parts with equal
/// text are interchangeable.
/// </para>
/// <para>
/// <b>What remains.</b> Choosing one face settles a connected part as long as no face uses two
/// coincident edges (equal curves) in the same direction with the same surroundings, and no edge has
/// more than two uses. <c>BRepBuilder</c> refuses the second, and the first is not a valid boundary.
/// For such input the result is still a correct order, and still the same for the same input, but
/// can depend on the input's order. Likewise two faces equal to 1e-9 but not to the last bit, or
/// differing only in <see cref="FaceDef.Material"/>, keep their input order where they tie; the
/// hash cannot see that, the stored bytes can.
/// </para>
/// <para>
/// Throws <see cref="ArgumentException"/> for a B-rep or mesh with missing parts or ids that do
/// not resolve; <see cref="DocumentCaptureValidator"/> says what is wrong with one.
/// </para>
/// </remarks>
public static class BRepCanonicalizer
{
    /// <summary>The same blob with its solids and meshes each in canonical order, and the lists sorted.</summary>
    public static GeometryBlob Canonicalize(GeometryBlob blob)
    {
        if (blob is null) throw new ArgumentNullException(nameof(blob));

        return new GeometryBlob
        {
            Summary = blob.Summary,
            Solids = blob.Solids.Select(Order).OrderBy(o => o.Text, StringComparer.Ordinal).Select(o => o.BRep).ToList(),
            Meshes = blob.Meshes.Select(Canonicalize).OrderBy(Text, StringComparer.Ordinal).ToList(),
            Sat = blob.Sat
        };
    }

    /// <summary>The same B-rep in canonical order, with edge ids equal to their indices.</summary>
    public static BRepDef Canonicalize(BRepDef brep) => Order(brep).BRep;

    /// <summary>
    /// The same mesh with each triangle started at its lowest vertex (winding kept), triangles
    /// sorted, and vertices numbered by first use. Unused vertices go last.
    /// </summary>
    public static MeshDef Canonicalize(MeshDef mesh)
    {
        var triangles = SortedTriangles(mesh, out var points);
        var order = new List<int>();
        var renumbered = new Dictionary<int, int>();
        var indices = new List<int>(mesh.Triangles.Count);

        foreach (var vertex in triangles.SelectMany(t => t.Vertices)
                     .Concat(Enumerable.Range(0, points.Length).OrderBy(i => points[i], StringComparer.Ordinal)))
        {
            if (!renumbered.TryGetValue(vertex, out var index))
            {
                index = order.Count;
                renumbered.Add(vertex, index);
                order.Add(vertex);
            }

            if (indices.Count < mesh.Triangles.Count)
                indices.Add(index);
        }

        return new MeshDef { Vertices = order.Select(i => mesh.Vertices[i]).ToList(), Triangles = indices };
    }

    /// <summary>The canonical text of a B-rep, which its hash is taken over.</summary>
    internal static string Text(BRepDef brep) => Order(brep).Text;

    /// <summary>The canonical text of a mesh: its triangles by coordinates, so shared and split vertices read the same.</summary>
    internal static string Text(MeshDef mesh) =>
        string.Join("|", SortedTriangles(mesh, out _).Select(t => t.Text));

    private static List<(string Text, int[] Vertices)> SortedTriangles(MeshDef mesh, out string[] points)
    {
        if (mesh is null) throw new ArgumentNullException(nameof(mesh));
        if (mesh.Vertices is null || mesh.Triangles is null || mesh.Vertices.Contains(null!))
            throw new ArgumentException("The mesh has missing parts.", nameof(mesh));
        if (mesh.Triangles.Count % 3 != 0 || mesh.Triangles.Any(i => i < 0 || i >= mesh.Vertices.Count))
            throw new ArgumentException("The mesh has triangle indices that do not resolve.", nameof(mesh));

        var text = mesh.Vertices.Select(GeometryText.Point).ToArray();
        points = text;

        var triangles = new List<(string Text, int[] Vertices)>(mesh.Triangles.Count / 3);
        for (var i = 0; i < mesh.Triangles.Count; i += 3)
        {
            int a = mesh.Triangles[i], b = mesh.Triangles[i + 1], c = mesh.Triangles[i + 2];
            triangles.Add(new[] { new[] { a, b, c }, new[] { b, c, a }, new[] { c, a, b } }
                .Select(v => (Text: text[v[0]] + ";" + text[v[1]] + ";" + text[v[2]], Vertices: v))
                .OrderBy(t => t.Text, StringComparer.Ordinal)
                .First());
        }

        return triangles.OrderBy(t => t.Text, StringComparer.Ordinal).ToList();
    }

    private static (BRepDef BRep, string Text) Order(BRepDef brep)
    {
        if (brep is null) throw new ArgumentNullException(nameof(brep));
        return new Orderer(brep).Run();
    }

    /// <summary>
    /// Works on indices: an edge or face is its position in the input, and a co-edge is
    /// <c>edge * 2 + (reversed ? 1 : 0)</c>. A "color" is a rank among equals, 0 lowest; two
    /// elements share one while nothing found so far tells them apart.
    /// </summary>
    private sealed class Orderer
    {
        private readonly BRepDef _brep;
        private readonly string[] _edgeText;
        private readonly string[] _faceText;

        /// <summary>Per face, per loop, its co-edges.</summary>
        private readonly int[][][] _loops;

        /// <summary>Per edge, the faces that use it.</summary>
        private readonly List<int>[] _edgeFaces;

        public Orderer(BRepDef brep)
        {
            _brep = brep;
            if (brep.Edges is null || brep.Faces is null
                || brep.Edges.Any(e => e?.Curve is null)
                || brep.Faces.Any(f => f?.Surface is null || f.Loops is null
                    || f.Loops.Any(l => l?.CoEdges is null || l.CoEdges.Contains(null!))))
            {
                throw new ArgumentException("The B-rep has missing parts.", nameof(brep));
            }

            var edgeIndex = new Dictionary<int, int>();
            foreach (var edge in brep.Edges)
            {
                if (edgeIndex.ContainsKey(edge.Id))
                    throw new ArgumentException($"The B-rep has edge id {edge.Id} more than once.", nameof(brep));
                edgeIndex.Add(edge.Id, edgeIndex.Count);
            }

            if (brep.Faces.Any(f => f.Loops.Any(l => l.CoEdges.Any(c => !edgeIndex.ContainsKey(c.EdgeId)))))
                throw new ArgumentException("The B-rep has a co-edge whose edge does not exist.", nameof(brep));

            _edgeText = brep.Edges.Select(e => GeometryText.Curve(e.Curve!)).ToArray();
            _faceText = brep.Faces.Select(f =>
                GeometryText.Surface(f.Surface!)
                + (f.OrientationMatchesSurface ? " +" : " -")
                + (f.Mesh is null ? "" : " mesh=" + Text(f.Mesh))).ToArray();
            _loops = brep.Faces
                .Select(f => f.Loops
                    .Select(l => l.CoEdges.Select(c => edgeIndex[c.EdgeId] * 2 + (c.Reversed ? 1 : 0)).ToArray())
                    .ToArray())
                .ToArray();

            _edgeFaces = _edgeText.Select(_ => new List<int>()).ToArray();
            for (var face = 0; face < _loops.Length; face++)
            {
                foreach (var coEdge in _loops[face].SelectMany(l => l))
                    _edgeFaces[coEdge / 2].Add(face);
            }
        }

        public (BRepDef BRep, string Text) Run()
        {
            var edges = Rank(_edgeText);
            var surfaces = Rank(_faceText);
            var content = Rank(surfaces.Select((s, face) => Pad(s) + LoopsKey(face, edges)).ToArray());

            var parts = Parts()
                .Select(part => OrderPart(part, content, edges))
                .OrderBy(p => p.Text, StringComparer.Ordinal)
                .ToList();

            // Content first, as the plan has it; the part and the position in it only settle ties.
            var faces = parts
                .SelectMany((p, part) => p.Faces.Select((face, position) => (face, part, position)))
                .OrderBy(f => content[f.face]).ThenBy(f => f.part).ThenBy(f => f.position)
                .Select(f => f.face)
                .ToList();

            var arranged = new int[_loops.Length][][];
            foreach (var part in parts)
            {
                foreach (var face in part.Faces)
                    arranged[face] = Arrange(face, part.EdgeColors);
            }

            return Emit(faces, arranged);
        }

        /// <summary>Faces grouped by connection through shared edges.</summary>
        private List<List<int>> Parts()
        {
            var parts = new List<List<int>>();
            var seen = new bool[_loops.Length];
            for (var start = 0; start < _loops.Length; start++)
            {
                if (seen[start]) continue;

                seen[start] = true;
                var part = new List<int> { start };
                for (var i = 0; i < part.Count; i++)
                {
                    foreach (var neighbour in _loops[part[i]].SelectMany(l => l).SelectMany(c => _edgeFaces[c / 2]))
                    {
                        if (seen[neighbour]) continue;
                        seen[neighbour] = true;
                        part.Add(neighbour);
                    }
                }

                parts.Add(part);
            }

            return parts;
        }

        private (List<int> Faces, int[] EdgeColors, string Text) OrderPart(List<int> part, int[] content, int[] edges)
        {
            var partEdges = part.SelectMany(f => _loops[f]).SelectMany(l => l).Select(c => c / 2).Distinct().ToList();
            var start = Refine(part, partEdges, content, edges);

            var tied = FirstTie(part, start.Faces);
            if (tied is null) return Finish(start);

            (List<int> Faces, int[] EdgeColors, string Text)? best = null;
            foreach (var first in tied)
            {
                var colors = Separate(first, start);
                while (FirstTie(part, colors.Faces) is { } rest)
                    colors = Separate(rest[0], colors);

                var candidate = Finish(colors);
                if (best is null || string.CompareOrdinal(candidate.Text, best.Value.Text) < 0)
                    best = candidate;
            }

            return best!.Value;

            // Put one face ahead of the faces it ties with, then let that spread.
            (int[] Faces, int[] Edges) Separate(int face, (int[] Faces, int[] Edges) colors)
            {
                var split = colors.Faces.Select(c => c * 2 + 1).ToArray();
                split[face]--;
                return Refine(part, partEdges, split, colors.Edges);
            }

            (List<int> Faces, int[] EdgeColors, string Text) Finish((int[] Faces, int[] Edges) colors)
            {
                var ordered = part.OrderBy(f => colors.Faces[f]).ToList();
                var arranged = new int[_loops.Length][][];
                foreach (var face in ordered)
                    arranged[face] = Arrange(face, colors.Edges);

                var text = new StringBuilder();
                AppendBody(text, ordered, NumberEdges(ordered, arranged), arranged);
                return (ordered, colors.Edges, text.ToString());
            }
        }

        private static List<int>? FirstTie(List<int> part, int[] faceColors) =>
            part.GroupBy(f => faceColors[f]).Where(g => g.Count() > 1).OrderBy(g => g.Key).FirstOrDefault()?.ToList();

        /// <summary>
        /// Split equal edges by the faces around them, and equal faces by their edges, until
        /// nothing splits. A new color starts with the old one, so the existing order is kept.
        /// </summary>
        private (int[] Faces, int[] Edges) Refine(List<int> part, List<int> partEdges, int[] faces, int[] edges)
        {
            faces = (int[])faces.Clone();
            edges = (int[])edges.Clone();
            var classes = -1;

            while (true)
            {
                var uses = partEdges.ToDictionary(e => e, _ => new List<string>());
                foreach (var face in part)
                {
                    foreach (var loop in _loops[face])
                    {
                        for (var i = 0; i < loop.Length; i++)
                        {
                            var previous = loop[(i + loop.Length - 1) % loop.Length];
                            var next = loop[(i + 1) % loop.Length];
                            uses[loop[i] / 2].Add(
                                Pad(faces[face]) + Pad(loop[i] & 1) + Pad(Color(previous, edges)) + Pad(Color(next, edges)));
                        }
                    }
                }

                var edgeRanks = Rank(partEdges
                    .Select(e => Pad(edges[e]) + string.Concat(uses[e].OrderBy(u => u, StringComparer.Ordinal)))
                    .ToArray());
                for (var i = 0; i < partEdges.Count; i++)
                    edges[partEdges[i]] = edgeRanks[i];

                var faceRanks = Rank(part.Select(f => Pad(faces[f]) + LoopsKey(f, edges)).ToArray());
                for (var i = 0; i < part.Count; i++)
                    faces[part[i]] = faceRanks[i];

                var now = edgeRanks.Distinct().Count() + faceRanks.Distinct().Count();
                if (now == classes) return (faces, edges);
                classes = now;
            }
        }

        private static int Color(int coEdge, int[] edges) => edges[coEdge / 2] * 2 + (coEdge & 1);

        private string LoopsKey(int face, int[] edges) =>
            string.Concat(Arrange(face, edges).Select(l => "L" + string.Concat(l.Select(c => Pad(Color(c, edges))))));

        /// <summary>The face's loops, each started at its lowest co-edge, sorted.</summary>
        private int[][] Arrange(int face, int[] edges)
        {
            return _loops[face].Select(Rotate).OrderBy(l => l, Comparer<int[]>.Create(Compare)).ToArray();

            int[] Rotate(int[] loop)
            {
                var best = 0;
                for (var start = 1; start < loop.Length; start++)
                {
                    for (var i = 0; i < loop.Length; i++)
                    {
                        var difference = Color(loop[(start + i) % loop.Length], edges)
                                         - Color(loop[(best + i) % loop.Length], edges);
                        if (difference == 0) continue;
                        if (difference < 0) best = start;
                        break;
                    }
                }

                return loop.Skip(best).Concat(loop.Take(best)).ToArray();
            }

            int Compare(int[] a, int[] b)
            {
                for (var i = 0; i < Math.Min(a.Length, b.Length); i++)
                {
                    var difference = Color(a[i], edges) - Color(b[i], edges);
                    if (difference != 0) return difference;
                }

                return a.Length - b.Length;
            }
        }

        /// <summary>Edge positions in the order the arranged faces first use them.</summary>
        private static List<int> NumberEdges(List<int> faces, int[][][] arranged) =>
            faces.SelectMany(f => arranged[f]).SelectMany(l => l).Select(c => c / 2).Distinct().ToList();

        private (BRepDef BRep, string Text) Emit(List<int> faces, int[][][] arranged)
        {
            var edges = NumberEdges(faces, arranged);
            edges.AddRange(Enumerable.Range(0, _edgeText.Length)
                .Where(e => _edgeFaces[e].Count == 0)
                .OrderBy(e => _edgeText[e], StringComparer.Ordinal));
            var number = edges.Select((edge, i) => (edge, i)).ToDictionary(p => p.edge, p => p.i);

            var text = new StringBuilder("B ").Append(_brep.Kind).Append('\n');
            AppendBody(text, faces, edges, arranged);

            var result = new BRepDef
            {
                Kind = _brep.Kind,
                Edges = edges.Select((edge, i) => new EdgeDef { Id = i, Curve = _brep.Edges[edge].Curve }).ToList(),
                Faces = faces.Select(face => new FaceDef
                {
                    Surface = _brep.Faces[face].Surface,
                    OrientationMatchesSurface = _brep.Faces[face].OrientationMatchesSurface,
                    Loops = arranged[face].Select(l => new LoopDef
                    {
                        CoEdges = l.Select(c => new CoEdgeDef { EdgeId = number[c / 2], Reversed = (c & 1) == 1 }).ToList()
                    }).ToList(),
                    Material = _brep.Faces[face].Material,
                    Mesh = _brep.Faces[face].Mesh is { } mesh ? Canonicalize(mesh) : null
                }).ToList(),
                Fallback = _brep.Fallback
            };

            return (result, text.ToString());
        }

        private void AppendBody(StringBuilder text, List<int> faces, List<int> edges, int[][][] arranged)
        {
            var number = new Dictionary<int, int>();
            foreach (var edge in edges)
            {
                number.Add(edge, number.Count);
                text.Append("E ").Append(_edgeText[edge]).Append('\n');
            }

            foreach (var face in faces)
            {
                text.Append("F ").Append(_faceText[face]).Append('\n');
                foreach (var loop in arranged[face])
                {
                    text.Append('L');
                    foreach (var coEdge in loop)
                    {
                        text.Append(' ').Append(number[coEdge / 2].ToString(CultureInfo.InvariantCulture))
                            .Append((coEdge & 1) == 1 ? '-' : '+');
                    }

                    text.Append('\n');
                }
            }
        }

        /// <summary>Each key's position among the distinct keys in ordinal order.</summary>
        private static int[] Rank(string[] keys)
        {
            var ranks = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var key in keys.Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal))
                ranks.Add(key, ranks.Count);
            return keys.Select(k => ranks[k]).ToArray();
        }

        /// <summary>Fixed width, so ordinal order is numeric order.</summary>
        private static string Pad(int value) => value.ToString("D10", CultureInfo.InvariantCulture);
    }
}
