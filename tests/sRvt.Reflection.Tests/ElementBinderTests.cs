using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Reflection.Binding;

namespace sRvt.Reflection.Tests;

/// <summary>The element binder over plain types shaped like Revit's elements, which a document's static factory makes.</summary>
public class ElementBinderTests
{
    public sealed class Doc
    {
        public List<object> Made { get; } = [];
    }

    public sealed class Id(string key)
    {
        public string Key { get; } = key;
    }

    /// <summary>Shaped like Revit's Level: its factory, and lookups that only look like one.</summary>
    public class Storey
    {
        private Id? _type;
        private double _elevation;

        public double Elevation
        {
            get => _elevation;
            set => _elevation = value < 1000 ? value : throw new ArgumentOutOfRangeException(nameof(value), "too high");
        }

        public double ProjectElevation => _elevation;

        public Id? GetKind() => _type;
        public void SetKind(Id type) => _type = type;
        public void SetCurve(int end, double value) => throw new InvalidOperationException();
        public Storey Duplicate(string name) => new();

        public static Storey Create(Doc document, double elevation)
        {
            var made = new Storey { Elevation = elevation };
            document.Made.Add(made);
            return made;
        }

        public static Id GetNearestId(Doc document, double elevation) => throw new InvalidOperationException("not a factory");
        public static Storey Parse(string text) => throw new InvalidOperationException("not in a document");
    }

    public sealed class Overloaded
    {
        public string Made { get; private set; } = "";

        public static Overloaded Create(Doc document, string name) => new() { Made = "name" };
        public static Overloaded Create(Doc document, string name, IList<int> categories) => new() { Made = "name, categories" };
        public static Overloaded Create(Doc document, string name, Id filter) => new() { Made = "name, filter" };
    }

    public sealed class Twin
    {
        public static Twin Create(Doc document, string name) => new();
        public static Twin CreateTwin(Doc document, string name) => new();
    }

    /// <summary>Shaped like Revit's ParameterFilterElement: the second factory makes a filter that selects everything in its categories.</summary>
    public sealed class FilterElement
    {
        public string Made { get; private set; } = "";

        public static FilterElement Create(Doc aDocument, string name, ICollection<int> categories, Rules elementFilter) => new() { Made = "with rules" };
        public static FilterElement Create(Doc aDocument, string name, ICollection<int> categories) => new() { Made = "without rules" };
    }

    public sealed class Rules;

    /// <summary>Shaped like Revit's ViewSheet.</summary>
    public sealed class ViewSheet
    {
        public static ViewSheet Create(Doc document, Id titleBlockTypeId) => new();
        public static ViewSheet CreatePlaceholder(Doc document) => throw new InvalidOperationException("another kind of object");
    }

    /// <summary>Shaped like Revit's ViewSection, whose factory repeats the end of its name, and LinePatternElement, which has a finder.</summary>
    public sealed class ViewSection
    {
        public string Made { get; private set; } = "";

        public static ViewSection CreateSection(Doc document, string name) => new() { Made = "section" };
        public static ViewSection CreateDetail(Doc document, string name) => new() { Made = "detail" };
        public static ViewSection GetSectionByName(Doc document, string name) => new() { Made = "found" };
    }

    /// <summary>Shaped like Revit's ElementType and the classes below it: only an existing one can make another.</summary>
    public class Kind
    {
        public string Name { get; set; } = "";
        public int Weight { get; set; }

        public Kind Duplicate(string name)
        {
            var copy = (Kind)MemberwiseClone();
            copy.Name = name;
            return copy;
        }
    }

    public sealed class StoreyKind : Kind;

    /// <summary>Shaped like Revit's Category: made under a parent by the collection, and set for each side.</summary>
    public sealed class Group
    {
        private readonly Dictionary<Side, int> _weights = [];

        public string Name { get; set; } = "";
        public Group? Parent { get; set; }

        public int? GetWeight(Side side) => _weights.TryGetValue(side, out var weight) ? weight : null;
        public void SetWeight(int weight, Side side) => _weights[side] = weight > 0 ? weight : throw new ArgumentOutOfRangeException(nameof(weight));

        public void SetOrder(int first, int second) => throw new InvalidOperationException("neither is a key");
    }

    public enum Side { Projection, Cut }

    public sealed class Groups
    {
        public Group NewSubgroup(Group parentGroup, string name) => new() { Parent = parentGroup, Name = name };
        public Group NewestOne(string name) => throw new InvalidOperationException("not a maker");
        public Group Find(string name) => throw new InvalidOperationException("not a maker");
    }

