using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

public class SpecKeysTests
{
    private static List<KeyValuePair<string, string>> Assign(List<string> problems, params string[] ids) =>
        SpecKeys.Assign(ids, id => id, problems);

    [Theory]
    [InlineData("autodesk.spec.aec.electrical:power-2.0.1", "autodesk.spec.aec.electrical:power")]
    [InlineData("autodesk.spec.aec:length-10.12.3", "autodesk.spec.aec:length")]
    [InlineData("autodesk.spec.aec:length", "autodesk.spec.aec:length")]
    [InlineData("autodesk.spec.aec:t-2-1.0.0", "autodesk.spec.aec:t-2")]
    [InlineData("", "")]
    public void The_version_is_not_part_of_the_key(string id, string key) => SpecKeys.WithoutVersion(id).Should().Be(key);

    [Fact]
    public void One_spec_has_one_key_whichever_version_names_it()
    {
        var problems = new List<string>();

        Assign(problems, "a:power-2.0.1").Single().Key.Should().Be(Assign(problems, "a:power-2.0.0").Single().Key);
        problems.Should().BeEmpty();
    }

    /// <summary>Both values are kept, the same way in whatever order Revit lists them, and it is reported.</summary>
    [Fact]
    public void Two_specs_with_one_key_are_both_kept_and_reported()
    {
        foreach (var ids in new[] { new[] { "a:power-2.0.0", "a:power-2.0.1", "a:x-1.0.0" }, ["a:x-1.0.0", "a:power-2.0.1", "a:power-2.0.0"] })
        {
            var problems = new List<string>();

            Assign(problems, ids).ToDictionary(p => p.Key, p => p.Value).Should().BeEquivalentTo(new Dictionary<string, string>
            {
                ["a:power"] = "a:power-2.0.0",
                ["a:power-2.0.1"] = "a:power-2.0.1",
                ["a:x"] = "a:x-1.0.0"
            });
            problems.Should().ContainSingle().Which.Should().Contain("'a:power-2.0.0'").And.Contain("'a:power-2.0.1'");
        }
    }

    /// <summary>A capture from before the version was dropped has the same values under other keys.</summary>
    [Fact]
    public void A_capture_keyed_with_versions_is_valid_but_not_equal()
    {
        DocumentCapture Capture(string key) => new()
        {
            Nodes =
            {
                ["Document:Units"] = new Node
                {
                    Members = { ["GetFormatOptions"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { [key] = ValueNode.FromDouble(1) }) }
                }
            }
        };
        var older = Capture("a:power-2.0.1");
        var newer = Capture(Assign(new List<string>(), "a:power-2.0.1").Single().Key);

        DocumentCaptureValidator.Validate(older).Should().BeEmpty();
        DocumentCaptureComparer.Instance.Equals(older, newer).Should().BeFalse();
        CaptureDifference.Nodes(older, newer).Should().Equal("Document:Units");
    }

    /// <summary>Equal ids are one spec. Keeping each of them would give a key twice, which a map cannot hold.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void One_spec_listed_more_than_once_is_kept_once_and_reported_as_such(int times)
    {
        var problems = new List<string>();

        Assign(problems, Enumerable.Repeat("a:power-2.0.1", times).ToArray())
            .Should().ContainSingle().Which.Should().Be(new KeyValuePair<string, string>("a:power", "a:power-2.0.1"));

        problems.Should().ContainSingle().Which.Should().Be($"spec 'a:power-2.0.1' is listed {times} times; it is kept once.");
    }

    [Fact]
    public void Keys_are_unique_whatever_the_ids()
    {
        var ids = new[]
        {
            "a:p", "a:p-1.0.0", "a:p-1.0.0", "a:p-0.9.0", "a:p-1.0.0-2.0.0", "a:p-1.0.0-2.0.1", "b:p-1.0.0", "a:p-1.0.0"
        };

        var keyed = Assign(new List<string>(), ids);

        keyed.Select(k => k.Key).Should().OnlyHaveUniqueItems();
        keyed.Select(k => k.Value).Should().BeEquivalentTo(ids.Distinct());
    }
}
