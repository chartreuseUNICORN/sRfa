using System.Collections.Generic;

namespace sRvt.Model.Tests;

public class TypeIdsTests
{
    [Theory]
    [InlineData("autodesk.unit.unit:feet-1.0.1", "autodesk.unit.unit:feet-1.0.0", true)]
    [InlineData("autodesk.unit.unit:feet-1.0.1", "autodesk.unit.unit:feet", true)]
    [InlineData("autodesk.unit.unit:feet-1.0.1", "autodesk.unit.unit:inches-1.0.1", false)]
    [InlineData("autodesk.spec.aec:t-2-1.0.0", "autodesk.spec.aec:t-3-1.0.0", false)]
    [InlineData(null, null, true)]
    [InlineData(null, "", false)]
    public void Ids_are_the_same_in_any_version(string? a, string? b, bool same)
    {
        TypeIds.Same(a, b).Should().Be(same);
        TypeIds.Same(b, a).Should().Be(same);
    }

    [Theory]
    [InlineData("autodesk.spec.aec:length-2.0.0", true)]
    [InlineData("autodesk.spec.aec.hvac:airFlow", true)]
    [InlineData("autodesk.spec:spec.number-2.0.0", true)]
    [InlineData("autodesk.spec.measurable:currency-2.0.0", true)]
    [InlineData("other.vendor_1.spec:flow2D-10.2-beta.1", true)]
    [InlineData("", false)]
    [InlineData(null, false)]
    [InlineData("length", false)]
    [InlineData("autodesk:length", false)]
    [InlineData("autodesk.spec.aec:", false)]
    [InlineData("autodesk.spec.aec:length-", false)]
    [InlineData("autodesk.spec.aec:length-Acme", false)]
    [InlineData("autodesk.spec.aec:length 2.0.0", false)]
    [InlineData("autodesk.spec.aec:length-2.0.0\n", false)]
    [InlineData(@"C:\Users\someone\secret.rvt", false)]
    [InlineData("C:/Users/someone/secret.rvt", false)]
    [InlineData(@"\\server.local\share\a.rvt", false)]
    [InlineData("/home/some.one/a.rvt", false)]
    [InlineData("https://host.example/a", false)]
    [InlineData("some.one@host.example", false)]
    public void Only_an_id_has_the_form_of_one(string? text, bool wellFormed) => TypeIds.IsWellFormed(text).Should().Be(wellFormed);

    [Fact]
    public void Keys_are_paired_across_versions()
    {
        TypeIds.Pair(["a:p-1.0.0", "a:q", "a:gone"], ["a:p-1.0.1", "a:q-3.0.0", "a:new"]).Should().BeEquivalentTo(
            new Dictionary<string, string> { ["a:p-1.0.0"] = "a:p-1.0.1", ["a:q"] = "a:q-3.0.0" });
    }

    [Fact]
    public void Two_versions_in_one_document_are_never_merged()
    {
        TypeIds.Pair(["a:p-1.0.0", "a:p-2.0.0"], ["a:p-3.0.0"]).Should().BeEmpty("one key cannot stand for two");
        TypeIds.Pair(["a:p-3.0.0"], ["a:p-1.0.0", "a:p-2.0.0"]).Should().BeEmpty("there is no telling which");
        // The older and the newer form of one capture's keys, where the document has two versions.
        TypeIds.Pair(["a:p-1.0.0", "a:p-2.0.0"], ["a:p", "a:p-2.0.0"]).Should().BeEquivalentTo(
            new Dictionary<string, string> { ["a:p-1.0.0"] = "a:p", ["a:p-2.0.0"] = "a:p-2.0.0" });
    }

    [Fact]
    public void A_key_that_is_not_an_id_has_no_version() => TypeIds.Pair(["Paint-1.0.0"], ["Paint-1.0.1"]).Should().BeEmpty();
}
