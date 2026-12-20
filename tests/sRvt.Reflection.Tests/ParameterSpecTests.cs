using System;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using Autodesk.Revit.DB;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>Against stand-ins for the Revit members: which parameters of a real model have a spec, only Revit can show.</summary>
public class ParameterSpecTests
{
    private const string Length = "autodesk.spec.aec:length-2.0.0";

    private static string? Of(string typeId, StorageType storage = StorageType.Double) =>
        ParameterSpec.Of(new Definition(() => new ForgeTypeId(typeId)), storage);

    [Fact]
    public void A_double_has_the_id_of_its_spec_with_the_version() => Of(Length).Should().Be(Length);

    [Theory]
    [InlineData("")]
    [InlineData("not an id of spec.aec")]
    [InlineData("autodesk.revit.category.family:doors-1.0.0")]
    public void A_data_type_that_is_empty_or_not_measurable_is_not_recorded(string typeId) => Of(typeId).Should().BeNull();

    [Fact]
    public void Only_a_double_has_a_spec()
    {
        foreach (var storage in new[] { StorageType.Integer, StorageType.String, StorageType.ElementId, StorageType.None })
            Of(Length, storage).Should().BeNull();
    }

    /// <summary>
    /// RevitAPI.xml has the name of each spec and not its id, so this only shows that no name is a problem. The ids here are made from them.
    /// </summary>
    [Fact]
    public void Every_spec_the_api_names_has_a_name_that_an_id_can_have()
    {
        foreach (var file in typeof(ParameterSpecTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "RevitApiDocs").Value!.Split(';'))
        {
            const string prefix = "P:Autodesk.Revit.DB.SpecTypeId.";
            var names = XDocument.Load(file).Descendants("member").Select(m => (string)m.Attribute("name")!)
                .Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Select(n => n.Substring(prefix.Length)).ToList();

            names.Should().HaveCountGreaterThan(150);
            names.Select(n => $"autodesk.spec.aec:{char.ToLowerInvariant(n[0])}{n.Substring(1)}-2.0.0").Should().OnlyContain(id => TypeIds.IsWellFormed(id));
        }
    }

    [Fact]
    public void No_data_type_and_an_exception_are_not_recorded()
    {
        ParameterSpec.Of(new Definition(() => null), StorageType.Double).Should().BeNull();
        ParameterSpec.Of(new Definition(() => throw new InvalidOperationException()), StorageType.Double).Should().BeNull();
    }
}
