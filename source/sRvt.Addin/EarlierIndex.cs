using System;
using System.IO;
using System.Linq;
using System.Text;

namespace sRvt.Addin;

/// <summary>
/// The index that <c>srvt index</c> or <c>srvt query</c> has put beside a capture. It keeps what that capture
/// held, such as everything that a new one at the same path has removed. Free of Revit, like
/// <see cref="ProjectCaptureFlow"/>.
/// </summary>
/// <remarks>
/// Nothing in the add-in may reference <c>sRvt.Index</c>, so the name and the mark of an index are repeated
/// here. <c>sRvt.Index.Tests</c> compiles this file in and checks it with an index that the library made.
/// </remarks>
internal static class EarlierIndex
{
    private const string Suffix = ".index.sqlite";

    private const string Where = "Beside the file you chose there is one with the same name and " + Suffix + " added. ";

    /// <summary>The start of every SQLite file (sqlite.org/fileformat.html).</summary>
    private static readonly byte[] Sqlite = Encoding.ASCII.GetBytes("SQLite format 3\0");

    /// <summary>SQLite's <c>application_id</c>, at byte 68. In an sRvt index it is "sRvt".</summary>
    private static readonly byte[] ApplicationId = Encoding.ASCII.GetBytes("sRvt");

    /// <summary>
    /// Delete the index of the capture at <paramref name="capturePath"/>, if there is one. Any other file is left alone.
    /// </summary>
    /// <returns>Null when there is none now, and otherwise why not, without any path.</returns>
    public static string? Delete(string capturePath)
    {
        string path = Path.GetFullPath(capturePath) + Suffix;
        if (!File.Exists(path)) return null;

        try
        {
            if (!IsIndex(path))
            {
                return Where + "An index of the capture would have that name, but this is another kind of file, so it was "
                       + "not deleted. Move it, or choose another name for the capture.";
            }

            File.Delete(path);
            return null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Where + "It can hold the data of an earlier capture, also what you chose to remove from this one, and it could "
                   + "not be deleted. Close the program that has it open or delete it yourself, or choose another name for the capture.";
        }
    }

    private static bool IsIndex(string path)
    {
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var header = new byte[100];
        int length = 0;
        for (int read; length < header.Length && (read = file.Read(header, length, header.Length - length)) > 0;)
            length += read;

        return length == header.Length
               && header.Take(Sqlite.Length).SequenceEqual(Sqlite)
               && header.Skip(68).Take(ApplicationId.Length).SequenceEqual(ApplicationId);
    }
}
