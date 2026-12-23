using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace sRvt.Explorer.Tests;

/// <summary>The settings of the user over the defaults, and the defaults against the page that uses them.</summary>
public sealed class SettingsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("srvt-settings-tests").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Without_files_the_defaults_hold()
    {
        var settings = ExplorerSettings.Load(Path.Combine(_folder, "none"));

        settings.Problems.Should().BeEmpty();
        settings.Values["font.size"].GetInt32().Should().Be(13);
        Keys(settings, "rows.down").Should().Contain(["j", "down"]);
        Keys(settings, "path.home").Should().Equal("g h");
        settings.ThemeFor(dark: true).Name.Should().Be("dark");
        settings.ThemeFor(dark: false).Name.Should().Be("light");
    }

    [Fact]
    public void Comments_and_trailing_commas_are_allowed_and_what_is_wrong_is_told_and_left_out()
    {
        Write("settings.json", """
            {
              // larger
              "font.size": 16,
              "font.lineHeight": "high",
              "theme": "nothing",
              "fnt.family": "x",
              "colors": { "accent": "red", "bad": "#ff0000", },
              "highlight.keywords": [{ "words": "fire" }],
            }
            """);

        var settings = ExplorerSettings.Load(_folder);

        settings.Values["font.size"].GetInt32().Should().Be(16);
        settings.Values["font.lineHeight"].GetInt32().Should().Be(0);
        settings.Values["theme"].GetString().Should().Be("auto");
        settings.Themes.Should().OnlyContain(t => t.Colors["bad"] == "#ff0000" && t.Colors["accent"] != "red");
        settings.Problems.Select(p => p.Text).Should().HaveCount(5).And.OnlyHaveUniqueItems();
    }

    [Theory]
    [InlineData("settings.json", "{\n \"font.size\": 14\n \"theme\": \"dark\" }", "*line 3*")]
    [InlineData("settings.json", "[]", "*object*")]
    [InlineData("keybindings.json", "{}", "*array*")]
    public void A_file_that_cannot_be_used_is_told(string file, string text, string problem)
    {
        Write(file, text);

        var settings = ExplorerSettings.Load(_folder);

        settings.Problems.Should().ContainSingle().Which.Text.Should().Match(problem);
        settings.Values["font.size"].GetInt32().Should().Be(13);
        Keys(settings, "rows.down").Should().Contain("j");
    }

    [Fact]
    public void A_theme_of_the_user_goes_over_the_built_in_one_of_its_type_and_settings_over_both()
    {
        Write("themes/mine.json", """{ "type": "dark", "colors": { "accent": "#ffcc66", "line": "#111111" }, "emphasis": { "bool": { "style": "italic" } } }""");
        Write("settings.json", """
            {
              "theme": "mine",
              "colors": { "line": "#222222", "[mine]": { "line": "#333333" }, "[light]": { "line": "#444444" } },
              "emphasis": { "int": { "color": "#123456" }, "class.Wall": { "style": "bold underline" }, "[light]": { "int": { "color": "none" } } }
            }
            """);

        var settings = ExplorerSettings.Load(_folder);

        settings.Problems.Should().BeEmpty();
        var (mine, dark) = (settings.ThemeFor(dark: false), settings.Themes.Single(t => t.Name == "dark"));
        mine.Name.Should().Be("mine");
        mine.Colors["accent"].Should().Be("#ffcc66");
        mine.Colors["line"].Should().Be("#333333");
        dark.Colors["line"].Should().Be("#222222");
        mine.Colors["text"].Should().Be(dark.Colors["text"]);
        // Only the style of bool was set, so it keeps its color.
        Emphasis(mine, "bool").Should().Be(Emphasis(dark, "bool") with { Style = "italic" });
        Emphasis(mine, "int").Color.Should().Be("#123456");
        Emphasis(settings.Themes.Single(t => t.Name == "light"), "int").Color.Should().Be("none");
        mine.Emphasis[^1].Key.Should().Be("class.Wall", "one class goes over what is for all");
    }

    [Fact]
    public void Keys_of_the_user_come_last_and_a_minus_takes_a_default_away()
    {
        Write("keybindings.json", """
            [
              { "key": "Ctrl+Shift+X", "command": "rows.copy", "when": "view && !map" },
              { "key": "s", "command": "-rows.same" },
              { "command": "-rows.usedBy" },
              { "key": "hyper+x", "command": "rows.copy" },
              { "key": "x", "command": "rows.fly" },
              { "key": "x", "command": "rows.copy", "when": "sometimes" },
              { "command": "rows.copy" },
              7,
            ]
            """);

        var settings = ExplorerSettings.Load(_folder);

        settings.Problems.Should().HaveCount(5);
        settings.Keybindings[^1].Should().BeEquivalentTo(new { Keys = new[] { "ctrl+shift+x" }, Command = "rows.copy", When = new[] { "view", "!map" }, User = true });
        Keys(settings, "rows.same").Should().BeEmpty();
        Keys(settings, "rows.usedBy").Should().BeEmpty();
    }

    [Theory]
    [InlineData("ctrl+Enter", "ctrl+enter")]
    [InlineData("Shift+Ctrl+W", "ctrl+shift+w")]
    [InlineData("shift+g", "G")]
    [InlineData("shift+?", "?")]
    [InlineData("g  g", "g g")]
    [InlineData("ctrl++", "ctrl++")]
    [InlineData("+", "+")]
    [InlineData("ArrowUp", "up")]
    [InlineData("F12", "f12")]
    [InlineData("ctrl+", null)]
    [InlineData("f99", null)]
    [InlineData("", null)]
    public void A_key_has_one_form(string written, string? form)
    {
        KeySequence.TryParse(written, out var keys).Should().Be(form is not null);

        if (form is not null)
            string.Join(' ', keys!).Should().Be(form);
    }

    [Fact]
    public void New_files_for_the_editor_have_no_problems_and_later_ones_keep_what_is_in_them()
    {
        SettingsEditor.Prepare(_folder, ExplorerSettings.SettingsFile);
        var path = SettingsEditor.Prepare(_folder, ExplorerSettings.KeybindingsFile);
        ExplorerSettings.Load(_folder).Problems.Should().BeEmpty();
        using var schema = JsonDocument.Parse(File.ReadAllText(Path.Combine(_folder, "settings.schema.json")));
        schema.RootElement.GetProperty("properties").GetProperty("colors").GetProperty("properties").TryGetProperty("accent", out _).Should().BeTrue();

        File.WriteAllText(path, "[]");
        SettingsEditor.Prepare(_folder, ExplorerSettings.KeybindingsFile);
        File.ReadAllText(path).Should().Be("[]");
    }

    [Fact]
    public void Ids_are_unique()
    {
        var defaults = ExplorerSettings.Defaults;

        defaults.Commands.Select(c => c.Id).Concat(defaults.Commands.SelectMany(c => c.Names ?? [])).Should().OnlyHaveUniqueItems();
        defaults.Settings.Select(s => s.Id).Should().OnlyHaveUniqueItems();
        defaults.Colors.Select(c => c.Id).Should().OnlyHaveUniqueItems();
        defaults.Emphasis.Select(e => e.Id).Should().OnlyHaveUniqueItems();
    }

    /// <summary>A name with a mistake would fail silently: a key that does nothing, or a part without a color.</summary>
    [Fact]
    public void The_page_has_every_command_and_uses_only_colors_that_there_are()
    {
        var assembly = typeof(ExplorerServer).Assembly;
        string Files(string end) => string.Join('\n', assembly.GetManifestResourceNames().Where(n => n.EndsWith(end, StringComparison.Ordinal)).Select(n => Read(assembly, n)));
        var (scripts, styles) = (Files(".js"), Files(".css"));

        // As a name in quotes, or as a method. A window has its own way to close.
        ExplorerSettings.Defaults.Commands.Select(c => c.Id).Where(id => id != "app.quit" && !scripts.Contains($"'{id}'", StringComparison.Ordinal) && !scripts.Contains($"  {id}()", StringComparison.Ordinal))
            .Should().BeEmpty();
        var given = ExplorerSettings.Defaults.Colors.Select(c => c.Id.Replace('.', '-')).Concat(["font", "font-size", "font-line"]).ToHashSet();
        var set = Regex.Matches(styles + scripts, @"--([a-z][\w-]*)'?\s*[:,]").Select(m => m.Groups[1].Value);
        Regex.Matches(styles, @"var\(--([\w-]+)").Select(m => m.Groups[1].Value).Distinct().Except(given).Except(set).Should().BeEmpty();
    }

    [Fact]
    public async Task The_page_can_open_only_the_files_that_it_may_name()
    {
        using var workspace = new Workspace(Path.Combine(_folder, "work"));
        var (app, address) = await ExplorerServer.Start(workspace, 0, _folder);
        await using var _ = app;
        using var http = new HttpClient { BaseAddress = address };

        (await http.GetStringAsync("/api/settings")).Should().Contain("\"rows.down\"");
        (await http.PostAsync("/api/settings/open?file=settings", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden, "it has no origin of ours");
        http.DefaultRequestHeaders.Add("Origin", address.GetLeftPart(UriPartial.Authority));
        (await http.PostAsync("/api/settings/open?file=..%2Fx.json", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        Directory.GetFiles(_folder).Should().BeEmpty();
    }

    private static string Read(Assembly assembly, string name)
    {
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        return reader.ReadToEnd();
    }

    private static IEnumerable<string> Keys(ExplorerSettings settings, string command) =>
        settings.Keybindings.Where(b => b.Command == command).Select(b => string.Join(' ', b.Keys)).Distinct();

    private static Emphasis Emphasis(Theme theme, string id) => theme.Emphasis.Single(e => e.Key == id).Value;

    private void Write(string name, string text)
    {
        var path = Path.Combine(_folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }
}
