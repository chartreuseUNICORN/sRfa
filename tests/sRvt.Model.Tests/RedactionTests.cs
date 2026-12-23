using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Reflection;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>
/// <see cref="CaptureRedactor"/> and <see cref="RedactionPolicy"/>. The central check plants a
/// different value in every slot the checked-in policy names and looks for each one in the
/// serialized text, so a value that survives anywhere at all is found.
/// </summary>
public class RedactionTests
{
    private const string InfoId = "info";
    private const string OtherId = "other";

    // ---- every rule of the checked-in policy ----

    /// <summary>
    /// The slots, written out here and not read from the policy, so that removing a rule from
    /// RedactionPolicy.json fails <see cref="No_planted_value_survives"/>.
    /// </summary>
    private static readonly (string Class, string[] Members)[] MemberSlots =
    {
        ("ProjectInfo", new[]
        {
            "ClientName", "Author", "OrganizationName", "OrganizationDescription", "Name", "BuildingName", "Number",
            "IssueDate", "Status", "Address"
        }),
        ("Document", new[] { "Title", "CreationGUID" }),
        ("Workset", new[] { "Name" }),
        ("FailureMessage", new[] { "GetDescriptionText" }),
        ("Entity", new[] { "Get" }),
        ("Schema", new[] { "VendorId" }),
        ("ViewSchedule", new[] { "GetCellText" }),
        ("PanelScheduleView", new[] { "GetCellText" }),
        ("SiteLocation", new[]
        {
            "Elevation", "GeoCoordinateSystemDefinition", "GeoCoordinateSystemId", "GetCoordinateDescription",
            "GetEPSGCode", "GetGeolocationBase", "Latitude", "Longitude", "Name", "PlaceName", "TimeZone", "WeatherStationName"
        }),
        ("ProjectLocation", new[] { "Name", "GetTransform", "GetTotalTransform" }),
        ("BasePoint", new[] { "Position", "SharedPosition", "BoundingBox" }),
        ("InternalOrigin", new[] { "Position", "SharedPosition", "BoundingBox" }),
        ("Revision", new[] { "IssuedBy", "IssuedTo" }),
        ("SunAndShadowSettings", new[] { "Latitude", "Longitude", "TimeZone", "ProjectLocationName" }),
        ("RevitLinkType", new[] { "Name" }),
        ("RevitLinkInstance", new[] { "Name" }),
        ("CADLinkType", new[] { "Name" }),
        ("ImportInstance", new[] { "Name" }),
        ("ImageType", new[] { "Name", "Path" }),
        ("ImageInstance", new[] { "Name" }),
        ("PointCloudType", new[] { "Name", "GetPath", "Offset" }),
        ("PointCloudInstance", new[] { "Name" }),
        ("TopographyLinkType", new[] { "Name" }),
        ("ViewDisplayBackground", new[] { "ImagePath" }),
        ("EnergyDataSettings", new[] { "ReportsFolder" }),
        ("ViewSystemsAnalysisReport", new[] { "SystemsAnalysisWorkflowFile", "WeatherFile" }),
        ("DWGExportOptions", new[] { "HatchPatternsFileName", "LayerMapping", "LinetypesFileName" }),
        ("DXFExportOptions", new[] { "HatchPatternsFileName", "LayerMapping", "LinetypesFileName" }),
        ("DGNExportOptions", new[] { "HatchPatternsFileName", "LayerMapping", "SeedName" }),
        ("PDFExportOptions", new[] { "FileName" }),
        ("ImageBackgroundSettings", new[] { "FilePath" }),
        ("ExternalResourceReference", new[] { "GetReferenceInformation", "InSessionPath", "Version" }),
        ("ModelPath", new[] { "CentralServerPath", "GetFolderId", "GetModelGUID", "GetProjectGUID", "GetVersionUrn", "Region" }),
        ("FilePath", new[] { "CentralServerPath", "GetFolderId", "GetModelGUID", "GetProjectGUID", "GetVersionUrn", "Region" }),
        ("ServerPath", new[] { "CentralServerPath", "GetFolderId", "GetModelGUID", "GetProjectGUID", "GetVersionUrn", "Region" }),
        ("CloudPath", new[] { "CentralServerPath", "GetFolderId", "GetModelGUID", "GetProjectGUID", "GetVersionUrn", "Region" })
    };

    /// <summary>Classes whose nodes are named after what is removed, besides <see cref="FileBackedClasses"/>.</summary>
    private static readonly string[] PlaceClasses = { "ProjectLocation", "SiteLocation", "Document", "Workset" };

    private static readonly string[] FileBackedClasses =
    {
        "RevitLinkType", "RevitLinkInstance", "CADLinkType", "ImportInstance", "ImageType", "ImageInstance",
        "PointCloudType", "PointCloudInstance", "TopographyLinkType"
    };

    private static readonly string[] ParameterSlots =
    {
        "CLIENT_NAME", "PROJECT_AUTHOR", "EDITED_BY", "ELEM_PARTITION_PARAM",
        "PROJECT_REVISION_REVISION_ISSUED_BY", "PROJECT_REVISION_REVISION_ISSUED_TO",
        "REVISION_CLOUD_REVISION_ISSUED_BY", "REVISION_CLOUD_REVISION_ISSUED_TO",
        "SHEET_CURRENT_REVISION_ISSUED_BY", "SHEET_CURRENT_REVISION_ISSUED_TO",
        "SHEET_APPROVED_BY", "SHEET_CHECKED_BY", "SHEET_DESIGNED_BY", "SHEET_DRAWN_BY",
        "PROJECT_ORGANIZATION_NAME", "PROJECT_ORGANIZATION_DESCRIPTION",
        "PROJECT_NAME", "PROJECT_BUILDING_NAME", "PROJECT_NUMBER", "PROJECT_ISSUE_DATE", "PROJECT_STATUS",
        "SHEET_ISSUE_DATE", "IFC_PROJECT_GUID", "IFC_BUILDING_GUID", "IFC_SITE_GUID",
        "PROJECT_ADDRESS", "PROJECT_POSTAL_CODE", "GEO_LOCATION",
        "BASEPOINT_ANGLETON_PARAM", "BASEPOINT_EASTWEST_PARAM", "BASEPOINT_ELEVATION_PARAM",
        "BASEPOINT_LATITUDE_PARAM", "BASEPOINT_LONGITUDE_PARAM", "BASEPOINT_NORTHSOUTH_PARAM",
        "RVT_LINK_FILE_NAME_WITHOUT_EXT", "RVT_LINK_INSTANCE_NAME", "IMPORT_SYMBOL_NAME", "RASTER_SYMBOL_FILENAME",
        "POINTCLOUDINSTANCE_NAME", "TOPOGRAPHY_LINK_NAME", "TOPOGRAPHY_LINK_PATH", "SHEET_FILE_PATH",
        "SYSTEMS_ANALYSIS_REPORT_FOLDER", "MARKUPS_CREATOR", "IFC_ORGANIZATION", "RBS_PROJECT_LOCATION_PARAM",
        "SPOT_ELEV_BOT_VALUE", "SPOT_ELEV_LOWER_VALUE", "SPOT_ELEV_SINGLE_OR_UPPER_VALUE", "SPOT_ELEV_TOP_VALUE",
        "STRUCTURAL_ELEVATION_AT_BOTTOM_SURVEY", "STRUCTURAL_ELEVATION_AT_TOP_SURVEY"
    };

    /// <summary>A capture with a value in every covered slot, no two alike, and the list of them.</summary>
    private static DocumentCapture Planted(out List<string> planted)
    {
        var values = new List<string>();
        var next = 0;

        string Text()
        {
            var text = "planted" + (++next).ToString("D4", CultureInfo.InvariantCulture) + "x";
            values.Add(text);
            return text;
        }

        ValueNode Number()
        {
            var number = 7000000.5 + ++next;
            values.Add(number.ToString("R", CultureInfo.InvariantCulture));
            return ValueNode.FromDouble(number);
        }

        // Text and a number, inside an object, a list and a map: a covered slot goes with all it holds.
        ValueNode Nested() => ValueNode.FromObject("Autodesk.Revit.DB.Anything", new Dictionary<string, ValueNode>
        {
            ["Text"] = ValueNode.FromString(Text()),
            ["List"] = ValueNode.FromList([Number(), ValueNode.FromString(Text())], ordered: true),
            ["Map"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["key"] = Number() })
        });

        var capture = new DocumentCapture { Source = Text() };
        foreach (var (type, members) in MemberSlots)
        {
            var node = new Node { Class = "Autodesk.Revit.DB." + type, Name = PlaceClasses.Contains(type) || FileBackedClasses.Contains(type) ? Text() : type };
            foreach (var member in members)
                node.Members[member] = Nested();
            capture.Nodes["node-" + type] = node;

            // The same type met as a nested object instead of as a node.
            var inner = new Dictionary<string, ValueNode>();
            foreach (var member in members)
                inner[member] = ValueNode.FromString(Text());
            capture.Nodes["holds-" + type] = new Node
            {
                Class = "Autodesk.Revit.DB.Holder",
                Members =
                {
                    ["Items"] = ValueNode.FromList([ValueNode.FromObject("Autodesk.Revit.DB." + type, inner)], ordered: true)
                }
            };
        }

        var parameters = new Node { Class = "Autodesk.Revit.DB.Element" };
        foreach (var key in ParameterSlots)
        {
            parameters.Parameters.Add(Parameter(ParameterKinds.BuiltIn, key, ValueNode.FromString(Text()), Text()));
            parameters.Parameters.Add(Parameter(ParameterKinds.BuiltIn, key + "#2", Number(), Text()));
        }
        capture.Nodes["parameters"] = parameters;

        string AbsolutePath() => @"C:\Users\" + Text() + @"\wood.png";
        capture.Nodes["paths"] = new Node
        {
            Class = "Autodesk.Revit.DB.Material",
            Name = AbsolutePath(),
            Members =
            {
                ["Asset"] = ValueNode.FromObject("Asset", new Dictionary<string, ValueNode>
                {
                    ["Get"] = ValueNode.FromMap(new Dictionary<string, ValueNode>
                    {
                        ["bitmap"] = ValueNode.FromList([ValueNode.FromString(@"1\mats\a.png|" + AbsolutePath())], ordered: true)
                    })
                })
            },
            Parameters =
            {
                Parameter(ParameterKinds.Project, "Texture", ValueNode.FromString(AbsolutePath()), AbsolutePath()),
                Parameter(ParameterKinds.Project, "Shown", ValueNode.FromInteger(1), AbsolutePath())
            }
        };

        // Known by where they stand: no import node names the drawing, and no field holds the user.
        var drawing = Text() + ".dwg";
        capture.Nodes["Category:/" + drawing] = CategoryNode(drawing);
        capture.Nodes["view"] = new Node { Class = "Autodesk.Revit.DB.View3D", Name = "{3D - " + Text() + "}" };

