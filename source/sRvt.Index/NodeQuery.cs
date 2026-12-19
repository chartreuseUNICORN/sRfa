namespace sRvt.Index;

/// <summary>Selects the nodes that match everything that is set. Texts match exactly, case included.</summary>
public sealed class NodeQuery
{
    /// <summary>A full name, or a name in <c>Autodesk.Revit.DB</c>. Derived classes do not match.</summary>
    public string? Class { get; set; }

    /// <summary>A <c>BuiltInCategory</c> name.</summary>
    public string? Category { get; set; }

    public string? Name { get; set; }

    /// <summary>A part of the name, whatever the case of its letters.</summary>
    public string? NameContains { get; set; }

    /// <summary>At most <see cref="CaptureIndex.MaxValueTests"/>.</summary>
    public List<ValueTest> Values { get; } = [];
}

/// <summary>A condition on one value of a node. A node without the value does not match, and so neither does a stub.</summary>
public sealed class ValueTest
{
    private ValueTest(string name, bool isParameter) => (Name, IsParameter) = (name, isParameter);

    /// <summary>The parameter with this <see cref="ParameterEntry.Key"/>, of any kind.</summary>
    public static ValueTest Parameter(string key) => new(key, true);

    /// <summary>The member at this path, such as <c>Definition.IsItemized</c>.</summary>
    public static ValueTest Member(string path) => new(path, false);

    internal string Name { get; }

    internal bool IsParameter { get; }

    /// <summary>The value's text is this, or its number is when this is one.</summary>
    public string? EqualTo { get; set; }

    /// <summary>The value is a number, and at least this.</summary>
    public double? Min { get; set; }

    /// <summary>The value is a number, and at most this.</summary>
    public double? Max { get; set; }

    public ValueState? State { get; set; }
}
