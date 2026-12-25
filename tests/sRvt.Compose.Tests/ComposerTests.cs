using System.Diagnostics;
using sRvt.Identity;
using static sRvt.Compose.Tests.Samples;

namespace sRvt.Compose.Tests;

public class ComposerTests
{
    private readonly FakeDocument _target = new();

    // ---- the request ----

    [Fact]
    public void An_empty_choice_is_an_error()
    {
        var act = () => new ComposeRequest(Capture(Item("a")), []);

        act.Should().Throw<ArgumentException>().WithMessage("Choose at least one*");
    }

    [Fact]
    public void An_unknown_key_is_reported_for_that_key_and_the_rest_continue()
    {
        var result = Run(Capture(Item("a")), "a", "nowhere");

        Entry(result, "nowhere").Reason.Should().Be("the capture has no such node");
        Outcomes(result).Should().Equal(("a", ComposeOutcome.Created), ("nowhere", ComposeOutcome.NotCreated));
    }

    [Fact]
    public void Only_chosen_objects_and_what_they_refer_to_are_created()
    {
        var result = Run(Capture(Item("a", uses: ["b"]), Item("b"), Item("c")), "a");

        result.Entries.Select(e => (e.SourceKey, e.Chosen)).Should().Equal(("a", true), ("b", false));
        _target.Nodes.Should().HaveCount(2);
    }

    // ---- order and cycles ----

    [Fact]
    public void Objects_are_created_after_what_they_need_and_otherwise_by_key()
    {
        var capture = Capture(Item("a", needs: ["z"]), Item("b", uses: ["y"]), Item("y"), Item("z", needs: ["m"]), Item("m"));

        Run(capture, "b", "a");

        _target.Created.Should().Equal("b", "m", "y", "z", "a");
    }

    [Fact]
    public void Everything_is_created_before_anything_is_configured_so_a_configuration_cycle_works()
    {
        var result = Run(Capture(Item("a", uses: ["b"]), Item("b", uses: ["a"])), "a");

        Outcomes(result).Should().Equal(("a", ComposeOutcome.Created), ("b", ComposeOutcome.Created));
        Stored(result, "a").Members["Uses"].Items!.Single().Ref.Should().Be(Entry(result, "b").TargetId);
        Stored(result, "b").Members["Uses"].Items!.Single().Ref.Should().Be(Entry(result, "a").TargetId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_level_ends_at_its_height_although_setting_its_type_moves_it(bool cycle)
    {
        // In the cycle the type is visited first, so level a is configured before it.
        var key = cycle ? "0type" : "type";
        var type = LevelType(key, "Head");
        if (cycle) type.Item2.Members["GetLevel"] = ValueNode.FromRef("a");
        // The first time the base of the type is set, what is measured from it moves.
        var moves = true;
        _target.SideEffect[key] = () =>
        {
            foreach (var level in _target.Nodes.Values.Where(n => moves && n.Members.ContainsKey("Elevation")))
                level.Members["Elevation"] = ValueNode.FromDouble(level.Members["Elevation"].AsDouble!.Value - 3);
            moves = false;
        };

        var result = Compose(Request(Capture(LevelOfType("a", "Level 1", key), LevelOfType("z", "Level 2", key), type), "a", "z", key));

        _target.Created.Should().Equal(cycle ? [key, "a", "z"] : ["a", key, "z"]);
        Outcomes(result).Should().OnlyContain(o => o.Item2 == ComposeOutcome.Created);
        Stored(result, "a").Members["Elevation"].AsDouble.Should().Be(10);
        Stored(result, "z").Members["Elevation"].AsDouble.Should().Be(10);
    }

    [Fact]
    public void Objects_are_configured_after_what_they_refer_to_and_again_where_a_cycle_prevents_that()
    {
        // a -> b -> c -> b, and d -> a.
        Run(Capture(Item("a", uses: ["b"]), Item("b", uses: ["c"]), Item("c", uses: ["b"]), Item("d", uses: ["a"])), "a", "d");

        _target.Created.Should().Equal("a", "b", "c", "d");
        _target.Configured.Should().Equal("c", "b", "a", "d", "c");
    }

    [Fact]
    public void A_line_style_and_its_graphics_styles_are_configured_once()
    {
        Compose(Request(Capture(LineStyle("Dashed")), $"Category:{Lines}/Dashed"));

        _target.Configured.Should().Equal("Dashed-projection", $"Category:{Lines}/Dashed");
    }

    [Fact]
    public void A_construction_cycle_is_named_and_the_rest_continue()
    {
        var capture = Capture(Item("a", needs: ["b"]), Item("b", needs: ["c"]), Item("c", needs: ["b"]), Item("d"), Item("self", needs: ["self"]));

        var result = Run(capture, "a", "d", "self");

        Entry(result, "b").Reason.Should().EndWith("'b' -> 'c' -> 'b'");
        Entry(result, "c").Reason.Should().EndWith("'b' -> 'c' -> 'b'");
        Entry(result, "self").Reason.Should().EndWith("'self' -> 'self'");
        Entry(result, "a").Reason.Should().Be("it needs 'b', which was not created");
        Entry(result, "d").Outcome.Should().Be(ComposeOutcome.Created);
        _target.Created.Should().Equal("d");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_chain_of_100000_objects_is_composed(bool construction)
    {
        const int count = 100_000;
        static string Key(int i) => $"n{i:d6}";
        var nodes = Enumerable.Range(0, count).Select(i =>
        {
            string[] next = i + 1 < count ? [Key(i + 1)] : [];
            return construction ? Item(Key(i), needs: next) : Item(Key(i), uses: next);
        });
        var capture = Capture(nodes.ToArray());
        var watch = Stopwatch.StartNew();

        var result = Run(capture, Key(0));

        result.Entries.Should().HaveCount(count).And.OnlyContain(e => e.Outcome == ComposeOutcome.Created);
        _target.Created[0].Should().Be(construction ? Key(count - 1) : Key(0));
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromMinutes(1), "the work must not grow with the square of the size");
    }

    [Fact]
    public void A_construction_cycle_of_100000_objects_is_found()
    {
        const int count = 100_000;
        var capture = Capture(Enumerable.Range(0, count).Select(i => Item($"n{i}", needs: [$"n{(i + 1) % count}"])).ToArray());

        var result = Run(capture, "n0");

        result.Entries.Should().HaveCount(count).And.OnlyContain(e => e.Outcome == ComposeOutcome.NotCreated);
        Entry(result, "n0").Reason.Should().EndWith($"'n19' -> {count - 20} more -> 'n0'");
    }

    // ---- dependencies ----

    [Fact]
    public void A_dependency_the_target_has_is_pointed_at_and_left_alone()
    {
        Add(Level("existing", "Level 1", elevation: 99));
        var capture = Capture(Filter("f", "On level 1", "source-level"), Level("source-level", "Level 1"));

        var result = Compose(Request(capture, "f"));

        Outcomes(result).Should().Equal(("f", ComposeOutcome.Created));
        result.Remap.Entries["source-level"].Should().Be("existing");
        _target.Nodes["existing"].Members["Elevation"].AsDouble.Should().Be(99);
    }

    [Theory]
    [InlineData("not asked for", false)]
    [InlineData("asked for", true)]
    [InlineData("named in an override", true)]
    public void A_dependency_the_target_lacks_is_created_only_when_the_request_asks_for_it(string how, bool created)
    {
        var request = new ComposeRequest(Capture(LevelOfType("l", "Level 1", "t"), LevelType("t", "Head")), ["l"]) { CreateDependencies = how == "asked for" };
        if (how == "named in an override") request.PolicyOverrides["t"] = MatchPolicy.Reuse;

        var result = Compose(request);

        if (created)
        {
            Outcomes(result).Should().Equal(("l", ComposeOutcome.Created), ("t", ComposeOutcome.Created));
            Stored(result, "l").Members["GetTypeId"].Ref.Should().Be(Entry(result, "t").TargetId);
            return;
        }

        _target.Created.Should().Equal("l");
        Entry(result, "l").Outcome.Should().Be(ComposeOutcome.CreatedWithDifferences);
        Entry(result, "l").UnmetReferences.Should().ContainSingle().Which.Should().BeEquivalentTo(new UnmetReference("members['GetTypeId']", "t",
            "the target has no match for it, and the request does not ask for dependencies to be created", []));
    }

    [Fact]
    public void What_is_needed_for_creation_is_not_created_unasked_either_and_a_match_is_used_without_asking()
    {
        Add(LevelType("existing", "Head"));
        var request = new ComposeRequest(Capture(
            LevelOfType("l", "Level 1", "t"), LevelType("t", "Head"), Filter("f", "Filter", "m"), Level("m", "Level 2")), ["l", "f"]);

        var result = Compose(request);

        Stored(result, "l").Members["GetTypeId"].Ref.Should().Be("existing");
        Entry(result, "f").Outcome.Should().Be(ComposeOutcome.NotCreated);
        Entry(result, "f").Reason.Should().Contain("'m'").And.Contain("does not ask");
        _target.Created.Should().Equal("l");
    }

    [Fact]
    public void A_chosen_graphics_style_brings_its_category_without_asking_for_dependencies()
    {
        var result = Compose(new ComposeRequest(Capture(LineStyle("Dashed", "p"), LinePattern("p", "Dash")), ["Dashed-projection"]));

        _target.Created.Should().Equal($"Category:{Lines}/Dashed");
        Entry(result, "Dashed-projection").Outcome.Should().Be(ComposeOutcome.Created);
        Entry(result, $"Category:{Lines}/Dashed").UnmetReferences.Should().ContainSingle().Which.SourceKey.Should().Be("p");
    }

    [Fact]
    public void A_shared_dependency_is_created_once()
    {
        var result = Run(Capture(Item("a", needs: ["s"]), Item("b", uses: ["s"]), Item("s")), "a", "b");

        _target.Created.Count(k => k == "s").Should().Be(1);
        result.Entries.Should().HaveCount(3);
    }

    [Fact]
    public void A_missing_dependency_prevents_creation_only_when_it_is_needed_for_it()
    {
        var capture = Capture(Item("needs", needs: ["m"]), Item("uses", uses: ["m"]), Material("m", "Steel"));

        var result = Run(capture, "needs", "uses");

        Outcomes(result).Should().Equal(("needs", ComposeOutcome.NotCreated), ("uses", ComposeOutcome.CreatedWithDifferences));
        var expected = new UnmetReference("members['Needs'].items[0]", "m", $"No support has been declared for class {Db}Material.", []);
        Entry(result, "needs").UnmetReferences.Should().ContainSingle().Which.Should().BeEquivalentTo(expected);
        Entry(result, "needs").Reason.Should().Contain("'m'");
        Entry(result, "uses").UnmetReferences.Should().ContainSingle().Which.Path.Should().Be("members['Uses'].items[0]");
    }

    [Fact]
    public void An_ambiguous_dependency_is_reported_with_its_candidates_and_never_chosen()
    {
        Add(Material("t1", "Steel"));
        Add(Material("t2", "Steel"));

        var result = Run(Capture(Item("a", uses: ["m"]), Material("m", "Steel")), "a");

        Entry(result, "a").Outcome.Should().Be(ComposeOutcome.CreatedWithDifferences);
        Entry(result, "a").UnmetReferences.Single().Candidates.Should().Equal("t1", "t2");
        result.Remap.TryGet("m", out _).Should().BeFalse();
    }

    [Fact]
    public void An_ambiguous_chosen_object_is_not_created_and_the_callers_mapping_settles_it()
    {
        Add(Level("t1", "Level 1"));
        Add(Level("t2", "Level 1"));
        var request = Request(Capture(Level("l", "Level 1")), "l");

        var asked = Compose(request);
        request.Mapping["l"] = "t2";
        var settled = Compose(request);

        Entry(asked, "l").Outcome.Should().Be(ComposeOutcome.NotCreated);
        Entry(asked, "l").Candidates.Should().Equal("t1", "t2");
        Entry(settled, "l").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Reused && e.TargetId == "t2");
    }

    [Fact]
    public void A_callers_mapping_to_nothing_does_not_create_something_else()
    {
        var request = Request(Capture(Level("l", "Level 1")), "l");
        request.Mapping["l"] = "gone";

        var result = Compose(request);

        Entry(result, "l").Reason.Should().Contain("'gone'");
        _target.Nodes.Should().BeEmpty();
    }

    [Fact]
    public void A_source_key_is_never_written_even_when_the_target_has_an_object_with_that_id()
    {
        Add(Level("m", "An unrelated object with the same UniqueId"));

        Run(Capture(Item("a", uses: ["m"]), Material("m", "Steel")), "a");

        _target.Nodes.Values.Single(n => n.Name == "a").Members["Uses"].Items!.Single().Kind.Should().Be(ValueKinds.Denied);
    }

    [Fact]
    public void A_raw_element_id_that_is_needed_to_create_an_object_prevents_it()
    {
        var (key, filter) = Filter("f", "Filter", "unused");
        filter.Members["GetElementFilter"] = ValueNode.FromObject(Db + "ElementParameterFilter",
            new() { ["GetRuleParameter"] = ValueNode.FromObject(Db + "ElementId", new() { ["Value"] = ValueNode.FromInteger(42) }) });

        var result = Compose(Request(Capture((key, filter)), "f"));

        Entry(result, "f").Outcome.Should().Be(ComposeOutcome.NotCreated);
        Entry(result, "f").UnmetReferences.Should().ContainSingle().Which.Should().BeEquivalentTo(new UnmetReference(
            "members['GetElementFilter'].members['GetRuleParameter']", "42", "the capture could not resolve this id", []));
        _target.Nodes.Should().BeEmpty();
    }

    [Theory]
    [InlineData("BuiltInParameter.ALL_MODEL_MARK", false)]
    [InlineData("mapped", true)]
    public void Choosing_a_key_without_a_node_too_changes_nothing_for_what_refers_to_it(string chosen, bool map)
    {
        Add(Level("t", "Target"));
        var request = Request(Capture(Filter("f", "Filter", chosen)), "f", chosen);
        if (map) request.Mapping[chosen] = "t";

        var result = Compose(request);

        Entry(result, "f").Outcome.Should().Be(ComposeOutcome.Created);
        Entry(result, chosen).Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Reused && e.TargetId == (map ? "t" : chosen));
    }