    private static readonly ElementBinder Binder = new(typeof(Doc), new ObjectBinder(
        new BinderOptions(_ => throw new InvalidOperationException("nothing is read back here"), _ => null)
        {
            Convert = (value, target) => target == typeof(Id) && value.Kind == ValueKinds.Ref ? new Id(value.Ref!) : null
        }));

    private readonly Doc _document = new();

    private static Dictionary<string, ValueNode> Members(params (string Name, ValueNode Value)[] members)
    {
        var map = new Dictionary<string, ValueNode>();
        foreach (var (name, value) in members)
            map[name] = value;
        return map;
    }

    [Fact]
    public void The_factory_takes_the_document_and_the_member_with_its_parameters_name_unchanged()
    {
        // 13'-1 1/2" in feet: a length goes in as it was recorded.
        var members = Members(("Elevation", ValueNode.FromDouble(13.125)), ("ProjectElevation", ValueNode.FromDouble(1)));

        var made = Binder.Create(typeof(Storey), _document, members);

        made.Should().BeOfType<Storey>().Which.Elevation.Should().Be(13.125);
        _document.Made.Should().Equal(made);
    }

    [Fact]
    public void Without_the_member_nothing_is_called_and_the_problem_is_named()
    {
        var act = () => Binder.Create(typeof(Storey), _document, Members(("Elevation", ValueNode.Denied("determinism"))));
        var none = () => Binder.Create(typeof(Storey), _document, Members());

        act.Should().Throw<NotSupportedException>().WithMessage("*Storey.Create(Doc document, Double elevation)*'elevation'*denied*");
        none.Should().Throw<NotSupportedException>().WithMessage("*no recorded member supplies 'elevation'*");
        _document.Made.Should().BeEmpty();
    }

    [Fact]
    public void The_factory_that_uses_the_most_members_is_called()
    {
        var members = Members(("Name", ValueNode.FromString("n")), ("GetCategories", ValueNode.FromList([ValueNode.FromInteger(1)], ordered: false)));

        Binder.Create(typeof(Overloaded), _document, members).Should().BeOfType<Overloaded>().Which.Made.Should().Be("name, categories");
    }

    [Fact]
    public void Two_factories_that_fit_equally_well_are_not_chosen_between()
    {
        var act = () => Binder.Create(typeof(Twin), _document, Members(("Name", ValueNode.FromString("n"))));

        act.Should().Throw<NotSupportedException>().WithMessage("*Create(*CreateTwin(*equally well*");
    }

    private static Dictionary<string, ValueNode> FilterMembers(ValueNode? rules)
    {
        var members = Members(("Name", ValueNode.FromString("n")), ("GetCategories", ValueNode.FromList([ValueNode.FromInteger(1)], ordered: false)));
        if (rules is not null) members["GetElementFilter"] = rules;
        return members;
    }

    [Fact]
    public void A_filter_whose_rules_cannot_be_bound_is_not_created_without_them()
    {
        foreach (var rules in new[] { ValueNode.Denied("a reference with no target"), ValueNode.FromString("rules") })
        {
            var act = () => Binder.Create(typeof(FilterElement), _document, FilterMembers(rules));

            act.Should().Throw<NotSupportedException>().WithMessage("*GetElementFilter*'elementFilter'*cannot become*Rules*");
        }
    }

    [Fact]
    public void A_filter_recorded_without_rules_is_created_without_them()
    {
        Binder.Create(typeof(FilterElement), _document, FilterMembers(ValueNode.Null())).Should().BeOfType<FilterElement>().Which.Made.Should().Be("without rules");
    }

    [Fact]
    public void A_null_that_only_one_factory_could_take_is_named()
    {
        var act = () => Binder.Create(typeof(Overloaded), _document, Members(("Name", ValueNode.Null())));

        act.Should().Throw<NotSupportedException>().WithMessage("*'name'*null*");
    }

    [Fact]
    public void A_placeholder_is_not_made_in_place_of_a_sheet()
    {
        var act = () => Binder.Create(typeof(ViewSheet), _document, Members(("Name", ValueNode.FromString("n"))));

        act.Should().Throw<NotSupportedException>().WithMessage("*no recorded member supplies 'titleBlockTypeId'*");
    }

    [Fact]
    public void Only_Create_with_an_ending_of_the_type_name_is_a_factory()
    {
        Binder.Create(typeof(ViewSection), _document, Members(("Name", ValueNode.FromString("n")))).Should().BeOfType<ViewSection>().Which.Made.Should().Be("section");
    }

    [Fact]
    public void A_type_without_a_factory_is_said_to_have_none()
    {
        var act = () => Binder.Create(typeof(Id), _document, Members());

        act.Should().Throw<NotSupportedException>().WithMessage("Id has no public method*");
    }

