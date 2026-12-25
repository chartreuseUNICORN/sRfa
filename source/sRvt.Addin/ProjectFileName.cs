using System;

namespace sRvt.Addin;

/// <summary>
/// The name a project capture is saved under. The type chosen in the save dialog decides whether the file
/// is a package (docs/FORMAT.md, "Packages"), because neither WinForms nor Windows handles an extension of two parts. Free of Revit and of
/// WinForms, so the headless tests compile it in.
/// </summary>
internal static class ProjectFileName
{
    /// <summary>What the suggested name ends in. Matches the first entry of <see cref="Filter"/>.</summary>
    public const string Extension = ".project.zip";

    public const string Filter =
        "Project capture (*.zip)|*.zip|Readable project capture, much larger (*.json)|*.json|All files (*.*)|*.*";

    private static readonly string[] Endings = { ".json.gz", ".json", ".gz", ".zip" };

    /// <param name="path">As typed, or as Windows changed it.</param>
    /// <param name="filterIndex">Which entry of <see cref="Filter"/> was chosen, from 1.</param>
    public static string For(string path, int filterIndex)
    {
        string? ending = filterIndex switch { 1 => ".zip", 2 => ".json", _ => null };
        if (ending is null) return path;

        foreach (string old in Endings)
        {
            if (path.EndsWith(old, StringComparison.OrdinalIgnoreCase))
                return path.Substring(0, path.Length - old.Length) + ending;
        }

        return path + ending;
    }
}
