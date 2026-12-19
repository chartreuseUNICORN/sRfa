using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;

namespace sRvt.Model.Tests.Identity;

/// <summary>Issue 22, steps 3 and 4: matching in the target, and the policy for a match.</summary>
public class KeyResolverTests
{
    private const string Source = "source-id";

    private static readonly LogicalKey DashKey = LogicalKey.Named(StyleCapture.Db + "LinePatternElement", null, "Dash");

    private static CaptureKeyIndex Dash => Patterns((Source, "Dash"));

    private static CaptureKeyIndex Patterns(params (string Key, string Name)[] patterns) =>
        new(StyleCapture.With(patterns.Select(p => (p.Key, StyleCapture.Named("LinePatternElement", null, p.Name))).ToArray()));

    private static RemapTable Table(string source, string target)
    {
        var table = new RemapTable();
        table.Add(source, target);
        return table;
    }

    [Fact]
    public void One_object_with_the_key_matches()
    {
        var resolution = new KeyResolver(Dash, Patterns(("t1", "Dash"), ("t2", "Dot"))).Resolve(Source);

        resolution.Outcome.Should().Be(ResolutionOutcome.Matched);
        resolution.MatchedBy.Should().Be(MatchedBy.LogicalKey);
        resolution.TargetId.Should().Be("t1");
    }

    [Theory]
    [InlineData("Dash renamed")]
    [InlineData("dash")]
    public void A_renamed_object_or_one_differing_by_case_does_not_match(string targetName)
    {
        var resolution = new KeyResolver(Dash, Patterns(("t1", targetName))).Resolve(Source);

        resolution.Outcome.Should().Be(ResolutionOutcome.None);
        resolution.TargetId.Should().BeNull();
        resolution.Candidates.Should().BeEmpty();
        resolution.Reason.Should().Contain(DashKey.ToString());
    }

    /// <summary>The index may answer in any order, as a live document's would.</summary>
    [Fact]
    public void Several_objects_are_all_returned_in_order_and_none_is_chosen()
    {
        var resolution = new KeyResolver(Dash, new UnsortedIndex("t3", "t1", "t2", "t1")).Resolve(Source);

        resolution.Outcome.Should().Be(ResolutionOutcome.Ambiguous);
        resolution.MatchedBy.Should().BeNull();
        resolution.TargetId.Should().BeNull();
        resolution.Candidates.Should().Equal("t1", "t2", "t3");
    }

    [Fact]
    public void The_callers_mapping_wins_over_everything()
    {
        var target = Patterns(("t1", "Dash"), ("t2", "Dot"), ("t3", "Long"));
        var mapping = new Dictionary<string, string> { [Source] = "t3", ["BuiltInCategory.OST_Walls"] = "t2" };
        var resolver = new KeyResolver(Dash, target, mapping, Table(Source, "t2"));

        var resolution = resolver.Resolve(Source);
        resolution.MatchedBy.Should().Be(MatchedBy.CallerMapping);
        resolution.TargetId.Should().Be("t3");

        resolver.Resolve("BuiltInCategory.OST_Walls").TargetId.Should().Be("t2");
    }

    [Fact]
    public void The_callers_mapping_settles_an_ambiguity()
    {
        var target = Patterns(("t1", "Dash"), ("t2", "Dash"));

        new KeyResolver(Dash, target, new Dictionary<string, string> { [Source] = "t2" }).Resolve(Source).TargetId.Should().Be("t2");
    }

    [Fact]
    public void A_mapping_to_a_missing_object_is_reported_not_replaced_by_another_match()
    {
        var mapping = new Dictionary<string, string> { [Source] = "gone" };

        var resolution = new KeyResolver(Dash, Patterns(("t1", "Dash")), mapping).Resolve(Source);

        resolution.Outcome.Should().Be(ResolutionOutcome.None);
        resolution.Reason.Should().Contain("'gone'");
    }

    [Fact]
    public void A_mapping_may_name_a_built_in()
    {
        var mapping = new Dictionary<string, string> { [Source] = "BuiltInLinePattern.Solid" };

        new KeyResolver(Dash, Patterns(), mapping).Resolve(Source).TargetId.Should().Be("BuiltInLinePattern.Solid");
    }

    [Fact]
    public void An_earlier_entry_wins_over_the_logical_key()
    {
        var resolution = new KeyResolver(Dash, Patterns(("t1", "Dash"), ("t2", "Dash (2)")), earlier: Table(Source, "t2")).Resolve(Source);

        resolution.MatchedBy.Should().Be(MatchedBy.EarlierRemap);
        resolution.TargetId.Should().Be("t2");
    }

