// sRvt: not part of upstream LookupEngine. The recursive walker of docs/PROJECT-CAPTURE-PLAN.md,
// step 1, built on the vendored descriptor mechanism.
using System.Diagnostics.CodeAnalysis;
using sRvt.Reflection.Abstractions.Decomposition;

namespace sRvt.Reflection.Walker;

/// <summary>
/// Configuration of an <see cref="ObjectWalker"/>: the policy layers of
/// docs/PROJECT-CAPTURE-PLAN.md ("Member policy") minus the first, which is fixed (see
/// <see cref="ObjectWalker"/>), plus the adapter's two seams.
/// </summary>
public sealed class WalkerOptions
{
    /// <summary>
    /// Budget: composites (objects, lists, maps) nested deeper than this are not expanded and are
    /// recorded as <c>truncated</c> / <c>max-depth</c>. The root is at depth 0, so 1 expands the
    /// root's members and truncates any composite among them. Zero or more; validated by
    /// <see cref="ObjectWalker"/>.
    /// </summary>
    public int MaxDepth { get; set; } = 8;

    /// <summary>
    /// Budget: no enumeration reads more than this many items plus one, so an endless enumerable
    /// cannot hang the walk. An ordered list over budget keeps this many items and ends with one
    /// <c>truncated</c> / <c>max-collection-size</c> item with no <c>count</c> (the real size is
    /// unknown, by design). An unordered list or a map over budget has no deterministic subset, so
    /// it is replaced by one <c>truncated</c> node. Zero or more; validated by
    /// <see cref="ObjectWalker"/>.
    /// </summary>
    public int MaxCollectionSize { get; set; } = 1000;

    /// <summary>
    /// Layer 2: maps an object and one type of its hierarchy to the descriptor whose
    /// <c>Configure</c> applies to members declared at that level — the same signature as
    /// <see cref="DecomposeOptions.TypeResolver"/>, so RevitLookup-style resolvers plug in
    /// unchanged. <c>null</c> means no descriptors. Context is supplied by closing over it.
    /// </summary>
    public Func<object?, Type?, Descriptor>? TypeResolver { get; set; }

    /// <summary>
    /// Layer 3: member names whose values change without a model edit. An entry matches a bare
    /// member name (<c>GetHashCode</c>) or one qualified by the declaring type's name or full name
    /// (<c>Document.PathName</c>, <c>Autodesk.Revit.DB.Document.PathName</c>). Matching members are
    /// never invoked and are recorded as <c>denied</c> / <c>determinism</c>. Ordinal.
    /// </summary>
    /// <remarks>
    /// The defaults are the two CLR members every type can override: a hash code is not stable
    /// across processes, and <c>ToString</c> is display text, formatted with the current culture
    /// more often than not. The Revit entries are added by the adapter, from evidence (plan step 3).
    /// </remarks>
    public ISet<string> DeterminismDenyList { get; set; } =
        new HashSet<string>(StringComparer.Ordinal) { "GetHashCode", "ToString" };

    /// <summary>
    /// Null: every parameterless method with a read prefix is read. Otherwise such a method is read only
    /// when it is stored state, which means that its object can be given it back (<c>GetX</c> beside a
    /// public <c>SetX</c>, whatever its parameters), or when it is listed here, in the form of
    /// <see cref="DeterminismDenyList"/>. Properties, and methods a descriptor resolves, are not affected.
    /// </summary>
    public ISet<string>? KeptMethods { get; set; }

    /// <summary>
    /// For a member that throws for some objects, the check that the API offers: the name of a property or a
    /// parameterless method of the same object that is true when the member applies. A <c>!</c> before the name
    /// turns it round, and <c>|</c> between names means that one of them is enough: <c>IsBound|IsCyclic</c>,
    /// <c>!UseDefault</c>. Where the check says no, the member is absent and is not reported, because the object has
    /// nothing to give. One that throws, or that the object does not have, is an <c>error</c> in the place of the member.
    /// The keys are in the form of <see cref="DeterminismDenyList"/>, for a property, a method or what a descriptor
    /// resolves. Read once, by the constructor of <see cref="ObjectWalker"/>.
    /// </summary>
    public IReadOnlyDictionary<string, string>? AppliesWhen { get; set; }

    /// <summary>
    /// Receives each method that <see cref="KeptMethods"/> leaves out, as <c>Namespace.Type.Member</c>,
    /// once for every object it was left out of.
    /// </summary>
    public Action<string>? MethodLeftOut { get; set; }

