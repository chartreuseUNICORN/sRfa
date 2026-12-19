namespace sRvt.Index;

/// <summary>Why an index cannot be used.</summary>
public enum IndexProblem
{
    /// <summary>The file is not an sRvt index at all. It is never overwritten.</summary>
    NotAnIndex,

    /// <summary>An index in a layout, or of a capture format, that this library does not read.</summary>
    OtherVersion,

    /// <summary>An index of something else than the capture as it is now: an older state of it, or another file.</summary>
    OtherCapture,

    /// <summary>An index that is incomplete or corrupt.</summary>
    Damaged
}

/// <summary>An index that must not be used. Building it again solves every problem but <see cref="IndexProblem.NotAnIndex"/>.</summary>
public sealed class CaptureIndexException(IndexProblem problem, string message, Exception? inner = null) : IOException(message, inner)
{
    public IndexProblem Problem { get; } = problem;
}
