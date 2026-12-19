// sRvt: not part of upstream LookupEngine. Argument binding of docs/RECONSTRUCTION-PLAN.md, part 2.
using System.Collections;
using System.Globalization;
using System.Reflection;
using sRvt.Serialization;

namespace sRvt.Reflection.Binding;

/// <summary>
/// Recreates an object from its recorded type name and members, by finding a public factory or
/// constructor whose arguments the members supply. It knows no type.
/// </summary>
/// <remarks>
/// <para>
/// <b>Candidates</b> are the public static methods of the type and its bases that return the type,
/// a base of it or a type derived from it, and the type's public constructors. One with no
/// parameters is followed by setting every settable property that was recorded. An object that does not
/// read back as recorded gets what it can through its <c>Set</c> methods before it is rejected.
/// </para>
/// <para>
/// <b>Arguments.</b> A parameter takes, in this order: the member a catalog alias names; the member
/// with its name, ignoring case and a <c>Get</c> or <c>Is</c> prefix; the only member not yet used
/// whose recorded type fits; an object of the parameter's type built from the same members (a
/// coordinate frame out of an origin and three directions); its default value.
/// </para>
/// <para>
/// <b>Order.</b> The pinned factory, then those that use the most members, then those that fall
/// back on the fewest defaults, then those with the most parameters, then by name. It depends on the
/// record alone, never on what was created before: two factories can both pass within the tolerance.
/// </para>
/// <para>
/// <b>Proof.</b> The created object is read back and must have the recorded type and every recorded
/// member, with numbers within <see cref="BinderOptions.Tolerance"/>. A candidate that throws or
/// does not match is rejected, and the next one is tried. If none is left, the catalog's conversion
/// is tried.
/// </para>
/// <para>
/// <b>What that does not prove.</b> Reading back shows only what the object's members show. So an
/// argument chosen by its type alone, and a member the object has but the record lacks, are reported
/// in <see cref="BindingResult.Unproven"/>. A candidate without either is preferred.
/// </para>
/// <para>Not thread-safe.</para>
/// </remarks>
public sealed class ObjectBinder
{
    private readonly BinderOptions _options;
    private readonly Dictionary<Type, List<Candidate>> _candidates = new();
    private readonly SortedDictionary<string, BindingTally> _tallies = new(StringComparer.Ordinal);

    public ObjectBinder(BinderOptions options)
    {
        _options = options;
    }

    /// <summary>Results so far, by recorded type name. Objects nested in others are not counted.</summary>
    public IReadOnlyDictionary<string, BindingTally> Tallies => _tallies;

    /// <summary>Recreate <paramref name="recorded"/>, a node of kind <c>object</c>. Does not throw.</summary>
    public BindingResult Create(ValueNode recorded) => Count(recorded, CreateAny(recorded));

    /// <summary>True when the catalog has a conversion for this type.</summary>
    public bool HasConversion(string? typeName) =>
        typeName is not null && _options.Catalog.Conversions.ContainsKey(typeName);

    /// <summary>
    /// Recreate the catalog's conversion of <paramref name="recorded"/> rather than the object
    /// itself: for a consumer that does not accept the type, though it can be created.
    /// </summary>
    public BindingResult CreateConverted(ValueNode recorded) => Count(recorded, Converted(recorded));

    /// <summary>A recorded value as the type a parameter or property asks for. Throws when it cannot become one.</summary>
    internal object? ToValue(ValueNode recorded, Type target) => ToClr(recorded, target, new Doubts());

    private BindingResult Count(ValueNode recorded, BindingResult result)
    {
        var name = recorded.TypeName ?? "(no type)";
        if (!_tallies.TryGetValue(name, out var tally))
            _tallies[name] = tally = new BindingTally();

        if (result.Value is not null)
        {
            tally.Created.TryGetValue(result.Factory!, out var count);
            tally.Created[result.Factory!] = count + 1;
            if (result.Unproven is not null)
            {
                tally.Unproven++;
                tally.FirstUnproven ??= result.Unproven;
            }
        }
        else
        {
            tally.Failed++;
            tally.FirstProblem ??= result.Problem;
        }

        return result;
    }

