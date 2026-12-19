using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Model.Tests;

/// <summary>The optional <c>types</c> and <c>coverage</c> sections: what they may hold, and what redaction does to them.</summary>
public class TypesAndCoverageTests
{
    private const string Db = "Autodesk.Revit.DB.";
    private const string Path = @"C:\Users\ada\a.png";

    private static Dictionary<string, long> Numbers(params (string Name, long Number)[] values) =>
        values.ToDictionary(v => v.Name, v => v.Number);

    private static List<string> Problems(Action<DocumentCapture> change)
    {
        var capture = SampleCapture.Populated();
        change(capture);
        return DocumentCaptureValidator.Validate(capture);
    }

    // ---- an enum's type name is not part of a shape ----

    [Fact]
    public void The_type_name_of_an_enum_does_not_change_a_geometry_hash()
    {
        static GeometryBlob Shape(string? typeName) => new()
        {
            Primitives =
            {
                new PrimitiveDef
                {
                    Type = Db + "Arc",
                    Members =
                    {
                        ["Side"] = new ValueNode { Kind = ValueKinds.Enum, AsString = "Left", TypeName = typeName },
                        ["Nested"] = ValueNode.FromList([new ValueNode { Kind = ValueKinds.Enum, AsString = "Up", TypeName = typeName }], ordered: true)
                    }
                }
            }
        };

        GeometryHasher.Shape(Shape(Db + "Side")).Should().Be(GeometryHasher.Shape(Shape(null)));
    }

    // ---- which names a capture uses ----

