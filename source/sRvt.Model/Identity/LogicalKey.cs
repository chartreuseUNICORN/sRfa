// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace sRvt.Identity;

/// <summary>What a <see cref="LogicalKey"/> identifies an object by.</summary>
public enum LogicalKeyKind
{
    /// <summary>A built-in name in the <see cref="BuiltInRefs"/> form; the same in every document.</summary>
    BuiltIn,

    /// <summary>Class, category, name and qualifiers: styles, levels, filters, materials, patterns, templates.</summary>
    Named,

    /// <summary>Class, category, family name and type name.</summary>
    Type,

    /// <summary>Source document, class and <c>UniqueId</c>: the fallback, which no unrelated document matches.</summary>
    Instance
}

/// <summary>
/// What identifies an object across documents, where <c>ElementId</c> and <c>UniqueId</c> do not
/// carry over. Immutable; equality is ordinal, so names differing only by case are different keys.
/// </summary>
/// <remarks>
/// <para>
/// <b>Text form</b> (<see cref="ToString"/>, read back by <see cref="Parse"/>): the kind, a colon,
/// then the parts separated by <c>|</c>. In a part, <c>\</c> is written <c>\\</c> and <c>|</c> is
/// written <c>\|</c>; an absent part is <c>\0</c>, which differs from an empty one. Each key has
/// exactly one text, and nothing else parses.
/// </para>
/// <para>
/// <b>A key is not unique.</b> Names can repeat, so one key may stand for several objects.
/// </para>
/// <para>
/// <b>Some names are localized.</b> Built-in content that the capture can recognize is keyed without
/// its name. Content that shipped with a template, and system families, are not recognized, so their
/// keys match only between documents made in the same UI language (docs/FORMAT.md).
/// </para>
/// </remarks>
public sealed class LogicalKey : IEquatable<LogicalKey>
{
    private static readonly string[] KindNames = { "builtIn", "named", "type", "instance" };

    private readonly string _text;

    private LogicalKey(LogicalKeyKind kind, params string?[] parts)
    {
        if (Problem(kind, parts) is { } problem)
            throw new ArgumentException(problem);

        Kind = kind;
        LeavesOutName = kind == LogicalKeyKind.Named && parts[2] is null;
        HasSourceDocument = kind != LogicalKeyKind.Instance || parts[0] is not null;
        _text = KindNames[(int)kind] + ":" + string.Join("|", parts.Select(Escape));
    }

    public LogicalKeyKind Kind { get; }

    /// <summary>False for an instance key whose capture named no source: its UniqueId could belong to any document.</summary>
    internal bool HasSourceDocument { get; }

    /// <summary>True when the object is identified without its name, so objects sharing the key may have different names.</summary>
    internal bool LeavesOutName { get; }

    /// <param name="name">A name <see cref="BuiltInRefs.IsBuiltIn"/> accepts, e.g. <c>BuiltInCategory.OST_Walls</c>.</param>
    public static LogicalKey BuiltIn(string name) => new(LogicalKeyKind.BuiltIn, name);

    /// <param name="className">Runtime type name, as in <see cref="Node.Class"/>.</param>
    /// <param name="category">As in <see cref="Node.Category"/>.</param>
    /// <param name="name">Null when the other parts identify the object without it.</param>
    /// <param name="qualifiers">See <see cref="KeyRules"/> for the ones each class uses.</param>
    public static LogicalKey Named(string className, string? category, string? name, params string?[] qualifiers) =>
        new(LogicalKeyKind.Named, new[] { className, category, name }.Concat(qualifiers).ToArray());

    public static LogicalKey Type(string className, string? category, string familyName, string typeName) =>
        new(LogicalKeyKind.Type, className, category, familyName, typeName);

    /// <param name="document">The source document's identity, or null when it is unknown.</param>
    /// <param name="className">
    /// Runtime type name, or null when unknown. A title is a weak document identity, so one title
    /// and one UniqueId on objects of different classes must not match.
    /// </param>
    /// <param name="uniqueId">The node key in that document.</param>
    public static LogicalKey Instance(string? document, string? className, string uniqueId) =>
        new(LogicalKeyKind.Instance, document, className, uniqueId);

    /// <exception cref="FormatException"><paramref name="text"/> is not the text form of a key.</exception>
    public static LogicalKey Parse(string text)
    {
        if (text is null) throw new ArgumentNullException(nameof(text));

        var colon = text.IndexOf(':');
        var kind = colon < 0 ? -1 : Array.IndexOf(KindNames, text.Substring(0, colon));
        if (kind < 0)
            throw new FormatException($"'{text}' does not start with a logical key kind.");

        var parts = SplitParts(text, colon + 1);
        if (Problem((LogicalKeyKind)kind, parts) is { } problem)
            throw new FormatException($"'{text}' is not a logical key: {problem}");

        return new LogicalKey((LogicalKeyKind)kind, parts);
    }

    public bool Equals(LogicalKey? other) => other is not null && string.Equals(_text, other._text, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as LogicalKey);

    public override int GetHashCode() => StringComparer.Ordinal.GetHashCode(_text);

    public override string ToString() => _text;

    private static string? Problem(LogicalKeyKind kind, string?[] parts) => kind switch
    {
        LogicalKeyKind.BuiltIn when parts.Length != 1 || !BuiltInRefs.IsBuiltIn(parts[0]) =>
            "a built-in key is one built-in name.",
        LogicalKeyKind.Named when parts.Length < 3 || string.IsNullOrEmpty(parts[0]) =>
            "a named key is a class, a category, a name and any qualifiers.",
        LogicalKeyKind.Type when parts.Length != 4 || string.IsNullOrEmpty(parts[0]) || parts[2] is null || parts[3] is null =>
            "a type key is a class, a category, a family name and a type name.",
        LogicalKeyKind.Instance when parts.Length != 3 || string.IsNullOrEmpty(parts[2]) =>
            "an instance key is a source document, a class and a UniqueId.",
        _ => null
    };

    private static string Escape(string? part) =>
        part is null ? "\\0" : part.Replace("\\", "\\\\").Replace("|", "\\|");

    private static string?[] SplitParts(string text, int start)
    {
        var parts = new List<string?>();
        var part = new StringBuilder();
        var absent = false;

        for (var i = start; i < text.Length; i++)
        {
            var c = text[i];
            if (c == '|')
            {
                parts.Add(absent ? null : part.ToString());
                part.Clear();
                absent = false;
                continue;
            }

            if (absent)
                throw new FormatException($"'{text}' has text after an absent part.");

            if (c != '\\')
            {
                part.Append(c);
                continue;
            }

            var escaped = ++i < text.Length ? text[i] : ' ';
            if (escaped == '\\' || escaped == '|')
                part.Append(escaped);
            else if (escaped == '0' && part.Length == 0)
                absent = true;
            else
                throw new FormatException($"'{text}' has an unknown escape.");
        }

        parts.Add(absent ? null : part.ToString());
        return parts.ToArray();
    }
}