    private BindingResult CreateAny(ValueNode recorded)
    {
        var direct = CreateDirect(recorded);
        if (direct.Value is not null || !HasConversion(recorded.TypeName))
            return direct;

        var converted = Converted(recorded);
        return converted.Value is not null ? converted : Failure(direct.Problem + " " + converted.Problem);
    }

    private BindingResult Converted(ValueNode recorded)
    {
        if (!HasConversion(recorded.TypeName))
            return Failure($"{recorded.TypeName ?? "(no type)"} has no conversion.");

        ValueNode? converted;
        try
        {
            converted = _options.Catalog.Conversions[recorded.TypeName!](recorded);
        }
        catch (Exception exception)
        {
            return Failure($"Converting {recorded.TypeName} failed: {Describe(exception)}.");
        }

        if (converted is null)
            return Failure($"This {recorded.TypeName} has no conversion.");

        var result = CreateDirect(converted, partial: true);
        return result.Value is null
            ? Failure($"Converted to {converted.TypeName}: {result.Problem}")
            : new BindingResult(result.Value, $"converted, {result.Factory}", null, converted, result.Unproven, result.Incomplete);
    }

    /// <param name="recorded">What to create.</param>
    /// <param name="partial">The record holds only what a factory needs, so members it lacks mean nothing.</param>
    private BindingResult CreateDirect(ValueNode recorded, bool partial = false)
    {
        if (recorded.Kind != ValueKinds.Object || recorded.TypeName is null || recorded.Members is null)
            return Failure("The record is not an object with a type and members.");

        var type = _options.ResolveType(recorded.TypeName);
        if (type is null)
            return Failure($"{recorded.TypeName} is not a known type.");

        var problems = new List<string>();
        var candidates = Candidates(type);
        _options.Catalog.Pinned.TryGetValue(recorded.TypeName, out var pinned);
        var ordered = candidates
            .Select(c => (Candidate: c, Plan: Plan(c, recorded, type)))
            .OrderBy(c => c.Candidate.ShortText == pinned ? 0 : 1)
            .ThenByDescending(c => c.Plan.Used)
            .ThenBy(c => c.Plan.Defaults)
            .ThenByDescending(c => c.Candidate.Parameters.Length)
            .ThenBy(c => c.Candidate.Text, StringComparer.Ordinal);

        BindingResult? unproven = null;
        foreach (var (candidate, plan) in ordered)
        {
            var doubts = new Doubts();
            if (TryCandidate(candidate, plan, recorded, type, partial, problems, doubts) is not { } value)
                continue;

            if (doubts.Notes.Count == 0)
                return new BindingResult(value, candidate.Text, null, recorded);
            unproven ??= new BindingResult(value, candidate.Text, null, recorded, string.Join("; ", doubts.Notes.Distinct()), doubts.Incomplete);
        }

        return unproven ?? Failure(candidates.Count == 0
            ? $"{recorded.TypeName} has no public factory or constructor."
            : $"No factory recreates this {recorded.TypeName}. {string.Join("; ", problems)}.");
    }

    private object? TryCandidate(
        Candidate candidate, ArgumentPlan plan, ValueNode recorded, Type type, bool partial, List<string> problems, Doubts doubts)
    {
        if (plan.Missing is not null)
        {
            problems.Add($"{candidate.Text}: {plan.Missing}");
            return null;
        }

        try
        {
            var value = Invoke(candidate, plan, doubts);
            if (value is null)
            {
                problems.Add($"{candidate.Text}: returned null");
                return null;
            }

            var actual = _options.Read(value);
            var mismatch = Mismatch(recorded, actual, "");
            if (mismatch is not null && Adjust(value, recorded, type))
                mismatch = Mismatch(recorded, actual = _options.Read(value), "");
            if (mismatch is not null && UseSetMethods(value, recorded, actual, doubts))
                mismatch = Mismatch(recorded, actual = _options.Read(value), "");
            if (mismatch is null)
            {
                var unrecorded = partial ? [] : Unrecorded(recorded, actual, "").ToList();
                if (unrecorded.Count > 0)
                {
                    doubts.Notes.Add($"{recorded.TypeName} has members the record lacks: {string.Join(", ", unrecorded)}");
                    doubts.Incomplete = true;
                }

                return value;
            }

            problems.Add($"{candidate.Text}: {mismatch}");
        }
        catch (Exception exception)
        {
            problems.Add($"{candidate.Text}: {Describe(exception)}");
        }

        return null;
    }

