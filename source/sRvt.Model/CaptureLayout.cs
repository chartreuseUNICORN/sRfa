namespace sRvt;

/// <summary>The white space of a project capture file. Only white space differs; the content is the same.</summary>
public enum CaptureLayout
{
    /// <summary>The default: one node, shape, type or parameter definition per line, everything else compact.</summary>
    Lines,

    /// <summary>Two spaces for each level, as version 1's <c>.project.json</c> was.</summary>
    Indented
}