    [Fact]
    public void An_earlier_entry_whose_object_is_gone_is_skipped()
    {
        var resolution = new KeyResolver(Dash, Patterns(("t1", "Dash")), earlier: Table(Source, "gone")).Resolve(Source);

        resolution.MatchedBy.Should().Be(MatchedBy.LogicalKey);
        resolution.TargetId.Should().Be("t1");
    }

    [Fact]
    public void A_built_in_resolves_to_itself()
    {
        const string name = "BuiltInParameter.LEVEL_PARAM";

        var resolution = new KeyResolver(Dash, Patterns()).Resolve(name);

        resolution.MatchedBy.Should().Be(MatchedBy.BuiltIn);
        resolution.TargetId.Should().Be(name);
    }

    [Theory]
    [InlineData("Project", "Project", ResolutionOutcome.Matched)]
    [InlineData("Project", "Other", ResolutionOutcome.None)]
    [InlineData(null, null, ResolutionOutcome.None)]
    public void An_instance_key_matches_only_in_its_own_named_document(string? source, string? target, ResolutionOutcome expected)
    {
        DocumentCapture Walls(string? document)
        {
            var capture = StyleCapture.With(("wall", StyleCapture.Named("Wall", "OST_Walls", "Generic")));
            capture.Source = document;
            return capture;
        }

        new KeyResolver(new CaptureKeyIndex(Walls(source)), new CaptureKeyIndex(Walls(target))).Resolve("wall").Outcome.Should().Be(expected);
    }

    [Fact]
    public void An_instance_key_does_not_match_another_class_in_a_document_of_the_same_title()
    {
        var wall = new CaptureKeyIndex(StyleCapture.With(("id", StyleCapture.Named("Wall", null, "Generic"))));
        var floor = new CaptureKeyIndex(StyleCapture.With(("id", StyleCapture.Named("Floor", null, "Generic"))));

        var resolution = new KeyResolver(wall, floor).Resolve("id");

        resolution.Outcome.Should().Be(ResolutionOutcome.None);
        resolution.Reason.Should().Contain("not identified by name");
    }

    [Fact]
    public void Families_of_one_name_and_different_categories_do_not_match()
    {
        CaptureKeyIndex Family(string category)
        {
            var node = StyleCapture.Named("Family", null, "Round");
            node.Members["FamilyCategory"] = ValueNode.FromRef(category);
            return new CaptureKeyIndex(StyleCapture.With(("f", node)));
        }

        var doors = Family("BuiltInCategory.OST_Doors");

        new KeyResolver(doors, Family("BuiltInCategory.OST_Windows")).Resolve("f").Outcome.Should().Be(ResolutionOutcome.None);
        new KeyResolver(doors, Family("BuiltInCategory.OST_Doors")).Resolve("f").Outcome.Should().Be(ResolutionOutcome.Matched);
    }

    /// <summary>A stub pattern has no Target, so it may be the drafting pattern asked for.</summary>
    [Theory]
    [InlineData("Drafting", new[] { "t1", "stub" })]
    [InlineData("Model", new[] { "stub" })]
    public void An_unidentified_object_of_the_same_class_and_name_makes_the_result_ambiguous(string wanted, string[] candidates)
    {
        var stub = StyleCapture.Named("FillPatternElement", null, "X");
        stub.Stub = true;
        var otherName = StyleCapture.Named("FillPatternElement", null, "Y");
        var target = new CaptureKeyIndex(StyleCapture.With(
            ("t1", StyleCapture.FillPattern("X", "Drafting")), ("stub", stub), ("y", otherName)));
        var source = new CaptureKeyIndex(StyleCapture.With((Source, StyleCapture.FillPattern("X", wanted))));

        var resolution = new KeyResolver(source, target).Resolve(Source);

        resolution.Outcome.Should().Be(ResolutionOutcome.Ambiguous);
        resolution.TargetId.Should().BeNull();
        resolution.Candidates.Should().BeEquivalentTo(candidates).And.BeInAscendingOrder(StringComparer.Ordinal);
        resolution.Reason.Should().Contain("1 of the same class and name could not be identified");
    }

    /// <summary>Its key lacks a name, but the source node has one to look rivals up by.</summary>
    [Fact]
    public void An_unidentified_style_is_a_rival_too()
    {
        var target = StyleCapture.Create("bbbbbbbb", "Target");
        target.Nodes["orphan"] = new Node { Class = StyleCapture.Db + "GraphicsStyle", Name = "MEP Hidden", Stub = true };
        var source = new CaptureKeyIndex(StyleCapture.Create("aaaaaaaa", "Source"));

        new KeyResolver(source, new CaptureKeyIndex(target)).Resolve(StyleCapture.Id("aaaaaaaa", 1))
            .Candidates.Should().Equal(StyleCapture.Id("bbbbbbbb", 1), "orphan");
    }

