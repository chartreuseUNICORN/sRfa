using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Capture.Project;
using sRvt.Identity;
using sRvt.Reflection.Binding;

namespace sRvt.Compose.Revit;

/// <summary>
/// Composes into an open document: <c>Composer.Compose(request, new DocumentExecutor(document))</c>.
/// Call it in a valid API context, with no transaction or transaction group open.
/// </summary>
/// <remarks>
/// <para>
/// <b>Not yet run in Revit.</b> It compiles for 2022 to 2027, and the parts without Revit have tests.
/// The dev command <c>ComposeCheckCommand</c> is the proof to run.
/// </para>
/// <para>
/// <b>Routes.</b> Nothing here names a class. <see cref="ElementBinder"/> finds the factory and the
/// setters, and what the API offers no setter for is tried through the element's parameters. So any
/// element class is attempted, but only <see cref="ComposeSupport"/> says what is claimed. Categories,
/// and so line styles, are not elements and fail with that reason.
/// </para>
/// <para>
/// <b>Units.</b> A capture records numbers as the API gives them, which is in Revit's internal units
/// (feet for a length) whatever units the document shows. The setters take the same, so nothing is
/// converted, and <see cref="ParameterEntry.Display"/> is never read.
/// </para>
/// </remarks>
public sealed class DocumentExecutor : IComposeExecutor
{
    private readonly Document _document;
    private readonly ScopeManifest _manifest;
    private readonly ElementReader _reader;
    private readonly ObjectBinder _values;
    private readonly ElementBinder _binder;
    private DocumentCapture? _before;

    public DocumentExecutor(Document document)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _manifest = ScopeManifest.LoadDefault();
        // Matching needs no geometry, and it is most of the time a capture takes.
        _manifest.Geometry = GeometryLevel.None;
        // An older capture has methods that are no longer recorded. Read them too, or each would be
        // reported as missing in the target.
        _manifest.KeptMethods = null;
        _reader = new ElementReader(document, _manifest);
        _values = new ObjectBinder(new BinderOptions(_reader.ReadValue, ApiType) { Convert = FromReference });
        _binder = new ElementBinder(typeof(Document), _values);
    }

    /// <summary>
    /// From a capture, so that the keys are the same by construction. A root that finds nothing here
    /// is not a failure: a new document lacks much.
    /// </summary>
    public ITargetIndex Target => new CaptureKeyIndex(Before);

    public IEnumerable<string> NamesInUse(string className) =>
        Before.Nodes.Values.Where(n => n.Class == className).Select(n => n.Name).OfType<string>();

    private DocumentCapture Before => _before ??= ProjectCapture.Capture(_document, _manifest, DateTime.UtcNow, out _, out _);

    public IComposeScope BeginRun()
    {
        // The run changes the document, so another use of this executor must capture it again.
        _before = null;
        return new RunScope(_document, "Compose");
    }

    public IObjectScope BeginObject(string sourceKey) => new ObjectScope(_document, "Compose object");

    public CreatedObject Create(ComposeStep step)
    {
        var type = ApiType(step.Node.Class ?? "");
        if (type is null || !typeof(Element).IsAssignableFrom(type))
            throw new NotSupportedException($"{step.Node.Class ?? "An object without a class"} is not an element class of this Revit version, and only elements can be created so far.");

        var element = (Element)_binder.Create(type, _document, step.Node.Members);
        if (step.Node.Name is { } name && element.Name != name)
            element.Name = name;

        var id = element.UniqueId;
        GC.KeepAlive(element);
        return new CreatedObject(id);
    }

    public void Configure(ComposeStep step, string targetId)
    {
        var element = Find(targetId);
        IReadOnlyList<Parameter>? parameters = null;

        // Regenerate is not in a Try: after it fails, RevitAPI.xml allows nothing but undoing the transaction.
        PendingValues.Apply(step.Node, step.Source.Name,
            read: () =>
            {
                var node = _reader.Read(element, out var read);
                parameters ??= read;
                return node;
            },
            regenerate: _document.Regenerate,
            setParameter: (index, value) =>
            {
                if (!parameters![index].IsReadOnly)
                    Try(() => Set(parameters[index], value));
            },
            setMember: (member, value) => Try(() => _binder.TrySet(element, member, value)));

        GC.KeepAlive(parameters);
        GC.KeepAlive(element);
    }

    /// <summary>No change is pending: every object's transaction has been committed, which regenerates the document.</summary>
    public Node ReadBack(string targetId) => _reader.Read(Find(targetId));

    /// <summary>A value that Revit refuses is skipped: the read-back reports it.</summary>
    private static void Try(Action set)
    {
        try
        {
            set();
        }
        catch (Exception)
        {
        }
    }

    private void Set(Parameter parameter, ValueNode value)
    {
        switch (parameter.StorageType)
        {
            case StorageType.Double when value.AsDouble is { } number:
                parameter.Set(number);
                break;
            case StorageType.Integer when value.AsInteger is { } number:
                parameter.Set(checked((int)number));
                break;
            case StorageType.String when value.Kind is ValueKinds.String or ValueKinds.Null:
                parameter.Set(value.AsString ?? "");
                break;
            case StorageType.ElementId when FromReference(value, typeof(ElementId)) is ElementId id:
                parameter.Set(id);
                break;
        }
    }

    /// <summary>The inverse of how a capture records an <see cref="ElementId"/> or an element. Null for any other value.</summary>
    private object? FromReference(ValueNode value, Type target)
    {
        if (target == typeof(ElementId) && value.Kind == ValueKinds.Null)
            return ElementId.InvalidElementId;
        if (value.Kind != ValueKinds.Ref || value.Ref is not { } key)
            return null;

        if (target != typeof(ElementId))
            return typeof(Element).IsAssignableFrom(target) && _document.GetElement(key) is { } found && target.IsInstanceOfType(found) ? found : null;

        if (key.StartsWith(BuiltInRefs.CategoryPrefix, StringComparison.Ordinal))
            return new ElementId((BuiltInCategory)EnumNames.Parse(typeof(BuiltInCategory), key.Substring(BuiltInRefs.CategoryPrefix.Length)));
        if (key.StartsWith(BuiltInRefs.ParameterPrefix, StringComparison.Ordinal))
            return new ElementId((BuiltInParameter)EnumNames.Parse(typeof(BuiltInParameter), key.Substring(BuiltInRefs.ParameterPrefix.Length)));
        return _document.GetElement(key)?.Id;
    }

    private Element Find(string targetId) =>
        _document.GetElement(targetId) ?? throw new InvalidOperationException($"'{targetId}' is not an element of the document.");

    private static Type? ApiType(string name) => typeof(Element).Assembly.GetType(name, throwOnError: false);
}
