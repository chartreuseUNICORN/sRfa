using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Linq;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Walker;
using sRvt.Serialization;

namespace sRvt.Reflection.Tests;

/// <summary>
/// One regression test (or more) per finding of the step 1 verification (F1–F11). Each was run
/// against the refuted commit d060212 and failed there, or did not compile there.
/// </summary>
public class ObjectWalkerRegressionTests
{
    private static ValueNode Walk(object? root, WalkerOptions? options = null) => new ObjectWalker(options).Walk(root);

    private static string Capture(object? root, WalkerOptions? options = null) => CanonicalJson.Serialize(Walk(root, options));

    // ---- F1: map keys ----------------------------------------------------------------------

    public sealed class Holder
    {
        public object? Value { get; set; }
    }

    [Fact]
    public void F1_keys_with_equal_text_do_not_depend_on_enumeration_order()
    {
        var stringFirst = new OrderedDictionary { ["12"] = "from string", [(object)12] = "from int" };
        var intFirst = new OrderedDictionary { [(object)12] = "from int", ["12"] = "from string" };

        Capture(new Holder { Value = intFirst }).Should().Be(Capture(new Holder { Value = stringFirst }));
    }

    [Fact]
    public void F1_collision_suffix_never_displaces_a_real_key()
    {
        var dictionary = new OrderedDictionary { ["a"] = 1, [(object)'a'] = 2, ["a#2"] = 3 };

        var map = Walk(new Holder { Value = dictionary }).Members!["Value"];

        map.Entries.Should().HaveCount(3);
        map.Entries!["a#2"].AsInteger.Should().Be(3, "a real key keeps its own value");
    }

    // ---- F2: error type names --------------------------------------------------------------

    public sealed class Oops<T> : Exception;

    public sealed class ThrowsGeneric
    {
        public int Value => throw new Oops<int>();
    }

    [Fact]
    public void F2_error_type_name_has_no_assembly_qualified_arguments()
    {
        Walk(new ThrowsGeneric()).Members!["Value"].TypeName
            .Should().Be("sRvt.Reflection.Tests.ObjectWalkerRegressionTests+Oops<System.Int32>");
    }

    // ---- F3: negative zero -----------------------------------------------------------------

    public sealed class Zeros
    {
        public double Double => -0.0;
        public float Single => -0.0f;
    }

    [Fact]
    public void F3_negative_zero_is_written_as_zero_on_every_runtime()
    {
        var json = Capture(new Zeros());

        json.Should().NotContain("-0");
        BitConverter.DoubleToInt64Bits(Walk(new Zeros()).Members!["Double"].AsDouble!.Value).Should().Be(0L);
    }

    // ---- F4 / F10: budget bounds enumeration -----------------------------------------------

    public sealed class Endless
    {
        public int Reads;

        public IEnumerable<int> Numbers
        {
            get
            {
                for (var i = 0; ; i++)
                {
                    Reads++;
                    yield return i;
                }
            }
        }
    }

    [Fact]
    public void F4_endless_ordered_enumerable_is_cut_at_the_budget()
    {
        var endless = new Endless();

        var list = Walk(endless, new WalkerOptions { MaxCollectionSize = 3 }).Members!["Numbers"];

        list.Items!.Select(i => i.Kind).Should().Equal(ValueKinds.Int, ValueKinds.Int, ValueKinds.Int, ValueKinds.Truncated);
        list.Items![3].Count.Should().BeNull();
        endless.Reads.Should().Be(4, "at most MaxCollectionSize + 1 items are read");
    }

    [Fact]
    public void F4_endless_unordered_enumerable_is_truncated_whole()
    {
        var options = new WalkerOptions { MaxCollectionSize = 3, IsUnorderedMember = (_, name) => name == nameof(Endless.Numbers) };

        Walk(new Endless(), options).Members!["Numbers"].Should().BeEquivalentTo(
            new { Kind = ValueKinds.Truncated, Reason = ValueReasons.MaxCollectionSize });
    }

