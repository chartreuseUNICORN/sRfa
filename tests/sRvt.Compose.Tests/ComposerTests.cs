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
    }

    [Fact]
    public void A_graphics_style_the_executor_did_not_report_is_not_created()
    {
        _target.ForgetCompanions = true;

        var result = Compose(Request(Capture(LineStyle("Dashed")), "Dashed-cut"));

        Entry(result, "Dashed-cut").Reason.Should().Contain("was created without it");
        Entry(result, $"Category:{Lines}/Dashed").Outcome.Should().Be(ComposeOutcome.CreatedWithDifferences);
    }

    // ---- failures ----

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

    // ---- read-back ----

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

    // ---- helpers ----

    private static ComposeRequest Request(DocumentCapture capture, params string[] keys) => new(capture, keys);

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
}
