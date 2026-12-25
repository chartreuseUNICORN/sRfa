using System;
using System.Collections.Generic;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Binding;
using sRvt.Reflection.Walker;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>
/// The binder over plain types shaped like Revit's geometry: private constructors, static factories
/// whose parameter names differ from the members, a base class with indexed end parameters, a
/// coordinate frame, a custom number collection.
/// </summary>
public class ObjectBinderTests
{
    // ---------------------------------------------------------------- types to recreate

    public sealed class Vec(double x, double y)
    {
        public double X { get; } = x;
        public double Y { get; } = y;
    }

    public sealed class Axes
    {
        public Axes()
        {
        }

        public Axes(Vec origin, Vec vec1)
        {
            Origin = origin;
            BasisX = vec1;
        }

        public Vec? Origin { get; set; }
        public Vec? BasisX { get; set; }
    }

    public abstract class Path
    {
        private double _start = double.NegativeInfinity;
        private double _end = double.PositiveInfinity;

        public double GetEnd(int index) => index == 0 ? _start : _end;

        public void Bound(double start, double end)
        {
            if (end <= start)
                throw new InvalidOperationException("The end is before the start.");
            (_start, _end) = (start, end);
        }
    }

    public sealed class Ray : Path
    {
        private Ray(Vec origin, Vec direction) => (Origin, Direction) = (origin, direction);

        public Vec Origin { get; }
        public Vec Direction { get; }

        // Loses the origin and the parameters, as a line through two points does.
        public static Ray Between(Vec end0, Vec end1) => new(end0, new Vec(end1.X - end0.X, end1.Y - end0.Y));

        public static Ray Through(Vec origin, Vec direction) => new(origin, direction);
    }

    public sealed class Round : Path
    {
        private Round(Vec center, double radius) => (Center, Radius) = (center, radius);

        public Vec Center { get; }
        public double Radius { get; }

        // Returns the base type, and wants the angles under names no member has.
        public static Path Make(Vec center, double radius, double startAngle, double endAngle)
        {
            if (radius <= 0)
                throw new ArgumentException("The radius must be positive.");
            var made = new Round(center, radius);
            made.Bound(startAngle, endAngle);
            return made;
        }

        // Same parameters, wrong object: only reading it back can tell.
        public static Path Double(Vec center, double radius, double startAngle, double endAngle) =>
            Make(center, radius * 2, startAngle, endAngle);
    }

    public sealed class Numbers : System.Collections.IEnumerable
    {
        private readonly List<double> _items = [];
        public void Append(double value) => _items.Add(value);
        public System.Collections.IEnumerator GetEnumerator() => _items.GetEnumerator();
    }

    public enum Style { Plain, Fancy }

    public sealed class Poly : Path
    {
        private Poly()
        {
        }

        public int Degree { get; private set; }
        public Numbers Knots { get; private set; } = new();
        public IList<Vec> CtrlPoints { get; private set; } = [];
        public Style Style { get; private set; }
        public bool IsPeriodic { get; private set; }

        public static Poly Create(int degree, Numbers knots, IList<Vec> controlPoints, Style style, bool periodic) =>
            new() { Degree = degree, Knots = knots, CtrlPoints = controlPoints, Style = style, IsPeriodic = periodic };
    }

    public sealed class Tube
    {
        private Tube(Axes axes, double radius) => (Origin, XDir, Radius) = (axes.Origin!, axes.BasisX!, radius);

        public Vec Origin { get; }
        public Vec XDir { get; }
        public double Radius { get; }

        public static Tube Create(Axes frame, double radius) => new(axes: frame, radius);
    }

    /// <summary>Like the end tangents of a spline: a class that takes the ends of a recorded list.</summary>
    public sealed class Leads
    {
        public Vec? First { get; set; }
        public Vec? Last { get; set; }
    }

    public sealed class Bent
    {
        private Bent(IList<Vec> leads) => Leads = leads;

        public IList<Vec> Leads { get; }

        public static Bent Create(Leads leads) => new([leads.First!, leads.Last!]);
    }

    public sealed class Sweep
    {
        private Sweep(Path path) => Profile = path;

        public Path Profile { get; }

        public static Sweep Create(Path along) => new(along);
    }

    public sealed class Sealed
    {
        private Sealed()
        {
        }

        public int Size => 3;
        public static Sealed Instance() => null!;
        public static Sealed Sample { get; } = new();
    }

    // ---------------------------------------------------------------- reading them

    /// <summary>Takes an argument that none of its members show.</summary>
    public sealed class Hidden
    {
        private Hidden(Vec center, Vec hint) => (Center, Hint) = (center, () => hint);

