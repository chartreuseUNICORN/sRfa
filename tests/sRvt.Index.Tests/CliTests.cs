using System.Reflection;
using System.Text;
using System.Text.Json;

namespace sRvt.Index.Tests;

/// <summary>The only class here that redirects the process console, so it needs no collection of its own.</summary>
public sealed class CliTests : Files
{
    [Fact]
    public void Index_writes_the_file_it_is_told_to()
    {
        var path = Write(FixtureText());

        Run("index", path).Should().Be((0, "", $"wrote {path}.index.sqlite{Environment.NewLine}"));
        Run("index", path, "-o", In("i.sqlite")).Exit.Should().Be(0);

        Names().Should().Equal("a.json", "a.json.index.sqlite", "i.sqlite");
    }

    [Fact]
    public void Query_builds_the_index_once_and_again_after_a_change()
    {
        var path = Write(FixtureText());

        var first = Run("query", path, "--class", "Wall");
        first.Exit.Should().Be(0);
        first.Out.Should().Be($"{WallId}  Autodesk.Revit.DB.Wall  OST_Walls  Basic Wall{Environment.NewLine}");
        first.Err.Should().Contain("There was no index. Wrote ");
        Run("query", path, "--name", "Basic Wall").Should().Be((0, first.Out, ""));

        Write(FixtureText().Replace("Basic Wall", "Other Wall"));

        // Also when the index is named: its capture is beside it.
        var third = Run("query", path + ".index.sqlite", "--class", "Wall");
        third.Out.Should().Contain("Other Wall");
        third.Err.Should().Contain("before it changed");
    }

    [Fact]
    public void A_zipped_capture_without_indentation_answers_as_the_plain_one()
    {
        var plain = Write(FixtureText());
        Run("convert", plain, "-o", In("a.json.gz")).Exit.Should().Be(0);

        Run("query", In("a.json.gz"), "--node", WallId).Out.Should().Be(Run("query", plain, "--node", WallId).Out).And.NotBeEmpty();
    }

    [Fact]
    public void A_package_answers_as_the_plain_one()
    {
        var plain = Write(FixtureText());
        Run("convert", plain, "-o", In("a.zip")).Exit.Should().Be(0);

        Run("query", In("a.zip"), "--node", WallId).Out.Should().Be(Run("query", plain, "--node", WallId).Out).And.NotBeEmpty();
    }

    [Fact]
    public void Convert_leaves_no_index_of_the_capture_it_replaces()
    {
        var plain = Write(FixtureText());
        Run("convert", plain, "-o", In("b.json.gz")).Exit.Should().Be(0);
        Run("index", In("b.json.gz")).Exit.Should().Be(0);
        Names().Should().Contain("b.json.gz.index.sqlite");

        Run("convert", plain, "-o", In("b.json.gz"), "--geometry", "none").Exit.Should().Be(0);

        Names().Should().Equal("a.json", "b.json.gz");
    }

    [Fact]
    public void The_add_in_recognises_the_index_that_this_library_makes()
    {
        var plain = Write(FixtureText());
        Run("index", plain).Exit.Should().Be(0);
        Names().Should().Equal("a.json", "a.json.index.sqlite");

        sRvt.Addin.EarlierIndex.Delete(plain).Should().BeNull();

        Names().Should().Equal("a.json");
    }

    [Fact]
    public void Query_says_when_it_cannot_check_an_index()
    {
        Run("index", Write(FixtureText()), "-o", In("i.sqlite"));

        var (exit, stdout, stderr) = Run("query", In("i.sqlite"), "--name", "Level 1");

        exit.Should().Be(0);
        stdout.Should().Contain(LevelId).And.Contain("(stub)");
        stderr.Should().Contain("was not checked");
    }

