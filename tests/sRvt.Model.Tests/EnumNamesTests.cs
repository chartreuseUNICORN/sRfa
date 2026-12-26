using System;

namespace sRvt.Model.Tests
{
    /// <summary>
    /// <see cref="EnumNames"/>: pinned names win, single names pass through, unpinned aliases take
    /// the ordinal-smallest name whatever the declaration order. The Revit enums are stood in for
    /// by same-named test enums (this assembly is Revit-free, so the table keys on full type names).
    /// </summary>
    public class EnumNamesTests
    {
        private enum Aliased
        {
            Zeta = 1,
            Alpha = 1,
            Mid = 1,
            Single = 2
        }

        [Flags]
        private enum Flags
        {
            A = 1,
            B = 2
        }

        [Fact]
        public void An_unpinned_alias_group_takes_the_ordinal_smallest_name()
        {
            EnumNames.Canonical(typeof(Aliased), 1).Should().Be("Alpha");
            EnumNames.Canonical(Aliased.Zeta).Should().Be("Alpha");
        }

        [Fact]
        public void A_single_name_is_written_as_is()
        {
            EnumNames.Canonical(Aliased.Single).Should().Be("Single");
        }

        [Fact]
        public void An_undefined_value_is_null_by_value_and_ToString_boxed()
        {
            EnumNames.Canonical(typeof(Aliased), 99).Should().BeNull();
            EnumNames.Canonical(Flags.A | Flags.B).Should().Be((Flags.A | Flags.B).ToString());
        }

        [Fact]
        public void A_pinned_name_wins_over_the_ordinal_rule()
        {
            // FAMILY_WIDTH_PARAM and CASEWORK_WIDTH sort before DOOR_WIDTH.
            EnumNames.Canonical(typeof(Autodesk.Revit.DB.BuiltInParameter), -1001301).Should().Be("DOOR_WIDTH");
            EnumNames.Canonical(Autodesk.Revit.DB.BuiltInParameter.ALL_MODEL_TYPE_NAME).Should().Be("SYMBOL_NAME_PARAM");
        }

        [Fact]
        public void A_pin_the_running_enum_does_not_define_falls_back_to_the_ordinal_rule()
        {
            // The table pins -1001300 to GENERIC_HEIGHT, which this stand-in does not define.
            EnumNames.Canonical(typeof(Autodesk.Revit.DB.BuiltInParameter), -1001300).Should().Be("CASEWORK_HEIGHT");
        }

        [Fact]
        public void A_name_of_another_release_is_read_as_the_value_it_has_here()
        {
            var type = typeof(Autodesk.Revit.DB.BuiltInParameter);

            EnumNames.Parse(type, "UNIFORMAT_CODE").Should().Be(Autodesk.Revit.DB.BuiltInParameter.ASSEMBLY_CODE, "an older capture has the old name");
            EnumNames.Parse(type, "HOSTED").Should().Be(Autodesk.Revit.DB.BuiltInParameter.Hosted, "a newer capture has the new name");
            EnumNames.Parse(type, "ASSEMBLY_CODE").Should().Be(Autodesk.Revit.DB.BuiltInParameter.ASSEMBLY_CODE);
        }

        [Theory]
        [InlineData("NO_SUCH_NAME")]
        [InlineData("OMNICLASS_CODE")] // Renamed, but this stand-in does not have the value.
        public void A_name_without_a_value_here_is_refused(string name)
        {
            var act = () => EnumNames.Parse(typeof(Autodesk.Revit.DB.BuiltInParameter), name);

            act.Should().Throw<ArgumentException>();
        }

        [Theory]
        [InlineData("UNIFORMAT_CODE", "ASSEMBLY_CODE", true)]
        [InlineData("ASSEMBLY_CODE", "ASSEMBLY_CODE", true)]
        [InlineData("NOT_RENAMED", "NOT_RENAMED", true)]
        [InlineData("UNIFORMAT_CODE", "ASSEMBLY_DESCRIPTION", false)]
        [InlineData("NOT_RENAMED", "NOR_THIS", false)]
        [InlineData(null, "ASSEMBLY_CODE", false)]
        public void Two_names_of_one_built_in_parameter_are_the_same(string? a, string? b, bool same)
        {
            EnumNames.SameBuiltInParameter(a, b).Should().Be(same);
            EnumNames.SameBuiltInParameter(b, a).Should().Be(same);
        }

        [Fact]
        public void Every_pin_is_an_identifier()
        {
            foreach (var type in EnumNames.PreferredNames)
            foreach (var pin in type.Value)
                BuiltInRefs.IsBuiltIn(BuiltInRefs.Parameter(pin.Value)).Should().BeTrue($"{type.Key} {pin.Key} = {pin.Value}");
        }
    }
}

namespace Autodesk.Revit.DB
{
    /// <summary>Stand-in for the Revit enum, with aliases declared so ToString's choice is not the pin.</summary>
    public enum BuiltInParameter : long
    {
        FAMILY_WIDTH_PARAM = -1001301,
        CASEWORK_WIDTH = -1001301,
        DOOR_WIDTH = -1001301,
        WINDOW_WIDTH = -1001301,
        ALL_MODEL_TYPE_NAME = -1002001,
        SYMBOL_NAME_PARAM = -1002001,
        FURNITURE_HEIGHT = -1001300,
        CASEWORK_HEIGHT = -1001300,
        Hosted = -1001121,
        ASSEMBLY_CODE = -1002500
    }
}
