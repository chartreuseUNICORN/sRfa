// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System.Collections.Generic;

namespace sRvt;

/// <summary>One entry of <see cref="DocumentCapture.Types"/>: what a reader without Revit cannot know about a type.</summary>
public class TypeDef
{
    /// <summary>
    /// Full name of the base type, which is itself a key of the table. Null for an enum, and for a
    /// type with no base below <c>System.Object</c>.
    /// </summary>
    public string? Base { get; set; }

    /// <summary>
    /// For an enum: its number under each name <b>this file uses</b>, in the Revit that wrote the file.
    /// Not all the names the enum has. Null for any other type.
    /// </summary>
    public Dictionary<string, long>? Values { get; set; }
}

/// <summary>How much of the document a capture holds.</summary>
public class CaptureCoverage
{
    /// <summary>
    /// Elements per runtime class, types included, keyed by full class name. Categories and units are
    /// nodes but not elements, so they are not here.
    /// </summary>
    public Dictionary<string, ClassCoverage> Classes { get; set; } = new Dictionary<string, ClassCoverage>();

    /// <summary>What a capture with this scope can never hold, whatever the document.</summary>
    public List<NotCapturedArea> NotCaptured { get; set; } = new List<NotCapturedArea>();
}

/// <summary>The elements of one class. The last three do not overlap, so their sum is at most <see cref="Present"/>.</summary>
public class ClassCoverage
{
    /// <summary>Elements in the document.</summary>
    public int Present { get; set; }

    /// <summary>Walked: members and parameters were read.</summary>
    public int Captured { get; set; }

    /// <summary>There only for their geometry.</summary>
    public int GeometryOnly { get; set; }

    /// <summary>Reached only by reference; see <see cref="Node.Stub"/>.</summary>
    public int Stub { get; set; }

    /// <summary>Elements outside the scope, with no node. A method, because the file does not store what follows from the rest.</summary>
    public long OutOfScope() => (long)Present - Captured - GeometryOnly - Stub;
}

/// <summary>One thing a capture does not hold, and why.</summary>
public class NotCapturedArea
{
    public string? Area { get; set; }

    public string? Reason { get; set; }

    /// <summary>The API members it is about, as <c>Namespace.Type.Member</c>. Null when it is not about members.</summary>
    public List<string>? Members { get; set; }
}