    [Theory]
    [InlineData(WallId, "--param", "WALL_ATTR_WIDTH_PARAM=0.5..1")]
    [InlineData(WallId, "--param", "WALL_ATTR_WIDTH_PARAM=..1")]
    [InlineData("", "--param", "WALL_ATTR_WIDTH_PARAM=1..")]
    [InlineData(WallId, "--param", "Fire Rating=1 hr")]
    [InlineData("", "--param", "Fire Rating=")]
    [InlineData(WallId, "--member", "Nothing=")]
    [InlineData(WallId, "--member", "Location.JoinCount=2")]
    [InlineData("", "--member", "Location.JoinCount=3")]
    [InlineData(WallTypeId, "--category", "OST_Walls", "--contains", "GENERIC")]
    [InlineData(WallId, "--refs-to", WallTypeId)]
    [InlineData("WallType", "--refs-from", WallId)]
    public void Query_options_select(string expected, params string[] options)
    {
        var (exit, stdout, _) = Run(["query", Write(FixtureText()), .. options]);

        exit.Should().Be(0);
        if (expected == "")
            stdout.Should().BeEmpty();
        else
            stdout.Should().Contain(expected);
    }

    [Fact]
    public void Query_shows_a_node_and_why_values_are_missing()
    {
        var path = Write(FixtureText());

        Run("query", path, "--node", WallId).Out.Should()
            .Contain("Secret = (not captured: disabled)").And.Contain("Nothing = (null)")
            .And.Contain("Broken = (not captured: System.InvalidOperationException)")
            .And.Contain("builtIn WALL_ATTR_WIDTH_PARAM = 0.6561679790026247  autodesk.spec.aec:length-2.0.0  [200 mm]")
            .And.Contain("Layers = (3 items)");
        Run("query", path, "--node", WallTypeId).Out.Should().Contain("no geometry is recorded");
        Run("query", path, "--node", LevelId).Out.Should().Contain("Only this much was captured");
    }

    [Fact]
    public void Query_shows_null_no_text_no_items_and_a_redaction_each_in_its_own_way()
    {
        var capture = Small();
        capture.Nodes[WallTypeId].Members = new()
        {
            ["A"] = ValueNode.Null(), ["B"] = ValueNode.FromString(""), ["C"] = ValueNode.FromList([], true),
            ["D"] = ValueNode.Denied("redacted"), ["E"] = ValueNode.FromString("(redacted)"), ["F"] = ValueNode.FromString("a\n\"\u00e9\"")
        };

        Run("query", Write(capture), "--node", WallTypeId).Out.ReplaceLineEndings("\n").Should().Contain(
            "    A = (null)\n    B = \"\"\n    C = (0 items)\n    D = (redacted)\n    E = \"(redacted)\"\n    F = \"a\\n\\\"\u00e9\\\"\"\n");
    }

    [Fact]
    public void Query_says_when_the_capture_leaves_a_member_out()
    {
        var capture = Small();
        capture.Coverage!.NotCaptured.Add(new NotCapturedArea
            { Area = "methods", Reason = "Not state.", Members = ["Autodesk.Revit.DB.Element.CanBeLocked", "Autodesk.Revit.DB.Element.GetX"] });
        var path = Write(capture);
        Run("index", path);

        Run("query", path, "--member", "CanBeLocked=true").Should().Be(
            (0, "", $"note: the capture leaves out Autodesk.Revit.DB.Element.CanBeLocked: methods. Not state.{Environment.NewLine}"));
        Run("query", path, "--member", "Location.GetX['0'].Y").Err.Should().Contain("Element.GetX");
        Run("query", path, "--member", "Width").Err.Should().BeEmpty();
        Run("query", path, "--member", "Overrides['GetX']").Err.Should().BeEmpty();
    }

