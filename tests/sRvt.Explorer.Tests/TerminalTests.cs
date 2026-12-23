using System.Text.Json;
using sRvt.Explorer.Browsing;
using sRvt.Explorer.Terminal;

namespace sRvt.Explorer.Tests;

/// <summary>The terminal explorer from its keys to what the screen shows, without a terminal.</summary>
public sealed class TerminalTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("srvt-tui-tests").FullName;
    private readonly Workspace _workspace;
    private readonly App _app;
    private string _copied = "";

    private string SettingsFolder => Path.Combine(_folder, "settings");

    public TerminalTests()
    {
        _workspace = new Workspace(Path.Combine(_folder, "work"));
        _app = new App(_workspace, text => _copied = text, SettingsFolder);
        var path = Path.Combine(_folder, "model.project.json");
        File.WriteAllText(path, Model);
        _workspace.TryOpen(path, _workspace.NewWorkFolder()).Should().BeTrue();
        _workspace.Opened().Wait();
        _workspace.Status.Should().Be(new WorkspaceStatus("open", "model.project.json"));
        Screen();
    }

    public void Dispose()
    {
        _workspace.Dispose();
        Directory.Delete(_folder, recursive: true);
    }

    [Fact]
    public void Home_has_the_classes_under_what_they_derive_from()
    {
        var lines = Screen().Split('\n');

        lines[0].Should().Contain("⌂");
        var element = lines.Single(l => l.Contains("Element  "));
        element.Should().Contain("3", "the objects of derived classes count, and stubs do not");
        lines.Single(l => l.Contains("Wall  ")).IndexOf("Wall", StringComparison.Ordinal).Should().BeGreaterThan(element.IndexOf("Element", StringComparison.Ordinal));
    }

    [Fact]
    public void A_row_opens_with_its_step_in_the_path_and_going_back_finds_the_row_again()
    {
        GoToRow("Wall");
        var at = Active.Cursor;
        Press("l");
        Active.View.Title.Should().Be("Wall");
        Press("l");
        Screen().Split('\n')[0].Should().Contain("⌂ › Wall ›").And.Contain("Wall A [100]");

        Press("hh");

        (Active.Path.Count, Active.Cursor).Should().Be((1, at));
    }

    [Fact]
    public void Members_stand_under_their_class_and_what_is_missing_says_why()
    {
        OpenWallA();

        Section("Id").Should().Be("Element");
        Section("Width").Should().Be("Wall");
        Row("Volume").Text.Should().Be("left out (determinism)");
        Row("GetMaterialIds").Text.Should().Be("not captured (computed)");
        Row("GetMaterialIds").Section.Should().Be("Element");
        Row("Parameters").Opens.Should().Be(new Focus.Parameters(Id(0x64)));
        Screen().Should().Contain("left out (determinism)");

        string? Section(string name) => Row(name).Section;
    }

    [Fact]
    public void Values_open_to_any_depth()
    {
        OpenWallA();

        GoToRow("Layers");
        Press("l");
        Active.View.Title.Should().EndWith(": Layers");
        Press("l");
        Row("Name").Text.Should().Be("Brick");
        Active.Path.Select(s => s.Label).Should().Equal("⌂", "Wall A [100]", "Layers", "[0]");
    }

    [Fact]
    public void Parameters_show_what_Revit_showed_and_those_of_the_type()
    {
        OpenWallA();
        Press("m");

        Row("Curve elem length").Should().Match<Row>(r => r.Text == "3000 mm" && r.Hint == "9.84 internal" && r.Section == "Instance parameters");
        Row("Fire Rating").Section.Should().Be("Type parameters · Generic [48]");
    }

    [Fact]
    public void Objects_with_the_same_value_are_found()
    {
        OpenWallA();
        GoToRow("Width");
        Press("s");

        Active.Rows.Select(r => r.Name).Should().Equal("Wall A [100]", "Wall B [101]");
    }

    [Fact]
    public void What_refers_to_an_object_is_listed_with_from_where()
    {
        Go(Id(0x30));
        Press("u");

        Active.Rows.Should().Contain(r => r.Name == "Wall B [101]" && r.Text == "WallType");
    }

    [Fact]
    public void A_filter_narrows_as_it_is_typed_and_escape_finds_the_row_again()
    {
        OpenWallA();
        var all = Active.Rows.Count;
        Press("/wid");
        Active.Rows.Select(r => r.Name).Should().Equal("Width");

        Press(ConsoleKey.Escape);

        Active.Rows.Should().HaveCount(all);
    }

    [Fact]
    public void Enter_beside_a_row_opens_it_in_a_panel_that_can_go_back_on_its_own()
    {
        GoToRow("Wall");
        Press(ConsoleKey.Enter, ConsoleModifiers.Control);

        _app.Panels!.All.Should().HaveCount(2);
        Active.View.Title.Should().Be("Wall");
        _app.Panels.All[1].View.Title.Should().Be("model.rvt");
        var screen = Screen();
        screen.Split('\n')[0].Should().Contain(" 1 ").And.Contain(" 2 ");
        screen.Split('\n')[^1].Should().Contain(" 2 ").And.Contain(" M ");

        Press("h");
        Active.View.Title.Should().Be("model.rvt");
        Press(ConsoleKey.LeftArrow, ConsoleModifiers.Control);
        _app.Panels.ActiveNumber.Should().Be(1);
        Press(ConsoleKey.W, ConsoleModifiers.Control);
        _app.Panels.All.Keys.Should().Equal(2);
        Press(ConsoleKey.W, ConsoleModifiers.Control);
        _app.Panels.All.Keys.Should().Equal(2);
        Screen().Should().Contain("only panel");
    }

    /// <summary>Windows Terminal and tiling window managers take the other keys for this.</summary>
    [Fact]
    public void Panels_swap_with_plain_keys()
    {
        Press("|");
        var before = _app.Panels!.Places(new Area(0, 0, 100, 29))[_app.Panels.ActiveNumber];

        Press("xh");

        _app.Panels.Places(new Area(0, 0, 100, 29))[_app.Panels.ActiveNumber].X.Should().BeLessThan(before.X);
    }

    [Fact]
    public void Panels_are_not_made_where_they_have_no_room()
    {
        for (var i = 0; i < 12; i++)
            Press("|_");

        _app.Panels!.All.Count.Should().BeInRange(2, Browsing.Panels.Most);
        _app.Panels.Places(new Area(0, 0, 100, 29)).Values.Should().OnlyContain(a => a.Width >= 30 && a.Height >= 7);
    }

    [Fact]
    public void An_object_is_found_by_its_element_id()
    {
        Press(":101");
        Press(ConsoleKey.Enter);
        Screen().Should().Contain("› 101").And.Contain("Wall B [101]");

        Press(ConsoleKey.Enter);

        Active.View.Title.Should().Be("Wall B [101]");
    }

    [Fact]
    public void An_object_is_copied_as_canonical_json()
    {
        OpenWallA();
        Press("y");

        JsonSerializer.Deserialize<JsonElement>(_copied).GetProperty("name").GetString().Should().Be("Wall A");
    }

    /// <summary>A name with an escape sequence could otherwise change the title, the colors or the clipboard of the terminal.</summary>
    [Fact]
    public void Nothing_in_a_capture_reaches_the_terminal_as_a_command()
    {
        Go(Id(0x66));

        var canvas = _app.Draw(100, 30);

        var cells = Enumerable.Range(0, 30).SelectMany(y => Enumerable.Range(0, 100).Select(x => canvas[x, y].Text)).ToList();
        cells.Should().NotContain(c => c.Any(char.IsControl)).And.NotContain("\u202E");
        canvas.Line(0).Should().Contain("Evil·]0;x·");
    }

    [Theory]
    [InlineData("漢字かな", 8)]
    [InlineData("e\u0301a", 2)]
    [InlineData("🧱x", 3)]
    public void Wide_and_joined_characters_take_the_cells_that_they_have_in_a_terminal(string text, int width) => Canvas.WidthOf(text).Should().Be(width);

    [Fact]
    public void Any_size_can_be_drawn()
    {
        OpenWallA();
        Press("|");
        foreach (var mode in new[] { "", "?", ":x" })
        {
            Press(mode);
            for (var width = 1; width < 60; width += 3)
            {
                for (var height = 1; height < 20; height++)
                    _app.Draw(width, height);
            }

            Press(ConsoleKey.Escape);
        }
    }

    [Fact]
    public void The_cursor_is_always_in_sight_and_under_the_bar_of_its_class()
    {
        OpenWallA();
        for (var i = 0; i < Active.Rows.Count; i++)
        {
            var lines = Lines(60, 12);
            lines.Should().Contain(l => l.Contains(" " + Active.Row!.Name, StringComparison.Ordinal), "the cursor is on it");
            Press("j");
        }
    }

    [Fact]
    public void A_jump_goes_along_with_the_pattern_and_escape_goes_back()
    {
        OpenWallA();
        GoToRow("Width");

        Press(":/^l");
        Active.Row!.Name.Should().Be("Layers", "it goes on at the top");
        StyleOf("Layers").Back.Should().NotBe(StyleOf("ayers").Back, "only the match is marked");
        Press("evel");
        Active.Row!.Name.Should().Be("LevelId");
        Press("(");
        Active.Row!.Name.Should().Be("LevelId", "the pattern is not finished");
        Press(ConsoleKey.Escape);
        Active.Row!.Name.Should().Be("Width");
        Active.Sought.Should().BeNull();
    }

    [Fact]
    public void The_next_match_goes_around_and_a_capital_makes_the_case_matter()
    {
        OpenWallA();
        Press(":/^l");
        Press(ConsoleKey.Enter);
        Active.Row!.Name.Should().Be("Layers");
        Screen().Should().Contain("1 of 3 matches");

        Press("n");
        Active.Row!.Name.Should().Be("LevelId");
        Press("n");
        Active.Row!.Name.Should().Be("Volume", "its value is \"left out\"");
        Press("n");
        Active.Row!.Name.Should().Be("Layers");
        Press("N");
        Screen().Should().Contain("3 of 3 matches");

        Press(":/^wIdth");
        Press(ConsoleKey.Enter);
        Screen().Should().Contain("No row matches ^wIdth");
        Press(ConsoleKey.Escape);
        Active.Sought.Should().BeNull();
        Press("n");
        Screen().Should().Contain("Nothing to look for");
    }

    [Fact]
    public void Why_something_is_not_captured_is_shown_only_when_asked()
    {
        OpenWallA();
        GoToRow("GetMaterialIds");
        Screen().Should().NotContain("Revit computes it.");

        Press("l");

        Screen().Should().Contain("Revit computes it.");
    }

    [Fact]
    public void A_command_of_the_desktop_alone_says_so()
    {
        Press(":graph");
        Press(ConsoleKey.Enter);

        Screen().Should().Contain("Only the desktop explorer has this");
    }

    [Fact]
    public void Typing_q_ends_the_program_also_with_several_panels()
    {
        Press("|");
        Press(ConsoleKey.Q, ConsoleModifiers.Control);
        _app.HasEnded.Should().BeFalse();

        Press(":q");
        Press(ConsoleKey.Enter);

        _app.HasEnded.Should().BeTrue();
    }

    /// <summary>A binding to a command that nothing does would be a key that does nothing.</summary>
    [Fact]
    public void The_terminal_has_every_command_but_those_that_draw_or_fold()
    {
        var defaults = ExplorerSettings.Defaults.Commands.Select(c => c.Id).ToList();

        _app.CommandIds.Should().BeSubsetOf(defaults);
        defaults.Except(_app.CommandIds).Should().OnlyContain(id => id.StartsWith("map.", StringComparison.Ordinal) || id.StartsWith("graph.", StringComparison.Ordinal) || id.StartsWith("geometry.", StringComparison.Ordinal) || id == "find.fold" || id == "find.unfold" || id == "find.stubs");
        ExplorerSettings.Load(SettingsFolder).Keybindings.Where(b => b.When.Contains("terminal")).Select(b => b.Command).Should().BeSubsetOf(_app.CommandIds);
    }

    [Fact]
    public void Keys_of_the_user_go_before_the_defaults()
    {
        Settings("keybindings.json", """
            [ { "key": "x x", "command": "rows.last", "when": "view" }, { "key": "ctrl+shift+f5", "command": "help.toggle" }, { "key": "j", "command": "-rows.down" } ]
            """);
        Press(":reload");
        Press(ConsoleKey.Enter);

        Press("j");
        Active.Cursor.Should().Be(0);
        Press("xx");
        Active.Cursor.Should().Be(Active.Rows.Count - 1);
        Press(ConsoleKey.F5, ConsoleModifiers.Control | ConsoleModifiers.Shift);
        Screen().Should().Contain("rows.halfDown");
    }

    [Fact]
    public void A_changed_file_is_read_again_without_a_key()
    {
        OpenWallA();
        Settings("settings.json", """
            { "theme": "dark", "colors": { "panel": "#010203" }, "emphasis": { "double": { "color": "#0a0b0c", "style": "italic underline" }, "class.Level": { "color": "#fff" } },
              "highlight.keywords": [ { "words": ["left out"], "style": "bold" } ] }
            """);
        Thread.Sleep(1100);

        _app.Refresh().Should().BeTrue();
        _app.Refresh().Should().BeFalse();

        var back = new Color(1, 2, 3);
        StyleOf("0.5").Should().Be(new Style(new Color(10, 11, 12), back, Italic: true, Underline: true));
        StyleOf("Level 1").Text.Should().Be(new Color(255, 255, 255));
        StyleOf("left out").Bold.Should().BeTrue();
        StyleOf("(determinism)").Bold.Should().BeFalse();
    }

    [Fact]
    public void A_mistake_in_the_settings_is_told_and_the_rest_counts()
    {
        Settings("settings.json", """{ "theme": "light", "font.size": "big" }""");
        Press(":reload");
        Press(ConsoleKey.Enter);

        Screen().Should().Contain("settings.json: ");
        _app.Draw(100, 30)[50, 20].Style.Back.Should().Be(new Color(255, 255, 255));
        Press("?");
        Screen().Should().Contain("settings.json: ");
    }

    [Fact]
    public void A_theme_can_be_tried_and_the_background_can_be_that_of_the_terminal()
    {
        Press(":theme light");
        Press(ConsoleKey.Enter);
        _app.Draw(100, 30)[50, 20].Style.Back.Should().Be(new Color(255, 255, 255));

        Settings("settings.json", """{ "terminal.background": "terminal" }""");
        Press(":reload");
        Press(ConsoleKey.Enter);
        _app.Draw(100, 30)[50, 20].Style.Back.Should().BeNull();
    }

    [Theory]
    [InlineData('\0', ConsoleKey.H, ConsoleModifiers.Alt | ConsoleModifiers.Shift, "alt+shift+h")]
    [InlineData('H', ConsoleKey.H, ConsoleModifiers.Alt, "alt+shift+h")]
    [InlineData('G', ConsoleKey.G, ConsoleModifiers.Shift, "G")]
    [InlineData('?', ConsoleKey.Oem2, ConsoleModifiers.Shift, "?")]
    [InlineData('@', ConsoleKey.Q, ConsoleModifiers.Alt | ConsoleModifiers.Control, "@")]
    [InlineData('1', ConsoleKey.D1, ConsoleModifiers.Alt, "alt+1")]
    [InlineData('\u0017', ConsoleKey.W, ConsoleModifiers.Control, "ctrl+w")]
    [InlineData('\b', ConsoleKey.Backspace, ConsoleModifiers.Control, "backspace")]
    [InlineData(' ', ConsoleKey.Spacebar, ConsoleModifiers.None, "space")]
    [InlineData('\0', ConsoleKey.None, ConsoleModifiers.None, null)]
    public void Keys_have_the_names_of_the_settings(char sign, ConsoleKey key, ConsoleModifiers with, string? name)
    {
        var pressed = new ConsoleKeyInfo(sign, key, with.HasFlag(ConsoleModifiers.Shift), with.HasFlag(ConsoleModifiers.Alt), with.HasFlag(ConsoleModifiers.Control));

        Keymap.NameOf(pressed).Should().Be(name);
        if (name is null)
            return;
        KeySequence.TryParse(name, out var keys).Should().BeTrue();
        keys.Should().Equal(name);
    }

    // ---- help ----

    private void Settings(string file, string text)
    {
        Directory.CreateDirectory(SettingsFolder);
        File.WriteAllText(Path.Combine(SettingsFolder, file), text);
    }

    private Style StyleOf(string text)
    {
        var canvas = _app.Draw(100, 30);
        var (line, y) = Enumerable.Range(0, 30).Select(i => (canvas.Line(i), i)).First(l => l.Item1.Contains(text, StringComparison.Ordinal));
        return canvas[line.IndexOf(text, StringComparison.Ordinal), y].Style;
    }

    private Panel Active => _app.Panels!.Active;

    private string Screen() => string.Join('\n', Lines(100, 30));

    private string[] Lines(int width, int height)
    {
        var canvas = _app.Draw(width, height);
        return Enumerable.Range(0, height).Select(canvas.Line).ToArray();
    }

    private Row Row(string name) => Active.Rows.Single(r => r.Name == name);

    private void GoToRow(string name) => Active.Move(Active.Rows.ToList().FindIndex(r => r.Name == name));

    private void Go(string key) => _workspace.With(capture => { Active.GoTo(capture.Row(key)!); return ""; });

    private void OpenWallA() => Go(Id(0x64));

    private void Press(string text)
    {
        foreach (var letter in text)
            _app.Press(new ConsoleKeyInfo(letter, ConsoleKey.None, char.IsUpper(letter), false, false));
        Screen();
    }

    private void Press(ConsoleKey key, ConsoleModifiers with = 0)
    {
        _app.Press(new ConsoleKeyInfo('\0', key, with.HasFlag(ConsoleModifiers.Shift), with.HasFlag(ConsoleModifiers.Alt), with.HasFlag(ConsoleModifiers.Control)));
        Screen();
    }

    private static string Id(uint id) => $"a1b2c3d4-0000-4000-8000-0000000000ff-{id:x8}";

    private static readonly string Model = $$"""
        {
          "kind": "project", "schemaVersion": 1, "source": "model.rvt", "revitVersion": "2024", "warnings": ["One thing."],
          "types": {
            "Autodesk.Revit.DB.Element": {}, "Autodesk.Revit.DB.Level": { "base": "Autodesk.Revit.DB.Element" },
            "Autodesk.Revit.DB.ElementType": { "base": "Autodesk.Revit.DB.Element" }, "Autodesk.Revit.DB.WallType": { "base": "Autodesk.Revit.DB.ElementType" },
            "Autodesk.Revit.DB.Wall": { "base": "Autodesk.Revit.DB.Element" }
          },
          "coverage": { "classes": {}, "notCaptured": [ { "area": "computed", "reason": "Revit computes it.", "members": ["Autodesk.Revit.DB.Element.GetMaterialIds"] } ] },
          "nodes": {
            "{{Id(0x20)}}": { "class": "Autodesk.Revit.DB.Level", "name": "Level 1", "stub": true },
            "{{Id(0x30)}}": { "class": "Autodesk.Revit.DB.WallType", "name": "Generic", "members": { "Id": { "kind": "null" }, "Kind": { "kind": "null" } },
              "parameters": [ { "kind": "project", "key": "Fire Rating", "storageType": "String", "value": { "kind": "string", "asString": "EI 60" } } ] },
            "{{Id(0x64)}}": { "class": "Autodesk.Revit.DB.Wall", "category": "OST_Walls", "name": "Wall A",
              "members": {
                "Id": { "kind": "null" }, "Width": { "kind": "double", "asDouble": 0.5 }, "Volume": { "kind": "denied", "reason": "determinism" },
                "Parameters": { "kind": "denied", "reason": "disabled" }, "LevelId": { "kind": "ref", "ref": "{{Id(0x20)}}" },
                "Layers": { "kind": "list", "ordered": true, "items": [ { "kind": "object", "typeName": "Layer", "members": { "Name": { "kind": "string", "asString": "Brick" } } } ] }
              },
              "parameters": [
                { "kind": "builtIn", "key": "ELEM_TYPE_PARAM", "storageType": "ElementId", "value": { "kind": "ref", "ref": "{{Id(0x30)}}" } },
                { "kind": "builtIn", "key": "CURVE_ELEM_LENGTH", "storageType": "Double", "display": "3000 mm", "value": { "kind": "double", "asDouble": 9.84 } }
              ] },
            "{{Id(0x65)}}": { "class": "Autodesk.Revit.DB.Wall", "category": "OST_Walls", "name": "Wall B",
              "members": { "Id": { "kind": "null" }, "Width": { "kind": "double", "asDouble": 0.5 }, "WallType": { "kind": "ref", "ref": "{{Id(0x30)}}" } } },
            "{{Id(0x66)}}": { "name": "Evil\u001b]0;x\u0007 \u202Eabc", "members": { "A": { "kind": "string", "asString": "a\u001b[2Jb\nc\u009bd" } } }
          }
        }
        """;
}
