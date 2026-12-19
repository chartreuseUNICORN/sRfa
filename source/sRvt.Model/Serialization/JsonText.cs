using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace sRvt.Serialization;

/// <summary>
/// What the other sRvt assemblies need of System.Text.Json beside <see cref="CanonicalJson"/>. They must not
/// use it themselves: on .NET Framework they could then get, or give, another add-in's copy
/// (docs/LESSONS-LEARNED.md). Every method throws <see cref="JsonLoadException"/> when it does not load.
/// </summary>
public static class JsonText
{
    /// <summary>Apart from the methods, for the reason given at <see cref="CanonicalJson.Options"/>.</summary>
    private static class Options
    {
        internal static readonly JsonSerializerOptions Strict = new()
        {
            PropertyNameCaseInsensitive = true,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
    }

    /// <summary>
    /// Read JSON in which every property must map to a member. Matching is case-insensitive, as in
    /// <see cref="CanonicalJson.Deserialize{T}"/>.
    /// </summary>
    /// <param name="json">The JSON.</param>
    /// <param name="name">What the JSON is, to start the message with.</param>
    /// <exception cref="FormatException">The JSON is malformed, null, or does not fit <typeparamref name="T"/>.</exception>
    public static T ParseStrict<T>(string json, string name) where T : class
    {
        if (json is null) throw new ArgumentNullException(nameof(json));

        return JsonDependencies.Guard(() => ParseStrictCore<T>(json, name));
    }

    private static T ParseStrictCore<T>(string json, string name) where T : class
    {
        try
        {
            return JsonSerializer.Deserialize<T>(json, Options.Strict)
                   ?? throw new FormatException(name + " is invalid: the JSON is null.");
        }
        catch (JsonException ex)
        {
            throw new FormatException(name + " is invalid: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// The object <paramref name="json"/> with the properties of the object <paramref name="added"/>: a list
    /// is appended to the list of the same name, and any other value replaces it.
    /// </summary>
    public static string Extend(string json, string added) => JsonDependencies.Guard(() => ExtendCore(json, added));

    private static string ExtendCore(string json, string added)
    {
        var result = JsonNode.Parse(json)!.AsObject();
        foreach (var property in JsonNode.Parse(added)!.AsObject())
        {
            if (property.Value is JsonArray more && result[property.Key] is JsonArray list)
            {
                foreach (var item in more)
                    list.Add(item?.DeepClone());
            }
            else
            {
                result[property.Key] = property.Value?.DeepClone();
            }
        }

        return result.ToJsonString();
    }
}
