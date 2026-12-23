using System;
using System.IO;
using sRvt.Capture.Project;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

public sealed class CaptureFileChecksTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Write(string name, string text)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_file_with_bad_content_fails_its_checks_and_the_other_results_stay()
    {
        var checks = new CaptureFileChecks();
        var bad = Write("1", "{\n  \"nodes\": nothing\n}");

        var good = Path.Combine(_directory, "good");
        DocumentCaptureFile.Write(new DocumentCapture(), good);
        checks.ValidateFile(good);
        var problems = checks.Problems;
        checks.Compare(bad, Write("2", "{\n  \"nodes\": {}\n}"));
        checks.ReadBack(bad);

        checks.Failed.Should().HaveCount(2);
        checks.Failed[0].Should().StartWith("listing the differences by member: Json");
        checks.Failed[1].Should().StartWith("reading the first file back: Json");
        checks.FirstDifference.Should().Be("$['nodes'] (nothing vs {})");
        checks.Problems.Should().NotBeNull().And.BeSameAs(problems, "the validation an entry at a time still counts");
        checks.Passed.Should().BeFalse();
        checks.Lines().Should().Contain(l => l.StartsWith("check failed  : FAIL reading the first file back"))
            .And.Contain("byte-identical: no").And.Contain("first diff    : $['nodes'] (nothing vs {})");
    }

    [Fact]
    public void Both_ways_of_validating_count_and_a_problem_both_find_counts_once()
    {
        DocumentCapture Dangling(string key) => new() { Kind = DocumentKinds.Project, Nodes = { ["a"] = new Node { Class = "C", Members = { ["To"] = ValueNode.FromRef(key) } } } };
        string Saved(string key)
        {
            var path = Path.Combine(_directory, key);
            DocumentCaptureFile.Write(Dangling(key), path);
            return path;
        }

        var (one, two) = (Saved("one"), Saved("two"));
        var expected = DocumentCaptureValidator.ValidateFile(one);
        expected.Should().NotBeEmpty();

        var checks = new CaptureFileChecks();
        checks.ValidateFile(one);
        checks.ReadBack(one);
        checks.Problems.Should().Equal(expected);

        checks.ReadBack(two);
        checks.Problems.Should().Contain(expected).And.Contain(DocumentCaptureValidator.ValidateFile(two));
    }

    [Fact]
    public void A_file_that_is_missing_is_not_compared()
    {
        var checks = new CaptureFileChecks();

        checks.Compare(Write("1", "{}"), Path.Combine(_directory, "2"));

        checks.Identical.Should().BeNull();
        checks.Failed.Should().ContainSingle().Which.Should().StartWith("comparing the files: FileNotFoundException");
        checks.Lines().Should().Contain("byte-identical: not compared").And.Contain("validator     : not finished");
    }

    [Fact]
    public void A_failed_check_fails_the_run_and_stays_in_one_line()
    {
        var checks = new CaptureFileChecks();
        var path = Path.Combine(_directory, "1");
        DocumentCaptureFile.Write(new DocumentCapture(), path);
        checks.Compare(path, path);
        checks.ReadBack(path);
        checks.Problems!.Clear();
        checks.Passed.Should().BeTrue();

        checks.Try("the selection", () => throw new InvalidOperationException("a\r\nb"));

        checks.Passed.Should().BeFalse();
        checks.Failed.Should().Equal("the selection: InvalidOperationException: a b");
    }
}
