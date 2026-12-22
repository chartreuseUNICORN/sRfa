using System.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>Print settings are left out of a capture of every element, and the coverage says why.</summary>
public class PrintSettingExclusionTests
{
    private const string PrintSetting = "Autodesk.Revit.DB.PrintSetting";

    [Fact]
    public void The_wide_manifest_leaves_out_print_settings_and_only_those()
    {
        var rule = ScopeManifest.LoadWide().Excluded!.Find(e => e.Matches(PrintSetting, () => false));

        rule.Should().NotBeNull();
        rule!.Area.Should().Be("print settings");
        rule.Reason.Should().StartWith("Reading one asks the printer");
        rule.Matches(PrintSetting, () => true).Should().BeTrue("print settings have no category, but the rule does not depend on one");
        ScopeManifest.LoadWide().Excluded!.Find(e => e.Matches("Autodesk.Revit.DB.ViewSheetSetting", () => false)).Should().BeNull();
        ScopeManifest.LoadWide().Excluded!.Find(e => e.Matches("Autodesk.Revit.DB.Wall", () => true)).Should().BeNull();
    }

    [Fact]
    public void The_coverage_of_a_wide_capture_names_print_settings_with_the_reason()
    {
        var manifest = ScopeManifest.LoadWide();

        var area = CoverageCount.Areas(manifest, new System.Collections.Generic.Dictionary<string, System.Collections.Generic.SortedSet<string>>(), [])
            .Single(a => a.Area == "print settings");

        area.Reason.Should().Be("Reading one asks the printer and takes seconds, and it is how one office prints, not design data.");
    }

    [Fact]
    public void The_default_manifest_does_not_reach_print_settings()
    {
        var manifest = ScopeManifest.LoadDefault();

        manifest.Roots.Should().NotContain(r => r.Source == ScopeSources.Elements || r.Class == "PrintSetting");
        manifest.Excluded.Should().BeNullOrEmpty();
    }
}
