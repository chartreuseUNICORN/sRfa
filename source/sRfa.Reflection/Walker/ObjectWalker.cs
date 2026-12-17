// sRfa: not part of upstream LookupEngine. The recursive walker of docs/PROJECT-CAPTURE-PLAN.md,
// step 1.
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using sRfa.Reflection.Abstractions.Configuration;
using sRfa.Reflection.Abstractions.Decomposition;
using sRfa.Reflection.Abstractions.Enums;
using sRfa.Serialization;

namespace sRfa.Reflection.Walker;

/// <summary>
/// Walks any object graph into a deterministic <see cref="ValueNode"/> tree: the Revit-free half
/// of the project capture (docs/PROJECT-CAPTURE-PLAN.md, "Engine design").
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it enumerates members itself instead of calling <see cref="LookupComposer"/>.</b>
/// <c>LookupComposer</c> evaluates every readable property before any caller policy can see it,
/// and its method filter runs after descriptor lookup. The plan needs the global denies and the
/// determinism deny-list to decide <i>before</i> a member is invoked. The walker therefore owns
/// enumeration and evaluation, and reuses the vendored descriptor mechanism unchanged:
/// <see cref="WalkerOptions.TypeResolver"/>, <see cref="IDescriptorConfigurator"/>,
/// <see cref="MemberResolverBuilder"/>, <see cref="ExtensionBuilder"/> and <see cref="Variants"/>.
/// </para>
/// <para>
/// <b>Members.</b> Public instance properties and methods of the <i>runtime</i> type, per
/// hierarchy level (most derived first; <c>object</c>, <c>ValueType</c> and <c>Enum</c> are not
/// walked), each level in ordinal name order with overloads fewest-parameters first. A name that
/// already has an entry is not read again, so an override or a <c>new</c> member is invoked once
/// and the most derived one wins, and of two overloads the first to produce an entry wins. Policy, first decision wins:
/// </para>
/// <list type="number">
/// <item><b>Global denies</b> — omitted, never invoked: <c>void</c> returns; names starting
/// <c>Set</c>, <c>Delete</c>, <c>Create</c>, <c>New</c>, <c>Add</c>, <c>Remove</c>, <c>Edit</c>,
/// <c>Dispose</c>, <c>Reload</c>, <c>Save</c> where the prefix ends the name or is followed by a
/// character that is not lower case (so <c>SetFoo</c> and <c>Dispose</c> are denied,
/// <c>Settings</c> and <c>Address</c> are not); any parameter of a type named <c>Transaction</c>.
/// Static, generic, by-ref-returning and write-only members are omitted too.</item>
/// <item><b>Descriptor</b> registrations for the member's level: <c>Disable</c> →
/// <c>denied</c>/<c>disabled</c>; <c>Defer</c> → <c>denied</c>/<c>deferred</c> (the walker never
/// evaluates later); <c>Resolve</c>/<c>Evaluate</c> → evaluated, and a handler returning a
/// <see cref="IVariantsCollection"/> becomes a <c>map</c> keyed by each variant's description.
/// A member with parameters is omitted unless a descriptor resolves it.</item>
/// <item><b>Determinism deny-list</b> → <c>denied</c>/<c>determinism</c>.</item>
/// <item><b>Budget</b> — depth and collection size, always recorded as <c>truncated</c>.</item>
/// </list>
/// <para>
/// <b>Values.</b> <c>null</c> → <c>null</c>; then the node boundary (not for the root); then the
/// converters; then scalars; then a reference-identity cycle guard on the current path (an object
/// already being walked higher up yields <c>denied</c>/<c>cycle</c> — a repeat on a sibling
/// branch is inlined again, which is still deterministic); then the depth budget; then
/// dictionaries, collections and objects. A throwing getter yields <c>error</c> with the
/// exception's type name only, and the walk continues.
/// </para>
/// <para>
/// <b>Determinism.</b> Members are keyed by name and written in ordinal order by
/// <see cref="CanonicalJson"/>. Ordered collections keep enumeration order; unordered ones
/// (<see cref="WalkerOptions.IsUnorderedMember"/>, <see cref="WalkerOptions.IsUnorderedCollection"/>,
/// any <c>ISet&lt;T&gt;</c>) are sorted ordinally by each item's canonical JSON. Numbers and dates
/// are formatted with the invariant culture.
/// </para>
/// <para>Not thread-safe per call; a walker instance holds no state between calls.</para>
/// </remarks>
public sealed class ObjectWalker
{
    private static readonly string[] DeniedPrefixes =
        ["Set", "Delete", "Create", "New", "Add", "Remove", "Edit", "Dispose", "Reload", "Save"];