    [Fact]
    public void Every_place_that_names_a_type_or_an_enum_member_is_found()
    {
        var capture = new DocumentCapture
        {
            Nodes =
            {
                ["n"] = new Node
                {
                    Class = "Class", Category = "OST_Node",
                    Members =
                    {
                        ["Object"] = ValueNode.FromObject("Object", new Dictionary<string, ValueNode> { ["E"] = ValueNode.FromEnum("E1", "a") }),
                        ["List"] = ValueNode.FromList([ValueNode.FromEnum("E1", "b"), ValueNode.FromRef("BuiltInCategory.OST_List")], ordered: true),
                        ["Map"] = ValueNode.FromMap(new Dictionary<string, ValueNode> { ["k"] = ValueNode.FromEnum("E2", "A, B") }),
                        ["Line"] = ValueNode.FromRef(BuiltInRefs.LinePattern("Solid")),
                        ["Error"] = ValueNode.Error("System.Exception"),
                        ["Old"] = new ValueNode { Kind = ValueKinds.Enum, AsString = "no type name" },
                        ["Pair"] = ValueNode.FromObject("KeyValuePair", [])
                    },
                    Parameters =
                    {
                        new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "KEY", Value = ValueNode.FromEnum("E2", "C") },
                        new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "KEY#2", Value = ValueNode.FromRef("BuiltInParameter.REF") },
                        new ParameterEntry { Kind = ParameterKinds.Project, Key = "Mine", Value = ValueNode.Null() }
                    },
                    Geometry = new NodeGeometry { Shapes = { new PlacedShape { FaceMaterials = ["BuiltInCategory.OST_Face", null] } } }
                }
            },
            Geometry =
            {
                ["g"] = new GeometryBlob
                {
                    Solids =
                    {
                        new BRepDef
                        {
                            Edges = { new EdgeDef { Curve = new PrimitiveDef { Type = "Curve", Members = { ["E"] = ValueNode.FromEnum("E3", "x") } } } },
                            Faces = { new FaceDef { Surface = new PrimitiveDef { Type = "Surface" } } }
                        }
                    },
                    Primitives = { new PrimitiveDef { Type = "Free" } }
                }
            }
        };

        var uses = TypeUses.Of(capture);

        uses.Types.Should().BeEquivalentTo("Class", "Object", "Curve", "Surface", "Free");
        uses.EnumNames.Should().BeEquivalentTo(new Dictionary<string, HashSet<string>>
        {
            ["E1"] = ["a", "b"], ["E2"] = ["A, B", "C"], ["E3"] = ["x"],
            [TypeUses.BuiltInCategory] = ["OST_Node", "OST_List", "OST_Face"],
            [TypeUses.BuiltInParameter] = ["KEY", "REF"]
        });
        uses.EnumValues.Keys.Should().BeEquivalentTo("E1", "E2", "E3");
    }

    // ---- validation ----

    [Fact]
    public void Empty_sections_are_valid()
    {
        DocumentCaptureValidator.Validate(new DocumentCapture { Types = [], Coverage = new CaptureCoverage() }).Should().BeEmpty();
    }

    [Fact]
    public void A_base_must_be_in_the_table()
    {
        Problems(c => c.Types![Db + "Wall"].Base = Db + "HostObject").Should().Equal(
            $"types['{Db}Wall'] has base '{Db}HostObject', which is not in types.");
    }

    [Fact]
    public void A_type_is_not_its_own_base()
    {
        Problems(c => c.Types![Db + "Element"].Base = Db + "ElementType").Should().NotBeEmpty()
            .And.OnlyContain(p => p.EndsWith("is its own base, directly or through others."));
    }

    [Fact]
    public void An_enum_has_no_base()
    {
        Problems(c => c.Types![Db + "WallKind"].Base = Db + "Element").Should().Equal(
            $"types['{Db}WallKind'] has both a base and values; an enum has no base.");
    }

    [Fact]
    public void An_enum_value_must_have_its_name_in_a_table_that_holds_its_type()
    {
        Problems(c => c.Types![Db + "WallKind"].Values = Numbers(("Curtain", 1))).Should().Equal(
            $"types['{Db}WallKind'] has no value 'Basic', which an enum value uses.");
        Problems(c => c.Types![Db + "WallKind"].Values = null).Should().Equal(
            $"types['{Db}WallKind'] has no value 'Basic', which an enum value uses.");
    }

    /// <summary>A name the writer could not look up is left out, and that does not make the file invalid.</summary>
    [Fact]
    public void A_type_or_a_built_in_name_that_is_not_in_the_table_is_not_recorded()
    {
        Problems(c => c.Types!.Remove(Db + "WallKind")).Should().BeEmpty();
        Problems(c => c.Types![TypeUses.BuiltInCategory].Values!.Remove("OST_Doors")).Should().BeEmpty();
    }

    [Fact]
    public void Empty_names_and_null_entries_in_types_are_problems()
    {
        Problems(c => c.Types![""] = new TypeDef()).Should().Equal("a types key is empty.");
        Problems(c => c.Types!["X"] = null!).Should().Equal("types['X'] is null.");
        Problems(c => c.Types![Db + "WallKind"].Values![""] = 1).Should().Equal($"types['{Db}WallKind'] has a value with an empty name.");
    }

    [Fact]
    public void Coverage_counts_must_add_up()
    {
        Problems(c => c.Coverage!.Classes["X"] = new ClassCoverage { Present = 3, Captured = 1, GeometryOnly = 1, Stub = 1 }).Should().BeEmpty();
        Problems(c => c.Coverage!.Classes["X"] = new ClassCoverage { Present = 2, Captured = 1, GeometryOnly = 1, Stub = 1 }).Should().Equal(
            "coverage.classes['X'] has 3 elements captured, geometry only or stub, but only 2 present.");
        Problems(c => c.Coverage!.Classes["X"] = new ClassCoverage { Present = int.MaxValue, Captured = int.MaxValue, Stub = int.MaxValue })
            .Should().ContainSingle("the sum does not overflow");
    }

    [Theory]
    [InlineData(-1, 0, 0, 0)]
    [InlineData(1, -1, 0, 0)]
    [InlineData(1, 0, -1, 0)]
    [InlineData(1, 0, 0, -1)]
    public void A_negative_count_is_a_problem(int present, int captured, int geometryOnly, int stub)
    {
        Problems(c => c.Coverage!.Classes["X"] = new ClassCoverage { Present = present, Captured = captured, GeometryOnly = geometryOnly, Stub = stub })
            .Should().Equal("coverage.classes['X'] has a negative count.");
    }

    [Fact]
    public void Empty_names_and_null_entries_in_coverage_are_problems()
    {
        Problems(c => c.Coverage!.Classes[""] = new ClassCoverage()).Should().Equal("a coverage.classes key is empty.");
        Problems(c => c.Coverage!.Classes["X"] = null!).Should().Equal("coverage.classes['X'] is null.");
        Problems(c => c.Coverage!.NotCaptured.Add(null!)).Should().Equal("coverage.notCaptured[1] is null.");
        Problems(c => c.Coverage!.NotCaptured.Add(new NotCapturedArea { Area = " ", Reason = "r" })).Should().Equal("coverage.notCaptured[1] has no area.");
        Problems(c => c.Coverage!.NotCaptured.Add(new NotCapturedArea { Area = "a" })).Should().Equal("coverage.notCaptured[1] has no reason.");
        Problems(c => c.Coverage!.NotCaptured[0].Members = [""]).Should().Equal("coverage.notCaptured[0] has a member without a name.");
    }

    // ---- redaction ----

    /// <summary>A project status is an enum here, so that a value that a rule removes is one the table names.</summary>
    private static DocumentCapture WithRemovedValues() => new()
    {
        Nodes =
        {
            ["info"] = new Node
            {
                Class = Db + "ProjectInfo",
                Members =
                {
                    ["Status"] = ValueNode.FromEnum(Db + "ProjectStatus", "OnlyRemoved"),
                    ["Address"] = ValueNode.FromList([ValueNode.FromObject(Db + "Place", []), ValueNode.FromRef("BuiltInCategory.OST_Removed")], ordered: true),
                    ["ClientName"] = ValueNode.FromEnum(Db + "WallKind", "Removed"),
                    ["Kept"] = ValueNode.FromEnum(Db + "WallKind", "Basic")
                },
                Parameters = { new ParameterEntry { Kind = ParameterKinds.BuiltIn, Key = "CLIENT_NAME#2", StorageType = "String", Value = ValueNode.FromString("c") } }
            }
        },
        Types = new Dictionary<string, TypeDef>
        {
            [Db + "Element"] = new(),
            [Db + "ProjectInfo"] = new() { Base = Db + "Element" },
            [Db + "PlaceBase"] = new(),
            [Db + "Place"] = new() { Base = Db + "PlaceBase" },
            [Db + "ProjectStatus"] = new() { Values = Numbers(("OnlyRemoved", 4)) },
            [Db + "WallKind"] = new() { Values = Numbers(("Basic", 0), ("Removed", 9)) },
            [TypeUses.BuiltInCategory] = new() { Values = Numbers(("OST_Removed", -5)) },
            [TypeUses.BuiltInParameter] = new() { Values = Numbers(("CLIENT_NAME", -6)) }
        }
    };

    [Fact]
    public void A_name_that_only_a_removed_value_used_leaves_the_table()
    {
        var capture = WithRemovedValues();
        DocumentCaptureValidator.Validate(capture).Should().BeEmpty();

        var redacted = CaptureRedactor.Redact(capture);

        redacted.Types!.Keys.Should().BeEquivalentTo(Db + "Element", Db + "ProjectInfo", Db + "WallKind", TypeUses.BuiltInParameter);
        redacted.Types[Db + "WallKind"].Values.Should().Equal(Numbers(("Basic", 0)));
        redacted.Types[Db + "ProjectInfo"].Base.Should().Be(Db + "Element");
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
        capture.Types!.Should().HaveCount(8, "the argument is not changed");
    }

    [Fact]
    public void Redacting_the_sections_again_changes_nothing()
    {
        var capture = WithRemovedValues();
        capture.Coverage = new CaptureCoverage { NotCaptured = { new NotCapturedArea { Area = Path, Reason = Path } } };
        var once = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(CaptureRedactor.Redact(once)).Should().Be(CanonicalJson.Serialize(once));
        CaptureRedactor.Redact(once, categories: ["client"]).Warnings.Should().Equal(once.Warnings);
    }

    /// <summary>Base points lose their geometry, and the face materials with it.</summary>
    [Fact]
    public void A_name_that_only_dropped_geometry_used_leaves_the_table()
    {
        var shape = new GeometryBlob { Primitives = { GeometrySamples.Line(GeometrySamples.P(0, 0, 0), GeometrySamples.P(1, 0, 0)) } };
        var capture = new DocumentCapture
        {
            Nodes =
            {
                ["b"] = new Node
                {
                    Class = Db + "BasePoint",
                    Geometry = new NodeGeometry { Shapes = { new PlacedShape { Shape = GeometryHasher.Shape(shape), FaceMaterials = ["BuiltInCategory.OST_Face"] } } }
                }
            },
            Geometry = { [GeometryHasher.Shape(shape)] = shape },
            Types = new Dictionary<string, TypeDef>
            {
                [Db + "BasePoint"] = new(), [Db + "Line"] = new(), [TypeUses.BuiltInCategory] = new() { Values = Numbers(("OST_Face", 1)) }
            }
        };

        CaptureRedactor.Redact(capture).Types!.Keys.Should().Equal(Db + "BasePoint");
    }

    [Fact]
    public void Paths_are_found_in_the_sections()
    {
        var capture = new DocumentCapture
        {
            Nodes = { ["n"] = new Node { Class = "X", Members = { ["E"] = ValueNode.FromEnum(Path, "A"), ["F"] = ValueNode.FromEnum("F", Path) } } },
            Types = new Dictionary<string, TypeDef>
            {
                ["X"] = new() { Base = Path }, [Path] = new() { Values = Numbers(("A", 1)) }, ["F"] = new() { Values = Numbers((Path, 1)) }
            },
            Coverage = new CaptureCoverage
            {
                Classes = { ["X"] = new ClassCoverage { Present = 1, Captured = 1 } },
                NotCaptured = { new NotCapturedArea { Area = "in " + Path, Reason = "see " + Path }, new NotCapturedArea { Area = "links", Reason = "other files" } }
            }
        };

        var redacted = CaptureRedactor.Redact(capture);

        CanonicalJson.Serialize(redacted).Should().NotContain("ada");
        redacted.Types!.Keys.Should().Equal("X");
        redacted.Coverage!.NotCaptured.Select(a => (a.Area, a.Reason)).Should().Equal(
            (CaptureRedactor.Redacted, CaptureRedactor.Redacted), ("links", "other files"));
        redacted.Coverage.Classes["X"].Present.Should().Be(1);
        DocumentCaptureValidator.Validate(redacted).Should().BeEmpty();
    }

    [Fact]
    public void Redaction_does_not_add_the_sections()
    {
        var redacted = CaptureRedactor.Redact(new DocumentCapture { Nodes = { ["n"] = new Node { Class = "X" } } });

        redacted.Types.Should().BeNull();
        redacted.Coverage.Should().BeNull();
    }
}
