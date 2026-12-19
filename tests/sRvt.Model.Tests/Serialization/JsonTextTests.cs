using System;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

public sealed class JsonTextTests
{
    [Fact]
    public void Strict_reading_ignores_case_and_refuses_what_does_not_map()
    {
        JsonText.ParseStrict<CaptureScope>("""{ "ALLELEMENTS": true }""", "Scope").AllElements.Should().BeTrue();

        Message("""{ "allElement": true }""").Should().StartWith("Scope is invalid: ").And.Contain("'allElement'");
        Message("""{ "selection": { "class": [] } }""").Should().Contain("'class'");
        Message("{").Should().StartWith("Scope is invalid: ");
        Message("null").Should().Be("Scope is invalid: the JSON is null.");
    }

    [Fact]
    public void Extending_appends_lists_and_replaces_anything_else() =>
        JsonText.Extend("""{ "a": [1], "b": 1, "c": [1], "d": { "x": 1 } }""", """{ "a": [2, null], "b": 2, "c": null, "d": { "y": 1 }, "e": [3] }""")
            .Should().Be("""{"a":[1,2,null],"b":2,"c":null,"d":{"y":1},"e":[3]}""");

    [Theory]
    [InlineData("""{ "a": 1 }""", """{"a":1}""", null)]
    [InlineData("{}", "[]", "$ (Object vs Array)")]
    [InlineData("""{"a":[1,{"b":2}]}""", """{"a":[1,{"b":3}]}""", "$['a'][1]['b'] (2 vs 3)")]
    [InlineData("""{"a":1}""", """{"a":1.0}""", "$['a'] (1 vs 1.0)")]
    [InlineData("""{"a":1}""", """{"b":1}""", "$ (key 'a' vs 'b')")]
    [InlineData("""{"a":1}""", """{"a":1,"b":2}""", "$ (1 vs 2 keys)")]
    [InlineData("[1,2]", "[1]", "$ (2 vs 1 items)")]
    public void The_first_difference_is_a_path_and_both_values(string left, string right, string? expected) =>
        JsonText.FirstDifference(left, right).Should().Be(expected);

    private static string Message(string json) =>
        FluentActions.Invoking(() => JsonText.ParseStrict<CaptureScope>(json, "Scope")).Should().Throw<FormatException>().Which.Message;
}
