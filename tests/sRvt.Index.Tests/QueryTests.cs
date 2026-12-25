using System.Globalization;

namespace sRvt.Index.Tests;

/// <summary>Every query gives what the same question asked of the <see cref="DocumentCapture"/> itself does.</summary>
public sealed class QueryTests : Files
{
    private const int All = 100_000;

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void Nodes_are_found_by_class_category_and_name(string fixture)
    {
        var path = Write(FixtureText(fixture));
        var capture = DocumentCaptureFile.Read(path);
        using var index = Indexed(path);

        Keys(index, new NodeQuery()).Should().Equal(Keys(capture, _ => true)).And.NotBeEmpty();
        foreach (var node in capture.Nodes.Values)
        {
            Keys(index, new NodeQuery { Class = node.Class }).Should().Equal(Keys(capture, n => n.Class == node.Class));
            Keys(index, new NodeQuery { Class = node.Class!.Split('.')[^1] }).Should().Equal(Keys(capture, n => n.Class == node.Class));
            if (node.Category is not null)
                Keys(index, new NodeQuery { Category = node.Category }).Should().Equal(Keys(capture, n => n.Category == node.Category));
            Keys(index, new NodeQuery { Name = node.Name }).Should().Equal(Keys(capture, n => n.Name == node.Name));
            var part = node.Name![1..].ToUpperInvariant();
            Keys(index, new NodeQuery { NameContains = part }).Should()
                .Equal(Keys(capture, n => n.Name!.Contains(part, StringComparison.OrdinalIgnoreCase))).And.NotBeEmpty();
            Keys(index, new NodeQuery { Class = node.Class, Name = node.Name }).Should()
                .Equal(Keys(capture, n => n.Class == node.Class && n.Name == node.Name));
        }
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void A_node_has_the_same_members_parameters_and_shapes(string fixture)
    {
        var path = Write(FixtureText(fixture));
        var capture = DocumentCaptureFile.Read(path);
        using var index = Indexed(path);

        foreach (var (key, node) in capture.Nodes)
        {
            index.Node(key).Should().Be(new IndexedNode(key, node.Class, node.Category, node.Name, node.Stub == true, node.Geometry is not null));
            index.Members(key, All).Items.Should().Equal(Members(node));
            index.Parameters(key, All).Items.Should().Equal(node.Parameters.Select(p =>
                new IndexedParameter(p.Kind!, p.Key!, p.StorageType, p.Spec, p.Display, Flat($"parameters['{p.Kind}:{p.Key}']", p.Value!, null).First())));
            index.Shapes(key, All).Items.Should().Equal(
                (node.Geometry?.Shapes ?? []).Select(s => new IndexedShape(s.Shape!, s.PlacementHash)));
        }
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void The_links_and_boxes_of_all_nodes_are_those_of_each(string fixture)
    {
        var path = Write(FixtureText(fixture));
        var capture = DocumentCaptureFile.Read(path);
        using var index = Indexed(path);

        index.Links().Should().BeEquivalentTo(capture.Nodes.Keys.SelectMany(k => index.RefsFrom(k, All).Items)
            .Where(r => r.TargetNode is not null).Select(r => new IndexedLink(r.Source.Key, r.Path, r.Target)));
        index.Boxes().Should().BeEquivalentTo(capture.Nodes.Where(n => n.Value.Geometry?.Box is not null).Select(n => new IndexedBox(n.Key,
            (n.Value.Geometry!.Box!.Min!.X, n.Value.Geometry.Box.Min.Y, n.Value.Geometry.Box.Min.Z),
            (n.Value.Geometry.Box.Max!.X, n.Value.Geometry.Box.Max.Y, n.Value.Geometry.Box.Max.Z))));
    }

    /// <summary>Revit's own box is in a member. Its corners are in the coordinates of its transform, here a quarter turn and a move.</summary>
    [Fact]
    public void An_object_without_shapes_has_the_box_of_its_member()
    {
        const string Min = """{"kind":"object","typeName":"XYZ","members":{"X":{"kind":"int","asInteger":1},"Y":{"kind":"double","asDouble":2},"Z":{"kind":"double","asDouble":3} } }""";
        static string Point(double x, double y, double z) => $$"""{"kind":"object","typeName":"XYZ","members":{"X":{"kind":"double","asDouble":{{x}}},"Y":{"kind":"double","asDouble":{{y}}},"Z":{"kind":"double","asDouble":{{z}} } } }""";
        static string Of(string min, string more) => $$"""{"class":"A","members":{"BoundingBox":{"kind":"object","typeName":"BoundingBoxXYZ","members":{"Min":{{min}},"Max":{{Point(4, 6, 8)}}{{more}} } } } }""";
        var turned = $$""","Transform":{"kind":"object","typeName":"Transform","members":{"Origin":{{Point(100, 0, 0)}},"BasisX":{{Point(0, 1, 0)}},"BasisY":{{Point(-1, 0, 0)}},"BasisZ":{{Point(0, 0, 1)}} } }""";
        using var index = Indexed(Write($$"""
            {"kind":"project","schemaVersion":1,"nodes":{"none":{"class":"A","members":{"BoundingBox":{"kind":"null"} } },
             "odd":{{Of(Min, "")}},"plain":{{Of(Point(1, 2, 3), "")}},"turned":{{Of(Point(1, 2, 3), turned)}} } }
            """));

        index.Boxes().Should().BeEquivalentTo([new IndexedBox("plain", (1, 2, 3), (4, 6, 8)), new IndexedBox("turned", (94, 1, 3), (98, 4, 8))]);
        index.Numbers("BoundingBox.Min.X").Should().BeEquivalentTo(new Dictionary<string, double> { ["odd"] = 1, ["plain"] = 1, ["turned"] = 1 });
        index.Numbers("Nothing").Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void Nodes_are_found_by_every_value_they_have(string fixture)
    {
        var path = Write(FixtureText(fixture));
        var capture = DocumentCaptureFile.Read(path);
        using var index = Indexed(path);

        foreach (var node in capture.Nodes.Values)
        {
            foreach (var value in Members(node))
                Check(() => ValueTest.Member(value.Path), value, n => Members(n).Where(v => v.Path == value.Path));
            foreach (var parameter in node.Parameters)
            {
                Check(() => ValueTest.Parameter(parameter.Key!), Flat("", parameter.Value!, null).First(),
                    n => n.Parameters.Where(p => p.Key == parameter.Key).Select(p => Flat("", p.Value!, null).First()));
            }
        }

        void Check(Func<ValueTest> create, IndexedValue value, Func<Node, IEnumerable<IndexedValue>> of)
        {
            Same(_ => { }, _ => true);
            Same(t => t.State = value.State, v => v.State == value.State);
            if (value.Text is not null)
                Same(t => t.EqualTo = value.Text, v => v.Text == value.Text);
            if (value.Number is null)
                return;

            var number = Convert.ToDouble(value.Number, CultureInfo.InvariantCulture);
            Same(t => t.EqualTo = number.ToString("R", CultureInfo.InvariantCulture), v => Number(v) == number);
            Same(t => t.Min = number, v => Number(v) >= number);
            Same(t => t.Max = number, v => Number(v) <= number);
            index.Find(With(t => t.Min = Math.BitIncrement(number)), All).Items.Select(n => n.Key).Should()
                .Equal(Keys(capture, n => of(n).Any(v => Number(v) > number)));

            NodeQuery With(Action<ValueTest> set)
            {
                var test = create();
                set(test);
                return new NodeQuery { Values = { test } };
            }

            void Same(Action<ValueTest> set, Func<IndexedValue, bool> matches) =>
                Keys(index, With(set)).Should().Equal(Keys(capture, n => of(n).Any(matches))).And.NotBeEmpty();
        }
    }

    [Theory]
    [MemberData(nameof(AllFixtures))]
    public void References_are_found_from_both_ends(string fixture)
    {
        var path = Write(FixtureText(fixture));
        var capture = DocumentCaptureFile.Read(path);
        using var index = Indexed(path);
        var refs = capture.Nodes.OrderBy(n => n.Key, StringComparer.Ordinal).SelectMany(n => Refs(n.Key, n.Value)).ToList();

        refs.Should().NotBeEmpty();
        foreach (var key in capture.Nodes.Keys)
            index.RefsFrom(key, All).Items.Select(Short).Should().Equal(refs.Where(r => r.Source == key));
        foreach (var target in refs.Select(r => r.Target).Concat(capture.Nodes.Keys).Distinct())
        {
            var found = index.RefsTo(target, All).Items;
            found.Select(Short).Should().Equal(refs.Where(r => r.Target == target));
            found.Where(r => r.TargetNode != index.Node(target) || r.Source != index.Node(r.Source.Key)).Should().BeEmpty();
        }

        static (string Source, string Path, string Target) Short(IndexedRef r) => (r.Source.Key, r.Path, r.Target);
    }

    /// <summary>Written out, because the other tests and the index could share a mistake.</summary>
    [Fact]
    public void The_paths_and_references_of_the_small_fixture()
    {
        using var index = Indexed(Write(FixtureText()));

        index.RefsFrom(WallId, All).Items.Select(r => (r.Path, r.Target)).Should().Equal(
            ("Layers[2]", LevelId),
            ("Location.Level", LevelId),
            ("Overrides['Category']", "BuiltInCategory.OST_Walls"),
            ("WallType", WallTypeId),
            ("parameters['builtIn:ELEM_TYPE_PARAM']", WallTypeId),
            ("geometry.shapes[0].faceMaterials", "BuiltInCategory.OST_Walls"),
            ("geometry.shapes[0].faceMaterials", "BuiltInCategory.OST_Doors"));
        Keys(index, new NodeQuery { Values = { ValueTest.Parameter("WALL_ATTR_WIDTH_PARAM") } }).Should().Equal(WallId);
        index.Parameters(WallId, All).Items[0].Should().Be(new IndexedParameter("builtIn", "WALL_ATTR_WIDTH_PARAM", "Double", "autodesk.spec.aec:length-2.0.0", "200 mm",
            new IndexedValue("parameters['builtIn:WALL_ATTR_WIDTH_PARAM']", "double", ValueState.Value, null, 0.6561679790026247, null, null, null, null)));
    }

    [Fact]
    public void A_limit_cuts_a_list_in_its_order_and_says_so()
    {
        using var index = Indexed(Write(FixtureText()));

        var first = index.Find(new NodeQuery(), 2);
        first.Items.Select(n => n.Key).Should().Equal(WallTypeId, WallId);
        first.HasMore.Should().BeTrue();
        index.Find(new NodeQuery(), 3).HasMore.Should().BeFalse();
        index.Find(new NodeQuery(), int.MaxValue).Items.Should().HaveCount(3);

        Cut(n => index.Members(WallId, n));
        Cut(n => index.Parameters(WallId, n));
        Cut(n => index.RefsFrom(WallId, n));
        Cut(n => index.RefsTo(LevelId, n));
        index.Shapes(WallId, 1).HasMore.Should().BeFalse();
        index.Invoking(i => i.Find(new NodeQuery(), 0)).Should().Throw<ArgumentOutOfRangeException>();

        static void Cut<T>(Func<int, IndexPage<T>> list)
        {
            var all = list(All);
            all.HasMore.Should().BeFalse();
            list(1).Items.Should().Equal(all.Items.Take(1));
            list(1).HasMore.Should().BeTrue();
        }
    }

    [Fact]
    public void Lists_are_in_the_order_of_keys_whatever_the_order_of_the_file()
    {
        const string refs = """{"class":"C","members":{"Z":{"kind":"ref","ref":"t"},"A":{"kind":"ref","ref":"t"}}}""";
        using var index = Indexed(Write($$"""{"kind":"project","schemaVersion":1,"nodes":{"b":{{refs}},"c":{{refs}},"B":{{refs}},"a":{{refs}} } }"""));

        Keys(index, new NodeQuery { Class = "C" }).Should().BeEmpty("C is short for Autodesk.Revit.DB.C");
        Keys(index, new NodeQuery()).Should().Equal("B", "a", "b", "c");
        index.RefsTo("t", All).Items.Select(r => r.Source.Key + r.Path).Should().Equal("BA", "BZ", "aA", "aZ", "bA", "bZ", "cA", "cZ");
        index.RefsTo("t", 3).Items.Select(r => r.Source.Key + r.Path).Should().Equal("BA", "BZ", "aA");
    }

    [Fact]
    public void Text_from_a_caller_is_never_SQL_or_a_pattern()
    {
        var capture = Small();
        capture.Nodes[LevelId].Name = @"50% o'f_a\b";
        using var index = Indexed(Write(capture));

        foreach (var part in new[] { "0%", "o'f", "f_a", @"a\b" })
            Keys(index, new NodeQuery { NameContains = part }).Should().Equal(LevelId);
        foreach (var part in new[] { "5%f", "f_f", "' OR 1=1 --" })
            Keys(index, new NodeQuery { NameContains = part }).Should().BeEmpty();
        foreach (var text in new[] { "' OR 1=1 --", "x'); DROP TABLE node; --" })
        {
            Keys(index, new NodeQuery { Class = text }).Should().BeEmpty();
            Keys(index, new NodeQuery { Values = { ValueTest.Parameter(text), ValueTest.Member(text) } }).Should().BeEmpty();
            index.Node(text).Should().BeNull();
            index.RefsTo(text, All).Items.Should().BeEmpty();
        }

        Keys(index, new NodeQuery()).Should().HaveCount(3);
    }

    [Fact]
    public void A_part_of_a_name_is_found_whatever_the_case_of_any_letter()
    {
        var capture = Small();
        capture.Nodes[LevelId].Name = "\u00c9tage \u0416\u03a9";
        using var index = Indexed(Write(capture));

        foreach (var part in new[] { "\u00e9TAGE", "\u00c9tage", "\u0436\u03c9" })
            Keys(index, new NodeQuery { NameContains = part }).Should().Equal(LevelId);
        Keys(index, new NodeQuery { NameContains = "etage" }).Should().BeEmpty();
    }

    [Fact]
    public void A_query_that_is_too_much_is_the_fault_of_the_caller()
    {
        using var index = Indexed(Write(FixtureText()));

        var query = new NodeQuery { NameContains = new string('x', 100_000) };
        for (var i = 0; i < CaptureIndex.MaxValueTests; i++)
            query.Values.Add(new[] { ValueTest.Member("Width"), ValueTest.Parameter("Fire Rating") }[i % 2]);
        Keys(index, query).Should().BeEmpty();
        query.NameContains = null;
        Keys(index, query).Should().Equal(WallId);

        query.Values.Add(ValueTest.Member("Width"));
        index.Invoking(i => i.Find(query, 1)).Should().Throw<ArgumentException>().WithMessage("*at most 100*");
    }

    [Fact]
    public void A_number_has_the_unit_that_its_object_names()
    {
        var capture = Small();
        capture.Nodes[WallId].Members["Distance"] = ValueNode.FromObject("Autodesk.Revit.DB.Visual.AssetPropertyDistance", new()
        {
            ["GetUnitTypeId"] = ValueNode.FromTypeId("autodesk.unit.unit:inches-1.0.1"),
            ["Value"] = ValueNode.FromDouble(12),
            ["Size"] = ValueNode.FromInteger(1)
        });
        using var index = Indexed(Write(capture));

        var values = index.Members(WallId, All).Items.ToDictionary(v => v.Path);
        values["Distance.Value"].Unit.Should().Be("autodesk.unit.unit:inches-1.0.1");
        values["Distance.Value"].Number.Should().BeOfType<double>().And.Be(12.0);
        values["Distance.Size"].Number.Should().BeOfType<long>();
        values["Distance.Size"].Unit.Should().BeNull();
        values["Width"].Unit.Should().BeNull("the capture does not say");
    }

    private static string[] Keys(CaptureIndex index, NodeQuery query) => index.Find(query, All).Items.Select(n => n.Key).ToArray();

    private static string[] Keys(DocumentCapture capture, Func<Node, bool> matches) =>
        capture.Nodes.Where(n => matches(n.Value)).Select(n => n.Key).Order(StringComparer.Ordinal).ToArray();

    private static double? Number(IndexedValue value) => value.Number is null ? null : Convert.ToDouble(value.Number, CultureInfo.InvariantCulture);

    private static IEnumerable<IndexedValue> Members(Node node) =>
        node.Members.OrderBy(m => m.Key, StringComparer.Ordinal).SelectMany(m => Flat(m.Key, m.Value, null));

    private static IEnumerable<(string Source, string Path, string Target)> Refs(string key, Node node)
    {
        foreach (var value in Members(node).Concat(node.Parameters.SelectMany(p => Flat($"parameters['{p.Kind}:{p.Key}']", p.Value!, null))))
        {
            if (value.Kind == ValueKinds.Ref)
                yield return (key, value.Path, value.Text!);
        }

        foreach (var (shape, i) in (node.Geometry?.Shapes ?? []).Select((s, i) => (s, i)))
        {
            foreach (var material in (shape.FaceMaterials ?? []).Where(m => m is not null).Distinct())
                yield return (key, $"geometry.shapes[{i}].faceMaterials", material!);
        }
    }

    /// <summary>The fixtures have no member name or key that needs escaping.</summary>
    private static IEnumerable<IndexedValue> Flat(string path, ValueNode v, string? unit)
    {
        object? number = v.AsBool is { } b ? (b ? 1L : 0L) : v.AsInteger is { } n ? (object)n : v.AsDouble;
        var count = v.Items?.Count ?? v.Entries?.Count ?? v.Count;
        var state = v.Kind switch
        {
            "denied" when v.Reason == "redacted" => ValueState.Redacted,
            "denied" or "truncated" or "error" => ValueState.NotCaptured,
            "null" => ValueState.Empty,
            "string" when v.AsString == "" => ValueState.Empty,
            "list" or "map" when count == 0 => ValueState.Empty,
            _ => ValueState.Value
        };
        yield return new IndexedValue(path, v.Kind!, state, v.TypeName, number,
            v.Ref ?? v.AsString ?? (v.AsBool is { } flag ? (flag ? "true" : "false") : null), v.Kind == "double" ? unit : null, count, v.Reason);

        var children = (v.Members ?? []).OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => (Path: $"{path}.{m.Key}", m.Value, Unit: v.Members!.GetValueOrDefault("GetUnitTypeId")?.AsString))
            .Concat((v.Items ?? []).Select((item, i) => (Path: $"{path}[{i}]", Value: item, Unit: (string?)null)))
            .Concat((v.Entries ?? []).OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => (Path: $"{path}['{e.Key}']", e.Value, Unit: (string?)null)));
        foreach (var child in children)
        {
            foreach (var value in Flat(child.Path, child.Value, child.Unit))
                yield return value;
        }
    }
}
