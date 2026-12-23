using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using sRvt.Reflection.Walker;

namespace sRvt.Capture.Project;

/// <summary>
/// Parts of values that a reader makes itself, instead of the walker. Revit-free, so it is tested without Revit.
/// </summary>
internal static class ReadyMade
{
    public static Dictionary<string, ValueNode> Members(params (string Name, ValueNode Value)[] members) =>
        members.ToDictionary(m => m.Name, m => m.Value, StringComparer.Ordinal);

    /// <summary>One that cannot be read is an error in its place, and the rest is still read.</summary>
    public static ValueNode Guarded(Func<ValueNode> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return Error(exception);
        }
    }

    public static ValueNode Error(Exception exception)
    {
        while (exception is TargetInvocationException { InnerException: { } inner })
            exception = inner;
        return ValueNode.Error(exception.GetType().FullName ?? exception.GetType().Name);
    }

    /// <summary>
    /// A getter that takes an argument, as a map with an entry for each argument it was asked for. It leaves out those
    /// for which <paramref name="read"/> gives null, which means that nothing was set. One that throws is an error in its entry.
    /// </summary>
    /// <param name="arguments">What to ask for.</param>
    /// <param name="key">What a reference to the argument is written as. Called only for an entry.</param>
    /// <param name="read">The value for one argument, or null when it is what Revit has when nobody set anything.</param>
    public static ValueNode MapOver<T>(IEnumerable<T> arguments, Func<T, string> key, Func<T, ValueNode?> read)
    {
        var entries = new List<KeyValuePair<string, ValueNode>>();
        foreach (var argument in arguments)
        {
            ValueNode? value;
            try
            {
                value = read(argument);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                value = Error(exception);
            }

            if (value is not null)
                entries.Add(new(key(argument), value));
        }

        return ObjectWalker.MapOf(entries);
    }

    /// <summary>Whether a value is a dictionary: a generic one need not be an <see cref="IDictionary"/> too.</summary>
    public static bool IsMap(object value) => value is IDictionary ||
        value.GetType().GetInterfaces().Any(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IDictionary<,>));

    /// <summary>
    /// The entries of a dictionary of any type. A generic one gives a <c>KeyValuePair</c> where an older one gives a
    /// <see cref="DictionaryEntry"/>; both have a <c>Key</c> and a <c>Value</c>.
    /// </summary>
    public static IEnumerable<(object Key, object? Value)> EntriesOf(IEnumerable map)
    {
        foreach (var entry in map)
        {
            var type = entry!.GetType();
            yield return (type.GetProperty("Key")!.GetValue(entry)!, type.GetProperty("Value")!.GetValue(entry));
        }
    }

    /// <summary>The map, or null when it has no entry.</summary>
    public static ValueNode? OrNothing(ValueNode map) => map.Entries is { Count: 0 } ? null : map;
}
