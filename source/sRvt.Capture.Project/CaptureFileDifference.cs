using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace sRvt.Capture.Project;

/// <summary>
/// Compares two capture files as they are read, so that their size does not matter. Revit-free.
/// </summary>
internal static class CaptureFileDifference
{
    private const int Context = 60;

    public static bool SameBytes(string left, string right)
    {
        using var a = new BufferedStream(File.OpenRead(left), 1 << 16);
        using var b = new BufferedStream(File.OpenRead(right), 1 << 16);
        if (a.Length != b.Length)
            return false;

        int value;
        while ((value = a.ReadByte()) >= 0)
        {
            if (value != b.ReadByte())
                return false;
        }

        return true;
    }

    /// <summary>
    /// The JSON path of the first difference between two files that <c>CanonicalJson</c> wrote, in document
    /// order, and what differs. Null when no line differs.
    /// </summary>
    /// <remarks>
    /// It reads the indentation, not the JSON: canonical text has one key or item in a line, and two spaces for
    /// each level.
    /// </remarks>
    public static string? First(string left, string right)
    {
        using var a = new StreamReader(left, Encoding.UTF8);
        using var b = new StreamReader(right, Encoding.UTF8);

        // The key or the index at each level, down to the last line read.
        var place = new List<(string? Key, int Index)>();
        while (true)
        {
            var x = Line(a);
            var y = Line(b);
            if (x is null && y is null)
                return null;
            if (x is null || y is null || (x != y && (IsBlank(x) || IsBlank(y))))
                return Path(place) + " (one file ends here)";

            if (x != y)
                return Describe(place, x, y);

            Enter(place, x);
        }
    }

    /// <summary>Without the comma: whether something follows is for the next line to say.</summary>
    private static string? Line(StreamReader reader)
    {
        var line = reader.ReadLine();
        return line is not null && line.EndsWith(",", StringComparison.Ordinal) ? line.Substring(0, line.Length - 1) : line;
    }

    private static string Describe(List<(string? Key, int Index)> place, string x, string y)
    {
        if (IsEnd(x) || IsEnd(y))
        {
            var longer = IsEnd(x) ? y : x;
            Enter(place, longer);
            return Path(place) + (IsEnd(x) && IsEnd(y) ? " (" + x.Trim() + " vs " + y.Trim() + ")" : IsEnd(x) ? " (only in the second)" : " (only in the first)");
        }

        var (xKey, xValue) = Split(x);
        var (yKey, yValue) = Split(y);
        Enter(place, x);
        if (xKey != yKey)
        {
            if (place.Count > 0)
                place.RemoveAt(place.Count - 1);
            return Path(place) + " (key '" + xKey + "' vs '" + yKey + "')";
        }

        var same = 0;
        while (same < Math.Min(xValue.Length, yValue.Length) && xValue[same] == yValue[same])
            same++;
        return Path(place) + " (" + Clip(xValue, same) + " vs " + Clip(yValue, same) + ")";
    }

    private static void Enter(List<(string? Key, int Index)> place, string line)
    {
        var depth = Depth(line);
        if (IsEnd(line) || depth == 0)
        {
            place.RemoveRange(Math.Min(depth, place.Count), place.Count - Math.Min(depth, place.Count));
            return;
        }

        var index = place.Count >= depth ? place[depth - 1].Index + 1 : 0;
        place.RemoveRange(Math.Min(depth - 1, place.Count), place.Count - Math.Min(depth - 1, place.Count));
        place.Add((Split(line).Key, index));
    }

    private static int Depth(string line) => (line.Length - line.TrimStart(' ').Length) / 2;

    /// <summary>Canonical text has no such line: the file was cut off in the indentation.</summary>
    private static bool IsBlank(string line) => line.Trim(' ').Length == 0;

    private static bool IsEnd(string line) => line.TrimStart(' ') is "}" or "]";

    /// <summary>The key as it is written, or null for an item of a list, and the rest of the line.</summary>
    private static (string? Key, string Value) Split(string line)
    {
        var text = line.TrimStart(' ');
        if (!text.StartsWith("\"", StringComparison.Ordinal))
            return (null, text);

        var end = 1;
        while (end < text.Length && text[end] != '"')
            end += text[end] == '\\' ? 2 : 1;
        return end < text.Length && string.CompareOrdinal(text, end, "\": ", 0, 3) == 0
            ? (text.Substring(1, end - 1), text.Substring(end + 3))
            : (null, text);
    }

    private static string Path(IEnumerable<(string? Key, int Index)> place) =>
        "$" + string.Concat(place.Select(p => p.Key is null ? "[" + p.Index.ToString(CultureInfo.InvariantCulture) + "]" : "['" + p.Key + "']"));

    /// <summary>The text around the first character that differs.</summary>
    private static string Clip(string text, int at)
    {
        var start = text.Length <= 2 * Context ? 0 : Math.Max(0, at - Context);
        var end = text.Length <= 2 * Context ? text.Length : Math.Min(text.Length, at + Context);
        return (start > 0 ? "..." : "") + text.Substring(start, end - start) + (end < text.Length ? "..." : "");
    }
}
