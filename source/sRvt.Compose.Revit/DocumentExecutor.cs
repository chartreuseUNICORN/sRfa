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
/// <b>Run in Revit 2024</b> for levels, level types, text note types, line styles and line patterns, on
/// 2026-12-25. Parameter filters have not run yet. It compiles for 2022 to 2026, and the parts without Revit have tests. The
/// dev command <c>ComposeCheckCommand</c> is the proof to run.
/// </para>
/// <para>
/// <b>Routes.</b> No class has a route of its own here. <see cref="ElementBinder"/> finds the factory,
/// or the method that makes one from its parent or by duplicating, and the setters; what the API offers
/// no setter for is tried through the element's parameters. So any element class is attempted, but only
/// <see cref="ComposeSupport"/> says what is claimed. Categories are no elements, so they are found by
/// their key and have no parameters.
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
        _binder = new ElementBinder(typeof(Document), _values)
        {
            Makers = _ => new object[] { _document.Settings.Categories },
            Existing = (_, type) => FirstOfExactly(_document, type)
        };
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
        if (type is null || !(typeof(Element).IsAssignableFrom(type) || typeof(Category).IsAssignableFrom(type)))
            throw new NotSupportedException($"{step.Node.Class ?? "An object without a class"} is not a class of elements or categories in this Revit version.");

        var made = _binder.Create(type, _document, step.Node.Members, out var duplicated);
        if (made is Category category)
        {
            // Its graphics styles may not be there before.
            _document.Regenerate();
            return new CreatedObject(_reader.KeyOf(category)!, TargetKeys.Companions(step.Source, _reader.Read(category)));
        }

        var element = (Element)made;
        if (step.Node.Name is { } name && element.Name != name)
            element.Name = name;

        var id = element.UniqueId;
        GC.KeepAlive(element);
        return new CreatedObject(id, Duplicated: duplicated);
    }

    /// <summary>The one with the lowest id, so never one that this run made while the document had another.</summary>
    internal static Element? FirstOfExactly(Document document, Type type)
    {
        using var collector = new FilteredElementCollector(document);
        return collector.OfClass(type).Where(e => e.GetType() == type)
            .Aggregate((Element?)null, (first, e) => first is null || e.Id.Compare(first.Id) < 0 ? e : first);
    }

    public void Configure(ComposeStep step, string targetId)
    {
        var target = Find(targetId);
        IReadOnlyList<Parameter>? parameters = null;

        // Regenerate is not in a Try: after it fails, RevitAPI.xml allows nothing but undoing the transaction.
        PendingValues.Apply(step.Node, step.Source.Name,
            read: () =>
            {
                if (target is Category category) return _reader.Read(category);

                var node = _reader.Read((Element)target, out var read);
                parameters ??= read;
                return node;
            },
            regenerate: _document.Regenerate,
            setParameter: (index, value) =>
            {
                if (!parameters![index].IsReadOnly)
                    Try(() => Set(parameters[index], value));
            },
            setMember: (member, value) => Try(() => _binder.TrySet(target, member, value)));

        GC.KeepAlive(parameters);
        GC.KeepAlive(target);
    }

    /// <summary>No change is pending: every object's transaction has been committed, which regenerates the document.</summary>
    public Node ReadBack(string targetId) =>
        Find(targetId) is var target && target is Category category ? _reader.Read(category) : _reader.Read((Element)target);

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

    /// <summary>The inverse of how a capture records an <see cref="ElementId"/>, an element or a category. Null for any other value.</summary>
    private object? FromReference(ValueNode value, Type target)
    {
        if (target == typeof(ElementId) && value.Kind == ValueKinds.Null)
            return ElementId.InvalidElementId;
        if (value.Kind != ValueKinds.Ref || value.Ref is not { } key)
            return null;

        if (target != typeof(ElementId))
        {
            return (typeof(Element).IsAssignableFrom(target) || typeof(Category).IsAssignableFrom(target))
                   && _reader.Find(key) is { } found && target.IsInstanceOfType(found) ? found : null;
        }

        if (key.StartsWith(BuiltInRefs.CategoryPrefix, StringComparison.Ordinal))
            return new ElementId((BuiltInCategory)Enum.Parse(typeof(BuiltInCategory), key.Substring(BuiltInRefs.CategoryPrefix.Length)));
        if (key.StartsWith(BuiltInRefs.ParameterPrefix, StringComparison.Ordinal))
            return new ElementId((BuiltInParameter)Enum.Parse(typeof(BuiltInParameter), key.Substring(BuiltInRefs.ParameterPrefix.Length)));
        if (BuiltInLinePattern(key) is { } pattern)
            return pattern;

        return _reader.Find(key) switch
        {
            Element element => element.Id,
            Category category => category.Id,
            _ => null
        };
    }

    /// <summary>The id of a built-in line pattern, from its key; null for any other key.</summary>
    internal static ElementId? BuiltInLinePattern(string key)
    {
        if (key == TargetKeys.SolidPattern) return LinePatternElement.GetSolidPatternId();
        if (TargetKeys.LinePatternId(key) is not { } id) return null;
#if REVIT2024_OR_GREATER
        return new ElementId((long)id);
#else
        return new ElementId(id);
#endif
    }

    private object Find(string targetId) =>
        _reader.Find(targetId) ?? throw new InvalidOperationException($"'{targetId}' is not an element or a category of the document.");

    private static Type? ApiType(string name) => typeof(Element).Assembly.GetType(name, throwOnError: false);
}