        public Vec Center { get; }
        public Vec Other => new(7, 7);
        internal Func<Vec> Hint { get; }

        public static Hidden Create(Vec center, Vec hint) => new(center, hint);
    }

    /// <summary>Its factory has a default for a member.</summary>
    public sealed class Shell
    {
        private Shell(double size, bool closed) => (Size, Closed) = (size, closed);

        public double Size { get; }
        public bool Closed { get; }

        public static Shell Create(double size, bool isShut = true) => new(size, isShut);
    }

    public sealed class Holder(Shell shell)
    {
        public Shell Shell { get; } = shell;
    }

    /// <summary>Two factories that both pass within the tolerance, the better of which cannot make every object.</summary>
    public sealed class Pair
    {
        private Pair(double a, double b) => (A, B) = (a, b);

        public double A { get; }
        public double B { get; }

        public static Pair Exact(double a, double b) => a < 0 ? throw new ArgumentException("a") : new(a, b);

        public static Pair Rough(double a, double b, int steps = 0) => new(a + 5e-8, b);
    }

    /// <summary>Changes what it is given.</summary>
    public sealed class Shifted
    {
        private Shifted(double value) => Value = value;

        public double Value { get; }

        public static Shifted Create(double value) => new(double.IsInfinity(value) ? 5 : value + 0.001);
    }

    public sealed class Segment(Style type, double length)
    {
        public Style Type { get; } = type;
        public double Length { get; } = length;
    }

    /// <summary>Shaped like Revit's LinePattern: no constructor takes its segments.</summary>
    public sealed class Pattern(string name)
    {
        private IList<Segment> _segments = [];

        public string Name { get; set; } = name;
        public IList<Segment> GetSegments() => _segments;
        public void SetSegments(IList<Segment> segments) =>
            _segments = segments.Count % 2 == 0 ? segments : throw new ArgumentException("odd");
    }