    [Fact]
    public void F10_negative_budgets_are_rejected()
    {
        FluentActions.Invoking(() => new ObjectWalker(new WalkerOptions { MaxCollectionSize = -1 }))
            .Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new ObjectWalker(new WalkerOptions { MaxDepth = -1 }))
            .Should().Throw<ArgumentOutOfRangeException>();
    }

    // ---- F5: throwing callbacks are contained ----------------------------------------------

    public sealed class Child
    {
        public int X => 1;
    }

    public sealed class Parent
    {
        public Child Child { get; set; } = new();
        public List<int> Numbers { get; set; } = [1, 2];
        public int Sibling => 7;
    }

    [Fact]
    public void F5_throwing_type_resolver_errors_the_affected_object_only()
    {
        var options = new WalkerOptions { TypeResolver = (obj, _) => obj is Child ? throw new InvalidOperationException("x") : null! };

        var node = Walk(new Parent(), options);

        node.Members!["Child"].Should().BeEquivalentTo(new { Kind = ValueKinds.Error, TypeName = "System.InvalidOperationException" });
        node.Members["Sibling"].AsInteger.Should().Be(7);
    }

    private sealed class ThrowingConfigure : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration) => throw new NotSupportedException("x");
    }

    [Fact]
    public void F5_throwing_Configure_errors_the_affected_object_only()
    {
        var options = new WalkerOptions { TypeResolver = (obj, _) => obj is Child ? new ThrowingConfigure() : null! };

        var node = Walk(new Parent(), options);

        node.Members!["Child"].TypeName.Should().Be("System.NotSupportedException");
        node.Members["Sibling"].AsInteger.Should().Be(7);
    }

    [Fact]
    public void F5_throwing_unordered_member_callback_errors_that_member_only()
    {
        var options = new WalkerOptions { IsUnorderedMember = (_, name) => name == nameof(Parent.Numbers) ? throw new InvalidOperationException() : false };

        var node = Walk(new Parent(), options);

        node.Members!["Numbers"].Kind.Should().Be(ValueKinds.Error);
        node.Members["Sibling"].AsInteger.Should().Be(7);
    }

    [Fact]
    public void F5_throwing_unordered_collection_callback_errors_that_collection_only()
    {
        var options = new WalkerOptions { IsUnorderedCollection = type => type == typeof(List<int>) ? throw new InvalidOperationException() : false };

        var node = Walk(new Parent(), options);

        node.Members!["Numbers"].Kind.Should().Be(ValueKinds.Error);
        node.Members["Sibling"].AsInteger.Should().Be(7);
    }

    /// <summary>A variants collection whose enumeration throws partway, after the handler returned.</summary>
    private sealed class LazyVariants : IVariantsCollection, IEnumerable
    {
        public IVariant Consume() => Variants.Value(null);

        public IEnumerator GetEnumerator()
        {
            yield return Variants.Value(1, "a");
            throw new InvalidOperationException("x");
        }
    }

    public sealed class Lazy
    {
        public int GetCell(int index) => index;
        public int Sibling => 7;
    }

    private sealed class LazyDescriptor : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration) =>
            configuration.Member(nameof(Lazy.GetCell)).Resolve(() => new LazyVariants());
    }

    [Fact]
    public void F5_lazily_throwing_variants_error_that_member_only()
    {
        var options = new WalkerOptions { TypeResolver = (obj, _) => obj is Lazy ? new LazyDescriptor() : null! };

        var node = Walk(new Lazy(), options);

        node.Members!["GetCell"].Should().BeEquivalentTo(new { Kind = ValueKinds.Error, TypeName = "System.InvalidOperationException" });
        node.Members["Sibling"].AsInteger.Should().Be(7);
    }

    // ---- F6: extensions obey global denies -------------------------------------------------

    public sealed class Extended
    {
        public int Calls;
    }

    private sealed class DeniedExtensionDescriptor(Extended target) : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration)
        {
            configuration.Extension("SetThing").Register(() => ++target.Calls);
            configuration.Extension("Dispose").Register(() => ++target.Calls);
        }
    }

    private sealed class ListedExtensionDescriptor(Extended target) : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration)
        {
            configuration.Extension("#listed").Register(() => ++target.Calls);
            configuration.Extension("#read").Register(() => "yes");
        }
    }

    [Fact]
    public void An_extension_that_the_caller_denies_is_not_invoked_and_is_reported()
    {
        var target = new Extended();
        var denied = new System.Collections.Generic.List<string>();
        var options = new WalkerOptions
        {
            TypeResolver = (obj, _) => obj is Extended e ? new ListedExtensionDescriptor(e) : null!,
            DeniedMembers = new System.Collections.Generic.HashSet<string> { "Extended.#listed" },
            MemberDenied = (entry, member) => denied.Add(entry + " " + member)
        };

        var members = new ObjectWalker(options).Walk(target).Members!;

        target.Calls.Should().Be(0);
        members.Should().ContainKey("#read").And.NotContainKey("#listed");
        denied.Should().ContainSingle().Which.Should().StartWith("Extended.#listed ").And.EndWith("Extended.#listed");
    }

    [Fact]
    public void F6_extension_with_a_denied_name_is_never_invoked()
    {
        var target = new Extended();
        var options = new WalkerOptions { TypeResolver = (obj, _) => obj is Extended e ? new DeniedExtensionDescriptor(e) : null! };

        var node = Walk(target, options);

        target.Calls.Should().Be(0);
        node.Members!.Should().NotContainKey("SetThing").And.NotContainKey("Dispose");
    }

    // ---- F7: overrides cannot escape base-level denies -------------------------------------

    public class Base
    {
        public int Reads;
        public virtual int Volatile => ++Reads;
        public virtual int Hidden => ++Reads;
    }

    public sealed class Derived : Base
    {
        public override int Volatile => ++Reads;
        public override int Hidden => ++Reads;
    }

    private sealed class BaseDescriptor : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration) => configuration.Member(nameof(Base.Hidden)).Disable();
    }

    [Fact]
    public void F7_override_cannot_escape_a_descriptor_disable_on_its_base()
    {
        var target = new Derived();
        var options = new WalkerOptions { TypeResolver = (_, type) => type == typeof(Base) ? new BaseDescriptor() : null! };

        var node = Walk(target, options);

        node.Members!["Hidden"].Reason.Should().Be(ValueReasons.Disabled);
    }

    [Fact]
    public void F7_override_cannot_escape_a_type_qualified_determinism_entry_on_its_base()
    {
        var target = new Derived();
        var options = new WalkerOptions();
        options.DeterminismDenyList.Add("Base.Volatile");

        var node = Walk(target, options);

        node.Members!["Volatile"].Reason.Should().Be(ValueReasons.Determinism);
        target.Reads.Should().Be(1, "only Hidden was read");
    }

    // ---- F8: methods are default-deny ------------------------------------------------------

    public sealed class Actions
    {
        public int Calls;

        public int Recalculate() => ++Calls;
        public int Assemble() => ++Calls;
        public int GetValue() => 5;
        public bool IsReady() => true;
        public int Count() => 2;
        public object AsObject() => "x";
    }

    [Fact]
    public void F8_parameterless_method_without_a_read_prefix_is_not_invoked()
    {
        var target = new Actions();

        var node = Walk(target);

        target.Calls.Should().Be(0);
        node.Members!.Keys.Should().BeEquivalentTo(["GetValue", "IsReady", "Count", "AsObject"]);
    }

    [Fact]
    public void F8_omitted_methods_are_reported_for_the_capture_warnings()
    {
        var omitted = new SortedSet<string>(StringComparer.Ordinal);

        new ObjectWalker().Walk(new Actions(), omitted);

        omitted.Should().Contain([
            "sRvt.Reflection.Tests.ObjectWalkerRegressionTests+Actions.Assemble",
            "sRvt.Reflection.Tests.ObjectWalkerRegressionTests+Actions.Recalculate"
        ]);
        omitted.Should().NotContain(name => name.EndsWith(".GetValue", StringComparison.Ordinal));
    }

    private sealed class OptInDescriptor : Descriptor, IDescriptorConfigurator
    {
        public void Configure(IMemberConfigurator configuration)
        {
            configuration.Member(nameof(Actions.Recalculate)).Evaluate();
        }
    }

    [Fact]
    public void F8_descriptor_can_opt_a_method_in()
    {
        var target = new Actions();
        var options = new WalkerOptions { TypeResolver = (_, type) => type == typeof(Actions) ? new OptInDescriptor() : null! };

        var node = Walk(target, options);

        node.Members!["Recalculate"].AsInteger.Should().Be(1);
        node.Members.Should().NotContainKey("Assemble");
    }

    public sealed class Cursor : IEnumerator<int>
    {
        public int Calls;

        public int Current => ++Calls;
        object IEnumerator.Current => Current;
        public bool MoveNext() => ++Calls > 0;
        public void Reset() => Calls++;
        public void Dispose() => Calls++;
        public int GetPosition() => ++Calls;
    }

    public sealed class HasCursor
    {
        public Cursor Cursor { get; } = new();
    }

    [Fact]
    public void F8_members_of_an_enumerator_are_never_invoked()
    {
        var holder = new HasCursor();

        var node = Walk(holder);

        holder.Cursor.Calls.Should().Be(0);
        node.Members!["Cursor"].Members.Should().BeEmpty();
    }

    // ---- F9: public getters only -----------------------------------------------------------

    public sealed class WriteOnlyish
    {
        public int Reads;
        public int Secret { private get { Reads++; return 1; } set { } }
        public int Visible => 2;
    }

    [Fact]
    public void F9_property_with_a_private_getter_is_not_read()
    {
        var target = new WriteOnlyish();

        var node = Walk(target);

        target.Reads.Should().Be(0);
        node.Members!.Should().NotContainKey("Secret");
        node.Members["Visible"].AsInteger.Should().Be(2);
    }

    // ---- F11: nested types of generic types ------------------------------------------------

    public sealed class Outer<T>
    {
        public sealed class Inner
        {
            public int X => 1;
        }
    }

    [Fact]
    public void F11_nested_type_of_a_generic_type_keeps_the_outer_arguments()
    {
        Walk(new Outer<int>.Inner()).TypeName
            .Should().Be("sRvt.Reflection.Tests.ObjectWalkerRegressionTests+Outer<System.Int32>+Inner");
        Walk(new Outer<string>.Inner()).TypeName
            .Should().NotBe(Walk(new Outer<int>.Inner()).TypeName);
    }

    private sealed class HasGenericOutParameter
    {
        public int Number => 7;

        // Like Curve.ComputeClosestPoints(..., out IList<ClosestPointsPairBetweenTwoCurves>).
        public bool Find(out IList<Dictionary<string, int>> found)
        {
            found = new List<Dictionary<string, int>>();
            return true;
        }
    }

    // ---- Found in Revit: every curve read as an error --------------------------------------

    [Fact]
    public void Out_parameter_of_a_generic_type_does_not_error_the_object()
    {
        var node = new ObjectWalker(new WalkerOptions()).Walk(new HasGenericOutParameter());

        Assert.Equal(ValueKinds.Object, node.Kind);
        Assert.Equal(7, node.Members!["Number"].AsInteger);
    }
}
