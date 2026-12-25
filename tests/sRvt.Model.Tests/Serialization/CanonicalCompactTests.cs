using System.Text;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

public class CanonicalCompactTests
{
    [Fact]
    public void Only_the_layout_changes() =>
        Encoding.UTF8.GetString(CanonicalJson.Compact(Encoding.UTF8.GetBytes("{\n  \"b\": [\n    1.50,\n    \"\u00e9 <&+'\"\n  ],\n  \"a\": null\n}\n")))
            .Should().Be("{\"b\":[1.50,\"\u00e9 <&+'\"],\"a\":null}");
}
