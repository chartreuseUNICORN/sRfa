// Revit-FREE, like every file in this assembly (see FamilyModel.cs).
using System;
using System.Collections.Generic;
using System.Globalization;

namespace sRvt.Identity;

/// <summary>What to do with an object the target already has.</summary>
public enum MatchPolicy
{
    /// <summary>Point at the existing object and leave it as it is.</summary>
    Reuse,

    /// <summary>Point at the existing object and apply the captured values to it.</summary>
    Update,

    /// <summary>Leave the existing object alone and create another under a free name.</summary>
    CreateCopy
}

public enum MatchAction
{
    Reuse,
    Update,

    /// <summary>Create the object; nothing in the target matched.</summary>
    Create,

    /// <summary>Create the object under <see cref="MatchDecision.NewName"/>.</summary>
    CreateCopy,

    /// <summary>The match is ambiguous; ask the caller which candidate it is, if any.</summary>
    AskCaller
}

/// <summary>
/// What Compose should do with one object. Nothing is created here. <see cref="TargetId"/> is set
/// for reuse and update, <see cref="NewName"/> for a copy.
/// </summary>
public sealed record MatchDecision(MatchAction Action, string? TargetId = null, string? NewName = null);

public static class MatchPolicies
{
    /// <summary>Apply <paramref name="policy"/> to <paramref name="resolution"/>.</summary>
    /// <param name="resolution">What the object resolved to.</param>
    /// <param name="policy">The policy for an existing match.</param>
    /// <param name="name">The source object's name; needed only to create a copy.</param>
    /// <param name="existingNames">Names already taken in the target, including those created in this run.</param>
    /// <remarks>
    /// Only a match by logical key is copied. <see cref="MatchPolicy.CreateCopy"/> reuses any other
    /// match: the caller chose that target, an earlier run already made it (copying again would
    /// add one object per run), or it is built-in and cannot be created.
    /// </remarks>
    public static MatchDecision Decide(
        Resolution resolution,
        MatchPolicy policy = MatchPolicy.Reuse,
        string? name = null,
        IEnumerable<string>? existingNames = null)
    {
        if (resolution is null) throw new ArgumentNullException(nameof(resolution));

        if (resolution.Outcome == ResolutionOutcome.None)
            return new MatchDecision(MatchAction.Create);
        if (resolution.Outcome == ResolutionOutcome.Ambiguous)
            return new MatchDecision(MatchAction.AskCaller);
        if (policy == MatchPolicy.Update)
            return new MatchDecision(MatchAction.Update, resolution.TargetId);
        if (policy == MatchPolicy.Reuse || resolution.MatchedBy != MatchedBy.LogicalKey)
            return new MatchDecision(MatchAction.Reuse, resolution.TargetId);

        if (string.IsNullOrEmpty(name))
            throw new ArgumentException("Creating a copy needs the source object's name.", nameof(name));
        if (existingNames is null)
            throw new ArgumentNullException(nameof(existingNames), "Creating a copy needs the names already in use.");

        return new MatchDecision(MatchAction.CreateCopy, NewName: FreeName(name!, existingNames));
    }

    /// <summary>
    /// <paramref name="name"/> if it is free, else <c>name (n)</c> with the smallest free n from 2.
    /// Names differing only by case count as taken: an unneeded suffix is harmless, a rejected name
    /// is not.
    /// </summary>
    /// <param name="name">The wanted name.</param>
    /// <param name="existingNames">
    /// The names in use. For many calls, pass one <see cref="HashSet{T}"/> that compares with
    /// <see cref="StringComparer.OrdinalIgnoreCase"/>: any other collection is copied on every call.
    /// </param>
    public static string FreeName(string name, IEnumerable<string> existingNames)
    {
        if (string.IsNullOrEmpty(name)) throw new ArgumentException("A name is required.", nameof(name));
        if (existingNames is null) throw new ArgumentNullException(nameof(existingNames));

        var taken = existingNames is HashSet<string> set && set.Comparer.Equals(StringComparer.OrdinalIgnoreCase)
            ? set
            : new HashSet<string>(existingNames, StringComparer.OrdinalIgnoreCase);
        var candidate = name;
        for (var n = 2; taken.Contains(candidate); n++)
            candidate = name + " (" + n.ToString(CultureInfo.InvariantCulture) + ")";

        return candidate;
    }
}
