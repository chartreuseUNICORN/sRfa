using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace sRvt.Explorer;

/// <param name="Keys">In the form of <see cref="KeySequence"/>.</param>
/// <param name="When">Contexts that must hold; one with a <c>!</c> before it must not.</param>
/// <param name="User">Whether it is from the file of the user.</param>
internal sealed record Keybinding(IReadOnlyList<string> Keys, string Command, IReadOnlyList<string> When, JsonElement? Args, bool User);

/// <param name="Type">light or dark.</param>
/// <param name="Colors">Every color that there is, as <c>#rgb</c>, <c>#rrggbb</c> or <c>#rrggbbaa</c>.</param>
/// <param name="Emphasis">In the order in which they apply.</param>
internal sealed record Theme(string Name, string Type, IReadOnlyDictionary<string, string> Colors, IReadOnlyList<KeyValuePair<string, Emphasis>> Emphasis);

/// <param name="File">The name of the file in the folder of the settings.</param>
internal sealed record SettingsProblem(string File, string Text);

/// <summary>
/// The settings, key bindings and themes that hold: those of every <see cref="Contribution"/>, and over them the files of the
/// user. What is wrong in a file of the user is left out and told in <see cref="Problems"/>; the rest of the file still counts.
/// </summary>
internal sealed partial record ExplorerSettings
{
    public const string SettingsFile = "settings.json";
    public const string KeybindingsFile = "keybindings.json";
    public const string ThemesFolder = "themes";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>As editors read the files of VS Code.</summary>
    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static readonly Lazy<Contribution> BuiltIn = new(ReadBuiltIn);

    /// <summary>All contributions as one.</summary>
    public static Contribution Defaults => BuiltIn.Value;

    public required string Folder { get; init; }
    public required IReadOnlyDictionary<string, JsonElement> Values { get; init; }
    public required IReadOnlyList<Theme> Themes { get; init; }

    /// <summary>Of several that fit a key, the last one goes first.</summary>
    public required IReadOnlyList<Keybinding> Keybindings { get; init; }

    public IReadOnlyList<CommandInfo> Commands => Defaults.Commands;
    public required IReadOnlyList<SettingsProblem> Problems { get; init; }

