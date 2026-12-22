using System;
using System.Diagnostics;
using System.Globalization;

namespace sRvt.Capture.Project;

/// <summary>
/// Has Revit free the API objects that the garbage collector has released, every so often during a capture.
/// Revit does that by itself only when a command returns to it, and a capture is one long command. Revit-free.
/// </summary>
/// <remarks>
/// <para>
/// Call <see cref="IfDue"/> on the thread of the API, and only between elements: a purge frees the native part of
/// every released object, and a face, edge or category may need that of the solid or map it came from, which may be
/// released while the part is still held. <see cref="Held"/> is about the same objects during one call.
/// </para>
/// <para>
/// It never starts a garbage collection. A purge that throws is not repeated and does not end the capture, which is
/// then as it was without purges: slower, and the same content. Only the timings say so, because what a capture
/// holds must not depend on time.
/// </para>
/// </remarks>
internal sealed class ReleasedObjectPurge
{
    /// <summary>
    /// The least time from the end of one purge to the start of the next. Short enough that few objects wait: the
    /// capture that this is for gained about a million handles in some ten minutes, so about a thousand in this time.
    /// Long enough that a purge with little to do costs nothing: 5 ms each would be 1%.
    /// </summary>
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);

    private static readonly long IntervalTicks = (long)(Interval.TotalSeconds * Stopwatch.Frequency);

    private readonly Action _purge;
    private readonly Func<long> _clock;
    private long _last;
    private long _ticks;
    private int _count;
    private string? _failure;

    /// <param name="purge">Revit's <c>Application.PurgeReleasedAPIObjects</c>.</param>
    /// <param name="clock">In <see cref="Stopwatch"/> ticks. Null for the real one.</param>
    public ReleasedObjectPurge(Action purge, Func<long>? clock = null)
    {
        _purge = purge;
        _clock = clock ?? Stopwatch.GetTimestamp;
        _last = _clock();
    }

    /// <summary>Purge, unless the last one was less than <see cref="Interval"/> ago or one has failed.</summary>
    public void IfDue()
    {
        if (_failure is not null)
            return;

        var start = _clock();
        if (start - _last < IntervalTicks)
            return;

        try
        {
            _purge();
        }
        catch (Exception exception)
        {
            _failure = exception.GetType().FullName;
        }

        _last = _clock();
        _ticks += _last - start;
        _count++;
    }

    /// <summary>One line for the report of a run.</summary>
    public string Line() =>
        string.Format(CultureInfo.InvariantCulture, "  released API objects: {0} purges, {1:0} ms, which the areas include",
            _count, _ticks * 1000.0 / Stopwatch.Frequency)
        + (_failure is null ? "" : $"; the last threw {_failure}, and none followed");
}