    [Fact]
    public void A_view_that_is_not_a_template_and_the_template_of_its_name_are_no_rivals()
    {
        Node View(bool template) => new()
        {
            Class = StyleCapture.Db + "ViewPlan",
            Name = "Mechanical",
            Members = { ["IsTemplate"] = ValueNode.FromBool(template), ["ViewType"] = ValueNode.FromEnum("Autodesk.Revit.DB.ViewType", "FloorPlan") }
        };
        var source = new CaptureKeyIndex(StyleCapture.With((Source, View(true))));
        var target = new CaptureKeyIndex(StyleCapture.With(("template", View(true)), ("view", View(false))));

        new KeyResolver(source, target).Resolve(Source).TargetId.Should().Be("template");
        new KeyResolver(target, source).Resolve("view").Outcome.Should().Be(ResolutionOutcome.None);
    }

    [Fact]
    public void Source_objects_sharing_a_key_are_named_on_the_result()
    {
        var source = Patterns(("s2", "Dash"), ("s1", "Dash"), ("s3", "Dash"), ("other", "Dot"));
        var resolver = new KeyResolver(source, Patterns(("t1", "Dash"), ("t2", "Dot")));

        var shared = resolver.Resolve("s2");
        shared.Outcome.Should().Be(ResolutionOutcome.Matched);
        shared.TargetId.Should().Be("t1");
        shared.SourceDuplicates.Should().Equal("s1", "s3");
        shared.Reason.Should().Contain("2 other source objects");

        var alone = resolver.Resolve("other");
        alone.SourceDuplicates.Should().BeEmpty();
        alone.Reason.Should().BeNull();

        new KeyResolver(source, Patterns()).Resolve("s1").SourceDuplicates.Should().Equal("s2", "s3");
        new KeyResolver(source, Patterns(("a", "Dash"), ("b", "Dash"))).Resolve("s1").SourceDuplicates.Should().Equal("s2", "s3");
    }

    /// <summary>The reverse of the stub target: creating the family would make a second "Round".</summary>
    [Theory]
    [InlineData("Round", "OST_Doors", true)]
    [InlineData("Round", null, true)]
    [InlineData("Square", "OST_Doors", false)]
    public void An_unidentified_source_is_ambiguous_beside_a_target_of_its_class_and_name(string name, string? category, bool ambiguous)
    {
        var source = new CaptureKeyIndex(StyleCapture.With((Source, StyleCapture.Named("Family", null, "Round"))));
        var target = new CaptureKeyIndex(StyleCapture.With(("t1", StyleCapture.Named("Family", category, name))));

        var resolution = new KeyResolver(source, target).Resolve(Source);

        resolution.Outcome.Should().Be(ambiguous ? ResolutionOutcome.Ambiguous : ResolutionOutcome.None);
        resolution.Candidates.Should().Equal(ambiguous ? ["t1"] : Array.Empty<string>());
        resolution.Reason.Should().Contain("category is not captured");
        MatchPolicies.Decide(resolution).Action.Should().Be(ambiguous ? MatchAction.AskCaller : MatchAction.Create);
    }

    [Fact]
    public void Two_placed_elements_sharing_a_name_are_not_ambiguous()
    {
        var source = new CaptureKeyIndex(StyleCapture.With((Source, StyleCapture.Named("Wall", "OST_Walls", "Generic"))));
        var target = new CaptureKeyIndex(StyleCapture.With(("t1", StyleCapture.Named("Wall", "OST_Walls", "Generic"))));

        new KeyResolver(source, target).Resolve(Source).Outcome.Should().Be(ResolutionOutcome.None);
    }

