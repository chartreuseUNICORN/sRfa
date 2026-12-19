using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Serialization;

namespace sRvt.Compose.Revit;

/// <summary>Which values of a target object still have to be set. Needs no Revit.</summary>
/// <remarks>
/// One that already reads back as recorded is left alone: setting it could change something else, and
/// most members have no setter anyway.
/// </remarks>
internal static class PendingValues
{
    /// <summary>
    /// Sets the parameters and then the members that differ. A parameter can change others, as the type
    /// of a level decides what its elevation is measured from, so the members are compared with what the
    /// parameters left behind.
    /// </summary>
    /// <param name="read">Reads the object as it is now.</param>
    /// <param name="regenerate">Brings the object up to date after its parameters were set.</param>
    /// <param name="setParameter">Takes a place in <see cref="Node.Parameters"/> of the first node read.</param>
    public static void Apply(Node wanted, string? capturedName, Func<Node> read, Action regenerate,
        Action<int, ValueNode> setParameter, Action<string, ValueNode> setMember)
    {
        var current = read();
        var parameters = Parameters(wanted, capturedName, current).ToList();
        foreach (var (parameter, index) in parameters)
            setParameter(index, parameter.Value!);

        if (parameters.Count > 0)
        {
            regenerate();
            current = read();
        }

        foreach (var member in Members(wanted, current))
            setMember(member.Key, member.Value);
    }

    /// <param name="wanted">From <see cref="ComposeStep.Node"/>.</param>
    /// <param name="current">The object as it is now, read the same way.</param>
    public static IEnumerable<KeyValuePair<string, ValueNode>> Members(Node wanted, Node current) =>
        wanted.Members
            .Where(m => IsValue(m.Value) && !(current.Members.TryGetValue(m.Key, out var now) && Same(m.Value, now)))
            .OrderBy(m => m.Key, StringComparer.Ordinal);

    /// <summary>The wanted parameter values, each with the place of the parameter in <see cref="Node.Parameters"/> of <paramref name="current"/>.</summary>
    /// <param name="capturedName">
    /// The name before a copy was renamed. A text equal to it is left alone then, because it may be the
    /// name itself under another key, and setting it would take the new name away.
    /// </param>
    public static IEnumerable<(ParameterEntry Wanted, int Index)> Parameters(Node wanted, string? capturedName, Node current)
    {
        foreach (var parameter in wanted.Parameters)
        {
            if (parameter is null || !IsValue(parameter.Value)) continue;
            if (capturedName != wanted.Name && parameter.Value!.Kind == ValueKinds.String && parameter.Value.AsString == capturedName) continue;

            var index = current.Parameters.FindIndex(p => p.Kind == parameter.Kind && p.Key == parameter.Key && p.StorageType == parameter.StorageType);
            if (index >= 0 && !Same(parameter.Value!, current.Parameters[index].Value))
                yield return (parameter, index);
        }
    }

    private static bool IsValue(ValueNode? value) =>
        value is not null && value.Kind is not (ValueKinds.Denied or ValueKinds.Error or ValueKinds.Truncated);

    private static bool Same(ValueNode a, ValueNode? b) => b is not null && CanonicalJson.Serialize(a) == CanonicalJson.Serialize(b);
}
