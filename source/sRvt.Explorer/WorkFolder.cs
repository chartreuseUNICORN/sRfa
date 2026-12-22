namespace sRvt.Explorer;

/// <summary>
/// A temporary folder for one open capture. It can hold a copy of the capture, and so private data: it goes away
/// when the capture is closed, and one that a killed process left goes away at the next start.
/// </summary>
internal sealed class WorkFolder : IDisposable
{
    private const string LockName = "in-use";

    private readonly FileStream _lock;

    public WorkFolder(string? root = null)
    {
        Path = System.IO.Path.Combine(root ?? DefaultRoot, Guid.NewGuid().ToString("N"));
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(Path);
        else
            Directory.CreateDirectory(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        _lock = new FileStream(System.IO.Path.Combine(Path, LockName), FileMode.CreateNew, FileAccess.Write, FileShare.None);
    }

    public static string DefaultRoot { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "srvt-explorer");

    public string Path { get; }

    /// <summary>Delete the folders that no running process holds.</summary>
    public static void DeleteLeftovers(string? root = null)
    {
        root ??= DefaultRoot;
        if (!Directory.Exists(root))
            return;

        foreach (var folder in Directory.GetDirectories(root))
        {
            try
            {
                // Fails while its owner runs. A folder without the file is one whose owner is only just making it.
                new FileStream(System.IO.Path.Combine(folder, LockName), FileMode.Open, FileAccess.Write, FileShare.None).Dispose();
                Directory.Delete(folder, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // In use, or for the next start.
            }
        }
    }

    public void Dispose()
    {
        _lock.Dispose();
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The next start tries again.
        }
    }
}