    private const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private readonly WalkerOptions _options;

    public ObjectWalker(WalkerOptions? options = null)
    {
        _options = options ?? new WalkerOptions();
    }

    /// <summary>Walk <paramref name="root"/> and everything reachable from it within budget.</summary>
    public ValueNode Walk(object? root)
    {
        return new Run(_options).Encode(root, depth: 0, isRoot: true, unordered: false);
    }

    /// <summary>
    /// True when the name is denied by the global prefix rule. Exposed for the adapter's
    /// diagnostics; the walker applies it itself.
    /// </summary>
    public static bool HasDeniedPrefix(string name)
    {
        foreach (var prefix in DeniedPrefixes)
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            if (name.Length == prefix.Length || !char.IsLower(name[prefix.Length]))
                return true;
        }

        return false;
    }

    /// <summary>One walk: the path used by the cycle guard lives here.</summary>
    private sealed class Run(WalkerOptions options)
    {
        private readonly HashSet<object> _path = new(ReferenceComparer.Instance);

        public ValueNode Encode(object? value, int depth, bool isRoot, bool unordered)
        {
            if (value is null)
                return ValueNode.Null();

            try
            {
                if (!isRoot && options.NodeKey?.Invoke(value) is { } key)
                    return ValueNode.FromRef(key);

                foreach (var converter in options.Converters)
                {
                    if (converter.TryConvert(value, out var converted))
                        return converted;
                }
            }
            catch (Exception exception)
            {
                return Error(exception);
            }

            if (TryEncodeScalar(value, out var scalar))
                return scalar;

            var type = value.GetType();
            if (value is Delegate || value is Pointer || value is IntPtr || value is UIntPtr)
                return ValueNode.Denied(ValueReasons.Unsupported);

            if (value is Type typeValue)
                return ValueNode.FromString(TypeNames.Format(typeValue));

            var tracked = !type.IsValueType;
            if (tracked && _path.Contains(value))
                return ValueNode.Denied(ValueReasons.Cycle);

            if (depth >= options.MaxDepth)
                return ValueNode.Truncated(ValueReasons.MaxDepth);

            if (tracked)
                _path.Add(value);

            try
            {
                return value switch
                {
                    IDictionary dictionary => EncodeDictionary(dictionary, depth),
                    IEnumerable enumerable => EncodeList(enumerable, depth, unordered || IsUnorderedType(type)),
                    _ => EncodeObject(value, type, depth)
                };
            }
            finally
            {
                if (tracked)
                    _path.Remove(value);
            }
        }

        private bool IsUnorderedType(Type type)
        {
            if (options.IsUnorderedCollection?.Invoke(type) == true)
                return true;

            foreach (var implemented in type.GetInterfaces())
            {
                if (implemented.IsGenericType && implemented.GetGenericTypeDefinition() == typeof(ISet<>))
                    return true;
            }

            return false;
        }

        private ValueNode EncodeList(IEnumerable enumerable, int depth, bool unordered)
        {
            var items = new List<ValueNode>();
            var total = 0;

            try
            {
                var enumerator = enumerable.GetEnumerator();
                try
                {
                    while (enumerator.MoveNext())
                    {
                        total++;

                        // An unordered collection is encoded in full and sorted before it is cut,
                        // so which items survive the budget does not depend on hash order.
                        if (unordered || total <= options.MaxCollectionSize)
                            items.Add(Encode(enumerator.Current, depth + 1, isRoot: false, unordered: false));
                    }
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }
            catch (Exception exception)
            {
                return Error(exception);
            }

            if (unordered)
                items = SortByCanonicalText(items);

            if (total > options.MaxCollectionSize)
            {
                items = items.GetRange(0, options.MaxCollectionSize);
                items.Add(ValueNode.Truncated(ValueReasons.MaxCollectionSize, total));
            }

            return ValueNode.FromList(items, ordered: !unordered);
        }

        private ValueNode EncodeDictionary(IDictionary dictionary, int depth)
        {
            var keys = new List<(string? Text, object Key, object? Value)>();
            try
            {
                var enumerator = dictionary.GetEnumerator();
                try
                {
                    while (enumerator.MoveNext())
                    {
                        var entry = enumerator.Entry;
                        keys.Add((KeyText(entry.Key), entry.Key, entry.Value));
                    }
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }
            catch (Exception exception)
            {
                return Error(exception);
            }

            if (keys.Count > options.MaxCollectionSize)
                return ValueNode.Truncated(ValueReasons.MaxCollectionSize, keys.Count);

            // Keys with a scalar text form make a map. Any other key type cannot be named
            // deterministically, so the dictionary becomes an unordered list of key/value pairs.
            if (keys.TrueForAll(k => k.Text is not null))
            {
                var entries = new Dictionary<string, ValueNode>(StringComparer.Ordinal);
                foreach (var (text, _, entryValue) in keys.OrderBy(k => k.Text, StringComparer.Ordinal))
                    AddUnique(entries, text!, Encode(entryValue, depth + 1, isRoot: false, unordered: false));

                return ValueNode.FromMap(entries);
            }

            var pairs = new List<ValueNode>(keys.Count);
            foreach (var (_, entryKey, entryValue) in keys)
            {
                var members = new Dictionary<string, ValueNode>(StringComparer.Ordinal)
                {
                    ["Key"] = Encode(entryKey, depth + 2, isRoot: false, unordered: false),
                    ["Value"] = Encode(entryValue, depth + 2, isRoot: false, unordered: false)
                };
                pairs.Add(ValueNode.FromObject("KeyValuePair", members));
            }

            return ValueNode.FromList(SortByCanonicalText(pairs), ordered: false);
        }

        private ValueNode EncodeObject(object value, Type runtimeType, int depth)
        {
            var members = new Dictionary<string, ValueNode>(StringComparer.Ordinal);

            for (var level = runtimeType; level is not null && !IsUnwalkedBase(level); level = level.BaseType)
            {
                var registrations = new Registrations();
                if (options.TypeResolver?.Invoke(value, level) is IDescriptorConfigurator configurator &&
                    DeclaresOwnConfigure(configurator))
                {
                    configurator.Configure(registrations);
                }

                foreach (var property in level.GetProperties(MemberFlags).OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => Signature(p.GetIndexParameters()), StringComparer.Ordinal))
                {
                    if (members.ContainsKey(property.Name) || property.GetMethod is not { } getter)
                        continue;

                    ReadMember(value, level, property.Name, getter.GetParameters(), property.PropertyType,
                        () => property.GetValue(value), registrations, members, depth);
                }

                foreach (var method in level.GetMethods(MemberFlags).OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => Signature(m.GetParameters()), StringComparer.Ordinal))
                {
                    if (method.IsSpecialName || method.ContainsGenericParameters || members.ContainsKey(method.Name))
                        continue;

                    ReadMember(value, level, method.Name, method.GetParameters(), method.ReturnType,
                        () => method.Invoke(value, null), registrations, members, depth);
                }

                foreach (var extension in registrations.Extensions)
                {
                    if ((extension.Attributes & MemberAttributes.Static) != 0 || members.ContainsKey(extension.Name))
                        continue;

                    members[extension.Name] = extension.Policy switch
                    {
                        MemberEvaluationPolicy.Disabled or MemberEvaluationPolicy.Unsupported => ValueNode.Denied(ValueReasons.Disabled),
                        MemberEvaluationPolicy.Deferred => ValueNode.Denied(ValueReasons.Deferred),
                        _ => Evaluate(extension.Handler!, level, extension.Name, depth)
                    };
                }
            }

            return ValueNode.FromObject(TypeNames.Format(runtimeType), members);
        }

        private void ReadMember(object owner, Type level, string name, ParameterInfo[] parameters, Type returnType,
            Func<object?> reflect, Registrations registrations, Dictionary<string, ValueNode> members, int depth)
        {
            // Layer 1: global denies. Omitted, never invoked.
            if (returnType == typeof(void) || returnType.IsByRef || returnType.IsPointer || HasDeniedPrefix(name) ||
                Array.Exists(parameters, p => IsTransaction(p.ParameterType)))
            {
                return;
            }

            // Layer 2: descriptors. Any registration decides.
            if (registrations.TryLookup(name, parameters, out var registration))
            {
                switch (registration.Policy)
                {
                    case MemberEvaluationPolicy.Disabled:
                        members[name] = ValueNode.Denied(ValueReasons.Disabled);
                        return;
                    case MemberEvaluationPolicy.Deferred:
                        members[name] = ValueNode.Denied(ValueReasons.Deferred);
                        return;
                }

                if (registration.Handler is null && parameters.Length > 0)
                    return;

                members[name] = Evaluate(registration.Handler ?? reflect, level, name, depth);
                return;
            }

            // A parametric member is only read through a descriptor.
            if (parameters.Length > 0)
                return;

            // Layer 3: determinism.
            if (IsDeterminismDenied(level, name))
            {
                members[name] = ValueNode.Denied(ValueReasons.Determinism);
                return;
            }

            members[name] = Evaluate(reflect, level, name, depth);
        }

        private ValueNode Evaluate(Func<object?> evaluate, Type level, string memberName, int depth)
        {
            object? result;
            try
            {
                result = evaluate();
            }
            catch (Exception exception)
            {
                return Error(exception);
            }

            var unordered = options.IsUnorderedMember?.Invoke(level, memberName) == true;

            if (result is IVariantsCollection and IEnumerable variants)
                return EncodeVariants(variants, depth + 1);

            if (result is IVariant variant)
                result = variant.Value;

            return Encode(result, depth + 1, isRoot: false, unordered);
        }

        /// <summary>A descriptor's keyed variants: a map from each variant's description.</summary>
        private ValueNode EncodeVariants(IEnumerable variants, int depth)
        {
            if (depth >= options.MaxDepth)
                return ValueNode.Truncated(ValueReasons.MaxDepth);

            var items = variants.Cast<IVariant>().ToList();
            if (items.Count > options.MaxCollectionSize)
                return ValueNode.Truncated(ValueReasons.MaxCollectionSize, items.Count);

            var entries = new Dictionary<string, ValueNode>(StringComparer.Ordinal);
            for (var i = 0; i < items.Count; i++)
            {
                var key = items[i].Description ?? i.ToString(CultureInfo.InvariantCulture);
                AddUnique(entries, key, Encode(items[i].Value, depth + 1, isRoot: false, unordered: false));
            }

            return ValueNode.FromMap(entries);
        }

        private bool IsDeterminismDenied(Type level, string name)
        {
            var list = options.DeterminismDenyList;
            return list.Contains(name) ||
                   list.Contains(level.Name + "." + name) ||
                   (level.FullName is { } fullName && list.Contains(fullName + "." + name));
        }
    }

    private static ValueNode Error(Exception exception)
    {
        if (exception is TargetInvocationException { InnerException: { } inner })
            exception = inner;

        var type = exception.GetType();
        return ValueNode.Error(type.FullName ?? type.Name);
    }

    /// <summary>
    /// Sort key for overloads, so that which overload claims a member name does not depend on
    /// reflection's enumeration order: fewest parameters first, then parameter type names.
    /// </summary>
    private static string Signature(ParameterInfo[] parameters) =>
        parameters.Length.ToString("D3", CultureInfo.InvariantCulture) + "(" +
        string.Join(",", parameters.Select(p => TypeNames.Format(p.ParameterType))) + ")";

    private static bool IsUnwalkedBase(Type type) =>
        type == typeof(object) || type == typeof(ValueType) || type == typeof(Enum);

    private static bool IsTransaction(Type type)
    {
        while (type.HasElementType)
            type = type.GetElementType()!;

        return type.Name == "Transaction";
    }

    /// <summary>
    /// The same rule as <c>LookupComposer.DeclaresOwnImplementation</c>: a descriptor that inherits
    /// <c>Configure</c> from a base descriptor does not re-apply the base's configuration at its
    /// own level.
    /// </summary>
    private static bool DeclaresOwnConfigure(IDescriptorConfigurator configurator)
    {
        var type = configurator.GetType();
        var map = type.GetInterfaceMap(typeof(IDescriptorConfigurator));
        return map.TargetMethods[0].DeclaringType == type;
    }

    private static List<ValueNode> SortByCanonicalText(List<ValueNode> items)
    {
        return items
            .Select(item => (Text: CanonicalJson.Serialize(item), Item: item))
            .OrderBy(pair => pair.Text, StringComparer.Ordinal)
            .Select(pair => pair.Item)
            .ToList();
    }

    /// <summary>Adds under <paramref name="key"/>, or <c>key#2</c>, <c>key#3</c> … if it is taken.</summary>
    private static void AddUnique(Dictionary<string, ValueNode> entries, string key, ValueNode node)
    {
        var candidate = key;
        for (var n = 2; entries.ContainsKey(candidate); n++)
            candidate = key + "#" + n.ToString(CultureInfo.InvariantCulture);

        entries[candidate] = node;
    }

    private static bool TryEncodeScalar(object value, out ValueNode node)
    {
        node = value switch
        {
            bool b => ValueNode.FromBool(b),
            string s => ValueNode.FromString(s),
            char c => ValueNode.FromString(c.ToString()),
            Enum e => ValueNode.FromEnum(e.ToString()),
            sbyte n => ValueNode.FromInteger(n),
            byte n => ValueNode.FromInteger(n),
            short n => ValueNode.FromInteger(n),
            ushort n => ValueNode.FromInteger(n),
            int n => ValueNode.FromInteger(n),
            uint n => ValueNode.FromInteger(n),
            long n => ValueNode.FromInteger(n),
            ulong n when n <= long.MaxValue => ValueNode.FromInteger((long)n),
            ulong n => ValueNode.FromString(n.ToString(CultureInfo.InvariantCulture)),
            float f => ValueNode.FromDouble(f),
            double d => ValueNode.FromDouble(d),
            decimal m => ValueNode.FromDouble((double)m),
            Guid g => ValueNode.FromString(g.ToString("D")),
            DateTime t => ValueNode.FromString(t.ToString("O", CultureInfo.InvariantCulture)),
            DateTimeOffset t => ValueNode.FromString(t.ToString("O", CultureInfo.InvariantCulture)),
            TimeSpan t => ValueNode.FromString(t.ToString("c", CultureInfo.InvariantCulture)),
            _ => null!
        };

        return node is not null;
    }

    /// <summary>Invariant text of a scalar dictionary key, or null when the key is not scalar.</summary>
    private static string? KeyText(object key) => key switch
    {
        string s => s,
        bool b => b ? "true" : "false",
        Enum e => e.ToString(),
        char c => c.ToString(),
        Guid g => g.ToString("D"),
        float f => ((double)f).ToString("G17", CultureInfo.InvariantCulture),
        double d => d.ToString("G17", CultureInfo.InvariantCulture),
        IFormattable f when key.GetType().IsPrimitive || key is decimal => f.ToString(null, CultureInfo.InvariantCulture),
        _ => null
    };

    /// <summary>
    /// The descriptor registrations of one hierarchy level: an <see cref="IMemberConfigurator"/>
    /// that records what <c>Configure</c> asks for, mirroring <c>LookupComposer.Configuration</c>.
    /// </summary>
    private sealed class Registrations : IMemberConfigurator
    {
        private readonly Dictionary<string, List<Registration>> _members = new(StringComparer.Ordinal);

        public List<Extension> Extensions { get; } = [];

        public MemberResolverBuilder Member(string name)
        {
            return new MemberResolverBuilder(name, (memberName, predicate, handler, policy) =>
            {
                if (!_members.TryGetValue(memberName, out var list))
                    _members[memberName] = list = [];

                list.Add(new Registration(predicate, handler, policy));
            });
        }

        public ExtensionBuilder Extension(string name)
        {
            return new ExtensionBuilder(name,
                (extensionName, attributes, handler, policy) => Extensions.Add(new Extension(extensionName, attributes, handler, policy)),
                (extensionName, attributes, policy) => Extensions.Add(new Extension(extensionName, attributes, null, policy)));
        }

        public bool TryLookup(string name, ParameterInfo[] parameters, out Registration registration)
        {
            registration = default;
            if (!_members.TryGetValue(name, out var list))
                return false;

            foreach (var candidate in list)
            {
                if (candidate.Predicate is null || candidate.Predicate(parameters))
                {
                    registration = candidate;
                    return true;
                }
            }

            return false;
        }
    }

    private readonly record struct Registration(
        Func<ParameterInfo[], bool>? Predicate,
        Func<object?>? Handler,
        MemberEvaluationPolicy? Policy);

    private readonly record struct Extension(
        string Name,
        MemberAttributes Attributes,
        Func<object?>? Handler,
        MemberEvaluationPolicy? Policy);

    private sealed class ReferenceComparer : IEqualityComparer<object>
    {
        public static readonly ReferenceComparer Instance = new();

        public new bool Equals(object? x, object? y) => ReferenceEquals(x, y);

        public int GetHashCode(object obj) => RuntimeHelpers.GetHashCode(obj);
    }
}

/// <summary>Deterministic, runtime-independent type names: namespace, nesting and generic arguments, no assembly versions.</summary>
internal static class TypeNames
{
    public static string Format(Type type)
    {
        if (type.IsArray)
            return Format(type.GetElementType()!) + "[" + new string(',', type.GetArrayRank() - 1) + "]";

        if (type.IsGenericParameter)
            return type.Name;

        var name = type.Name;
        var ownArguments = 0;
        var tick = name.IndexOf('`');
        if (tick > 0)
        {
            ownArguments = int.Parse(name.Substring(tick + 1), CultureInfo.InvariantCulture);
            name = name.Substring(0, tick);
        }

        var prefix = type.IsNested && type.DeclaringType is { } outer
            ? Format(outer) + "+"
            : type.Namespace is null ? "" : type.Namespace + ".";

        if (ownArguments == 0)
            return prefix + name;

        var arguments = type.GetGenericArguments();
        var own = arguments.Skip(arguments.Length - ownArguments).Select(Format);
        return prefix + name + "<" + string.Join(", ", own) + ">";
    }
}