        // Text in each place a shape can hold it, and a box and placement that say where a base point is.
        var shape = Shape(AbsolutePath(), AbsolutePath(), AbsolutePath());
        capture.Geometry[GeometryHasher.Shape(shape)] = shape;
        double Coordinate() => Number().AsDouble!.Value;
        PointDef Point() => GeometrySamples.P(Coordinate(), Coordinate(), Coordinate());
        foreach (var point in new[] { "node-BasePoint", "node-InternalOrigin" })
        {
            capture.Nodes[point].Geometry = new NodeGeometry
            {
                Shapes = { Placed(GeometryHasher.Shape(shape), Point()) },
                Box = new BoxDef { Min = Point(), Max = Point() }
            };
        }
        capture.Scope = new CaptureScope
        {
            AllElements = true, Geometry = GeometryLevels.Full,
            Selection = new ScopeSelection
            {
                Classes = new List<string> { AbsolutePath() }, Categories = new List<string> { AbsolutePath() },
                Views = new List<string> { AbsolutePath() }, UniqueIds = new List<string> { AbsolutePath() }
            }
        };
        capture.Warnings.Add("could not read " + AbsolutePath());

        planted = values;
        return capture;
    }

    private static ParameterEntry Parameter(string kind, string key, ValueNode value, string? display = null) =>
        new() { Kind = kind, Key = key, StorageType = "String", Value = value, Display = display };

    private static List<string> Survivors(DocumentCapture redacted, List<string> planted)
    {
        var text = CanonicalJson.Serialize(redacted);
        return planted.Where(value => text.Contains(value, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    [Fact]
    public void No_planted_value_survives()
    {
        var capture = Planted(out var planted);
        Survivors(capture, planted).Should().Equal(planted, "otherwise the search proves nothing");

        var redacted = CaptureRedactor.Redact(capture);

        Survivors(redacted, planted).Should().BeEmpty();
        DocumentCaptureValidator.Validate(redacted, CanonicalJson.Serialize(redacted)).Should().BeEmpty();
    }

    public static IEnumerable<object[]> RuleIndexes() =>
        Enumerable.Range(0, RedactionPolicy.LoadDefault().Rules.Count).Select(i => new object[] { i });

    /// <summary>Every rule does something no other rule does, and a rule added without a planted slot fails here.</summary>
    [Theory]
    [MemberData(nameof(RuleIndexes))]
    public void Without_any_one_rule_a_planted_value_survives(int index)
    {
        var policy = RedactionPolicy.LoadDefault();
        policy.Rules.RemoveAt(index);
        var capture = Planted(out var planted);

        Survivors(CaptureRedactor.Redact(capture, policy), planted).Should().NotBeEmpty();
    }

    // ---- what the mark looks like ----

    [Fact]
    public void A_redacted_value_is_marked_in_every_kind_of_slot()
    {
        var capture = Info(("ClientName", "Contoso Holdings"));
        capture.Source = @"C:\jobs\tower.rvt";
        capture.Nodes[InfoId].Parameters.Add(
            Parameter(ParameterKinds.BuiltIn, "CLIENT_NAME", ValueNode.FromString("Contoso Holdings"), "Contoso Holdings"));
        capture.Nodes["site"] = new Node { Class = "Autodesk.Revit.DB.ProjectLocation", Name = "12 Main St", Stub = true };
        capture.Warnings.Add("errors: 0.");

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Source.Should().Be("redacted");
        redacted.Nodes["site"].Name.Should().Be("redacted");
        redacted.Nodes[InfoId].Members["ClientName"].Should().BeEquivalentTo(ValueNode.Denied("redacted"));
        var parameter = redacted.Nodes[InfoId].Parameters.Should().ContainSingle().Subject;
        parameter.Should().BeEquivalentTo(new ParameterEntry
        {
            Kind = ParameterKinds.BuiltIn, Key = "CLIENT_NAME", StorageType = "String", Value = ValueNode.Denied("redacted")
        });
        redacted.Warnings.Should().Equal(
            "errors: 0.", "redacted: client, location, organization, path, person, project");
    }

    [Fact]
    public void A_redacted_number_keeps_its_spec_and_the_capture_validates()
    {
        var capture = new DocumentCapture
        {
            Nodes =
            {
                [InfoId] = new Node
                {
                    Class = "Autodesk.Revit.DB.ProjectInfo",
                    Parameters = { new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "CLIENT_NAME", StorageType = "Double", Spec = "a.spec:length-1.0.0", Value = ValueNode.FromDouble(1) } }
                }
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        var parameter = redacted.Nodes[InfoId].Parameters.Single();
        (parameter.Value!.Reason, parameter.Spec).Should().Be(("redacted", "a.spec:length-1.0.0"));
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
    }

    [Theory]
    [InlineData(@"C:\Users\someone\secret.rvt")]
    [InlineData("free text")]
    public void A_spec_that_is_no_id_is_removed(string spec)
    {
        var parameter = new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "WIDTH", StorageType = "Double", Spec = spec, Value = ValueNode.FromDouble(1) };
        var capture = new DocumentCapture { Nodes = { ["w"] = new Node { Class = "Autodesk.Revit.DB.Wall", Parameters = { parameter } } } };

        var redacted = CaptureRedactor.Redact(capture);

        var left = redacted.Nodes["w"].Parameters.Single();
        (left.Spec, left.Value!.AsDouble).Should().Be((null, 1));
        CanonicalJson.Serialize(redacted).Should().NotContain("someone").And.NotContain("free text");
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
    }

    [Fact]
    public void A_blank_covered_slot_is_marked_like_a_filled_one()
    {
        var capture = Info(("ClientName", ""));
        capture.Nodes[InfoId].Members["Author"] = ValueNode.Null();

        var members = CaptureRedactor.Redact(capture).Nodes[InfoId].Members;

        members["ClientName"].Reason.Should().Be("redacted");
        members["Author"].Reason.Should().Be("redacted");
    }

    [Fact]
    public void A_slot_the_capture_denied_keeps_its_reason_unless_it_also_holds_a_value()
    {
        var capture = Info();
        capture.Nodes[InfoId].Members["ClientName"] = ValueNode.Denied(ValueReasons.Disabled);
        capture.Nodes[InfoId].Members["Author"] =
            new ValueNode { Kind = ValueKinds.Denied, Reason = ValueReasons.Disabled, AsString = "Ada Example" };

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Nodes[InfoId].Members["ClientName"].Reason.Should().Be(ValueReasons.Disabled);
        redacted.Nodes[InfoId].Members["Author"].Should().BeEquivalentTo(ValueNode.Denied("redacted"));
    }

    [Fact]
    public void The_input_is_not_changed()
    {
        var capture = Planted(out _);
        var before = CanonicalJson.Serialize(capture);

        CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(capture).Should().Be(before);
    }

    /// <summary>The sample has nothing the policy names but its source, so everything else comes through as it was.</summary>
    [Fact]
    public void Data_no_rule_names_is_untouched()
    {
        var redacted = CaptureRedactor.Redact(SampleCapture.Populated());

        redacted.Source = SampleCapture.Populated().Source;
        redacted.Warnings.RemoveAt(redacted.Warnings.Count - 1);
        CanonicalJson.Serialize(redacted).Should().Be(CanonicalJson.Serialize(SampleCapture.Populated()));
    }

    // ---- repeated runs and categories ----

    [Fact]
    public void Redacting_twice_gives_identical_bytes()
    {
        var capture = Planted(out _);
        capture.Nodes[OtherId] = new Node { Class = "X", Name = "planted0002x" };
        var once = CaptureRedactor.Redact(capture);

        var twice = CaptureRedactor.Redact(DocumentCaptureFile.Parse(CanonicalJson.Serialize(once)));

        CanonicalJson.Serialize(twice).Should().Be(CanonicalJson.Serialize(once));
    }

    [Fact]
    public void Only_the_chosen_categories_are_redacted()
    {
        var capture = Info(("ClientName", "Contoso Holdings"), ("Author", "Ada Example"));
        capture.Source = "tower";

        var redacted = CaptureRedactor.Redact(capture, categories: new[] { "client" });

        redacted.Nodes[InfoId].Members["ClientName"].Reason.Should().Be("redacted");
        redacted.Nodes[InfoId].Members["Author"].AsString.Should().Be("Ada Example");
        redacted.Source.Should().Be("tower");
        redacted.Warnings.Should().Equal("redacted: client");
    }

    [Fact]
    public void A_later_run_adds_its_categories_to_the_one_entry()
    {
        var capture = Info(("ClientName", "Contoso Holdings"));

        var person = CaptureRedactor.Redact(capture, categories: new[] { "person" });
        var both = CaptureRedactor.Redact(person, categories: new[] { "client" });

        both.Warnings.Should().Equal("redacted: client, person");
    }

    [Fact]
    public void A_category_without_a_rule_or_an_empty_choice_is_refused()
    {
        // Recording a category nothing was done for would be a false assurance.
        Action unknown = () => CaptureRedactor.Redact(new DocumentCapture(), categories: new[] { "clients" });
        Action ruleless = () => CaptureRedactor.Redact(
            new DocumentCapture(), Policy("\"category\":\"client\",\"action\":\"drop\",\"envelope\":\"source\""), new[] { "person" });
        Action none = () => CaptureRedactor.Redact(new DocumentCapture(), categories: Array.Empty<string>());

        unknown.Should().Throw<ArgumentException>().WithMessage("*'clients'*");
        ruleless.Should().Throw<ArgumentException>().WithMessage("*'person'*");
        none.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Another_kind_or_schema_version_is_refused()
    {
        Action kind = () => CaptureRedactor.Redact(new DocumentCapture { Kind = "drawing" });
        Action schema = () => CaptureRedactor.Redact(new DocumentCapture { SchemaVersion = 99 });

        kind.Should().Throw<NotSupportedException>();
        schema.Should().Throw<NotSupportedException>();
    }

    // ---- the sweep ----

    [Fact]
    public void A_removed_value_is_removed_wherever_it_is_the_whole_text()
    {
        var capture = Info(("ClientName", "Contoso Holdings"));
        capture.Nodes["a node before it"] = new Node
        {
            Class = "Autodesk.Revit.DB.Material",
            Name = "contoso holdings ",
            Members = { ["Names"] = ValueNode.FromList([ValueNode.FromString("CONTOSO HOLDINGS")], ordered: true) },
            Parameters =
            {
                Parameter(ParameterKinds.Project, "Owner", ValueNode.FromString("Contoso Holdings"), "Contoso Holdings"),
                Parameter(ParameterKinds.Project, "Key", ValueNode.FromInteger(4), "Contoso Holdings")
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(redacted).Should().NotContainEquivalentOf("contoso");
        redacted.Nodes["a node before it"].Parameters[1].Value!.AsInteger.Should().Be(4, "only its display repeated the value");
    }

    [Fact]
    public void The_sweep_leaves_partial_matches_and_structure_alone()
    {
        var capture = Info(("ClientName", "Steel"), ("Status", "Approved"), ("Author", "JS"), ("Number", "Project Number"));
        capture.Nodes[OtherId] = new Node
        {
            Class = "Vendor.Steel",
            Name = "Steel - Galvanized",
            Members =
            {
                ["Steel"] = ValueNode.FromEnum("Vendor.Steel", "Steel"),
                ["Object"] = ValueNode.FromObject("Steel", new Dictionary<string, ValueNode>()),
                ["Map"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["Steel"] = ValueNode.FromTypeId("Steel") }),
                ["State"] = ValueNode.FromString("Approved"),
                ["Code"] = ValueNode.FromString("JS"),
                ["Label"] = ValueNode.FromString("Project Number")
            }
        };
        var before = CanonicalJson.Serialize(capture.Nodes[OtherId]);

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(redacted.Nodes[OtherId]).Should().Be(before);
    }

    [Fact]
    public void A_removed_value_is_cut_out_of_the_source_and_the_warnings()
    {
        var capture = Info(("ClientName", "Contoso"));
        capture.Source = "Contoso_Tower";
        capture.Warnings.Add("read Contoso twice (contoso).");

        var redacted = CaptureRedactor.Redact(capture, categories: new[] { "client" });

        redacted.Source.Should().Be("redacted_Tower");
        redacted.Warnings.Should().Equal("read redacted twice (redacted).", "redacted: client");
    }

    /// <summary>Prose is cut wherever the value occurs, API names included: losing part of a warning is better than leaking.</summary>
    [Theory]
    [InlineData("opened Zephyrco.rvt")]
    [InlineData("Zephyrco_Tower failed")]
    [InlineData("Zephyrco.Tower linked")]
    [InlineData("myZEPHYRCOtower")]
    [InlineData("omitted: Zephyrco.Revit.DB.Element.Dispose")]
    public void A_removed_value_is_cut_out_of_a_warning_whatever_touches_it(string warning)
    {
        var capture = Info(("ClientName", "Zephyrco"));
        capture.Warnings.Add(warning);

        CaptureRedactor.Redact(capture).Warnings[0].Should().NotContainEquivalentOf("zephyrco").And.Contain("redacted");
    }

    [Theory]
    [InlineData("Line One\r\nLine Two", "Line One\r\nLine Two")]
    [InlineData("Line One\r\nLine Two", "Line One\nLine Two")]
    [InlineData("Line One\nLine Two", "Line One\r\nLine Two")]
    [InlineData("Line One\rLine Two", "Line One Line Two")]
    public void Line_endings_do_not_hide_a_removed_value(string address, string repeated)
    {
        var capture = Info(("Address", address));
        capture.Source = "at " + repeated;
        capture.Warnings.Add("at " + repeated + " now");
        capture.Nodes[OtherId] = new Node { Name = repeated };

        var redacted = CaptureRedactor.Redact(capture, categories: new[] { "location" });

        redacted.Warnings[0].Should().Be("at redacted now");
        redacted.Source.Should().Be("at redacted");
        if (repeated.IndexOf('\n') >= 0)
            redacted.Nodes[OtherId].Name.Should().Be("redacted");
    }

    [Fact]
    public void A_short_removed_value_is_cut_out_of_prose_as_a_whole_word()
    {
        var capture = Info(("Author", "JS"), ("ClientName", "-"));
        capture.Source = "JS_tower";
        capture.Warnings.Add("edited by js, not by JSmith - ok");

        var redacted = CaptureRedactor.Redact(capture, categories: new[] { "person", "client" });

        redacted.Source.Should().Be("redacted_tower");
        redacted.Warnings[0].Should().Be("edited by redacted, not by JSmith - ok");
    }

    [Fact]
    public void Overlapping_removed_values_are_cut_out_together()
    {
        var capture = Info(("OrganizationName", "Acme Tower"), ("BuildingName", "Tower North"), ("ClientName", "anna"));
        capture.Source = "Acme Tower North.rvt";
        capture.Warnings.Add("Acme Tower North; tower northern; annanna");

        var redacted = CaptureRedactor.Redact(capture, categories: new[] { "organization", "project", "client" });

        redacted.Source.Should().Be("redacted.rvt");
        redacted.Warnings[0].Should().Be("redacted; redactedern; redacted");
    }

    /// <summary>
    /// The entry that names the categories is plain text, and any file can contain it. It must not
    /// stop anything from being redacted, nor be repeated when it is not true.
    /// </summary>
    [Theory]
    [InlineData("redacted: person")]
    [InlineData("redacted: client, person")]
    public void A_claim_the_file_does_not_bear_out_is_not_repeated(string claim)
    {
        var capture = Info(("ClientName", "Contoso"), ("Author", "Ada Example"));
        capture.Warnings.Add(claim);

        var client = CaptureRedactor.Redact(capture, categories: new[] { "client" });
        var person = CaptureRedactor.Redact(capture, categories: new[] { "person" });
        var all = CaptureRedactor.Redact(capture);

        client.Warnings.Should().Equal("redacted", "redacted: client");
        CanonicalJson.Serialize(CaptureRedactor.Redact(client, categories: new[] { "client" }))
            .Should().Be(CanonicalJson.Serialize(client));
        CanonicalJson.Serialize(person).Should().NotContain("Ada Example");
        person.Warnings[^1].Should().Be("redacted: person");
        CanonicalJson.Serialize(all).Should().NotContain("Ada Example").And.NotContain("Contoso");
        all.Warnings.Should().Equal("redacted: client, location, organization, path, person, project");
    }

    /// <summary>The entry that names the categories must not be confused with a warning that was cut to look like it.</summary>
    [Fact]
    public void A_cut_warning_is_never_read_as_the_list_of_categories()
    {
        var capture = Info(("ClientName", "Contoso"));
        capture.Warnings.Add("Contoso: person");

        var once = CaptureRedactor.Redact(capture, categories: new[] { "client" });
        var twice = CaptureRedactor.Redact(once, categories: new[] { "client" });

        once.Warnings.Should().Equal("redacted", "redacted: client");
        CanonicalJson.Serialize(twice).Should().Be(CanonicalJson.Serialize(once));
    }

    // ---- files the model links or imports ----

    /// <summary>One file name, in every place Revit repeats it on the link and on an instance of it.</summary>
    [Theory]
    [InlineData("RevitLinkType", "RevitLinkInstance", ".rvt")]
    [InlineData("RevitLinkType", "RevitLinkInstance", ".ifc.RVT")]
    [InlineData("RevitLinkType", "RevitLinkInstance", ".ifcxml.RVT")]
    [InlineData("RevitLinkType", "RevitLinkInstance", ".ifczip")]
    [InlineData("CADLinkType", "ImportInstance", ".ifcxml")]
    [InlineData("CADLinkType", "ImportInstance", ".dwg")]
    [InlineData("ImageType", "ImageInstance", ".png")]
    [InlineData("PointCloudType", "PointCloudInstance", ".rcp")]
    [InlineData("TopographyLinkType", "Toposurface", ".rvt")]
    public void A_linked_file_name_goes_from_the_link_and_its_instances(string type, string instance, string extension)
    {
        const string name = "Zephyrco Tower";
        var file = name + extension;
        var capture = new DocumentCapture { Source = "host" };
        capture.Nodes["type"] = new Node
        {
            Class = "Autodesk.Revit.DB." + type,
            Name = file,
            Members = { ["Name"] = ValueNode.FromString(file) },
            Parameters =
            {
                Parameter(ParameterKinds.BuiltIn, "SYMBOL_NAME_PARAM", ValueNode.FromString(file), file),
                Parameter(ParameterKinds.BuiltIn, "ALL_MODEL_TYPE_NAME", ValueNode.FromString(name), name)
            }
        };
        capture.Nodes["instance"] = new Node
        {
            Class = "Autodesk.Revit.DB." + instance,
            Name = file + " : 2 : location X",
            Members = { ["Name"] = ValueNode.FromString(file + " : 2 : location X") },
            Parameters = { Parameter(ParameterKinds.BuiltIn, "ELEM_TYPE_PARAM", ValueNode.Null(), "Linked Model: " + file) }
        };
        capture.Nodes["stub"] = new Node { Class = "Autodesk.Revit.DB." + type, Name = file, Stub = true };
        capture.Nodes["category"] = new Node { Class = "Autodesk.Revit.DB.Category", Name = file };
        capture.Warnings.Add("could not open " + name);

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(redacted).Should().NotContainEquivalentOf("zephyrco");
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
    }

    /// <summary>A link called Structural.rvt must not take every "Structural" in the model with it.</summary>
    [Fact]
    public void A_file_name_without_its_extension_is_not_swept_from_other_nodes()
    {
        var capture = new DocumentCapture();
        capture.Nodes["type"] = new Node { Class = "Autodesk.Revit.DB.RevitLinkType", Name = "Structural.rvt" };
        capture.Nodes[OtherId] = new Node { Name = "Structural", Members = { ["Class"] = ValueNode.FromString("Structural") } };

        var other = CaptureRedactor.Redact(capture).Nodes[OtherId];

        other.Name.Should().Be("Structural");
        other.Members["Class"].AsString.Should().Be("Structural");
    }

    /// <summary>A capture writes a reference into a link as a text, and keeps a stub of the link that nothing refers to.</summary>
    [Fact]
    public void The_text_for_a_link_loses_the_file_name_because_its_stub_has_it()
    {
        var capture = new DocumentCapture();
        capture.Nodes["link"] = new Node { Class = "Autodesk.Revit.DB.RevitLinkInstance", Name = "Acme Tower.rvt : 2 : location <Not Shared>", Stub = true, ElementId = 7 };
        capture.Nodes[OtherId] = new Node { Members = { ["Host"] = ValueNode.FromString("(7)Acme Tower.rvt : 2 : location <Not Shared> <RevitLinkInstance>") } };

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Nodes[OtherId].Members["Host"].AsString.Should().NotContain("Acme");
        redacted.Nodes["link"].Name.Should().NotContain("Acme");
        redacted.Nodes["link"].ElementId.Should().Be(7);
    }

    private const string Db = "Autodesk.Revit.DB.";

    /// <summary>What becomes of a text in a value, with its display string, when these nodes are in the capture too.</summary>
    private static ParameterEntry LinkTextIn(string text, params Node[] others)
    {
        var capture = new DocumentCapture();
        foreach (var other in others) capture.Nodes["other" + capture.Nodes.Count] = other;
        capture.Nodes[OtherId] = new Node { Parameters = { Parameter(ParameterKinds.Project, "Host", ValueNode.FromString(text), text) } };

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(CanonicalJson.Serialize(redacted));
        return redacted.Nodes[OtherId].Parameters[0];
    }

    private static void ShouldBeGone(ParameterEntry entry)
    {
        entry.Value!.Kind.Should().Be(ValueKinds.Denied);
        entry.Value.Reason.Should().Be("redacted");
        entry.Value.AsString.Should().BeNull();
        entry.Display.Should().BeNull();
    }

    [Theory]
    [InlineData("Contoso scan", "(1)Contoso scan <PointCloudInstance>")]
    [InlineData("Contoso scan", "(1)CONTOSO SCAN <DirectShape>")]
    [InlineData("Contoso scan : 2 : location X", "(1)Contoso scan : 2 : location X <DirectShape>")]
    [InlineData("Contoso (east) <old>", "(-1)Contoso (east) <old> <DirectShape>")]
    [InlineData("Contoso scan.rcp", "(1)Contoso scan <DirectShape>")]
    [InlineData("Contoso scan", "(1)Contoso scan : 2 : location X <DirectShape>")]
    [InlineData("East/Contoso | scan", "(1)East/Contoso | scan <DirectShape>")]
    public void A_file_name_without_its_extension_goes_from_the_text_for_a_link(string file, string text) =>
        ShouldBeGone(LinkTextIn(text, new Node { Class = Db + "PointCloudInstance", Name = file, Stub = true }));

    [Theory]
    [InlineData("Contoso Holdings", "(12)Contoso Holdings <Phase>")]
    [InlineData("Contoso <Holdings>", "(12)contoso <holdings> <Phase>")]
    [InlineData("Contoso (UK) : Holdings", "(12)Contoso (UK) : Holdings <Phase>")]
    public void A_removed_value_goes_from_a_link_text_when_it_is_the_whole_name(string client, string text) =>
        ShouldBeGone(LinkTextIn(text, Info(("ClientName", client)).Nodes[InfoId]));

    /// <summary>The user is known from the text alone: the view is in the linked file.</summary>
    [Fact]
    public void The_user_in_the_view_of_a_linked_file_goes_from_every_link_text()
    {
        var capture = new DocumentCapture();
        capture.Nodes[OtherId] = new Node
        {
            Members =
            {
                ["View"] = ValueNode.FromString("(7){3D - ada.example} <View3D>"),
                ["Phase"] = ValueNode.FromString("(8)ada.example <Phase>")
            }
        };

        var members = CaptureRedactor.Redact(capture).Nodes[OtherId].Members;

        members["View"].AsString.Should().Be("(7){3D - redacted} <View3D>");
        members["Phase"].Kind.Should().Be(ValueKinds.Denied);
    }

    /// <summary>The element is in the linked file, so no node here has the name. The rules say which classes.</summary>
    [Fact]
    public void Every_rule_on_a_node_name_holds_for_a_link_text_of_that_class()
    {
        var classes = RedactionPolicy.LoadDefault().Rules.Where(r => r.NodeName is not null).Select(r => r.NodeName!).ToList();
        classes.Should().Contain(FileBackedClasses.Concat(PlaceClasses));

        // The policy names this one by its member only.
        foreach (var name in classes.Append("ProjectInfo"))
        {
            ShouldBeGone(LinkTextIn($"(7)Contoso east <{name}>"));
            ShouldBeGone(LinkTextIn($"(7)Contoso : 2 <Not Shared> <{name}>"));
        }
    }

    [Fact]
    public void A_link_text_follows_the_chosen_categories_and_is_counted_under_its_own()
    {
        var capture = new DocumentCapture();
        capture.Nodes[OtherId] = new Node { Members = { ["Site"] = ValueNode.FromString("(7)Contoso east <ProjectLocation>") } };

        CaptureRedactor.Redact(capture, null, ["path"], out _).Nodes[OtherId].Members["Site"].AsString.Should().Contain("Contoso");
        CaptureRedactor.Redact(capture, null, ["location"], out var counts).Nodes[OtherId].Members["Site"].AsString.Should().BeNull();
        counts.ByCategory["location"].Should().Be(1);
        counts.Repeats.Should().Be(0);
    }

    [Fact]
    public void A_link_text_is_redacted_in_a_list_a_map_and_its_keys_a_name_and_a_warning()
    {
        const string text = "(7)Contoso scan <PointCloudInstance>";
        const string site = "(8)Contoso east <ProjectLocation>";
        var capture = new DocumentCapture { Warnings = { site, "could not open Contoso scan" } };
        capture.Nodes[OtherId] = new Node
        {
            Name = text,
            Members =
            {
                ["List"] = ValueNode.FromList([ValueNode.FromString(text), ValueNode.FromString("kept")], ordered: true),
                ["Map"] = ValueNode.FromMap(new Dictionary<string, ValueNode>
                {
                    [text] = ValueNode.FromInteger(1), [site] = ValueNode.FromInteger(2), ["kept"] = ValueNode.FromString(site),
                    ["(9)Level 1 <Level>"] = ValueNode.FromInteger(3)
                })
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        var json = CanonicalJson.Serialize(redacted);
        json.Should().NotContain("Contoso");
        var members = redacted.Nodes[OtherId].Members;
        members["List"].Items![1].AsString.Should().Be("kept");
        members["Map"].Entries!.Keys.Should().BeEquivalentTo("redacted", "redacted#2", "kept", "(9)Level 1 <Level>");
        redacted.Warnings.Should().Contain("could not open redacted");
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(json);
    }

    /// <summary>Only a text that as a whole has the form, and only a name that as a whole was removed.</summary>
    [Theory]
    [InlineData("(9)Level 1 <Level>")]
    [InlineData("(9)Structural plan <ViewPlan>")]
    [InlineData("(9)Walls/Structural <ViewPlan>")]
    [InlineData("(9) <link not loaded>")]
    [InlineData("(9) <Duct>")]
    [InlineData("Structural")]
    [InlineData("see (9)Structural <Phase>")]
    [InlineData("(a)Structural <Phase>")]
    [InlineData("(9)Structural <Phase> and more")]
    public void Any_other_text_stays_when_a_link_has_a_common_name(string text)
    {
        var entry = LinkTextIn(text, new Node { Class = Db + "RevitLinkType", Name = "Structural.rvt" });

        entry.Value!.AsString.Should().Be(text);
        entry.Display.Should().Be(text);
    }

    /// <summary>The name in a link text is not the node's own, so what else the node says stays.</summary>
    [Fact]
    public void The_name_in_a_link_text_does_not_widen_what_goes_from_its_node()
    {
        var capture = new DocumentCapture();
        capture.Nodes[OtherId] = new Node
        {
            Name = "Structural wall",
            Members = { ["Host"] = ValueNode.FromString("(7)Structural.rvt <RevitLinkType>"), ["Use"] = ValueNode.FromString("Structural") }
        };

        var node = CaptureRedactor.Redact(capture).Nodes[OtherId];

        node.Members["Host"].AsString.Should().BeNull();
        node.Members["Use"].AsString.Should().Be("Structural");
        node.Name.Should().Be("Structural wall");
    }

    /// <summary>The dot in "St.Marys" is part of the name: "St" alone identifies nothing and is everywhere.</summary>
    [Fact]
    public void A_dot_in_a_file_name_does_not_sweep_a_trivially_short_stem()
    {
        var capture = new DocumentCapture();
        capture.Nodes["type"] = new Node { Class = "Autodesk.Revit.DB.RevitLinkType", Name = "St.Marys.rvt" };
        capture.Warnings.Add("12 St James, see St.Marys");

        CaptureRedactor.Redact(capture).Warnings[0].Should().Be("12 St James, see redacted");
    }

    [Theory]
    [InlineData("1.png", "brick_1.png", false)]
    [InlineData("1.png", "brick.1.png", false)]
    [InlineData("1.png", "uses 1.PNG", true)]
    [InlineData("1.png", @"Mats\1.png", true)]
    [InlineData("Zephyr.png", "brick_Zephyr.png", true)]
    public void A_very_short_file_name_is_not_found_at_the_end_of_another(string file, string text, bool removed)
    {
        var capture = new DocumentCapture();
        capture.Nodes["image"] = new Node { Class = "Autodesk.Revit.DB.ImageType", Name = file };
        capture.Nodes[OtherId] = new Node { Name = text };

        CaptureRedactor.Redact(capture).Nodes[OtherId].Name.Should().Be(removed ? "redacted" : text);
    }

    // ---- paths ----

    [Theory]
    [InlineData(@"C:\Users\ada\wood.png", true)]
    [InlineData("d:/textures/wood.png", true)]
    [InlineData(@"1\mats\a.png|C:\Users\ada\wood.png", true)]
    [InlineData(@"\\server\share\wood.png", true)]
    [InlineData("//server/share/wood.png", true)]
    [InlineData("RSN://server/folder/tower.rvt", true)]
    [InlineData("BIM 360://Project/tower.rvt", true)]
    [InlineData("Autodesk Docs://Project/tower.rvt", true)]
    [InlineData("file:///home/ada/wood.png", true)]
    [InlineData(@"see path:\\srv\Users\ada", true)]
    [InlineData(@"<\\srv\share>", true)]
    [InlineData(@"see\\srv\share", true)]
    [InlineData(@"\Users\ada\a.png", true)]
    [InlineData(@"..\..\Users\ada\a.png", true)]
    [InlineData("/home/ada/a.png", true)]
    [InlineData(@"_C:\Users\ada", true)]
    [InlineData(@"%OneDrive%\a.png", true)]
    [InlineData(@"[\Jobs\x\y]", true)]
    [InlineData(@"{\Jobs\x\y}", true)]
    [InlineData(@"[\w]\[\d]", false)]
    [InlineData("A360://Project/tower.rvt", true)]
    [InlineData(@"1\\mats\\steelplt.png", false)]
    [InlineData("http://example.com/users/ada/", false)]
    [InlineData(@"Wood \ Metal \ Glass", false)]
    [InlineData(@"1\mats\steelplt.png", false)]
    [InlineData(@"Mats\Metal\external.dependency\a.jpg", false)]
    [InlineData("https://example.com/a", false)]
    [InlineData("Ratio: 1/2", false)]
    public void Only_absolute_paths_count_as_paths(string text, bool isPath)
    {
        var capture = new DocumentCapture();
        capture.Nodes[OtherId] = new Node { Members = { ["Value"] = ValueNode.FromString(text) } };

        var value = CaptureRedactor.Redact(capture).Nodes[OtherId].Members["Value"];

        value.Kind.Should().Be(isPath ? ValueKinds.Denied : ValueKinds.String);
    }

    [Fact]
    public void Paths_are_found_in_a_reason_a_type_name_and_a_type_id()
    {
        const string path = @"C:\Users\ada\a.png";
        var capture = Info();
        capture.Nodes[InfoId].Members["ClientName"] = ValueNode.Denied(path);
        capture.Nodes[OtherId] = new Node
        {
            Members =
            {
                ["Denied"] = ValueNode.Denied("missing " + path),
                ["Truncated"] = ValueNode.Truncated(path, 2),
                ["Error"] = ValueNode.Error("System.IO.IOException: " + path),
                ["Id"] = ValueNode.FromTypeId(path),
                ["Enum"] = ValueNode.FromEnum("Autodesk.Revit.DB.Anything", path)
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(redacted).Should().NotContain("ada");
        redacted.Nodes[OtherId].Members["Truncated"].Kind.Should().Be(ValueKinds.Truncated);
        redacted.Nodes[OtherId].Members["Truncated"].Count.Should().Be(2);
        redacted.Nodes[OtherId].Members["Error"].Kind.Should().Be(ValueKinds.Error);
    }

    /// <summary>The folder may be relative or start with a label (RevitAPI.xml), so no shape of path is asked for.</summary>
    [Theory]
    [InlineData(@"C:\Users\ada\Reports")]
    [InlineData(@".\Contoso\Reports")]
    [InlineData("Contoso")]
    public void The_folder_of_the_energy_reports_goes_whatever_it_looks_like(string folder)
    {
        var capture = Info();
        capture.Nodes[OtherId] = new Node
        {
            Class = "Autodesk.Revit.DB.Analysis.EnergyDataSettings", Members = { ["ReportsFolder"] = ValueNode.FromString(folder) }
        };

        CaptureRedactor.Redact(capture).Nodes[OtherId].Members["ReportsFolder"].Should().BeEquivalentTo(ValueNode.Denied("redacted"));
    }

    /// <summary>SYMBOL_NAME_PARAM is on every kind of element, so no rule can name it.</summary>
    [Theory]
    [InlineData("SiteLocation", true)]
    [InlineData("Material", false)]
    public void A_removed_node_name_goes_from_the_parameters_of_that_node_that_repeat_it(string type, bool removed)
    {
        var capture = Info();
        Node Named(string type) => new()
        {
            Class = "Autodesk.Revit.DB." + type, Name = "Exampleton",
            Parameters = { Parameter(ParameterKinds.BuiltIn, "SYMBOL_NAME_PARAM", ValueNode.FromString("Exampleton"), "Exampleton") }
        };
        capture.Nodes[OtherId] = Named(type);
        capture.Nodes["elsewhere"] = Named("Level");

        var redacted = CaptureRedactor.Redact(capture);

        var parameter = redacted.Nodes[OtherId].Parameters.Single();
        (parameter.Value!.Reason == "redacted").Should().Be(removed);
        (parameter.Display is null).Should().Be(removed);
        redacted.Nodes["elsewhere"].Parameters.Single().Value!.AsString.Should().Be("Exampleton", "a place name is not swept");
    }

    // ---- the scope ----

    [Theory]
    [InlineData(@"C:\Users\ada\a.png")]
    [InlineData("Contoso Holdings")]
    public void A_removed_value_goes_from_the_ids_of_the_scope_and_real_ids_stay(string planted)
    {
        const string id = "8b2d1f0e-1111-2222-3333-444455556666-0001a2b3";
        var capture = Info(("ClientName", "Contoso Holdings"));
        capture.Scope = new CaptureScope
        {
            AllElements = true, Geometry = GeometryLevels.Full,
            Selection = new ScopeSelection
            {
                Classes = new List<string> { "Wall" }, Categories = new List<string> { "OST_Walls" },
                Views = new List<string> { id, planted }, UniqueIds = new List<string> { planted, id }
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Scope!.Selection!.Views.Should().Equal(id, "redacted");
        redacted.Scope.Selection.UniqueIds.Should().Equal("redacted", id);
        redacted.Scope.Selection.Classes.Should().Equal("Wall");
        redacted.Scope.Selection.Categories.Should().Equal("OST_Walls");
        redacted.Scope.Geometry.Should().Be("full");
        redacted.Scope.AllElements.Should().BeTrue();
        DocumentCaptureValidator.Validate(redacted, CanonicalJson.Serialize(redacted)).Should().BeEmpty();
    }

    // ---- categories without a built-in name, whose node key has their name ----

    private static Node CategoryNode(string name) => new() { Class = "Autodesk.Revit.DB.Category", Name = name, Stub = true };

    [Fact]
    public void A_file_name_goes_from_the_keys_of_the_categories_of_an_imported_drawing()
    {
        const string tower = "Category:/Contoso Tower.dwg", site = "Category:/Contoso Site.dwg";
        var capture = Info();
        capture.Nodes["import"] = new Node { Class = "Autodesk.Revit.DB.ImportInstance", Name = "Contoso Tower.dwg" };
        capture.Nodes["link"] = new Node { Class = "Autodesk.Revit.DB.CADLinkType", Name = "Contoso Site.dwg" };
        capture.Nodes[tower] = CategoryNode("Contoso Tower.dwg");
        capture.Nodes["Category:" + tower + "/A-WALL"] = CategoryNode("A-WALL");
        capture.Nodes[site] = CategoryNode("Contoso Site.dwg");
        capture.Nodes["Category:" + site + "/A-WALL"] = CategoryNode("A-WALL");
        capture.Nodes["Category:BuiltInCategory.OST_Lines/Thin"] = CategoryNode("Thin");
        capture.Nodes["style"] = new Node
        {
            Class = "Autodesk.Revit.DB.GraphicsStyle",
            Members =
            {
                ["GraphicsStyleCategory"] = ValueNode.FromRef("Category:" + tower + "/A-WALL"),
                ["Map"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { [site] = ValueNode.FromRef(site) }),
                ["Other"] = ValueNode.FromRef("Category:BuiltInCategory.OST_Lines/Thin")
            }
        };
        capture.Warnings.Add($"node {tower}: members are empty.");

        var redacted = CaptureRedactor.Redact(capture);

        var text = CanonicalJson.Serialize(redacted);
        text.Should().NotContain("Contoso").And.Contain("Category:BuiltInCategory.OST_Lines/Thin");
        DocumentCaptureValidator.Validate(redacted, text).Should().BeEmpty("every ref still names a node");
        redacted.Nodes.Should().HaveCount(capture.Nodes.Count);
        var style = redacted.Nodes["style"].Members;
        redacted.Nodes[style["GraphicsStyleCategory"].Ref!].Name.Should().Be("A-WALL");
        style["Map"].Entries!.Should().ContainSingle().Which.Key.Should().Be(style["Map"].Entries!.Single().Value.Ref);
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(text);
    }

    [Theory]
    [InlineData("Contoso Holdings", true)]
    [InlineData("Contoso Holdings lines", false)]
    public void A_category_named_like_a_removed_value_loses_the_name_in_its_key_too(string name, bool removed)
    {
        var key = "Category:BuiltInCategory.OST_Lines/" + name;
        var capture = Info(("ClientName", "Contoso Holdings"));
        capture.Nodes[key] = CategoryNode(name);
        capture.Nodes["Category:BuiltInCategory.OST_Lines/redacted"] = CategoryNode("redacted");

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Nodes.ContainsKey(key).Should().Be(!removed);
        redacted.Nodes.Should().HaveCount(3);
    }

    private static Node Style(string category, string name) => new()
    {
        Class = "Autodesk.Revit.DB.GraphicsStyle", Name = name,
        Members = { ["GraphicsStyleCategory"] = ValueNode.FromRef(category) }
    };

    /// <summary>With the default scope no import or link type is captured, so only the category itself says it.</summary>
    [Theory]
    [InlineData("Contoso-Survey.dwg")]
    [InlineData("Contoso-Survey.unheard")]
    [InlineData("Contoso Survey")]
    [InlineData("12.dwg")]
    public void The_category_of_an_imported_drawing_loses_its_name_when_nothing_else_names_the_file(string file)
    {
        string drawing = "Category:/" + file, layer = "Category:" + drawing + "/L1";
        var capture = Info();
        capture.Nodes[drawing] = CategoryNode(file);
        capture.Nodes[layer] = CategoryNode("L1");
        capture.Nodes["style"] = Style(drawing, file);
        capture.Nodes["layer style"] = Style(layer, "L1");
        capture.Nodes["filter"] = new Node
        {
            Class = "Autodesk.Revit.DB.ParameterFilterElement",
            Members = { ["GetCategories"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { [layer] = ValueNode.FromRef(layer) }) }
        };
        capture.Warnings.Add($"node {drawing}: members are empty.");

        var redacted = CaptureRedactor.Redact(capture, categories: ["path"]);

        var text = CanonicalJson.Serialize(redacted);
        text.Should().NotContain(file);
        redacted.Nodes.Keys.Should().Contain(["Category:/redacted", "Category:Category:/redacted/L1"]);
        redacted.Nodes["style"].Name.Should().Be("redacted");
        redacted.Nodes["layer style"].Members["GraphicsStyleCategory"].Ref.Should().Be("Category:Category:/redacted/L1");
        DocumentCaptureValidator.Validate(redacted, text).Should().BeEmpty();
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted, categories: ["path"])).Should().Be(text);
    }

    /// <summary>Its parent is not in the capture, so the key of the layer is the only place that names the file.</summary>
    [Fact]
    public void A_layer_gives_the_name_of_its_drawing_away_only_once()
    {
        var capture = Info();
        capture.Nodes["Category:Category:/Contoso/North.dwg/L1"] = CategoryNode("L1");
        capture.Nodes["Category:Category:/redacted/L1"] = CategoryNode("L1");

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Nodes.Keys.Should().BeEquivalentTo(InfoId, "Category:Category:/redacted/L1", "Category:Category:/redacted#2/L1");
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(CanonicalJson.Serialize(redacted));
    }

    [Theory]
    [InlineData("Contoso-Site|Walls", true)]
    [InlineData("Contoso-Site$0$Walls", true)]
    [InlineData("A-WALL", false)]
    public void A_layer_of_a_drawing_inside_the_drawing_is_named_after_a_file_too(string name, bool removed)
    {
        var layer = "Category:Category:/Plan.dwg/" + name;
        var capture = Info();
        capture.Nodes["Category:/Plan.dwg"] = CategoryNode("Plan.dwg");
        capture.Nodes[layer] = CategoryNode(name);
        capture.Nodes["style"] = Style(layer, name);

        var redacted = CaptureRedactor.Redact(capture);

        var text = CanonicalJson.Serialize(redacted);
        text.Contains(name).Should().Be(!removed);
        DocumentCaptureValidator.Validate(redacted, text).Should().BeEmpty();
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(text);
    }

    [Fact]
    public void A_subcategory_that_a_user_added_keeps_its_name()
    {
        const string key = "Category:BuiltInCategory.OST_Lines/Plan.dwg|lines";
        var capture = Info();
        capture.Nodes[key] = CategoryNode("Plan.dwg|lines");

        CaptureRedactor.Redact(capture).Nodes[key].Name.Should().Be("Plan.dwg|lines");
    }

    /// <summary>The names of the built-in categories are Revit's, whoever else uses the same word.</summary>
    [Fact]
    public void A_drawing_called_like_a_built_in_category_takes_only_its_own_name_with_it()
    {
        var capture = Info();
        capture.Nodes["BuiltInCategory.OST_Walls"] = CategoryNode("Walls");
        capture.Nodes["Category:/walls"] = new Node
        {
            Class = "Autodesk.Revit.DB.Category", Name = "walls",
            Members = { ["GetGraphicsStyle"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["Cut"] = ValueNode.FromRef("stub style") }) }
        };
        capture.Nodes["style"] = Style("Category:/walls", "walls");
        capture.Nodes["stub style"] = new Node { Class = "Autodesk.Revit.DB.GraphicsStyle", Name = "walls", Stub = true };
        capture.Nodes["wall style"] = Style("BuiltInCategory.OST_Walls", "Walls");
        capture.Nodes["view"] = new Node
        {
            Class = "Autodesk.Revit.DB.ViewPlan", Name = "Walls",
            Parameters = { Parameter(ParameterKinds.BuiltIn, "ELEM_CATEGORY_PARAM", ValueNode.FromRef("BuiltInCategory.OST_Walls"), "Walls") }
        };

        var redacted = CaptureRedactor.Redact(capture);

        var text = CanonicalJson.Serialize(redacted);
        redacted.Nodes.Keys.Should().Contain("Category:/redacted");
        redacted.Nodes["BuiltInCategory.OST_Walls"].Name.Should().Be("Walls");
        redacted.Nodes["wall style"].Name.Should().Be("Walls");
        redacted.Nodes["view"].Name.Should().Be("Walls");
        redacted.Nodes["view"].Parameters[0].Display.Should().Be("Walls");
        text.Should().NotContain("walls");
        redacted.Nodes["style"].Name.Should().Be("redacted");
        redacted.Nodes["stub style"].Name.Should().Be("redacted");
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(text);
    }

    [Fact]
    public void A_built_in_category_keeps_its_name_when_the_client_has_it_too()
    {
        var capture = Info(("ClientName", "Walls"));
        capture.Nodes["BuiltInCategory.OST_Walls"] = CategoryNode("Walls");
        capture.Nodes["view"] = new Node { Class = "Autodesk.Revit.DB.ViewPlan", Name = "Walls" };

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Nodes["BuiltInCategory.OST_Walls"].Name.Should().Be("Walls");
        redacted.Nodes["view"].Name.Should().Be("redacted");
    }

    // ---- the user in the name of a view ----

    [Fact]
    public void The_user_goes_from_the_keys_of_a_map_too()
    {
        var capture = Info();
        capture.Nodes["x"] = new Node
        {
            Class = "Autodesk.Revit.DB.View3D",
            Members =
            {
                ["Map"] = ValueNode.FromMap(new Dictionary<string, ValueNode>
                {
                    ["{3D - bob.example}"] = ValueNode.FromInteger(2), ["{3D - ada.example}"] = ValueNode.FromInteger(1), ["{3D}"] = ValueNode.FromInteger(3)
                }),
                ["Other"] = ValueNode.FromString("ada.example")
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        var text = CanonicalJson.Serialize(redacted);
        text.Should().NotContain("example");
        redacted.Nodes["x"].Members["Map"].Entries!.ToDictionary(e => e.Key, e => e.Value.AsInteger).Should().BeEquivalentTo(
            new Dictionary<string, long?> { ["{3D - redacted}"] = 1, ["{3D - redacted}#2"] = 2, ["{3D}"] = 3 });
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(text);
    }

    [Fact]
    public void The_user_goes_from_the_name_of_a_default_3D_view_wherever_it_is()
    {
        var capture = Info();
        capture.Source = "{3D - ada.example}";
        capture.Nodes["view"] = new Node
        {
            Class = "Autodesk.Revit.DB.View3D", Name = "{3D - ada.example}",
            Members = { ["Title"] = ValueNode.FromString("3D View: {3D - ada.example} Copy 1") },
            Parameters =
            {
                Parameter(ParameterKinds.BuiltIn, "VIEW_NAME", ValueNode.FromString("{3D - ada.example}"), "{3D - ada.example}"),
                Parameter(ParameterKinds.Project, "Modeler", ValueNode.FromString("ada.example"), "ada.example")
            }
        };
        capture.Nodes["plain"] = new Node { Class = "Autodesk.Revit.DB.View3D", Name = "{3D}" };
        capture.Scope = new CaptureScope { Selection = new ScopeSelection { Views = new List<string> { "{3D - ada.example}" } } };
        capture.Warnings.Add("view {3D - ada.example} was skipped.");

        var redacted = CaptureRedactor.Redact(capture, null, ["person"], out var counts);

        var text = CanonicalJson.Serialize(redacted);
        text.Should().NotContain("ada");
        var view = redacted.Nodes["view"];
        view.Name.Should().Be("{3D - redacted}");
        view.Members["Title"].AsString.Should().Be("3D View: {3D - redacted} Copy 1");
        view.Parameters[0].Display.Should().Be("{3D - redacted}");
        redacted.Nodes["plain"].Name.Should().Be("{3D}");
        redacted.Warnings[0].Should().Be("view {3D - redacted} was skipped.");
        counts.ByCategory["person"].Should().BeGreaterThan(0);
        CaptureRedactor.Redact(redacted, null, ["person"], out var again);
        again.ByCategory["person"].Should().Be(0);
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted, categories: ["person"])).Should().Be(text);
        CaptureRedactor.Redact(capture, categories: ["path"]).Nodes["view"].Name.Should().Be("{3D - ada.example}");
    }

    // ---- the counts ----

    [Fact]
    public void The_counts_say_how_much_went_by_category()
    {
        var capture = Info(("ClientName", "Contoso Holdings"), ("Author", ""), ("Comment", "Contoso Holdings"));
        capture.Nodes[InfoId].Members["Address"] = ValueNode.Denied(ValueReasons.Disabled);
        capture.Nodes[OtherId] = new Node
        {
            Class = "Autodesk.Revit.DB.InternalOrigin", Name = "contoso holdings", Geometry = new NodeGeometry(),
            Members = { ["SharedPosition"] = ValueNode.FromString("1, 2"), ["File"] = ValueNode.FromString(@"C:\a\b.png") },
            Parameters = { Parameter(ParameterKinds.BuiltIn, "CLIENT_NAME", ValueNode.FromString("Contoso Holdings"), "Contoso Holdings") }
        };

        var redacted = CaptureRedactor.Redact(capture, null, null, out var counts);

        counts.ByCategory.Should().BeEquivalentTo(new Dictionary<string, int>
        {
            ["client"] = 2, ["person"] = 1, ["location"] = 2, ["path"] = 1, ["organization"] = 0, ["project"] = 0
        });
        counts.Repeats.Should().Be(2);
        CaptureRedactor.Redact(redacted, null, new[] { "client" }, out var again);
        again.ByCategory.Should().Equal(new Dictionary<string, int> { ["client"] = 0 });
        again.Repeats.Should().Be(0);
    }

    // ---- geometry ----

    private static PrimitiveDef Noted(PrimitiveDef primitive, string text)
    {
        primitive.Members["Note"] = ValueNode.FromObject("Autodesk.Revit.DB.Anything",
            new Dictionary<string, ValueNode> { ["Text"] = ValueNode.FromString(text) });
        return primitive;
    }

    /// <summary>A cube and a free line, with a text on one edge, on one face and on the line.</summary>
    private static GeometryBlob Shape(string edge, string face, string free)
    {
        var cube = GeometrySamples.Cube();
        Noted(cube.Edges[3].Curve!, edge);
        Noted(cube.Faces[2].Surface!, face);
        return BRepCanonicalizer.Canonicalize(new GeometryBlob
        {
            Solids = { cube },
            Primitives = { Noted(GeometrySamples.Line(GeometrySamples.P(0, 0, 0), GeometrySamples.P(1, 0, 0)), free) }
        });
    }

    private static PlacedShape Placed(string shape, PointDef origin, params string?[] materials)
    {
        var placement = new TransformDef
        {
            Origin = origin,
            BasisX = GeometrySamples.P(1, 0, 0), BasisY = GeometrySamples.P(0, 1, 0), BasisZ = GeometrySamples.P(0, 0, 1),
            Scale = 1
        };
        return new PlacedShape
        {
            Shape = shape, Placement = placement, PlacementHash = GeometryHasher.Placement(placement),
            FaceMaterials = materials.Length == 0 ? null : materials.ToList()
        };
    }

    /// <summary>
    /// A shape's key is the hash of what it holds, so a key that outlived a removed text would be a
    /// hash of that text, and the copy would not validate.
    /// </summary>
    [Fact]
    public void A_text_removed_from_a_shape_gives_the_shape_a_new_key_everywhere()
    {
        var shape = Shape(@"C:\Users\ada\a.png", "Contoso Holdings", @"C:\Users\ada\b.png");
        var key = GeometryHasher.Shape(shape);
        var holder = new GeometryBlob
        {
            Primitives = { GeometrySamples.Primitive("Autodesk.Revit.DB.Holder", ("Held", ValueNode.FromGeometry(key))) }
        };
        var holderKey = GeometryHasher.Shape(holder);
        var capture = Info(("ClientName", "Contoso Holdings"));
        capture.Geometry[key] = shape;
        capture.Geometry[holderKey] = holder;
        capture.Nodes[OtherId] = new Node
        {
            Members = { ["Geometry"] = ValueNode.FromList([ValueNode.FromGeometry(key)], ordered: true) },
            Parameters = { Parameter(ParameterKinds.Project, "Shape", ValueNode.FromGeometry(holderKey)) },
            Geometry = new NodeGeometry
            {
                Shapes = GeometryHasher.Order([Placed(key, GeometrySamples.P(1, 2, 3)), Placed(holderKey, GeometrySamples.P(1, 2, 3))])
            }
        };
        capture.Warnings.Add($"geometry: shape {key} has other triangles in some elements than in others.");
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty("otherwise the check below proves nothing");

        var redacted = CaptureRedactor.Redact(capture);

        var text = CanonicalJson.Serialize(redacted);
        DocumentCaptureValidator.Validate(redacted, text).Should().BeEmpty();
        text.Should().NotContain("ada").And.NotContain("Contoso").And.NotContain(key).And.NotContain(holderKey);
        redacted.Geometry.Should().HaveCount(2);
        redacted.Warnings[0].Should().Contain(redacted.Nodes[OtherId].Members["Geometry"].Items![0].Ref);
        redacted.Geometry.Values.Single(b => b.Solids.Count == 1).Solids[0].Faces.Should().HaveCount(6);
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(text);
    }

    /// <summary>
    /// Shapes that differ only in a removed text are one shape afterwards. A material belongs to a face
    /// by position, so it has to follow its face into the order of the shape that is kept.
    /// </summary>
    [Fact]
    public void Shapes_that_become_equal_are_stored_once_and_keep_the_material_of_each_face()
    {
        const int faces = 12;
        var capture = new DocumentCapture();
        var materials = Enumerable.Range(0, faces + 1).Select(i => "material" + i.ToString("D2", CultureInfo.InvariantCulture)).ToArray();
        foreach (var material in materials)
            capture.Nodes[material] = new Node { Class = "Autodesk.Revit.DB.Material", Stub = true };

        // Two cubes and a mesh. Each face has a number that stays, and a text that sorts the faces and
        // the cubes one way in the first element and the other way in the second.
        IEnumerable<string> MaterialsByFace(GeometryBlob blob) => blob.Solids.SelectMany(s => s.Faces)
            .Select(f => materials[(int)f.Surface!.Members["Number"].AsDouble!.Value]).Append(materials[faces]);

        foreach (var (id, reversed) in new[] { ("a", false), ("b", true) })
        {
            var blob = new GeometryBlob
            {
                Solids = { GeometrySamples.Cube(), GeometrySamples.Cube() },
                Meshes =
                {
                    new MeshDef
                    {
                        Vertices = { GeometrySamples.P(0, 0, 0), GeometrySamples.P(1, 0, 0), GeometrySamples.P(0, 1, 0) },
                        Triangles = { 0, 1, 2 }
                    }
                }
            };
            foreach (var (face, number) in blob.Solids.SelectMany(s => s.Faces).Select((face, number) => (face, number)))
            {
                var place = reversed ? faces - 1 - number : number;
                face.Surface!.Members["Number"] = ValueNode.FromDouble(number);
                face.Surface.Members["AAA"] = ValueNode.FromString(@"C:\x\" + place.ToString("D2", CultureInfo.InvariantCulture));
            }

            blob = BRepCanonicalizer.Canonicalize(blob);
            var key = GeometryHasher.Shape(blob);
            capture.Geometry[key] = blob;
            capture.Nodes[id] = new Node
            {
                Geometry = new NodeGeometry { Shapes = { Placed(key, GeometrySamples.P(0, 0, 0), MaterialsByFace(blob).ToArray()) } }
            };
        }
        capture.Geometry.Should().HaveCount(2);
        capture.Nodes["a"].Geometry!.Shapes[0].FaceMaterials.Should().Equal(
            capture.Nodes["b"].Geometry!.Shapes[0].FaceMaterials!.Take(faces).Reverse().Append(materials[faces]),
            "otherwise the order is not tested");

        var redacted = CaptureRedactor.Redact(capture);

        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
        var kept = redacted.Geometry.Should().ContainSingle().Subject;
        foreach (var id in new[] { "a", "b" })
        {
            var placed = redacted.Nodes[id].Geometry!.Shapes.Should().ContainSingle().Subject;
            placed.Shape.Should().Be(kept.Key);
            placed.FaceMaterials.Should().Equal(MaterialsByFace(kept.Value));
        }
    }

    [Fact]
    public void Geometry_without_text_is_left_alone()
    {
        var capture = SampleCapture.Populated();

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(redacted.Geometry).Should().Be(CanonicalJson.Serialize(capture.Geometry));
        CanonicalJson.Serialize(redacted.Nodes[SampleCapture.WallId].Geometry!)
            .Should().Be(CanonicalJson.Serialize(capture.Nodes[SampleCapture.WallId].Geometry!));
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
    }

    /// <summary>A base point's box is its position, which the same category removes from its members.</summary>
    [Theory]
    [InlineData("location", false)]
    [InlineData("client", true)]
    public void The_geometry_of_a_base_point_goes_with_its_position(string category, bool kept)
    {
        var capture = SampleCapture.Populated();
        capture.Nodes[SampleCapture.WallId].Class = "Autodesk.Revit.DB.BasePoint";

        var redacted = CaptureRedactor.Redact(capture, categories: new[] { category });

        (redacted.Nodes[SampleCapture.WallId].Geometry is not null).Should().Be(kept);
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
    }

    /// <summary>A shape can be in model coordinates itself, so one that only a base point used goes too.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_shape_that_only_a_base_point_used_goes_with_it(bool shared)
    {
        var capture = new DocumentCapture();
        var inner = new GeometryBlob { Solids = { GeometrySamples.Cube(7000001.5) } };
        var innerKey = GeometryHasher.Shape(inner);
        var outer = new GeometryBlob
        {
            Primitives = { GeometrySamples.Primitive("Autodesk.Revit.DB.Holder", ("Held", ValueNode.FromGeometry(innerKey))) }
        };
        var outerKey = GeometryHasher.Shape(outer);
        capture.Geometry[innerKey] = inner;
        capture.Geometry[outerKey] = outer;
        NodeGeometry Geometry() => new NodeGeometry { Shapes = { Placed(outerKey, GeometrySamples.P(0, 0, 0)) } };
        capture.Nodes["base"] = new Node { Class = "Autodesk.Revit.DB.BasePoint", Geometry = Geometry() };
        if (shared) capture.Nodes["wall"] = new Node { Class = "Autodesk.Revit.DB.Wall", Geometry = Geometry() };
        capture.Warnings.Add($"geometry: shape {innerKey} has other triangles in some elements than in others.");

        var redacted = CaptureRedactor.Redact(capture);

        var text = CanonicalJson.Serialize(redacted);
        redacted.Geometry.Should().HaveCount(shared ? 2 : 0);
        text.Contains(innerKey).Should().Be(shared);
        DocumentCaptureValidator.Validate(redacted, text).Should().BeEmpty();
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(text);
    }

    /// <summary>The unused twin goes with the base point, but what the wall's shape becomes has the same key.</summary>
    [Fact]
    public void A_warning_keeps_the_key_of_a_shape_that_another_one_becomes()
    {
        var shape = Shape(@"C:\Users\ada\a.png", "Contoso", @"C:\Users\ada\b.png");
        var key = GeometryHasher.Shape(shape);
        DocumentCapture Capture() => new DocumentCapture
        {
            Geometry = { [key] = shape },
            Nodes =
            {
                ["wall"] = new Node
                {
                    Class = "Autodesk.Revit.DB.Wall",
                    Geometry = new NodeGeometry { Shapes = { Placed(key, GeometrySamples.P(0, 0, 0)) } }
                }
            }
        };
        var twin = CaptureRedactor.Redact(Capture()).Geometry.Single();
        var capture = Capture();
        capture.Geometry[twin.Key] = twin.Value;
        capture.Nodes["base"] = new Node { Class = "Autodesk.Revit.DB.BasePoint", Geometry = new NodeGeometry() };
        capture.Warnings.Add($"geometry: shape {key} and shape {twin.Key}");
        capture.Warnings.Add($"shape{key}, {key.ToUpperInvariant()}");

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Geometry.Keys.Should().Equal(twin.Key);
        redacted.Warnings[0].Should().Be($"geometry: shape {twin.Key} and shape {twin.Key}");
        redacted.Warnings[1].Should().Be($"shape{twin.Key}, {twin.Key}");
    }

    private static GeometryBlob Naming(params string[] keys) => new GeometryBlob
    {
        Primitives =
        {
            GeometrySamples.Primitive("Autodesk.Revit.DB.Holder",
                keys.Select((key, i) => ("Held" + i, ValueNode.FromGeometry(key))).ToArray())
        }
    };

    private static string Add(DocumentCapture capture, GeometryBlob blob)
    {
        var key = GeometryHasher.Shape(blob);
        capture.Geometry[key] = blob;
        return key;
    }

    private static GeometryBlob LineWithText() => new GeometryBlob
    {
        Primitives = { Noted(GeometrySamples.Line(GeometrySamples.P(0, 0, 0), GeometrySamples.P(1, 0, 0)), @"C:\Users\ada\a.png") }
    };

    /// <summary>The shape of a base point is not kept because a shape that nothing places names it.</summary>
    [Fact]
    public void A_shape_no_element_uses_goes_with_the_base_point_shape_it_names()
    {
        var capture = new DocumentCapture();
        var shape = Add(capture, new GeometryBlob { Solids = { GeometrySamples.Cube(7000001.5) } });
        Add(capture, Naming(shape));
        var kept = Add(capture, new GeometryBlob { Solids = { GeometrySamples.Cube() } });
        capture.Nodes["base"] = new Node
        {
            Class = "Autodesk.Revit.DB.BasePoint",
            Geometry = new NodeGeometry { Shapes = { Placed(shape, GeometrySamples.P(0, 0, 0)) } }
        };
        capture.Nodes["wall"] = new Node { Geometry = new NodeGeometry { Shapes = { Placed(kept, GeometrySamples.P(0, 0, 0)) } } };
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty("otherwise the check below proves nothing");

        var redacted = CaptureRedactor.Redact(capture);

        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
        redacted.Geometry.Keys.Should().Equal(kept);
    }

    /// <summary>Each shape names the one below twice, so there are 2^60 ways down.</summary>
    [Fact]
    public async Task Shared_shapes_are_visited_once()
    {
        var capture = new DocumentCapture();
        Add(capture, LineWithText());
        var key = Add(capture, new GeometryBlob { Solids = { GeometrySamples.Cube() } });
        for (var i = 0; i < 60; i++)
            key = Add(capture, Naming(key, key));

        var redaction = Task.Run(() => CaptureRedactor.Redact(capture));

        (await Task.WhenAny(redaction, Task.Delay(TimeSpan.FromSeconds(20)))).Should().BeSameAs(redaction);
        DocumentCaptureValidator.Validate(await redaction).Should().BeEmpty();
    }

    [Fact]
    public void A_long_chain_of_shapes_is_renamed_to_the_end()
    {
        var capture = new DocumentCapture();
        var key = Add(capture, LineWithText());
        for (var i = 0; i < 20000; i++)
            key = Add(capture, Naming(key));

        var redacted = CaptureRedactor.Redact(capture);

        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
        redacted.Geometry.Keys.Should().HaveCount(20001).And.NotIntersectWith(capture.Geometry.Keys);
    }

    /// <summary>No shape can hold its own hash, so this never validates; it still has to end, and to lose the text.</summary>
    [Fact]
    public void Shapes_that_name_each_other_still_lose_their_text()
    {
        var capture = new DocumentCapture();
        foreach (var (key, named) in new[] { ("one", "two"), ("two", "one"), ("self", "self") })
        {
            capture.Geometry[key] = LineWithText();
            capture.Geometry[key].Primitives.AddRange(Naming(named).Primitives);
        }

        CanonicalJson.Serialize(CaptureRedactor.Redact(capture)).Should().NotContain("ada");
    }

    /// <summary>
    /// The key does not depend on the order of the faces, so a shape that is in the file already, with
    /// its faces in any order, can be what another one becomes.
    /// </summary>
    [Fact]
    public void A_shape_that_becomes_one_already_there_keeps_the_material_of_each_face_of_both()
    {
        const int faces = 12;
        var materials = Enumerable.Range(0, faces).Select(i => "material" + i.ToString("D2", CultureInfo.InvariantCulture)).ToArray();
        IEnumerable<string> MaterialsByFace(GeometryBlob blob) => blob.Solids.SelectMany(s => s.Faces)
            .Select(f => materials[(int)f.Surface!.Members["Number"].AsDouble!.Value]);

        var capture = new DocumentCapture();
        foreach (var material in materials)
            capture.Nodes[material] = new Node { Class = "Autodesk.Revit.DB.Material", Stub = true };
        void Place(string id, GeometryBlob blob) => capture.Nodes[id] = new Node
        {
            Geometry = new NodeGeometry
            {
                Shapes = { Placed(Add(capture, blob), GeometrySamples.P(0, 0, 0), MaterialsByFace(blob).ToArray()) }
            }
        };

        var marked = new GeometryBlob { Solids = { GeometrySamples.Cube(), GeometrySamples.Cube() } };
        foreach (var (face, number) in marked.Solids.SelectMany(s => s.Faces).Select((face, number) => (face, number)))
        {
            face.Surface!.Members["Number"] = ValueNode.FromDouble(number);
            face.Surface.Members["AAA"] = ValueNode.FromString(@"C:\x\" + number.ToString("D2", CultureInfo.InvariantCulture));
        }
        Place("marked", BRepCanonicalizer.Canonicalize(marked));

        // What the first becomes, stored back to front.
        var twin = CaptureRedactor.Redact(capture).Geometry.Values.Single();
        twin.Solids.Reverse();
        foreach (var solid in twin.Solids)
            solid.Faces.Reverse();
        Place("twin", twin);
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty("otherwise the check below proves nothing");

        var redacted = CaptureRedactor.Redact(capture);

        var text = CanonicalJson.Serialize(redacted);
        DocumentCaptureValidator.Validate(redacted, text).Should().BeEmpty();
        var kept = redacted.Geometry.Should().ContainSingle().Subject.Value;
        foreach (var id in new[] { "marked", "twin" })
            redacted.Nodes[id].Geometry!.Shapes[0].FaceMaterials.Should().Equal(MaterialsByFace(kept), id);
        CanonicalJson.Serialize(CaptureRedactor.Redact(redacted)).Should().Be(text);
    }

    /// <summary>The geometry warnings name an element by UniqueId, which is kept, and can quote Revit.</summary>
    [Fact]
    public void A_geometry_warning_keeps_its_element_and_loses_the_removed_values()
    {
        var capture = Info(("ClientName", "Contoso"));
        capture.Warnings.Add($"node {SampleCapture.WallId}: geometry: The geometry is missing: IOException: Contoso_Tower is locked");
        capture.Warnings.Add($"node {SampleCapture.WallId}: geometry: The geometry is missing: IOException: C:\\Users\\ada\\a.rvt");

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Warnings[0].Should().Be(
            $"node {SampleCapture.WallId}: geometry: The geometry is missing: IOException: redacted_Tower is locked");
        redacted.Warnings[1].Should().Be("redacted");
    }

    // ---- drop ----

    [Fact]
    public void Drop_removes_the_slot()
    {
        var policy = RedactionPolicy.Parse("""
            { "version": 1, "rules": [
              { "category": "path", "action": "drop", "envelope": "source" },
              { "category": "client", "action": "drop", "class": "ProjectInfo", "member": "ClientName" },
              { "category": "client", "action": "drop", "parameterKind": "builtIn", "parameterKey": "CLIENT_NAME" },
              { "category": "location", "action": "drop", "nodeName": "ProjectLocation" } ] }
            """);
        var capture = Info(("ClientName", "Contoso"), ("Author", "Ada Example"));
        capture.Source = "tower";
        capture.Nodes[InfoId].Parameters.Add(Parameter(ParameterKinds.BuiltIn, "CLIENT_NAME", ValueNode.FromString("Contoso")));
        capture.Nodes[InfoId].Parameters.Add(Parameter(ParameterKinds.Shared, "CLIENT_NAME", ValueNode.FromString("kept")));
        capture.Nodes["site"] = new Node { Class = "Autodesk.Revit.DB.ProjectLocation", Name = "12 Main St" };

        var redacted = CaptureRedactor.Redact(capture, policy);

        redacted.Source.Should().BeNull();
        redacted.Nodes["site"].Name.Should().BeNull();
        redacted.Nodes[InfoId].Members.Keys.Should().Equal("Author");
        redacted.Nodes[InfoId].Parameters.Should().ContainSingle().Which.Kind.Should().Be(ParameterKinds.Shared);
        redacted.Warnings.Should().Equal("redacted: client, location, path");
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
    }

    // ---- the policy ----

    [Fact]
    public void The_default_policy_has_a_rule_for_every_category() =>
        RedactionPolicy.LoadDefault().Rules.Select(r => r.Category).Distinct().Should().BeEquivalentTo(RedactionCategories.All);

    [Theory]
    [InlineData("\"category\":\"clients\",\"action\":\"drop\",\"envelope\":\"source\"", "*category 'clients'*")]
    [InlineData("\"action\":\"drop\",\"envelope\":\"source\"", "*category ''*")]
    [InlineData("\"category\":\"path\",\"action\":\"hash\",\"envelope\":\"source\"", "*action 'hash'*")]
    [InlineData("\"category\":\"path\",\"envelope\":\"source\"", "*action ''*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"envelope\":\"nodes\"", "*envelope 'nodes'*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\"", "*exactly one*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"envelope\":\"source\",\"nodeName\":\"X\"", "*exactly one*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"class\":\"X\"", "*both class*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"class\":\"Autodesk.Revit.DB.X\",\"member\":\"M\"", "*simple type name*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"parameterKind\":\"BuiltIn\",\"parameterKey\":\"K\"", "*known parameterKind*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"parameterKind\":\"builtIn\"", "*parameterKey*")]
    [InlineData("\"category\":\"path\",\"action\":\"replace\",\"text\":\"email\"", "*text 'email'*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"text\":\"absolutePath\"", "*only replace*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"envelope\":\"source\",\"sweep\":\"all\"", "*sweep 'all'*")]
    [InlineData("\"category\":\"path\",\"action\":\"replace\",\"text\":\"absolutePath\",\"sweep\":\"value\"", "*sweep on a text*")]
    [InlineData("\"category\":\"location\",\"action\":\"replace\",\"nodeGeometry\":\"X\"", "*only drop*")]
    [InlineData("\"category\":\"location\",\"action\":\"drop\",\"nodeGeometry\":\"DB.X\"", "*simple type name*")]
    [InlineData("\"category\":\"location\",\"action\":\"drop\",\"nodeGeometry\":\"X\",\"sweep\":\"value\"", "*sweep on a*")]
    [InlineData("\"category\":\"path\",\"action\":\"drop\",\"envelop\":\"source\"", "*envelop*")]
    [InlineData("\"category\":\"path\",\"Category\":\"client\",\"action\":\"drop\",\"envelope\":\"source\"", "*duplicate property*")]
    public void A_bad_rule_fails_the_load(string rule, string message)
    {
        Action parse = () => Policy(rule);

        parse.Should().Throw<FormatException>().WithMessage(message);
    }

    [Theory]
    [InlineData("null", "*null*")]
    [InlineData("[", "*invalid*")]
    [InlineData("{\"version\":1}", "*no rules*")]
    [InlineData("{\"version\":1,\"rules\":null}", "*no rules*")]
    [InlineData("{\"version\":1,\"rules\":[null]}", "*rules[0] is null*")]
    [InlineData("{\"rules\":[{\"category\":\"path\",\"action\":\"drop\",\"envelope\":\"source\"}]}", "*version is 0*")]
    [InlineData("{\"version\":2,\"rules\":[{\"category\":\"path\",\"action\":\"drop\",\"envelope\":\"source\"}]}", "*version is 2*")]
    [InlineData("{\"version\":1,\"rules\":[],\"rules\":[]}", "*duplicate property 'rules'*")]
    [InlineData("{\"version\":1,\"rules\":[{\"category\":\"path\",\"action\":\"drop\",\"envelope\":\"source\"},{\"category\":\"client\",\"action\":\"replace\",\"envelope\":\"source\"}]}", "*rules[1] repeats*")]
    public void A_bad_policy_fails_the_load(string json, string message)
    {
        Action parse = () => RedactionPolicy.Parse(json);

        parse.Should().Throw<FormatException>().WithMessage(message);
    }

    [Fact]
    public void A_bad_policy_built_in_code_is_refused_too()
    {
        var policy = RedactionPolicy.LoadDefault();
        policy.Rules[0].Action = "hide";

        Action redact = () => CaptureRedactor.Redact(new DocumentCapture(), policy);

        redact.Should().Throw<FormatException>();
    }

    // ---- the model ----

    /// <summary>
    /// Every place the model can hold text, and whether the redactor looks there. A property added
    /// to the envelope fails this until someone decides; add it to <see cref="CaptureRedactor"/>
    /// when it can carry text a person typed, or here as structure when it cannot.
    /// </summary>
    [Fact]
    public void Every_text_slot_of_the_model_is_accounted_for()
    {
        var redacted = new[]
        {
            "DocumentCapture.Source", "DocumentCapture.Warnings", "Node.Name", "Node.Members", "ParameterEntry.Display",
            "ParameterEntry.Spec", // whatever is not an id
            "ValueNode.AsString", "ValueNode.Members", "ValueNode.Entries",
            "PrimitiveDef.Members",
            "ValueNode.Reason", "ValueNode.TypeName", "PrimitiveDef.Type", // absolute paths only
            "NotCapturedArea.Area", "NotCapturedArea.Reason", // the same
            "ScopeSelection.Views", "ScopeSelection.UniqueIds",
            "CaptureScope.Geometry", "ScopeSelection.Classes", "ScopeSelection.Categories", // absolute paths only
            "DocumentCapture.Types", "TypeDef.Base", "TypeDef.Values", // follow what the rest still uses
            "DocumentCapture.Nodes", "ValueNode.Ref" // the keys of categories without a built-in name
        };
        var structure = new[]
        {
            "DocumentCapture.Kind", "DocumentCapture.RevitVersion", "DocumentCapture.ScopeManifestHash",
            "DocumentCapture.Geometry", "Node.Class", "Node.Category",
            "ParameterEntry.Kind", "ParameterEntry.Key", "ParameterEntry.StorageType",
            "ValueNode.Kind",
            "BRepDef.Kind", // one of BRepKinds, or the capture does not validate
            "PlacedShape.Shape", "PlacedShape.PlacementHash", // the first is renamed with its shape
            "PlacedShape.FaceMaterials", // refs, like ValueNode.Ref
            "CaptureCoverage.Classes", // class names, like Node.Class
            "NotCapturedArea.Members", // names from the API
            "GeometrySummary.FaceSurfaceTypes", "SatBlob.Format", "SatBlob.Sha256", "SatBlob.Data",
            "FetchRecord.Direction", "FetchRecord.SourceSha256" // a word of three, and the hash a fetch warning gave before
        };

        var slots = SampleCapture.ModelTypes.SelectMany(type => type
            .GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.PropertyType == typeof(string)
                        || (p.PropertyType.IsGenericType && p.PropertyType.GetGenericArguments()[0] == typeof(string)))
            .Select(p => type.Name + "." + p.Name));

        slots.Should().BeEquivalentTo(redacted.Concat(structure));
    }

    // ---- builders ----

    private static DocumentCapture Info(params (string Member, string Value)[] members)
    {
        var node = new Node { Class = "Autodesk.Revit.DB.ProjectInfo", Name = "Project Information" };
        foreach (var (member, value) in members)
            node.Members[member] = ValueNode.FromString(value);
        return new DocumentCapture { Nodes = { [InfoId] = node } };
    }

    private static RedactionPolicy Policy(string rule) =>
        RedactionPolicy.Parse("{\"version\":1,\"rules\":[{" + rule + "}]}");
}
