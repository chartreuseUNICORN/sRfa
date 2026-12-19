using Autodesk.Revit.DB;
using sRvt.Compose.Revit;

namespace sRvt.Compose.Tests;

/// <summary>What of sRvt.Compose.Revit can be checked without Revit, compiled in against RevitStubs.cs.</summary>
public class RevitSideTests
{
    private readonly Document _document = new();

    [Fact]
    public void A_warning_is_dismissed_and_kept_for_the_result()
    {
        _document.Failures.Add(new FailureMessageAccessor(FailureSeverity.Warning, "Levels are close."));
        _document.Failures.Add(new FailureMessageAccessor(FailureSeverity.Warning, "Levels are close."));
        var scope = new ObjectScope(_document, "test");

        scope.Commit();

        scope.Warnings.Should().Equal("Levels are close.");
        _document.Ended.Should().Be(TransactionStatus.Committed);
        _document.Shown.Should().BeEmpty();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void An_error_undoes_the_object_without_a_dialog_and_is_the_reason(int errors)
    {
        _document.Failures.Add(new FailureMessageAccessor(FailureSeverity.Warning, "Careful."));
        for (var i = 1; i <= errors; i++)
            _document.Failures.Add(new FailureMessageAccessor(i == 1 ? FailureSeverity.Error : FailureSeverity.DocumentCorruption, $"Error {i}."));

        var act = () => new ObjectScope(_document, "test").Commit();

        act.Should().Throw<InvalidOperationException>().WithMessage(errors == 1 ? "Revit undid it: Error 1." : "Revit undid it: Error 1. Error 2.");
        _document.Ended.Should().Be(TransactionStatus.RolledBack);
        _document.Shown.Should().BeEmpty();
    }

    [Fact]
    public void A_commit_that_throws_leaves_nothing_open()
    {
        _document.CommitThrows = true;

        var act = () => new ObjectScope(_document, "test").Commit();

        act.Should().Throw<InvalidOperationException>().WithMessage("cannot commit");
        _document.Ended.Should().Be(TransactionStatus.RolledBack);
    }

    [Fact]
    public void A_run_that_Revit_does_not_keep_is_undone_and_said_to_be()
    {
        _document.AssimilateAs = TransactionStatus.Pending;

        var act = () => new RunScope(_document, "test").Commit();

        act.Should().Throw<InvalidOperationException>().WithMessage("*Pending*");
        _document.Ended.Should().Be(TransactionStatus.RolledBack);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Work_that_is_not_undone_is_never_said_to_be(bool throws)
    {
        _document.RollBackAs = throws ? null : TransactionStatus.Pending;
        _document.AssimilateAs = TransactionStatus.Pending;

        var run = () => new RunScope(_document, "test").RollBack();
        var commit = () => new RunScope(_document, "test").Commit();
        var one = () => new ObjectScope(_document, "test").RollBack();

        run.Should().Throw<ComposeUndoException>();
        commit.Should().Throw<ComposeUndoException>();
        one.Should().Throw<ComposeUndoException>();
    }

    [Fact]
    public void Only_members_that_differ_and_have_a_value_are_set()
    {
        var wanted = new Node
        {
            Members =
            {
                ["Same"] = ValueNode.FromDouble(1), ["Other"] = ValueNode.FromDouble(2), ["Absent"] = ValueNode.FromDouble(3),
                ["Denied"] = ValueNode.Denied("determinism")
            }
        };
        var current = new Node { Members = { ["Same"] = ValueNode.FromDouble(1), ["Other"] = ValueNode.FromDouble(1) } };

        PendingValues.Members(wanted, current).Select(m => m.Key).Should().Equal("Absent", "Other");
    }

    [Fact]
    public void A_parameter_is_matched_by_kind_key_and_storage_type()
    {
        var wanted = new Node { Parameters = { Text("A", "new"), Text("B", "same"), Text("C", "new"), Text("Gone", "new") } };
        var current = new Node { Parameters = { Text("B", "same"), Text("A", "old", ParameterKinds.Project), Text("A", "old"), Text("C", "old", storage: "Integer") } };

        PendingValues.Parameters(wanted, null, current).Select(p => (p.Wanted.Key, p.Index)).Should().Equal(("A", 2));
    }

    [Fact]
    public void A_renamed_copy_does_not_get_its_old_name_back()
    {
        var wanted = new Node { Name = "Level 1 (2)", Parameters = { Text("DATUM_TEXT", "Level 1"), Text("Comments", "note") } };
        var current = new Node { Name = "Level 1 (2)", Parameters = { Text("DATUM_TEXT", "Level 1 (2)"), Text("Comments", "") } };

        PendingValues.Parameters(wanted, "Level 1", current).Select(p => p.Wanted.Key).Should().Equal("Comments");
    }

    [Fact]
    public void Members_are_compared_with_what_setting_the_parameters_left()
    {
        // The new type measures from another base, so the elevation moves away although it was right before.
        var (type, elevation) = ("old", 10.0);
        var pending = false;
        Node Now() => new()
        {
            Members = { ["Elevation"] = ValueNode.FromDouble(elevation) },
            Parameters = { Text("ELEM_TYPE_PARAM", type) }
        };
        var wanted = new Node { Members = { ["Elevation"] = ValueNode.FromDouble(10) }, Parameters = { Text("ELEM_TYPE_PARAM", "new") } };

        PendingValues.Apply(wanted, null, Now,
            regenerate: () => elevation = pending ? 3 : elevation,
            setParameter: (_, value) => (type, pending) = (value.AsString!, true),
            setMember: (_, value) => (elevation, pending) = (value.AsDouble!.Value, false));

        type.Should().Be("new");
        elevation.Should().Be(10);
        pending.Should().BeFalse("the elevation has to be set again after the type was");
    }

    [Theory]
    [InlineData(ComposeOutcome.Created, true)]
    [InlineData(ComposeOutcome.CreatedWithDifferences, true)]
    [InlineData(ComposeOutcome.Reused, false)]
    [InlineData(ComposeOutcome.NotCreated, false)] // reported on its own
    public void A_created_object_that_could_not_be_checked_is_a_problem(ComposeOutcome outcome, bool problem)
    {
        var result = Result(Entry("a", outcome, "it could not be read back: X"), Entry("b", ComposeOutcome.CreatedWithDifferences, null, differences: 2));

        var problems = CheckSummary.Unchecked(result).ToList();

        problems.Should().HaveCount(problem ? 1 : 0);
        if (problem) problems[0].Should().Contain("'a'").And.Contain("it could not be read back: X");
    }

    [Fact]
    public void The_first_line_counts_what_was_not_carried_over()
    {
        var result = Result(Entry("a", ComposeOutcome.CreatedWithDifferences, null, differences: 2), Entry("b", ComposeOutcome.CreatedWithDifferences, null, differences: 1, unmet: 1));

        CheckSummary.Headline(true, "levels", result).Should().StartWith("PASS: levels;").And.Contain("3 difference(s) and 1 unmet reference(s)");
        CheckSummary.Headline(false, "levels", null).Should().StartWith("FAIL: levels;").And.Contain("nothing was counted");
    }

    [Fact]
    public void A_kind_that_the_source_has_and_the_run_did_not_prove_is_a_problem()
    {
        KindCount[] kinds =
        [
            new("level", 3, 3, 2, 2), new("line style", 20, 20, 0, 0), new("level type", 1, 1, 1, 0),
            new("line pattern", 2, 0, 0, 0), new("text note type", 0, 0, 0, 0)
        ];

        CheckSummary.Counts(kinds).Should().Be("created 2 of 3 level(s), 0 of 20 line style(s) (not proven), 1 of 1 level type(s) (not proven), "
            + "0 of 0 line pattern(s) (not proven), no text note type (none in the source)");
        CheckSummary.NotProven(kinds).Should().SatisfyRespectively(
            p => p.Should().StartWith("line style is not proven: none was created"),
            p => p.Should().StartWith("level type is not proven: none of those created"),
            p => p.Should().StartWith("line pattern is not proven: the source holds only stubs"));
    }

    [Fact]
    public void An_object_refused_for_a_name_the_source_has_twice_is_a_limit_only_if_another_got_it()
    {
        var names = new Dictionary<string, string> { ["a"] = "Dash", ["b"] = "dash", ["c"] = "Dot", ["d"] = "Dot", ["e"] = "Long" };
        static string Kind(string key) => "line pattern";
        var sharing = CheckSummary.SharingNames([.. names.Select(n => (n.Key, Kind(n.Key), (string?)n.Value)), ("f", "level", "Long"), ("g", "level", null), ("h", "level", null)]);
        sharing.Should().BeEquivalentTo("a", "b", "c", "d");
        var result = Result(names.Select(n => Entry(n.Key, n.Key == "a" ? ComposeOutcome.Created : ComposeOutcome.NotCreated, "name in use") with { Name = n.Value }).ToArray());

        CheckSummary.NotCreated(result, Kind, sharing).Select(n => n.Limit).Should().Equal(true, false, false, false);
        CheckSummary.NotCreated(result, Kind, sharing).First().Text.Should().Be("line pattern 'dash' was not created: name in use");
    }

    [Fact]
    public void An_unmet_reference_to_a_kind_that_is_checked_is_a_problem_once()
    {
        static UnmetReference To(string key) => new("p", key, "why", []);
        var result = Result(
            Entry("a", ComposeOutcome.CreatedWithDifferences, null) with { UnmetReferences = [To("type"), To("head"), To("failed")] },
            Entry("failed", ComposeOutcome.NotCreated, "x"));

        CheckSummary.UnmetDependencies(result, k => k == "head" ? "family type" : "level type", ["level type"])
            .Should().Equal("'a' refers to a level type that was not created: why");
    }

    [Fact]
    public void Values_prove_the_setters_only_if_one_was_wrong_before()
    {
        static CheckedValue Value(int wanted, int before, int after) =>
            new("LINE_PEN", ValueNode.FromInteger(wanted), ValueNode.FromInteger(before), ValueNode.FromInteger(after));

        CheckSummary.Differed([Value(1, 1, 1)]).Should().BeFalse("a setter that does nothing would pass");
        CheckSummary.Differed([Value(1, 1, 1), Value(1, 2, 1)]).Should().BeTrue();
        CheckSummary.Wrong([Value(1, 2, 1), Value(1, 2, 2)]).Should().Equal("LINE_PEN is 2 instead of 1");
        CheckSummary.Wrong([new("SIZE", ValueNode.FromDouble(0.1), null, ValueNode.FromDouble(0.1 + 1e-12))]).Should().BeEmpty();
        CheckSummary.Wrong([new("SIZE", ValueNode.FromDouble(0.1), null, null)]).Should().Equal("SIZE is missing instead of 0.1");

        CheckSummary.Wrong([new("FONT", ValueNode.Null(), null, ValueNode.FromString(""))]).Should().BeEmpty();

        // A reference without a target is listed as unmet. It is neither wrong nor a proof.
        CheckedValue denied = new("HEAD", ValueNode.Denied("unmet"), ValueNode.Null(), ValueNode.Null());
        CheckSummary.Differed([denied]).Should().BeFalse();
        CheckSummary.Wrong([denied]).Should().BeEmpty();
    }

    [Theory]
    [InlineData(new long[] { 0 }, new long[] { 1 })]
    [InlineData(new long[] { 1 }, new long[] { 0, 2 })]
    [InlineData(new long[] { 5, 6 }, new long[] { 4, 7 })]
    public void The_model_of_a_duplicate_gets_a_value_that_no_source_type_has(long[] wanted, long[] others)
    {
        CheckSummary.Others(wanted.Select(ValueNode.FromInteger)).Select(v => v.AsInteger!.Value).Should().Equal(others);
        CheckSummary.Others(wanted.Select(w => ValueNode.FromDouble(w))).Select(v => v.AsDouble!.Value).Should().NotBeEmpty()
            .And.NotIntersectWith(wanted.Select(w => (double)w)).And.OnlyContain(v => v > 0);
    }

    [Theory]
    [InlineData("BuiltInLinePattern.Id3000012", -3000012)]
    [InlineData("BuiltInLinePattern.Solid", null)]
    [InlineData("BuiltInLinePattern.Id-5", null)]
    [InlineData("BuiltInCategory.OST_Lines", null)]
    public void A_built_in_line_pattern_is_found_by_its_id(string key, int? id)
    {
        TargetKeys.LinePatternId(key).Should().Be(id);
        (key == TargetKeys.SolidPattern).Should().Be(key.EndsWith("Solid"));
    }

    [Fact]
    public void The_graphics_styles_of_a_new_category_are_paired_by_style_type()
    {
        static Node Category(params (string Type, ValueNode Style)[] styles) => new()
        {
            Members = { ["GetGraphicsStyle"] = ValueNode.FromMap(styles.ToDictionary(s => s.Type, s => s.Style)) }
        };
        var source = Category(("Cut", ValueNode.FromRef("c")), ("Projection", ValueNode.FromRef("p")));

        TargetKeys.Companions(source, Category(("Projection", ValueNode.FromRef("new")), ("Cut", ValueNode.Null())))
            .Should().Equal(new Dictionary<string, string> { ["p"] = "new" });
        TargetKeys.Companions(source, new Node()).Should().BeEmpty();
    }

    private static ComposeResult Result(params ComposeEntry[] entries) => new(entries, new Identity.RemapTable(), false);

    private static ComposeEntry Entry(string key, ComposeOutcome outcome, string? reason, int differences = 0, int unmet = 0) =>
        new(key, "C", key, true, outcome, "t", [], Enumerable.Repeat(new ValueDifference("p", "1", "2"), differences).ToList(),
            Enumerable.Repeat(new UnmetReference("p", "k", "r", []), unmet).ToList(), [], reason, []);

    private static ParameterEntry Text(string key, string value, string kind = ParameterKinds.BuiltIn, string storage = "String") =>
        new() { Kind = kind, Key = key, StorageType = storage, Value = ValueNode.FromString(value) };

    [Fact]
    public void What_the_read_back_accepts_is_not_set_again()
    {
        static ValueNode Format(string unit, bool older) => ValueNode.FromObject("FormatOptions", older
            ? new Dictionary<string, ValueNode> { ["GetUnitTypeId"] = ValueNode.FromTypeId(unit) }
            : new Dictionary<string, ValueNode> { ["GetUnitTypeId"] = ValueNode.FromTypeId(unit), ["CanHaveSymbol"] = ValueNode.FromBool(true) });
        var wanted = new Node { Members = { ["Version"] = Format("a:feet-1.0.0", true), ["Unit"] = Format("a:feet-1.0.0", true) } };
        var current = new Node { Members = { ["Version"] = Format("a:feet-1.0.1", false), ["Unit"] = Format("a:inch-1.0.0", false) } };

        PendingValues.Members(wanted, current).Select(m => m.Key).Should().Equal("Unit");
    }
}
