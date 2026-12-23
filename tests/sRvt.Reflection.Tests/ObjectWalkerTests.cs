using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Walker;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>
/// The step 1 gate of docs/PROJECT-CAPTURE-PLAN.md: the walker over POCO graphs. Every
/// "it is deterministic" test has a negative control beside it that proves the same assertion
/// can fail, per the plan's "Gates on every step".
/// </summary>
public class ObjectWalkerTests
{
    private static ValueNode Walk(object? root, WalkerOptions? options = null) => new ObjectWalker(options).Walk(root);

    private static string Capture(object? root, WalkerOptions? options = null) => CanonicalJson.Serialize(Walk(root, options));

    // ---- cycles ----------------------------------------------------------------------------

    public sealed class Link
    {
        public string Name { get; set; } = "";
        public Link? Next { get; set; }
    }

    [Fact]
    public void Two_object_cycle_terminates_with_a_cycle_marker()
    {
        var a = new Link { Name = "a" };
        var b = new Link { Name = "b", Next = a };
        a.Next = b;

        var node = Walk(a);

        var bNode = node.Members!["Next"];
        bNode.Kind.Should().Be(ValueKinds.Object);
        bNode.Members!["Name"].AsString.Should().Be("b");
        bNode.Members["Next"].Kind.Should().Be(ValueKinds.Denied);
        bNode.Members["Next"].Reason.Should().Be(ValueReasons.Cycle);
    }

    [Fact]
    public void Self_reference_terminates()
    {
        var a = new Link { Name = "self" };
        a.Next = a;

        Walk(a).Members!["Next"].Reason.Should().Be(ValueReasons.Cycle);
    }

    [Fact]
    public void Shared_but_acyclic_reference_is_inlined_on_both_branches()
    {
        var shared = new Link { Name = "shared" };
        var root = new Pair { Left = shared, Right = shared };

        var node = Walk(root);

        node.Members!["Left"].Kind.Should().Be(ValueKinds.Object);
        node.Members["Right"].Kind.Should().Be(ValueKinds.Object);
    }

    public sealed class Pair
    {
        public Link? Left { get; set; }
        public Link? Right { get; set; }
    }

    // ---- budget ----------------------------------------------------------------------------

    [Fact]
    public void Depth_limit_truncates_and_says_so()
    {
        var root = new Link { Name = "0", Next = new Link { Name = "1", Next = new Link { Name = "2", Next = new Link { Name = "3" } } } };

        var node = Walk(root, new WalkerOptions { MaxDepth = 2 });

        var level1 = node.Members!["Next"];
        level1.Kind.Should().Be(ValueKinds.Object);
        level1.Members!["Name"].AsString.Should().Be("1");
        var level2 = level1.Members["Next"];
        level2.Kind.Should().Be(ValueKinds.Truncated);
        level2.Reason.Should().Be(ValueReasons.MaxDepth);
    }

    public sealed class Bag
    {
        public List<int> Numbers { get; set; } = [];
    }

    [Fact]
    public void Collection_size_limit_truncates_and_says_so()
    {
        var bag = new Bag { Numbers = Enumerable.Range(0, 10).ToList() };

        var list = Walk(bag, new WalkerOptions { MaxCollectionSize = 4 }).Members!["Numbers"];

        list.Kind.Should().Be(ValueKinds.List);
        list.Ordered.Should().BeTrue();
        list.Items.Should().HaveCount(5);
        list.Items!.Take(4).Select(i => i.AsInteger).Should().Equal(0L, 1L, 2L, 3L);
        list.Items[4].Kind.Should().Be(ValueKinds.Truncated);
        list.Items[4].Reason.Should().Be(ValueReasons.MaxCollectionSize);
        list.Items[4].Count.Should().BeNull("the walker stops reading at the budget, so the real size is unknown");
    }

    [Fact]
    public void Collection_at_the_limit_is_not_marked_truncated()
    {
        var bag = new Bag { Numbers = [1, 2, 3, 4] };

        var list = Walk(bag, new WalkerOptions { MaxCollectionSize = 4 }).Members!["Numbers"];

        list.Items.Should().HaveCount(4);
        list.Items!.Should().NotContain(i => i.Kind == ValueKinds.Truncated);
    }

    // ---- collection order ------------------------------------------------------------------

    public sealed class Tags
    {
        public HashSet<string> Members { get; set; } = [];
        public List<string> Sequence { get; set; } = [];
    }

    private static readonly string[] Words =
        ["walls", "doors", "floors", "roofs", "ceilings", "stairs", "ramps", "windows", "columns", "beams", "rooms", "areas"];

    [Fact]
    public void Unordered_set_serialises_identically_under_shuffled_input()
    {
        var forward = new Tags { Members = new HashSet<string>(Words) };
        var shuffled = new Tags { Members = new HashSet<string>(Words.Skip(5).Concat(Words.Take(5)).Reverse()) };

        // Preconditions: same items, enumerated in a different order, or the test proves nothing.
        shuffled.Members.SetEquals(forward.Members).Should().BeTrue();
        shuffled.Members.ToList().Should().NotEqual(forward.Members.ToList());

        Capture(shuffled).Should().Be(Capture(forward));
        Walk(forward).Members!["Members"].Ordered.Should().BeFalse();
    }

