using System;
using System.Collections.Generic;
using System.Globalization;

namespace sRvt.Capture.Project;

/// <summary>
/// Where a reference leads into a linked file it ends in a text that says what comes next, and not in a reference
/// that a reader would follow. Revit-free.
/// </summary>
internal static class LinkReference
{
    private static readonly HashSet<string> Links = new(StringComparer.Ordinal)
    {
        "Autodesk.Revit.DB.RevitLinkInstance", "Autodesk.Revit.DB.RevitLinkType", "Autodesk.Revit.DB.CADLinkType",
        "Autodesk.Revit.DB.PointCloudInstance", "Autodesk.Revit.DB.PointCloudType", "Autodesk.Revit.DB.Architecture.TopographyLinkType"
    };

    /// <summary>Whether a class, by its full name, stands for a linked file or for a place it is linked at.</summary>
    public static bool IsLink(string? className) => className is not null && Links.Contains(className);

    /// <summary>
    /// Whether a reference from one class to another leads into a link. One between the parts of a link does not:
    /// an instance names its type, and an imported drawing the file it is linked from.
    /// </summary>
    public static bool Enters(string? from, string? to) => IsLink(to) && !IsLink(from) && from != "Autodesk.Revit.DB.ImportInstance";

    /// <summary><c>(ElementId)Name &lt;Class&gt;</c>. The class without its namespace.</summary>
    public static string Text(long id, string? name, string? className) =>
        string.Format(CultureInfo.InvariantCulture, "({0}){1} <{2}>", id, name, className?.Substring(className.LastIndexOf('.') + 1));

    /// <summary>An element of a linked file that is not loaded, so that only its id is known.</summary>
    public static string NotLoaded(long id) => string.Format(CultureInfo.InvariantCulture, "({0}) <link not loaded>", id);
}
