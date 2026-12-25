using System.Diagnostics;
using System.Text.Json;
using sRvt.Index;

namespace sRvt.Explorer;

/// <param name="State"><c>none</c>, <c>opening</c>, <c>open</c> or <c>failed</c>.</param>
/// <param name="Name">The file's name.</param>
/// <param name="Error">Why it could not be opened.</param>
/// <param name="Seconds">How long opening has taken so far.</param>
internal sealed record WorkspaceStatus(string State, string? Name = null, string? Error = null, double? Seconds = null);

/// <summary>The one capture that the explorer has open, and the opening of another in its place.</summary>
internal sealed class Workspace : IDisposable
{
    private readonly object _gate = new();
    private readonly ReaderWriterLockSlim _use = new();
    private readonly string? _root;
    private readonly Stopwatch _clock = new();
    private OpenCapture? _capture;
    private WorkspaceStatus _status = new("none");
    private Task _opening = Task.CompletedTask;

    /// <param name="root">Where temporary folders go. Null: a folder of the user's temporary folder.</param>
    public Workspace(string? root = null)
    {
        _root = root;
        WorkFolder.DeleteLeftovers(root);
    }

    public WorkspaceStatus Status
    {
        get
        {
            lock (_gate)
                return _status.State == "opening" ? _status with { Seconds = _clock.Elapsed.TotalSeconds } : _status;
        }
    }

    public WorkFolder NewWorkFolder() => new(_root);

    /// <summary>Start to open a capture. False when another is being opened; <paramref name="work"/> is then deleted.</summary>
    public bool TryOpen(string path, WorkFolder work)
    {
        lock (_gate)
        {
            if (_status.State == "opening")
            {
                work.Dispose();
                return false;
            }

            _status = new WorkspaceStatus("opening", Path.GetFileName(path));
            _clock.Restart();
            _opening = Task.Run(() => Open(path, work));
            return true;
        }
    }

    public Task Opened()
    {
        lock (_gate)
            return _opening;
    }

    /// <summary>Use the open capture, which stays open until <paramref name="use"/> returns. Null when none is open.</summary>
    public T? With<T>(Func<OpenCapture, T?> use) where T : class
    {
        _use.EnterReadLock();
        try
        {
            return _capture is null ? null : use(_capture);
        }
        finally
        {
            _use.ExitReadLock();
        }
    }

    public void Dispose()
    {
        // Not disposed under an opening that still runs: that one closes what it opened when the process ends.
        Opened().Wait(TimeSpan.FromSeconds(5));
        Replace(null);
    }

    private void Open(string path, WorkFolder work)
    {
        var name = Path.GetFileName(path);
        // Closed first: the new one may be the same file, whose index would then be in use.
        Replace(null);
        WorkspaceStatus status;
        try
        {
            Replace(OpenCapture.Open(path, work));
            status = new WorkspaceStatus("open", name);
            // Building an index leaves hundreds of megabytes of garbage, and browsing makes too little to collect it.
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or IOException or UnauthorizedAccessException
                                       or CaptureIndexException or InvalidOperationException or ArgumentException)
        {
            status = new WorkspaceStatus("failed", name, ex.Message);
        }
        catch (Exception ex)
        {
            status = new WorkspaceStatus("failed", name, $"Unexpected error ({ex.GetType().Name}): {ex.Message}");
        }

        lock (_gate)
            _status = status;
    }

    private void Replace(OpenCapture? capture)
    {
        _use.EnterWriteLock();
        try
        {
            _capture?.Dispose();
            _capture = capture;
        }
        finally
        {
            _use.ExitWriteLock();
        }
    }
}