    [Fact]
    public void Ordered_list_reversed_produces_different_bytes()
    {
        // Negative control for the set test: the same comparison must fail when order is meaningful.
        var forward = new Tags { Sequence = Words.ToList() };
        var reversed = new Tags { Sequence = Words.Reverse().ToList() };

        Capture(reversed).Should().NotBe(Capture(forward));
        Walk(forward).Members!["Sequence"].Ordered.Should().BeTrue();
    }

    [Fact]
    public void List_marked_unordered_by_policy_is_sorted()
    {
        var options = new WalkerOptions { IsUnorderedMember = (type, name) => type == typeof(Tags) && name == nameof(Tags.Sequence) };
        var forward = new Tags { Sequence = Words.ToList() };
        var reversed = new Tags { Sequence = Words.Reverse().ToList() };

        Capture(reversed, options).Should().Be(Capture(forward, options));
    }

    [Fact]
    public void Unordered_set_over_budget_is_truncated_whole()
    {
        var options = new WalkerOptions { MaxCollectionSize = 3 };
        var forward = new Tags { Members = new HashSet<string>(Words) };
        var shuffled = new Tags { Members = new HashSet<string>(Words.Reverse()) };

        Capture(shuffled, options).Should().Be(Capture(forward, options));
        Walk(forward, options).Members!["Members"].Should().BeEquivalentTo(
            new { Kind = ValueKinds.Truncated, Reason = ValueReasons.MaxCollectionSize, Count = (int?)null });
    }

    // ---- errors ----------------------------------------------------------------------------

    public sealed class Faulty
    {
        public const string Secret = "secret-message-4711";

        public int Before => 1;
        public int Boom => throw new InvalidOperationException(Secret);
        public int GetBoom() => throw new ArgumentException(Secret);
        public int Zafter => 2;
    }

    [Fact]
    public void Throwing_getter_yields_error_and_the_walk_continues()
    {
        var node = Walk(new Faulty());

        node.Members!["Boom"].Kind.Should().Be(ValueKinds.Error);
        node.Members["Boom"].TypeName.Should().Be("System.InvalidOperationException");
        node.Members["GetBoom"].TypeName.Should().Be("System.ArgumentException");
        node.Members["Before"].AsInteger.Should().Be(1);
        node.Members["Zafter"].AsInteger.Should().Be(2);
    }

    [Fact]
    public void Exception_message_is_absent_from_the_output()
    {
        Capture(new Faulty()).Should().NotContain(Faulty.Secret);
    }

    // ---- policy layer 1: global denies -----------------------------------------------------

    /// <summary>Stands in for Autodesk.Revit.DB.Transaction: the rule matches the type's name.</summary>
    public sealed class Transaction;

    public sealed class Dangerous : IDisposable
    {
        public int Calls;

        public int SetFoo() => ++Calls;
        public int DeleteAll() => ++Calls;
        public int NewThing() => ++Calls;
        public int Save() => ++Calls;
        public void Dispose() => Calls++;
        public void Touch() => Calls++;
        public int GetWith(Transaction transaction) => ++Calls;

        public int Settings => 3;
        public int Address => 4;
    }

