// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Linq;

namespace sRvt.Identity;

public enum ResolutionOutcome
{
    /// <summary>One target. Read <see cref="Resolution.SourceDuplicates"/>: other source objects may share it.</summary>
    Matched,

    None,

    /// <summary>
    /// The caller must choose; the resolver never does. Either several objects have the key, or
    /// several source objects share one that leaves out their names, or an object of the same class
    /// and name may be the one but the source or the target object could not be identified. So even a
    /// single candidate is not certain.
    /// </summary>
    Ambiguous
}

/// <summary>The step that decided a match, in the order they are tried.</summary>
public enum MatchedBy
{
    CallerMapping,
    EarlierRemap,
    BuiltIn,
    LogicalKey
}

/// <summary>What a source object resolved to.</summary>
/// <param name="Outcome">Whether there is one target, none, or a choice to make.</param>
/// <param name="MatchedBy">Set only for a match.</param>
/// <param name="TargetId">Set only for a match.</param>
/// <param name="Candidates">Every object that is or may be the target, in ordinal order.</param>
/// <param name="SourceDuplicates">
/// The other source objects with the same key, in ordinal order, whatever decided this result. The
/// key alone cannot tell them apart: unless the caller's mapping or an earlier entry does, they all
/// become one target object, or are each created under the same name.
/// </param>
/// <param name="Reason">Why the result is not a plain match of one object to one; null when it is.</param>
public sealed record Resolution(
    ResolutionOutcome Outcome,
    MatchedBy? MatchedBy,
    string? TargetId,
    IReadOnlyList<string> Candidates,
    IReadOnlyList<string> SourceDuplicates,
    string? Reason);

/// <summary>Matches source objects to objects in a target document.</summary>
/// <remarks>
/// <para>In order: the caller's mapping, an earlier remap entry, built-in, logical key.</para>
/// <para>
/// A caller's mapping to a target that does not exist is <see cref="ResolutionOutcome.None"/>, not a
/// reason to look further: the caller asked for that object. An earlier entry whose target is gone
/// is skipped, because the object was probably deleted since. Record each run in a new
/// <see cref="RemapTable"/>, so that replacing such an entry is not a conflict. An entry that
/// <see cref="IsStable"/> refuses is skipped too, and the reason says so.
/// </para>
/// <para>
/// A built-in resolves to itself without asking the target. Whether the target's Revit release
/// has that member is not known here.
/// </para>
/// <para>
/// What the target answers to a search is kept, because many source objects can ask the same. So make a
/// new resolver after the target changed, and do not use one from several threads at once.
/// </para>
/// </remarks>
public sealed class KeyResolver
{
    private readonly CaptureKeyIndex _source;
    private readonly ITargetIndex _target;
    private readonly IReadOnlyDictionary<string, string>? _callerMapping;
    private readonly RemapTable? _earlier;
    private readonly Dictionary<LogicalKey, IReadOnlyList<string>> _found = new();
    private readonly Dictionary<(string Class, string Name), IReadOnlyList<string>> _unidentified = new();
    private readonly Dictionary<(string Class, string Name), IReadOnlyList<string>> _identified = new();

    /// <summary>By the two lists themselves, which are the kept ones above.</summary>
    private readonly Dictionary<(IReadOnlyList<string>, IReadOnlyList<string>), IReadOnlyList<string>> _unions = new();

    /// <param name="source">The capture the objects come from.</param>
    /// <param name="target">The objects to match against.</param>
    /// <param name="callerMapping">Source node key to target id.</param>
    /// <param name="earlier">The table an earlier run returned for the same source document.</param>
    public KeyResolver(
        CaptureKeyIndex source,
        ITargetIndex target,
        IReadOnlyDictionary<string, string>? callerMapping = null,
        RemapTable? earlier = null)
    {
        _source = source ?? throw new ArgumentNullException(nameof(source));
        _target = target ?? throw new ArgumentNullException(nameof(target));
        _callerMapping = callerMapping;
        _earlier = earlier;
    }

    /// <summary>
    /// Whether an entry of an earlier table still means the same two objects. Not when a name in either
    /// key was redacted: those keys are numbered anew each time a capture is redacted.
    /// </summary>
    public bool IsStable(string sourceKey, string targetId) =>
        !_source.IsRenumbered(sourceKey) && (_target as CaptureKeyIndex)?.IsRenumbered(targetId) != true;

    /// <param name="sourceKey">A node key of the source capture, or any <c>ref</c> in it.</param>
    public Resolution Resolve(string sourceKey)
    {
        var resolution = ResolveNow(sourceKey, out var refused);
        if (!refused) return resolution;

        const string note = "an entry of the earlier table was not used, because redaction numbers keys without a name anew";
        return resolution with { Reason = resolution.Reason is null ? note : resolution.Reason + "; " + note };
    }

