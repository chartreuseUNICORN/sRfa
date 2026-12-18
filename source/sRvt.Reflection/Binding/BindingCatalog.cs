// sRvt: not part of upstream LookupEngine. Argument binding of docs/RECONSTRUCTION-PLAN.md, part 2.
namespace sRvt.Reflection.Binding;

/// <summary>
/// What reflection cannot infer about recreating a type, as data. Entries are keyed by full type
/// name; <see cref="Aliases"/> and <see cref="Adjustments"/> also apply to derived types.
/// </summary>
/// <remarks>
/// A wrong entry cannot produce a wrong object: <see cref="ObjectBinder"/> reads back whatever it
/// creates, and rejects it unless it matches the recorded members.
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

    /// <summary>Largest difference between two numbers that match: absolute up to 1, relative above.</summary>
    public double Tolerance { get; set; } = 1e-7;
}

/// <summary>What <see cref="ObjectBinder"/> made of one recorded object.</summary>
public sealed class BindingResult
{
    internal BindingResult(object? value, string? factory, string? problem, ValueNode? record = null)
    {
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

    /// <summary>Why nothing was created: each candidate and what was wrong with it. Null on success.</summary>
    public string? Problem { get; }
}

/// <summary>How the objects of one recorded type fared in one <see cref="ObjectBinder"/>.</summary>
public sealed class BindingTally
{
    /// <summary>Factory to the number of objects it recreated.</summary>
    public SortedDictionary<string, int> Created { get; } = new(StringComparer.Ordinal);

    public int Failed { get; internal set; }

    /// <summary>The first failure's <see cref="BindingResult.Problem"/>.</summary>
    public string? FirstProblem { get; internal set; }
}
