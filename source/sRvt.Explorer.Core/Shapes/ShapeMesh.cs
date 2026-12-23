namespace sRvt.Explorer.Shapes;

/// <summary>Triangles and lines to draw, in feet.</summary>
internal sealed class ShapeMesh
{
    public required IReadOnlyList<Vec> Vertices { get; init; }

    /// <summary>One for each vertex, out of the solid. Faces do not share vertices, so an edge between two stays sharp.</summary>
    public required IReadOnlyList<Vec> Normals { get; init; }

    /// <summary>Indices of vertices, three for each triangle, counter-clockwise from outside.</summary>
    public required IReadOnlyList<int> Triangles { get; init; }

    /// <summary>The edges of the shape and its free curves, each a chain of points.</summary>
    public required IReadOnlyList<IReadOnlyList<Vec>> Lines { get; init; }

    /// <summary>What is missing or only roughly right, and how often.</summary>
    public required IReadOnlyDictionary<string, int> Problems { get; init; }

    /// <summary>How many faces have a boundary that crosses itself.</summary>
    public required int Rough { get; init; }

    /// <summary>Whether the volume or area is not what Revit measured.</summary>
    public required bool IsOff { get; init; }

    public bool IsEmpty => Triangles.Count == 0 && Lines.Count == 0;

    /// <summary>By the triangles. Only a closed shape has one that means anything.</summary>
    public double Volume()
    {
        // From a corner of the shape, as the distance to the origin would cost digits.
        var from = Vertices.Count > 0 ? Vertices[0] : Vec.Zero;
        var sum = 0.0;
        for (var i = 0; i < Triangles.Count; i += 3)
            sum += (Vertices[Triangles[i]] - from).Dot((Vertices[Triangles[i + 1]] - from).Cross(Vertices[Triangles[i + 2]] - from));
        return sum / 6;
    }

    public double Area()
    {
        var sum = 0.0;
        for (var i = 0; i < Triangles.Count; i += 3)
            sum += (Vertices[Triangles[i + 1]] - Vertices[Triangles[i]]).Cross(Vertices[Triangles[i + 2]] - Vertices[Triangles[i]]).Length;
        return sum / 2;
    }
}

/// <summary>Collects a <see cref="ShapeMesh"/>.</summary>
internal sealed class MeshBuilder
{
    private readonly List<Vec> _vertices = [], _normals = [];
    private readonly List<int> _triangles = [];
    private readonly List<IReadOnlyList<Vec>> _lines = [];
    private readonly SortedDictionary<string, int> _problems = new(StringComparer.Ordinal);

    private int _rough;

    public int Count => _vertices.Count;

    public void Vertex(Vec point, Vec normal)
    {
        _vertices.Add(point);
        _normals.Add(normal);
    }

    public void Triangle(int a, int b, int c) => _triangles.AddRange([a, b, c]);

    public void Line(IReadOnlyList<Vec> points) => _lines.Add(points);

    public void Problem(string text) => _problems[text] = _problems.GetValueOrDefault(text) + 1;

    public void RoughFace(string text)
    {
        _rough++;
        Problem(text);
    }

    public int Rough => _rough;

    public void Append(MeshBuilder other)
    {
        var first = _vertices.Count;
        _vertices.AddRange(other._vertices);
        _normals.AddRange(other._normals);
        _triangles.AddRange(other._triangles.Select(i => first + i));
        _lines.AddRange(other._lines);
        foreach (var (text, count) in other._problems) _problems[text] = _problems.GetValueOrDefault(text) + count;
        _rough += other._rough;
    }

    /// <summary>Takes back what a face added before it failed.</summary>
    public (int, int) Mark() => (_vertices.Count, _triangles.Count);

    public void Reset((int Vertices, int Triangles) mark)
    {
        _vertices.RemoveRange(mark.Vertices, _vertices.Count - mark.Vertices);
        _normals.RemoveRange(mark.Vertices, _normals.Count - mark.Vertices);
        _triangles.RemoveRange(mark.Triangles, _triangles.Count - mark.Triangles);
    }

    public ShapeMesh Build(bool isOff = false) => new()
    {
        Vertices = _vertices, Normals = _normals, Triangles = _triangles, Lines = _lines, Problems = _problems,
        Rough = _rough, IsOff = isOff
    };
}