    private sealed class DangerousDescriptor : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration)
        {
            // Layer 1 decides before descriptors: even an explicit Evaluate cannot reach these.
            configuration.Member(nameof(Dangerous.SetFoo)).Evaluate();
            configuration.Member(nameof(Dangerous.GetWith)).Resolve(() => -1);
        }
    }

    [Fact]
    public void Denied_by_name_members_are_never_invoked()
    {
        var target = new Dangerous();
        var options = new WalkerOptions { TypeResolver = (_, type) => type == typeof(Dangerous) ? new DangerousDescriptor() : null! };

        var node = Walk(target, options);

        target.Calls.Should().Be(0);
        node.Members!.Keys.Should().NotContain(["SetFoo", "DeleteAll", "NewThing", "Save", "Dispose", "Touch", "GetWith"]);
    }

    [Fact]
    public void Prefix_rule_stops_at_a_word_boundary()
    {
        var node = Walk(new Dangerous());

        node.Members!["Settings"].AsInteger.Should().Be(3);
        node.Members["Address"].AsInteger.Should().Be(4);
    }

    // ---- policy layer 3: determinism deny-list ---------------------------------------------

    public sealed class Volatile
    {
        private int _reads;

        public string Name => "stable";
        public int ReadCount => ++_reads;
    }

    [Fact]
    public void Determinism_deny_list_makes_a_volatile_member_capture_stable()
    {
        var options = new WalkerOptions();
        options.DeterminismDenyList.Add("Volatile.ReadCount");
        var target = new Volatile();

        var first = Capture(target, options);
        var second = Capture(target, options);

        second.Should().Be(first);
        Walk(target, options).Members!["ReadCount"].Reason.Should().Be(ValueReasons.Determinism);
    }

    [Fact]
    public void Removing_the_deny_list_entry_makes_the_double_capture_differ()
    {
        // Negative control: the same double capture, with the entry removed, must fail.
        var options = new WalkerOptions();
        options.DeterminismDenyList.Add("Volatile.ReadCount");
        options.DeterminismDenyList.Remove("Volatile.ReadCount");
        var target = new Volatile();

        var first = Capture(target, options);
        var second = Capture(target, options);

        second.Should().NotBe(first);
    }

    public sealed class Hashy
    {
        public int Value => 5;
        public override int GetHashCode() => base.GetHashCode();
        public override bool Equals(object? obj) => ReferenceEquals(this, obj);
        public override string ToString() => DateTime.Now.Ticks.ToString();
    }

    [Fact]
    public void GetHashCode_and_ToString_are_denied_by_default()
    {
        var node = Walk(new Hashy());

        // The deny-list outranks the method default, so ToString is recorded rather than omitted.
        node.Members!["GetHashCode"].Reason.Should().Be(ValueReasons.Determinism);
        node.Members["ToString"].Reason.Should().Be(ValueReasons.Determinism);
        node.Members["Value"].AsInteger.Should().Be(5);
    }

    // ---- node boundary ---------------------------------------------------------------------

    public sealed class Entity
    {
        public string Key { get; set; } = "";
        public Entity? Type { get; set; }
        public List<Entity> Hosted { get; set; } = [];
    }

    [Fact]
    public void Node_boundary_emits_refs_not_inline_objects()
    {
        var type = new Entity { Key = "type-1" };
        var root = new Entity { Key = "inst-1", Type = type, Hosted = [new Entity { Key = "h-2" }, new Entity { Key = "h-1" }] };
        var options = new WalkerOptions { NodeKey = o => o is Entity e ? e.Key : null };

        var node = Walk(root, options);

        node.Kind.Should().Be(ValueKinds.Object, "the root is the node being captured, never a ref to itself");
        node.Members!["Type"].Should().BeEquivalentTo(new { Kind = ValueKinds.Ref, Ref = "type-1" });
        node.Members["Hosted"].Items!.Select(i => (i.Kind, i.Ref)).Should().Equal((ValueKinds.Ref, "h-2"), (ValueKinds.Ref, "h-1"));
    }

    // ---- converters ------------------------------------------------------------------------

    private sealed class GuidAsTypeId : IValueConverter
    {
        public bool TryConvert(object value, [NotNullWhen(true)] out ValueNode? node)
        {
            node = value is Guid g ? ValueNode.FromTypeId("guid:" + g.ToString("N")) : null;
            return node is not null;
        }
    }

    public sealed class WithGuid
    {
        public Guid Id { get; set; } = new("0f8fad5b-d9cb-469f-a165-70867728950e");
    }

    [Fact]
    public void Converter_is_consulted_before_generic_handling()
    {
        var node = Walk(new WithGuid(), new WalkerOptions { Converters = [new GuidAsTypeId()] });

        node.Members!["Id"].Kind.Should().Be(ValueKinds.TypeId);
        node.Members["Id"].AsString.Should().Be("guid:0f8fad5bd9cb469fa16570867728950e");
    }

    // ---- policy layer 2: descriptors -------------------------------------------------------

    public sealed class Grid
    {
        public int Evaluations;

        public double GetCell(int index)
        {
            Evaluations++;
            return index * 1.5;
        }

        public int Hidden => 42;
    }

    private sealed class GridDescriptor(Grid grid) : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration)
        {
            // Added out of key order on purpose: the map must come out in ordinal key order.
            configuration.Member(nameof(Grid.GetCell)).Resolve(() => Variants.Values<double>(3)
                .Add(grid.GetCell(2), "c")
                .Add(grid.GetCell(0), "a")
                .Add(grid.GetCell(1), "b")
                .Consume());
            configuration.Member(nameof(Grid.Hidden)).Disable();
            configuration.Extension("CellCount").Register(() => 3);
        }
    }

    private static WalkerOptions GridOptions() => new()
    {
        TypeResolver = (obj, type) => obj is Grid grid && type == typeof(Grid) ? new GridDescriptor(grid) : null!
    };

    [Fact]
    public void Descriptor_resolved_parametric_method_emits_a_keyed_map_in_stable_key_order()
    {
        var node = Walk(new Grid(), GridOptions());

        var cells = node.Members!["GetCell"];
        cells.Kind.Should().Be(ValueKinds.Map);
        cells.Entries!.Keys.Should().BeEquivalentTo(["a", "b", "c"]);
        cells.Entries["a"].AsDouble.Should().Be(0);
        cells.Entries["c"].AsDouble.Should().Be(3);

        var json = Capture(new Grid(), GridOptions());
        json.IndexOf("\"a\"", StringComparison.Ordinal).Should().BeLessThan(json.IndexOf("\"b\"", StringComparison.Ordinal));
        json.IndexOf("\"b\"", StringComparison.Ordinal).Should().BeLessThan(json.IndexOf("\"c\"", StringComparison.Ordinal));
    }

    [Fact]
    public void Parametric_method_without_a_descriptor_is_not_invoked()
    {
        var grid = new Grid();

        var node = Walk(grid);

        grid.Evaluations.Should().Be(0);
        node.Members!.Should().NotContainKey("GetCell");
    }

    [Fact]
    public void Descriptor_disable_and_extension_are_honoured()
    {
        var node = Walk(new Grid(), GridOptions());

        node.Members!["Hidden"].Should().BeEquivalentTo(new { Kind = ValueKinds.Denied, Reason = ValueReasons.Disabled });
        node.Members["CellCount"].AsInteger.Should().Be(3);
    }

    // ---- encoding --------------------------------------------------------------------------

    public enum Shade { Light, Dark }

    public sealed class Scalars
    {
        public double Pi => Math.PI;
        public double NotANumber => double.NaN;
        public double Infinite => double.NegativeInfinity;
        public float Single => 0.5f;
        public long Big => long.MaxValue;
        public Shade Shade => Shade.Dark;
        public string? Nothing => null;
        public bool Flag => true;
        public Dictionary<string, int> Lookup => new() { ["b"] = 2, ["a"] = 1 };
    }

    [Fact]
    public void Scalars_are_encoded_by_kind_with_invariant_doubles()
    {
        var node = Walk(new Scalars());

        node.TypeName.Should().Be("sRvt.Reflection.Tests.ObjectWalkerTests+Scalars");
        node.Members!["Pi"].AsDouble.Should().Be(Math.PI);
        node.Members["NotANumber"].Should().BeEquivalentTo(new { Kind = ValueKinds.Double, AsString = "NaN" });
        node.Members["Infinite"].AsString.Should().Be("-Infinity");
        node.Members["Single"].AsDouble.Should().Be(0.5);
        node.Members["Big"].AsInteger.Should().Be(long.MaxValue);
        node.Members["Shade"].Should().BeEquivalentTo(new { Kind = ValueKinds.Enum, AsString = "Dark", TypeName = "sRvt.Reflection.Tests.ObjectWalkerTests+Shade" });
        node.Members["Nothing"].Kind.Should().Be(ValueKinds.Null);
        node.Members["Flag"].AsBool.Should().BeTrue();
        node.Members["Lookup"].Kind.Should().Be(ValueKinds.Map);
        node.Members["Lookup"].Entries!["a"].AsInteger.Should().Be(1);
        Capture(new Scalars()).Should().Contain("\"asDouble\": 3.1415926535897931");
    }

    [Fact]
    public void Capture_round_trips_through_the_canonical_serializer()
    {
        var json = Capture(new Scalars());

        var reread = CanonicalJson.Deserialize<ValueNode>(json);

        CanonicalJson.Serialize(reread).Should().Be(json);
    }

    // ---- stored state only -----------------------------------------------------------------

    public class Shelf
    {
        public int Width => 1;
        public int GetDepth() => 2;
        public void SetDepth(int depth, bool regenerate) => throw new InvalidOperationException();
        public int GetItems() => 3;
        public virtual int GetArea() => 4;
        public bool CanMove() => true;
        public int Count() => 5;
        public int GetLabel(int index) => index;
        public int GetSecret() => throw new InvalidOperationException();
        public int GetLock() => throw new InvalidOperationException();
        public void SetLock(int value) => throw new InvalidOperationException();
    }

    public sealed class TallShelf : Shelf
    {
        public override int GetArea() => 40;
        public int GetHeight() => 6;
        public void SetItems(int items) => throw new InvalidOperationException();
    }

    private sealed class ShelfDescriptor : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration)
        {
            configuration.Member(nameof(Shelf.GetSecret)).Disable();
            configuration.Member(nameof(Shelf.GetLock)).Disable();
            configuration.Member(nameof(Shelf.GetLabel)).Resolve(() => 7);
        }
    }

    private static (ValueNode Node, List<string> LeftOut) WalkStored(object root, params string[] kept)
    {
        var leftOut = new List<string>();
        var node = Walk(root, new WalkerOptions
        {
            KeptMethods = new HashSet<string>(kept, StringComparer.Ordinal),
            MethodLeftOut = leftOut.Add,
            TypeResolver = (_, level) => level == typeof(Shelf) ? new ShelfDescriptor() : null!
        });
        return (node, leftOut.Select(m => m.Substring(m.LastIndexOfAny(['.', '+'], m.LastIndexOf('.') - 1) + 1)).OrderBy(m => m, StringComparer.Ordinal).ToList());
    }

    [Fact]
    public void A_method_is_recorded_only_with_a_setter_a_descriptor_or_an_exception()
    {
        var (node, leftOut) = WalkStored(new Shelf(), "Shelf.GetItems");

        node.Members!.Keys.Should().BeEquivalentTo("Width", "GetDepth", "GetItems", "GetLabel", "GetLock");
        node.Members["GetLock"].Reason.Should().Be(ValueReasons.Disabled, "it is state, so leaving it out is said on the object");
        leftOut.Should().Equal("Shelf.CanMove", "Shelf.Count", "Shelf.GetArea", "Shelf.GetSecret");
    }

    private sealed class Bar(bool? shaped)
    {
        public bool IsShaped() => shaped ?? throw new InvalidOperationException();
        public bool IsFree => shaped == false;
        public int GetShape() => shaped == true ? 1 : throw new InvalidOperationException();
        public int GetFree() => shaped == false ? 2 : throw new InvalidOperationException();
    }

    [Fact]
    public void A_method_with_a_check_is_read_only_where_the_check_says_it_applies()
    {
        var leftOut = new List<string>();
        ValueNode Read(bool? shaped, string check = "IsShaped") => Walk(new Bar(shaped), new WalkerOptions
        {
            KeptMethods = new HashSet<string>(StringComparer.Ordinal) { "Bar.GetShape", "Bar.GetFree" },
            AppliesWhen = new Dictionary<string, string> { ["Bar.GetShape"] = check, ["Bar.GetFree"] = "IsFree" },
            MethodLeftOut = leftOut.Add
        });

        var shaped = Read(true);
        shaped.Members!["GetShape"].AsInteger.Should().Be(1);
        shaped.Members.Should().NotContainKey("GetFree", "it does not apply, which is not an error");
        Read(false).Members!["GetFree"].AsInteger.Should().Be(2);
        Read(null).Members!["GetShape"].Kind.Should().Be(ValueKinds.Error, "nobody knows whether it applies");
        leftOut.Should().NotContain(m => m.EndsWith("GetShape") || m.EndsWith("GetFree"), "the capture reads them");
        Read(true, "IsMisspelled").Members!["GetShape"].Kind.Should().Be(ValueKinds.Error, "a check that is not there must show");
    }

    private class Track(bool bound, bool closed)
    {
        public bool IsBound => bound;
        public bool IsClosed() => closed;
        public double Period => closed ? 6 : throw new InvalidOperationException();
        public double Length => bound || closed ? 3 : throw new InvalidOperationException();
        public double Gap => closed ? throw new InvalidOperationException() : 1;
        public double GetWidth() => closed ? 2 : throw new InvalidOperationException();
        public void SetWidth(double width) => _ = width;
    }

    private sealed class Loop(bool bound, bool closed) : Track(bound, closed);

    [Theory]
    [InlineData(false, false, "Gap")]
    [InlineData(true, false, "Gap", "Length")]
    [InlineData(false, true, "GetWidth", "Length", "Period")]
    public void A_property_or_a_stored_method_is_absent_where_its_check_says_that_it_does_not_apply(bool bound, bool closed, params string[] read)
    {
        var leftOut = new List<string>();
        var node = Walk(new Loop(bound, closed), new WalkerOptions
        {
            KeptMethods = new HashSet<string>(StringComparer.Ordinal),
            AppliesWhen = new Dictionary<string, string>
            {
                ["Track.Period"] = "IsClosed",
                ["Track.Length"] = "IsBound | IsClosed",
                ["Track.Gap"] = "!IsClosed",
                ["Track.GetWidth"] = "IsClosed"
            },
            MethodLeftOut = leftOut.Add
        });

        node.Members!.Keys.Should().BeEquivalentTo(read.Append("IsBound"));
        node.Members.Values.Should().NotContain(v => v.Kind == ValueKinds.Error);
        leftOut.Should().OnlyContain(m => m.EndsWith("IsClosed"), "a member that does not apply is not missing");
    }

    [Fact]
    public void A_property_whose_check_cannot_be_read_is_an_error_in_its_place()
    {
        var node = Walk(new Loop(true, true), new WalkerOptions { AppliesWhen = new Dictionary<string, string> { ["Track.Period"] = "!IsMisspelled" } });
        node.Members!["Period"].Kind.Should().Be(ValueKinds.Error);
        node.Members["Length"].AsDouble.Should().Be(3);
    }

    /// <summary>For a descriptor that reads a collection which must not be cut.</summary>
    [Fact]
    public void Ready_made_maps_and_lists_have_an_order_of_their_own_and_every_repeat()
    {
        KeyValuePair<string, ValueNode> Entry(string key, int value) => new(key, ValueNode.FromInteger(value));

        var map = ObjectWalker.MapOf([Entry("b", 2), Entry("a", 1), Entry("b", 1)]);
        map.Entries!.Keys.Should().BeEquivalentTo("a", "b", "b#2");
        CanonicalJson.Serialize(ObjectWalker.MapOf([Entry("b", 1), Entry("b", 2), Entry("a", 1)])).Should().Be(CanonicalJson.Serialize(map));

        var list = ObjectWalker.UnorderedListOf(new[] { 3, 1, 2 }.Select(i => ValueNode.FromInteger(i)));
        list.Ordered.Should().BeFalse();
        list.Items!.Select(i => i.AsInteger).Should().Equal(1, 2, 3);
    }

    /// <summary>GetArea is left out at the derived level and not read at the base level either; SetItems belongs to the derived class.</summary>
    [Fact]
    public void Setters_and_exceptions_count_at_every_level_of_the_object()
    {
        var (node, leftOut) = WalkStored(new TallShelf());
        node.Members!.Keys.Should().BeEquivalentTo("Width", "GetDepth", "GetItems", "GetLabel", "GetLock");
        leftOut.Should().Equal("Shelf.CanMove", "Shelf.Count", "Shelf.GetSecret", "TallShelf.GetArea", "TallShelf.GetHeight");

        WalkStored(new TallShelf(), "Shelf.GetArea").Node.Members!["GetArea"].AsInteger.Should().Be(40);
    }

    [Fact]
    public void Without_the_rule_every_reading_method_is_recorded()
    {
        Walk(new Shelf()).Members!.Keys.Should().Contain(["CanMove", "Count", "GetArea", "GetItems"]);
    }

    // ---- members that need an argument ----

    private class Cabinet
    {
        public int this[int drawer] => throw new InvalidOperationException();
        public int GetDrawer(int index) => throw new InvalidOperationException();
        public int GetDrawer(string name) => throw new InvalidOperationException();
        public bool IsLocked(int index) => throw new InvalidOperationException();
        public int GetWidth() => 1;
        public void SetWidth(int width) => throw new InvalidOperationException();
        public int GetWidth(int index) => throw new InvalidOperationException();
        public int GetHeight() => 2;
        public int GetHeight(int index) => throw new InvalidOperationException();
        public int Open(int index) => throw new InvalidOperationException();
        public int CreateDrawer(int index) => throw new InvalidOperationException();
        public void GetNothing(int index) => throw new InvalidOperationException();
        public int GetInside(Transaction transaction) => throw new InvalidOperationException();
        public int GetSecret(int index) => throw new InvalidOperationException();
        public int GetSession(int index) => throw new InvalidOperationException();
        public int GetStamp(int index) => throw new InvalidOperationException();
        public virtual int GetLabel(int index) => throw new InvalidOperationException();
        public int GetShelf(int index) => throw new InvalidOperationException();
    }

    private sealed class SteelCabinet : Cabinet
    {
        public override int GetLabel(int index) => throw new InvalidOperationException();
        public int GetGauge(int index) => throw new InvalidOperationException();
        public int GetShelf() => 3;
        public void SetShelf(int shelf) => throw new InvalidOperationException();
    }

    private sealed class CabinetDescriptor(bool resolves) : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration)
        {
            configuration.Member(nameof(Cabinet.GetSecret)).Disable();
            if (resolves)
                configuration.Member(nameof(Cabinet.GetDrawer)).Resolve(() => 7);
        }
    }

    private static List<string> Skipped(ObjectWalker walker, List<string> reported, object root)
    {
        reported.Clear();
        walker.Walk(root);
        return reported.Select(m => m.Substring(m.LastIndexOfAny(['.', '+'], m.LastIndexOf('.') - 1) + 1)).ToList();
    }

    private static ObjectWalker SkippedWalker(List<string> reported, Func<object, bool> resolves) => new(new WalkerOptions
    {
        KeptMethods = new HashSet<string>(StringComparer.Ordinal),
        DeniedMembers = new HashSet<string>(StringComparer.Ordinal) { "Cabinet.GetSession" },
        DeterminismDenyList = new HashSet<string>(StringComparer.Ordinal) { "Cabinet.GetStamp" },
        TypeResolver = (value, level) => level == typeof(Cabinet) ? new CabinetDescriptor(resolves(value!)) : null!,
        MemberSkipped = reported.Add
    });

    /// <summary>
    /// Not GetWidth and GetHeight, which have an overload that is read or left out, not the actions Open and
    /// CreateDrawer, and not what a descriptor or a list denies.
    /// </summary>
    [Fact]
    public void A_member_that_would_be_read_but_for_its_argument_is_reported_once()
    {
        var reported = new List<string>();

        Skipped(SkippedWalker(reported, _ => false), reported, new Cabinet()).Should().BeEquivalentTo(
            "Cabinet.Item", "Cabinet.GetDrawer", "Cabinet.IsLocked", "Cabinet.GetLabel", "Cabinet.GetShelf");
        reported.Should().OnlyContain(m => m.StartsWith("sRvt.Reflection.Tests.ObjectWalkerTests"));
    }

    [Fact]
    public void A_skipped_member_is_named_by_the_most_derived_class_and_not_when_another_level_records_the_name()
    {
        var reported = new List<string>();

        Skipped(SkippedWalker(reported, _ => false), reported, new SteelCabinet()).Should().BeEquivalentTo(
            "Cabinet.Item", "Cabinet.GetDrawer", "Cabinet.IsLocked", "SteelCabinet.GetLabel", "SteelCabinet.GetGauge");
    }

    /// <summary>As a curve with ends and one without: the first object must not decide for the type.</summary>
    [Fact]
    public void A_member_that_a_descriptor_resolves_for_one_object_is_reported_at_the_first_that_lacks_it()
    {
        var reported = new List<string>();
        var bound = new Cabinet();
        var walker = SkippedWalker(reported, value => ReferenceEquals(value, bound));

        Skipped(walker, reported, bound).Should().NotBeEmpty().And.NotContain("Cabinet.GetDrawer");
        Skipped(walker, reported, bound).Should().BeEmpty("each is told once");
        Skipped(walker, reported, new Cabinet()).Should().Equal("Cabinet.GetDrawer");
        Skipped(walker, reported, new Cabinet()).Should().BeEmpty();
    }

    // ---- members the caller denies ----

    private class Valve
    {
        public int Reads;
        public int Flow { get { Reads++; return 1; } }
        public virtual int Width => 2;
        public bool IsOpen { get { Reads++; return true; } }
        public int GetDepth() { Reads++; return 3; }
        public void SetDepth(int value) => Reads = value;
    }

    private sealed class SmallValve : Valve
    {
        public override int Width => 4;
    }

    [Fact]
    public void A_denied_member_is_never_invoked_and_leaves_no_marker()
    {
        var reported = new List<string>();
        var valve = new SmallValve();

        var node = Walk(valve, new WalkerOptions
        {
            DeniedMembers = new HashSet<string>(StringComparer.Ordinal) { "Valve.Flow", "IsOpen", "Valve.GetDepth", "Valve.Width", "Other.Reads" },
            MemberDenied = (entry, member) => reported.Add(entry + " " + member.Substring(member.LastIndexOfAny(['.', '+'], member.LastIndexOf('.') - 1) + 1))
        });

        node.Members!.Should().BeEmpty("Width is denied for the derived class too, and SmallValve.Width is not read in its place");
        valve.Reads.Should().Be(0);
        reported.Should().BeEquivalentTo("Valve.Flow Valve.Flow", "IsOpen Valve.IsOpen", "Valve.GetDepth Valve.GetDepth", "Valve.Width Valve.Width");
    }

    // ---- only the model ----

    /// <summary>Like Revit's StructuralSection: it enumerates the reflection objects of its own properties.</summary>
    private sealed class Section : System.Collections.IEnumerable
    {
        public double Area => 2;
        public System.Collections.IEnumerator GetEnumerator() => typeof(Section).GetProperties().GetEnumerator();
    }

    /// <summary>A collection of the model with some items that are not of it.</summary>
    private sealed class Parts(params object?[] items) : System.Collections.IEnumerable
    {
        public int Size => items.Length;
        public System.Collections.IEnumerator GetEnumerator() => items.GetEnumerator();
    }

    private enum Shape { Round, Oval }

    private class Named
    {
        public string Name { get; set; } = "";
    }

    /// <summary>Like Revit's DuctSizeSettings: an element that enumerates pairs, with members of its own and of its base.</summary>
    private sealed class Table(params object?[] items) : Named, System.Collections.IEnumerable
    {
        public int Size => items.Length;
        public System.Collections.IEnumerator GetEnumerator() => items.GetEnumerator();
    }

    private static ValueNode Node(object root, WalkerOptions? options = null) => new ObjectWalker(options ?? new WalkerOptions
    {
        ModelNamespace = "sRvt.Reflection.Tests", KeptMethods = new HashSet<string>(StringComparer.Ordinal)
    }).WalkObject(root);

    [Fact]
    public void A_node_that_enumerates_keeps_its_members_and_has_its_items_beside_them()
    {
        var node = Node(new Table(3, new Link { Name = "a" }, 1) { Name = "t" });

        node.Kind.Should().Be(ValueKinds.Object);
        node.Members!.Keys.Should().BeEquivalentTo("Size", "Name", "#items");
        node.Members["Name"].AsString.Should().Be("t", "members of the base class are read too");
        var items = node.Members[ObjectWalker.ItemsMember];
        items.Ordered.Should().NotBe(false);
        items.Items!.Select(i => i.AsInteger).Should().Equal(3, null, 1);
        items.Items![1].Members!["Name"].AsString.Should().Be("a");
    }

    [Fact]
    public void The_items_of_a_node_of_an_unordered_type_are_sorted()
    {
        var node = Node(new Table(3, 1, 2), new WalkerOptions { IsUnorderedCollection = type => type == typeof(Table) });

        node.Members!["#items"].Ordered.Should().BeFalse();
        node.Members["#items"].Items!.Select(i => i.AsInteger).Should().Equal(1, 2, 3);
    }

    [Fact]
    public void A_node_that_enumerates_pairs_has_a_map_by_key_in_any_order()
    {
        object round = new KeyValuePair<Shape, Parts>(Shape.Round, new Parts(1, 2));
        object oval = new KeyValuePair<Shape, Parts>(Shape.Oval, new Parts());

        var map = Node(new Table(round, oval)).Members!["#items"];

        map.Kind.Should().Be(ValueKinds.Map);
        map.Entries!.Keys.Should().BeEquivalentTo("Round", "Oval");
        map.Entries["Round"].Items!.Select(i => i.AsInteger).Should().Equal(1, 2);
        CanonicalJson.Serialize(Node(new Table(oval, round)).Members!["#items"]).Should().Be(CanonicalJson.Serialize(map));
    }

    /// <summary>A null key has no text, and a list that is only partly pairs is a list.</summary>
    [Fact]
    public void Pairs_that_cannot_be_a_map_are_a_list()
    {
        Node(new Table(new KeyValuePair<string?, int>(null, 1))).Members!["#items"].Kind.Should().Be(ValueKinds.List);
        Node(new Table(new KeyValuePair<string, int>("a", 1), 2)).Members!["#items"].Kind.Should().Be(ValueKinds.List);
    }

    [Fact]
    public void What_a_node_enumerates_costs_only_itself_when_it_throws_or_is_too_long()
    {
        var thrown = Node(new Table(null!) { Name = "t" });
        thrown.Members!["#items"].Kind.Should().Be(ValueKinds.Error);
        thrown.Members["Name"].AsString.Should().Be("t");

        var cut = Node(new Table(1, 2, 3), new WalkerOptions { MaxCollectionSize = 2 }).Members!["#items"];
        cut.Items!.Should().HaveCount(3);
        cut.Items![2].Kind.Should().Be(ValueKinds.Truncated);
    }

    [Fact]
    public void A_node_that_enumerates_only_its_own_properties_has_no_items()
    {
        Node(new Section()).Members!.Keys.Should().Equal("Area");
    }

    [Fact]
    public void Only_the_node_itself_is_read_that_way()
    {
        var node = Node(new Table(new Table(1)) { Name = "t" });
        node.Members!["#items"].Items![0].Kind.Should().Be(ValueKinds.List, "a collection inside a node stays a list");

        Walk(new Table(1)).Kind.Should().Be(ValueKinds.List, "and so does one that is no node");
    }

    /// <summary>The document is denied wherever a member gives it, and is a node itself.</summary>
    [Fact]
    public void A_node_is_never_a_converters_value()
    {
        var options = new WalkerOptions();
        options.Converters.Add(new LinkConverter());

        var node = Node(new Link { Name = "0", Next = new Link { Name = "1" } }, options);

        node.Members!["Name"].AsString.Should().Be("0");
        node.Members["Next"].Kind.Should().Be(ValueKinds.Denied);
    }

    private sealed class LinkConverter : IValueConverter
    {
        public bool TryConvert(object value, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out ValueNode? node)
        {
            node = value is Link ? ValueNode.Denied("link") : null;
            return node is not null;
        }
    }

    private sealed class Beam
    {
        public Section Section => new();
        public System.Reflection.PropertyInfo Property => typeof(Beam).GetProperty(nameof(Type))!;
        public object[] Mixed => [1, new Link(), typeof(Beam).Assembly, "a"];
        public Type Type => typeof(Beam);
        public Link Link => new() { Name = "n" };
        public List<int> Numbers => [1, 2];
        public KeyValuePair<string, int>[] Pairs => [new("k", 1)];
        public DateTime Date => new(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
        public Guid Id => Guid.Empty;
        public int? Maybe => 3;
    }

    [Fact]
    public void An_object_that_is_not_of_the_model_is_named_and_not_opened()
    {
        var reported = new List<string>();
        var node = Walk(new Beam(), new WalkerOptions
        {
            ModelNamespace = typeof(Beam).Namespace,
            KeptMethods = new HashSet<string>(StringComparer.Ordinal),
            NotOpened = (member, type) => reported.Add(member.Substring(member.LastIndexOf('.') + 1) + " " + type)
        });

        node.Members!["Property"].Should().BeEquivalentTo(ValueNode.Denied(ValueReasons.Unsupported));
        node.Members["Mixed"].Items!.Select(i => i.Kind).Should().Equal(ValueKinds.Int, ValueKinds.Object, ValueKinds.Denied, ValueKinds.String);
        reported.Should().HaveCount(2);
        reported.Should().Contain(r => r.StartsWith("Property System.Reflection.")).And.Contain(r => r.StartsWith("Mixed System.Reflection."));
        CanonicalJson.Serialize(node).Should().NotContain("MetadataToken");
    }

    [Fact]
    public void An_object_of_the_model_that_lists_such_objects_is_read_as_an_object()
    {
        var section = Walk(new Beam(), new WalkerOptions
        {
            ModelNamespace = typeof(Beam).Namespace, KeptMethods = new HashSet<string>(StringComparer.Ordinal)
        }).Members!["Section"];

        section.Kind.Should().Be(ValueKinds.Object);
        section.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(new KeyValuePair<string, ValueNode>("Area", ValueNode.FromDouble(2)));
    }

    [Fact]
    public void A_collection_of_the_model_loses_only_the_items_that_are_not_of_it()
    {
        ValueNode Read(List<string> reported, params object?[] items) => Walk(new { Parts = new Parts(items) }, new WalkerOptions
        {
            ModelNamespace = typeof(Beam).Namespace, NotOpened = (member, type) => reported.Add(member.Substring(member.LastIndexOf('.') + 1) + " " + type)
        }).Members!["Parts"];
        var mixed = new List<string>();
        var alone = new List<string>();

        Read(mixed, new Link { Name = "n" }, new Uri("http://localhost"), null, typeof(Beam).GetProperty("Link"), 2).Items!.Select(i => i.Kind).Should()
            .Equal(ValueKinds.Object, ValueKinds.Denied, ValueKinds.Null, ValueKinds.Denied, ValueKinds.Int);
        mixed.Should().HaveCount(2).And.Contain("Parts System.Uri");
        Read(alone, new Uri("http://localhost")).Items!.Select(i => i.Kind).Should().Equal(ValueKinds.Denied);
        alone.Should().Equal("Parts System.Uri");
    }

    [Fact]
    public void The_rule_leaves_values_collections_and_objects_of_the_model_as_they_were()
    {
        string Read(string? model) => string.Join("\n", Walk(new Beam(), new WalkerOptions { ModelNamespace = model, MaxDepth = 4 }).Members!
            .Where(m => m.Key is not ("Section" or "Property" or "Mixed")).OrderBy(m => m.Key, StringComparer.Ordinal)
            .Select(m => m.Key + CanonicalJson.Serialize(m.Value)));

        Read(typeof(Beam).Namespace).Should().Be(Read(null)).And.Contain("KeyValuePair").And.Contain("2026-01-02");
    }

    [Fact]
    public void A_namespace_that_only_starts_the_same_is_not_the_model() =>
        Walk(new Beam(), new WalkerOptions { ModelNamespace = typeof(Beam).Namespace!.Substring(0, 5) }).Members!["Link"].Kind.Should().Be(ValueKinds.Denied);

    [Fact]
    public void Every_call_is_timed_and_a_failed_one_too()
    {
        var read = new List<string>();

        Walk(new Throwing(), new WalkerOptions { MemberRead = (type, member, ticks) => read.Add(type.Name + "." + member + (ticks >= 0)) });

        read.Should().BeEquivalentTo("Throwing.FineTrue", "Throwing.FailsTrue");
    }

    private sealed class Throwing
    {
        public int Fine => 1;
        public int Fails => throw new InvalidOperationException();
    }
}
