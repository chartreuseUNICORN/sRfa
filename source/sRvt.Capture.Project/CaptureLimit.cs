using System;
using System.Threading;

namespace sRvt.Capture.Project;

/// <summary>Runs a capture for no longer than a limit. Revit-free.</summary>
public static class CaptureLimit
{
    /// <summary>For a capture of every element. One call into Revit cannot be interrupted, so it may end later.</summary>
    public static readonly TimeSpan EveryElement = TimeSpan.FromMinutes(15);

    /// <summary>Whether the exception is the capture being stopped, and not one that something it read threw.</summary>
    public static bool IsStop(Exception exception, CancellationToken cancellation) =>
        exception is OperationCanceledException && cancellation.IsCancellationRequested;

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
