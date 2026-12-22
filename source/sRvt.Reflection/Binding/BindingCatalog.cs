// sRvt: not part of upstream LookupEngine. Argument binding of docs/RECONSTRUCTION-PLAN.md, part 2.
namespace sRvt.Reflection.Binding;

/// <summary>
/// What reflection cannot infer about recreating a type, as data. Entries are keyed by full type
/// name; <see cref="Aliases"/> and <see cref="Adjustments"/> also apply to derived types.
/// </summary>
/// <remarks>
/// <see cref="ObjectBinder"/> reads back whatever it creates, and rejects it unless it matches the
/// recorded members. So a wrong entry is caught where the object's members show it, within
/// <see cref="BinderOptions.Tolerance"/>. It is not caught in state that no member shows, in the
/// members named in <see cref="NotCompared"/>, or in what a conversion returns: the object is
/// compared with the converted record, not with the original one.
/// </remarks>
public sealed class BindingCatalog
{
    /// <summary>
    /// Type name, then parameter (or settable property) name, then the recorded member that supplies
    /// it. A path reaches into a member with <c>/</c>: a map key, an object's member or a list
    /// index, negative from the end (<c>GetEndPoint/0</c>, <c>Tangents/-1</c>). Alternatives are
    /// separated by <c>|</c>; the first that was recorded and is not null is used. <c>=1.5</c> is the
    /// number itself, for a value that is implied rather than recorded.
    /// </summary>
    public IDictionary<string, IReadOnlyDictionary<string, string>> Aliases { get; } =
        new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);

    /// <summary>Type name to the factory to try first, written <c>Name(parameter,parameter)</c>.</summary>
    public IDictionary<string, string> Pinned { get; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>Names of members that are recorded but not compared when an object is read back.</summary>
    public ISet<string> NotCompared { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>
    /// Type name to a method called on a created object that does not match yet, after which it is
    /// compared again. For state that no factory takes.
    /// </summary>
    public IDictionary<string, BindingAdjustment> Adjustments { get; } =
        new Dictionary<string, BindingAdjustment>(StringComparer.Ordinal);

    /// <summary>
    /// Type name to a conversion of the recorded object into an equivalent one of another type, for
    /// when no factory recreates it. Returns null when this object has no equivalent.
    /// </summary>
    public IDictionary<string, Func<ValueNode, ValueNode?>> Conversions { get; } =
        new Dictionary<string, Func<ValueNode, ValueNode?>>(StringComparer.Ordinal);
}

/// <summary>An instance method and the member paths that supply its arguments, as in <see cref="BindingCatalog.Aliases"/>.</summary>
public sealed class BindingAdjustment
{
    public BindingAdjustment(string method, params string[] arguments)
    {
        Method = method;
        Arguments = arguments;
    }

    public string Method { get; }

    public IReadOnlyList<string> Arguments { get; }
}

/// <summary>Configuration of an <see cref="ObjectBinder"/>.</summary>
public sealed class BinderOptions
{
    /// <param name="read">Reads an object the way the recorded ones were read, so the two can be compared.</param>
    /// <param name="resolveType">Finds a type by the full name a record carries, or returns null.</param>
    public BinderOptions(Func<object, ValueNode> read, Func<string, Type?> resolveType)
    {
        Read = read;
        ResolveType = resolveType;
    }

    public Func<object, ValueNode> Read { get; }

    public Func<string, Type?> ResolveType { get; }

    public BindingCatalog Catalog { get; set; } = new();

    /// <summary>
    /// Turns a recorded value into the type asked for when only the caller can, such as a reference to
    /// an element of an open document. Asked first; null leaves the value to the binder.
    /// </summary>
    public Func<ValueNode, Type, object?>? Convert { get; set; }

    /// <summary>
    /// Largest difference between two numbers that match, whatever their size: a coordinate far from
    /// the origin is held to the same distance as one near it.
    /// </summary>
    public double Tolerance { get; set; } = 1e-7;

    /// <summary>
    /// Whether problem texts give the message of an exception, or only its type. See
    /// <see cref="ExceptionText.Describe"/>.
    /// </summary>
    public bool ExceptionMessages { get; set; } = true;

    /// <summary>What calculating with doubles may lose, relative. Exceeds the default tolerance above 1e5 only.</summary>
    internal const double RoundOff = 1e-12;

    /// <summary>
    /// Set only when <see cref="Read"/> gives every public bool property of an object as its getter returns
    /// it, or leaves it out. A created object whose such property has another value than the record gives it
    /// cannot match, so when the catalog has an adjustment for its type it is adjusted without being read
    /// back first. The result and every problem text stay the same; one read-back less, such as of an unbound
    /// curve, whose ends throw.
    /// </summary>
    public bool QuickReject { get; set; }
}

/// <summary>
/// What an <see cref="ObjectBinder"/> did to recreate objects, for a profile. Never part of a capture.
/// Objects nested in others are created along the way and counted in all but the first four.
/// </summary>
public sealed class BinderCounts
{
    /// <summary>Objects asked for, not nested in others.</summary>
    public long Creates { get; internal set; }

    /// <summary>Of those: recreated with nothing left unproven.</summary>
    public long Proven { get; internal set; }

    /// <summary>Recreated with something <see cref="BindingResult.Unproven"/>.</summary>
    public long Unproven { get; internal set; }

    public long Failed { get; internal set; }

    /// <summary>Objects created to be the argument of a factory: a point of a line, for one.</summary>
    public long Nested { get; internal set; }

    /// <summary>Factories and constructors called.</summary>
    public long Tried { get; internal set; }

    /// <summary>Candidates passed over without a call, because the record lacks an argument.</summary>
    public long NotTried { get; internal set; }

    /// <summary>Calls whose object did not match the record.</summary>
    public long Rejected { get; internal set; }

    /// <summary>Calls that threw, the factory or the adjustment.</summary>
    public long Threw { get; internal set; }

    /// <summary>Objects read back to compare them with the record.</summary>
    public long ReadBacks { get; internal set; }

    /// <summary>Read-backs left out by <see cref="BinderOptions.QuickReject"/>.</summary>
    public long ReadsSkipped { get; internal set; }

    /// <summary>Objects changed by the catalog's adjustment.</summary>
    public long Adjusted { get; internal set; }
}

/// <summary>What <see cref="ObjectBinder"/> made of one recorded object.</summary>
public sealed class BindingResult
{
    internal BindingResult(object? value, string? factory, string? problem, ValueNode? record = null, string? unproven = null, bool incomplete = false)
    {
        Unproven = unproven;
        Incomplete = incomplete;
        Record = record;
        Value = value;
        Factory = factory;
        Problem = problem;
    }

    /// <summary>The created object, or null.</summary>
    public object? Value { get; }

    /// <summary>The factory or constructor that created it, for a report.</summary>
    public string? Factory { get; }

    /// <summary>The record the value was read back against: the one given, or its conversion. Null without a value.</summary>
    public ValueNode? Record { get; }

    /// <summary>
    /// What reading the value back could not confirm: an argument chosen by its type alone, or a member
    /// the value has and the record lacks, so that a default may stand for what was lost. Null when
    /// there is nothing, and without a value.
    /// </summary>
    public string? Unproven { get; }

    /// <summary>The second of those: the record is known to lack a member.</summary>
    public bool Incomplete { get; }

    /// <summary>Why nothing was created: each candidate and what was wrong with it. Null on success.</summary>
    public string? Problem { get; }
}

/// <summary>How the objects of one recorded type fared in one <see cref="ObjectBinder"/>.</summary>
public sealed class BindingTally
{
    /// <summary>Factory to the number of objects it recreated.</summary>
    public SortedDictionary<string, int> Created { get; } = new(StringComparer.Ordinal);

    /// <summary>How many of those have a <see cref="BindingResult.Unproven"/>.</summary>
    public int Unproven { get; internal set; }

    /// <summary>The first of them.</summary>
    public string? FirstUnproven { get; internal set; }

    public int Failed { get; internal set; }

    /// <summary>The first failure's <see cref="BindingResult.Problem"/>.</summary>
    public string? FirstProblem { get; internal set; }
}
