using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using sRvt.Serialization;

namespace sRvt.Model.Tests.Serialization;

/// <summary>
/// The version 2 codec (docs/SCHEMA-V2-DESIGN.md): what is encoded decodes to the same content, equal content gives
/// equal bytes, and what cannot be bare is tagged. Reached by reflection, like <c>CaptureFileValidation</c> in
/// <see cref="StreamingCaptureTests"/>, because it is internal.
/// </summary>
public class DeclaredValuesTests
{
    private static readonly Type Codec = typeof(CanonicalJson).Assembly.GetType("sRvt.Serialization.CaptureCodec", throwOnError: true)!;

    private static string Encode(string json, CaptureLayout layout = CaptureLayout.Lines) =>
        (string)Invoke(Codec.GetMethod("Encode", new[] { typeof(string), typeof(CaptureLayout) })!, json, layout);

    private static string Decode(string json) => (string)Invoke(Codec.GetMethod("Decode", new[] { typeof(string) })!, json);

    private static object Invoke(MethodInfo method, params object[] arguments)
    {
        try
        {
            return method.Invoke(null, arguments)!;
        }
        catch (TargetInvocationException e) when (e.InnerException is not null)
        {
            throw e.InnerException;
        }
    }

    public static TheoryData<string> Fixtures()
    {
        var data = new TheoryData<string>();
        foreach (var path in Directory.GetFiles(Path.Combine("TestData", "ProjectCapture"), "*.json", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            data.Add(path);
        }

        return data;
    }

    /// <summary>The content, keys sorted, with <c>schemaVersion</c> set to 2 as decoding leaves it.</summary>
    private static string Expected(string v1)
    {
        var node = JsonNode.Parse(v1)!.AsObject();
        node["schemaVersion"] = 2;
        return Sorted(node.ToJsonString());
    }

    private static string Sorted(string json)
    {
        using var document = JsonDocument.Parse(json);
        return Sorted(document.RootElement);
    }

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Compact, keys sorted, strings escaped one way.</summary>
    private static string Sorted(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => "{" + string.Join(",", element.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal)
            .Select(p => JsonSerializer.Serialize(p.Name, Relaxed) + ":" + Sorted(p.Value))) + "}",
        JsonValueKind.Array => "[" + string.Join(",", element.EnumerateArray().Select(Sorted)) + "]",
        JsonValueKind.String => JsonSerializer.Serialize(element.GetString(), Relaxed),
        _ => element.GetRawText()
    };

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void A_fixture_decodes_to_what_was_encoded(string path)
    {
        var text = File.ReadAllText(path);
        var v1 = text.Contains("\"declarations\":", StringComparison.Ordinal) ? Decode(text) : text;

        var v2 = Encode(v1);

        Assert.Equal(Expected(v1), Sorted(Decode(v2)));
        Assert.EndsWith("}\n", v2, StringComparison.Ordinal);
        Assert.DoesNotContain("\r", v2, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Decoding_a_file_without_declarations_changes_nothing(string path)
    {
        var text = File.ReadAllText(path);
        if (JsonDocument.Parse(text).RootElement.TryGetProperty("declarations", out _)) return;

        Assert.Equal(Sorted(text), Sorted(Decode(text)));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Encoding_is_the_same_whatever_the_order_and_layout_of_the_input(string path)
    {
        var v1 = File.ReadAllText(path);
        var v2 = Encode(v1);

        Assert.Equal(v2, Encode(Reversed(v1)));
        Assert.Equal(v2, Encode(v2)); // a v2 input is decoded and encoded again
        Assert.Equal(v2, Encode(Encode(v1, CaptureLayout.Indented)));
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public void Lines_and_indented_differ_only_in_white_space(string path)
    {
        var v1 = File.ReadAllText(path);

        var lines = Encode(v1);
        var indented = Encode(v1, CaptureLayout.Indented);

        Assert.NotEqual(lines, indented);
        Assert.Equal(Sorted(lines), Sorted(indented));
        Assert.Equal(Strip(lines), Strip(indented));
    }

    /// <summary>The white space outside strings removed.</summary>
    private static string Strip(string json)
    {
        var output = new System.Text.StringBuilder();
        var inString = false;
        for (var i = 0; i < json.Length; i++)
        {
            var c = json[i];
            if (inString)
            {
                output.Append(c);
                if (c == '\\') output.Append(json[++i]);
                else if (c == '"') inString = false;
            }
            else if (c == '"')
            {
                inString = true;
                output.Append(c);
            }
            else if (!char.IsWhiteSpace(c))
            {
                output.Append(c);
            }
        }

        return output.ToString();
    }

    private static string Reversed(string json)
    {
        static JsonNode? Reverse(JsonNode? node) => node switch
        {
            JsonObject o => new JsonObject(o.Reverse().Select(p => KeyValuePair.Create(p.Key, Reverse(p.Value?.DeepClone())))),
            JsonArray a => new JsonArray(a.Select(i => Reverse(i?.DeepClone())).ToArray()),
            _ => node?.DeepClone()
        };

        return Reverse(JsonNode.Parse(json))!.ToJsonString();
    }

    // ---- single values ----

    /// <summary>A v1 capture with one wall node, whose members are <paramref name="members"/> and, on a second wall, <paramref name="other"/>.</summary>
    private static string Capture(string members, string? other = null, string parameters = "[]") =>
        "{\"kind\":\"project\",\"schemaVersion\":1,\"geometry\":{},\"nodes\":{"
        + "\"a\":{\"class\":\"W\",\"members\":" + members + ",\"name\":\"a\",\"category\":null,\"parameters\":" + parameters + "}"
        + (other is null ? "" : ",\"b\":{\"class\":\"W\",\"members\":" + other + ",\"name\":\"b\",\"category\":null,\"parameters\":[]}")
        + "}}";

    /// <summary>The node of <paramref name="key"/> as written: a row of its class's table, or in <c>nodes</c> without a class.</summary>
    private static JsonElement Node(string v2, string key)
    {
        using var document = JsonDocument.Parse(v2);
        if (document.RootElement.TryGetProperty("tables", out var tables))
        {
            foreach (var table in tables.EnumerateObject())
            {
                if (table.Value.TryGetProperty(key, out var row)) return row.Clone();
            }
        }

        return document.RootElement.GetProperty("nodes").GetProperty(key).Clone();
    }

    private static JsonElement Types(string v2)
    {
        using var document = JsonDocument.Parse(v2);
        return document.RootElement.GetProperty("declarations").GetProperty("types").Clone();
    }

    private static void RoundTrips(string v1) => Assert.Equal(Expected(v1), Sorted(Decode(Encode(v1))));

    [Fact]
    public void A_value_of_one_shape_everywhere_is_bare_and_declared()
    {
        var v1 = Capture("{\"Width\":{\"kind\":\"double\",\"asDouble\":2.5},\"Mode\":{\"kind\":\"enum\",\"typeName\":\"M\",\"asString\":\"On\"}}");

        var v2 = Encode(v1);

        Assert.Equal("{\"Mode\":\"On\",\"Width\":2.5}", Node(v2, "a").GetProperty("members").GetRawText());
        Assert.Equal("{\"W\":{\"Mode\":\"enum M\",\"Width\":\"double\"}}", Sorted(Types(v2)));
        RoundTrips(v1);
    }

    [Fact]
    public void A_place_with_two_shapes_is_not_declared_and_its_values_are_tagged()
    {
        var v1 = Capture("{\"X\":{\"kind\":\"double\",\"asDouble\":1}}", "{\"X\":{\"kind\":\"int\",\"asInteger\":1}}");

        var v2 = Encode(v1);

        Assert.Equal("{\"X\":{\"asDouble\":1,\"kind\":\"double\"}}", Node(v2, "a").GetProperty("members").GetRawText());
        Assert.Equal("{}", Sorted(Types(v2)));
        RoundTrips(v1);
    }

    [Fact]
    public void An_error_null_or_non_finite_value_is_tagged_where_the_place_is_declared()
    {
        var v1 = Capture("{\"X\":{\"kind\":\"double\",\"asDouble\":1}}",
            "{\"X\":{\"kind\":\"error\",\"reason\":\"boom\"}}");
        var v2 = Encode(v1);
        Assert.Equal("{\"X\":1}", Node(v2, "a").GetProperty("members").GetRawText());
        Assert.Equal("{\"X\":{\"kind\":\"error\",\"reason\":\"boom\"}}", Node(v2, "b").GetProperty("members").GetRawText());
        RoundTrips(v1);

        var withNull = Capture("{\"X\":{\"kind\":\"double\",\"asDouble\":1}}", "{\"X\":{\"kind\":\"null\"}}");
        Assert.Equal("{\"X\":null}", Node(Encode(withNull), "b").GetProperty("members").GetRawText());
        RoundTrips(withNull);

        var nonFinite = Capture("{\"X\":{\"kind\":\"double\",\"asDouble\":1}}", "{\"X\":{\"kind\":\"double\",\"asString\":\"NaN\"}}");
        Assert.Equal("{\"X\":{\"asString\":\"NaN\",\"kind\":\"double\"}}", Node(Encode(nonFinite), "b").GetProperty("members").GetRawText());
        RoundTrips(nonFinite);
    }

    [Fact]
    public void A_legacy_enum_without_a_type_name_is_tagged()
    {
        var v1 = Capture("{\"E\":{\"kind\":\"enum\",\"asString\":\"On\"}}");

        var v2 = Encode(v1);

        Assert.Equal("{\"E\":{\"asString\":\"On\",\"kind\":\"enum\"}}", Node(v2, "a").GetProperty("members").GetRawText());
        RoundTrips(v1);
    }

    [Fact]
    public void An_object_with_a_member_named_kind_is_tagged_so_that_it_reads_back()
    {
        var v1 = Capture("{\"O\":{\"kind\":\"object\",\"typeName\":\"T\",\"members\":{\"kind\":{\"kind\":\"string\",\"asString\":\"x\"}}}}");

        var v2 = Encode(v1);

        Assert.Equal("object T", Types(v2).GetProperty("W").GetProperty("O").GetString());
        Assert.Equal("{\"O\":{\"kind\":\"object\",\"members\":{\"kind\":\"x\"},\"typeName\":\"T\"}}",
            Node(v2, "a").GetProperty("members").GetRawText());
        RoundTrips(v1);
    }

    [Fact]
    public void A_map_with_an_entry_named_kind_is_tagged_so_that_it_reads_back()
    {
        var v1 = Capture("{\"M\":{\"kind\":\"map\",\"entries\":{\"kind\":{\"kind\":\"int\",\"asInteger\":1}}}}");

        var v2 = Encode(v1);

        Assert.Equal("map int", Types(v2).GetProperty("W").GetProperty("M").GetString());
        Assert.Equal("{\"M\":{\"entries\":{\"kind\":{\"asInteger\":1,\"kind\":\"int\"}},\"kind\":\"map\"}}",
            Node(v2, "a").GetProperty("members").GetRawText());
        RoundTrips(v1);
    }

    [Fact]
    public void An_empty_list_declares_items_of_any_shape()
    {
        var v1 = Capture("{\"L\":{\"kind\":\"list\",\"ordered\":false,\"items\":[]}}");

        var v2 = Encode(v1);

        Assert.Equal("set any", Types(v2).GetProperty("W").GetProperty("L").GetString());
        Assert.Equal("{\"L\":[]}", Node(v2, "a").GetProperty("members").GetRawText());
        RoundTrips(v1);
    }

    [Fact]
    public void A_type_name_with_a_tilde_is_kept()
    {
        var v1 = Capture("{\"L\":{\"kind\":\"list\",\"ordered\":true,\"items\":[{\"kind\":\"enum\",\"typeName\":\"A~B\",\"asString\":\"x\"}]}}");

        var v2 = Encode(v1);

        Assert.Equal("list enum A~B", Types(v2).GetProperty("W").GetProperty("L").GetString());
        RoundTrips(v1);
    }

    [Fact]
    public void A_parameter_like_its_definition_is_compact_and_one_unlike_it_is_long()
    {
        var parameter = "{\"kind\":\"builtIn\",\"key\":\"P\",\"storageType\":\"Double\",\"value\":{\"kind\":\"double\",\"asDouble\":1},\"display\":\"1 m\"}";
        var odd = "{\"kind\":\"builtIn\",\"key\":\"P\",\"storageType\":\"Integer\",\"value\":{\"kind\":\"double\",\"asDouble\":2}}";
        var v1 = Capture("{}", parameters: "[" + parameter + "," + parameter + "," + odd + "]");

        var v2 = Encode(v1);

        var parameters = Node(v2, "a").GetProperty("parameters");
        Assert.Equal("[\"P\",1,\"1 m\"]", parameters[0].GetRawText());
        Assert.Equal("{\"key\":\"P\",\"kind\":\"builtIn\",\"storageType\":\"Integer\",\"value\":{\"asDouble\":2,\"kind\":\"double\"}}",
            parameters[2].GetRawText());
        RoundTrips(v1);
    }

    [Fact]
    public void A_json_null_where_a_value_belongs_is_refused()
    {
        var v1 = Capture("{\"X\":null}");

        var error = Assert.Throws<JsonException>(() => Encode(v1));

        Assert.Contains("null", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_bare_value_where_nothing_is_declared_does_not_decode()
    {
        var v2 = "{\"declarations\":{\"parameters\":{},\"types\":{}},\"kind\":\"project\",\"nodes\":{\"a\":{\"class\":\"W\",\"members\":{\"X\":1},\"parameters\":[]}},\"schemaVersion\":2}";

        var error = Assert.Throws<JsonException>(() => Decode(v2));

        Assert.Equal("nodes['a'].members['X'] is a bare number, but no shape is declared there.", error.Message);
    }

    [Fact]
    public void A_bare_value_that_does_not_fit_its_shape_does_not_decode()
    {
        var v2 = "{\"declarations\":{\"parameters\":{},\"types\":{\"W\":{\"X\":\"list int\"}}},\"kind\":\"project\",\"nodes\":{\"a\":{\"class\":\"W\",\"members\":{\"X\":[1,\"s\"]},\"parameters\":[]}},\"schemaVersion\":2}";

        var error = Assert.Throws<JsonException>(() => Decode(v2));

        Assert.Equal("nodes['a'].members['X'].items[1] is a bare string, which does not fit its shape 'int'.", error.Message);
    }

    [Fact]
    public void A_compact_parameter_without_a_definition_does_not_decode()
    {
        var v2 = "{\"declarations\":{\"parameters\":{},\"types\":{}},\"kind\":\"project\",\"nodes\":{\"a\":{\"class\":\"W\",\"members\":{},\"parameters\":[[\"P\",1]]}},\"schemaVersion\":2}";

        var error = Assert.Throws<JsonException>(() => Decode(v2));

        Assert.Equal("nodes['a'].parameters[0] names 'P', which has no definition in declarations.parameters.", error.Message);
    }

    [Fact]
    public void A_v1_capture_with_declarations_is_refused()
    {
        var v1 = Capture("{}").Replace("\"geometry\":{}", "\"declarations\":{},\"geometry\":{}", StringComparison.Ordinal);

        Assert.Throws<JsonException>(() => Encode(v1));
    }
}
