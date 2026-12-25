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

    private static string Message(string json) =>
        FluentActions.Invoking(() => JsonText.ParseStrict<CaptureScope>(json, "Scope")).Should().Throw<FormatException>().Which.Message;
}