    private bool Adjust(object value, ValueNode recorded, Type type)
    {
        for (var level = type; level is not null; level = level.BaseType)
        {
            if (level.FullName is null || !_options.Catalog.Adjustments.TryGetValue(level.FullName, out var adjustment))
                continue;

            var nodes = adjustment.Arguments.Select(path => Find(recorded.Members!, path)).ToList();
            var method = level.GetMethods(BindingFlags.Public | BindingFlags.Instance)
                .FirstOrDefault(m => m.Name == adjustment.Method && m.GetParameters().Length == nodes.Count);
            if (method is null || nodes.Contains(null) || !level.IsInstanceOfType(value))
                return false;

            var parameters = method.GetParameters();
            Call(method, value, nodes.Select((node, i) => ToClr(node!, parameters[i].ParameterType, new Doubts())).ToArray());
            return true;
        }

        return false;
    }

    /// <summary>Sets each recorded <c>GetX</c> that reads back otherwise through the one method <c>SetX</c> with one parameter.</summary>
    /// <returns>False when there was nothing to set.</returns>
    private bool UseSetMethods(object value, ValueNode recorded, ValueNode actual, Doubts doubts)
    {
        var any = false;
        foreach (var member in recorded.Members!.Where(m => IsValue(m.Value)).OrderBy(m => m.Key, StringComparer.Ordinal))
        {
            if (!member.Key.StartsWith("Get", StringComparison.Ordinal)
                || actual.Members is not null && actual.Members.TryGetValue(member.Key, out var now) && Mismatch(member.Value, now, "") is null
                || SetMethods(value.GetType(), member.Key, parameters: 1) is not { Count: 1 } setters)
                continue;

            Call(setters[0], value, [ToClr(member.Value, setters[0].GetParameters()[0].ParameterType, doubts)]);
            any = true;
        }

        return any;
    }

