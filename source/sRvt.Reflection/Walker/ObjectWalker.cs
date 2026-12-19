// sRvt: not part of upstream LookupEngine. The recursive walker of docs/PROJECT-CAPTURE-PLAN.md,
// step 1.
using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Runtime.CompilerServices;
using sRvt.Reflection.Abstractions.Configuration;
using sRvt.Reflection.Abstractions.Decomposition;
using sRvt.Reflection.Abstractions.Enums;
using sRvt.Serialization;

namespace sRvt.Reflection.Walker;

/// <summary>
/// Walks any object graph into a deterministic <see cref="ValueNode"/> tree: the Revit-free half
/// of the project capture (docs/PROJECT-CAPTURE-PLAN.md, "Engine design").
/// </summary>
/// <remarks>
/// <para>
/// <b>Why it enumerates members itself instead of calling <see cref="LookupComposer"/>.</b>
/// <c>LookupComposer</c> evaluates every readable property before any caller policy can see it,
/// and its method filter runs after descriptor lookup. The plan needs the denies to decide
/// <i>before</i> a member is invoked. The walker therefore owns enumeration and evaluation, and
/// reuses the vendored descriptor mechanism unchanged: <see cref="WalkerOptions.TypeResolver"/>,
/// <see cref="IDescriptorConfigurator"/>, <see cref="MemberResolverBuilder"/>,
/// <see cref="ExtensionBuilder"/> and <see cref="Variants"/>.
/// </para>
/// <para>
/// <b>Members.</b> Public instance properties with a public getter, and public instance methods,
/// of the <i>runtime</i> type, per hierarchy level (most derived first; <c>object</c>,
/// <c>ValueType</c> and <c>Enum</c> are not walked), each level in ordinal name order with
/// overloads fewest-parameters first. A name that already has an entry is not read again, so an
/// override is invoked once. An object assignable to <see cref="IEnumerator"/> has every member
/// denied. Policy, in this order:
/// </para>
/// <list type="number">
/// <item><b>Global denies</b> — omitted, never invoked, and beyond descriptors' reach:
/// <c>void</c> returns; names starting <c>Set</c>, <c>Delete</c>, <c>Create</c>, <c>New</c>,
/// <c>Add</c>, <c>Remove</c>, <c>Edit</c>, <c>Dispose</c>, <c>Reload</c>, <c>Save</c> at a word
/// boundary (the prefix ends the name or is followed by a character that is not lower case, so
/// <c>SetFoo</c> and <c>Dispose</c> are denied, <c>Settings</c> and <c>Address</c> are not);
/// any parameter of a type named <c>Transaction</c>. Descriptor extensions are checked by name
/// too. Static, generic, by-ref-returning and write-only members are omitted.</item>
/// <item><b>Denies over the declaration chain</b> — the member's level and every base level that
/// declares a member of the same name. A descriptor <c>Disable</c> at any of those levels →
/// <c>denied</c>/<c>disabled</c>; a determinism deny-list match at any of them →
/// <c>denied</c>/<c>determinism</c>. So an override cannot escape a deny placed on its base, and
/// a deny beats a descriptor's <c>Resolve</c>.</item>
/// <item><b>Descriptor</b> registrations, most derived level of the chain first: <c>Defer</c> →
/// <c>denied</c>/<c>deferred</c> (the walker never evaluates later); <c>Resolve</c>/<c>Evaluate</c>
/// → evaluated, and a handler returning a <see cref="IVariantsCollection"/> becomes a
/// <c>map</c> keyed by each variant's description.</item>
/// <item><b>Defaults</b> — a member with parameters is omitted; a parameterless method is read
/// only if its name starts, at a word boundary, with <c>Get</c>, <c>Is</c>, <c>Has</c>,
/// <c>Can</c>, <c>As</c>, <c>Count</c>, <c>Lookup</c> or <c>Find</c>, and is otherwise omitted
/// (methods are actions until shown otherwise). Properties are read.</item>
/// <item><b>Stored state only</b>, when <see cref="WalkerOptions.KeptMethods"/> is set — of the
/// methods that would be read by default, one without a setter that is not listed is left out. One
/// without a setter that layer 2 denies is left out too, instead of leaving a marker on every
/// object. Each is reported to <see cref="WalkerOptions.MethodLeftOut"/>.</item>
/// <item><b>Denied by the caller</b> (<see cref="WalkerOptions.DeniedMembers"/>) — checked right after
/// layer 1: never invoked, no marker, reported to <see cref="WalkerOptions.MemberDenied"/>.</item>
/// <item><b>Only the model</b> (<see cref="WalkerOptions.ModelNamespace"/>) — an object outside the
/// namespace is not walked, and neither is such an item of a collection. An object inside it that
/// enumerates only the <c>PropertyInfo</c> of its own properties, as Revit's <c>StructuralSection</c>
/// does, is walked as an object, not as a list.</item>
/// <item><b>Budget</b> — depth and collection size, always recorded as <c>truncated</c>.</item>
/// </list>
/// <para>
/// Members omitted by layers 1 and 4 (not parametric ones) are reported, as
/// <c>Type.Member</c>, to the set passed to <see cref="Walk(object?, ISet{string}?)"/>, for the
/// capture's warnings. They are never in the tree.
/// </para>
/// <para>
/// <b>Values.</b> <c>null</c> → <c>null</c>; then the node boundary (not for the root); then the
/// converters; then scalars; then a reference-identity cycle guard on the current path (an object
/// already being walked higher up yields <c>denied</c>/<c>cycle</c> — a repeat on a sibling
/// branch is inlined again, which is still deterministic); then the depth budget; then
/// dictionaries, collections and objects. Anything that throws — a getter, a descriptor's
/// resolver or <c>Configure</c>, a policy callback, an enumeration — yields <c>error</c> with the
/// exception's type name only for the value or member it affected, and the walk continues.
/// </para>
/// <para>
/// <b>Determinism.</b> Members are keyed by name and written in ordinal order by
/// <see cref="CanonicalJson"/>. Ordered collections keep enumeration order; unordered ones
/// (<see cref="WalkerOptions.IsUnorderedMember"/>, <see cref="WalkerOptions.IsUnorderedCollection"/>,
/// any <c>ISet&lt;T&gt;</c>) are sorted ordinally by each item's canonical JSON. Map entries are
/// totally ordered by (key text, key type, canonical value) before colliding keys are suffixed.
/// Numbers and dates are formatted with the invariant culture; <c>-0.0</c> is written as 0.
/// No enumeration reads more than <see cref="WalkerOptions.MaxCollectionSize"/> + 1 items.
/// There is no per-member timeout.
/// </para>
/// <para>
/// Not thread-safe per call; a walker instance holds no state between calls. What reflection says
/// about a type is cached per type for the life of the process: without that, an object costs about
/// 150 microseconds on net48.
/// </para>
/// </remarks>
public sealed class ObjectWalker
{
    private static readonly string[] DeniedPrefixes =
        ["Set", "Delete", "Create", "New", "Add", "Remove", "Edit", "Dispose", "Reload", "Save"];

