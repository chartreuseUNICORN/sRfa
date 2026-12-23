using System.Text.Json;

namespace sRvt.Explorer;

/// <summary>
/// What one feature adds to the explorers, from <c>contributions/&lt;feature&gt;.json</c>. A feature gets its commands,
/// keys, settings and colors by adding such a file; no list elsewhere names it.
/// </summary>
internal sealed record Contribution
{
    public IReadOnlyList<CommandInfo> Commands { get; init; } = [];
    public IReadOnlyList<ContextInfo> Contexts { get; init; } = [];
    public IReadOnlyList<KeybindingEntry> Keybindings { get; init; } = [];
    public IReadOnlyList<SettingInfo> Settings { get; init; } = [];
    public IReadOnlyList<ColorInfo> Colors { get; init; } = [];
    public IReadOnlyList<EmphasisInfo> Emphasis { get; init; } = [];
}

/// <param name="Id">Such as <c>rows.down</c>. What it does is up to each explorer, which registers it under this name.</param>
/// <param name="Title">For the help.</param>
/// <param name="Group">The heading in the help.</param>
/// <param name="Names">What can be typed after a colon for it, besides the id.</param>
/// <param name="Argument">What can follow the name. Null when nothing can.</param>
internal sealed record CommandInfo(string Id, string Title, string Group, IReadOnlyList<string>? Names = null, string? Argument = null);

/// <summary>A name that a <c>when</c> can use. The explorer says whether it holds.</summary>
internal sealed record ContextInfo(string Id, string Description);

/// <param name="Key">As a person writes it, such as <c>ctrl+enter</c> or <c>g g</c>. Null only with a command that is taken away.</param>
/// <param name="Command">An id. With a minus before it, the earlier bindings of that command go away, or the one with this key.</param>
/// <param name="When">Names of contexts joined by <c>&amp;&amp;</c>, each with an optional <c>!</c>. Null for always.</param>
internal sealed record KeybindingEntry(string? Key, string? Command, string? When = null, JsonElement? Args = null);

/// <param name="Type">A type of JSON Schema: string, number, boolean, array or object.</param>
/// <param name="Options">The values that are allowed. Null for any of the type.</param>
/// <param name="Items">For an array, the JSON Schema of an item, for editors.</param>
internal sealed record SettingInfo(
    string Id, string Type, JsonElement Default, string Description, double? Minimum = null, double? Maximum = null,
    IReadOnlyList<string>? Options = null, JsonElement? Items = null);

/// <param name="Light">In a light theme that does not name it, as <c>#rrggbb</c>.</param>
internal sealed record ColorInfo(string Id, string Light, string Dark, string Description);

/// <summary>How values that have something in common stand out. Of several that fit a value, the later goes over the earlier.</summary>
/// <param name="Id">A shape (atomic, composite), a type of value (int, bool, class ...), or for one class <c>class.Wall</c>.</param>
internal sealed record EmphasisInfo(string Id, Emphasis Light, Emphasis Dark, string Description);

/// <param name="Color">Null, or <c>none</c>, for the color of the text around it.</param>
/// <param name="Style">Any of bold, italic and underline, with spaces between. Null to leave it as it is; empty for plain.</param>
internal sealed record Emphasis(string? Color = null, string? Style = null);