    /// <summary>With geometry captured, walls and instances are nodes. Two of one type share a name and are not duplicates.</summary>
    [Theory]
    [InlineData("Wall", "WallType")]
    [InlineData("FamilyInstance", "FamilySymbol")]
    public void Placed_elements_get_the_fallback_and_do_not_disturb_their_types(string placedClass, string typeClass)
    {
        Node Placed() => new()
        {
            Class = StyleCapture.Db + placedClass,
            Category = "OST_Walls",
            Name = "Generic",
            Members = { ["GetTypeId"] = ValueNode.FromRef("type") },
            Geometry = new NodeGeometry { Shapes = { new PlacedShape { Shape = "hash" } } }
        };
        var type = StyleCapture.Named(typeClass, "OST_Walls", "Generic");
        type.Members["FamilyName"] = ValueNode.FromString("Basic");
        var source = StyleCapture.With(("p1", Placed()), ("p2", Placed()), ("type", type));
        var target = StyleCapture.With(("p1", Placed()), ("p3", Placed()), ("type", type));
        target.Source = "Target";

        var index = new CaptureKeyIndex(source);
        index.KeyOf("p1").Key.Kind.Should().Be(LogicalKeyKind.Instance);
        index.KeyOf("p1").FallbackReason.Should().Contain("not identified by name");
        index.Duplicates.Should().BeEmpty();

        var resolver = new KeyResolver(index, new CaptureKeyIndex(target));
        resolver.Resolve("p1").Outcome.Should().Be(ResolutionOutcome.None);
        resolver.Resolve("type").Outcome.Should().Be(ResolutionOutcome.Matched);
    }

    [Fact]
    public void Source_duplicates_are_named_however_the_match_was_made_and_may_go_elsewhere()
    {
        var source = Patterns(("s1", "Dash"), ("s2", "Dash"), ("s3", "Dash"));
        var target = Patterns(("t1", "Dash"), ("t2", "Dot"), ("t3", "Long"));
        var mapping = new Dictionary<string, string> { ["s1"] = "t2" };
        var resolver = new KeyResolver(source, target, mapping, Table("s2", "t3"));

        var mapped = resolver.Resolve("s1");
        mapped.MatchedBy.Should().Be(MatchedBy.CallerMapping);
        mapped.TargetId.Should().Be("t2");
        mapped.SourceDuplicates.Should().Equal("s2", "s3");

        var earlier = resolver.Resolve("s2");
        earlier.MatchedBy.Should().Be(MatchedBy.EarlierRemap);
        earlier.TargetId.Should().Be("t3");
        earlier.SourceDuplicates.Should().Equal("s1", "s3");

        resolver.Resolve("s3").TargetId.Should().Be("t1");

        new KeyResolver(source, target, new Dictionary<string, string> { ["s1"] = "gone" })
            .Resolve("s1").SourceDuplicates.Should().Equal("s2", "s3");
    }

    // ---- policy ----

    private static Resolution Matched(MatchedBy by = MatchedBy.LogicalKey) =>
        new(ResolutionOutcome.Matched, by, "t1", ["t1"], [], null);

    [Fact]
    public void Reuse_is_the_default()
    {
        MatchPolicies.Decide(Matched()).Should().Be(new MatchDecision(MatchAction.Reuse, "t1"));
    }

    [Fact]
    public void Update_keeps_the_target()
    {
        MatchPolicies.Decide(Matched(), MatchPolicy.Update).Should().Be(new MatchDecision(MatchAction.Update, "t1"));
    }

    [Fact]
    public void A_copy_gets_a_free_name_and_no_target()
    {
        MatchPolicies.Decide(Matched(), MatchPolicy.CreateCopy, "Dash", ["Dash", "Dash (2)"])
            .Should().Be(new MatchDecision(MatchAction.CreateCopy, NewName: "Dash (3)"));
    }

    [Theory]
    [InlineData(MatchedBy.CallerMapping)]
    [InlineData(MatchedBy.EarlierRemap)]
    [InlineData(MatchedBy.BuiltIn)]
    public void Only_a_match_by_logical_key_is_copied(MatchedBy by)
    {
        MatchPolicies.Decide(Matched(by), MatchPolicy.CreateCopy, "Dash", ["Dash"])
            .Should().Be(new MatchDecision(MatchAction.Reuse, "t1"));
    }

