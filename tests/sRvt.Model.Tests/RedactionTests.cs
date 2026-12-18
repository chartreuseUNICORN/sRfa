using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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
        ("SiteLocation", new[]
        {
            "Elevation", "GeoCoordinateSystemDefinition", "GeoCoordinateSystemId", "GetCoordinateDescription",
            "GetEPSGCode", "GetGeolocationBase", "Latitude", "Longitude", "PlaceName", "TimeZone", "WeatherStationName"
        }),
        ("ProjectLocation", new[] { "Name", "GetTransform", "GetTotalTransform" }),
        ("BasePoint", new[] { "Position", "SharedPosition" }),
        ("Revision", new[] { "IssuedBy", "IssuedTo" }),
        ("SunAndShadowSettings", new[] { "Latitude", "Longitude", "TimeZone", "ProjectLocationName" }),
        ("RevitLinkType", new[] { "Name" }),
        ("RevitLinkInstance", new[] { "Name" }),
        ("CADLinkType", new[] { "Name" }),
        ("ImportInstance", new[] { "Name" }),
        ("ImageType", new[] { "Name", "Path" }),
        ("ImageInstance", new[] { "Name" }),
        ("PointCloudType", new[] { "Name", "GetPath" }),
        ("PointCloudInstance", new[] { "Name" }),
        ("TopographyLinkType", new[] { "Name" })
    };

    private static readonly string[] FileBackedClasses =
    {
        "RevitLinkType", "RevitLinkInstance", "CADLinkType", "ImportInstance", "ImageType", "ImageInstance",
        "PointCloudType", "PointCloudInstance", "TopographyLinkType"
    };

    private static readonly string[] ParameterSlots =
    {
        "CLIENT_NAME", "PROJECT_AUTHOR", "EDITED_BY",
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
        "POINTCLOUDINSTANCE_NAME", "TOPOGRAPHY_LINK_NAME", "TOPOGRAPHY_LINK_PATH", "SHEET_FILE_PATH"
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
            var node = new Node { Class = "Autodesk.Revit.DB." + type, Name = type == "ProjectLocation" || FileBackedClasses.Contains(type) ? Text() : type };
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
        capture.Geometry["hash"] = new GeometryBlob { Brep = ValueNode.FromString(AbsolutePath()) };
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
                ["Steel"] = ValueNode.FromEnum("Steel"),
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
                ["Enum"] = ValueNode.FromEnum(path)
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(redacted).Should().NotContain("ada");
        redacted.Nodes[OtherId].Members["Truncated"].Kind.Should().Be(ValueKinds.Truncated);
        redacted.Nodes[OtherId].Members["Truncated"].Count.Should().Be(2);
        redacted.Nodes[OtherId].Members["Error"].Kind.Should().Be(ValueKinds.Error);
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
            "ValueNode.AsString", "ValueNode.Members", "ValueNode.Entries",
            "ValueNode.Reason", "ValueNode.TypeName" // absolute paths only
        };
        var structure = new[]
        {
            "DocumentCapture.Kind", "DocumentCapture.RevitVersion", "DocumentCapture.ScopeManifestHash",
            "DocumentCapture.Nodes", "DocumentCapture.Geometry", "Node.Class", "Node.Category",
            "ParameterEntry.Kind", "ParameterEntry.Key", "ParameterEntry.StorageType",
            "ValueNode.Kind", "ValueNode.Ref",
            "GeometrySummary.FaceSurfaceTypes", "SatBlob.Format", "SatBlob.Sha256", "SatBlob.Data"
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