    /// <param name="refused">Whether an earlier entry was there and could not be relied on.</param>
    private Resolution ResolveNow(string sourceKey, out bool refused)
    {
        refused = false;
        var (key, fallbackReason) = _source.KeyOf(sourceKey);
        var duplicates = _source.FindOthers(key, sourceKey);

        if (_callerMapping is not null && _callerMapping.TryGetValue(sourceKey, out var mapped))
        {
            return Exists(mapped)
                ? Match(MatchedBy.CallerMapping, mapped, duplicates)
                : None($"the caller maps it to '{mapped}', which the target does not have", duplicates);
        }

        if (_earlier is not null && _earlier.TryGet(sourceKey, out var recorded) && Exists(recorded))
        {
            if (IsStable(sourceKey, recorded!))
                return Match(MatchedBy.EarlierRemap, recorded!, duplicates);
            refused = true;
        }

        if (key.Kind == LogicalKeyKind.BuiltIn)
            return Match(MatchedBy.BuiltIn, sourceKey, duplicates);

        // A UniqueId from an unnamed document could belong to any document.
        var found = key.HasSourceDocument ? Kept(_found, key, _target.Find) : Array.Empty<string>();
        if (key.Kind == LogicalKeyKind.Instance && found.Count == 0)
            return ResolveUnidentified(sourceKey, fallbackReason, duplicates);

        var unidentified = key.Kind == LogicalKeyKind.Instance ? Array.Empty<string>() : Unidentified(sourceKey);
        var shared = key.LeavesOutName && duplicates.Count > 0;
        if (found.Count == 1 && unidentified.Count == 0 && !shared)
            return Match(MatchedBy.LogicalKey, found[0], duplicates);

        if (found.Count == 0 && unidentified.Count == 0)
        {
            // Only a capture can have lost names. A document still has them.
            var redacted = (_target as CaptureKeyIndex)?.RedactedOfClass(_source.NodeAt(sourceKey)?.Class) ?? 0;
            return None($"the target has nothing with key {key}"
                + (redacted == 0 ? "" : $", but {redacted} of the same class lost a name to redaction and could be it"), duplicates);
        }

        var reason = $"{found.Count} objects in the target have key {key}";
        if (unidentified.Count > 0)
            reason += $", and {unidentified.Count} of the same class and name could not be identified";
        if (shared)
            reason += "; the key leaves out the name, so it does not tell the source objects apart";
        return new Resolution(ResolutionOutcome.Ambiguous, null, null, Union(found, unidentified), duplicates,
            WithDuplicates(reason, duplicates));
    }

    /// <summary>
    /// For a source object with no logical key. Creating it beside an object of its class and name
    /// could make a duplicate, so that is the caller's choice. Two unidentified objects are
    /// compared only for a class in <see cref="KeyRules"/>: elsewhere a shared name means nothing,
    /// as for two placed walls.
    /// </summary>
    private Resolution ResolveUnidentified(string sourceKey, string? why, IReadOnlyList<string> duplicates)
    {
        IReadOnlyList<string> candidates = Array.Empty<string>();
        if (why != CaptureKeyIndex.NotATemplate)
        {
            candidates = Named(sourceKey, _identified, _target.FindIdentified);
            if (_source.NodeAt(sourceKey)?.Class is { } className && KeyRules.ByClass.ContainsKey(className))
                candidates = Union(candidates, Unidentified(sourceKey));
        }

        return candidates.Count == 0
            ? None($"it can only be matched inside its own document: {why}", duplicates)
            : new Resolution(ResolutionOutcome.Ambiguous, null, null, candidates, duplicates,
                WithDuplicates($"{candidates.Count} objects in the target have its class and name, but it could not be identified: {why}", duplicates));
    }

    private IReadOnlyList<string> Unidentified(string sourceKey) => Named(sourceKey, _unidentified, _target.FindUnidentified);

    private IReadOnlyList<string> Named(
        string sourceKey,
        Dictionary<(string Class, string Name), IReadOnlyList<string>> kept,
        Func<string, string, IReadOnlyList<string>> find) =>
        _source.NodeAt(sourceKey) is { } node && !string.IsNullOrEmpty(node.Class) && !string.IsNullOrEmpty(node.Name)
            ? Kept(kept, (Class: node.Class!, Name: node.Name!), k => find(k.Class, k.Name))
            : Array.Empty<string>();

    private static IReadOnlyList<string> Kept<TKey>(
        Dictionary<TKey, IReadOnlyList<string>> kept, TKey key, Func<TKey, IReadOnlyList<string>> find)
        where TKey : notnull
    {
        if (!kept.TryGetValue(key, out var ids))
            kept[key] = ids = Sorted(find(key));
        return ids;
    }

    /// <param name="a">One of the kept lists.</param>
    /// <param name="b">Another.</param>
    private IReadOnlyList<string> Union(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        if (a.Count == 0) return b;
        if (b.Count == 0) return a;
        if (!_unions.TryGetValue((a, b), out var union))
            _unions[(a, b)] = union = Sorted(a.Concat(b));
        return union;
    }

    private bool Exists(string? targetId) =>
        !string.IsNullOrEmpty(targetId) && (BuiltInRefs.IsBuiltIn(targetId) || _target.Contains(targetId!));

    /// <summary>Read-only, because many results share it.</summary>
    private static IReadOnlyList<string> Sorted(IEnumerable<string> ids) =>
        ids.Distinct(StringComparer.Ordinal).OrderBy(id => id, StringComparer.Ordinal).ToList().AsReadOnly();

    private static Resolution Match(MatchedBy by, string targetId, IReadOnlyList<string> duplicates) =>
        new(ResolutionOutcome.Matched, by, targetId, new[] { targetId }, duplicates, WithDuplicates(null, duplicates));

    private static Resolution None(string reason, IReadOnlyList<string> duplicates) =>
        new(ResolutionOutcome.None, null, null, Array.Empty<string>(), duplicates, WithDuplicates(reason, duplicates));

    private static string? WithDuplicates(string? reason, IReadOnlyList<string> duplicates)
    {
        if (duplicates.Count == 0) return reason;

        var note = $"{duplicates.Count} other source objects have the same key";
        return reason is null ? note : reason + "; " + note;
    }
}
