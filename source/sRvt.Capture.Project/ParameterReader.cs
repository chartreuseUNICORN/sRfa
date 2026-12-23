using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Serialization;

namespace sRvt.Capture.Project;

/// <summary>
/// A node's <c>parameters</c> list (docs/PROJECT-CAPTURE-PLAN.md, "Parameters"): keyed by
/// definition identity, value by <see cref="StorageType"/>, display string as an optional extra.
/// </summary>
/// <remarks>
/// <b>Order.</b> <see cref="Element.Parameters"/> is a set with no order contract, so entries are
/// sorted by (kind, key, canonical value). Two parameters with one identity (two project
/// parameters sharing a name) keep the first key; the rest get <c>key#n</c>, and the node gets a
/// warning, because the validator rejects a repeated identity.
/// </remarks>
internal static class ParameterReader
{
    /// <param name="parameters">The parameter each entry was read from, in the same order.</param>
    public static List<ParameterEntry> Read(Element element, CaptureContext context, List<string> warnings, string nodeKey,
        out List<Parameter> parameters)
    {
        var entries = new List<(ParameterEntry Entry, string Canonical, Parameter Source)>();
        foreach (var parameter in Held.Items<Parameter>(Held.Call(element, e => e.Parameters)))
        {
            var entry = ReadOne(parameter, context);
            if (entry is null)
                continue;

            entries.Add((entry, CanonicalJson.Serialize(entry.Value), parameter));
        }

        var sorted = entries
            .OrderBy(e => e.Entry.Kind, StringComparer.Ordinal)
            .ThenBy(e => e.Entry.Key, StringComparer.Ordinal)
            .ThenBy(e => e.Canonical, StringComparer.Ordinal)
            .ThenBy(e => e.Entry.StorageType, StringComparer.Ordinal)
            .ToList();
        var ordered = sorted.Select(e => e.Entry).ToList();
        parameters = sorted.Select(e => e.Source).ToList();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var all = new HashSet<string>(ordered.Select(e => e.Kind + "\n" + e.Key), StringComparer.Ordinal);
        foreach (var entry in ordered)
        {
            if (seen.Add(entry.Kind + "\n" + entry.Key))
                continue;

            var original = entry.Key;
            var n = 2;
            string candidate;
            do
            {
                candidate = original + "#" + n.ToString(CultureInfo.InvariantCulture);
                n++;
            } while (all.Contains(entry.Kind + "\n" + candidate) || seen.Contains(entry.Kind + "\n" + candidate));

            entry.Key = candidate;
            seen.Add(entry.Kind + "\n" + candidate);
            warnings.Add($"node {nodeKey}: parameter {entry.Kind} '{original}' appears more than once; the repeat is keyed '{candidate}'.");
        }

        return ordered;
    }

    private static ParameterEntry? ReadOne(Parameter parameter, CaptureContext context)
    {
        var definition = parameter.Definition;
        if (definition is null)
            return null;

        string kind;
        string key;
        if (parameter.IsShared)
        {
            kind = ParameterKinds.Shared;
            key = parameter.GUID.ToString("D");
        }
        else if (definition is InternalDefinition { BuiltInParameter: var builtIn } && builtIn != BuiltInParameter.INVALID)
        {
            kind = ParameterKinds.BuiltIn;
            key = CaptureContext.BuiltInParameterName((long)builtIn) ?? builtIn.ToString();
        }
        else
        {
            kind = ParameterKinds.Project;
            key = definition.Name;
        }

        var storage = parameter.StorageType;
        ValueNode value;
        try
        {
            value = storage switch
            {
                StorageType.Double => ReadDouble(),
                StorageType.Integer => ValueNode.FromInteger(parameter.AsInteger()),
                StorageType.String => parameter.AsString() is { } text ? ValueNode.FromString(text) : ValueNode.Null(),
                StorageType.ElementId => context.EncodeId(parameter.AsElementId()),
                _ => ValueNode.Null()
            };
        }
        catch (Exception exception)
        {
            value = ValueNode.Error(exception.GetType().FullName ?? exception.GetType().Name);
        }

        // The display of an unset double was "0", as for a real 0 (measured on Revit 2024, issue 47).
        // No display for an id: AsValueString gives the raw id number (or a name the ref already
        // resolves), which changes when the document renumbers and says nothing the ref does not.
        string? display = null;
        if (parameter.HasValue && storage != StorageType.ElementId)
        {
            try
            {
                display = parameter.AsValueString();
            }
            catch (Exception)
            {
                // Optional extra; a parameter whose display string throws simply has none.
            }
        }

        var spec = ParameterSpec.Of(definition, storage);

        GC.KeepAlive(definition);
        GC.KeepAlive(parameter);
        return new ParameterEntry
        {
            Kind = kind,
            Key = key,
            StorageType = storage.ToString(),
            Spec = spec,
            Value = value,
            Display = display
        };

        ValueNode ReadDouble()
        {
            var number = parameter.AsDouble();
            if (UnsetDouble.Is(number))
                number = UnsetDouble.ToZero(number, $"parameter {kind} {key}", context.DoubleZeroed);
            return ValueNode.FromDouble(number);
        }
    }
}
