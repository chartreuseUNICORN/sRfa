using System;
using System.IO;
using System.Linq;
using sRvt.Capture.Project;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

public sealed class CaptureFileDifferenceTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "srvt-" + Guid.NewGuid().ToString("N"))).FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    private string Write(string name, DocumentCapture capture)
    {
        var path = Path.Combine(_directory, name);
        DocumentCaptureFile.Write(capture, path);
        return path;
    }

    private string Write(string name, string text)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, text);
        return path;
    }

    private static DocumentCapture Curves(params bool[] readOnly) => new()
    {
        Nodes =
        {
            ["a"] = new Node { Class = "Wall" },
            ["b\"]: {"] = new Node
            {
                Class = "Zone",
                Members =
                {
                    ["Area"] = ValueNode.FromDouble(1),
                    ["Boundary"] = ValueNode.FromList(readOnly
                        .Select(r => ValueNode.FromObject("Line", new() { ["IsBound"] = ValueNode.FromBool(true), ["IsReadOnly"] = ValueNode.FromBool(r) })).ToList(), ordered: true)
                }
            }
        }
    };

    [Fact]
    public void The_first_difference_of_two_captures_has_its_path()
    {
        var left = Write("1", Curves(false, false, false));

        CaptureFileDifference.First(left, Write("2", Curves(false, true, true))).Should()
            .Be("""$['nodes']['b\"]: {']['members']['Boundary']['items'][1]['members']['IsReadOnly']['asBool'] (false vs true)""");
        CaptureFileDifference.First(left, Write("3", Curves(false, false))).Should()
            .Be("""$['nodes']['b\"]: {']['members']['Boundary']['items'][2] (only in the first)""");
        CaptureFileDifference.SameBytes(left, Path.Combine(_directory, "2")).Should().BeFalse();
    }

    [Fact]
    public void Equal_captures_have_none()
    {
        var left = Write("1", Curves(false));
        var right = Write("2", Curves(false));

        CaptureFileDifference.First(left, right).Should().BeNull();
        CaptureFileDifference.SameBytes(left, right).Should().BeTrue();
    }

    [Theory]
    [InlineData("{\n  \"a\": 1\n}", "{\n  \"a\": 1,\n  \"b\": 2\n}", "$['b'] (only in the second)")]
    [InlineData("{\n  \"a\": 1\n}", "{\n  \"b\": 1\n}", "$ (key 'a' vs 'b')")]
    [InlineData("{\n  \"a\": []\n}", "{\n  \"a\": [\n    1\n  ]\n}", "$['a'] ([] vs [)")]
    [InlineData("[\n  \"x\",\n  \"y\"\n]", "[\n  \"x\",\n  \"z\"\n]", "$[1] (\"y\" vs \"z\")")]
    [InlineData("[\n  {\n    \"a\": 1\n  },\n  2\n]", "[\n  {\n    \"a\": 1\n  },\n  3\n]", "$[1] (2 vs 3)")]
    [InlineData("{\n  \"a\": 1\n}", "{\n  \"a\": 1", "$['a'] (one file ends here)")]
    [InlineData("\"a\": 1", "\"b\": 1", "$ (key 'a' vs 'b')")]
    [InlineData("{\n ", "{\n  \"a\": 1\n}", "$ (one file ends here)")]
    [InlineData("{\n  \"a\": 1\n}", "{\n ", "$ (one file ends here)")]
    public void It_is_a_path_and_both_values(string left, string right, string expected) =>
        CaptureFileDifference.First(Write("1", left), Write("2", right)).Should().Be(expected);

    [Fact]
    public void A_file_cut_off_anywhere_has_a_first_difference()
    {
        var whole = Write("whole", Curves(false, true));
        var text = File.ReadAllText(whole).TrimEnd('\n');
        for (var length = 0; length < text.Length; length++)
        {
            var cut = Write("cut", text.Substring(0, length));
            CaptureFileDifference.First(cut, whole).Should().StartWith("$", "the file is cut off after {0} characters", length);
            CaptureFileDifference.First(whole, cut).Should().StartWith("$", "the file is cut off after {0} characters", length);
        }
    }

    [Fact]
    public void A_long_value_is_shown_around_the_difference()
    {
        string Text(char c) => "[\n  \"" + new string('x', 500) + c + new string('y', 500) + "\"\n]";

        CaptureFileDifference.First(Write("1", Text('1')), Write("2", Text('2'))).Should()
            .Contain("x1y").And.Contain("x2y").And.Match(d => d.Length < 300);
    }
}
