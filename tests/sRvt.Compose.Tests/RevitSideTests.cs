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
