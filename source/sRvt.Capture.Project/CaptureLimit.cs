using System;
using System.Globalization;
using System.Threading;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>Runs a capture for no longer than a limit. Revit-free.</summary>
public static class CaptureLimit
{
    /// <summary>What a capture of every element may take at least, however small the model.</summary>
    public static readonly TimeSpan Floor = TimeSpan.FromMinutes(15);

    /// <summary>
    /// What it may take more for each element, types included. A model of 28,551 elements was estimated at 22
    /// minutes in December 2026, about 46 ms an element; this is twice that and more, as models differ.
    /// </summary>
    public static readonly TimeSpan PerElement = TimeSpan.FromMilliseconds(100);

    /// <summary>What it may take at most, however large the model: reached at 135,000 elements.</summary>
    public static readonly TimeSpan Ceiling = TimeSpan.FromHours(4);

    /// <summary>
    /// The limit of a capture of every element of a document with this many elements, types included:
    /// <see cref="Floor"/> plus <see cref="PerElement"/> for each, at most <see cref="Ceiling"/>. One call into
    /// Revit cannot be interrupted, so a capture may end a little later.
    /// </summary>
    public static TimeSpan ForElements(int elements)
    {
        var limit = Floor + TimeSpan.FromTicks(PerElement.Ticks * Math.Max(0, elements));
        if (limit > Ceiling)
            limit = Ceiling;
        // A whole number of minutes, so that the limit enforced is the one that Minutes shows.
        return TimeSpan.FromTicks((limit.Ticks + TimeSpan.TicksPerMinute - 1) / TimeSpan.TicksPerMinute * TimeSpan.TicksPerMinute);
    }

    /// <summary>The rule of <see cref="ForElements"/> in words, for a person.</summary>
    public static string Rule => string.Format(CultureInfo.InvariantCulture,
        "{0} minutes and {1} seconds for each element, at most {2} hours",
        Floor.TotalMinutes, PerElement.TotalSeconds, Ceiling.TotalHours);

    /// <summary>A limit in whole minutes, rounded up, as a person reads it.</summary>
    public static string Minutes(TimeSpan limit) =>
        Math.Ceiling(limit.TotalMinutes).ToString(CultureInfo.InvariantCulture) + " minutes";

    /// <summary>Whether the exception is the capture being stopped, and not one that something it read threw.</summary>
    public static bool IsStop(Exception exception, CancellationToken cancellation) =>
        exception is OperationCanceledException && cancellation.IsCancellationRequested;

    /// <summary>
    /// Whether the exception ends the capture, where any other costs only the element in hand: the capture was stopped, or
    /// its temporary file failed, for example because the disk is full.
    /// </summary>
    public static bool EndsCapture(Exception exception, CancellationToken cancellation) =>
        exception is SpoolFileException || IsStop(exception, cancellation);

    /// <param name="limit">Null for no limit.</param>
    /// <param name="capture">Must stop when the token says so.</param>
    /// <returns>Null when the limit passed first.</returns>
    public static T? Run<T>(TimeSpan? limit, Func<CancellationToken, T> capture) where T : class
    {
        using var source = new CancellationTokenSource(limit ?? Timeout.InfiniteTimeSpan);
        try
        {
            return capture(source.Token);
        }
        catch (Exception exception) when (IsStop(exception, source.Token))
        {
            return null;
        }
    }
}
