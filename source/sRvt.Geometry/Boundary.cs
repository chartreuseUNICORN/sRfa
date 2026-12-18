// Compiled into tests/sRvt.Reflection.Tests as well, against its RevitStubs.cs.
using System.Collections.Generic;
using Autodesk.Revit.DB;
using sRvt.Reflection;

namespace sRvt.Geometry;

/// <summary>What bounds a solid. The caller holds the lists while it uses what is in them: see <see cref="Held"/>.</summary>
internal static class Boundary
{
    public static List<Face> Faces(Solid solid) => Held.Items<Face>(Held.Call(solid, s => s.Faces));

    public static List<Edge> Edges(Solid solid) => Held.Items<Edge>(Held.Call(solid, s => s.Edges));
}
