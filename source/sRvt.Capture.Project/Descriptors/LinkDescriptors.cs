using System;
using System.Diagnostics.CodeAnalysis;
using Autodesk.Revit.DB;
using sRvt.Reflection;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Walker;

namespace sRvt.Capture.Project.Descriptors;

/// <summary>
/// sRvt's own. <c>LinkedElementId</c> is an id of the linked document. Looked up in this one, as any other id is,
/// it would name nothing or a different element.
/// </summary>
internal sealed class LinkedIdDescriptor : Descriptor, IDescriptorConfigurator
{
    private readonly Func<ValueNode> _linked;

    private LinkedIdDescriptor(Func<ValueNode> linked) => _linked = linked;

    /// <summary>Null when the value is neither of the two classes that have such an id.</summary>
    public static Descriptor? For(object? value, Type? level, CaptureContext context)
    {
        if (level == typeof(Reference) && value is Reference reference)
            return new LinkedIdDescriptor(() => context.EncodeLinkedId(Held.Call(reference, r => r.ElementId), Held.Call(reference, r => r.LinkedElementId)));
        if (level == typeof(LinkElementId) && value is LinkElementId id)
            return new LinkedIdDescriptor(() => context.EncodeLinkedId(Held.Call(id, i => i.LinkInstanceId), Held.Call(id, i => i.LinkedElementId)));
        return null;
    }

    public void Configure(IMemberConfigurator configuration) =>
        configuration.Member(nameof(Reference.LinkedElementId)).Resolve(() => (object)_linked());
}

/// <summary>A link reached as a value, which <see cref="CaptureContext.NodeKey"/> gives no key.</summary>
internal sealed class LinkConverter : IValueConverter
{
    private readonly CaptureContext _context;

    public LinkConverter(CaptureContext context) => _context = context;

    public bool TryConvert(object value, [NotNullWhen(true)] out ValueNode? node)
    {
        node = value is Element element ? _context.LinkText(element) : null;
        return node is not null;
    }
}
