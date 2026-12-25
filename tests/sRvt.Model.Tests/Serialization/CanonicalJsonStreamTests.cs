using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using sRvt.Legacy.ForgeManifest;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// The streaming writer against <see cref="CanonicalJson.Serialize{T}"/>, which is the definition
/// of the format: the two must give the same bytes, or refuse the same values.
/// </summary>
public class CanonicalJsonStreamTests
{
    private static byte[] Stream<T>(T value)
    {
        using var stream = new MemoryStream();
        CanonicalJson.Write(value, stream);
        return stream.ToArray();
    }

    private static void AssertSameBytes<T>(T value)
    {
        var expected = CanonicalJson.Serialize(value);
        var actual = Stream(value);

        // Compared as bytes; the text is only built for a readable failure.
        if (!actual.AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(expected)))
            Encoding.UTF8.GetString(actual).Should().Be(expected);
    }

    private static Type? Outcome(Action write)
    {
        try
        {
            write();
            return null;
        }
        catch (Exception ex)
        {
            return ex.GetType();
        }
    }

    // ---- fixtures ----

    public static TheoryData<string> Fixtures =>
        new(Directory.GetFiles("TestData", "*.json", SearchOption.AllDirectories).OrderBy(p => p, StringComparer.Ordinal));

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Every_fixture_is_byte_identical_to_Serialize(string path)
    {
        var json = CanonicalJson.ReadText(path);

        // The folder directly under TestData, so that a fixture may sit in a subfolder of it.
        switch (path.Split(Path.DirectorySeparatorChar)[1])
        {
            case "ForgeManifest":
                AssertSameBytes(CanonicalJson.Deserialize<FamilyMetadata>(json));
                break;
            case "Capture":
            case "FamRef":
                AssertSameBytes(CanonicalJson.Deserialize<FamilyReference>(json));
                break;
            case "ProjectCapture" when json.Contains("\"declarations\":", StringComparison.Ordinal):
                // Version 2's encoded form is the codec's to write, not the model's; DeclaredValuesTests covers it.
                break;
            case "ProjectCapture":
                AssertSameBytes(CanonicalJson.Deserialize<DocumentCapture>(json));
                break;
            default:
                Assert.Fail($"{path} is in a fixture folder this test does not know; say which model reads it.");
                break;
        }

        // And as untyped JSON, which takes the whole-document path.
        AssertSameBytes(JsonNode.Parse(json));
        AssertSameBytes(CanonicalJson.Deserialize<Dictionary<string, JsonElement>>(json));
    }

    [Fact]
    public void The_fully_populated_samples_are_byte_identical()
    {
        AssertSameBytes(SampleCapture.Populated());
        AssertSameBytes(SampleFamily.Populated());
        AssertSameBytes(new DocumentCapture());
        AssertSameBytes(new FamilyReference());
    }

    // ---- edge cases ----

    private static readonly string[] AwkwardStrings =
    [
        "", " ", "a", "A", "aa", "Aa", "_x", "\r\n", "line\r\nline\rline\n", "\t\b\f\0\u001f\u007f",
        "quote\"back\\slash/", "<>&'+`", "é", "e\u0301", "中文", "\u2028\u2029", "\ufeff", "\uffff", "\ue000",
        "\U0001F600", "\U0001F600z", "{\"a\": 1}\r\n", "$type"
    ];

    private static readonly double[] AwkwardDoubles =
    [
        0, -0.0, 0.1, 0.1 + 0.2, 1, -1, 1e300, 1e-300, double.MaxValue, double.MinValue, double.Epsilon,
        1.0 / 3, 123456789012345680, -350755180628.39062
    ];

    /// <summary>The keys include a BMP character above the surrogates, where UTF-16 and UTF-8 order disagree.</summary>
    [Fact]
    public void Awkward_keys_and_strings_are_byte_identical_at_every_level()
    {
        var capture = new DocumentCapture { Source = "a\r\nb", Warnings = [.. AwkwardStrings] };
        foreach (var text in AwkwardStrings)
        {
            var node = new Node { Class = text, Name = text };
            foreach (var key in AwkwardStrings)
                node.Members[key] = ValueNode.FromString(text);
            capture.Nodes[text] = node;
            capture.Geometry[text] = new GeometryBlob();
        }

        AssertSameBytes(capture);
        Stream(capture).Should().NotContain((byte)'\r');
    }

    [Fact]
    public void Doubles_are_byte_identical()
    {
        var capture = new DocumentCapture();
        foreach (var value in AwkwardDoubles.Concat([double.NaN, double.PositiveInfinity, double.NegativeInfinity]))
        {
            capture.Nodes[value.ToString("R")] = new Node { Members = { ["v"] = ValueNode.FromDouble(value) } };
            capture.Geometry[value.ToString("R")] = new GeometryBlob
            {
                Summary = new GeometrySummary { Volume = value, Centroid = new PointDef { X = value } }
            };
        }

        AssertSameBytes(capture);
        AssertSameBytes(AwkwardDoubles);
        AssertSameBytes(new { one = 0.1, map = AwkwardDoubles.ToDictionary(d => d.ToString("R")) });
    }

    [Fact]
    public void Nulls_are_omitted_as_properties_and_kept_as_map_values_and_items()
    {
        AssertSameBytes(new DocumentCapture { Kind = null, Nodes = null!, Geometry = null!, Warnings = null! });
        AssertSameBytes(new DocumentCapture
        {
            Nodes = { ["b"] = null!, ["a"] = new Node { Members = null!, Parameters = [null!] } },
            Warnings = [null!]
        });
    }

    [Fact]
    public void Roots_that_are_not_plain_objects_are_byte_identical()
    {
        AssertSameBytes(1);
        AssertSameBytes("\r\n");
        AssertSameBytes(0.1);
        AssertSameBytes(Array.Empty<int>());
        AssertSameBytes(new object());
        AssertSameBytes(new Dictionary<string, int>());
        AssertSameBytes(new Dictionary<string, object?> { ["b"] = new { z = 1, a = 2 }, ["B"] = null, ["a"] = 0.1 });
        AssertSameBytes<object>(SampleCapture.Populated());
        AssertSameBytes(new[] { new { z = new { }, a = Array.Empty<int>() } });
    }

    private sealed class Attributed
    {
        [JsonPropertyName("a-renamed")] public string Zed { get; set; } = "z";
        [JsonIgnore] public string Hidden { get; set; } = "hidden";
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? AlwaysWritten { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Zero { get; set; }
        [JsonPropertyOrder(-1)] public int Last { get; set; } = 1;
        [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public int Quoted { get; set; } = 5;
        public Dictionary<string, int> Map { get; set; } = new() { ["b"] = 1, ["B"] = 2 };
        [JsonExtensionData] public Dictionary<string, object>? Extra { get; set; } = new() { ["extra"] = 1, ["Extra"] = "x" };
    }

    [JsonDerivedType(typeof(Derived), "derived")]
    private class Base
    {
        public int B { get; set; } = 1;
    }

    private sealed class Derived : Base
    {
        public int A { get; set; } = 2;
    }

    private sealed class Maps
    {
        public Dictionary<string, Base> Polymorphic { get; set; } = new() { ["b"] = new Derived(), ["a"] = new Base() };
        public Dictionary<string, object?> Loose { get; set; } = new() { ["b"] = new Derived(), ["a"] = 0.1, ["c"] = null };
        public object Boxed { get; set; } = new Dictionary<string, int> { ["b"] = 1, ["a"] = 2 };
        public IReadOnlyDictionary<string, int> Interface { get; set; } = new Dictionary<string, int> { ["b"] = 1, ["a"] = 2 };
        public SortedDictionary<string, int> Culture { get; set; } = new(StringComparer.InvariantCulture) { ["a"] = 1, ["B"] = 2 };
        public Dictionary<int, double> Numbered { get; set; } = new() { [10] = 0.1, [9] = 0.2 };
        public Dictionary<string, Dictionary<string, double?>> Nested { get; set; } =
            new() { ["z"] = new() { ["b"] = null, ["a"] = 0.1 }, ["a"] = new() };
        public int Number { get; set; }
        public int? Absent { get; set; }
    }

    [Fact]
    public void Attributes_and_unusual_maps_are_byte_identical()
    {
        AssertSameBytes(new Attributed());
        AssertSameBytes<Base>(new Derived());
        AssertSameBytes(new Derived());
        AssertSameBytes(new Maps());
    }

    private sealed class UpperCase : JsonConverter<string>
    {
        public override bool HandleNull => true;
        public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetString()!;
        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value?.ToUpperInvariant() ?? "NONE");
    }

    private sealed class OnlyDefaultIgnored
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Zero { get; set; }
        public int B { get; set; }
    }

    private sealed class OnlyNeverIgnored
    {
        [JsonIgnore(Condition = JsonIgnoreCondition.Never)] public string? Null { get; set; }
        public int B { get; set; }
    }

    private sealed class OnlyIgnored
    {
        [JsonIgnore] public string Hidden { get; set; } = "hidden";
        public int B { get; set; }
    }

    private sealed class OnlyConverted
    {
        [JsonConverter(typeof(UpperCase))] public string Text { get; set; } = "text";
        [JsonConverter(typeof(UpperCase))] public string? Null { get; set; }
        public int B { get; set; }
    }

    private sealed class OnlyQuoted
    {
        [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public int Number { get; set; } = 1;
        [JsonNumberHandling(JsonNumberHandling.WriteAsString)] public Dictionary<string, int> Map { get; set; } = new() { ["a"] = 1 };
    }

    private sealed class OnlyRenamed
    {
        [JsonPropertyName("z")] public int A { get; set; } = 1;
        [JsonPropertyOrder(-1)] public int B { get; set; } = 2;
        [JsonInclude] public int C = 3;
        [JsonInclude] internal int D { get; set; } = 4;
    }

    private sealed class OnlyExtended
    {
        [JsonExtensionData] public Dictionary<string, object> Extra { get; set; } = new() { ["z"] = 1, ["a"] = 2 };
        public int M { get; set; }
    }

    /// <summary>One kind of attribute per type, so that none hides behind another's effect.</summary>
    [Fact]
    public void Each_property_attribute_alone_is_byte_identical()
    {
        AssertSameBytes(new OnlyDefaultIgnored());
        AssertSameBytes(new OnlyDefaultIgnored { Zero = 1 });
        AssertSameBytes(new OnlyNeverIgnored());
        AssertSameBytes(new OnlyIgnored());
        AssertSameBytes(new OnlyConverted());
        AssertSameBytes(new OnlyQuoted());
        AssertSameBytes(new OnlyRenamed());
        AssertSameBytes(new OnlyExtended());
    }

    private struct Point
    {
        public int Z { get; set; }
        public string? Absent { get; set; }
        public Dictionary<string, double>? A { get; set; }
    }

    private sealed class HoldsStructs
    {
        public Point? Present { get; set; } = new Point { Z = 1 };
        public Point? Missing { get; set; }
        public Point Plain { get; set; }
        public Dictionary<string, Point?> Map { get; set; } = new() { ["b"] = new Point { Z = 2 }, ["a"] = null };
    }

    [Fact]
    public void Structs_are_byte_identical()
    {
        var point = new Point { Z = 1, A = new() { ["b"] = 0.1, ["B"] = 2 } };
        AssertSameBytes(point);
        AssertSameBytes<Point?>(point);
        AssertSameBytes(new KeyValuePair<string, int>("k", 1));
        AssertSameBytes<KeyValuePair<string, int>?>(new KeyValuePair<string, int>("k", 1));
        AssertSameBytes<int?>(5);
        AssertSameBytes((1, 2));
        AssertSameBytes(new HoldsStructs());
    }

    private sealed class Friends
    {
        public Base First { get; set; } = new Derived();
        public object Second { get; set; } = new Derived();
        public object Third { get; set; } = new Derived();
    }

    /// <summary>System.Text.Json writes the discriminator of some of these and not of others, depending on what came before.</summary>
    [Fact]
    public void Values_written_by_their_runtime_type_are_byte_identical_next_to_each_other()
    {
        Base one = new Derived();
        object other = new Derived();
        List<Base> typed = [new Derived(), new Base(), new Derived()];
        List<object> loose = [new Derived(), new Base(), new Derived()];
        Dictionary<string, Base> typedMap = new() { ["b"] = new Derived(), ["a"] = new Derived(), ["c"] = new Base() };
        Dictionary<string, object> looseMap = new() { ["b"] = new Derived(), ["a"] = new Derived(), ["c"] = new Base() };
        Dictionary<string, Friends> friends = new() { ["b"] = new Friends(), ["a"] = new Friends() };

        AssertSameBytes(new Friends());
        AssertSameBytes(new { one, other });
        AssertSameBytes(new { other, one });
        AssertSameBytes(new { other, again = other });
        AssertSameBytes(new { one, again = one, text = "x", last = other });
        AssertSameBytes(new { typed, loose, again = loose });
        AssertSameBytes(new { loose, typedMap, looseMap, again = looseMap });
        AssertSameBytes(new { looseMap, typed, typedMap });
        AssertSameBytes(new { typedMap, looseMap });
        AssertSameBytes(new { friends, typed, again = friends, nested = new { one, other } });
        AssertSameBytes(new { friends, other });
    }

    private sealed class Unwritable
    {
        public Type? Type { get; set; }
        public Action? Action { get; set; }
        public int Number { get; set; }
    }

    [Fact]
    public void A_property_of_an_unsupported_type_has_the_same_outcome()
    {
        AssertSameOutcome(new Unwritable(), seed: 0);
        AssertSameOutcome(new Unwritable { Type = typeof(int) }, seed: 0);
        AssertSameOutcome(new Unwritable { Action = () => { } }, seed: 0);
    }

    /// <summary>A lone surrogate is written as U+FFFD, which moves the key past ones it used to sort before.</summary>
    [Fact]
    public void A_key_with_a_lone_surrogate_is_byte_identical()
    {
        AssertSameBytes(new DocumentCapture
        {
            Source = "\udc00x",
            Nodes = { ["\ud800"] = new Node(), ["\ue000"] = new Node { Name = "a\ud800" }, ["a"] = new Node() }
        });
    }

    [Fact]
    public void Both_writers_refuse_the_same_values()
    {
        var sameOnceWritten = new DocumentCapture { Nodes = { ["\ud800"] = new Node(), ["\ud801"] = new Node() } };
        AssertBothRefuse(sameOnceWritten);

        var cycle = ValueNode.FromList([], ordered: true);
        cycle.Items!.Add(cycle);
        AssertBothRefuse(new DocumentCapture { Nodes = { ["a"] = new Node { Members = { ["m"] = cycle } } } });

        AssertBothRefuse(new { value = double.NaN });
        AssertBothRefuse<DocumentCapture>(null!);

        static void AssertBothRefuse<T>(T value)
        {
            var expected = Outcome(() => CanonicalJson.Serialize(value));
            expected.Should().NotBeNull();
            Outcome(() => Stream(value)).Should().Be(expected);
        }
    }

    /// <summary>
    /// Entries are converted one at a time, so each starts at depth 0 unless the writer allows
    /// for it. A document too deep for Serialize must not become a file nothing can read.
    /// </summary>
    [Fact]
    public void The_nesting_limit_is_the_same_at_every_depth()
    {
        var refused = 0;
        var accepted = 0;
        for (var depth = 20; depth <= 40; depth++)
        {
            var value = ValueNode.FromInteger(1);
            for (var i = 0; i < depth; i++)
                value = ValueNode.FromList([value], ordered: true);

            Check(new DocumentCapture { Nodes = { ["a"] = new Node { Members = { ["m"] = value } } } });
            Check(new DocumentCapture { Geometry = { ["a"] = new GeometryBlob { Primitives = { new PrimitiveDef { Members = { ["m"] = value } } } } } });
            Check(new { value });
            Check(new { inArray = new[] { value } });
            Check(value);
        }

        refused.Should().BePositive();
        accepted.Should().BePositive();

        void Check<T>(T value)
        {
            var expected = Outcome(() => CanonicalJson.Serialize(value));
            Outcome(() => Stream(value)).Should().Be(expected);
            if (expected is null)
            {
                AssertSameBytes(value);
                accepted++;
            }
            else
            {
                refused++;
            }
        }
    }

    // ---- random documents ----

    [Fact]
    public void Random_captures_are_byte_identical()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var capture = new DocumentCapture
            {
                Source = Maybe(random, Text),
                RevitVersion = Maybe(random, Text),
                CapturedUtc = random.Next(2) == 0 ? null : new DateTime(random.NextInt64(DateTime.MaxValue.Ticks), DateTimeKind.Utc),
                Warnings = Many(random, Text)
            };
            for (var i = random.Next(12); i > 0; i--)
                capture.Nodes[Text(random)] = RandomNode(random);
            for (var i = random.Next(6); i > 0; i--)
                capture.Geometry[Text(random)] = RandomBlob(random);

            AssertSameOutcome(capture, seed);
        }
    }

    [Fact]
    public void Random_untyped_documents_are_byte_identical()
    {
        for (var seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            AssertSameOutcome(Map(random, 4), seed);
            AssertSameOutcome(new { z = Map(random, 3), a = RandomJson(random, 3), M = Map(random, 2) }, seed);
        }
    }

    private static void AssertSameOutcome<T>(T value, int seed)
    {
        var expected = Outcome(() => CanonicalJson.Serialize(value));
        Outcome(() => Stream(value)).Should().Be(expected, $"seed {seed}");
        if (expected is null)
            AssertSameBytes(value);
    }

    private static string Text(Random random)
    {
        if (random.Next(3) == 0)
            return AwkwardStrings[random.Next(AwkwardStrings.Length)];

        var text = new StringBuilder();
        for (var i = random.Next(8); i > 0; i--)
        {
            text.Append(random.Next(40) switch
            {
                < 24 => ((char)random.Next(' ', 0x7f)).ToString(),
                < 28 => ((char)random.Next(0, ' ')).ToString(),
                < 34 => ((char)random.Next(0x80, 0xd800)).ToString(),
                < 37 => ((char)random.Next(0xe000, 0x10000)).ToString(),
                < 39 => char.ConvertFromUtf32(random.Next(0x10000, 0x110000)),
                _ => ((char)random.Next(0xd800, 0xe000)).ToString()
            });
        }

        return text.ToString();
    }

    private static double Number(Random random) => random.Next(4) switch
    {
        0 => AwkwardDoubles[random.Next(AwkwardDoubles.Length)],
        1 => random.Next(-1000, 1000),
        2 => random.NextDouble(),
        _ => FiniteFromBits(random)
    };

    private static double FiniteFromBits(Random random)
    {
        var value = BitConverter.Int64BitsToDouble(random.NextInt64(long.MinValue, long.MaxValue));
        return double.IsFinite(value) ? value : 0;
    }

    private static T? Maybe<T>(Random random, Func<Random, T> make) where T : class =>
        random.Next(3) == 0 ? null : make(random);

    private static List<T> Many<T>(Random random, Func<Random, T> make) =>
        Enumerable.Range(0, random.Next(5)).Select(_ => make(random)).ToList();

    private static Node RandomNode(Random random)
    {
        var node = new Node
        {
            Class = Maybe(random, Text),
            Category = Maybe(random, Text),
            Name = Maybe(random, Text),
            Stub = random.Next(3) == 0 ? true : null,
            Geometry = Maybe(random, RandomPlacement),
            Parameters = Many(random, r => new ParameterEntry
            {
                Kind = Maybe(r, Text), Key = Maybe(r, Text), Value = Maybe(r, x => Value(x, 2)), Display = Maybe(r, Text)
            })
        };
        for (var i = random.Next(6); i > 0; i--)
            node.Members[Text(random)] = Value(random, 4);
        return node;
    }

    private static GeometryBlob RandomBlob(Random random) => new()
    {
        Summary = Maybe(random, r => new GeometrySummary
        {
            Volume = Number(r),
            SurfaceArea = r.Next(5) == 0 ? double.NaN : Number(r),
            Centroid = Maybe(r, x => new PointDef { X = Number(x), Y = Number(x), Z = Number(x) }),
            FaceSurfaceTypes = Many(r, Text).Distinct().ToDictionary(t => t, _ => r.Next())
        }),
        Solids = Many(random, r => new BRepDef
        {
            Kind = Maybe(r, Text),
            Edges = Many(r, x => new EdgeDef { Id = x.Next(), Curve = Maybe(x, RandomPrimitive) }),
            Faces = Many(r, x => new FaceDef { Surface = Maybe(x, RandomPrimitive), Mesh = Maybe(x, RandomMesh) }),
            IsVoid = r.Next(3) == 0 ? true : null,
            BuildOrder = Maybe(r, x => Many(x, y => y.Next())),
            Fallback = Maybe(r, RandomMesh)
        }),
        Meshes = Many(random, RandomMesh),
        Primitives = Many(random, RandomPrimitive),
        Sat = Maybe(random, r => new SatBlob { Data = Text(r) })
    };

    private static PrimitiveDef RandomPrimitive(Random random) => new() { Type = Maybe(random, Text), Members = Values(random, 2) };

    private static MeshDef RandomMesh(Random random) => new()
    {
        Vertices = Many(random, r => new PointDef { X = Number(r), Y = Number(r), Z = Number(r) }),
        Triangles = Many(random, r => r.Next())
    };

    /// <summary>The scale has its own converter, for a number that is not finite.</summary>
    private static NodeGeometry RandomPlacement(Random random) => new()
    {
        Box = Maybe(random, r => new BoxDef { Min = new PointDef { X = Number(r) } }),
        Shapes = Many(random, r => new PlacedShape
        {
            Shape = Maybe(r, Text),
            Placement = Maybe(r, x => new TransformDef { Scale = x.Next(3) == 0 ? double.NaN : Number(x) }),
            FaceMaterials = Maybe(r, x => Many(x, y => Maybe(y, Text)))
        })
    };

    private static ValueNode Value(Random random, int depth)
    {
        switch (random.Next(depth > 0 ? 8 : 5))
        {
            case 0: return ValueNode.FromDouble(Number(random));
            case 1: return ValueNode.FromInteger(random.NextInt64(long.MinValue, long.MaxValue));
            case 2: return ValueNode.FromString(Text(random));
            case 3: return ValueNode.FromBool(random.Next(2) == 0);
            case 4: return ValueNode.Null();
            case 5: return ValueNode.FromList(Many(random, r => Value(r, depth - 1)), random.Next(2) == 0);
            case 6: return ValueNode.FromMap(Values(random, depth - 1));
            default: return ValueNode.FromObject(Text(random), Values(random, depth - 1));
        }
    }

    private static Dictionary<string, ValueNode> Values(Random random, int depth) =>
        Many(random, Text).Distinct().ToDictionary(t => t, _ => Value(random, depth));

    private static Dictionary<string, object?> Map(Random random, int depth) =>
        Many(random, Text).Distinct().ToDictionary(t => t, _ => RandomJson(random, depth));

    private static object? RandomJson(Random random, int depth) => random.Next(depth > 0 ? 7 : 5) switch
    {
        0 => null,
        1 => Number(random),
        2 => Text(random),
        3 => random.Next(2) == 0,
        4 => random.Next(),
        5 => Many(random, r => RandomJson(r, depth - 1)),
        _ => Map(random, depth - 1)
    };

    // ---- streaming ----

    /// <summary>
    /// The reason the writer exists. Geometry, which sorts first, must reach the stream before the
    /// nodes are converted: here the last node cannot be, and the entries before it are already out.
    /// Fails if a change to <see cref="DocumentCapture"/> sends it down the whole-document path.
    /// </summary>
    [Fact]
    public void A_capture_is_written_entry_by_entry()
    {
        var cycle = ValueNode.FromList([], ordered: true);
        cycle.Items!.Add(cycle);
        var capture = new DocumentCapture { Nodes = { ["z"] = new Node { Members = { ["m"] = cycle } } } };
        for (var i = 0; i < 2000; i++)
        {
            capture.Geometry[$"g{i}"] = new GeometryBlob { Summary = new GeometrySummary() };
            capture.Nodes[$"n{i}"] = new Node { Name = "written" };
        }

        using var stream = new MemoryStream();
        var act = () => CanonicalJson.Write(capture, stream);

        act.Should().Throw<JsonException>();
        Encoding.UTF8.GetString(stream.ToArray()).Should().Contain("\"g999\"").And.Contain("\"n999\"");
    }

    private sealed class Observed(Func<long> observe)
    {
        public Dictionary<string, string> A { get; } =
            Enumerable.Range(0, 1000).ToDictionary(i => $"k{i:D4}", _ => new string('x', 1000));

        public List<string> B { get; } = [.. Enumerable.Repeat(new string('x', 1000), 1000)];

        /// <summary>Read after A and B have been written, since properties are written in key order.</summary>
        public long Z => observe();
    }

    /// <summary>
    /// Output must leave as it is made, not collect in the writer: the last property is read when
    /// all but a small part of the two million characters before it has reached the stream.
    /// </summary>
    [Fact]
    public void Output_is_flushed_while_writing()
    {
        using var stream = new MemoryStream();
        long seen = 0;

        CanonicalJson.Write(new Observed(() => seen = stream.Length), stream);

        seen.Should().BeGreaterThan(stream.Length - 100_000).And.BeGreaterThan(1_900_000);
    }

    [Fact]
    public void Write_leaves_the_stream_open_and_refuses_none()
    {
        using var stream = new MemoryStream();
        CanonicalJson.Write(new DocumentCapture(), stream);
        stream.CanWrite.Should().BeTrue();

        var act = () => CanonicalJson.Write(new DocumentCapture(), null!);
        act.Should().Throw<ArgumentNullException>();
    }
}