    private sealed class PathDescriptor(Path path) : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration) =>
            configuration.Member(nameof(Path.GetEnd)).Resolve(() =>
            {
                var ends = Variants.Values<double>(2);
                ends.Add(path.GetEnd(0), "0");
                ends.Add(path.GetEnd(1), "1");
                return ends.Consume();
            });
    }

    private static readonly ObjectWalker Walker = new(new WalkerOptions
    {
        TypeResolver = (value, level) => level == typeof(Path) ? new PathDescriptor((Path)value!) : null!
    });

    private static BindingCatalog Catalog()
    {
        var catalog = new BindingCatalog();
        catalog.Aliases[typeof(Path).FullName!] = new Dictionary<string, string>
        {
            ["startAngle"] = "GetEnd/0", ["endAngle"] = "GetEnd/1", ["controlPoints"] = "Missing|CtrlPoints"
        };
        catalog.Aliases[typeof(Tube).FullName!] = new Dictionary<string, string> { ["vec1"] = "XDir", ["BasisX"] = "XDir" };
        catalog.Adjustments[typeof(Path).FullName!] = new BindingAdjustment(nameof(Path.Bound), "GetEnd/0", "GetEnd/1");
        return catalog;
    }

    private static ObjectBinder Binder(BindingCatalog? catalog = null) =>
        new(new BinderOptions(Walker.Walk, name => typeof(ObjectBinderTests).Assembly.GetType(name)) { Catalog = catalog ?? Catalog() });

    private static T Bounded<T>(T path, double start, double end) where T : Path
    {
        path.Bound(start, end);
        return path;
    }

    private static ValueNode Record(object value) => Walker.Walk(value);

    private static void ShouldRecreate(object original, string factory, ObjectBinder? binder = null)
    {
        var record = Record(original);
        var result = (binder ?? Binder()).Create(record);

        result.Problem.Should().BeNull();
        result.Factory.Should().StartWith(factory);
        result.Value.Should().NotBeSameAs(original);
        CanonicalJson.Serialize(Record(result.Value!)).Should().Be(CanonicalJson.Serialize(record));
    }

    // ---------------------------------------------------------------- tests

    public sealed class UnitId(string text)
    {
        public string Text { get; } = text;
    }

    public sealed class Format(UnitId unit)
    {
        public UnitId Unit { get; } = unit;
    }

    /// <summary>Gives every id the version this "release" has, as Revit does.</summary>
    private sealed class UnitIdConverter : IValueConverter
    {
        public bool TryConvert(object value, out ValueNode node)
        {
            node = value is UnitId id ? ValueNode.FromTypeId(TypeIds.WithoutVersion(id.Text) + "-2.0.0") : null!;
            return node is not null;
        }
    }

    [Theory]
    [InlineData("a:feet-1.0.0")]
    [InlineData("a:feet-2.0.0")]
    public void An_id_may_read_back_in_another_version(string recorded)
    {
        var walker = new ObjectWalker(new WalkerOptions { Converters = [new UnitIdConverter()] });
        var binder = new ObjectBinder(new BinderOptions(walker.Walk, name => typeof(ObjectBinderTests).Assembly.GetType(name)) { Catalog = Catalog() });
        var record = Record(new Format(new UnitId("")));
        record.Members!["Unit"] = ValueNode.FromTypeId(recorded);

        var result = binder.Create(record);

        result.Problem.Should().BeNull();
        result.Value.Should().BeOfType<Format>();
    }

    [Fact]
    public void A_constructor_is_bound_by_parameter_name() => ShouldRecreate(new Vec(1.5, -2), "new Vec(");

    [Fact]
    public void Aliases_of_a_base_type_supply_indexed_members_to_a_factory_returning_the_base() =>
        ShouldRecreate(Round.Make(new Vec(1, 2), 3, 0.25, 1.5), "Round.Make(");

    [Fact]
    public void An_alias_can_end_in_a_number_for_a_value_that_is_not_recorded()
    {
        var catalog = Catalog();
        catalog.Aliases[typeof(Path).FullName!] = new Dictionary<string, string>
        {
            ["startAngle"] = "GetEnd/0|=0.25", ["endAngle"] = "GetEnd/1|=1.5"
        };
        var original = Round.Make(new Vec(1, 2), 3, 0.25, 1.5);
        var record = Record(original);
        record.Members!.Remove("GetEnd");

        var result = Binder(catalog).Create(record);

        result.Problem.Should().BeNull();
        CanonicalJson.Serialize(Record(result.Value!)).Should().Be(CanonicalJson.Serialize(Record(original)));
        // A recorded value comes first.
        ShouldRecreate(Round.Make(new Vec(1, 2), 3, 0.5, 1), "Round.Make(", Binder(catalog));
    }

    [Fact]
    public void A_factory_that_builds_something_else_is_rejected_even_when_pinned()
    {
        var catalog = Catalog();
        catalog.Pinned[typeof(Round).FullName!] = "Double(center,radius,startAngle,endAngle)";

        ShouldRecreate(Round.Make(new Vec(1, 2), 3, 0.25, 1.5), "Round.Make(", Binder(catalog));
    }

    [Fact]
    public void A_pinned_factory_is_tried_first()
    {
        var catalog = Catalog();
        catalog.Pinned[typeof(Axes).FullName!] = ".ctor()";
        var original = new Axes(new Vec(1, 2), new Vec(3, 4));

        // Without the pin the constructor with parameters wins the tie.
        ShouldRecreate(original, "new Axes()", Binder(catalog));
    }

    [Fact]
    public void State_no_factory_takes_is_set_by_the_adjustment() =>
        ShouldRecreate(Bounded(Ray.Through(new Vec(1, 1), new Vec(0, 1)), -2, 5), "Ray.Through(");

    [Fact]
    public void State_no_constructor_takes_is_set_by_the_set_method_of_its_member()
    {
        var original = new Pattern("Dash");
        original.SetSegments([new Segment(Style.Plain, 0.25), new Segment(Style.Fancy, 0.5)]);

        ShouldRecreate(original, "new Pattern(");

        var odd = Record(original);
        odd.Members!["GetSegments"].Items!.RemoveAt(1);
        Binder().Create(odd).Problem.Should().Contain("odd");
    }

    [Fact]
    public void Lists_enums_flags_and_custom_collections_are_converted()
    {
        var knots = new Numbers();
        knots.Append(0);
        knots.Append(double.NaN);
        var original = Poly.Create(3, knots, [new Vec(0, 0), new Vec(1, 2)], Style.Fancy, periodic: true);

        ShouldRecreate(Bounded(original, 0, 1), "Poly.Create(");
    }

    [Fact]
    public void A_missing_frame_is_built_from_the_members_around_it() =>
        ShouldRecreate(Tube.Create(new Axes(new Vec(1, 2), new Vec(0, 1)), 4), "Tube.Create(");

    /// <summary>The recorded list has the parameter's name, but cannot become its type.</summary>
    [Fact]
    public void A_list_does_not_supply_a_parameter_that_is_no_collection()
    {
        var catalog = Catalog();
        catalog.Aliases[typeof(Bent).FullName!] = new Dictionary<string, string> { ["First"] = "Leads/0", ["Last"] = "Leads/-1" };

        ShouldRecreate(Bent.Create(new Leads { First = new Vec(1, 2), Last = new Vec(3, 4) }), "Bent.Create(", Binder(catalog));
    }

    [Fact]
    public void A_nested_object_is_bound_by_type_and_recreated_the_same_way() =>
        ShouldRecreate(Sweep.Create(Round.Make(new Vec(0, 0), 1, 0, 1)), "Sweep.Create(");

    [Fact]
    public void A_missing_member_is_named()
    {
        var record = Record(Round.Make(new Vec(1, 2), 3, 0.25, 1.5));
        record.Members!.Remove("Radius");

        var result = Binder().Create(record);

        result.Value.Should().BeNull();
        result.Problem.Should().Contain("Round.Make(").And.Contain("no recorded member supplies 'radius'");
    }

    [Fact]
    public void A_factory_that_throws_is_reported_with_its_message()
    {
        var record = Record(Round.Make(new Vec(1, 2), 3, 0.25, 1.5));
        record.Members!["Radius"] = ValueNode.FromDouble(-1);

        Binder().Create(record).Problem.Should().Contain("ArgumentException: The radius must be positive");
    }

    /// <summary>A capture stores the text. A message is in the language of Revit's interface and can carry ids.</summary>
    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    public void Without_messages_a_problem_gives_the_type_of_an_exception_and_our_own_text(string culture)
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
        try
        {
            ObjectBinder Silent() => new(new BinderOptions(Walker.Walk, name => typeof(ObjectBinderTests).Assembly.GetType(name))
            {
                Catalog = Catalog(), ExceptionMessages = false
            });
            var record = Record(Round.Make(new Vec(1, 2), 3, 0.25, 1.5));

            record.Members!["Radius"] = ValueNode.FromDouble(-1);
            Silent().Create(record).Problem.Should().Contain("): ArgumentException").And.NotContain("must be positive");

            record.Members["Radius"] = ValueNode.FromDouble(1.5);
            record.Members["Extra"] = ValueNode.FromDouble(2.5);
            Silent().Create(record).Problem.Should().Contain("Extra is missing when read back");

            record.Members["Radius"] = new ValueNode { Kind = ValueKinds.Double };
            Silent().Create(record).Problem.Should().Contain("a recorded double cannot become a Double", "that is our own text");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = old;
        }
    }

    /// <summary>Numbers in a problem text have to be the same whatever the language of the computer.</summary>
    [Fact]
    public void Numbers_in_a_problem_are_written_the_same_in_every_language()
    {
        string Problem(string culture)
        {
            var old = System.Globalization.CultureInfo.CurrentCulture;
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo(culture);
            try
            {
                var record = Record(Bounded(Ray.Through(new Vec(1, 1), new Vec(0, 1)), 0, 1));
                return new ObjectBinder(new BinderOptions(
                    value => value is Vec vec ? Record(new Vec(vec.X + 0.25, vec.Y)) : Walker.Walk(value),
                    name => typeof(ObjectBinderTests).Assembly.GetType(name)) { Catalog = Catalog() }).Create(record).Problem!;
            }
            finally
            {
                System.Globalization.CultureInfo.CurrentCulture = old;
            }
        }

        Problem("de-DE").Should().Be(Problem("en-US")).And.Contain("1.25");
    }

    [Fact]
    public void A_malformed_value_is_reported_not_thrown()
    {
        var record = Record(Round.Make(new Vec(1, 2), 3, 0.25, 1.5));
        record.Members!["Radius"] = new ValueNode { Kind = ValueKinds.Double };

        Binder().Create(record).Problem.Should().Contain("a recorded double cannot become a Double");
    }

    [Fact]
    public void Unknown_types_records_without_members_and_types_without_a_working_factory_are_reported()
    {
        Binder().Create(ValueNode.FromObject("No.Such.Type", [])).Problem.Should().Be("No.Such.Type is not a known type.");
        Binder().Create(new ValueNode { Kind = ValueKinds.Object }).Problem.Should().Contain("not an object with a type");
        Binder().Create(Record(Sealed.Sample)).Problem.Should().Contain("Sealed.Instance(): returned null");
    }

    [Fact]
    public void A_number_outside_the_tolerance_does_not_match_and_one_inside_does()
    {
        var record = Record(Bounded(Ray.Through(new Vec(1, 1), new Vec(0, 1)), 0, 1));

        // Recreated exactly, then compared with a record that says otherwise.
        ObjectBinder Drifting(double drift) => new(new BinderOptions(
            value => value is Vec vec ? Record(new Vec(vec.X + drift, vec.Y)) : Walker.Walk(value),
            name => typeof(ObjectBinderTests).Assembly.GetType(name)) { Catalog = Catalog() });

        Drifting(0.5e-7).Create(record).Value.Should().NotBeNull();
        Drifting(2e-7).Create(record).Problem.Should().Contain("reads back as");
        Drifting(0.1).Create(record).Problem.Should().Contain("reads back as 1.1000000000000001 instead of 1");
    }

    [Fact]
    public void A_member_marked_as_not_compared_may_be_absent_when_read_back()
    {
        var record = Record(new Vec(1, 2));
        record.Members!["Note"] = ValueNode.FromString("kept for later");
        Binder().Create(record).Problem.Should().Contain("Note is missing when read back");

        var catalog = Catalog();
        catalog.NotCompared.Add("Note");
        Binder(catalog).Create(record).Value.Should().BeOfType<Vec>();
    }

    [Fact]
    public void A_conversion_is_used_when_no_factory_works_and_on_request()
    {
        var catalog = Catalog();
        catalog.Conversions[typeof(Sealed).FullName!] = _ => Record(new Vec(3, 3));
        catalog.Conversions[typeof(Axes).FullName!] = _ => null;
        var binder = Binder(catalog);

        var result = binder.Create(Record(Sealed.Sample));
        result.Value.Should().BeOfType<Vec>();
        result.Factory.Should().StartWith("converted, new Vec(");
        result.Record!.TypeName.Should().Be(typeof(Vec).FullName, "a caller needs the members the value really has");

        var axes = Record(new Axes(new Vec(1, 2), new Vec(3, 4)));
        binder.Create(axes).Factory.Should().StartWith("new Axes(");
        binder.CreateConverted(axes).Problem.Should().Contain("has no conversion");
    }

    [Fact]
    public void Tallies_count_factories_and_failures_per_recorded_type()
    {
        var binder = Binder();
        var good = Record(Round.Make(new Vec(1, 2), 3, 0.25, 1.5));
        var bad = Record(Round.Make(new Vec(1, 2), 3, 0.25, 1.5));
        bad.Members!.Remove("Radius");

        binder.Create(good);
        binder.Create(bad);
        binder.Create(good);

        var tally = binder.Tallies.Should().ContainSingle().Subject;
        tally.Key.Should().Be(typeof(Round).FullName);
        tally.Value.Created.Should().ContainSingle().Which.Value.Should().Be(2);
        tally.Value.Failed.Should().Be(1);
        tally.Value.FirstProblem.Should().Contain("'radius'");
    }

    // ---------------------------------------------------------------- what reading back does not prove

    [Fact]
    public void An_argument_chosen_by_its_type_alone_is_reported()
    {
        var result = Binder().Create(Record(Hidden.Create(new Vec(1, 2), new Vec(3, 4))));

        ((Hidden)result.Value!).Hint().X.Should().Be(7, "nothing in the record says 3");
        result.Unproven.Should().Contain("'hint'").And.Contain("by its type alone");
        result.Incomplete.Should().BeFalse();
        Binder().Create(Record(new Vec(1, 2))).Unproven.Should().BeNull();
    }

    [Fact]
    public void A_member_the_record_lacks_is_reported_at_any_depth()
    {
        var binder = Binder();
        var record = Record(Shell.Create(1, false));
        record.Members!.Remove("Closed").Should().BeTrue();
        var result = binder.Create(record);

        result.Value.Should().BeOfType<Shell>();
        result.Incomplete.Should().BeTrue();
        result.Unproven.Should().Contain("lacks: Closed");
        binder.Tallies[record.TypeName!].Unproven.Should().Be(1);

        var holder = Record(new Holder(Shell.Create(1)));
        binder.Create(holder).Incomplete.Should().BeFalse();
        holder.Members!["Shell"].Members!.Remove("Closed");
        binder.Create(holder).Incomplete.Should().BeTrue();
    }

    [Fact]
    public void What_is_created_does_not_depend_on_earlier_objects()
    {
        var binder = Binder();
        binder.Create(Record(Pair.Rough(-1, 2))).Factory.Should().StartWith("Pair.Rough(");

        ((Pair)binder.Create(Record(Pair.Exact(1, 2))).Value!).A.Should().Be(1);
    }

    [Theory]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(1e5)]
    public void The_tolerance_does_not_grow_with_the_number(double value)
    {
        var record = Record(Shifted.Create(0));
        record.Members!["Value"] = ValueNode.FromDouble(value);

        Binder().Create(record).Value.Should().BeNull();
    }
}
