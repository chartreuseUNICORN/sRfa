// Revit-free: compiled into tests/sRvt.Reflection.Tests as well.
using System;
using System.Collections.Generic;

namespace sRvt.Geometry;

/// <summary>
/// The shapes a <see cref="GeometryReader"/> has tested, by key: what each test found, and the shape itself until the
/// caller has it (<see cref="Recorded"/>), so that a large capture does not hold every shape here.
/// </summary>
/// <typeparam name="TTest">What a test keeps of one solid.</typeparam>
internal sealed class TestedShapes<TTest>
{
    private readonly Dictionary<string, Tested> _tested = new(StringComparer.Ordinal);

    /// <summary>The keys that <see cref="Give"/> gave a shape for since <see cref="Start"/>.</summary>
    private readonly HashSet<string> _given = new(StringComparer.Ordinal);

    public sealed class Tested(GeometryBlob blob, List<string> problems, List<TTest> tests, bool stands)
    {
        /// <summary>Null once the caller has it.</summary>
        public GeometryBlob? Blob { get; internal set; } = blob;

        public List<string> Problems { get; } = problems;

        public List<TTest> Tests { get; } = tests;

        /// <summary>Whether the test holds for another shape with the same key, which then needs none of its own.</summary>
        public bool Stands { get; } = stands;
    }

    /// <summary>The last test of a shape, which must have one.</summary>
    public Tested this[string key] => _tested[key];

    /// <summary>The last test of a shape, or null.</summary>
    public Tested? Find(string key) => _tested.TryGetValue(key, out var tested) ? tested : null;

    /// <summary>Keep a test, in place of an earlier one of the same key.</summary>
    /// <param name="key">The key.</param>
    /// <param name="blob">The shape, with the triangles its test gave it.</param>
    /// <param name="problems">What the test found.</param>
    /// <param name="tests">One for each solid.</param>
    /// <param name="proven">
    /// Whether the test showed all it was to show. It stands for others only then, and only when no solid falls back on
    /// triangles, which the key does not cover.
    /// </param>
    public Tested Add(string key, GeometryBlob blob, List<string> problems, List<TTest> tests, bool proven) =>
        _tested[key] = new Tested(blob, problems, tests, proven && blob.Solids.TrueForAll(s => s.Fallback is null));

    /// <summary>A new element begins. The shapes of one that was not recorded stay here, for the next element that has them.</summary>
    public void Start() => _given.Clear();

    /// <summary>Put a shape of the element in hand into <paramref name="blobs"/>, unless the caller has it already.</summary>
    public void Give(string key, IDictionary<string, GeometryBlob> blobs)
    {
        if (_tested[key].Blob is not { } blob)
            return;
        blobs[key] = blob;
        _given.Add(key);
    }

    /// <summary>The caller has stored every shape it was given since <see cref="Start"/>: let go of them.</summary>
    public void Recorded()
    {
        foreach (var key in _given)
            _tested[key].Blob = null;
        _given.Clear();
    }
}
