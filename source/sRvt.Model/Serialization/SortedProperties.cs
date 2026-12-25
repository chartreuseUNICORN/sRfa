// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Text.Json;

namespace sRvt.Serialization;

/// <summary>
/// The names of JSON properties, one string for each that repeats. Every read of <see cref="JsonProperty.Name"/> makes
/// a new string, and a capture has some tens of millions of properties with a few hundred names.
/// </summary>
/// <remarks>
/// A name is found by the one before it in its object, since objects of one kind have their properties in one order;
/// a wrong guess costs what no guess would. Not for use by two threads at once.
/// </remarks>
internal sealed class PropertyNames
{
    /// <summary>The most names kept, so that a map with a key for each of a million nodes does not stay in memory.</summary>
    private const int MaxNames = 4096;

    private readonly Dictionary<string, string> _following = new(StringComparer.Ordinal);

    [ThreadStatic] private static PropertyNames? t_current;

    public static PropertyNames Current => t_current ??= new PropertyNames();

    /// <param name="property">The property.</param>
    /// <param name="before">The name of the property before it in its object; empty for the first.</param>
    public string Of(JsonProperty property, string before)
    {
        if (_following.TryGetValue(before, out var guess) && property.NameEquals(guess)) return guess;

        var name = property.Name;
        if (_following.Count >= MaxNames) _following.Clear();
        _following[before] = name;
        return name;
    }
}

/// <summary>
/// The properties of one object in ordinal order of their names, as pairs of name and value. Disposing it lets the
/// next object use its list.
/// </summary>
internal sealed class SortedProperties : IDisposable
{
    /// <summary>A list that grew beyond this is not kept.</summary>
    private const int MaxKept = 1024;

    private static readonly IComparer<KeyValuePair<string, JsonElement>> ByName =
        Comparer<KeyValuePair<string, JsonElement>>.Create((a, b) => string.CompareOrdinal(a.Key, b.Key));

    [ThreadStatic] private static Stack<SortedProperties>? t_free;

    private readonly List<KeyValuePair<string, JsonElement>> _properties = new();

    private SortedProperties()
    {
    }

    /// <param name="element">An object.</param>
    /// <param name="extraName">One more property to put among them; null for none.</param>
    /// <param name="extraValue">Its value.</param>
    /// <param name="except">The name of a property to leave out; null for none.</param>
    /// <exception cref="ArgumentException">Two properties have one name.</exception>
    public static SortedProperties Of(JsonElement element, string? extraName = null, JsonElement extraValue = default, string? except = null)
    {
        var free = t_free ??= new Stack<SortedProperties>();
        var result = free.Count > 0 ? free.Pop() : new SortedProperties();
        result.Fill(element, extraName, extraValue, except);
        return result;
    }

    private void Fill(JsonElement element, string? extraName, JsonElement extraValue, string? except)
    {
        var names = PropertyNames.Current;
        var name = "";
        var inOrder = true;
        foreach (var property in element.EnumerateObject())
        {
            var next = names.Of(property, name);
            inOrder &= _properties.Count == 0 || string.CompareOrdinal(name, next) < 0;
            name = next;
            if (name == except) continue;
            _properties.Add(new KeyValuePair<string, JsonElement>(name, property.Value));
        }

        if (extraName is not null) _properties.Add(new KeyValuePair<string, JsonElement>(extraName, extraValue));
        if (inOrder && extraName is null) return;

        _properties.Sort(ByName);
        for (var i = 1; i < _properties.Count; i++)
        {
            if (_properties[i].Key == _properties[i - 1].Key)
                throw new ArgumentException($"An item with the same key has already been added. Key: {_properties[i].Key}");
        }
    }

    public List<KeyValuePair<string, JsonElement>>.Enumerator GetEnumerator() => _properties.GetEnumerator();

    public void Dispose()
    {
        if (_properties.Count > MaxKept) return;
        _properties.Clear();
        t_free!.Push(this);
    }
}
