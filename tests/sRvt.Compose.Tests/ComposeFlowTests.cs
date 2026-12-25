using System.IO;
using sRvt.Addin;
using static sRvt.Compose.Tests.Samples;

namespace sRvt.Compose.Tests;

public class ComposeFlowTests
{
    private readonly FakeDocument _target = new();
    private readonly List<(string Instruction, string Text)> _shown = [];
    private DocumentCapture _source = Capture(LevelOfType("a", "Level 1", "head"), LevelType("head", "Head"), Material("m", "Brick"));

    [Fact]
    public void What_was_chosen_is_created_and_reported()
    {
        Run(_ => new ComposeChoices(["a"], createDependencies: true));

        _target.Nodes.Values.Select(n => n.Name).Should().BeEquivalentTo("Level 1", "Head");
        _shown.Single().Instruction.Should().Be("2 created");
        _shown.Single().Text.Should().Contain("Level 'Level 1'").And.Contain("LevelType 'Head', needed by another");
    }

    [Fact]
    public void Without_dependencies_the_report_says_what_the_document_lacks()
    {
        Run(_ => new ComposeChoices(["a"], createDependencies: false));

        _target.Nodes.Should().ContainSingle();
        _shown.Single().Text.Should().StartWith("Created, but not the same").And.Contain("refers to what the document lacks: members['GetTypeId']");
    }

    [Fact]
    public void What_failed_comes_first_with_its_reason()
    {
        _target.FailCreate.Add("a");

        Run(_ => new ComposeChoices(["a", "head"], createDependencies: false));

        _shown.Single().Instruction.Should().Be("1 created, 1 not created");
        _shown.Single().Text.Should().StartWith("Not created (1):").And.Contain("planted in create");
    }

    [Fact]
    public void What_the_document_has_is_left_alone()
    {
        Run(_ => new ComposeChoices(["head"], createDependencies: false));
        Run(_ => new ComposeChoices(["head"], createDependencies: false));

        _target.Nodes.Should().ContainSingle();
        _shown.Last().Instruction.Should().Be("Nothing to create: the document has them all");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Cancelling_changes_and_shows_nothing(bool atTheFile)
    {
        Run(_ => null, file: atTheFile ? null : "file");

        _shown.Should().BeEmpty();
        _target.Runs.Should().Be(0);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_reported()
    {
        new ComposeFlow(() => "file", _ => throw new IOException("planted"), _ => throw new InvalidOperationException(), Compose, Show).Run();

        _shown.Single().Instruction.Should().Be("Could not read the file");
        _shown.Single().Text.Should().Contain("planted");
    }

    [Fact]
    public void A_capture_without_anything_to_create_does_not_open_the_tree()
    {
        _source = Capture(Material("m", "Brick"));

        Run(_ => throw new InvalidOperationException("the tree was opened"));

        _shown.Single().Instruction.Should().Be("Nothing to create");
    }

    [Fact]
    public void A_long_report_ends_and_says_how_much_is_missing()
    {
        _source = Capture(Enumerable.Range(0, 40).Select(i => Level($"l{i}", $"Level {i}")).ToArray());

        Run(catalog => new ComposeChoices(catalog.Source.Nodes.Keys, createDependencies: false));

        _shown.Single().Instruction.Should().Be("40 created");
        _shown.Single().Text.Should().Contain($"… and {40 - ComposeFlow.LongestReport} more");
    }

    private void Run(Func<ComposeCatalog, ComposeChoices?> choose, string? file = "file") =>
        new ComposeFlow(() => file, _ => _source, choose, Compose, Show).Run();

    private ComposeResult Compose(ComposeRequest request) => Composer.Compose(request, _target);

    private void Show(string instruction, string text) => _shown.Add((instruction, text));
}
