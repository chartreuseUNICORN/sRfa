using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using sRvt.Serialization;

namespace sRvt.Index.Tests;

public sealed class BuildTests : Files
{
    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void Building_again_gives_the_same_answers(string fixture)
    {
        var path = Write(FixtureText(fixture));
        using var first = Indexed(path);

        // The same data in another order, and compressed.
        var reversed = Write(DeclarationsFirst(Reversed(JsonNode.Parse(FixtureText(fixture))!)).ToJsonString(), "b.json");
        CanonicalJson.WriteFile(JsonNode.Parse(FixtureText(fixture)), In("c.json.gz"));
        using var second = Indexed(reversed);
        using var third = Indexed(In("c.json.gz"));
        CaptureIndex.Build(path, In("again.sqlite"));
        using var again = CaptureIndex.Open(In("again.sqlite"));

        Answers(second).Should().Be(Answers(first));
        Answers(third).Should().Be(Answers(first));
        Answers(again).Should().Be(Answers(first));
        again.CaptureHash.Should().Be(first.CaptureHash).And.NotBe(second.CaptureHash);
    }

    /// <summary>Version 2 writes the same content as version 1 another way, so the two index alike.</summary>
    [Theory]
    [InlineData("v1.capture.json", "v2.capture.json")]
    [InlineData("v1-geometry.capture.json", "v2-geometry.capture.json")]
    public void A_v1_capture_and_its_v2_twin_give_the_same_answers(string v1, string v2)
    {
        using var before = Indexed(Write(FixtureText(Path.Combine("Versions", v1)), "a.json"));
        using var after = Indexed(Write(FixtureText(Path.Combine("Versions", v2)), "b.json"));

        Answers(after).Should().Be(Answers(before));
    }

    [Fact]
    public void The_plain_and_the_gzip_file_share_an_index()
    {
        var plain = Write(Small());
        Write(Small(), "a.json.gz");
        CaptureIndex.Build(In("a.json.gz"), In("i.sqlite"));

        using var index = CaptureIndex.OpenFor(plain, In("i.sqlite"));
        index.Node(WallId).Should().NotBeNull();
    }

