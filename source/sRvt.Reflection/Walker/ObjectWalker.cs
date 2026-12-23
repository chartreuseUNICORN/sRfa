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
/// <item><b>Defaults</b> — a member with parameters is omitted, and reported to
/// <see cref="WalkerOptions.MemberSkipped"/> if it reads (an indexed property, or a method with one of the
/// prefixes below); a parameterless method is read
/// only if its name starts, at a word boundary, with <c>Get</c>, <c>Is</c>, <c>Has</c>,
/// <c>Can</c>, <c>As</c>, <c>Count</c>, <c>Lookup</c> or <c>Find</c>, and is otherwise omitted
/// (methods are actions until shown otherwise). Properties are read.</item>
/// <item><b>Stored state only</b>, when <see cref="WalkerOptions.KeptMethods"/> is set — of the
/// methods that would be read by default, one without a setter that is not listed is left out. One
/// without a setter that layer 2 denies is left out too, instead of leaving a marker on every
/// object. Each is reported to <see cref="WalkerOptions.MethodLeftOut"/>.</item>
/// <item><b>Denied by the caller</b> (<see cref="WalkerOptions.DeniedMembers"/>) — checked right after
/// layer 1: never invoked, no marker, reported to <see cref="WalkerOptions.MemberDenied"/>. A descriptor's extension too.</item>
/// <item><b>Does not apply</b> (<see cref="WalkerOptions.AppliesWhen"/>) — checked next, before layer 2: a member
/// whose check says no is absent, and not reported.</item>
/// <item><b>Only the model</b> (<see cref="WalkerOptions.ModelNamespace"/>) — an object outside the
/// namespace is not walked, and neither is such an item of a collection. An object inside it that
/// enumerates only the <c>PropertyInfo</c> of its own properties, as Revit's <c>StructuralSection</c>
/// does, is walked as an object, not as a list.</item>
/// <item><b>An object that is a collection too</b> is a list or a map where a member gives it. As the root of
/// <see cref="WalkObject"/> it is an object, with what it enumerates as <see cref="ItemsMember"/>.</item>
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
/// Numbers and dates are formatted with the invariant culture; <c>-0.0</c> is written as 0, and so
/// is a double that was never set (<see cref="UnsetDouble"/>), whether the walker or a converter encoded it.
/// No enumeration reads more than <see cref="WalkerOptions.MaxCollectionSize"/> + 1 items.
/// There is no per-member timeout.
/// </para>
/// <para>
/// Not thread-safe per call; the only state a walker instance holds between calls is which members it has
/// already reported to <see cref="WalkerOptions.MemberSkipped"/>. What reflection says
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

    /// <summary><see cref="WalkerOptions.AppliesWhen"/>, taken apart. Null when there are none.</summary>
    private readonly Dictionary<string, Check[]>? _checks;

    /// <summary>By type, what <see cref="WalkerOptions.MemberSkipped"/> has not been told yet. Usually empty after the first object.</summary>
    private readonly ConcurrentDictionary<Hierarchy, SkippableMember[]> _unreported = new();

    public ObjectWalker(WalkerOptions? options = null)
    {
        _options = options ?? new WalkerOptions();
        Validate(_options);
        if (_options.AppliesWhen is { Count: > 0 } checks)
            _checks = checks.ToDictionary(c => c.Key, c => c.Value.Split('|').Select(n => new Check(n.Trim())).ToArray(), StringComparer.Ordinal);
    }

    /// <summary>One name in a check of <see cref="WalkerOptions.AppliesWhen"/>.</summary>
    private readonly struct Check(string text)
    {
        private readonly bool _negated = text.StartsWith("!", StringComparison.Ordinal);
        private readonly string _name = text.TrimStart('!');

        public bool Allows(object value)
        {
            var type = value.GetType();
            var answer = type.GetMethod(_name, Type.EmptyTypes) is { } method ? method.Invoke(value, null)
                : type.GetProperty(_name) is { } property ? property.GetValue(value)
                : throw new MissingMemberException(TypeNames.Format(type), _name);
            return (answer is true) != _negated;
        }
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
        return new Run(_options, _checks, omittedMembers, _unreported).Encode(root, depth: 0, isRoot: true, unordered: false);
    }

    /// <summary>
    /// The member of <see cref="WalkObject"/> that holds what an object enumerates. The <c>#</c> cannot be in the
    /// name of a member of an API.
    /// </summary>
    public const string ItemsMember = "#items";

    /// <summary>
    /// As <see cref="Walk(object?, ISet{string}?)"/>, but <paramref name="root"/> itself is always read as an
    /// object: no converter takes it, and one that is a collection too gives its members, and what it enumerates
    /// as <see cref="ItemsMember"/>. Everything inside it is as in any walk.
    /// </summary>
    /// <remarks>
    /// The items are a list, unordered if the type is (<see cref="WalkerOptions.IsUnorderedCollection"/>). Pairs
    /// of a key and a value whose keys all have a text are a map by that text.
    /// </remarks>
    public ValueNode WalkObject(object root, ISet<string>? omittedMembers = null)
    {
        if (root is null) throw new ArgumentNullException(nameof(root));
        Validate(_options);
        return new Run(_options, _checks, omittedMembers, _unreported).EncodeRoot(root);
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
    private sealed class Run(WalkerOptions options, Dictionary<string, Check[]>? checks, ISet<string>? omitted,
        ConcurrentDictionary<Hierarchy, SkippableMember[]> unreported)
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
                    {
                        ZeroUnset(converted, value);
                        return converted;
                    }
                }
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                return Error(exception);
            }

            if (TryEncodeScalar(value, out var scalar))
            {
                ZeroUnset(scalar, value);
                return scalar;
            }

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

        public ValueNode EncodeRoot(object root)
        {
            var type = root.GetType();
            _path.Add(root);
            try
            {
                var node = EncodeObject(root, type, 0);
                if (root is IEnumerable enumerable && node.Members is { } members && EncodeItems(enumerable, type) is { } items)
                    members[ItemsMember] = items;
                return node;
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                return Error(exception);
            }
            finally
            {
                _path.Remove(root);
            }
        }

        /// <summary>What the root enumerates, one level down like any member. Null when that is only its own properties.</summary>
        private ValueNode? EncodeItems(IEnumerable enumerable, Type type)
        {
            const int depth = 1;
            _member = (type, ItemsMember);
            if (depth >= options.MaxDepth)
                return ValueNode.Truncated(ValueReasons.MaxDepth);

            List<object?>? items;
            try
            {
                items = Take(enumerable);
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                return Error(exception);
            }

            if (items is not null && ListsItsProperties(type, items))
                return null;

            if (items is { Count: > 0 } && items.TrueForAll(IsPair))
            {
                var pairs = items.ConvertAll(item => (Key: Part(item!, "Key"), Value: Part(item!, "Value")));
                var texts = pairs.ConvertAll(p => p.Key is Enum e ? EnumNames.Canonical(e) : p.Key is null ? null : KeyText(p.Key));
                if (texts.TrueForAll(t => t is not null))
                {
                    return BuildMap(pairs.Select((p, i) => new MapEntry(
                        texts[i]!, TypeNames.Format(p.Key!.GetType()), Encode(p.Value, depth + 1, isRoot: false, unordered: false))));
                }
            }

            return EncodeList(items ?? enumerable, type, depth, IsUnorderedType(type));

            static bool IsPair(object? item) =>
                item?.GetType() is { IsGenericType: true } pair && pair.GetGenericTypeDefinition() == typeof(KeyValuePair<,>);

            static object? Part(object pair, string name) => pair.GetType().GetProperty(name)!.GetValue(pair);
        }

        /// <summary>Applies <see cref="UnsetDouble"/> to every number of a value just read.</summary>
        private void ZeroUnset(ValueNode node, object source)
        {
            if (node.AsDouble is { } number)
                node.AsDouble = ZeroUnset(number, source);

            if (node.Members is { } members)
            {
                foreach (var member in members.Values)
                    ZeroUnset(member, source);
            }

            if (node.Entries is { } entries)
            {
                foreach (var entry in entries.Values)
                    ZeroUnset(entry, source);
            }

            if (node.Items is { } items)
            {
                foreach (var item in items)
                    ZeroUnset(item, source);
            }
        }

        private double ZeroUnset(double number, object source)
        {
            if (!UnsetDouble.Is(number))
                return number;

            options.DoubleZeroed?.Invoke(_member is { } member
                ? TypeNames.Format(member.Level) + "." + member.Name
                : TypeNames.Format(source.GetType()));
            return 0.0;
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
            var texts = entries.Select(e => KeyText(e.Key is double number ? ZeroUnset(number, dictionary) : e.Key)).ToList();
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
            var hierarchy = Hierarchy.Of(runtimeType);
            var typeName = hierarchy.TypeName;
            var members = new Dictionary<string, ValueNode>(StringComparer.Ordinal);

            // Every member of an enumerator is a cursor move or a cursor read.
            if (hierarchy.IsEnumerator)
                return ValueNode.FromObject(typeName, members);

            // All levels first: policy for a member consults every level that declares its name.
            var levels = new Level[hierarchy.Levels.Length];
            for (var i = 0; i < levels.Length; i++)
            {
                var shape = hierarchy.Levels[i];
                var registrations = Registrations.None;
                if (options.TypeResolver?.Invoke(value, shape.Type) is IDescriptorConfigurator configurator &&
                    DeclaresOwnConfigure(configurator))
                {
                    registrations = new Registrations();
                    configurator.Configure(registrations);
                }

                levels[i] = new Level(shape, registrations);
            }

            // Left out at one level, so that a base level that declares the name too does not read it.
            var leftOut = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < levels.Length; i++)
            {
                var level = levels[i];

                var properties = level.Shape.Properties;
                for (var m = 0; m < properties.Length; m++)
                {
                    var property = properties[m];
                    if (members.ContainsKey(property.Name) || leftOut.Contains(property.Name))
                        continue;

                    ReadMember(levels, i, property, hierarchy.PropertyChains[i][m], hasSetter: false, value, members, leftOut, depth);
                }

                var methods = level.Shape.Methods;
                for (var m = 0; m < methods.Length; m++)
                {
                    var method = methods[m];
                    if (members.ContainsKey(method.Name) || leftOut.Contains(method.Name))
                        continue;

                    ReadMember(levels, i, method, hierarchy.MethodChains[i][m], hierarchy.MethodHasSetter[i][m], value, members, leftOut, depth);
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

                    if (options.DeniedMembers is { Count: > 0 } denied && ListedAs(denied, level.Shape, extension.Name) is { } entry)
                    {
                        options.MemberDenied?.Invoke(entry, TypeNames.Format(level.Type) + "." + extension.Name);
                        continue;
                    }

                    members[extension.Name] = extension.Policy switch
                    {
                        MemberEvaluationPolicy.Disabled or MemberEvaluationPolicy.Unsupported => ValueNode.Denied(ValueReasons.Disabled),
                        MemberEvaluationPolicy.Deferred => ValueNode.Denied(ValueReasons.Deferred),
                        _ when IsDeterminismDenied(level.Shape, extension.Name) => ValueNode.Denied(ValueReasons.Determinism),
                        _ => Evaluate(extension.Handler!, null, null, level.Type, extension.Name, depth)
                    };
                }
            }

            if (options.MemberSkipped is { } skipped)
                ReportSkipped(hierarchy, members, leftOut, skipped);

            return ValueNode.FromObject(typeName, members);
        }

        /// <summary>
        /// Tells which members the object has and its record says nothing of. After every level, because an
        /// overload, a base class or an extension may still record the name.
        /// </summary>
        /// <remarks>
        /// One that this object does have stays unreported: a descriptor can resolve a member for one object
        /// of a type and not for the next.
        /// </remarks>
        private void ReportSkipped(Hierarchy hierarchy, Dictionary<string, ValueNode> members, HashSet<string> leftOut, Action<string> skipped)
        {
            var candidates = unreported.TryGetValue(hierarchy, out var rest) ? rest : hierarchy.Skippable;
            if (candidates.Length == 0)
                return;

            var told = 0;
            foreach (var candidate in candidates)
            {
                if (members.ContainsKey(candidate.Name) || leftOut.Contains(candidate.Name))
                    continue;

                skipped(candidate.QualifiedName);
                told++;
            }

            // Nothing is allocated for the objects after the first, which usually have nothing to tell.
            if (told == 0)
                return;

            var remaining = new List<SkippableMember>(candidates.Length - told);
            foreach (var candidate in candidates)
            {
                if (members.ContainsKey(candidate.Name) || leftOut.Contains(candidate.Name))
                    remaining.Add(candidate);
            }

            unreported[hierarchy] = remaining.ToArray();
        }

        /// <param name="levels">The object's hierarchy, most derived first.</param>
        /// <param name="index">The level that declares the member.</param>
        /// <param name="member">What reflection says about it.</param>
        /// <param name="chainIndices">The declaration chain: this level and every base level declaring the same name.</param>
        /// <param name="hasSetter">Whether the object has a public <c>SetX</c> for a method <c>GetX</c>, at any level.</param>
        /// <param name="value">The object it is read from.</param>
        private void ReadMember(Level[] levels, int index, MemberShape member, int[] chainIndices, bool hasSetter, object value,
            Dictionary<string, ValueNode> members, ISet<string> leftOut, int depth)
        {
            options.Cancellation.ThrowIfCancellationRequested();
            var name = member.Name;
            var parameters = member.Parameters;
            var levelType = levels[index].Type;
            var isDerived = member.IsMethod && options.KeptMethods is not null && !hasSetter;

            // Layer 1: global denies. Omitted, never invoked, and no descriptor can lift them.
            if (member.GloballyDenied)
            {
                Omit(levelType, name);
                return;
            }

            try
            {
                // Before layer 2: never invoked, and no marker.
                if (options.DeniedMembers is { Count: > 0 } denied)
                {
                    foreach (var i in chainIndices)
                    {
                        var level = levels[i];
                        if (ListedAs(denied, level.Shape, name) is not { } entry)
                            continue;

                        leftOut.Add(name);
                        options.MemberDenied?.Invoke(entry, TypeNames.Format(level.Type) + "." + name);
                        return;
                    }
                }

                // Before layer 2 too: an object to which the member does not apply has nothing to deny.
                if (checks is not null && ChecksOf() is { } applies && !Array.Exists(applies, c => c.Allows(value)))
                {
                    leftOut.Add(name);
                    return;
                }

                // Layer 2: a deny anywhere in the chain wins.
                Registration? decision = null;
                foreach (var i in chainIndices)
                {
                    if (!levels[i].Registrations.TryLookup(name, parameters, out var registration))
                        continue;

                    if (registration.Policy == MemberEvaluationPolicy.Disabled)
                    {
                        Deny(ValueReasons.Disabled);
                        return;
                    }

                    decision ??= registration;
                }

                foreach (var i in chainIndices)
                {
                    if (!IsDeterminismDenied(levels[i].Shape, name))
                        continue;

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

                    members[name] = chosen.Handler is { } handler
                        ? Evaluate(handler, null, null, levelType, name, depth)
                        : Evaluate(null, member, value, levelType, name, depth);
                    return;
                }

                if (isDerived && parameters.Length == 0 && member.HasReadPrefix)
                {
                    if (!IsKept())
                    {
                        LeaveOut();
                        return;
                    }
                }
            }
            catch (Exception exception) when (!IsStop(exception))
            {
                // A registration predicate or the check of whether the member applies threw.
                members[name] = Error(exception);
                return;
            }

            // Layer 4: defaults.
            if (parameters.Length > 0)
                return;

            if (member.IsMethod && !member.HasReadPrefix)
            {
                Omit(levelType, name);
                return;
            }

            members[name] = Evaluate(null, member, value, levelType, name, depth);
            return;

            bool IsKept()
            {
                foreach (var i in chainIndices)
                {
                    if (IsListed(options.KeptMethods!, levels[i].Shape, name))
                        return true;
                }

                return false;
            }

            Check[]? ChecksOf()
            {
                foreach (var i in chainIndices)
                {
                    var (qualified, full) = levels[i].Shape.NamesOf(name);
                    if (checks!.TryGetValue(name, out var found) || checks.TryGetValue(qualified, out found) ||
                        (full is not null && checks.TryGetValue(full, out found)))
                        return found;
                }

                return null;
            }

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

        private void Omit(Type level, string name) => omitted?.Add(TypeNames.Format(level) + "." + name);

        /// <summary>
        /// Reads a member through <paramref name="handler"/> when it is given, and otherwise reads
        /// <paramref name="member"/> of <paramref name="target"/> by reflection.
        /// </summary>
        private ValueNode Evaluate(Func<object?>? handler, MemberShape? member, object? target, Type level, string memberName, int depth)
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
                        result = handler is not null ? handler() : member!.Read(target!);
                    }
                    finally
                    {
                        read(level, memberName, Stopwatch.GetTimestamp() - start);
                    }
                }
                else
                {
                    result = handler is not null ? handler() : member!.Read(target!);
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

            var qualified = level.NamesOf(name);
            if (list.Contains(qualified.Short))
                return qualified.Short;
            return qualified.Full is not null && list.Contains(qualified.Full) ? qualified.Full : null;
        }
    }

    /// <summary>A member that is not read without an argument, and the name it is reported by.</summary>
    private readonly record struct SkippableMember(string Name, string QualifiedName);

    private readonly record struct Level(TypeShape Shape, Registrations Registrations)
    {
        public Type Type => Shape.Type;
    }

    /// <summary>
    /// One property or method, and what about it does not depend on the options: whether layer 1
    /// denies it and whether its name has a read prefix.
    /// </summary>
    private sealed class MemberShape
    {
        private readonly PropertyInfo? _property;
        private readonly MethodInfo? _method;

        public MemberShape(PropertyInfo property)
            : this(property.Name, property.GetIndexParameters(), property.PropertyType, isMethod: false)
        {
            _property = property;
        }

        public MemberShape(MethodInfo method)
            : this(method.Name, method.GetParameters(), method.ReturnType, isMethod: true)
        {
            _method = method;
        }

        private MemberShape(string name, ParameterInfo[] parameters, Type type, bool isMethod)
        {
            Name = name;
            Parameters = parameters;
            IsMethod = isMethod;
            GloballyDenied = type == typeof(void) || type.IsByRef || type.IsPointer || HasDeniedPrefix(name) ||
                Array.Exists(parameters, p => IsTransaction(p.ParameterType));
            HasReadPrefix = ObjectWalker.HasReadPrefix(name);
        }

        public string Name { get; }

        public ParameterInfo[] Parameters { get; }

        public bool IsMethod { get; }

        public bool GloballyDenied { get; }

        public bool HasReadPrefix { get; }

        /// <summary>The value of a parameterless member, through reflection as before: exceptions arrive wrapped.</summary>
        public object? Read(object target) => _property is not null ? _property.GetValue(target) : _method!.Invoke(target, null);
    }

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
                .Select(p => new MemberShape(p))
                .ToArray();
            Methods = type.GetMethods(MemberFlags)
                .Where(m => !m.IsSpecialName && !m.ContainsGenericParameters)
                .OrderBy(m => m.Name, StringComparer.Ordinal).ThenBy(m => Signature(m.GetParameters()), StringComparer.Ordinal)
                .Select(m => new MemberShape(m))
                .ToArray();
            foreach (var member in type.GetMembers(MemberFlags))
                QualifiedNames[member.Name] = Qualify(type, member.Name);
        }

        public Type Type { get; }

        /// <summary>Those with a public getter.</summary>
        public MemberShape[] Properties { get; }

        public MemberShape[] Methods { get; }

        /// <summary>Every public instance member the type declares, with the names a deny list may use for it.</summary>
        public Dictionary<string, (string Short, string? Full)> QualifiedNames { get; } = new(StringComparer.Ordinal);

        public static TypeShape Of(Type type) => Known.GetOrAdd(type, static t => new TypeShape(t));

        /// <summary>The names a list may use for a member. An extension's is not among the type's own.</summary>
        public (string Short, string? Full) NamesOf(string name) =>
            QualifiedNames.TryGetValue(name, out var names) ? names : Qualify(Type, name);

        private static (string Short, string? Full) Qualify(Type type, string name) =>
            (type.Name + "." + name, type.FullName is { } fullName ? fullName + "." + name : null);
    }

    /// <summary>
    /// The levels of one runtime type and what follows from them alone, so that an object of the
    /// type does not work it out again: its formatted name, each member's declaration chain,
    /// whether a method <c>GetX</c> has a <c>SetX</c> at any level, and the members that need an argument.
    /// </summary>
    private sealed class Hierarchy
    {
        private static readonly ConcurrentDictionary<Type, Hierarchy> Known = new();

        private Hierarchy(Type runtimeType)
        {
            TypeName = TypeNames.Format(runtimeType);
            IsEnumerator = typeof(IEnumerator).IsAssignableFrom(runtimeType);

            var levels = new List<TypeShape>();
            for (var type = runtimeType; type is not null && !IsUnwalkedBase(type); type = type.BaseType)
                levels.Add(TypeShape.Of(type));
            Levels = levels.ToArray();

            PropertyChains = new int[Levels.Length][][];
            MethodChains = new int[Levels.Length][][];
            MethodHasSetter = new bool[Levels.Length][];
            for (var i = 0; i < Levels.Length; i++)
            {
                PropertyChains[i] = Levels[i].Properties.Select(p => Chain(i, p.Name)).ToArray();
                MethodChains[i] = Levels[i].Methods.Select(m => Chain(i, m.Name)).ToArray();
                MethodHasSetter[i] = Levels[i].Methods.Select(m => HasSetter(m.Name)).ToArray();
            }

            var names = new HashSet<string>(StringComparer.Ordinal);
            Skippable = Levels
                .SelectMany(level => level.Properties.Concat(level.Methods), (level, member) => (level.Type, Member: member))
                .Where(m => m.Member.Parameters.Length > 0 && !m.Member.GloballyDenied &&
                            (!m.Member.IsMethod || m.Member.HasReadPrefix) && names.Add(m.Member.Name))
                .Select(m => new SkippableMember(m.Member.Name, TypeNames.Format(m.Type) + "." + m.Member.Name))
                .ToArray();
        }

        public string TypeName { get; }

        public bool IsEnumerator { get; }

        /// <summary>Most derived first; <c>object</c>, <c>ValueType</c> and <c>Enum</c> left out.</summary>
        public TypeShape[] Levels { get; }

        /// <summary>Per level and property: the indices of the level and of every base level declaring the same name.</summary>
        public int[][][] PropertyChains { get; }

        /// <summary>Per level and method: as <see cref="PropertyChains"/>.</summary>
        public int[][][] MethodChains { get; }

        public bool[][] MethodHasSetter { get; }

        /// <summary>The members that need an argument and otherwise would be read, each name once, at its most derived level.</summary>
        public SkippableMember[] Skippable { get; }

        public static Hierarchy Of(Type type) => Known.GetOrAdd(type, static t => new Hierarchy(t));

        private int[] Chain(int index, string name)
        {
            var chain = new List<int>();
            for (var i = index; i < Levels.Length; i++)
            {
                if (i == index || Levels[i].QualifiedNames.ContainsKey(name))
                    chain.Add(i);
            }

            return chain.ToArray();
        }

        private bool HasSetter(string name) =>
            name.StartsWith("Get", StringComparison.Ordinal) && name.Length > 3 &&
            Array.Exists(Levels, level => level.QualifiedNames.ContainsKey("Set" + name.Substring(3)));
    }

    private readonly record struct MapEntry(string Key, string KeyType, ValueNode Value);

    /// <summary>A map of values that a descriptor made itself. No budget cuts it; a repeated key gets a suffix, as in any map.</summary>
    public static ValueNode MapOf(IEnumerable<KeyValuePair<string, ValueNode>> entries) =>
        BuildMap(entries.Select(e => new MapEntry(e.Key, "", e.Value)));

    /// <summary>A list, without an order of its own, of values that a descriptor made itself. No budget cuts it.</summary>
    public static ValueNode UnorderedListOf(IEnumerable<ValueNode> items) =>
        ValueNode.FromList(SortByCanonicalText(items.ToList()), ordered: false);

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
        /// <summary>A level without a descriptor of its own. Never configured.</summary>
        public static readonly Registrations None = new();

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
