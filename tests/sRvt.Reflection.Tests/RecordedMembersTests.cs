using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using sRvt.Capture.Project;

namespace sRvt.Reflection.Tests;

/// <summary>
/// Every member a capture can record that may hold a path, a GUID, a person, a place or a position has
/// to be sorted: a redaction rule, a reason it holds nothing of the kind, or a place in the list of
/// docs/REDACTION.md that says it stays. So a method added to a manifest or a descriptor, or a property
/// of a new Revit release, fails here until someone decides.
/// </summary>
/// <remarks>
/// The documentation of the API gives no type for a property, so properties are picked by their name and
/// description. One that says nothing of what it holds is not found. Methods the manifests or the
/// descriptors name are all sorted, whatever they are called.
/// </remarks>
public class RecordedMembersTests
{
    private const string Db = "Autodesk.Revit.DB.";

    private static readonly Regex SuspectName = new(
        "Path|File|Folder|Directory|Guid|GUID|Url|URL|Uri|Urn|URN|Server|Author|Creator|Owner|User|Login|Client|Company"
        + "|Organi[sz]ation|Address|Latitude|Longitude|Geo(?!met)|EPSG|Place(?!ment)|City|Weather|TimeZone|Survey|Shared"
        + "|Information|InSession|Vendor|Manufacturer|Issued|Date(?!d)|Central|Region|Station|Project(?!ion|ed)|Building|Location",
        RegexOptions.CultureInvariant);

