using System;
using System.Collections.Generic;
using System.Linq;
using Autodesk.Revit.DB;
using sRvt.Reflection;

namespace sRvt.Capture.Project;

/// <summary>
/// Per-capture identity state: how an <see cref="Element"/>, a <see cref="Category"/> or an
/// <see cref="ElementId"/> is named in the capture, and every element and category reached along
/// the way, so the envelope can give each reached-but-not-rooted target a stub node and every
/// <c>ref</c> resolves.
/// </summary>
internal sealed class CaptureContext
{
    /// <summary>Key prefix of a category that has no <c>BuiltInCategory</c> (a user subcategory).</summary>
    public const string CategoryKeyPrefix = "Category:";

    public CaptureContext(Document document)
    {
        Document = document;
    }

    public Document Document { get; }

    /// <summary>Follows references to more elements. Null when the manifest asks for none.</summary>
    public ReferenceDrill? Drill { get; set; }

    /// <summary>The full name of the class of the element being read: <see cref="LinkReference.Enters"/> depends on it.</summary>
    public string? Source { get; set; }

    /// <summary>
    /// Records a value as the walker of the capture does, for a reader that puts it into a ready-made value. Not an
    /// element or a category, which it would walk: <see cref="EncodeId"/> writes the reference.
    /// </summary>
    public Func<object?, ValueNode> Encode { get; set; } = _ => throw new InvalidOperationException("The capture has no walker yet.");

    private ViewArguments? _views;

    /// <summary>What the views are asked about, which is the same for all views of the document.</summary>
    public ViewArguments Views => _views ??= new ViewArguments(this);

