using System;
using System.Collections.Generic;
using System.Linq;
using sRvt.Identity;

namespace sRvt.Compose;

/// <summary>Which objects of a capture to compose, and how.</summary>
public sealed class ComposeRequest
{
    /// <param name="source">The capture to compose from.</param>
    /// <param name="keys">The node keys of the chosen objects. There is no way to ask for all of them.</param>
    /// <exception cref="ArgumentException">No key was chosen, or one is empty.</exception>
    public ComposeRequest(DocumentCapture source, IEnumerable<string> keys)
    {
        Source = source ?? throw new ArgumentNullException(nameof(source));
        if (keys is null) throw new ArgumentNullException(nameof(keys));

        Keys = keys.Distinct(StringComparer.Ordinal).OrderBy(k => k, StringComparer.Ordinal).ToList();
        if (Keys.Count == 0) throw new ArgumentException("Choose at least one object to compose.", nameof(keys));
        if (Keys.Any(string.IsNullOrEmpty)) throw new ArgumentException("A chosen key is empty.", nameof(keys));
    }

    public DocumentCapture Source { get; }

    /// <summary>The chosen keys, without repeats, in ordinal order.</summary>
    public IReadOnlyList<string> Keys { get; }

    /// <summary>
    /// What to do with a chosen object the target already has. It does not apply to dependencies:
    /// one that the target has is pointed at and left alone, unless
    /// <see cref="PolicyOverrides"/> names it.
    /// </summary>
    public MatchPolicy Policy { get; set; } = MatchPolicy.Reuse;

    /// <summary>Source node key to policy, for a chosen object or a dependency.</summary>
    public Dictionary<string, MatchPolicy> PolicyOverrides { get; } = new(StringComparer.Ordinal);

    /// <summary>Source node key to target id, where the caller knows the answer.</summary>
    public Dictionary<string, string> Mapping { get; } = new(StringComparer.Ordinal);

    /// <summary><see cref="ComposeResult.Remap"/> of the last run from the same source into the same target.</summary>
    public RemapTable? Earlier { get; set; }

    /// <summary>
    /// Whether to create what a chosen object refers to when the target has no match for it, and what
    /// that refers to in turn. Otherwise the reference is left unmet and reported, and an object that
    /// cannot be created without it is not. A dependency that <see cref="PolicyOverrides"/> names is
    /// created either way, as is the category of a chosen graphics style.
    /// </summary>
    public bool CreateDependencies { get; set; }

    /// <summary>
    /// When true, one <see cref="ComposeOutcome.NotCreated"/> entry undoes the whole run. An object
    /// created with differences is not a failure.
    /// </summary>
    public bool AllOrNothing { get; set; }
}