    /// <summary>
    /// Receives each member that was not read because it needs an argument, as <c>Namespace.Type.Member</c> of
    /// the most derived class that declares it: an indexed property, or a method with a read prefix. Not one
    /// that the object has an entry for, from another overload, a base class or a descriptor, nor one that
    /// <see cref="MethodLeftOut"/> or <see cref="MemberDenied"/> was told about for that object. A walker
    /// tells each member once for a runtime type, at the first object that lacks it.
    /// </summary>
    public Action<string>? MemberSkipped { get; set; }

    /// <summary>
    /// Members that are never invoked, in the form of <see cref="DeterminismDenyList"/>. They leave no
    /// marker on the object, so whoever sets this has to say elsewhere that they are missing: each is
    /// reported to <see cref="MemberDenied"/>. Before every descriptor. Null denies nothing.
    /// </summary>
    public ISet<string>? DeniedMembers { get; set; }

    /// <summary>
    /// Receives the entry of <see cref="DeniedMembers"/> that matched and the member, as
    /// <c>Namespace.Type.Member</c> of the level that the entry names, once for every object.
    /// </summary>
    public Action<string, string>? MemberDenied { get; set; }

    /// <summary>
    /// The namespace of the API that the model is read through. Set, an object of a type outside it is never
    /// walked: it is recorded as <c>denied</c> / <c>unsupported</c> and reported to <see cref="NotOpened"/>.
    /// That includes <c>Uri</c>, tuples, <c>DictionaryEntry</c> and a class outside the namespace that derives
    /// from one inside it. Not affected: scalars, <c>Type</c>, anything enumerable (but each of its items is),
    /// <c>KeyValuePair</c>, what a node key or a converter handles, and the root. Null walks everything.
    /// </summary>
    public string? ModelNamespace { get; set; }

    /// <summary>
    /// Receives the member, as <c>Namespace.Type.Member</c>, that gave an object outside
    /// <see cref="ModelNamespace"/>, itself or in a collection, and the type of that object.
    /// </summary>
    public Action<string, string>? NotOpened { get; set; }

    /// <summary>
    /// Receives the member, as <c>Namespace.Type.Member</c>, for each number under it that was recorded as 0 by the
    /// rule of <see cref="UnsetDouble"/>, or the type of the root when no member gave the number.
    /// </summary>
    public Action<string>? DoubleZeroed { get; set; }

    /// <summary>
    /// Receives each member that was read, the level that declares it, and how long the call itself took,
    /// in <see cref="System.Diagnostics.Stopwatch"/> ticks. What the walk does with the value is not in it.
    /// </summary>
    public Action<Type, string, long>? MemberRead { get; set; }

    /// <summary>Stops the walk before the next member, with an <see cref="System.OperationCanceledException"/>.</summary>
    public System.Threading.CancellationToken Cancellation { get; set; }

    /// <summary>
    /// Marks a member's collection value as unordered: (declaring type of the member, member name).
    /// Unordered lists are sorted by the canonical JSON text of each item. Sets (<c>ISet&lt;T&gt;</c>)
    /// are unordered without being marked.
    /// </summary>
    public Func<Type, string, bool>? IsUnorderedMember { get; set; }

    /// <summary>Marks a collection type as unordered wherever it is reached.</summary>
    public Func<Type, bool>? IsUnorderedCollection { get; set; }

    /// <summary>
    /// The node boundary: returns a key when a reached object is a top-level node of its own
    /// (in the adapter, an <c>Element</c> and its <c>UniqueId</c>). The walker then emits a
    /// <c>ref</c> to that key instead of inlining the object. Not consulted for the walk's root,
    /// which is the node being captured.
    /// </summary>
    public Func<object, string?>? NodeKey { get; set; }

    /// <summary>
    /// Value converters, consulted in order after the node boundary and before any generic
    /// handling (scalars included). The first that converts wins.
    /// </summary>
    public IList<IValueConverter> Converters { get; set; } = new List<IValueConverter>();
}

/// <summary>
/// The adapter's seam for values the walker cannot encode generically: an <c>ElementId</c> becomes
/// a <c>ref</c> or a built-in name, a <c>ForgeTypeId</c> a <c>typeId</c>, an <c>XYZ</c> an object
/// of three doubles, a solid <c>geometry</c>.
/// </summary>
public interface IValueConverter
{
    /// <summary>
    /// Encode <paramref name="value"/>, or return <c>false</c> to leave it to the next converter
    /// and then to the walker. An exception is recorded as an <c>error</c> node for that value.
    /// </summary>
    bool TryConvert(object value, [NotNullWhen(true)] out ValueNode? node);
}
