using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

public class ContentComparisonTests
{
    private static DocumentCapture Capture(params (string Name, ValueNode Value)[] members) =>
        new() { Nodes = { ["n"] = new Node { Members = members.ToDictionary(m => m.Name, m => m.Value) } } };

    private static ValueNode Map(params string[] keys) =>
        ValueNode.FromMap(keys.Select((k, i) => (k, i)).ToDictionary(e => e.k, e => ValueNode.FromInteger(e.i)));

    private static bool SameContent(ValueNode a, ValueNode b) =>
        DocumentCaptureComparer.Content.Equals(Capture(("M", a)), Capture(("M", b)));

    [Theory]
    [InlineData("autre texte")]
    [InlineData(null)]
    public void Changing_every_display_changes_neither_the_content_nor_any_key(string? display)
    {
        var before = SampleCapture.Populated();
        var after = DocumentCaptureFile.Parse(CanonicalJson.Serialize(before));
        var parameters = after.Nodes.Values.SelectMany(n => n.Parameters).ToList();
        parameters.Should().Contain(p => p.Display != null);
        foreach (var parameter in parameters) parameter.Display = display;

        DocumentCaptureComparer.Content.Equals(before, after).Should().BeTrue();
        DocumentCaptureComparer.Instance.Equals(before, after).Should().BeFalse("that one compares bytes");
        var (keys, others) = (new CaptureKeyIndex(before), new CaptureKeyIndex(after));
        foreach (var key in before.Nodes.Keys)
            others.KeyOf(key).Should().Be(keys.KeyOf(key));
    }

    [Fact]
    public void Everything_counts_as_content_but_the_display_and_what_was_asked_for()
    {
        foreach (var mutation in SampleCapture.Mutations)
        {
            var changed = SampleCapture.Populated();
            mutation.Value(changed);
            var ignored = mutation.Key is "ParameterEntry.Display" or "DocumentCapture.ScopeManifestHash" or "DocumentCapture.Scope"
                          || mutation.Key.StartsWith("CaptureScope.") || mutation.Key.StartsWith("ScopeSelection.") || mutation.Key.StartsWith("FetchRecord.");
            var content = DocumentCaptureComparer.Content;
            content.Equals(SampleCapture.Populated(), changed).Should().Be(ignored, mutation.Key);
            if (ignored)
                content.GetHashCode(changed).Should().Be(content.GetHashCode(SampleCapture.Populated()), mutation.Key);
        }
    }

    [Theory]
    [InlineData("a.spec:length-2.0.0", "a.spec:length-2.0.1", true)]
    [InlineData("a.spec:length-2.0.0", "a.spec:area-2.0.0", false)]
    [InlineData("a.spec:length-2.0.0", null, true)]
    [InlineData(null, "a.spec:length-2.0.0", true)]
    public void A_spec_counts_when_both_captures_recorded_it_without_its_version(string? a, string? b, bool same)
    {
        static DocumentCapture With(string? spec) => new()
        {
            Nodes = { ["n"] = new Node { Parameters = { new ParameterEntry { Key = "K", StorageType = "Double", Spec = spec, Value = ValueNode.FromDouble(1) } } } }
        };

        DocumentCaptureComparer.Content.Equals(With(a), With(b)).Should().Be(same);
        DocumentCaptureComparer.Instance.Equals(With(a), With(b)).Should().BeFalse();
    }

    [Fact]
    public void Another_version_of_an_id_is_the_same_content_and_another_id_is_not()
    {
        SameContent(ValueNode.FromTypeId("a.unit:feet-1.0.0"), ValueNode.FromTypeId("a.unit:feet-1.0.1")).Should().BeTrue();
        SameContent(ValueNode.FromTypeId("a.unit:feet-1.0.0"), ValueNode.FromTypeId("a.unit:meters-1.0.0")).Should().BeFalse();
        SameContent(ValueNode.FromString("feet-1.0.0"), ValueNode.FromString("feet-1.0.1")).Should().BeFalse("a text is not an id");
        SameContent(Map("a:x", "a:y-1.0.0"), Map("a:x-2.0.0", "a:y-1.0.1")).Should().BeTrue();
        SameContent(Map("a:x-1.0.0", "a:x-2.0.0"), Map("a:x-2.0.0", "a:x-1.0.0")).Should().BeFalse("the two versions have each other's values");
    }
}