    [Fact]
    public void Redact_deletes_the_index_of_what_was_there_before()
    {
        var capture = Small();
        capture.Nodes["p"] = new Node { Class = "Autodesk.Revit.DB.ProjectInfo", Members = { ["ClientName"] = ValueNode.FromString("Contoso") } };
        var path = Write(capture);
        var target = Write(capture, "r.json");
        Run("index", target);

        // While it cannot be deleted, nothing is written.
        using (CaptureIndex.Open(CaptureIndex.DefaultPath(target)))
            Run("redact", path, "-o", target).Exit.Should().Be(3);
        File.ReadAllText(target).Should().Contain("Contoso");

        Run("redact", path, "-o", target).Exit.Should().Be(0);
        Names().Should().Equal("a.json", "r.json");
        File.ReadAllText(target).Should().NotContain("Contoso");

        // Something else of that name is not ours to delete.
        Write("precious", "r.json.index.sqlite");
        Run("redact", path, "-o", target).Err.Should().Contain("not deleted");
        File.ReadAllText(In("r.json.index.sqlite")).Should().Be("precious");
    }

    [Fact]
    public void Query_says_when_the_document_has_more_of_a_class_than_the_capture()
    {
        Run("query", Write(FixtureText()), "--class", "Wall").Err.Should()
            .Contain("5 more of this class are in the document and not in the capture");
    }

    [Fact]
    public void Query_writes_JSON_and_respects_the_limit()
    {
        var path = Write(FixtureText());

        using var list = JsonDocument.Parse(Run("query", path, "--limit", "1", "--json").Out);
        list.RootElement.GetProperty("hasMore").GetBoolean().Should().BeTrue();
        list.RootElement.GetProperty("items").EnumerateArray().Single().GetProperty("key").GetString().Should().Be(WallTypeId);

        using var node = JsonDocument.Parse(Run("query", path, "--node", WallId, "--json").Out);
        node.RootElement.GetProperty("members").GetProperty("items")[0].GetProperty("state").GetString().Should().Be("NotCaptured");
        Run("query", path, "--limit", "1").Err.Should().Contain("there are more");
    }

    [Fact]
    public void Wrong_arguments_and_files_have_the_usual_exit_codes()
    {
        var path = Write(FixtureText());

        foreach (var args in new string[][]
                 {
                     ["index"], ["query"], ["index", path, path], ["query", path, "--clas", "Wall"], ["query", path, "--class"],
                     ["query", path, "--limit", "0"], ["query", path, "--name", "a", "--name", "b"], ["query", path, "--node", WallId, "--name", "a"]
                 })
        {
            Run(args).Exit.Should().Be(2, string.Join(" ", args));
        }

        var many = Run(["query", path, .. Enumerable.Repeat(new[] { "--param", "a" }, 101).SelectMany(a => a)]);
        many.Exit.Should().Be(2);
        many.Err.Should().Contain("100 times at most");
        Run("query", Write("{\"kind\":\"\\ud800\",\"nodes\":{}}", "half.json")).Exit.Should().Be(3);

        Run("query", In("missing.json")).Exit.Should().Be(3);
        Run("query", path, "--node", "nowhere").Should().Match<(int Exit, string Out, string Err)>(r => r.Exit == 3 && r.Err.Contains("no node 'nowhere'"));
        Run("query", path, "--refs-from", "nowhere").Exit.Should().Be(3);
        Run("index", Write("{}", "family.json")).Exit.Should().Be(3);
        Run("index", path, "-o", path).Err.Should().Contain("not overwritten");
        File.ReadAllText(path).Should().Be(FixtureText());
    }

    private const string V2Wall = "11111111-2222-4333-8444-555555555555-00000001";

    /// <summary>Files that break a limit or a rule of the text, which every command refuses cleanly and alike.</summary>
    public static TheoryData<string> Hostile() => new(HostileCases.Keys.Order(StringComparer.Ordinal));