    [Fact]
    public void A_raw_element_id_is_withheld_and_reported_and_a_workset_is_withheld()
    {
        var (key, node) = Item("a");
        node.Members["Owner"] = ValueNode.FromObject(Db + "ElementId", new() { ["Value"] = ValueNode.FromInteger(42) });
        node.Members["WorksetId"] = ValueNode.FromObject(Db + "WorksetId", new() { ["IntegerValue"] = ValueNode.FromInteger(7) });

        var result = Run(Capture((key, node)), "a");

        Entry(result, "a").UnmetReferences.Should().ContainSingle().Which.SourceKey.Should().Be("42");
        Stored(result, "a").Members.Should().NotContainKeys("Owner", "WorksetId");
    }

    // ---- policies ----

    [Fact]
    public void Reuse_leaves_the_object_and_update_writes_to_it()
    {
        Add(Level("t1", "Level 1", elevation: 1));
        Add(Level("t2", "Level 2", elevation: 2));
        var request = Request(Capture(Level("l1", "Level 1", 10), Level("l2", "Level 2", 20)), "l1", "l2");
        request.PolicyOverrides["l2"] = MatchPolicy.Update;

        var result = Compose(request);

        Outcomes(result).Should().Equal(("l1", ComposeOutcome.Reused), ("l2", ComposeOutcome.Updated));
        _target.Nodes["t1"].Members["Elevation"].AsDouble.Should().Be(1);
        _target.Nodes["t2"].Members["Elevation"].AsDouble.Should().Be(20);
        _target.Created.Should().BeEmpty();
    }