    private static readonly string[] ReadPrefixes =
        ["Get", "Is", "Has", "Can", "As", "Count", "Lookup", "Find"];

    private const BindingFlags MemberFlags = BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly;

    private readonly WalkerOptions _options;

    public ObjectWalker(WalkerOptions? options = null)
    {
        _options = options ?? new WalkerOptions();
        Validate(_options);
    }

    /// <summary>Walk <paramref name="root"/> and everything reachable from it within budget.</summary>
    public ValueNode Walk(object? root) => Walk(root, null);

    /// <summary>
    /// Walk <paramref name="root"/>, adding to <paramref name="omittedMembers"/> every member the
    /// policy omitted without reading it (<c>Namespace.Type.Member</c>).
    /// </summary>
    public ValueNode Walk(object? root, ISet<string>? omittedMembers)
    {
        Validate(_options);
        return new Run(_options, omittedMembers).Encode(root, depth: 0, isRoot: true, unordered: false);
    }

    /// <summary>True when the name is denied by the global prefix rule.</summary>
    public static bool HasDeniedPrefix(string name) => StartsWithWord(name, DeniedPrefixes);

    /// <summary>True when a parameterless method of this name is read by default.</summary>
    public static bool HasReadPrefix(string name) => StartsWithWord(name, ReadPrefixes);