    /// <summary>The public methods <c>SetX</c> for a member <c>GetX</c>, with this many parameters.</summary>
    internal static List<MethodInfo> SetMethods(Type type, string member, int parameters) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name == "Set" + member.Substring("Get".Length) && !m.ContainsGenericParameters && m.GetParameters().Length == parameters)
            .ToList();

    /// <summary>False for null and for what was not recorded.</summary>
    internal static bool IsValue(ValueNode value) =>
        value.Kind is not (ValueKinds.Null or ValueKinds.Denied or ValueKinds.Error or ValueKinds.Truncated);

    /// <summary>What becomes <see cref="BindingResult.Unproven"/>, gathered from an object and those in it.</summary>
    private sealed class Doubts
    {
        public List<string> Notes { get; } = [];

        public bool Incomplete { get; set; }
    }

    // ---------------------------------------------------------------- candidates

    private sealed class Candidate
    {
        public Candidate(MethodBase method, PropertyInfo[] setters)
        {
            Method = method;
            Parameters = method.GetParameters();
            Setters = setters;
            ShortText = $"{method.Name}({string.Join(",", Parameters.Select(p => p.Name))})";
            Text = (method.IsConstructor ? "new " + method.DeclaringType!.Name : method.DeclaringType!.Name + "." + method.Name) +
                   $"({string.Join(", ", Parameters.Select(p => p.ParameterType.Name + " " + p.Name))})";
        }

        public MethodBase Method { get; }

        public ParameterInfo[] Parameters { get; }

        /// <summary>The properties set after a call without parameters. Empty for any other.</summary>
        public PropertyInfo[] Setters { get; }

        public string ShortText { get; }

        public string Text { get; }
    }

    private List<Candidate> Candidates(Type type)
    {
        if (_candidates.TryGetValue(type, out var known))
            return known;

        var methods = new List<MethodBase>();
        for (var level = type; level is not null && level != typeof(object); level = level.BaseType)
        {
            methods.AddRange(level.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly)
                .Where(m => !m.IsSpecialName && !m.ContainsGenericParameters && m.ReturnType != typeof(object) &&
                            (type.IsAssignableFrom(m.ReturnType) || m.ReturnType.IsAssignableFrom(type))));
        }

        if (!type.IsAbstract)
            methods.AddRange(type.GetConstructors());

        return _candidates[type] = methods
            .Where(m => !Array.Exists(m.GetParameters(), p => p.ParameterType.IsByRef || p.ParameterType.IsPointer))
            .Select(m => new Candidate(m, m.GetParameters().Length == 0 ? Settable(type) : []))
            .ToList();
    }

    private static PropertyInfo[] Settable(Type type) =>
        type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .Where(p => p.GetSetMethod() is not null && p.GetIndexParameters().Length == 0)
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ToArray();

    // ---------------------------------------------------------------- arguments

    /// <summary>Where one argument comes from: a recorded value, an object built from several, or the default.</summary>
    private sealed record Source(ValueNode? Node, Candidate? Composite, ArgumentPlan? CompositePlan, object? Default);

    private sealed class ArgumentPlan(int count)
    {
        /// <summary>One per parameter, or one per setter; a null entry of the latter is left unset.</summary>
        public Source?[] Sources { get; } = new Source?[count];

        /// <summary>How many members it uses.</summary>
        public int Used { get; set; }

        /// <summary>How many parameters take their default value.</summary>
        public int Defaults { get; set; }

        /// <summary>The parameters supplied by a member only because its type fits, described.</summary>
        public List<string> Guesses { get; } = [];

        /// <summary>The first parameter nothing supplies, described.</summary>
        public string? Missing { get; set; }
    }

    private ArgumentPlan Plan(Candidate candidate, ValueNode recorded, Type scope, bool nested = false)
    {
        var members = recorded.Members!;
        if (candidate.Parameters.Length == 0)
        {
            var setters = new ArgumentPlan(candidate.Setters.Length);
            for (var i = 0; i < candidate.Setters.Length; i++)
            {
                if (Named(candidate.Setters[i].Name, members, scope) is not { } node || !MayBecome(node, candidate.Setters[i].PropertyType))
                    continue;

                setters.Sources[i] = new Source(node, null, null, null);
                setters.Used++;
            }

            return setters;
        }

        var parameters = candidate.Parameters;
        var plan = new ArgumentPlan(parameters.Length);
        var used = new HashSet<ValueNode>();
        for (var i = 0; i < parameters.Length; i++)
            Take(i, Named(parameters[i].Name ?? "", members, scope));

        for (var i = 0; i < parameters.Length; i++)
        {
            if (plan.Sources[i] is not null)
                continue;

            Take(i, Typed(parameters[i].ParameterType, members, used));
            if (plan.Sources[i] is not null)
                plan.Guesses.Add($"'{parameters[i].Name}' of {candidate.Text} was chosen by its type alone");
        }

        plan.Used = used.Count;
        for (var i = 0; i < parameters.Length; i++)
        {
            if (plan.Sources[i] is not null)
                continue;

            if (!nested && Composite(parameters[i].ParameterType, recorded, scope) is { } composite)
            {
                plan.Sources[i] = composite;
                plan.Used += composite.CompositePlan!.Used;
            }
            else if (parameters[i].HasDefaultValue)
            {
                plan.Sources[i] = new Source(null, null, null, parameters[i].DefaultValue);
                plan.Defaults++;
            }
            else
            {
                plan.Missing ??= $"no recorded member supplies '{parameters[i].Name}'";
            }
        }

        return plan;

        void Take(int index, ValueNode? node)
        {
            if (node is null || !MayBecome(node, parameters[index].ParameterType))
                return;

            plan.Sources[index] = new Source(node, null, null, null);
            used.Add(node);
        }
    }

    private ValueNode? Named(string name, Dictionary<string, ValueNode> members, Type scope)
    {
        for (var level = scope; level is not null; level = level.BaseType)
        {
            if (level.FullName is not null && _options.Catalog.Aliases.TryGetValue(level.FullName, out var aliases) &&
                aliases.TryGetValue(name, out var path) && Find(members, path) is { } aliased)
                return aliased;
        }

        // The ordinal-first of several, so that the choice does not depend on the dictionary's order.
        string? best = null;
        foreach (var member in members.Keys)
        {
            if (string.Equals(BareName(member), BareName(name), StringComparison.OrdinalIgnoreCase) &&
                (best is null || string.CompareOrdinal(member, best) < 0))
                best = member;
        }

        return best is null ? null : members[best];
    }

    internal static string BareName(string name)
    {
        var length = name.StartsWith("Get", StringComparison.Ordinal) ? 3 : name.StartsWith("Is", StringComparison.Ordinal) ? 2 : 0;
        return length > 0 && name.Length > length && char.IsUpper(name[length]) ? name.Substring(length) : name;
    }

    /// <summary>False for a list where no collection is wanted. Its name fits, but something built from its items may be meant.</summary>
    private static bool MayBecome(ValueNode node, Type target) =>
        node.Kind != ValueKinds.List || typeof(IEnumerable).IsAssignableFrom(target);

    private ValueNode? Typed(Type parameter, Dictionary<string, ValueNode> members, HashSet<ValueNode> used)
    {
        if (parameter == typeof(object))
            return null;

        var fitting = members.Values
            .Where(node => !used.Contains(node) && node.Kind == ValueKinds.Object && node.TypeName is not null &&
                           _options.ResolveType(node.TypeName) is { } type && parameter.IsAssignableFrom(type))
            .Take(2)
            .ToList();
        return fitting.Count == 1 ? fitting[0] : null;
    }

    private Source? Composite(Type parameter, ValueNode recorded, Type scope)
    {
        if (!parameter.IsClass || parameter.IsAbstract || parameter == typeof(string) || parameter == typeof(object) ||
            typeof(IEnumerable).IsAssignableFrom(parameter) || parameter.IsAssignableFrom(scope))
            return null;

        var best = Candidates(parameter)
            .Where(c => c.Method.IsConstructor)
            .Select(c => (Candidate: c, Plan: Plan(c, recorded, scope, nested: true)))
            .Where(c => c.Plan.Missing is null && c.Plan.Used > 0)
            .OrderByDescending(c => c.Plan.Used)
            .ThenByDescending(c => c.Candidate.Parameters.Length)
            .ThenBy(c => c.Candidate.Text, StringComparer.Ordinal)
            .FirstOrDefault();
        return best.Candidate is null ? null : new Source(null, best.Candidate, best.Plan, null);
    }

    /// <summary>The value a path of <see cref="BindingCatalog.Aliases"/> leads to; null when it was not recorded or is null.</summary>
    private static ValueNode? Find(Dictionary<string, ValueNode> members, string paths)
    {
        foreach (var path in paths.Split('|'))
        {
            if (path.StartsWith("=", StringComparison.Ordinal))
                return ValueNode.FromDouble(double.Parse(path.Substring(1), NumberStyles.Float, CultureInfo.InvariantCulture));

            var steps = path.Split('/');
            members.TryGetValue(steps[0], out var node);
            for (var i = 1; i < steps.Length && node is not null; i++)
                node = Step(node, steps[i]);

            if (node is not null && node.Kind != ValueKinds.Null)
                return node;
        }

        return null;
    }

    private static ValueNode? Step(ValueNode node, string step)
    {
        if ((node.Entries ?? node.Members) is { } named)
            return named.TryGetValue(step, out var value) ? value : null;

        if (node.Items is null || !int.TryParse(step, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var index))
            return null;

        if (index < 0)
            index += node.Items.Count;
        return index >= 0 && index < node.Items.Count ? node.Items[index] : null;
    }

    // ---------------------------------------------------------------- values

    private object? Invoke(Candidate candidate, ArgumentPlan plan, Doubts doubts)
    {
        doubts.Notes.AddRange(plan.Guesses);
        var arguments = new object?[candidate.Parameters.Length];
        for (var i = 0; i < arguments.Length; i++)
            arguments[i] = Value(plan.Sources[i]!, candidate.Parameters[i].ParameterType, doubts);

        var created = Call(candidate.Method, null, arguments);
        for (var i = 0; i < candidate.Setters.Length; i++)
        {
            if (plan.Sources[i] is { } source)
                Call(candidate.Setters[i].GetSetMethod()!, created, [Value(source, candidate.Setters[i].PropertyType, doubts)]);
        }

        return created;
    }

    /// <summary>Holds the target and the arguments, which reflection does not promise to do: see <see cref="Held"/>.</summary>
    private static object? Call(MethodBase method, object? target, object?[] arguments)
    {
        var result = method is ConstructorInfo constructor ? constructor.Invoke(arguments) : method.Invoke(target, arguments);
        GC.KeepAlive(arguments);
        GC.KeepAlive(target);
        return result;
    }

    private object? Value(Source source, Type target, Doubts doubts)
    {
        if (source.Composite is not null)
            return Invoke(source.Composite, source.CompositePlan!, doubts);
        return source.Node is null ? source.Default : ToClr(source.Node, target, doubts);
    }

    /// <summary>The inverse of the walker's encoding, into the type a parameter asks for.</summary>
    private object? ToClr(ValueNode node, Type target, Doubts doubts)
    {
        target = Nullable.GetUnderlyingType(target) ?? target;
        if (_options.Convert?.Invoke(node, target) is { } converted)
            return converted;

        switch (node.Kind)
        {
            case ValueKinds.Null when !target.IsValueType:
                return null;

            case ValueKinds.Double when Number(node) is { } number && (target.IsPrimitive || target == typeof(decimal)):
                return Convert.ChangeType(number, target, CultureInfo.InvariantCulture);

            case ValueKinds.Int when node.AsInteger is { } integer && (target.IsPrimitive || target == typeof(decimal)):
                return Convert.ChangeType(integer, target, CultureInfo.InvariantCulture);

            case ValueKinds.Bool when node.AsBool is { } flag && target == typeof(bool):
                return flag;

            case ValueKinds.String when node.AsString is not null && target == typeof(string):
                return node.AsString;

            case ValueKinds.Enum when node.AsString is not null && target.IsEnum:
                return Enum.Parse(target, node.AsString);

            case ValueKinds.TypeId when node.AsString is not null && target.GetConstructor([typeof(string)]) is { } fromText:
                return fromText.Invoke([node.AsString]);

            case ValueKinds.List when node.Items is not null:
                return ToCollection(node, target, doubts);

            case ValueKinds.Object:
                var result = CreateAny(node);
                if (result.Value is null)
                    throw new BindingException(result.Problem!);
                if (result.Unproven is not null)
                    doubts.Notes.Add(result.Unproven);
                doubts.Incomplete |= result.Incomplete;
                return target.IsInstanceOfType(result.Value) ? result.Value : throw Unusable(node, target);

            default:
                throw Unusable(node, target);
        }
    }

    private object ToCollection(ValueNode node, Type target, Doubts doubts)
    {
        var items = node.Items!;
        if (target.IsArray && target.GetArrayRank() == 1)
        {
            var itemType = target.GetElementType()!;
            var array = Array.CreateInstance(itemType, items.Count);
            for (var i = 0; i < array.Length; i++)
                array.SetValue(ToClr(items[i], itemType, doubts), i);
            return array;
        }

        if (target.IsGenericType && target.GetGenericArguments() is { Length: 1 } arguments)
        {
            var listType = typeof(List<>).MakeGenericType(arguments[0]);
            if (target.IsAssignableFrom(listType))
            {
                var list = (IList)Activator.CreateInstance(listType)!;
                foreach (var item in items)
                    list.Add(ToClr(item, arguments[0], doubts));
                return list;
            }
        }

        // A collection class of its own, filled through its one-argument Add or Append.
        var add = target.GetMethods(BindingFlags.Public | BindingFlags.Instance)
            .Where(m => m.Name is "Add" or "Append" && m.GetParameters().Length == 1)
            .OrderBy(m => m.Name, StringComparer.Ordinal)
            .FirstOrDefault();
        if (add is null || target.GetConstructor(Type.EmptyTypes) is not { } create)
            throw Unusable(node, target);

        var collection = create.Invoke([]);
        foreach (var item in items)
            Call(add, collection, [ToClr(item, add.GetParameters()[0].ParameterType, doubts)]);
        return collection;
    }

    private static BindingException Unusable(ValueNode node, Type target) =>
        new($"a recorded {node.TypeName ?? node.Kind ?? "value without a kind"} cannot become a {target.Name}");

    private static double? Number(ValueNode node) =>
        node.AsDouble ?? (double.TryParse(node.AsString, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : null);

    /// <summary>A problem can become a warning in a capture, so its numbers read the same on every runtime.</summary>
    private static string Text(double? number) => number is { } value ? CanonicalJson.NumberText(value) : "no number";

    // ---------------------------------------------------------------- proof

    /// <summary>The first recorded value the read-back one does not match, described; null when all do.</summary>
    private string? Mismatch(ValueNode expected, ValueNode actual, string path)
    {
        if (expected.Kind != actual.Kind)
            return $"{At(path)} reads back as {actual.Kind} instead of {expected.Kind}";

        switch (expected.Kind)
        {
            case ValueKinds.Double:
                var x = Number(expected);
                var y = Number(actual);
                return Nullable.Equals(x, y) || (x is { } a && y is { } b && Close(a, b))
                    ? null
                    : $"{At(path)} reads back as {Text(y)} instead of {Text(x)}";

            case ValueKinds.Object when expected.TypeName != actual.TypeName:
                return $"{At(path)} reads back as a {actual.TypeName}";

            case ValueKinds.Object:
            case ValueKinds.Map:
                var actualMembers = actual.Members ?? actual.Entries ?? [];
                var pairs = expected.Entries is null ? null : TypeIds.Pair(expected.Entries.Keys, actualMembers.Keys);
                foreach (var member in (expected.Members ?? expected.Entries ?? []).OrderBy(m => m.Key, StringComparer.Ordinal))
                {
                    if (_options.Catalog.NotCompared.Contains(member.Key))
                        continue;

                    var here = path.Length == 0 ? member.Key : path + "/" + member.Key;
                    if (!actualMembers.TryGetValue(pairs is not null && pairs.TryGetValue(member.Key, out var other) ? other : member.Key, out var value))
                        return $"{here} is missing when read back";
                    if (Mismatch(member.Value, value, here) is { } inner)
                        return inner;
                }

                return null;

            case ValueKinds.List:
                var expectedItems = expected.Items ?? [];
                var actualItems = actual.Items ?? [];
                if (expectedItems.Count != actualItems.Count)
                    return $"{At(path)} reads back with {actualItems.Count} items instead of {expectedItems.Count}";
                for (var i = 0; i < expectedItems.Count; i++)
                {
                    if (Mismatch(expectedItems[i], actualItems[i], path + "/" + i.ToString(CultureInfo.InvariantCulture)) is { } inner)
                        return inner;
                }

                return null;

            default:
                return expected.AsInteger == actual.AsInteger && expected.AsBool == actual.AsBool &&
                       (expected.AsString == actual.AsString || (expected.Kind == ValueKinds.TypeId && TypeIds.Same(expected.AsString, actual.AsString))) &&
                       expected.Ref == actual.Ref
                    ? null
                    : $"{At(path)} reads back differently";
        }
    }

    /// <summary>An infinite number is close to nothing: its difference from any other is no measure.</summary>
    private bool Close(double a, double b) =>
        !double.IsInfinity(a) && !double.IsInfinity(b) &&
        Math.Abs(a - b) <= Math.Max(_options.Tolerance, BinderOptions.RoundOff * Math.Abs(a));

    /// <summary>Where the read-back object has a member that the record does not. They match otherwise.</summary>
    private IEnumerable<string> Unrecorded(ValueNode expected, ValueNode actual, string path)
    {
        if ((actual.Members ?? actual.Entries) is { } members)
        {
            var recorded = expected.Members ?? expected.Entries ?? [];
            if (actual.Entries is not null)
            {
                var pairs = TypeIds.Pair(members.Keys, recorded.Keys);
                recorded = pairs.ToDictionary(p => p.Key, p => recorded[p.Value], StringComparer.Ordinal);
            }

            return members
                .Where(m => !_options.Catalog.NotCompared.Contains(m.Key))
                .OrderBy(m => m.Key, StringComparer.Ordinal)
                .SelectMany(m => recorded.TryGetValue(m.Key, out var value) ? Unrecorded(value, m.Value, path + m.Key + "/") : [path + m.Key]);
        }

        return (actual.Items ?? []).SelectMany((item, i) =>
            Unrecorded(expected.Items![i], item, path + i.ToString(CultureInfo.InvariantCulture) + "/"));
    }

    private static string At(string path) => path.Length == 0 ? "the object" : path;

    private static BindingResult Failure(string problem) => new(null, null, problem);

    private string Describe(Exception exception) =>
        ExceptionText.Unwrap(exception) is BindingException own ? own.Message.TrimEnd('.', ' ') : ExceptionText.Describe(exception, _options.ExceptionMessages);

    /// <summary>Its message is this class's own text, so it is always given.</summary>
    private sealed class BindingException(string message) : Exception(message);
}