    private static ElementBinder InDocument(params object[] existing) => new(typeof(Doc), new ObjectBinder(
        new BinderOptions(_ => throw new InvalidOperationException("nothing is read back here"), _ => null)
        {
            Convert = (value, target) => target == typeof(Group) && value.Kind == ValueKinds.Ref ? new Group { Name = value.Ref! } : null
        }))
    {
        Makers = _ => [new Groups()],
        Existing = (_, type) => existing.FirstOrDefault(e => e.GetType() == type)
    };

    [Fact]
    public void A_type_without_a_factory_is_duplicated_from_one_of_exactly_its_class()
    {
        var members = Members(("Name", ValueNode.FromString("new")));

        var made = InDocument(new Kind { Weight = 1 }, new StoreyKind { Weight = 2 }).Create(typeof(StoreyKind), _document, members, out var duplicated);

        duplicated.Should().BeTrue();
        made.Should().BeOfType<StoreyKind>().Which.Should().Match<StoreyKind>(k => k.Name == "new" && k.Weight == 2);
    }

    [Fact]
    public void Without_one_of_that_class_to_duplicate_nothing_is_made_and_the_reason_is_given()
    {
        var act = () => InDocument(new Kind()).Create(typeof(StoreyKind), _document, Members(("Name", ValueNode.FromString("new"))));

        act.Should().Throw<NotSupportedException>().WithMessage("*StoreyKind*duplicating*none of exactly that class*");
    }

    [Fact]
    public void A_child_is_made_by_the_collection_under_its_recorded_parent()
    {
        var members = Members(("Name", ValueNode.FromString("child")), ("Parent", ValueNode.FromRef("top")));

        var made = InDocument().Create(typeof(Group), _document, members, out var duplicated);

        duplicated.Should().BeFalse();
        made.Should().BeOfType<Group>().Which.Should().Match<Group>(g => g.Name == "child" && g.Parent!.Name == "top");
        var orphan = () => InDocument().Create(typeof(Group), _document, Members(("Name", ValueNode.FromString("child"))));
        orphan.Should().Throw<NotSupportedException>().WithMessage("*no recorded member supplies 'parentGroup'*");
    }

    [Fact]
    public void A_factory_comes_before_duplicating()
    {
        var made = InDocument(new Storey()).Create(typeof(Storey), _document,
            Members(("Name", ValueNode.FromString("new")), ("Elevation", ValueNode.FromDouble(3))));

        _document.Made.Should().Equal(made);
    }

    private static ValueNode Map(params (string Key, ValueNode Value)[] entries) => ValueNode.FromMap(Members(entries));

    [Fact]
    public void A_map_is_set_entry_by_entry_under_its_enum_key_and_null_is_left_out()
    {
        var group = new Group();

        Binder.TrySet(group, "GetWeight", Map(("Projection", ValueNode.FromInteger(5)), ("Cut", ValueNode.Null()))).Should().BeTrue();

        group.GetWeight(Side.Projection).Should().Be(5);
        group.GetWeight(Side.Cut).Should().BeNull();
        Binder.TrySet(group, "GetOrder", Map(("1", ValueNode.FromInteger(5)))).Should().BeFalse();
    }

    [Fact]
    public void An_entry_that_is_refused_does_not_keep_the_others_from_being_set()
    {
        var group = new Group();

        var act = () => Binder.TrySet(group, "GetWeight", Map(("Cut", ValueNode.FromInteger(-1)), ("Projection", ValueNode.FromInteger(5))));

        act.Should().Throw<ArgumentOutOfRangeException>();
        group.GetWeight(Side.Projection).Should().Be(5);
    }

    [Fact]
    public void What_the_factory_or_a_setter_throws_arrives_unwrapped()
    {
        var create = () => Binder.Create(typeof(Storey), _document, Members(("Elevation", ValueNode.FromDouble(2000))));
        var set = () => Binder.TrySet(new Storey(), "Elevation", ValueNode.FromDouble(2000));

        create.Should().Throw<ArgumentOutOfRangeException>();
        set.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void A_member_is_set_through_its_property_or_its_set_method()
    {
        var storey = new Storey();

        Binder.TrySet(storey, "Elevation", ValueNode.FromDouble(-3.5)).Should().BeTrue();
        Binder.TrySet(storey, "GetKind", ValueNode.FromRef("type")).Should().BeTrue();

        storey.Elevation.Should().Be(-3.5);
        storey.GetKind()!.Key.Should().Be("type");
    }

    [Theory]
    [InlineData("ProjectElevation")] // read-only
    [InlineData("GetCurve")] // its Set method needs more than the value
    [InlineData("Missing")]
    public void A_member_without_a_setter_is_left_alone(string member)
    {
        Binder.TrySet(new Storey(), member, ValueNode.FromDouble(1)).Should().BeFalse();
    }
}
