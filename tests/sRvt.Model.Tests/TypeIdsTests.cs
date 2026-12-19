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