    [Fact]
    public void A_byte_order_mark_is_passed_over()
    {
        File.WriteAllText(In("a.json"), FixtureText(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        using var index = Indexed(In("a.json"));
        index.Find(new NodeQuery(), 10).Items.Should().HaveCount(3);
    }

    [Fact]
    public void The_envelope_is_kept_without_nodes_geometry_and_types()
    {
        using var index = Indexed(Write(FixtureText()));

        var expected = Small();
        (expected.Nodes, expected.Geometry, expected.Types) = ([], [], null);
        Text(index.Envelope).Should().Be(Text(expected));
        index.Envelope.Scope!.Selection.Should().NotBeNull();
        index.Envelope.Coverage!.Classes["Autodesk.Revit.DB.Wall"].OutOfScope().Should().Be(5);
    }

    [Fact]
    public void The_envelope_keeps_shapes_not_tested_by_rebuilding()
    {
        var capture = Small();
        capture.Scope!.Geometry.Should().Be(GeometryLevels.Full);
        capture.Scope.RebuildTested = false;
        var path = Write(capture);
        File.ReadAllText(path).Should().Contain("\"rebuildTested\":false");

        using var index = Indexed(path);
        index.Envelope.Scope!.RebuildTested.Should().BeFalse();

        using var tested = Indexed(Write(Small(), "tested.json"));
        tested.Envelope.Scope!.RebuildTested.Should().BeNull();
    }

    [Fact]
    public void The_document_a_workset_and_what_was_asked_for_are_kept()
    {
        const string workset = "Workset:4f1a2b3c-0000-4000-8000-000000000001";
        var capture = Small();
        capture.Scope!.RevitWarnings = true;
        capture.Nodes["Document"] = new Node { Class = "Autodesk.Revit.DB.Document", Name = "Tower" };
        capture.Nodes[workset] = new Node { Class = "Autodesk.Revit.DB.Workset", Name = "Shell" };

        using var index = Indexed(Write(capture));

        index.Envelope.Scope!.RevitWarnings.Should().BeTrue();
        index.Find(new NodeQuery { Class = "Workset" }, 10).Items.Should().ContainSingle().Which.Key.Should().Be(workset);
        index.Find(new NodeQuery { Class = "Document" }, 10).Items.Should().ContainSingle().Which.Key.Should().Be("Document");
    }

    /// <summary>Tokens, nodes and skipped shapes then begin and end anywhere in the buffer, or do not fit in it.</summary>
    [Fact]
    public void A_capture_much_larger_than_the_buffer_is_read_whole()
    {
        var capture = Small();
        capture.Geometry.Values.First().Sat!.Data = new string('A', 300_000);
        for (var i = 0; i < 3000; i++)
        {
            capture.Nodes[$"n{i:D4}"] = new Node
            {
                Class = "Autodesk.Revit.DB.Wall", Name = new string('é', i % 97),
                Members = { ["Long"] = ValueNode.FromString(new string('x', i == 1500 ? 200_000 : i % 89) + i) }
            };
        }

        using var index = Indexed(Write(capture));

        index.Find(new NodeQuery(), 10_000).Items.Should().HaveCount(3003);
        foreach (var i in new[] { 0, 1, 1499, 1500, 1501, 2999 })
        {
            index.Node($"n{i:D4}")!.Name.Should().Be(new string('é', i % 97));
            index.Members($"n{i:D4}", 10).Items.Single().Text.Should().Be(capture.Nodes[$"n{i:D4}"].Members["Long"].AsString);
        }
    }

    [Fact]
    public void Redacted_not_captured_stub_and_empty_stay_apart()
    {
        var capture = Small();
        capture.Nodes["p"] = new Node
        {
            Class = "Autodesk.Revit.DB.ProjectInfo",
            Name = "Project Information",
            Members =
            {
                ["ClientName"] = ValueNode.FromString("Contoso"), ["Blank"] = ValueNode.FromString(""),
                ["None"] = ValueNode.Null(), ["NoItems"] = ValueNode.FromList([], true),
                ["Failed"] = ValueNode.Error("System.InvalidOperationException"), ["Left"] = ValueNode.Denied(ValueReasons.Determinism),
                ["Cut"] = ValueNode.Truncated(ValueReasons.MaxCollectionSize, 9)
            },
            Parameters =
            {
                new ParameterEntry { Kind = "builtIn", Key = "CLIENT_NAME", StorageType = "String", Value = ValueNode.FromString("Contoso"), Display = "Contoso" },
                new ParameterEntry { Kind = "project", Key = "Notes", StorageType = "String", Value = ValueNode.Null() }
            }
        };
        var path = Write(CaptureRedactor.Redact(capture));
        using var index = Indexed(path);

        index.Members("p", 100).Items.Select(v => (v.Path, v.State, v.Reason)).Should().Equal(
            ("Blank", ValueState.Empty, null), ("ClientName", ValueState.Redacted, "redacted"),
            ("Cut", ValueState.NotCaptured, "max-collection-size"), ("Failed", ValueState.NotCaptured, null),
            ("Left", ValueState.NotCaptured, "determinism"), ("NoItems", ValueState.Empty, null), ("None", ValueState.Empty, null));
        index.Parameters("p", 100).Items.Select(p => (p.Key, p.Value.State, p.Display)).Should().Equal(
            ("CLIENT_NAME", ValueState.Redacted, null), ("Notes", ValueState.Empty, null));

        Find(ValueTest.Parameter("CLIENT_NAME"), ValueState.Redacted).Should().Equal("p");
        Find(ValueTest.Parameter("CLIENT_NAME"), ValueState.Empty).Should().BeEmpty();
        Find(ValueTest.Parameter("Notes"), ValueState.Redacted).Should().BeEmpty();
        Find(ValueTest.Parameter("Notes"), ValueState.Empty).Should().Equal("p");

        // A stub has no values, and that is not the same as a node that was read and has none.
        index.Node(LevelId)!.IsStub.Should().BeTrue();
        index.Node(WallTypeId)!.IsStub.Should().BeFalse();
        index.Members(LevelId, 100).Items.Should().BeEmpty();

        index.Envelope.Warnings[^1].Should().StartWith("redacted: ");
        Encoding.UTF8.GetString(File.ReadAllBytes(CaptureIndex.DefaultPath(path))).Should().NotContain("Contoso")
            .And.NotContain(Folder, "a path can name the client too").And.Contain("Project Information");

        string[] Find(ValueTest test, ValueState state)
        {
            test.State = state;
            return index.Find(new NodeQuery { Values = { test } }, 100).Items.Select(n => n.Key).ToArray();
        }
    }

    [Fact]
    public void An_index_of_the_capture_before_it_changed_is_refused_and_built_again()
    {
        var path = Write(Small());
        CaptureIndex.Build(path);
        var time = File.GetLastWriteTimeUtc(path);

        // The same length and time, so that only the content tells.
        var changed = File.ReadAllText(path).Replace("Level 1", "Level 2");
        File.WriteAllText(path, changed);
        File.SetLastWriteTimeUtc(path, time);

        Problem(() => CaptureIndex.OpenFor(path)).Should().Be(IndexProblem.OtherCapture);
        using (var index = CaptureIndex.OpenOrBuild(path, out var built))
        {
            built.Should().Contain("before it changed");
            index.Node(LevelId)!.Name.Should().Be("Level 2");
        }

        using (CaptureIndex.OpenOrBuild(path, out var built))
            built.Should().BeNull();
        Names().Should().Equal("a.json", "a.json.index.sqlite");
    }

    [Fact]
    public void An_index_of_another_capture_is_refused_and_built_again()
    {
        var other = Small();
        other.Nodes.Clear();
        CaptureIndex.Build(Write(other, "other.json"), In("a.json.index.sqlite"));
        var path = Write(Small());

        Problem(() => CaptureIndex.OpenFor(path)).Should().Be(IndexProblem.OtherCapture);
        using var index = CaptureIndex.OpenOrBuild(path, out var built);
        built.Should().NotBeNull();
        index.Find(new NodeQuery(), 10).Items.Should().HaveCount(3);
    }

    [Theory]
    [InlineData("PRAGMA user_version = 99", IndexProblem.OtherVersion)]
    [InlineData("UPDATE meta SET value = '0' WHERE name = 'formatVersion'", IndexProblem.OtherVersion)]
    [InlineData("DELETE FROM meta WHERE name = 'captureHash'", IndexProblem.Damaged)]
    [InlineData("UPDATE meta SET value = '{' WHERE name = 'envelope'", IndexProblem.Damaged)]
    [InlineData("DROP TABLE meta", IndexProblem.Damaged)]
    public void An_index_of_another_version_or_without_its_parts_is_refused_and_built_again(string change, IndexProblem problem)
    {
        var path = Write(Small());
        CaptureIndex.Build(path);
        using (var connection = new SqliteConnection($"Data Source={CaptureIndex.DefaultPath(path)};Pooling=False"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = change;
            command.ExecuteNonQuery();
        }

        Problem(() => CaptureIndex.Open(CaptureIndex.DefaultPath(path))).Should().Be(problem);
        using var index = CaptureIndex.OpenOrBuild(path, out var built);
        built.Should().NotBeNull();
        index.Node(WallId).Should().NotBeNull();
    }

    [Fact]
    public void An_index_cut_short_is_refused_and_built_again()
    {
        var path = Write(Small());
        CaptureIndex.Build(path);
        using (var file = File.OpenWrite(CaptureIndex.DefaultPath(path)))
            file.SetLength(file.Length - 4096);

        Problem(() => CaptureIndex.Open(CaptureIndex.DefaultPath(path))).Should().Be(IndexProblem.Damaged);
        using var index = CaptureIndex.OpenOrBuild(path, out var built);
        built.Should().NotBeNull();
    }

    [Fact]
    public void Garbage_inside_an_index_is_reported_as_damage()
    {
        var path = Write(Small());
        CaptureIndex.Build(path);
        using (var file = File.OpenWrite(CaptureIndex.DefaultPath(path)))
        {
            file.Position = 4096;
            file.Write(Enumerable.Repeat((byte)0xA5, (int)file.Length - 4096).ToArray());
        }

        Problem(() => CaptureIndex.Open(CaptureIndex.DefaultPath(path))).Should().Be(IndexProblem.Damaged);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_file_that_is_not_an_index_is_never_overwritten(bool database)
    {
        var path = Write(Small());
        var target = In("precious");
        if (database)
        {
            using var connection = new SqliteConnection($"Data Source={target};Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "CREATE TABLE precious (x)";
            command.ExecuteNonQuery();
        }
        else
        {
            File.WriteAllText(target, "precious");
        }

        var before = File.ReadAllBytes(target);

        Problem(() => CaptureIndex.Build(path, target)).Should().Be(IndexProblem.NotAnIndex);
        Problem(() => CaptureIndex.OpenOrBuild(path, out _, target)).Should().Be(IndexProblem.NotAnIndex);
        Problem(() => CaptureIndex.Build(path, path)).Should().Be(IndexProblem.NotAnIndex);
        File.ReadAllBytes(target).Should().Equal(before);
    }

    public static TheoryData<string, string, Type> Broken()
    {
        var good = FixtureText();
        return new TheoryData<string, string, Type>
        {
            { "cut short", good[..^40], typeof(JsonException) },
            { "cut in a node", good[..good.IndexOf("\"Fire Rating\"", StringComparison.Ordinal)], typeof(JsonException) },
            { "cut in the geometry", good[..good.IndexOf("\"triangles\"", StringComparison.Ordinal)], typeof(JsonException) },
            { "empty", "", typeof(JsonException) },
            { "not an object", "[]", typeof(JsonException) },
            { "something after it", good + "{}", typeof(JsonException) },
            { "no kind", good.Replace("\"kind\": \"project\",\n", ""), typeof(JsonException) },
            { "another kind", good.Replace("\"kind\": \"project\"", "\"kind\": \"drawing\""), typeof(NotSupportedException) },
            { "newer", good.Replace("\"schemaVersion\": 2", "\"schemaVersion\": 3"), typeof(NotSupportedException) },
            { "no version", good.Replace("  \"schemaVersion\": 2,\n", ""), typeof(JsonException) },
            { "a node twice", good.Replace($"\"{LevelId}\": {{", $"\"{LevelId}\": {{}}, \"{LevelId}\": {{"), typeof(JsonException) },
            { "nodes twice", good.Replace("\"nodes\": {", "\"Nodes\": {}, \"nodes\": {"), typeof(JsonException) },
            { "null nodes", "{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":null}", typeof(JsonException) },
            { "half a character as kind", "{\"kind\":\"\\ud800\",\"schemaVersion\":1,\"nodes\":{}}", typeof(JsonException) },
            { "half a character in a node", "{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{\"a\":{\"name\":\"\\ud800\"}}}", typeof(JsonException) },
            { "a null node", "{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{\"a\":null}}", typeof(JsonException) },
            { "a null value", "{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{\"a\":{\"members\":{\"M\":null}}}}", typeof(JsonException) },
            { "declarations after nodes", "{\"kind\":\"project\",\"schemaVersion\":2,\"nodes\":{},\"declarations\":{}}", typeof(JsonException) },
            { "declarations in version 1", "{\"declarations\":{},\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{}}", typeof(JsonException) },
            { "declarations that are no shape", "{\"declarations\":{\"types\":{\"C\":{\"M\":\"number\"}}},\"kind\":\"project\",\"schemaVersion\":2,\"nodes\":{}}", typeof(JsonException) },
            { "a bare value with no shape", "{\"declarations\":{},\"kind\":\"project\",\"schemaVersion\":2,\"nodes\":{\"a\":{\"class\":\"C\",\"members\":{\"M\":1}}}}", typeof(JsonException) },
            { "a bare value that does not fit", "{\"declarations\":{\"types\":{\"C\":{\"M\":\"ref\"}}},\"kind\":\"project\",\"schemaVersion\":2,\"nodes\":{\"a\":{\"class\":\"C\",\"members\":{\"M\":1}}}}", typeof(JsonException) }
        };
    }

    [Theory]
    [MemberData(nameof(Broken))]
    public void A_broken_capture_leaves_nothing_and_the_old_index_as_it_was(string what, string json, Type error)
    {
        json.Should().NotBe(FixtureText(), what);
        var path = Write(json);

        var build = () => CaptureIndex.Build(path);
        build.Should().Throw<Exception>().Which.Should().BeAssignableTo(error, what);
        Names().Should().Equal("a.json");

        CaptureIndex.Build(Write(Small(), "good.json"), CaptureIndex.DefaultPath(path));
        var before = File.ReadAllBytes(CaptureIndex.DefaultPath(path));
        build.Should().Throw<Exception>();
        Names().Should().Equal("a.json", "a.json.index.sqlite", "good.json");
        File.ReadAllBytes(CaptureIndex.DefaultPath(path)).Should().Equal(before);

        // And what is there is not taken for the index of the broken file.
        var open = () => CaptureIndex.OpenOrBuild(path, out _);
        open.Should().Throw<Exception>().Which.Should().BeAssignableTo(error, what);
    }

    /// <summary>Also in a section that is passed over, and in the last bytes of a buffer.</summary>
    [Theory]
    [InlineData("{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{\"a\":{\"name\":\"?\"}}}", "*not valid UTF-8 at byte*")]
    [InlineData("{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{},\"geometry\":{\"a\":{\"b\":\"?\"}}}", "*not valid UTF-8*")]
    [InlineData("{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{},\"other\":\"?\"}", "*not valid UTF-8*")]
    // After the end, a byte that is no white space is refused for that before its encoding is looked at.
    [InlineData("{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{}}?", "*goes on after its end at byte 47*")]
    public void Text_that_is_not_utf8_is_refused(string json, string message)
    {
        var bytes = System.Text.Encoding.ASCII.GetBytes(json);
        bytes[Array.IndexOf(bytes, (byte)'?')] = 0xE9;
        File.WriteAllBytes(In("a.json"), bytes);

        var build = () => CaptureIndex.Build(In("a.json"));
        build.Should().Throw<JsonException>().WithMessage(message);
        Names().Should().Equal("a.json");
    }

    /// <summary>The bytes of one character can be in two reads.</summary>
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Text_of_several_bytes_a_character_is_read_at_every_offset(int offset)
    {
        var name = new string('x', offset) + string.Concat(Enumerable.Repeat("\u20ac", 100_000));
        var path = Write("{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{\"a\":{\"class\":\"C\",\"name\":\"" + name + "\"}}}");

        using var index = Indexed(path);
        index.Node("a")!.Name.Should().Be(name);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Damaged_gzip_leaves_nothing(bool checksum)
    {
        var path = Write(Small(), "a.json.gz");
        var bytes = File.ReadAllBytes(path);
        if (checksum)
            bytes[^8] ^= 0xFF;
        File.WriteAllBytes(path, checksum ? bytes : bytes[..^20]);

        var build = () => CaptureIndex.Build(path);
        build.Should().Throw<IOException>().WithMessage("*truncated or corrupt*");
        Names().Should().Equal("a.json.gz");
    }

    [Fact]
    public void Many_first_queries_at_once_all_get_an_answer()
    {
        for (var round = 0; round < 10; round++)
        {
            var path = Write(Small(), $"{round}.json");
            using var start = new Barrier(8);
            var names = new string?[8];
            var threads = Enumerable.Range(0, 8).Select(i => new Thread(() =>
            {
                start.SignalAndWait();
                try
                {
                    using var index = CaptureIndex.OpenOrBuild(path, out _);
                    names[i] = index.Node(LevelId)!.Name;
                }
                catch (Exception ex)
                {
                    names[i] = ex.ToString();
                }
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            names.Should().AllBe("Level 1");
        }

        Names().Should().HaveCount(20).And.NotContain(n => n.EndsWith(".tmp"));
    }

    [Fact]
    public void An_old_index_that_stays_open_is_reported_and_one_that_is_right_is_used()
    {
        var path = Write(Small());
        CaptureIndex.Build(path);
        using (CaptureIndex.Open(CaptureIndex.DefaultPath(path)))
        {
            // Another build of the same capture changes nothing.
            CaptureIndex.Build(path);

            File.WriteAllText(path, File.ReadAllText(path).Replace("Level 1", "Level 2"));
            var open = () => CaptureIndex.OpenOrBuild(path, out _);
            open.Should().Throw<IOException>().WithMessage("*could not be replaced*may have it open*");
            Names().Should().Equal("a.json", "a.json.index.sqlite");
        }

        using var index = CaptureIndex.OpenOrBuild(path, out _);
        index.Node(LevelId)!.Name.Should().Be("Level 2");
    }

    [Fact]
    public void An_old_index_that_is_open_for_a_moment_is_waited_for()
    {
        var path = Write(Small());
        CaptureIndex.Build(path);
        var reader = CaptureIndex.Open(CaptureIndex.DefaultPath(path));
        File.WriteAllText(path, File.ReadAllText(path).Replace("Level 1", "Level 2"));
        using var timer = new Timer(_ => reader.Dispose(), null, 500, Timeout.Infinite);

        using var index = CaptureIndex.OpenOrBuild(path, out var built);
        index.Node(LevelId)!.Name.Should().Be("Level 2");
    }

    [Fact]
    public void What_a_killed_build_left_is_deleted_by_the_next_one()
    {
        var path = Write(Small());
        foreach (var name in new[] { "~0123abcd.srvt-index.tmp", "~4567abcd.srvt-index.tmp", "~0123abcd.tmp", "~ab.srvt-index.tmp", "~my notes.srvt-index.tmp" })
            Write("private", name);
        foreach (var name in new[] { "~0123abcd.srvt-index.tmp", "~0123abcd.tmp", "~ab.srvt-index.tmp", "~my notes.srvt-index.tmp" })
            File.SetLastWriteTimeUtc(In(name), DateTime.UtcNow.AddHours(-1));

        CaptureIndex.Build(path);

        // The second could be of a build that runs now, and the third is not of an index.
        Names().Should().BeEquivalentTo("a.json", "a.json.index.sqlite", "~4567abcd.srvt-index.tmp", "~0123abcd.tmp",
            "~ab.srvt-index.tmp", "~my notes.srvt-index.tmp");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_capture_whose_index_would_be_far_larger_is_refused(bool unit)
    {
        var capture = Small();
        var name = new string('n', 20_000);
        capture.Nodes[WallId].Members = unit
            ? new()
            {
                ["O"] = ValueNode.FromObject("T", Enumerable.Range(0, 5000).ToDictionary(i => "m" + i, _ => ValueNode.FromDouble(1))
                    .Append(KeyValuePair.Create("GetUnitTypeId", ValueNode.FromTypeId(name))).ToDictionary(p => p.Key, p => p.Value))
            }
            : new() { [name] = ValueNode.FromList(Enumerable.Range(0, 5000).Select(_ => ValueNode.Null()).ToList(), true) };
        var path = Write(capture);

        var build = () => CaptureIndex.Build(path);
        build.Should().Throw<NotSupportedException>().WithMessage("*larger than the capture*");
        Names().Should().Equal("a.json");
    }

    [Fact]
    public void A_value_too_large_for_memory_is_refused()
    {
        var path = In("a.json");
        using (var file = new StreamWriter(path))
        {
            file.Write("{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{\"a\":{\"name\":\"");
            var block = new string('x', 1 << 20);
            for (var i = 0; i < 130; i++)
                file.Write(block);
            file.Write("\"}}}");
        }

        // The limits every reader keeps refuse the text at 16 MiB, before the index would hold the value.
        var build = () => CaptureIndex.Build(path);
        build.Should().Throw<JsonException>().WithMessage("*longer than 16 MiB*docs/FORMAT.md*");
        Names().Should().Equal("a.json");
    }

    /// <summary>
    /// A shape no reader takes: an index holds no geometry, but refuses the file as show does, so that it is not the
    /// index of a capture that is not one.
    /// </summary>
    [Theory]
    [InlineData("\"Knots\":[0,0,0,1,1,1]", "\"Knots\":[0,\"a\",0,1,1,1]")]
    [InlineData("\"Center\":{\"X\":1,", "\"Center\":{\"X\":\"one\",")]
    [InlineData("\"GetEndParameter\":{\"0\":0.25,\"1\":1.5}", "\"GetEndParameter\":[0.25,1.5]")]
    [InlineData("\"isRational\":true", "\"isRational\":1")]
    [InlineData("\"Degree\":2,", "\"Degree\":2.0,")]
    [InlineData("\"faceCount\":6", "\"faceCount\":\"six\"")]
    [InlineData("\"geometry\":{", "\"geometry\":[],\"x\":{")]
    public void A_shape_that_show_refuses_is_refused_by_the_index_too(string from, string to)
    {
        DocumentCaptureFile.SaveText(FixtureText(), In("v2.json"));
        var text = File.ReadAllText(In("v2.json"));
        text.Should().Contain(from);
        var at = text.IndexOf(from, StringComparison.Ordinal);
        var path = Write(text[..at] + to + text[(at + from.Length)..]);

        FluentActions.Invoking(() => DocumentCaptureFile.Read(path)).Should().Throw<JsonException>();
        var build = () => CaptureIndex.Build(path);
        build.Should().Throw<JsonException>().WithMessage("geometry*");
        Names().Should().Equal("a.json", "v2.json");
    }

    /// <summary>Shapes are read beside the nodes, and still the first fault in the file is the one reported.</summary>
    [Fact]
    public void A_shape_that_fails_is_reported_before_a_fault_after_it()
    {
        DocumentCaptureFile.SaveText(FixtureText(), In("v2.json"));
        var text = File.ReadAllText(In("v2.json")).Replace("\"Knots\":[0,0,0,1,1,1]", "\"Knots\":[0,\"a\",0,1,1,1]");
        text.Should().Contain("\"a\"");

        var after = text.Replace("\"tables\":{", "\"tables\":[],\"x\":{");
        for (var run = 0; run < 20; run++)
        {
            var build = () => CaptureIndex.Build(Write(after));
            build.Should().Throw<JsonException>().WithMessage("geometry['*");
        }

        // The checks of the text take the bytes before they are read, so what they refuse is refused first, as by show.
        var build2 = () => CaptureIndex.Build(Write(text.TrimEnd('\n') + "}"));
        build2.Should().Throw<JsonException>().WithMessage("The document goes on after its end at byte *");
    }

    /// <summary>Several shapes are read at once, and of two that fail the first in the file is the one reported.</summary>
    [Fact]
    public void Of_two_shapes_that_fail_the_first_in_the_file_is_reported()
    {
        DocumentCaptureFile.SaveText(FixtureText(), In("v2.json"));
        var lines = File.ReadAllLines(In("v2.json")).ToList();
        var at = lines.FindIndex(l => l.Contains("\"Knots\":[0,0,0,1,1,1]", StringComparison.Ordinal));
        at.Should().BeGreaterThan(0);
        var shape = lines[at];
        var value = shape[(shape.IndexOf("\":", StringComparison.Ordinal) + 2)..].TrimEnd(',');

        // The first fails late, as it is long; the last fails at once.
        var first = value.Replace("\"Knots\":[0,0,0,1,1,1]", "\"Knots\":[0,0,0,1,1,1," + string.Join(",", Enumerable.Repeat("0", 200_000)) + ",\"a\"]");
        var last = value.Replace("\"Knots\":[0,0,0,1,1,1]", "\"Knots\":\"b\"");
        var copies = new List<string> { $"\"s0000\":{first}" };
        copies.AddRange(Enumerable.Range(1, 300).Select(i => $"\"s{i:D4}\":{value}"));
        copies.Add($"\"s9999\":{last}");
        lines.RemoveAt(at);
        lines.InsertRange(at, copies.Select(c => c + ","));
        // The line after the last shape closes the map, so the last of these has no comma.
        lines[at + copies.Count - 1] = lines[at + copies.Count - 1].TrimEnd(',');
        if (!lines[at + copies.Count].TrimStart().StartsWith('}')) lines[at + copies.Count - 1] += ",";
        var path = Write(string.Join("\n", lines) + "\n");

        for (var run = 0; run < 20; run++)
        {
            var build = () => CaptureIndex.Build(path);
            build.Should().Throw<JsonException>().WithMessage("geometry['s0000']*");
        }
    }

    /// <summary>
    /// The fixtures cut at every byte and edited by a fixed sequence: the index is built or refused with an exception it
    /// documents, and no index is left of a file it refuses.
    /// </summary>
    [Fact]
    public void Damaged_captures_are_indexed_or_refused_as_documented()
    {
        var failures = new List<string>();
        void Try(string what, byte[] bytes)
        {
            var path = In("fuzz.json");
            File.WriteAllBytes(path, bytes);
            try
            {
                CaptureIndex.Build(path);
                CaptureIndex.Delete(path);
            }
            catch (Exception exception) when (exception is JsonException or NotSupportedException)
            {
                if (Names().Any(n => n != "fuzz.json")) failures.Add($"{what}: left {string.Join(", ", Names())}");
            }
            catch (Exception exception)
            {
                failures.Add($"{what}: {exception}");
            }
        }

        var v2 = Encoding.UTF8.GetBytes(FixtureText(Path.Combine("Versions", "v2.capture.json")));
        for (var length = 0; length < v2.Length; length++) Try($"cut at {length}", v2.Take(length).ToArray());

        var random = new Random(20261221);
        var sources = new[] { v2, Encoding.UTF8.GetBytes(FixtureText()) };
        string[] tokens = ["\"", "\\", "{", "}", "[", "]", ",", ":", "NaN", new string('9', 70), "\\ud800", "\"geometry\":[],", "\"Tables\":{},", "\"nodes\":{},", "true", "null", "0.5", "\u00e9"];
        for (var i = 0; i < 400; i++)
        {
            var bytes = new List<byte>(sources[i % 2]);
            var at = random.Next(bytes.Count);
            switch (random.Next(3))
            {
                case 0: bytes[at] = (byte)random.Next(256); break;
                case 1: bytes.InsertRange(at, Encoding.UTF8.GetBytes(tokens[random.Next(tokens.Length)])); break;
                default: bytes.RemoveRange(at, Math.Min(bytes.Count - at, random.Next(1, 32))); break;
            }

            Try($"#{i}", bytes.ToArray());
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public void An_entry_too_large_for_memory_is_refused_before_it_is_held()
    {
        // Short strings, so that only the size of the entry is over a limit: 129 MiB in one node.
        var path = In("a.json");
        using (var file = new StreamWriter(path))
        {
            file.Write("{\"kind\":\"project\",\"schemaVersion\":1,\"nodes\":{\"a\":{\"members\":[");
            var block = string.Join(",", Enumerable.Repeat("\"xxxxxxxxxxxxxx\"", 1 << 16));
            for (var i = 0; i < 129; i++)
                file.Write((i == 0 ? "" : ",") + block);
            file.Write("]}}}");
        }

        var build = () => CaptureIndex.Build(path);
        build.Should().Throw<JsonException>().WithMessage("*An entry of nodes or geometry is longer than 128 MiB*");
        Names().Should().Equal("a.json");
    }

    private static IndexProblem Problem(Action action) => action.Should().Throw<CaptureIndexException>().Which.Problem;

    private static string Answers(CaptureIndex index)
    {
        var nodes = index.Find(new NodeQuery(), 1000).Items;
        return Text(nodes.Select(n => new
        {
            n, Members = index.Members(n.Key, 1000), Parameters = index.Parameters(n.Key, 1000), Shapes = index.Shapes(n.Key, 1000),
            From = index.RefsFrom(n.Key, 1000), To = index.RefsTo(n.Key, 1000)
        })) + Text(index.Envelope);
    }

    /// <summary>Version 2's declarations must come before the nodes, so that a node can be read on its own.</summary>
    private static JsonNode DeclarationsFirst(JsonNode capture)
    {
        var o = capture.AsObject();
        if (o["declarations"] is not { } declarations) return capture;
        o.Remove("declarations");
        var result = new JsonObject { ["declarations"] = declarations };
        foreach (var p in o.ToList())
        {
            o.Remove(p.Key);
            result[p.Key] = p.Value;
        }

        return result;
    }

    private static JsonNode Reversed(JsonNode node) => node switch
    {
        JsonObject o => new JsonObject(o.Reverse().Select(p => KeyValuePair.Create(p.Key, p.Value is null ? null : (JsonNode?)Reversed(p.Value)))),
        JsonArray a => new JsonArray(a.Select(i => i is null ? null : Reversed(i)).ToArray()),
        _ => node.DeepClone()
    };
}
