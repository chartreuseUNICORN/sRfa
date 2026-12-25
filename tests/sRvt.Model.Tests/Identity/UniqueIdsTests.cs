using sRvt.Identity;

namespace sRvt.Model.Tests.Identity;

public class UniqueIdsTests
{
    [Theory]
    [InlineData("11111111-2222-4333-8444-555555555555-00000137", 311L)]
    [InlineData("11111111-2222-4333-8444-555555555555-ffffffff", 4294967295L)]
    [InlineData("11111111-2222-4333-8444-555555555555-0000013g", null)]
    [InlineData("11111111-2222-4333-8444-55555555555g-00000137", null)]
    [InlineData("11111111-2222-4333-8444-555555555555", null)]
    [InlineData("Category:BuiltInCategory.OST_Lines/Dashed", null)]
    [InlineData("", null)]
    public void The_element_id_is_the_end_of_a_unique_id(string key, long? id)
    {
        UniqueIds.ElementId(key).Should().Be(id);
    }
}
