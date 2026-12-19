namespace sRvt.Index;

/// <summary>
/// The text of where a value is in its node: <c>Definition.Fields[2].Name</c>. The key of a map, and a member
/// name that is no identifier, is in quotes: <c>GetEndPoint['0'].X</c>.
/// </summary>
internal static class ValuePath
{
    public static string Member(string? parent, string name) =>
        !IsIdentifier(name) ? Entry(parent, name) : parent is null ? name : parent + "." + name;

    public static string Entry(string? parent, string key) =>
        parent + "['" + key.Replace(@"\", @"\\").Replace("'", @"\'") + "']";

    public static string Item(string parent, int index) => FormattableString.Invariant($"{parent}[{index}]");

    public static string Parameter(string kind, string key) => Entry("parameters", kind + ":" + key);

    public static string FaceMaterials(int shape) => FormattableString.Invariant($"geometry.shapes[{shape}].faceMaterials");

    private static bool IsIdentifier(string name) =>
        name.Length > 0 && !char.IsAsciiDigit(name[0]) && name.All(c => char.IsAsciiLetterOrDigit(c) || c == '_');
}
