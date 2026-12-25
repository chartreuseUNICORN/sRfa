using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace sRvt.Explorer;

/// <summary>Opens the files of the user in their own editor, and makes a file that is not there yet.</summary>
internal static class SettingsEditor
{
    private const string SchemaFile = "settings.schema.json";

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly Dictionary<string, string> NewFiles = new()
    {
        [ExplorerSettings.SettingsFile] = $$"""
            // Settings of the sRvt explorer. Save, then go back to the explorer: it reads this file again.
            // An editor that knows JSON schemas, such as VS Code, lists every setting while you type.
            {
              "$schema": "./{{SchemaFile}}",

              // "font.family": "\"JetBrains Mono\", monospace",
              // "font.size": 14,

              // "auto" follows the system. A theme of your own is a file such as themes/mine.json:
              // { "type": "dark", "colors": { "accent": "#ffcc66" } }
              // "theme": "dark",

              // How values stand out: by shape (atomic, composite), by type (int, bool, string, class ...), or for one class.
              // "emphasis": { "bool": { "color": "#d19a66", "style": "italic" }, "class.Wall": { "style": "bold underline" } },
              // Colors and emphasis under the name of a theme are for that theme alone:
              // "colors": { "[dark]": { "accent": "#ffcc66" } },

              // "highlight.keywords": [{ "words": ["fire", "rated"], "color": "#e06c75", "style": "bold" }],
            }

            """,
        [ExplorerSettings.KeybindingsFile] = """
            // Key bindings of the sRvt explorer. They go over the defaults, and the last one that fits a key wins.
            // Press ? in the explorer for the commands and their ids. Keys one after another stand apart by a space.
            [
              // { "key": "ctrl+r", "command": "capture.reload" },
              // { "key": "g d", "command": "rows.usedBy", "when": "view" },
              // A minus takes a default away:
              // { "key": "s", "command": "-rows.same" },
            ]

            """
    };

    /// <summary>Makes the file when it is not there, and gives its path.</summary>
    /// <param name="file">One of the two files of <see cref="ExplorerSettings"/>.</param>
    public static string Prepare(string folder, string file)
    {
        var text = NewFiles[file];
        Directory.CreateDirectory(folder);
        // Always again, as another version has other settings.
        File.WriteAllText(Path.Combine(folder, SchemaFile), Schema().ToJsonString(Indented));
        var path = Path.Combine(folder, file);
        if (!File.Exists(path))
            File.WriteAllText(path, text);
        return path;
    }

    /// <returns>False when the system has no program for it.</returns>
    public static bool Show(string path)
    {
        // Windows would ask which program to use, and say that it opened the file.
        if (!OperatingSystem.IsWindows() || HasProgram(Path.GetExtension(path)))
        {
            try
            {
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception ex) when (ex is Win32Exception or PlatformNotSupportedException)
            {
                if (!OperatingSystem.IsWindows())
                    return false;
            }
        }

        Process.Start(new ProcessStartInfo("notepad.exe") { ArgumentList = { path } })?.Dispose();
        return true;
    }

    private static bool HasProgram(string extension)
    {
        const int ignoreUnknown = 0x400; // or the dialog that asks counts as a program
        const int friendlyAppName = 4; // apps of the Store have no path
        var length = 0;
        // Without room for the name it gives S_FALSE and the length.
        return AssocQueryString(ignoreUnknown, friendlyAppName, extension, null, null, ref length) >= 0 && length > 1;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, EntryPoint = "AssocQueryStringW")]
    private static extern int AssocQueryString(int flags, int what, string association, string? extra, char[]? text, ref int length);

    private static JsonObject Schema()
    {
        var defaults = ExplorerSettings.Defaults;
        var parts = new Dictionary<string, JsonObject> { ["colors"] = [], ["emphasis"] = [] };
        foreach (var color in defaults.Colors)
            parts["colors"][color.Id] = new JsonObject { ["type"] = "string", ["description"] = $"{color.Description} Light {color.Light}, dark {color.Dark}." };
        foreach (var emphasis in defaults.Emphasis)
            parts["emphasis"][emphasis.Id] = new JsonObject
            {
                ["type"] = "object", ["description"] = emphasis.Description, ["additionalProperties"] = false,
                ["properties"] = new JsonObject
                {
                    ["color"] = new JsonObject { ["type"] = "string", ["description"] = "Such as #1c2327, or none." },
                    ["style"] = new JsonObject { ["type"] = "string", ["description"] = "Any of bold, italic and underline, with spaces between." }
                }
            };

        var settings = new JsonObject();
        foreach (var setting in defaults.Settings)
        {
            var schema = new JsonObject { ["type"] = setting.Type, ["description"] = setting.Description, ["default"] = JsonNode.Parse(setting.Default.GetRawText()) };
            if (setting.Minimum is { } minimum) schema["minimum"] = minimum;
            if (setting.Maximum is { } maximum) schema["maximum"] = maximum;
            if (setting.Options is { } options) schema["enum"] = new JsonArray(options.Select(o => (JsonNode)o).ToArray());
            if (setting.Items is { } items) schema["items"] = JsonNode.Parse(items.GetRawText());
            if (parts.TryGetValue(setting.Id, out var known))
            {
                schema["properties"] = known;
                schema["patternProperties"] = new JsonObject { [@"^\[.*\]$"] = new JsonObject { ["type"] = "object", ["properties"] = known.DeepClone() } };
            }

            settings[setting.Id] = schema;
        }

        return new JsonObject
        {
            ["$schema"] = "http://json-schema.org/draft-07/schema#", ["title"] = "Settings of the sRvt explorer", ["type"] = "object",
            // Known to VS Code only: the explorer allows both.
            ["allowComments"] = true, ["allowTrailingCommas"] = true,
            ["properties"] = settings
        };
    }
}
