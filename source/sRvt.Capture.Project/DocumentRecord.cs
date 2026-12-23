using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Reflection.Walker;

namespace sRvt.Capture.Project;

/// <summary>
/// What belongs to the document and to no element: the parameter bindings, the worksets and the warnings of
/// Revit. The other members of the node <see cref="Key"/> are read by the walker.
/// </summary>
/// <remarks>
/// The bindings and the warnings are ready-made values, so the budget for collections does not cut them: a
/// project can bind more parameters than it allows, and a part of either list would look like all of it.
/// </remarks>
internal static class DocumentRecord
{
    /// <summary>Node key of the document itself.</summary>
    public const string Key = "Document";

    /// <summary>Key prefix of a workset, before its UniqueId.</summary>
    public const string WorksetKeyPrefix = "Workset:";

    /// <summary>Prefix of the key of a binding whose parameter has no element, before the parameter's name.</summary>
    public const string DefinitionKeyPrefix = "Definition:";

    public static string WorksetKey(Workset workset) =>
        WorksetKeyPrefix + Held.Call(workset, w => w.UniqueId).ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// The worksets that users make. The other kinds are left out: Revit has one for each view, each family and
    /// each project standard, and they say nothing that the element itself does not.
    /// </summary>
    public static List<Workset> Worksets(Document document)
    {
        if (!document.IsWorkshared)
            return new List<Workset>();

        using var collector = new FilteredWorksetCollector(document);
        return Held.Items<Workset>(collector.OfKind(WorksetKind.UserWorkset));
    }

    /// <summary>
    /// The project and shared parameters, each with the categories it is bound to. The key is what an id of the
    /// parameter is written as, so the UniqueId of its <see cref="ParameterElement"/>.
    /// </summary>
    public static ValueNode ParameterBindings(CaptureContext context)
    {
        var entries = new List<KeyValuePair<string, ValueNode>>();
        var bindings = context.Document.ParameterBindings;
        var iterator = bindings.ForwardIterator();
        while (iterator.MoveNext())
        {
            var definition = iterator.Key;
            var id = definition is InternalDefinition known ? context.EncodeId(Held.Call(known, d => d.Id)) : ValueNode.Null();
            var key = id.Kind == ValueKinds.Ref ? id.Ref! : DefinitionKeyPrefix + (definition is null ? "" : Held.Call(definition, d => d.Name));
            entries.Add(new(key, Guarded(() => Binding(context, definition, id, iterator.Current))));
        }

        GC.KeepAlive(iterator);
        GC.KeepAlive(bindings);
        return ObjectWalker.MapOf(entries);
    }

    private static ValueNode Binding(CaptureContext context, Definition? definition, ValueNode id, object? binding)
    {
        var says = Members((nameof(InternalDefinition.Id), id));
        if (definition is not null)
            says[nameof(Definition.Name)] = Guarded(() => ValueNode.FromString(Held.Call(definition, d => d.Name) ?? ""));
        if (definition is InternalDefinition known)
            says[nameof(InternalDefinition.VariesAcrossGroups)] = Guarded(() => ValueNode.FromBool(Held.Call(known, d => d.VariesAcrossGroups)));

        var members = Members((nameof(Definition), definition is null
            ? ValueNode.Null()
            : ValueNode.FromObject(definition.GetType().FullName!, says)));
        if (binding is ElementBinding bound)
            members[nameof(ElementBinding.Categories)] = Guarded(() => ObjectWalker.UnorderedListOf(
                Held.Items<Category>(Held.Call(bound, b => b.Categories)).Select(c => ValueNode.FromRef(context.NodeKey(c)!))));

        // InstanceBinding or TypeBinding: the class is what says which of the two it is.
        return ValueNode.FromObject(binding?.GetType().FullName ?? typeof(Binding).FullName!, members);
    }

    /// <summary>The warnings that Revit shows under Review Warnings.</summary>
    public static ValueNode Warnings(CaptureContext context) =>
        ObjectWalker.UnorderedListOf(context.Document.GetWarnings().Select(w => Guarded(() => Warning(context, w))));

    private static ValueNode Warning(CaptureContext context, FailureMessage warning)
    {
        var node = ValueNode.FromObject(typeof(FailureMessage).FullName!, Members(
            (nameof(FailureMessage.GetDescriptionText), ValueNode.FromString(warning.GetDescriptionText() ?? "")),
            (nameof(FailureMessage.GetSeverity), ValueNode.FromEnum(typeof(FailureSeverity).FullName!, EnumNames.Canonical(warning.GetSeverity()))),
            (nameof(FailureMessage.GetFailureDefinitionId), DefinitionId(warning)),
            (nameof(FailureMessage.GetFailingElements), Ids(context, warning.GetFailingElements())),
            (nameof(FailureMessage.GetAdditionalElements), Ids(context, warning.GetAdditionalElements()))));
        GC.KeepAlive(warning);
        return node;
    }

    private static ValueNode DefinitionId(FailureMessage warning)
    {
        var id = warning.GetFailureDefinitionId();
        return id is null ? ValueNode.Null() : ValueNode.FromString(Held.Call(id, i => i.Guid).ToString("D", CultureInfo.InvariantCulture));
    }

    private static ValueNode Ids(CaptureContext context, IEnumerable<ElementId> ids) =>
        ObjectWalker.UnorderedListOf(ids.Select(context.EncodeId));

    private static Dictionary<string, ValueNode> Members(params (string Name, ValueNode Value)[] members) =>
        members.ToDictionary(m => m.Name, m => m.Value, StringComparer.Ordinal);

    /// <summary>One that cannot be read is an error in its place, and the rest is still read.</summary>
    private static ValueNode Guarded(Func<ValueNode> read)
    {
        try
        {
            return read();
        }
        catch (Exception exception)
        {
            return ValueNode.Error(exception.GetType().FullName ?? exception.GetType().Name);
        }
    }
}