    [Fact]
    public void A_copy_without_a_name_or_the_taken_names_is_refused()
    {
        FluentActions.Invoking(() => MatchPolicies.Decide(Matched(), MatchPolicy.CreateCopy, null, [])).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => MatchPolicies.Decide(Matched(), MatchPolicy.CreateCopy, "Dash")).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(MatchPolicy.Reuse)]
    [InlineData(MatchPolicy.Update)]
    [InlineData(MatchPolicy.CreateCopy)]
    public void Without_a_single_match_the_policy_does_not_matter(MatchPolicy policy)
    {
        var none = new Resolution(ResolutionOutcome.None, null, null, [], [], "nothing");
        var several = new Resolution(ResolutionOutcome.Ambiguous, null, null, ["t1", "t2"], [], "two");

        MatchPolicies.Decide(none, policy).Should().Be(new MatchDecision(MatchAction.Create));
        MatchPolicies.Decide(several, policy).Should().Be(new MatchDecision(MatchAction.AskCaller));
    }

    [Theory]
    [InlineData("Dash", "Dash", new string[0])]
    [InlineData("Dash", "Dash (2)", new[] { "DASH" })]
    [InlineData("Dash", "Dash (2)", new[] { "Dash (3)", "Dash" })]
    [InlineData("Dash (2)", "Dash (2) (2)", new[] { "Dash", "Dash (2)" })]
    public void A_free_name_is_the_first_one_not_taken(string name, string expected, string[] existing)
    {
        MatchPolicies.FreeName(name, existing).Should().Be(expected);
        MatchPolicies.FreeName(name, existing.Reverse()).Should().Be(expected);
    }

    [Fact]
    public void A_free_name_is_found_without_copying_a_set_that_ignores_case()
    {
        var names = new HashSet<string>(Enumerable.Range(0, 10_000).Select(i => $"n{i}"), StringComparer.OrdinalIgnoreCase);
        MatchPolicies.FreeName("N1", names);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var free = MatchPolicies.FreeName("N1", names);

        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(10_000);
        free.Should().Be("N1 (2)");
        MatchPolicies.FreeName("N1", new HashSet<string>(names, StringComparer.Ordinal)).Should().Be("N1 (2)", "another comparison must not be trusted");
    }

    /// <summary>
    /// Counts bytes, not time: a list for each of n nodes that share a key takes four times as many for 2n.
    /// The nodes are identified by a key, by nothing but class and name, and by neither in a class with a rule.
    /// </summary>
    [Theory]
    [InlineData("Material")]
    [InlineData("Wall")]
    [InlineData("PropertySetElement")]
    public void The_work_grows_with_the_number_of_nodes_that_share_a_key_and_not_with_its_square(string className)
    {
        Allocated(100);

        Allocated(8000).Should().BeLessThan(3 * Allocated(4000));

        long Allocated(int count)
        {
            var source = StyleCapture.With(Enumerable.Range(0, count)
                .Select(i => ($"s{i:d5}", StyleCapture.Named(className, null, "Same"))).ToArray());
            var target = new AnsweringIndex(Enumerable.Range(0, count).Select(i => $"t{i:d5}").ToArray());
            var resolver = new KeyResolver(new CaptureKeyIndex(source), target);

            var candidates = 0L;
            var before = GC.GetAllocatedBytesForCurrentThread();
            for (var i = 0; i < count; i++)
                candidates += resolver.Resolve($"s{i:d5}").Candidates.Count;
            var allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            candidates.Should().Be((long)count * count);
            return allocated;
        }
    }

    [Fact]
    public void Each_of_several_objects_with_one_key_names_the_others()
    {
        var source = Patterns(("a", "Dash"), ("b", "Dash"), ("c", "Dash"), ("d", "Dot"));
        var resolver = new KeyResolver(source, Patterns());

        resolver.Resolve("a").SourceDuplicates.Should().Equal("b", "c");
        resolver.Resolve("b").SourceDuplicates.Should().Equal("a", "c");
        resolver.Resolve("c").SourceDuplicates.Should().Equal("a", "b");
        resolver.Resolve("d").SourceDuplicates.Should().BeEmpty();

        var others = resolver.Resolve("b").SourceDuplicates;
        (others.Count, others[0], others[1]).Should().Be((2, "a", "c"));
        FluentActions.Invoking(() => others[2]).Should().Throw<ArgumentOutOfRangeException>();
    }

    /// <summary>Every search by name finds all of <paramref name="ids"/>, and so does every key but an instance's.</summary>
    private sealed class AnsweringIndex(string[] ids) : ITargetIndex
    {
        public IReadOnlyList<string> Find(LogicalKey key) => key.Kind == LogicalKeyKind.Instance ? [] : ids;

        public IReadOnlyList<string> FindUnidentified(string className, string name) => ids;

        public IReadOnlyList<string> FindIdentified(string className, string name) => ids;

        public bool Contains(string targetId) => ids.Contains(targetId);
    }

    private sealed class UnsortedIndex(params string[] ids) : ITargetIndex
    {
        public IReadOnlyList<string> Find(LogicalKey key) => ids;

        public IReadOnlyList<string> FindUnidentified(string className, string name) => [];

        public IReadOnlyList<string> FindIdentified(string className, string name) => [];

        public bool Contains(string targetId) => ids.Contains(targetId);
    }
}