    /// <summary>
    /// The key of a map entry that belongs to an element or a category: what a reference to it is written as. For a
    /// link its UniqueId, although a reference to it is a text: a key says which one it is, and leads nowhere.
    /// </summary>
    public string KeyOf(ElementId id)
    {
        if (Document.GetElement(id) is { } element && LinkReference.IsLink(element.GetType().FullName))
            return NodeKey(element)!;
        return EncodeId(id).Ref ?? "Id:" + IdValue(id).ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// The stub of each element reached as a value, by UniqueId. The stub and not the element: a capture
    /// of everything reaches most of the document.
    /// </summary>
    public Dictionary<string, Node> ReachedElements { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// The stub of each category reached as a value, by key. The stub and not the category: that came from an
    /// element or a map that is released, and may be finalized, before the capture ends.
    /// </summary>
    public Dictionary<string, Node> ReachedCategories { get; } = new(StringComparer.Ordinal);

    /// <summary>Positive ids that resolved to neither an element nor a category.</summary>
    public int UnresolvedIds { get; set; }

    /// <summary>Negative ids that are neither a BuiltInCategory, a BuiltInParameter nor a built-in line pattern.</summary>
    public int UnnamedNegativeIds { get; set; }

    /// <summary>Specs that differ only in version (<see cref="SpecKeys"/>). A set, because units can be walked more than once.</summary>
    public SortedSet<string> SpecProblems { get; } = new(StringComparer.Ordinal);

    /// <summary>What <see cref="sRvt.Reflection.Walker.WalkerOptions.MethodLeftOut"/> reported.</summary>
    public SortedSet<string> MethodsLeftOut { get; } = new(StringComparer.Ordinal);

    /// <summary>What <see cref="sRvt.Reflection.Walker.WalkerOptions.MemberSkipped"/> reported.</summary>
    public SortedSet<string> MembersSkipped { get; } = new(StringComparer.Ordinal);

    /// <summary>What <see cref="sRvt.Reflection.Walker.WalkerOptions.MemberDenied"/> reported: the members by the entry that denies them.</summary>
    public Dictionary<string, SortedSet<string>> MembersDenied { get; } = new(StringComparer.Ordinal);

    public void Denied(string entry, string member)
    {
        if (!MembersDenied.TryGetValue(entry, out var members))
            MembersDenied[entry] = members = new SortedSet<string>(StringComparer.Ordinal);
        members.Add(member);
    }

    /// <summary>What <see cref="sRvt.Reflection.Walker.WalkerOptions.NotOpened"/> reported: the types by the member that gave them.</summary>
    public SortedDictionary<string, SortedSet<string>> NotOpened { get; } = new(StringComparer.Ordinal);

    public void Closed(string member, string type)
    {
        if (!NotOpened.TryGetValue(member, out var types))
            NotOpened[member] = types = new SortedSet<string>(StringComparer.Ordinal);
        types.Add(type);
    }

    /// <summary>Receives the member or parameter of each number recorded as 0 by <see cref="UnsetDouble"/>. Never for the capture itself.</summary>
    public Action<string>? DoubleZeroed { get; set; }

    public static long IdValue(ElementId id)
    {
#if REVIT2024_OR_GREATER
        return id.Value;
#else
        return id.IntegerValue;
#endif
    }

    /// <summary>The BuiltInCategory member name of a category id, or null when it has none.</summary>
    public static string? BuiltInCategoryName(ElementId id)
    {
        var value = IdValue(id);
        if (value >= 0)
            return null;

        return BuiltInName(typeof(BuiltInCategory), value, (long)BuiltInCategory.INVALID);
    }

    public static string? BuiltInParameterName(long value)
    {
        if (value >= 0)
            return null;

        return BuiltInName(typeof(BuiltInParameter), value, (long)BuiltInParameter.INVALID);
    }

    /// <summary>The pinned name of a built-in enum value (<see cref="EnumNames"/>), or null for INVALID or no member.</summary>
    private static string? BuiltInName(Type enumType, long value, long invalid) =>
        value == invalid ? null : EnumNames.Canonical(enumType, value);

    /// <summary>
    /// A category's node key: <c>BuiltInCategory.X</c> when it has one, else
    /// <c>Category:&lt;parent key&gt;/&lt;name&gt;</c> (plan: "keyed by BuiltInCategory or parent/name").
    /// </summary>
    public static string CategoryKey(Category category)
    {
        var builtIn = BuiltInCategoryName(Held.Call(category, c => c.Id));
        if (builtIn is not null)
            return BuiltInRefs.Category(builtIn);

        Category? parent = null;
        try
        {
            parent = category.Parent;
        }
        catch (Exception)
        {
            // A category whose parent cannot be read is keyed as top-level.
        }

        var key = CategoryKeyPrefix + (parent is null ? "" : CategoryKey(parent)) + "/" + category.Name;
        GC.KeepAlive(category);
        return key;
    }

    /// <summary>The node boundary: an element or a category reached as a value becomes a ref.</summary>
    public string? NodeKey(object value)
    {
        switch (value)
        {
            case Element element:
                var uniqueId = element.UniqueId;
                if (!ReachedElements.ContainsKey(uniqueId))
                {
                    ReachedElements.Add(uniqueId, new Node
                    {
                        Class = element.GetType().FullName,
                        Category = ProjectCapture.ElementCategory(element),
                        Name = ProjectCapture.SafeName(() => element.Name),
                        Stub = true,
                        ElementId = IdValue(element.Id)
                    });
                }

                GC.KeepAlive(element);
                return uniqueId;

            case Category category:
                var key = CategoryKey(category);
                if (!ReachedCategories.ContainsKey(key))
                {
                    ReachedCategories.Add(key, new Node
                    {
                        Class = typeof(Category).FullName,
                        Category = BuiltInCategoryName(category.Id),
                        Name = ProjectCapture.SafeName(() => category.Name),
                        Stub = true
                    });
                }

                GC.KeepAlive(category);
                return key;

            default:
                return null;
        }
    }

    /// <summary>
    /// The text for a link, or null for any other element and for one that the element being read is a part of. The
    /// link gets a stub all the same: it holds the UniqueId, and a removal finds the name of the file by it.
    /// </summary>
    public ValueNode? LinkText(Element element)
    {
        var name = element.GetType().FullName;
        if (!LinkReference.Enters(Source, name))
            return null;

        NodeKey(element);
        return TextOf(element);
    }

    /// <summary>An id of a linked document, as the text for the element it names there.</summary>
    /// <param name="link">The link instance, in this document, or its type.</param>
    /// <param name="linked">The id in the linked one. Invalid when the reference does not lead into a link.</param>
    public ValueNode EncodeLinkedId(ElementId link, ElementId linked)
    {
        if (linked == ElementId.InvalidElementId)
            return ValueNode.Null();

        // Energy analysis surfaces that come from no element have 0 for both ids (measured on 2024). That is no link.
        if (!LinkReference.IsLink(Document.GetElement(link)?.GetType().FullName))
            return Unresolved(linked);

        if ((LinkInstance(link) is { } instance ? Held.Call(instance, i => i.GetLinkDocument()) : null) is not { } document)
            return ValueNode.FromString(LinkReference.NotLoaded(IdValue(linked)));

        return document.GetElement(linked) is { } target ? TextOf(target) : Unresolved(linked);
    }

    private ValueNode Unresolved(ElementId id)
    {
        UnresolvedIds++;
        return RawId(IdValue(id));
    }

    /// <summary>The instance itself, or one of a type: they all show the same document.</summary>
    private RevitLinkInstance? LinkInstance(ElementId link)
    {
        if (Document.GetElement(link) is RevitLinkInstance instance)
            return instance;

        using var collector = new FilteredElementCollector(Document);
        return Held.Items<RevitLinkInstance>(collector.OfClass(typeof(RevitLinkInstance)))
            .FirstOrDefault(i => Held.Call(i, x => x.GetTypeId()) == link);
    }

    private static ValueNode TextOf(Element element)
    {
        var text = LinkReference.Text(IdValue(element.Id), ProjectCapture.SafeName(() => element.Name), element.GetType().FullName);
        GC.KeepAlive(element);
        return ValueNode.FromString(text);
    }

    /// <summary>
    /// An ElementId: invalid → <c>null</c>; a built-in category, parameter or line pattern → its built-in ref;
    /// an element → a ref to its UniqueId, or a text for a link (<see cref="LinkText"/>); a category → a ref to its key; anything else → an
    /// <c>ElementId</c> object carrying the raw value, counted in the warnings.
    /// </summary>
    public ValueNode EncodeId(ElementId id)
    {
        if (id == ElementId.InvalidElementId)
            return ValueNode.Null();

        var value = IdValue(id);
        if (value < 0)
        {
            var category = BuiltInCategoryName(id);
            if (category is not null)
                return ValueNode.FromRef(BuiltInRefs.Category(category));

            var parameter = BuiltInParameterName(value);
            if (parameter is not null)
                return ValueNode.FromRef(BuiltInRefs.Parameter(parameter));

            var linePattern = BuiltInLinePatternName(id);
            if (linePattern is not null)
                return ValueNode.FromRef(BuiltInRefs.LinePattern(linePattern));

            UnnamedNegativeIds++;
            return RawId(value);
        }

        // A user subcategory's id is also the id of an element whose runtime class is the base
        // Element (measured on Snowdon Towers: "Hidden Faces", "Stick Symbols"). The category is
        // the meaningful target, so a category wins over a plain Element.
        var element = Document.GetElement(id);
        if (element is not null && LinkText(element) is { } link)
            return link;
        if (element is not null && element.GetType() != typeof(Element))
            return ValueNode.FromRef(NodeKey(element)!);

        var reachedCategory = Category.GetCategory(Document, id);
        if (reachedCategory is not null)
            return ValueNode.FromRef(NodeKey(reachedCategory)!);

        if (element is not null)
            return ValueNode.FromRef(NodeKey(element)!);

        return Unresolved(id);
    }

    private readonly Dictionary<long, string?> _linePatternNames = new();

    /// <summary>
    /// A built-in line pattern's member for <see cref="BuiltInRefs.LinePattern"/>, or null when the
    /// negative id is not one. The solid pattern is named by the API itself
    /// (<see cref="LinePatternElement.GetSolidPatternId"/>; <c>GetLinePattern</c> returns null for
    /// it, measured on 2024): <c>Solid</c>. Every other id that
    /// <see cref="LinePatternElement.GetLinePattern(Document, ElementId)"/> resolves is named by its
    /// id alone, <c>Id</c> followed by the negated value (-3000012 → <c>Id3000012</c>): the
    /// pattern's <see cref="LinePattern.Name"/> is the UI's, so it differs by UI language and is not
    /// an identity.
    /// </summary>
    private string? BuiltInLinePatternName(ElementId id)
    {
        var value = IdValue(id);
        if (_linePatternNames.TryGetValue(value, out var cached))
            return cached;

        string? name = null;
        try
        {
            if (value == IdValue(LinePatternElement.GetSolidPatternId()))
                name = "Solid";
            else if (LinePatternElement.GetLinePattern(Document, id) is not null)
                name = "Id" + (-value).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        catch (Exception)
        {
            // Not a line pattern id.
        }

        _linePatternNames[value] = name;
        return name;
    }

    private static ValueNode RawId(long value) =>
        ValueNode.FromObject("Autodesk.Revit.DB.ElementId", new Dictionary<string, ValueNode>(StringComparer.Ordinal)
        {
            ["Value"] = ValueNode.FromInteger(value)
        });

}