    private static bool StartsWithWord(string name, string[] prefixes)
    {
        foreach (var prefix in prefixes)
        {
            if (!name.StartsWith(prefix, StringComparison.Ordinal))
                continue;

            if (name.Length == prefix.Length || !char.IsLower(name[prefix.Length]))
                return true;
        }

        return false;
    }

    private static void Validate(WalkerOptions options)
    {
        if (options.MaxDepth < 0)
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxDepth, "MaxDepth must be zero or more.");
        if (options.MaxCollectionSize < 0)
            throw new ArgumentOutOfRangeException(nameof(options), options.MaxCollectionSize, "MaxCollectionSize must be zero or more.");
    }

    /// <summary>One walk: the path used by the cycle guard lives here.</summary>
    private sealed class Run(WalkerOptions options, ISet<string>? omitted)
    {
        private readonly HashSet<object> _path = new(ReferenceComparer.Instance);

        /// <summary>The member whose value is being encoded. Null at the root.</summary>
        private (Type Level, string Name)? _member;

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
            catch (Exception exception) when (!IsStop(exception))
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

            if (!isRoot && !IsOpened(value, type))
            {
                if (_member is { } member)
                    options.NotOpened?.Invoke(TypeNames.Format(member.Level) + "." + member.Name, TypeNames.Format(type));
                return ValueNode.Denied(ValueReasons.Unsupported);
            }

            var tracked = !type.IsValueType;
            if (tracked && _path.Contains(value))
                return ValueNode.Denied(ValueReasons.Cycle);

            if (depth >= options.MaxDepth)
                return ValueNode.Truncated(ValueReasons.MaxDepth);

            if (tracked)
                _path.Add(value);

            try
            {
                switch (value)
                {
                    case IDictionary dictionary:
                        return EncodeDictionary(dictionary, depth);
                    case IEnumerable enumerable:
                        return EncodeList(enumerable, type, depth, unordered || IsUnorderedType(type));
                    default:
                        return EncodeObject(value, type, depth);
                }
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                // A policy callback, a type resolver or a descriptor's Configure threw: the value
                // it was deciding about becomes the error, not the walk.
                return Error(exception);
            }
            finally
            {
                if (tracked)
                    _path.Remove(value);
            }
        }

        private bool IsOfModel(Type type) =>
            options.ModelNamespace is { } model && type.Namespace is { } name &&
            name.StartsWith(model, StringComparison.Ordinal) && (name.Length == model.Length || name[model.Length] == '.');

        /// <summary>Whether the walk may go into a value that is not a scalar.</summary>
        private bool IsOpened(object value, Type type) =>
            options.ModelNamespace is null || value is IEnumerable || IsOfModel(type) ||
            (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(KeyValuePair<,>));

        /// <summary>Whether an object of the model lists nothing but its own properties, which a walk of it as an object reads.</summary>
        private bool ListsItsProperties(Type type, List<object?> items) =>
            IsOfModel(type) && items.Count > 0 &&
            items.TrueForAll(item => item is PropertyInfo { DeclaringType: { } declaring } && declaring.IsAssignableFrom(type));

        /// <summary>An exception that stops the walk, where any other becomes a value.</summary>
        private bool IsStop(Exception exception) =>
            exception is OperationCanceledException && options.Cancellation.IsCancellationRequested;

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

        /// <summary>
        /// Reads at most <c>MaxCollectionSize + 1</c> items, so an endless enumerable cannot hang
        /// the walk. Returns null when the source had more than the budget.
        /// </summary>
        private List<object?>? Take(IEnumerable enumerable)
        {
            var items = new List<object?>();
            var enumerator = enumerable.GetEnumerator();
            try
            {
                while (enumerator.MoveNext())
                {
                    if (items.Count == options.MaxCollectionSize)
                        return null;

                    items.Add(enumerator.Current);
                }
            }
            finally
            {
                (enumerator as IDisposable)?.Dispose();
            }

            return items;
        }

        private ValueNode EncodeList(IEnumerable enumerable, Type type, int depth, bool unordered)
        {
            var items = new List<object?>();
            var overBudget = false;
            try
            {
                var enumerator = enumerable.GetEnumerator();
                try
                {
                    while (enumerator.MoveNext())
                    {
                        if (items.Count == options.MaxCollectionSize)
                        {
                            overBudget = true;
                            break;
                        }

                        items.Add(enumerator.Current);
                    }
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                return Error(exception);
            }

            if (ListsItsProperties(type, items))
                return EncodeObject(enumerable, type, depth);

            // An unordered collection over budget has no deterministic subset without reading all
            // of it, which the budget forbids; it is recorded as truncated, whole.
            if (overBudget && unordered)
                return ValueNode.Truncated(ValueReasons.MaxCollectionSize);

            var nodes = items.Select(item => Encode(item, depth + 1, isRoot: false, unordered: false)).ToList();
            if (unordered)
                nodes = SortByCanonicalText(nodes);

            // The real size is unknown: reading on to count it is what the budget prevents.
            if (overBudget)
                nodes.Add(ValueNode.Truncated(ValueReasons.MaxCollectionSize));

            return ValueNode.FromList(nodes, ordered: !unordered);
        }

        private ValueNode EncodeDictionary(IDictionary dictionary, int depth)
        {
            var entries = new List<DictionaryEntry>();
            try
            {
                var enumerator = dictionary.GetEnumerator();
                try
                {
                    while (enumerator.MoveNext())
                    {
                        if (entries.Count == options.MaxCollectionSize)
                            return ValueNode.Truncated(ValueReasons.MaxCollectionSize);

                        entries.Add(enumerator.Entry);
                    }
                }
                finally
                {
                    (enumerator as IDisposable)?.Dispose();
                }
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                return Error(exception);
            }

            // Keys with a scalar text form make a map. Any other key type cannot be named
            // deterministically, so the dictionary becomes an unordered list of key/value pairs.
            var texts = entries.Select(e => KeyText(e.Key)).ToList();
            if (texts.TrueForAll(t => t is not null))
            {
                return BuildMap(entries.Select((e, i) => new MapEntry(
                    texts[i]!, TypeNames.Format(e.Key.GetType()), Encode(e.Value, depth + 1, isRoot: false, unordered: false))));
            }

            var pairs = new List<ValueNode>(entries.Count);
            foreach (var entry in entries)
            {
                var members = new Dictionary<string, ValueNode>(StringComparer.Ordinal)
                {
                    ["Key"] = Encode(entry.Key, depth + 2, isRoot: false, unordered: false),
                    ["Value"] = Encode(entry.Value, depth + 2, isRoot: false, unordered: false)
                };
                pairs.Add(ValueNode.FromObject("KeyValuePair", members));
            }

            return ValueNode.FromList(SortByCanonicalText(pairs), ordered: false);
        }

        private ValueNode EncodeObject(object value, Type runtimeType, int depth)
        {
            var typeName = TypeNames.Format(runtimeType);
            var members = new Dictionary<string, ValueNode>(StringComparer.Ordinal);

            // Every member of an enumerator is a cursor move or a cursor read.
            if (typeof(IEnumerator).IsAssignableFrom(runtimeType))
                return ValueNode.FromObject(typeName, members);

            // All levels first: policy for a member consults every level that declares its name.
            var levels = new List<Level>();
            for (var type = runtimeType; type is not null && !IsUnwalkedBase(type); type = type.BaseType)
            {
                var registrations = new Registrations();
                if (options.TypeResolver?.Invoke(value, type) is IDescriptorConfigurator configurator &&
                    DeclaresOwnConfigure(configurator))
                {
                    configurator.Configure(registrations);
                }

                levels.Add(new Level(TypeShape.Of(type), registrations));
            }

            // Left out at one level, so that a base level that declares the name too does not read it.
            var leftOut = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < levels.Count; i++)
            {
                var level = levels[i];

                foreach (var property in level.Shape.Properties)
                {
                    if (members.ContainsKey(property.Name) || leftOut.Contains(property.Name))
                        continue;

                    ReadMember(levels, i, property.Name, property.Parameters, property.Type, isMethod: false,
                        () => property.Info.GetValue(value), members, leftOut, depth);
                }

                foreach (var method in level.Shape.Methods)
                {
                    if (members.ContainsKey(method.Name) || leftOut.Contains(method.Name))
                        continue;

                    ReadMember(levels, i, method.Name, method.Parameters, method.Type, isMethod: true,
                        () => method.Info.Invoke(value, null), members, leftOut, depth);
                }

                foreach (var extension in level.Registrations.Extensions)
                {
                    if ((extension.Attributes & MemberAttributes.Static) != 0 || members.ContainsKey(extension.Name))
                        continue;

                    if (HasDeniedPrefix(extension.Name))
                    {
                        Omit(level.Type, extension.Name);
                        continue;
                    }

                    members[extension.Name] = extension.Policy switch
                    {
                        MemberEvaluationPolicy.Disabled or MemberEvaluationPolicy.Unsupported => ValueNode.Denied(ValueReasons.Disabled),
                        MemberEvaluationPolicy.Deferred => ValueNode.Denied(ValueReasons.Deferred),
                        _ when IsDeterminismDenied(level.Shape, extension.Name) => ValueNode.Denied(ValueReasons.Determinism),
                        _ => Evaluate(extension.Handler!, level.Type, extension.Name, depth)
                    };
                }
            }

            return ValueNode.FromObject(typeName, members);
        }

        private void ReadMember(List<Level> levels, int index, string name, ParameterInfo[] parameters, Type returnType,
            bool isMethod, Func<object?> reflect, Dictionary<string, ValueNode> members, ISet<string> leftOut, int depth)
        {
            options.Cancellation.ThrowIfCancellationRequested();
            var levelType = levels[index].Type;
            var isDerived = isMethod && options.KeptMethods is not null && !HasSetter(levels, name);

            // Layer 1: global denies. Omitted, never invoked, and no descriptor can lift them.
            if (returnType == typeof(void) || returnType.IsByRef || returnType.IsPointer || HasDeniedPrefix(name) ||
                Array.Exists(parameters, p => IsTransaction(p.ParameterType)))
            {
                Omit(levelType, name);
                return;
            }

            try
            {
                // The declaration chain: this level and every base level declaring the same name.
                var chain = new List<Level>();
                for (var i = index; i < levels.Count; i++)
                {
                    if (i == index || levels[i].Shape.QualifiedNames.ContainsKey(name))
                        chain.Add(levels[i]);
                }

                // Before layer 2: never invoked, and no marker.
                if (options.DeniedMembers is { Count: > 0 } denied)
                {
                    foreach (var level in chain)
                    {
                        if (ListedAs(denied, level.Shape, name) is not { } entry)
                            continue;

                        leftOut.Add(name);
                        options.MemberDenied?.Invoke(entry, TypeNames.Format(level.Type) + "." + name);
                        return;
                    }
                }

                // Layer 2: a deny anywhere in the chain wins.
                Registration? decision = null;
                foreach (var level in chain)
                {
                    if (!level.Registrations.TryLookup(name, parameters, out var registration))
                        continue;

                    if (registration.Policy == MemberEvaluationPolicy.Disabled)
                    {
                        Deny(ValueReasons.Disabled);
                        return;
                    }

                    decision ??= registration;
                }

                if (chain.Exists(level => IsDeterminismDenied(level.Shape, name)))
                {
                    Deny(ValueReasons.Determinism);
                    return;
                }

                // Layer 3: the most derived descriptor registration decides.
                if (decision is { } chosen)
                {
                    if (chosen.Policy == MemberEvaluationPolicy.Deferred)
                    {
                        members[name] = ValueNode.Denied(ValueReasons.Deferred);
                        return;
                    }

                    if (chosen.Handler is null && parameters.Length > 0)
                        return;

                    members[name] = Evaluate(chosen.Handler ?? reflect, levelType, name, depth);
                    return;
                }

                if (isDerived && parameters.Length == 0 && HasReadPrefix(name) &&
                    !chain.Exists(level => IsListed(options.KeptMethods!, level.Shape, name)))
                {
                    LeaveOut();
                    return;
                }
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                // A registration predicate threw.
                members[name] = Error(exception);
                return;
            }

            // Layer 4: defaults.
            if (parameters.Length > 0)
                return;

            if (isMethod && !HasReadPrefix(name))
            {
                Omit(levelType, name);
                return;
            }

            members[name] = Evaluate(reflect, levelType, name, depth);
            return;

            void Deny(string reason)
            {
                if (isDerived) LeaveOut();
                else members[name] = ValueNode.Denied(reason);
            }

            void LeaveOut()
            {
                leftOut.Add(name);
                options.MethodLeftOut?.Invoke(TypeNames.Format(levelType) + "." + name);
            }
        }

        /// <summary>Whether the object has a public <c>SetX</c> for a method <c>GetX</c>, at any level.</summary>
        private static bool HasSetter(List<Level> levels, string name) =>
            name.StartsWith("Get", StringComparison.Ordinal) && name.Length > 3 &&
            levels.Exists(level => level.Shape.QualifiedNames.ContainsKey("Set" + name.Substring(3)));

        private void Omit(Type level, string name) => omitted?.Add(TypeNames.Format(level) + "." + name);

        private ValueNode Evaluate(Func<object?> evaluate, Type level, string memberName, int depth)
        {
            var outer = _member;
            _member = (level, memberName);
            try
            {
                object? result;
                if (options.MemberRead is { } read)
                {
                    var start = Stopwatch.GetTimestamp();
                    try
                    {
                        result = evaluate();
                    }
                    finally
                    {
                        read(level, memberName, Stopwatch.GetTimestamp() - start);
                    }
                }
                else
                {
                    result = evaluate();
                }

                if (result is IVariantsCollection and IEnumerable variants)
                    return EncodeVariants(variants, depth + 1);

                if (result is IVariant variant)
                    result = variant.Value;

                var unordered = options.IsUnorderedMember?.Invoke(level, memberName) == true;
                return Encode(result, depth + 1, isRoot: false, unordered);
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                return Error(exception);
            }
            finally
            {
                _member = outer;
            }
        }

        /// <summary>A descriptor's keyed variants: a map from each variant's description.</summary>
        private ValueNode EncodeVariants(IEnumerable variants, int depth)
        {
            if (depth >= options.MaxDepth)
                return ValueNode.Truncated(ValueReasons.MaxDepth);

            var items = Take(variants);
            if (items is null)
                return ValueNode.Truncated(ValueReasons.MaxCollectionSize);

            return BuildMap(items.Cast<IVariant>().Select((v, i) => new MapEntry(
                v.Description ?? i.ToString(CultureInfo.InvariantCulture), "",
                Encode(v.Value, depth + 1, isRoot: false, unordered: false))));
        }

        private bool IsDeterminismDenied(TypeShape level, string name) => IsListed(options.DeterminismDenyList, level, name);

        private static bool IsListed(ISet<string> list, TypeShape level, string name) => ListedAs(list, level, name) is not null;

        /// <summary>The entry of the list that names the member, or null.</summary>
        private static string? ListedAs(ISet<string> list, TypeShape level, string name)
        {
            if (list.Contains(name))
                return name;

            // An extension's name is not among the type's own.
            if (!level.QualifiedNames.TryGetValue(name, out var qualified))
                qualified = TypeShape.Qualify(level.Type, name);
            if (list.Contains(qualified.Short))
                return qualified.Short;
            return qualified.Full is not null && list.Contains(qualified.Full) ? qualified.Full : null;
        }
    }

    private readonly record struct Level(TypeShape Shape, Registrations Registrations)
    {
        public Type Type => Shape.Type;
    }

    private readonly record struct Member<T>(string Name, T Info, ParameterInfo[] Parameters, Type Type);

    /// <summary>
    /// What one type declares, in the order the walker reads it. Reflection metadata only: no
    /// policy, which belongs to the options.
    /// </summary>
    private sealed class TypeShape
    {
        private static readonly ConcurrentDictionary<Type, TypeShape> Known = new();

        private TypeShape(Type type)
        {
            Type = type;
            Properties = type.GetProperties(MemberFlags)
                .Where(p => p.GetGetMethod(nonPublic: false) is not null)
                .OrderBy(p => p.Name, StringComparer.Ordinal).ThenBy(p => Signature(p.GetIndexParameters()), StringComparer.Ordinal)
                .Select(p => new Member<PropertyInfo>(p.Name, p, p.GetIndexParameters(), p.PropertyType))
                .ToArray();
            Methods = type.GetMethods(MemberFlags)
                .Where(m => !m.IsSpecialName && !m.ContainsGenericParameters)
                .OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => Signature(m.GetParameters()), StringComparer.Ordinal)
                .Select(m => new Member<MethodInfo>(m.Name, m, m.GetParameters(), m.ReturnType))
                .ToArray();
            foreach (var member in type.GetMembers(MemberFlags))
                QualifiedNames[member.Name] = Qualify(type, member.Name);
        }

        public Type Type { get; }

        /// <summary>Those with a public getter.</summary>
        public Member<PropertyInfo>[] Properties { get; }

        public Member<MethodInfo>[] Methods { get; }

        /// <summary>Every public instance member the type declares, with the names a deny list may use for it.</summary>
        public Dictionary<string, (string Short, string? Full)> QualifiedNames { get; } = new(StringComparer.Ordinal);

        public static TypeShape Of(Type type) => Known.GetOrAdd(type, static t => new TypeShape(t));

        public static (string Short, string? Full) Qualify(Type type, string name) =>
            (type.Name + "." + name, type.FullName is { } fullName ? fullName + "." + name : null);
    }

    private readonly record struct MapEntry(string Key, string KeyType, ValueNode Value);

    /// <summary>
    /// A map whose content does not depend on enumeration order. Entries are totally ordered by
    /// (key text, key type name, canonical value text); the first of a group sharing one key text
    /// keeps it, and the rest get <c>key#n</c> with the smallest n that is neither a real key nor
    /// already used, so a suffix can never displace a real key.
    /// </summary>
    private static ValueNode BuildMap(IEnumerable<MapEntry> source)
    {
        var unordered = source.ToList();
        var realKeys = new HashSet<string>(unordered.Select(e => e.Key), StringComparer.Ordinal);
        var entries = new Dictionary<string, ValueNode>(StringComparer.Ordinal);

        // The usual case. The order only decides which of several equal keys is suffixed, and
        // finding it out costs a serialization of every value.
        if (realKeys.Count == unordered.Count)
        {
            foreach (var entry in unordered)
                entries[entry.Key] = entry.Value;
            return ValueNode.FromMap(entries);
        }

        var ordered = unordered
            .Select(e => (Entry: e, Canonical: CanonicalJson.Serialize(e.Value)))
            .OrderBy(e => e.Entry.Key, StringComparer.Ordinal)
            .ThenBy(e => e.Entry.KeyType, StringComparer.Ordinal)
            .ThenBy(e => e.Canonical, StringComparer.Ordinal)
            .Select(e => e.Entry)
            .ToList();

        foreach (var entry in ordered)
        {
            var key = entry.Key;
            if (entries.ContainsKey(key))
            {
                var n = 2;
                do
                {
                    key = entry.Key + "#" + n.ToString(CultureInfo.InvariantCulture);
                    n++;
                } while (realKeys.Contains(key) || entries.ContainsKey(key));
            }

            entries[key] = entry.Value;
        }

        return ValueNode.FromMap(entries);
    }

    private static ValueNode Error(Exception exception)
    {
        if (exception is TargetInvocationException { InnerException: { } inner })
            exception = inner;

        return ValueNode.Error(TypeNames.Format(exception.GetType()));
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
    private static bool DeclaresOwnConfigure(IDescriptorConfigurator configurator) =>
        OwnConfigure.GetOrAdd(configurator.GetType(), static type =>
            type.GetInterfaceMap(typeof(IDescriptorConfigurator)).TargetMethods[0].DeclaringType == type);

    private static readonly ConcurrentDictionary<Type, bool> OwnConfigure = new();

    private static List<ValueNode> SortByCanonicalText(List<ValueNode> items)
    {
        return items
            .Select(item => (Text: CanonicalJson.Serialize(item), Item: item))
            .OrderBy(pair => pair.Text, StringComparer.Ordinal)
            .Select(pair => pair.Item)
            .ToList();
    }

    private static bool TryEncodeScalar(object value, out ValueNode node)
    {
        node = value switch
        {
            bool b => ValueNode.FromBool(b),
            string s => ValueNode.FromString(s),
            char c => ValueNode.FromString(c.ToString()),
            Enum e => ValueNode.FromEnum(TypeNames.Format(e.GetType()), e.ToString()),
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
        float f => CanonicalJson.NumberText(f),
        double d => CanonicalJson.NumberText(d),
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

        // An out parameter of a generic type is named "IList`1&", which the code below cannot split.
        if (type.IsByRef)
            return Format(type.GetElementType()!) + "&";
        if (type.IsPointer)
            return Format(type.GetElementType()!) + "*";

        if (type.IsGenericParameter)
            return type.Name;

        if (!type.IsGenericType)
            return Format(type, []);

        return Format(type.GetGenericTypeDefinition(), type.GetGenericArguments());
    }

    /// <summary>
    /// <paramref name="definition"/> is a non-generic type or an open generic definition;
    /// <paramref name="arguments"/> are all of its generic arguments, the enclosing types' first —
    /// which is how the CLR lists them for a nested type of a generic type, so that
    /// <c>Dictionary&lt;string, int&gt;.KeyCollection</c> keeps its <c>string, int</c>.
    /// </summary>
    private static string Format(Type definition, Type[] arguments)
    {
        var name = definition.Name;
        var ownCount = 0;
        var tick = name.IndexOf('`');
        if (tick > 0)
        {
            ownCount = int.Parse(name.Substring(tick + 1), CultureInfo.InvariantCulture);
            name = name.Substring(0, tick);
        }

        var outerCount = arguments.Length - ownCount;
        var prefix = definition.IsNested && definition.DeclaringType is { } outer
            ? Format(outer, arguments.Take(outerCount).ToArray()) + "+"
            : definition.Namespace is null ? "" : definition.Namespace + ".";

        if (ownCount == 0)
            return prefix + name;

        return prefix + name + "<" + string.Join(", ", arguments.Skip(outerCount).Select(Format)) + ">";
    }
}