    private static readonly Dictionary<string, Func<byte[]>> HostileCases = new()
    {
        ["number as nodes"] = () => V2Bytes("\"kind\":\"project\",", "\"kind\":\"project\",\n\"nodes\":" + new string('1', 65) + ","),
        ["number as tables"] = () => V2Bytes("\"tables\":{", "\"tables\":" + new string('1', 65) + ",\"x\":{"),
        ["number as geometry"] = () => V2Bytes("\"geometry\":{", "\"geometry\":" + new string('1', 65) + ",\"x\":{"),
        ["number in a nodes array"] = () => V2Bytes("\"kind\":\"project\",", "\"kind\":\"project\",\n\"nodes\":[" + new string('1', 65) + "],"),
        ["white space"] = () => V2Bytes("{\n", "{" + new string(' ', 4097)),
        ["tables twice"] = () => V2Bytes("\"kind\":\"project\",", "\"kind\":\"project\",\n\"tables\":{},"),
        ["nodes twice"] = () => V2Bytes("\"kind\":\"project\",", "\"kind\":\"project\",\n\"nodes\":{},\n\"nodes\":{},"),
        ["row twice"] = () => V2Bytes("\"tables\":{\n", "\"tables\":{\n\"Autodesk.Revit.DB.Wall\":{\n\"" + V2Wall + "\":{}\n},\n\"Autodesk.Revit.DB.Wally\":{\n\"" + V2Wall + "\":{}\n},\n"),
        ["UTF-16"] = () => [.. new UnicodeEncoding(false, true).GetPreamble(), .. new UnicodeEncoding(false, true).GetBytes(FixtureText("Versions/v2.capture.json"))],
        ["UTF-32"] = () => [.. new UTF32Encoding(false, true).GetPreamble(), .. new UTF32Encoding(false, true).GetBytes(FixtureText("Versions/v2.capture.json"))],
        ["bare NaN"] = () => V2Bytes("\"surfaceArea\":6", "\"surfaceArea\":NaN"),
        ["invalid UTF-8"] = () => [.. Encoding.UTF8.GetBytes(FixtureText("Versions/v2.capture.json").Replace("Frozen wall", "Frozen \u0001wall")).Select(b => b == 1 ? (byte)0xFF : b)],
        ["Tables"] = () => V2Bytes("\"kind\":\"project\",", "\"kind\":\"project\",\n\"Tables\":{},"),
        ["NODES"] = () => V2Bytes("\"kind\":\"project\",", "\"kind\":\"project\",\n\"NODES\":{},"),
    };

    private static byte[] V2Bytes(string from, string to)
    {
        var text = FixtureText("Versions/v2.capture.json");
        text.Should().Contain(from);
        var at = text.IndexOf(from, StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes(text[..at] + to + text[(at + from.Length)..]);
    }

    [Theory]
    [MemberData(nameof(Hostile))]
    public void Every_command_refuses_a_hostile_capture_cleanly_and_writes_nothing(string name)
    {
        var path = In("hostile.json");
        File.WriteAllBytes(path, HostileCases[name]());

        // A known name in another case is a problem validate reports; every other command refuses the file.
        var validate = Run("validate", path);
        validate.Exit.Should().Be(name is "Tables" or "NODES" ? 1 : 3, validate.Out + validate.Err);

        foreach (var args in new string[][]
                 {
                     ["show", path], ["coverage", path], ["upgrade", path, "-o", In("out.json")], ["convert", path, "-o", In("out.json")],
                     ["redact", path, "-o", In("out.json")], ["fetch", path, V2Wall, "-o", In("out.json")], ["index", path], ["query", path, "--class", "Wall"]
                 })
        {
            var (exit, stdout, stderr) = Run(args);
            exit.Should().Be(3, $"{args[0]}: {stdout}{stderr}");
            stderr.Should().StartWith("error: ", args[0]).And.NotContain("   at ", args[0]);
        }

        Names().Should().Equal("hostile.json");
    }

    private static (int Exit, string Out, string Err) Run(params string[] args)
    {
        var entry = Assembly.Load(new AssemblyName("srvt")).EntryPoint!;
        var (originalOut, originalErr) = (Console.Out, Console.Error);
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        Console.SetOut(stdout);
        Console.SetError(stderr);
        try
        {
            return ((int)entry.Invoke(null, [args])!, stdout.ToString(), stderr.ToString());
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalErr);
        }
    }
}