    public static string DefaultFolder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "sRvt", "explorer");

    /// <summary>Reads the files as they are now. A folder or a file that is not there counts as empty.</summary>
    public static ExplorerSettings Load(string? folder = null)
    {
        folder ??= DefaultFolder;
        var problems = new List<SettingsProblem>();
        var values = ReadValues(folder, problems);
        return new ExplorerSettings
        {
            Folder = folder, Values = values, Themes = ReadThemes(folder, values, problems), Keybindings = ReadKeybindings(folder, problems), Problems = problems
        };
    }

    /// <summary>The theme that the settings choose.</summary>
    /// <param name="dark">Whether the system is dark, which counts for <c>auto</c>.</param>
    public Theme ThemeFor(bool dark)
    {
        var name = Values["theme"].GetString();
        if (name == "auto")
            name = Values[dark ? "theme.dark" : "theme.light"].GetString();
        return Themes.First(theme => theme.Name == name);
    }

    private static Contribution ReadBuiltIn()
    {
        var assembly = Assembly.GetExecutingAssembly();
        // core first, so that a feature can bind over it.
        var all = assembly.GetManifestResourceNames().Where(n => n.StartsWith("contributions/", StringComparison.Ordinal))
            .OrderBy(n => n != "contributions/core.json").ThenBy(n => n, StringComparer.Ordinal).Select(name =>
            {
                using var stream = assembly.GetManifestResourceStream(name)!;
                return JsonSerializer.Deserialize<Contribution>(stream, Web)!;
            }).ToList();
        return new Contribution
        {
            Commands = all.SelectMany(c => c.Commands).ToList(),
            Contexts = all.SelectMany(c => c.Contexts).ToList(),
            Keybindings = all.SelectMany(c => c.Keybindings).ToList(),
            Settings = all.SelectMany(c => c.Settings).ToList(),
            Colors = all.SelectMany(c => c.Colors).ToList(),
            Emphasis = all.SelectMany(c => c.Emphasis).ToList()
        };
    }

    // ---- settings.json ----

    private static Dictionary<string, JsonElement> ReadValues(string folder, List<SettingsProblem> problems)
    {
        var values = Defaults.Settings.ToDictionary(s => s.Id, s => s.Default, StringComparer.Ordinal);
        if (Read(folder, SettingsFile, JsonValueKind.Object, problems) is not { } user)
            return values;

        var known = Defaults.Settings.ToDictionary(s => s.Id, StringComparer.Ordinal);
        foreach (var (id, value) in user.EnumerateObject().Select(p => (p.Name, p.Value)))
        {
            if (id == "$schema")
                continue;
            if (!known.TryGetValue(id, out var setting))
                problems.Add(new(SettingsFile, $"There is no setting \"{id}\"."));
            else if (Wrong(setting, value) is { } wrong)
                problems.Add(new(SettingsFile, $"\"{id}\" {wrong}."));
            else
                values[id] = value;
        }

        return values;
    }

    private static string? Wrong(SettingInfo setting, JsonElement value)
    {
        var fits = setting.Type switch
        {
            "string" => value.ValueKind == JsonValueKind.String,
            "number" => value.ValueKind == JsonValueKind.Number,
            "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
            "array" => value.ValueKind == JsonValueKind.Array,
            _ => value.ValueKind == JsonValueKind.Object
        };
        if (!fits)
            return $"must be of type {setting.Type}";
        if (setting.Type == "number" && (value.GetDouble() < setting.Minimum || value.GetDouble() > setting.Maximum))
            return $"must be from {setting.Minimum} to {setting.Maximum}";
        if (setting.Options is { } options && !options.Contains(value.GetString()))
            return "must be one of " + string.Join(", ", options);
        return setting.Id == "highlight.keywords" && !value.EnumerateArray().All(IsKeywords)
            ? "must have items such as { \"words\": [\"fire\"], \"color\": \"#c04000\", \"style\": \"bold\" }" : null;
    }

    private static bool IsKeywords(JsonElement item) =>
        item.ValueKind == JsonValueKind.Object && item.TryGetProperty("words", out var words) && words.ValueKind == JsonValueKind.Array
        && words.EnumerateArray().All(w => w.ValueKind == JsonValueKind.String) && ReadEmphasis(item) is not null;

    // ---- themes ----

    private static List<Theme> ReadThemes(string folder, Dictionary<string, JsonElement> values, List<SettingsProblem> problems)
    {
        var themes = new List<Theme> { BuiltInTheme("light", "light"), BuiltInTheme("dark", "dark") };
        foreach (var path in ThemeFiles(folder, problems))
        {
            var file = $"{ThemesFolder}/{Path.GetFileName(path)}";
            if (Read(folder, file, JsonValueKind.Object, problems) is not { } json)
                continue;
            var name = Path.GetFileNameWithoutExtension(path);
            var type = json.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
            if (type is not ("light" or "dark"))
            {
                problems.Add(new(file, "\"type\" must be light or dark."));
                continue;
            }

            var theme = BuiltInTheme(name, type);
            if (json.TryGetProperty("colors", out var colors))
                theme = theme with { Colors = Recolored(theme.Colors, colors, file, problems) };
            if (json.TryGetProperty("emphasis", out var emphasis))
                theme = theme with { Emphasis = Emphasized(theme.Emphasis, emphasis, file, problems) };
            themes.RemoveAll(other => other.Name == name);
            themes.Add(theme);
        }

        foreach (var id in new[] { "theme", "theme.light", "theme.dark" })
        {
            var name = values[id].GetString();
            if ((id == "theme" && name == "auto") || themes.Any(theme => theme.Name == name))
                continue;
            problems.Add(new(SettingsFile, $"\"{id}\": there is no theme \"{name}\". There are {string.Join(", ", themes.Select(theme => theme.Name))}."));
            values[id] = Defaults.Settings.First(s => s.Id == id).Default;
        }

        return themes.Select(theme => Customized(theme, themes, values, problems)).ToList();
    }

    private static Theme BuiltInTheme(string name, string type) =>
        new(name, type, Defaults.Colors.ToDictionary(c => c.Id, c => type == "dark" ? c.Dark : c.Light, StringComparer.Ordinal),
            Defaults.Emphasis.Select(e => KeyValuePair.Create(e.Id, type == "dark" ? e.Dark : e.Light)).ToList());

    private static IEnumerable<string> ThemeFiles(string folder, List<SettingsProblem> problems)
    {
        try
        {
            var themes = Path.Combine(folder, ThemesFolder);
            return Directory.Exists(themes) ? Directory.GetFiles(themes, "*.json").Order(StringComparer.Ordinal).ToList() : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(new(ThemesFolder, ex.Message));
            return [];
        }
    }

    /// <summary>
    /// The settings <c>colors</c> and <c>emphasis</c>: what is for every theme, and under <c>[name]</c> what is for one.
    /// </summary>
    private static Theme Customized(Theme theme, List<Theme> all, Dictionary<string, JsonElement> values, List<SettingsProblem> problems)
    {
        // What is for every theme is told once, not again for each.
        var told = theme == all[0] ? problems : [];
        foreach (var setting in new[] { "colors", "emphasis" })
        {
            var parts = values[setting].EnumerateObject().ToLookup(p => p.Name.StartsWith('['));
            foreach (var part in parts[true].Where(p => all.All(other => $"[{other.Name}]" != p.Name)))
                told.Add(new(SettingsFile, $"\"{setting}\": there is no theme \"{part.Name.Trim('[', ']')}\"."));
            theme = Over(theme, setting, values[setting], told);
            foreach (var part in parts[true].Where(p => p.Name == $"[{theme.Name}]"))
                theme = Over(theme, setting, part.Value, problems);
        }

        return theme;
    }

    private static Theme Over(Theme theme, string setting, JsonElement value, List<SettingsProblem> problems) => setting == "colors"
        ? theme with { Colors = Recolored(theme.Colors, value, SettingsFile, problems) }
        : theme with { Emphasis = Emphasized(theme.Emphasis, value, SettingsFile, problems) };

    private static Dictionary<string, string> Recolored(IReadOnlyDictionary<string, string> before, JsonElement from, string file, List<SettingsProblem> problems)
    {
        var colors = new Dictionary<string, string>(before, StringComparer.Ordinal);
        foreach (var (id, value) in Entries(from, "colors", file, problems))
        {
            if (!colors.ContainsKey(id))
                problems.Add(new(file, $"There is no color \"{id}\"."));
            else if (value.ValueKind != JsonValueKind.String || !Color().IsMatch(value.GetString()!))
                problems.Add(new(file, $"The color \"{id}\" must be like \"#1c2327\"."));
            else
                colors[id] = value.GetString()!;
        }

        return colors;
    }

    private static List<KeyValuePair<string, Emphasis>> Emphasized(
        IReadOnlyList<KeyValuePair<string, Emphasis>> before, JsonElement from, string file, List<SettingsProblem> problems)
    {
        var emphasis = before.ToList();
        foreach (var (id, value) in Entries(from, "emphasis", file, problems))
        {
            var at = emphasis.FindIndex(e => e.Key == id);
            if (at < 0 && !OneClass().IsMatch(id))
                problems.Add(new(file, $"There is no emphasis \"{id}\". There are {string.Join(", ", Defaults.Emphasis.Select(e => e.Id))}, and class.Wall for one class."));
            else if (ReadEmphasis(value) is not { } changed)
                problems.Add(new(file, $"The emphasis \"{id}\" must be like {{ \"color\": \"#1c2327\", \"style\": \"bold italic underline\" }}."));
            else if (at < 0)
                emphasis.Add(KeyValuePair.Create(id, changed));
            else
                emphasis[at] = KeyValuePair.Create(id, new Emphasis(changed.Color ?? emphasis[at].Value.Color, changed.Style ?? emphasis[at].Value.Style));
        }

        return emphasis;
    }

    private static IEnumerable<(string Id, JsonElement Value)> Entries(JsonElement from, string what, string file, List<SettingsProblem> problems)
    {
        if (from.ValueKind == JsonValueKind.Object)
            return from.EnumerateObject().Where(p => !p.Name.StartsWith('[')).Select(p => (p.Name, p.Value));
        problems.Add(new(file, $"\"{what}\" must be an object."));
        return [];
    }

    /// <summary>Null when it is not one.</summary>
    private static Emphasis? ReadEmphasis(JsonElement json)
    {
        if (json.ValueKind != JsonValueKind.Object)
            return null;
        string? color = null, style = null;
        if (json.TryGetProperty("color", out var c) && (c.ValueKind != JsonValueKind.String || ((color = c.GetString()) != "none" && !Color().IsMatch(color!))))
            return null;
        if (json.TryGetProperty("style", out var s) && (s.ValueKind != JsonValueKind.String
            || !(style = s.GetString())!.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => w is "bold" or "italic" or "underline")))
            return null;
        return new Emphasis(color, style);
    }

    /// <summary>Only what a terminal can show too.</summary>
    [GeneratedRegex(@"^#([0-9a-fA-F]{3}|[0-9a-fA-F]{6}|[0-9a-fA-F]{8})\z")]
    private static partial Regex Color();

    /// <summary>The name of a class without <c>Autodesk.Revit.DB.</c></summary>
    [GeneratedRegex(@"^class\.[A-Za-z_][A-Za-z0-9_.+`]*\z")]
    private static partial Regex OneClass();

    // ---- keybindings.json ----

    private static List<Keybinding> ReadKeybindings(string folder, List<SettingsProblem> problems)
    {
        var bindings = new List<Keybinding>();
        foreach (var entry in Defaults.Keybindings)
            Bind(bindings, entry, user: false, text => throw new InvalidDataException($"A contribution has a bad key binding. {text}"));
        if (Read(folder, KeybindingsFile, JsonValueKind.Array, problems) is not { } user)
            return bindings;

        var i = 0;
        foreach (var item in user.EnumerateArray())
        {
            i++;
            void Tell(string text) => problems.Add(new(KeybindingsFile, $"Binding {i}: {text}"));
            KeybindingEntry? entry = null;
            try
            {
                entry = item.Deserialize<KeybindingEntry>(Web);
            }
            catch (JsonException)
            {
                // Told below.
            }

            if (entry is null)
                Tell("It must be an object with \"key\" and \"command\" as texts.");
            else
                Bind(bindings, entry, user: true, Tell);
        }

        return bindings;
    }

    private static void Bind(List<Keybinding> bindings, KeybindingEntry entry, bool user, Action<string> tell)
    {
        var removes = entry.Command?.StartsWith('-') == true;
        var command = removes ? entry.Command![1..] : entry.Command;
        if (Defaults.Commands.All(c => c.Id != command))
        {
            tell($"There is no command \"{command}\".");
            return;
        }

        IReadOnlyList<string>? keys = null;
        if ((entry.Key is not null || !removes) && !KeySequence.TryParse(entry.Key, out keys))
        {
            tell($"\"{entry.Key}\" is not a key.");
            return;
        }

        if (removes)
        {
            bindings.RemoveAll(b => b.Command == command && (keys is null || b.Keys.SequenceEqual(keys)));
            return;
        }

        var when = (entry.When ?? "").Split("&&", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (when.FirstOrDefault(w => Defaults.Contexts.All(c => c.Id != w.TrimStart('!'))) is { } unknown)
        {
            tell($"\"when\" has \"{unknown}\", which is none of {string.Join(", ", Defaults.Contexts.Select(c => c.Id))}.");
            return;
        }

        bindings.Add(new Keybinding(keys!, command!, when, entry.Args, user));
    }

    // ---- files ----

    /// <summary>Null when the file is not there or cannot be used; the second is told.</summary>
    private static JsonElement? Read(string folder, string file, JsonValueKind kind, List<SettingsProblem> problems)
    {
        try
        {
            var path = Path.Combine(folder, file);
            if (!File.Exists(path))
                return null;
            var text = File.ReadAllText(path);
            // An empty file is one that is only just made.
            if (string.IsNullOrWhiteSpace(text))
                return null;
            using var document = JsonDocument.Parse(text, Lenient);
            if (document.RootElement.ValueKind == kind)
                return document.RootElement.Clone();
            problems.Add(new(file, $"The file must be a JSON {(kind == JsonValueKind.Array ? "array" : "object")}."));
        }
        catch (JsonException ex)
        {
            problems.Add(new(file, $"This is not JSON, near line {ex.LineNumber + 1}. The file is not used."));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            problems.Add(new(file, ex.Message));
        }

        return null;
    }
}