    private static readonly Regex SuspectSummary = new(
        @"\b(file ?names?|file paths?|full path|user ?names?|URL|URN|GUIDs?|email|geographic|survey point|shared coordinates?)\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>A yes or no, a count, or the id of an element: none can say who, where or which file.</summary>
    private static readonly Regex SaysLittle = new("^(Is|Has|Can|Allow|Include)(?![a-z])|Ids?$", RegexOptions.CultureInvariant);

    /// <summary>Namespaces of events, failures, identifiers and services, which no element leads to.</summary>
    private static readonly Regex OtherNamespace = new(
        @"^(BuiltIn\w*|Events|SpecTypeId|GroupTypeId|UnitTypeId|SymbolTypeId|ParameterTypeId|Macros|ExternalService|DirectContext3D|ForgeDM|Infrastructure|\w*Failures)\.",
        RegexOptions.CultureInvariant);

    /// <summary>
    /// What a program passes to a call or gets from a service, and what belongs to the application or to a
    /// file that is not open. Nothing a capture reads returns one.
    /// </summary>
    private static readonly HashSet<string> NotReached = new(StringComparer.Ordinal)
    {
        "ATFGBXMLExportOptions", "ATFImportOptions", "ATFTranslationServiceData", "ATFXMLImportOptions", "BaseImportOptions",
        "BasicFileInfo", "City", "ConfigurationReloadInfo", "DefinitionFile", "DocumentVersion", "DuctFittingAndAccessoryData",
        "ExportIFCCategoryInfo", "ExtensibleStorageFilter", "ExternalDefinition", "FamilyParameter", "Entity", "Field", "Schema", "ExternalDefinitionCreationOptions",
        "ExternalResourceBrowserData", "ExternalResourceSubFolder", "FDXExportOptions", "FabricationConfigurationInfo", "FabricationItemFolder",
        "FamilySizeTableErrorInfo", "IFCImportOptions", "IFCExportOptions", "ImageExportOptions", "ImagePlacementOptions", "ImageTypeOptions",
        "InCanvasControlData", "LinkConversionData", "LinkLoadContent", "MaterialNode", "ModelPathUtils", "NavisworksExportOptions", "OpenOptions",
        "PathOfTravelCalculationServerIds", "PathOfTravelCalculationServiceData", "PipeFittingAndAccessoryData", "PrintManager", "RelinquishOptions",
        "STEPExportOptions", "SaveAsOptions", "SiteInsertServiceData", "SpatialElementBoundaryOptions", "SynchronizeWithCentralOptions",
        "SystemsAnalysisOptions", "TessellatedShapeBuilder", "TransmissionData", "UpdaterInfo", "WorksetConfiguration", "WorksetPreview",
        "WorksharingSaveAsOptions", "WorksharingTooltipInfo"
    };

    /// <summary>
    /// What a reader puts into a ready-made value and neither the documentation nor a descriptor gives away: the
    /// members of an entity and its schema, which the walker never opens, and of a warning. And what a switch lifts.
    /// </summary>
    private static readonly string[] ReadyMade =
        ["Entity.Get", "Schema.GUID", "Schema.SchemaName", "Schema.VendorId", "FailureMessage.GetDescriptionText", "TableView.GetCellText", "View.GetElementOverrides"];

    /// <summary>Who declares a member, where the policy names the types that inherit it: a rule goes by the type at run time.</summary>
    private static readonly Dictionary<string, string[]> Heirs = new(StringComparer.Ordinal)
    {
        ["BaseExportOptions"] = ["DWGExportOptions", "DXFExportOptions", "DGNExportOptions"],
        ["ACADExportOptions"] = ["DWGExportOptions", "DXFExportOptions"],
        ["TableView"] = ["ViewSchedule", "PanelScheduleView"],
        ["ModelPath"] = ["ModelPath", "FilePath", "ServerPath", "CloudPath"]
    };

    /// <summary>An enum, a yes or no, a size, an id, or an object whose own members are sorted.</summary>
    private static readonly string[] Harmless =
    [
        "ACADExportOptions.FileVersion", "ACADExportOptions.SharedCoords",
        "AssetProperty.GetAllConnectedProperties",
        "AssetPropertyFloatArray.GetValue",
        "BasePoint.Clipped",
        "BoundaryConditions.GetBoundaryConditionsType",
        "Category.GetGraphicsStyle", "Category.GetLineWeight",
        "CloudPath.DefaultRegion",
        "CompoundStructure.GetFirstCoreLayerIndex", "CompoundStructure.GetLastCoreLayerIndex",
        "Connector.AllRefs", "Connector.Owner",
        "ContourSetting.GetContourSettingItems",
        "CoordinationModelLinkData.FileSize",
        "Curve.GetEndParameter",
        "DGNExportOptions.FileVersion",
        "DatumPlane.GetDatumExtentTypeInView",
        "DefaultDivideSettings.PathDistance", "DefaultDivideSettings.PathLayout", "DefaultDivideSettings.PathMeasurementType", "DefaultDivideSettings.PathNumber",
        "Definition.GetDataType",
        "DirectShapeType.UserAssignability",
        "DisplacementPath.PathStyle",
        "DividedPath.TotalPathLength",
        "Document.ActiveProjectLocation", "Document.ParameterBindings",
        "DuctSettings.GetPressLossCalculationServerInfo", "DuctSettings.GetSpecificFittingAngles",
        "ElectricalSetting.CircuitPathOffset", "ElectricalSetting.GetSpecificFittingAngles",
        "ElectricalSystem.CircuitPathMode", "ElectricalSystem.PathOffset",
        "Element.GetEntity", "Element.GetExternalFileReference", "Element.GetExternalResourceReferences", "Element.GetExternalResourceReferencesExpanded",
        "ElementParameterFilter.GetRules",
        "EnergyDataSettings.BuildingConstructionClass", "EnergyDataSettings.BuildingEnvelopeDeterminationMethod", "EnergyDataSettings.BuildingHVACSystem", "EnergyDataSettings.BuildingOperatingSchedule", "EnergyDataSettings.BuildingType", "EnergyDataSettings.ProjectPhase", "EnergyDataSettings.ProjectReportType",
        "ExternalFileReference.ExternalFileReferenceType", "ExternalFileReference.GetLinkedFileStatus", "ExternalFileReference.GetPath", "ExternalFileReference.PathType",
        "FabricArea.FabricLocation",
        "FabricSheet.BentFabricStraightWiresLocation", "FabricSheet.FabricLocation",
        "FabricSheetType.GetReinforcementRoundingManager",
        "FilterRule.GetRuleParameter",
        "Form.PathCurveCount",
        "GlobalParameter.GetAffectedElements", "GlobalParameter.GetLabeledDimensions",
        "GuidEnum.Guid",
        "IFCParameterTemplate.ExportUserDefinedPropertySets",
        "ImageType.PathType",
        "IndependentTag.GetTaggedReferences",
        "MEPCalculationServerInfo.PipeUseDefinitionOnTypeGUID",
        "ModelPath.CloudPath", "ModelPath.ServerPath",
        "Panel.FindHostPanel",
        "PanelScheduleSheetInstance.GetSchedule",
        "PanelScheduleView.GetPanel", "PanelScheduleView.GetTemplate",
        "Parameter.UserModifiable",
        "ParameterElement.GetDefinition",
        "PathReinforcement.PathReinforcementType",
        "PhaseFilter.GetPhaseStatusPresentation",
        "PipeSettings.GetFlowConvertionServerInfo", "PipeSettings.GetSpecificFittingAngles",
        "PlanViewRange.GetOffset",
        "PrintParameters.UserDefinedMarginX", "PrintParameters.UserDefinedMarginY",
        "PrintSetup.InSession",
        "ProjectLocation.GetSiteLocation",
        "Railing.GetHandRails",
        "Rebar.GetFreeFormAccessor", "Rebar.GetShapeDrivenAccessor",
        "RebarBarType.GetReinforcementRoundingManager",
        "RebarFreeFormAccessor.GetUpdatingSharedParameters",
        "RebarShape.GetMultiplanarDefinition", "RebarShape.GetRebarShapeDefinition",
        "RebarShapeDefinition.GetParameters",
        "RebarShapeDefinitionByArc.GetConstraints",
        "RebarSplice.SpliceDirParallelToDistribPath",
        "ReinforcementSettings.GetFabricRoundingManager", "ReinforcementSettings.GetRebarRoundingManager",
        "RenderingSettings.UsesRegionRendering",
        "Revision.Issued",
        "RevitLinkType.PathType",
        "RoutingPreferenceManager.GetRule", "RoutingPreferenceRule.GetCriterion",
        "ScheduleDefinition.GetField",
        "ScheduleFilter.GetDoubleValue", "ScheduleFilter.GetElementIdValue", "ScheduleFilter.GetIntegerValue",
        "SchemaCommon.VersionGUID",
        "Segment.GetSizes",
        "Sketch.GetAllElements",
        "Stairs.GetAssociatedRailings", "Stairs.GetStairsLandings", "Stairs.GetStairsRuns", "Stairs.GetStairsSupports",
        "StairsLanding.GetAllSupports", "StairsLanding.GetConnections",
        "StairsPath.StairsPathOffset",
        "StairsPathType.StairsPathDirection",
        "StairsRun.GetAllSupports", "StairsRun.GetConnections", "StairsRun.GetLeftSupports", "StairsRun.GetRightSupports", "StairsRun.LocationLineJustification",
        "StructuralSectionHotRolled.FlangeThicknessLocation", "StructuralSectionHotRolled.WebThicknessLocation",
        "StructuralSettings.BoundaryConditionFamilySymbolUserDefined",
        "Sweep.PathSketch",
        "SweptBlend.PathSketch",
        "ToposolidType.GetContourSetting",
        "Units.GetFormatOptions",
        "View.GetCategoryHidden", "View.GetCategoryOverrides", "View.GetCropRegionShapeManager", "View.GetElementOverrides", "View.GetFilterOverrides",
        "View.GetFilterVisibility", "View.GetIsFilterEnabled", "View.GetLinkOverrides", "View.GetOrderedFilters", "View.GetWorksetVisibility",
        "View3D.ProjectGridsOnSectionBox",
        "ViewCropRegionShapeManager.GetSplitRegionMaximum", "ViewCropRegionShapeManager.GetSplitRegionMinimum",
        "ViewCropRegionShapeManager.GetSplitRegionOffset", "ViewCropRegionShapeManager.NumberOfSplitRegions",
        "ViewSheet.GetAllPlacedViews", "ViewSheet.GetAllViewports",
        "ViewSheetSetting.InSession",
        "Viewport.GetBoxOutline",
        "WallSweep.GetWallSweepInfo",
        "Wire.GetMEPSystems",
    ];

    /// <summary>As in docs/REDACTION.md.</summary>
    private static List<string> LeftIn()
    {
        var text = File.ReadAllText(Path.Combine(Metadata("RepositoryRoot"), "docs", "REDACTION.md"));
        const string heading = "### Members that can hold such data and stay";
        var start = text.IndexOf(heading, StringComparison.Ordinal);
        start.Should().BeGreaterThan(0);
        var end = text.IndexOf("\n## ", start, StringComparison.Ordinal);
        return Regex.Matches(text.Substring(start, end - start), "`([A-Za-z0-9]+\\.[A-Za-z0-9]+)`").Cast<Match>()
            .Select(m => m.Groups[1].Value).ToList();
    }

    private static string Metadata(string key) =>
        typeof(RecordedMembersTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == key).Value!;

    [Fact]
    public void Every_recorded_member_that_may_hold_such_data_is_sorted_once()
    {
        var rules = new HashSet<string>(
            RedactionPolicy.LoadDefault().Rules.Where(r => r.Class is not null).Select(r => r.Class + "." + r.Member), StringComparer.Ordinal);
        bool HasRule(string member)
        {
            var dot = member.IndexOf('.');
            return (Heirs.TryGetValue(member.Substring(0, dot), out var heirs) ? heirs : [member.Substring(0, dot)])
                .All(type => rules.Contains(type + member.Substring(dot)));
        }

        var suspects = Suspects();
        var leftIn = LeftIn();

        suspects.Should().Contain(["ModelPath.CentralServerPath", "Instance.GetTransform", "Curve.GetEndPoint", "Element.BoundingBox"], "otherwise nothing was read");
        var unruled = suspects.Where(m => !HasRule(m)).ToList();
        string.Join(" ", unruled.Except(Harmless).Except(leftIn)).Should().BeEmpty(
            "each needs a rule in RedactionPolicy.json, a line here, or a place in docs/REDACTION.md");
        string.Join(" ", Harmless.Concat(leftIn).Except(unruled)).Should().BeEmpty("it has a rule now, or is not recorded");
        Harmless.Intersect(leftIn).Should().BeEmpty();
    }

    private static SortedSet<string> Suspects()
    {
        ScopeManifest[] manifests = [ScopeManifest.LoadDefault(), ScopeManifest.LoadWide()];
        var kept = new HashSet<string>(manifests.SelectMany(m => m.KeptMethods ?? []).Select(k => k.Member!), StringComparer.Ordinal);
        var denied = new HashSet<string>(
            manifests.SelectMany(m => (m.DeterminismDenyList ?? []).Concat((m.DeniedMembers ?? []).SelectMany(d => d.Members ?? []))),
            StringComparer.Ordinal);

        var descriptors = File.ReadAllText(Path.Combine(
            Metadata("RepositoryRoot"), "source", "sRvt.Capture.Project", "Descriptors", "Descriptors.cs"));
        // A member that nameof cannot name is a text, and its class is that of the descriptor.
        List<string> InDescriptors(string action) => Regex.Matches(descriptors, @"Member\((?:nameof\((\w+\.\w+)\)|""(\w+)"")\)\s*\." + action).Cast<Match>()
            .Select(m => m.Groups[1].Success
                ? m.Groups[1].Value
                : Regex.Match(descriptors.Substring(0, m.Index), @"class (\w+)Descriptor\b", RegexOptions.RightToLeft).Groups[1].Value + "." + m.Groups[2].Value)
            .ToList();
        denied.UnionWith(InDescriptors("Disable").Where(m => !m.StartsWith("Element.GetExternal", StringComparison.Ordinal)));

        var suspects = new SortedSet<string>(kept.Concat(InDescriptors("Resolve")), StringComparer.Ordinal);
        foreach (var file in Metadata("RevitApiDocs").Split(';'))
            suspects.UnionWith(SuspectsIn(file));
        suspects.ExceptWith(denied);
        suspects.UnionWith(ReadyMade);
        suspects.RemoveWhere(m => SaysLittle.IsMatch(m.Substring(m.IndexOf('.') + 1)));
        return suspects;
    }

    /// <summary>The walker reads a property without parameters, and a method without them that has a setter.</summary>
    private static IEnumerable<string> SuspectsIn(string documentation)
    {
        var members = XDocument.Load(documentation).Descendants("member")
            .Select(m => (Name: (string)m.Attribute("name")!, Summary: Regex.Replace(m.Element("summary")?.Value ?? "", @"\s+", " ")))
            .ToList();
        var methods = new HashSet<string>(members.Where(m => m.Name.StartsWith("M:", StringComparison.Ordinal))
            .Select(m => m.Name.Substring(2).Split('(')[0]), StringComparer.Ordinal);

        foreach (var (name, summary) in members)
        {
            if (name.IndexOf(Db, StringComparison.Ordinal) != 2 || name.Contains('(')) continue;

            var full = name.Substring(2);
            var type = full.Substring(0, full.LastIndexOf('.'));
            var member = full.Substring(type.Length + 1);
            var recorded = name[0] == 'P'
                           || (name[0] == 'M' && member.StartsWith("Get", StringComparison.Ordinal) && methods.Contains(type + ".Set" + member.Substring(3)));
            if (!recorded || OtherNamespace.IsMatch(full.Substring(Db.Length)) || SaysLittle.IsMatch(member)) continue;

            var simple = type.Substring(type.LastIndexOf('.') + 1);
            if (!NotReached.Contains(simple) && (SuspectName.IsMatch(member) || SuspectSummary.IsMatch(summary)))
                yield return simple + "." + member;
        }
    }
}