    [Fact]
    public void A_copy_gets_a_name_that_neither_document_uses_and_the_new_name_is_not_a_difference()
    {
        Add(Level("t1", "Level 1"));
        _target.Tamper["l1"] = n => n.Parameters[0].Value = ValueNode.FromString(n.Name!);
        var request = Request(Capture(Level("l1", "Level 1"), Level("l2", "Level 1 (2)")), "l1", "l2");
        request.Policy = MatchPolicy.CreateCopy;

        var result = Compose(request);

        Outcomes(result).Should().Equal(("l1", ComposeOutcome.Created), ("l2", ComposeOutcome.Created));
        _target.Nodes.Values.Select(n => n.Name).Should().BeEquivalentTo("Level 1", "Level 1 (2)", "Level 1 (3)");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void An_object_without_a_name_cannot_be_copied_and_the_rest_continue(string? name)
    {
        // Within one document an object is matched by its key, so it needs no name for that.
        var capture = Capture(Level("l", "x"), Level("m", "M"));
        capture.Source = "Target";
        capture.Nodes["l"].Name = name;
        Add(("l", new Node { Class = Db + "Level", Name = name }));
        var request = Request(capture, "l", "m");
        request.Policy = MatchPolicy.CreateCopy;

        var result = Compose(request);

        Outcomes(result).Should().Equal(("l", ComposeOutcome.NotCreated), ("m", ComposeOutcome.Created));
        Entry(result, "l").Reason.Should().Be("a copy needs a name, and it has none");
    }

    [Fact]
    public void The_default_policy_does_not_reach_dependencies()
    {
        Add(Level("t1", "Level 1", elevation: 1));
        var request = Request(Capture(Filter("f", "Filter", "l"), Level("l", "Level 1")), "f");
        request.Policy = MatchPolicy.Update;

        Compose(request);

        _target.Nodes["t1"].Members["Elevation"].AsDouble.Should().Be(1);
    }

    [Fact]
    public void Project_information_is_set_in_place_and_never_created()
    {
        var info = new Node { Class = Db + "ProjectInfo", Category = "OST_ProjectInformation", Name = "Info", Members = { ["Number"] = ValueNode.FromString("42") } };
        var request = Request(Capture(("info", info)), "info");
        request.Policy = MatchPolicy.Update;

        var without = Compose(request);
        Add(("t", new Node { Class = info.Class, Category = info.Category, Name = "Projektinformationen" }));
        var with = Compose(request);
        request.Policy = MatchPolicy.CreateCopy;
        var copy = Compose(request);

        Entry(without, "info").Outcome.Should().Be(ComposeOutcome.NotCreated);
        Entry(with, "info").Outcome.Should().Be(ComposeOutcome.Updated);
        _target.Nodes["t"].Members["Number"].AsString.Should().Be("42");
        Entry(copy, "info").Outcome.Should().Be(ComposeOutcome.NotCreated);
    }

    // ---- line styles ----

    [Fact]
    public void A_line_style_comes_with_its_graphics_styles_even_when_one_is_a_stub()
    {
        var result = Compose(Request(Capture(LineStyle("Dashed")), "Dashed-cut"));

        result.Entries.Should().HaveCount(3).And.OnlyContain(e => e.Outcome == ComposeOutcome.Created);
        _target.Created.Should().Equal($"Category:{Lines}/Dashed");
        _target.Nodes[Entry(result, "Dashed-cut").TargetId!].Members["GraphicsStyleType"].AsString.Should().Be("Cut");
    }

    [Fact]
    public void A_copied_line_style_refers_to_its_own_graphics_styles()
    {
        var first = Compose(Request(Capture(LineStyle("Dashed")), "Dashed-cut"));
        var request = Request(Capture(LineStyle("Dashed")), $"Category:{Lines}/Dashed");
        request.Policy = MatchPolicy.CreateCopy;

        var copy = Compose(request);

        Entry(copy, "Dashed-cut").TargetId.Should().NotBe(Entry(first, "Dashed-cut").TargetId);
        Entry(copy, $"Category:{Lines}/Dashed").TargetId.Should().Be($"Category:{Lines}/Dashed (2)");
        Stored(copy, "Dashed-projection").Name.Should().Be("Dashed (2)", "a graphics style has the name of its category");
    }

    [Fact]
    public void A_graphics_style_the_executor_did_not_report_is_not_created()
    {
        _target.ForgetCompanions = true;

        var styleOnly = Compose(Request(Capture(LineStyle("Dashed")), "Dashed-cut"));
        _target.Nodes.Should().BeEmpty("the category was pulled in only for the graphics style");
        var category = Compose(Request(Capture(LineStyle("Dashed")), $"Category:{Lines}/Dashed"));

        Entry(styleOnly, "Dashed-cut").Reason.Should().Contain("was created without it");
        Entry(category, "Dashed-cut").Reason.Should().Contain("was created without it");
        Entry(category, $"Category:{Lines}/Dashed").Outcome.Should().Be(ComposeOutcome.CreatedWithDifferences);
    }

    [Theory]
    [InlineData("configure", MatchPolicy.Reuse)]
    [InlineData("commit", MatchPolicy.Reuse)]
    [InlineData("configure", MatchPolicy.CreateCopy)]
    public void A_graphics_style_that_cannot_be_configured_still_exists_with_its_category(string where, MatchPolicy policy)
    {
        var category = $"Category:{Lines}/Dashed";
        if (policy == MatchPolicy.CreateCopy) Compose(Request(Capture(LineStyle("Dashed")), category));
        var before = _target.Nodes.Count;
        var runs = _target.Runs;
        (where == "configure" ? _target.FailConfigure : _target.FailCommit).Add("Dashed-projection");
        var request = Request(Capture(LineStyle("Dashed")), category, "Dashed-projection");
        request.Policy = policy;
        request.AllOrNothing = true;

        var result = Compose(request);
        request.Earlier = result.Remap;
        var again = Compose(request);

        _target.Runs.Should().Be(runs + 1);
        _target.Nodes.Should().HaveCount(before + 3);
        var style = Entry(result, "Dashed-projection");
        style.Outcome.Should().Be(ComposeOutcome.CreatedWithDifferences);
        style.Reason.Should().Contain("planted in " + where);
        _target.Nodes[style.TargetId!].Members["GraphicsStyleCategory"].Ref.Should().Be(Entry(result, category).TargetId);
        result.Remap.Entries["Dashed-projection"].Should().Be(style.TargetId);
        Entry(result, category).Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Created && e.UnmetReferences.Count == 0);
        Entry(again, "Dashed-projection").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Reused && e.TargetId == style.TargetId);
    }

    [Fact]
    public void A_copy_that_cannot_be_made_does_not_stand_for_the_original()
    {
        Compose(Request(Capture(LineStyle("Dashed")), "Dashed-projection"));
        var request = Request(Capture(LineStyle("Dashed")), "Dashed-projection");
        request.Policy = MatchPolicy.CreateCopy;

        Entry(Compose(request), "Dashed-projection").Should().Match<ComposeEntry>(
            e => e.Outcome == ComposeOutcome.NotCreated && e.TargetId == null);
    }

    [Fact]
    public void Every_graphics_style_of_a_new_category_is_reported_even_if_the_earlier_table_names_another()
    {
        Add(Level("other", "Other"));
        var request = Request(Capture(LineStyle("Dashed")), "Dashed-cut");
        request.Earlier = new RemapTable();
        request.Earlier.Add("Dashed-projection", "other");

        var result = Compose(request);

        Entry(result, "Dashed-projection").Outcome.Should().Be(ComposeOutcome.Created);
        _target.Nodes.Keys.Should().BeEquivalentTo(result.Entries.Select(e => e.TargetId).Append("other"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_graphics_style_goes_where_its_category_goes_unless_the_caller_maps_it(bool mapped)
    {
        // The style comes before the category, which only another object pulls in.
        Add(Level("other", "Other"));
        var level = Level("l", "L");
        level.Item2.Members["Category"] = ValueNode.FromRef($"Category:{Lines}/Dashed");
        var capture = Capture([level, .. LineStyle("Dashed")]);
        capture.Nodes["Dashed-projection"] = new Node { Class = Db + "GraphicsStyle", Name = "Dashed", Stub = true };
        var request = Request(capture, "Dashed-projection", "l");
        request.Policy = MatchPolicy.Update;
        request.Earlier = new RemapTable();
        request.Earlier.Add("Dashed-projection", "other");
        if (mapped) request.Mapping["Dashed-projection"] = "other";

        var result = Compose(request);

        var style = Entry(result, "Dashed-projection");
        result.Remap.Entries["Dashed-projection"].Should().Be(style.TargetId);
        if (mapped)
        {
            style.TargetId.Should().Be("other");
            return;
        }

        style.Outcome.Should().Be(ComposeOutcome.Created);
        _target.Nodes.Keys.Should().BeEquivalentTo(result.Entries.Select(e => e.TargetId).Append("other"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_graphics_style_without_a_match_does_not_pull_in_its_category(bool chosen)
    {
        var category = $"Category:{Lines}/Dashed";
        Add((category, new Node { Class = Db + "Category", Name = "Dashed" }));
        var level = Level("l", "L");
        level.Item2.Members["Style"] = ValueNode.FromRef("Dashed-projection");
        var capture = Capture([level, .. LineStyle("Dashed")]);
        var request = chosen ? Request(capture, "l", "Dashed-projection") : Request(capture, "l");
        request.PolicyOverrides[category] = MatchPolicy.Update;

        var result = Compose(request);

        Entry(result, "l").Outcome.Should().Be(ComposeOutcome.CreatedWithDifferences);
        Entry(result, category).Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.NotCreated && e.TargetId == category);
        _target.Nodes[category].Members.Should().BeEmpty();
    }

    // ---- types and line patterns ----

    [Fact]
    public void A_line_style_is_configured_with_the_pattern_the_run_created()
    {
        var capture = Capture(LineStyle("Dashed", "p"), LinePattern("p", "Dash"));
        var category = $"Category:{Lines}/Dashed";

        var result = Compose(Request(capture, category));

        Entry(result, "p").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Created && e.Limitations.Count == 0);
        Entry(result, category).Outcome.Should().Be(ComposeOutcome.Created);
        Stored(result, category).Members["GetLinePatternId"].Entries!["Projection"].Ref.Should().Be(Entry(result, "p").TargetId);
    }

    [Fact]
    public void A_copied_line_pattern_gets_the_new_name_also_in_the_pattern_it_holds()
    {
        Add(LinePattern("t", "Dash"));
        var capture = Capture(LinePattern("p", "Dash"));
        var request = Request(capture, "p");
        request.Policy = MatchPolicy.CreateCopy;

        var result = Compose(request);

        Entry(result, "p").Outcome.Should().Be(ComposeOutcome.Created);
        Stored(result, "p").Members["GetLinePattern"].Members!["Name"].AsString.Should().Be("Dash (2)");
        capture.Nodes["p"].Members["GetLinePattern"].Members!["Name"].AsString.Should().Be("Dash", "the capture itself must not change");
    }

    [Fact]
    public void A_type_the_target_has_under_the_same_key_is_reused_and_not_changed()
    {
        var (key, existing) = LevelType("t", "Head");
        existing.Parameters[0].Value = ValueNode.FromInteger(9);
        Add((key, existing));

        var result = Compose(Request(Capture(LevelType("s", "Head")), "s"));

        Entry(result, "s").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Reused && e.TargetId == "t");
        _target.Nodes["t"].Parameters[0].Value!.AsInteger.Should().Be(9);
    }

    [Fact]
    public void The_other_types_a_type_lists_and_its_IFC_id_are_not_pulled_in_written_or_compared()
    {
        var (key, type) = LevelType("t", "Head");
        type.Members["GetSimilarTypes"] = ValueNode.FromList([ValueNode.FromRef("u")], ordered: true);
        type.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "IFC_TYPE_GUID", StorageType = "String", Value = ValueNode.FromString("g") });
        _target.Tamper["t"] = n => n.Parameters.Single(p => p.Key == "IFC_TYPE_GUID").Value = ValueNode.FromString("another");

        var result = Compose(Request(Capture((key, type), LevelType("u", "Other")), "t"));

        result.Entries.Should().ContainSingle().Which.Outcome.Should().Be(ComposeOutcome.Created);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void What_a_duplicate_kept_and_the_source_lacks_is_a_difference(bool duplicated)
    {
        if (duplicated) _target.Duplicated.Add("t");
        _target.Tamper["t"] = n => n.Parameters.Add(Bound("guid", ValueNode.FromString("kept")));

        var entry = Entry(Compose(Request(Capture(LevelType("t", "Head")), "t")), "t");

        entry.Outcome.Should().Be(duplicated ? ComposeOutcome.CreatedWithDifferences : ComposeOutcome.Created);
        if (duplicated) entry.Differences.Should().Equal(new ValueDifference("parameters['shared:guid']", null, "kept"));
    }

    [Fact]
    public void What_the_source_may_only_not_have_recorded_is_not_left_over()
    {
        var (key, type) = LevelType("t", "Head");
        type.Parameters.Add(Bound("denied", ValueNode.Denied("determinism")));
        _target.Duplicated.Add("t");
        _target.Tamper["t"] = n =>
        {
            n.Members["CanBeLocked"] = ValueNode.FromBool(true);
            n.Parameters.Single(p => p.Key == "denied").Value = ValueNode.FromString("x");
            n.Parameters.AddRange([
                new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "NEW_IN_2026", StorageType = "Integer", Value = ValueNode.FromInteger(4) },
                new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "IFC_TYPE_GUID", StorageType = "String", Value = ValueNode.FromString("g") },
                Bound("empty text", ValueNode.FromString("")), Bound("no text", ValueNode.Null()),
                Bound("unset integer", ValueNode.FromInteger(0)), Bound("unset number", ValueNode.FromDouble(0)),
                Bound("unreadable", ValueNode.Error("X"))]);
        };

        Entry(Compose(Request(Capture((key, type)), "t")), "t").Outcome.Should().Be(ComposeOutcome.Created);
    }

    [Fact]
    public void A_kept_zero_is_left_over_when_it_was_set()
    {
        _target.Duplicated.Add("t");
        _target.Tamper["t"] = n => n.Parameters.AddRange([Bound("zero", ValueNode.FromInteger(0), "No"), Bound("one", ValueNode.FromInteger(1))]);

        Entry(Compose(Request(Capture(LevelType("t", "Head")), "t")), "t").Differences.Select(d => (d.Path, d.Actual))
            .Should().Equal(("parameters['shared:zero']", "0"), ("parameters['shared:one']", "1"));
    }

    private static ParameterEntry Bound(string key, ValueNode value, string? display = null) =>
        new() { Kind = ParameterKinds.Shared, Key = key, StorageType = "String", Value = value, Display = display };

    [Theory]
    [InlineData("LevelType", SupportLevel.SupportedWithLimitations, "level type")]
    [InlineData("TextNoteType", SupportLevel.SupportedWithLimitations, "text note type")]
    [InlineData("LinePatternElement", SupportLevel.Supported, "line pattern")]
    [InlineData("FamilySymbol", SupportLevel.Unsupported, "family type")]
    [InlineData("WallType", SupportLevel.Unsupported, "undeclared")]
    public void Only_the_type_classes_that_can_be_restored_are_supported(string className, SupportLevel level, string kind)
    {
        ComposeSupport.Of(new Node { Class = Db + className }).Should().Match<SupportRow>(r => r.Level == level && r.Kind == kind);
    }

    // ---- failures ----

    [Fact]
    public void An_object_refused_because_of_one_that_is_undone_later_is_tried_again()
    {
        _target.RefuseDuplicateNames = true;
        _target.FailConfigure.Add("a");
        _target.FailCreate.Add("c");

        var result = Compose(Request(Capture(Level("a", "Level 1"), Level("b", "Level 1"), Level("c", "Level 3")), "a", "b", "c"));

        Outcomes(result).Should().Equal(
            ("a", ComposeOutcome.NotCreated), ("b", ComposeOutcome.Created), ("c", ComposeOutcome.NotCreated));
        Entry(result, "c").Reason.Should().Contain("planted in create");
        _target.Runs.Should().Be(2);
    }

    [Fact]
    public void A_scope_that_cannot_be_opened_undoes_the_run_and_the_exception_leaves_compose()
    {
        _target.FailBeginObject = true;

        var act = () => Run(Capture(Item("a")), "a");

        act.Should().Throw<InvalidOperationException>().WithMessage("planted in begin");
        _target.FailBeginObject = false;
        Run(Capture(Item("a")), "a").Entries.Should().ContainSingle();
    }

    [Theory]
    [InlineData("create")]
    [InlineData("configure")]
    [InlineData("commit")]
    public void A_failure_undoes_the_object_and_what_needs_it_and_the_rest_continue(string where)
    {
        (where switch { "create" => _target.FailCreate, "configure" => _target.FailConfigure, _ => _target.FailCommit }).Add("bad");
        var capture = Capture(Item("bad"), Item("child", needs: ["bad"]), Item("grandchild", needs: ["child"]),
            Item("user", uses: ["bad", "good"]), Item("good"));

        var result = Run(capture, "bad", "grandchild", "user", "good");

        Outcomes(result).Should().Equal(
            ("bad", ComposeOutcome.NotCreated),
            ("child", ComposeOutcome.NotCreated),
            ("good", ComposeOutcome.Created),
            ("grandchild", ComposeOutcome.NotCreated),
            ("user", ComposeOutcome.CreatedWithDifferences));
        Entry(result, "bad").Reason.Should().Contain("planted in " + where);
        Entry(result, "user").UnmetReferences.Should().ContainSingle().Which.SourceKey.Should().Be("bad");
        _target.Nodes.Values.Select(n => n.Name).Should().BeEquivalentTo("good", "user");
        result.Remap.Entries.Keys.Should().BeEquivalentTo("good", "user");
        result.RolledBack.Should().BeFalse();
        _target.Runs.Should().Be(where == "configure" ? 2 : 1);
    }

    [Fact]
    public void Failures_found_while_configuring_share_one_extra_pass()
    {
        _target.FailConfigure.UnionWith(["b", "d"]);

        var result = Run(Capture(Item("a"), Item("b"), Item("c"), Item("d")), "a", "b", "c", "d");

        _target.Runs.Should().Be(2);
        _target.Nodes.Values.Select(n => n.Name).Should().BeEquivalentTo("a", "c");
        result.Entries.Should().HaveCount(4);
    }

    [Fact]
    public void A_failed_update_leaves_the_object_as_it_was_and_still_usable()
    {
        Add(Level("t", "Level 1", elevation: 1));
        _target.FailConfigure.Add("l");
        var request = Request(Capture(Filter("f", "Filter", "l"), Level("l", "Level 1")), "f", "l");
        request.Policy = MatchPolicy.Update;

        var result = Compose(request);

        Outcomes(result).Should().Equal(("f", ComposeOutcome.Created), ("l", ComposeOutcome.NotCreated));
        Entry(result, "l").TargetId.Should().Be("t");
        _target.Nodes["t"].Members["Elevation"].AsDouble.Should().Be(1);
        _target.Runs.Should().Be(1);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("configure")]
    [InlineData("plan")]
    [InlineData("run")]
    public void All_or_nothing_undoes_everything(string where)
    {
        Add(Level("t", "Level 1", elevation: 1));
        if (where == "create") _target.FailCreate.Add("b");
        if (where == "configure") _target.FailConfigure.Add("b");
        _target.FailRunCommit = where == "run";
        var request = Request(Capture(Level("a", "A"), Level("b", "B"), Level("l", "Level 1")), where == "plan" ? ["a", "b", "l", "x"] : ["a", "b", "l"]);
        request.AllOrNothing = true;
        request.PolicyOverrides["l"] = MatchPolicy.Update;

        var result = Compose(request);

        result.RolledBack.Should().BeTrue();
        result.Entries.Select(e => e.SourceKey).Should().Equal(request.Keys);
        result.Entries.Should().OnlyContain(e => e.Outcome == ComposeOutcome.NotCreated && e.Reason != null);
        result.Remap.Entries.Should().Equal(new Dictionary<string, string> { ["l"] = "t" });
        _target.Nodes.Should().ContainSingle();
        _target.Nodes["t"].Members["Elevation"].AsDouble.Should().Be(1);
    }

    [Fact]
    public void All_or_nothing_keeps_a_run_without_failures()
    {
        var request = Request(Capture(Level("a", "A")), "a");
        request.AllOrNothing = true;

        Outcomes(Compose(request)).Should().Equal(("a", ComposeOutcome.Created));
    }

    // ---- dependencies of what failed ----

    [Theory]
    [InlineData("cycle", 0)]
    [InlineData("missing", 0)]
    [InlineData("create", 1)]
    [InlineData("configure", 1)]
    public void Nothing_pulled_in_for_a_failed_object_is_left_behind(string where, int runs)
    {
        if (where == "create") _target.FailCreate.Add("m");
        if (where == "configure") _target.FailConfigure.Add("m");
        string[] needs = where switch { "cycle" => ["d", "m"], "missing" => ["d", "steel"], _ => ["d"] };
        var capture = Capture(Item("m", needs: needs, uses: ["u"]), Item("d", uses: ["d2"]), Item("d2"), Item("u"), Material("steel", "Steel"));

        var result = Run(capture, "m");

        _target.Nodes.Should().BeEmpty();
        _target.Runs.Should().Be(runs);
        result.Remap.Entries.Should().BeEmpty();
        Outcomes(result).Should().Equal(new[] { "d", "d2", "m", "u" }.Select(k => (k, ComposeOutcome.NotCreated)));
        foreach (var key in new[] { "d", "d2", "u" })
            Entry(result, key).Reason.Should().Be("nothing that was created or updated refers to it");
    }

    [Theory]
    [InlineData("create")]
    [InlineData("configure")]
    public void A_dependency_shared_with_a_successful_object_is_kept(string where)
    {
        (where == "create" ? _target.FailCreate : _target.FailConfigure).Add("bad");
        var capture = Capture(Item("bad", needs: ["only"], uses: ["shared"]), Item("good", uses: ["shared"]), Item("only"), Item("shared"));

        var result = Run(capture, "bad", "good");

        Outcomes(result).Should().Equal(
            ("bad", ComposeOutcome.NotCreated),
            ("good", ComposeOutcome.Created),
            ("only", ComposeOutcome.NotCreated),
            ("shared", ComposeOutcome.Created));
        _target.Nodes.Values.Select(n => n.Name).Should().BeEquivalentTo("good", "shared");
        _target.Runs.Should().Be(2);
    }

    [Fact]
    public void What_only_a_failed_dependency_refers_to_is_not_left_behind()
    {
        _target.FailConfigure.Add("b");

        var result = Run(Capture(Item("a", uses: ["b"]), Item("b", uses: ["c"]), Item("c")), "a");

        Outcomes(result).Should().Equal(
            ("a", ComposeOutcome.CreatedWithDifferences), ("b", ComposeOutcome.NotCreated), ("c", ComposeOutcome.NotCreated));
        _target.Nodes.Values.Select(n => n.Name).Should().Equal("a");
    }

    [Fact]
    public void A_chosen_object_stays_when_the_one_that_refers_to_it_fails()
    {
        _target.FailConfigure.Add("a");

        Outcomes(Run(Capture(Item("a", uses: ["b"]), Item("b")), "a", "b")).Should().Equal(
            ("a", ComposeOutcome.NotCreated), ("b", ComposeOutcome.Created));
    }

    [Fact]
    public void Nothing_pulled_in_for_a_failed_update_is_left_behind()
    {
        Add(Level("t", "Level 1"));
        _target.FailConfigure.Add("l");
        var (key, level) = Level("l", "Level 1");
        level.Members["Uses"] = ValueNode.FromRef("f");
        var request = Request(Capture((key, level), Filter("f", "Filter", "BuiltInParameter.ALL_MODEL_MARK")), "l");
        request.Policy = MatchPolicy.Update;

        var result = Compose(request);

        Entry(result, "f").Outcome.Should().Be(ComposeOutcome.NotCreated);
        _target.Nodes.Keys.Should().Equal("t");
    }

    [Fact]
    public void A_line_style_reached_only_through_a_reused_graphics_style_is_still_updated()
    {
        var capture = Capture(LineStyle("Dashed"));
        var request = Request(capture, "Dashed-projection");
        request.Earlier = Compose(Request(capture, "Dashed-projection")).Remap;
        request.PolicyOverrides[$"Category:{Lines}/Dashed"] = MatchPolicy.Update;
        request.AllOrNothing = true;

        Outcomes(Compose(request)).Should().Equal(
            ($"Category:{Lines}/Dashed", ComposeOutcome.Updated), ("Dashed-projection", ComposeOutcome.Reused));
    }

    [Fact]
    public void All_or_nothing_names_the_object_that_failed_and_not_its_dependency()
    {
        var request = Request(Capture(Item("z", needs: ["a", "steel"]), Item("a"), Material("steel", "Steel")), "z");
        request.AllOrNothing = true;

        var result = Checked(Composer.Compose(request, _target, Rows), request.Keys);

        Entry(result, "a").Reason.Should().Be("everything was undone, because 'z' failed");
    }

    [Fact]
    public void A_chain_of_100000_dependencies_of_a_failed_object_is_not_left_behind()
    {
        const int count = 100_000;
        _target.FailConfigure.Add("n0");
        var capture = Capture(Enumerable.Range(0, count).Select(i => Item($"n{i}", uses: i + 1 < count ? [$"n{i + 1}"] : [])).ToArray());

        var result = Run(capture, "n0");

        result.Entries.Should().HaveCount(count).And.OnlyContain(e => e.Outcome == ComposeOutcome.NotCreated);
        _target.Nodes.Should().BeEmpty();
    }

    // ---- read-back ----

    [Theory]
    [InlineData(null, "A", true)]
    [InlineData("A", null, true)]
    [InlineData("A", "A", true)]
    [InlineData("A", "B", false)]
    public void An_enum_without_a_type_name_is_not_a_difference_but_another_type_is(string? written, string? read, bool same)
    {
        static ValueNode Enum(string? type, string member = "Fine") => new() { Kind = ValueKinds.Enum, TypeName = type, AsString = member };
        static ValueNode Pair(string? type, long number) => ValueNode.FromObject("Test.Pair", new()
        {
            ["Level"] = Enum(type),
            ["Number"] = ValueNode.FromInteger(number),
            ["Levels"] = ValueNode.FromList([Enum(type), Enum(type, "Coarse")], ordered: false)
        });
        static Node Node(params ValueNode[] values) =>
            new() { Members = values.Select((v, i) => (v, i)).ToDictionary(v => $"m{v.i}", v => v.v) };
        var expected = Node(
            Enum(written),
            ValueNode.FromList([Enum(written), Enum(written, "Coarse")], ordered: false),
            ValueNode.FromList([Pair(written, 1), Pair(written, 2)], ordered: false));
        var actual = Node(
            Enum(read),
            ValueNode.FromList([Enum(read, "Coarse"), Enum(read)], ordered: false),
            ValueNode.FromList([Pair(read, 2), Pair(read, 1)], ordered: false));

        var differences = ReadBackComparison.Compare(expected, actual, null);

        if (same)
        {
            differences.Should().BeEmpty();
            return;
        }

        differences.Select(d => d.Path).Distinct().Should().Equal("members['m0']", "members['m1'].items", "members['m2'].items");
        differences[0].Should().Be(new ValueDifference("members['m0']", "A.Fine", "B.Fine"));
        differences.Should().HaveCount(9, "each of the two items of both lists is missing, and each has another in its place");
    }

    [Fact]
    public void An_enum_without_a_type_name_still_differs_by_its_member_and_by_how_many_there_are()
    {
        static Node Node(params (string? Type, string Member)[] items) => new()
        {
            Members = { ["List"] = ValueNode.FromList(items.Select(i => new ValueNode { Kind = ValueKinds.Enum, TypeName = i.Type, AsString = i.Member }).ToList(), ordered: false) }
        };

        ReadBackComparison.Compare(Node((null, "Fine"), (null, "Fine")), Node(("A", "Fine"), ("A", "Coarse")), null).Should().Equal(
            new ValueDifference("members['List'].items", "Fine", null),
            new ValueDifference("members['List'].items", null, "A.Coarse"));
        ReadBackComparison.Compare(Node((null, "Fine"), ("A", "Fine")), Node(("A", "Fine"), ("B", "Fine")), null).Should().BeEmpty();
    }


    [Fact]
    public void A_changed_value_is_reported_with_its_path()
    {
        _target.Tamper["a"] = n => n.Members["Size"] = ValueNode.FromInteger(5);

        var result = Run(Capture(Item("a", size: 3)), "a");

        Entry(result, "a").Outcome.Should().Be(ComposeOutcome.CreatedWithDifferences);
        Entry(result, "a").Differences.Should().Equal(new ValueDifference("members['Size']", "3", "5"));
    }

    [Fact]
    public void References_are_compared_as_target_ids()
    {
        _target.Tamper["a"] = n => n.Members["Uses"].Items![0] = ValueNode.FromRef("another");

        var result = Run(Capture(Item("a", uses: ["b"]), Item("b")), "a");

        Entry(result, "a").Differences.Should().Equal(
            new ValueDifference("members['Uses'].items[0]", Entry(result, "b").TargetId, "another"));
    }

    [Fact]
    public void Every_kind_of_collection_is_compared_and_extra_members_are_not()
    {
        static ValueNode List(bool ordered, params long[] values) => ValueNode.FromList(values.Select(ValueNode.FromInteger).ToList(), ordered);
        static ValueNode Map(params string[] keys) => ValueNode.FromMap(keys.ToDictionary(k => k, _ => ValueNode.FromBool(true)));
        var expected = new Node
        {
            Members =
            {
                ["Failed"] = ValueNode.Error("System.Exception"),
                ["Gone"] = ValueNode.FromDouble(0.5),
                ["Map"] = Map("a", "b"),
                ["Ordered"] = List(true, 1, 2),
                ["Same"] = List(false, 1, 2),
                ["Unordered"] = List(false, 1, 2)
            }
        };
        var actual = new Node
        {
            Members =
            {
                ["Extra"] = ValueNode.FromBool(true),
                ["Failed"] = ValueNode.FromBool(true),
                ["Map"] = Map("b", "c"),
                ["Ordered"] = List(true, 2, 1, 3),
                ["Same"] = List(false, 2, 1),
                ["Unordered"] = List(false, 2, 3)
            }
        };

        ReadBackComparison.Compare(expected, actual, null).Should().Equal(
            new ValueDifference("members['Gone']", "0.5", null),
            new ValueDifference("members['Map'].entries['a']", "true", null),
            new ValueDifference("members['Map'].entries['c']", null, "true"),
            new ValueDifference("members['Ordered'].items[0]", "1", "2"),
            new ValueDifference("members['Ordered'].items[1]", "2", "1"),
            new ValueDifference("members['Ordered'].items[2]", null, "3"),
            new ValueDifference("members['Unordered'].items", "1", null),
            new ValueDifference("members['Unordered'].items", null, "3"));
    }

    [Fact]
    public void Items_of_an_unordered_list_match_under_the_rules_of_an_ordered_one()
    {
        static ValueNode Pair(ValueNode? a, ValueNode? b)
        {
            var members = new Dictionary<string, ValueNode>();
            if (a is not null) members["a"] = a;
            if (b is not null) members["b"] = b;
            return ValueNode.FromObject("Test.Pair", members);
        }

        static ValueNode Int(int value) => ValueNode.FromInteger(value);
        static List<ValueDifference> Differences(ValueNode[] expected, ValueNode[] actual, bool ordered) => ReadBackComparison.Compare(
            new Node { Name = "L (2)", Members = { ["m"] = ValueNode.FromList([.. expected], ordered) } },
            new Node { Name = "L (2)", Members = { ["m"] = ValueNode.FromList([.. actual], ordered) } }, "L");

        var workset = ValueNode.Denied("workset");
        ValueNode[] written = [Pair(Int(1), workset), Pair(Int(2), ValueNode.Error("X")), Pair(Int(3), null), Pair(Int(4), ValueNode.FromString("L")), ValueNode.FromString("L")];
        ValueNode[] read = [Pair(Int(1), Int(7)), Pair(Int(2), Int(8)), Pair(Int(3), Int(9)), Pair(Int(4), ValueNode.FromString("L (2)")), ValueNode.FromString("L (2)")];

        Differences(written, read, ordered: true).Should().BeEmpty();
        Differences(written, read.Reverse().ToArray(), ordered: false).Should().BeEmpty();
        Differences([Pair(Int(1), workset)], [Pair(Int(2), Int(7))], ordered: false).Should().HaveCount(2);

        // Equal items are paired first, also when an earlier item would fit.
        Differences([Pair(workset, workset), Pair(Int(1), Int(5))], [Pair(Int(1), Int(5)), Pair(Int(2), Int(5))], ordered: false).Should().BeEmpty();
    }

    [Theory]
    [InlineData("none fits", 4_000)]
    [InlineData("all alike, half missing", 1_000)]
    [InlineData("reversed", 0)]
    public void An_unordered_list_whose_items_are_matched_by_rule_is_compared_in_reasonable_time(string items, int differences)
    {
        const int count = 2_000;
        static Node Node(IEnumerable<int> numbers, ValueNode workset) => new()
        {
            Members = { ["m"] = ValueNode.FromList(numbers.Select(i =>
                ValueNode.FromObject("Test.Pair", new() { ["a"] = ValueNode.FromInteger(i), ["w"] = workset })).ToList(), ordered: false) }
        };
        var all = Enumerable.Range(0, count).ToList();
        var written = items == "all alike, half missing" ? Enumerable.Repeat(1, count) : all;
        var read = items switch
        {
            "none fits" => all.Select(i => i + count),
            "reversed" => all.AsEnumerable().Reverse(),
            _ => Enumerable.Repeat(1, count / 2)
        };
        var watch = Stopwatch.StartNew();

        var found = ReadBackComparison.Compare(Node(written, ValueNode.Denied("workset")), Node(read, ValueNode.FromInteger(7)), null);

        found.Should().HaveCount(differences);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(5));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 40_000)]
    public void A_long_unordered_list_is_compared_quickly(bool changed, int differences)
    {
        const int count = 20_000;
        static Node Node(int first, int extra) => new()
        {
            Members = { ["m"] = ValueNode.FromList(Enumerable.Range(first, count).Select(i => extra == 0
                ? ValueNode.FromInteger(i)
                : ValueNode.FromObject("Test.Pair", new() { ["a"] = ValueNode.FromInteger(i), ["w"] = extra == 1 ? ValueNode.Denied("workset") : ValueNode.FromInteger(7) })).ToList(), ordered: false) }
        };
        var watch = Stopwatch.StartNew();

        var found = changed ? ReadBackComparison.Compare(Node(0, 0), Node(count, 0), null) : ReadBackComparison.Compare(Node(0, 1), Node(0, 2), null);

        found.Should().HaveCount(differences);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
    }

    // ---- runs after the first ----

    [Fact]
    public void A_rerun_with_the_earlier_table_creates_nothing_new()
    {
        // A view has no key that another document shares, so only the table can find it again.
        var capture = Capture(View("plan", "View3D", "ThreeD", template: false), Level("l", "Level 1"));
        var first = Compose(Request(capture, "plan", "l"));
        var count = _target.Nodes.Count;
        var request = Request(capture, "plan", "l");
        request.Earlier = first.Remap;

        var second = Compose(request);

        Outcomes(second).Should().Equal(("l", ComposeOutcome.Reused), ("plan", ComposeOutcome.Reused));
        _target.Nodes.Should().HaveCount(count);
        second.Remap.Entries.Should().Equal(first.Remap.Entries);
    }

    [Fact]
    public void The_new_table_keeps_earlier_entries_that_still_exist()
    {
        Add(Level("t", "Elsewhere"));
        var request = Request(Capture(Level("l", "Level 1")), "l");
        request.Earlier = new RemapTable();
        request.Earlier.Add("other", "t");
        request.Earlier.Add("deleted", "gone");

        var result = Compose(request);

        result.Remap.Entries.Keys.Should().BeEquivalentTo("l", "other");
    }

    /// <summary>In the next redacted file the same key can be another drawing.</summary>
    [Fact]
    public void The_new_table_drops_an_earlier_entry_whose_key_lost_a_name()
    {
        Add(Level("t", "Elsewhere"));
        var source = Capture(Level("l", "Level 1"));
        source.Warnings.Add("redacted: path");
        var request = Request(source, "l");
        request.Earlier = new RemapTable();
        request.Earlier.Add("Category:/redacted", "t");
        request.Earlier.Add("other", "t");

        Compose(request).Remap.Entries.Keys.Should().BeEquivalentTo("l", "other");
    }

    // ---- support levels ----

    [Fact]
    public void Limitations_are_reported_for_what_is_created()
    {
        var limited = new Node { Class = "Test.Limited", Name = "x" };

        var result = Run(Capture(("x", limited)), "x");

        Entry(result, "x").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Created && e.Limitations.Single() == "no colour");
    }

    [Fact]
    public void An_unsupported_object_is_recorded_in_a_run_and_thrown_when_asked_for_alone()
    {
        var capture = Capture(Material("m", "Steel"), Level("l", "Level 1"));

        var result = Compose(Request(capture, "m", "l"));
        var act = () => Composer.ComposeOne(Request(capture, "m"), _target);

        Outcomes(result).Should().Equal(("l", ComposeOutcome.Created), ("m", ComposeOutcome.NotCreated));
        var thrown = act.Should().Throw<ComposeNotSupportedException>().Which;
        thrown.ClassName.Should().Be(Db + "Material");
        thrown.SourceKey.Should().Be("m");
        thrown.Reason.Should().Be(Entry(result, "m").Reason).And.Contain("No support has been declared");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_unsupported_object_asked_for_alone_is_thrown_also_when_it_is_a_stub_or_ambiguous(bool stub)
    {
        if (!stub)
        {
            Add(("t1", new Node { Class = Db + "Phase", Name = "P" }));
            Add(("t2", new Node { Class = Db + "Phase", Name = "P" }));
        }

        var capture = Capture(("p", new Node { Class = Db + "Phase", Name = "P", Stub = stub ? true : null }));

        var act = () => Composer.ComposeOne(Request(capture, "p"), _target);

        act.Should().Throw<ComposeNotSupportedException>().Which.Reason.Should().Be("The Revit API has no method that creates a phase.");
    }

    [Fact]
    public void A_stub_whose_class_is_supported_for_some_kinds_is_reported_as_a_stub()
    {
        var capture = Capture(("v", new Node { Class = Db + "ViewPlan", Name = "V", Stub = true }));

        Composer.ComposeOne(Request(capture, "v"), _target).Entries.Single().Reason.Should().Contain("only a stub");
    }

    [Fact]
    public void One_object_is_composed_with_its_dependencies()
    {
        var capture = Capture(Filter("f", "Filter", "l"), Level("l", "Level 1"));

        Composer.ComposeOne(Request(capture, "f"), _target).Entries.Should().OnlyContain(e => e.Outcome == ComposeOutcome.Created);
        var two = () => Composer.ComposeOne(Request(capture, "f", "l"), _target);

        two.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Every_row_is_supported_or_says_what_is_missing()
    {
        foreach (var row in ComposeSupport.Rows)
        {
            (row.Reason is not null).Should().Be(row.Level == SupportLevel.Unsupported, row.Kind);
            row.Limitations.Any().Should().Be(row.Level == SupportLevel.SupportedWithLimitations, row.Kind);
        }
    }

    [Theory]
    [InlineData("ViewPlan", "FloorPlan", true, "view template")]
    [InlineData("ViewPlan", "FloorPlan", false, "plan view")]
    [InlineData("ViewSection", "Section", false, "section view")]
    [InlineData("ViewSection", "Elevation", false, "undeclared")]
    [InlineData("View3D", "ThreeD", false, "3D view")]
    [InlineData("ViewDrafting", "DraftingView", false, "drafting view")]
    [InlineData("ViewSheet", "DrawingSheet", false, "sheet")]
    [InlineData("ViewSchedule", "Schedule", false, "schedule")]
    [InlineData("View", "Legend", false, "legend view")]
    [InlineData("View", "Legend", true, "view template")]
    public void A_view_is_told_from_a_template_by_a_recorded_member(string className, string viewType, bool template, string kind)
    {
        ComposeSupport.Of(View("v", className, viewType, template).Item2).Kind.Should().Be(kind);
    }

    [Fact]
    public void Other_kinds_are_found_by_what_a_capture_records()
    {
        ComposeSupport.Of(LineStyle("Dashed")[0].Item2).Kind.Should().Be("line style");
        ComposeSupport.Of(new Node { Class = Db + "Category", Members = { ["Parent"] = ValueNode.FromRef("BuiltInCategory.OST_Walls") } })
            .Level.Should().Be(SupportLevel.Unsupported);
        ComposeSupport.Of(new Node { Class = Db + "Element", Category = "OST_VolumeOfInterest" }).Kind.Should().Be("scope box");
        ComposeSupport.Of(new Node { Class = Db + "Category", Category = "OST_VolumeOfInterest" }).Kind.Should().Be("undeclared");
        ComposeSupport.Of(new Node { Class = Db + "Phase" }).Kind.Should().Be("phase");
        ComposeSupport.Of(new Node { Class = Db + "ViewPlan", Stub = true }).Kind.Should().Be("undeclared");
    }

    [Fact]
    public void A_view_template_is_created_after_its_filter_is()
    {
        var capture = Capture(View("template", "ViewPlan", "FloorPlan", true, "f"), Filter("f", "Filter", "l"), Level("l", "Level 1"));

        var result = Compose(Request(capture, "template"));

        _target.Created.Should().Equal("l", "f", "template");
        Entry(result, "template").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Created && e.Limitations.Count > 0);
        Stored(result, "template").Members["GetFilters"].Items!.Single().Ref.Should().Be(Entry(result, "f").TargetId);
    }

    // ---- what is not comparable, and warnings ----

    [Fact]
    public void What_has_no_meaning_in_another_document_is_neither_written_nor_compared_nor_pulled_in()
    {
        var (key, level) = Level("l", "Level 1");
        level.Members["FindAssociatedPlanViewId"] = ValueNode.FromRef("plan");
        level.Members["GetValidTypes"] = ValueNode.FromList([ValueNode.FromRef("type")], ordered: true);
        level.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "IFC_GUID", StorageType = "String", Value = ValueNode.FromString("g") });
        level.Geometry = new NodeGeometry();
        var capture = Capture((key, level), View("plan", "ViewPlan", "FloorPlan", template: false));
        _target.Tamper["l"] = n => n.Parameters.Single(p => p.Key == "IFC_GUID").Value = ValueNode.FromString("another");

        var result = Compose(Request(capture, "l"));

        result.Entries.Should().ContainSingle().Which.Outcome.Should().Be(ComposeOutcome.Created);
        level.Members["FindAssociatedPlanViewId"].Ref.Should().Be("plan", "the capture itself must not change");
    }

    [Fact]
    public void A_level_at_another_height_in_the_model_is_still_a_difference()
    {
        var (key, level) = Level("l", "Level 1");
        level.Members["ProjectElevation"] = ValueNode.FromDouble(3);
        _target.Tamper["l"] = n => n.Members["ProjectElevation"] = ValueNode.FromDouble(10);

        var result = Compose(Request(Capture((key, level)), "l"));

        Entry(result, "l").Differences.Should().ContainSingle().Which.Path.Should().Be("members['ProjectElevation']");
    }

    [Fact]
    public void How_a_level_looks_in_each_view_is_a_limitation_and_not_thousands_of_differences()
    {
        var (key, level) = Level("l", "Level 1");
        level.Members["IsBubbleVisibleInView"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["plan"] = ValueNode.FromBool(true) });
        level.Parameters.Add(new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "DESIGN_OPTION_PARAM", StorageType = "String", Value = ValueNode.FromString("Main Model") });

        var entry = Entry(Compose(Request(Capture((key, level)), "l")), "l");

        entry.Outcome.Should().Be(ComposeOutcome.Created);
        entry.Limitations.Should().ContainSingle().Which.Should().Contain("in each view");
    }

    [Fact]
    public void A_parameter_the_target_does_not_bind_is_a_difference_only_when_it_was_filled_in()
    {
        var (key, level) = Level("l", "Level 1");
        level.Parameters.AddRange([Bound("no text", ValueNode.Null()), Bound("unset", ValueNode.FromDouble(0)), Bound("filled", ValueNode.FromString("x"))]);
        _target.Tamper["l"] = n => n.Parameters.RemoveAll(p => p.Kind == ParameterKinds.Shared);

        Entry(Compose(Request(Capture((key, level)), "l")), "l").Differences.Select(d => d.Path).Should().Equal("parameters['shared:filled']");
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void A_line_pattern_without_segments_is_refused_before_Revit_does(int segments, bool supported)
    {
        var (key, pattern) = LinePattern("p", "IMPORT-BATTING");
        pattern.Members["GetLinePattern"].Members!["GetSegments"] =
            ValueNode.FromList(Enumerable.Range(0, segments).Select(i => ValueNode.FromInteger(i)).ToList(), ordered: true);

        new ComposeCatalog(Capture((key, pattern))).Count.Should().Be(supported ? 1 : 0);
        var entry = Entry(Compose(Request(Capture((key, pattern)), "p")), "p");
        entry.Outcome.Should().Be(supported ? ComposeOutcome.Created : ComposeOutcome.NotCreated);
        if (!supported) entry.Reason.Should().Contain("has no segments");
    }

    [Fact]
    public void Everything_not_comparable_has_a_reason()
    {
        ComposeSupport.Rows.SelectMany(r => r.NotComparable).Concat(ComposeSupport.NeverComparable)
            .Should().OnlyContain(n => n.Value.EndsWith("."));
    }

    [Fact]
    public void A_warning_is_reported_once_and_does_not_change_the_outcome()
    {
        _target.Warn["l"] = ["two levels at one height"];

        // Committed twice: once created, once configured.
        var result = Compose(Request(Capture(Level("l", "Level 1"), Level("m", "Level 2")), "l", "m"));

        Entry(result, "l").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.Created && e.Warnings.Single() == "two levels at one height");
        Entry(result, "m").Warnings.Should().BeEmpty();
    }

    [Fact]
    public void A_failure_that_could_not_be_undone_is_not_reported_as_a_result()
    {
        _target.FailCommit.Add("l");
        _target.FailUndo = true;

        var act = () => Compose(Request(Capture(Level("l", "Level 1")), "l"));

        act.Should().Throw<ComposeUndoException>();
    }

    [Fact]
    public void An_undone_object_has_no_warnings()
    {
        _target.Warn["l"] = ["careful"];
        _target.FailConfigure.Add("l");

        var result = Compose(Request(Capture(Level("l", "Level 1")), "l"));

        Entry(result, "l").Should().Match<ComposeEntry>(e => e.Outcome == ComposeOutcome.NotCreated && e.Warnings.Count == 0);
    }

    // ---- helpers ----

    private static ComposeRequest Request(DocumentCapture capture, params string[] keys) => new(capture, keys) { CreateDependencies = true };

    /// <summary>Runs with the test rows.</summary>
    private ComposeResult Run(DocumentCapture capture, params string[] keys) =>
        Checked(Composer.Compose(Request(capture, keys), _target, Rows), keys);

    /// <summary>Runs with the real support table.</summary>
    private ComposeResult Compose(ComposeRequest request) => Checked(Composer.Compose(request, _target), request.Keys);

    /// <summary>Every requested key is accounted for, and nothing twice.</summary>
    private static ComposeResult Checked(ComposeResult result, IEnumerable<string> keys)
    {
        result.Entries.Where(e => e.Chosen).Select(e => e.SourceKey).Should().BeEquivalentTo(keys);
        result.Entries.Select(e => e.SourceKey).Should().OnlyHaveUniqueItems();
        return result;
    }

    private static ComposeEntry Entry(ComposeResult result, string key) => result.Entries.Single(e => e.SourceKey == key);

    private static IEnumerable<(string, ComposeOutcome)> Outcomes(ComposeResult result) => result.Entries.Select(e => (e.SourceKey, e.Outcome));

    private Node Stored(ComposeResult result, string key) => _target.Nodes[Entry(result, key).TargetId!];

    private void Add((string Key, Node Node) item) => _target.Nodes[item.Key] = item.Node;

    [Fact]
    public void Another_version_of_an_id_is_not_a_difference_and_two_versions_stay_two()
    {
        static ValueNode Id(string id) => ValueNode.FromTypeId(id);
        static ValueNode Map(params string[] keys) => ValueNode.FromMap(keys.ToDictionary(k => k, _ => ValueNode.FromBool(true)));
        static List<ValueDifference> Differences(ValueNode expected, ValueNode actual) => ReadBackComparison.Compare(
            new Node { Members = { ["M"] = expected } }, new Node { Members = { ["M"] = actual } }, null);
        static ValueNode Set(params string[] ids) => ValueNode.FromList(ids.Select(Id).ToList(), ordered: false);

        Differences(Id("a:feet-1.0.0"), Id("a:feet-1.0.1")).Should().BeEmpty();
        Differences(Id("a:feet-1.0.0"), Id("a:inch-1.0.0")).Should().Equal(new ValueDifference("members['M']", "a:feet-1.0.0", "a:inch-1.0.0"));
        Differences(Map("a:x-1.0.0", "a:y"), Map("a:x", "a:y-2.0.0")).Should().BeEmpty();
        Differences(Map("a:x-1.0.0", "a:x-2.0.0"), Map("a:x-3.0.0")).Should().HaveCount(3);
        Differences(Set("a:x-1.0.0", "a:y-1.0.0"), Set("a:y-2.0.0", "a:x-2.0.0")).Should().BeEmpty();
        Differences(Set("a:x-1.0.0", "a:x-2.0.0"), Set("a:x-2.0.0")).Should().Equal(new ValueDifference("members['M'].items", "a:x-1.0.0", null));
    }

    [Fact]
    public void Display_text_does_not_count_when_an_object_is_read_back()
    {
        static Node Node(string? display) => new()
        {
            Parameters = { new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "K", StorageType = "Double", Value = ValueNode.FromDouble(1), Display = display } }
        };

        ReadBackComparison.Compare(Node("1 ft"), Node("305 mm"), null).Should().BeEmpty();
    }

    /// <summary>An older capture has none, and the document read back does. Parameters are matched by kind, key and storage type.</summary>
    [Fact]
    public void A_spec_is_carried_and_does_not_count_when_an_object_is_read_back()
    {
        static Node Node(string? spec) => new()
        {
            Parameters = { new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "K", StorageType = "Double", Spec = spec, Value = ValueNode.FromDouble(1) } }
        };

        ReadBackComparison.Compare(Node(null), Node("a:length-1.0.0"), null).Should().BeEmpty();
        sRvt.Compose.Revit.PendingValues.Parameters(Node(null), null, Node("a:length-1.0.0")).Should().BeEmpty();
        NodeRefs.Portable(Node("a:length-1.0.0"), new Identity.RemapTable(), _ => true, (_, _) => { }).Parameters.Single().Spec.Should().Be("a:length-1.0.0");
        new SupportRow("k", null, SupportLevel.Supported).Comparable(Node("a:length-1.0.0")).Parameters.Single().Spec.Should().Be("a:length-1.0.0");
    }
}
