using System.Collections.Generic;
using sRvt.Identity;

namespace sRvt.Compose;

public enum ComposeOutcome
{
    /// <summary>
    /// Created, and every captured value that could be checked reads back the same. The values in
    /// <see cref="SupportRow.NotComparable"/> are neither written nor checked.
    /// </summary>
    Created,

    /// <summary>Created, but see <see cref="ComposeEntry.Differences"/>, <see cref="ComposeEntry.UnmetReferences"/> and <see cref="ComposeEntry.Reason"/>.</summary>
    CreatedWithDifferences,

    /// <summary>The target already had it, and it was left alone.</summary>
    Reused,

    /// <summary>The target already had it, and the captured values were applied. It may have differences too.</summary>
    Updated,

    /// <summary>
    /// What was asked for was not done. <see cref="ComposeEntry.TargetId"/> is set when the target
    /// has the object but it could not be updated, never when a copy of it was asked for.
    /// </summary>
    NotCreated
}

/// <summary>A value that does not read back as captured.</summary>
/// <param name="Path">Where it is in the node, e.g. <c>members['Elevation']</c>.</param>
/// <param name="Expected">
/// The captured value, with references as target ids; null when there is none, as for a value that a
/// duplicated object kept from the one it was made from.
/// </param>
/// <param name="Actual">The value in the target; null when there is none.</param>
public sealed record ValueDifference(string Path, string? Expected, string? Actual);

/// <summary>A reference that has nothing to point at in the target.</summary>
/// <param name="Path">Where it is in the source node.</param>
/// <param name="SourceKey">What it refers to, or the number of a raw element id.</param>
/// <param name="Candidates">The target objects to choose from when the match is ambiguous.</param>
public sealed record UnmetReference(string Path, string SourceKey, string Reason, IReadOnlyList<string> Candidates);

/// <summary>What became of one object.</summary>
/// <param name="Chosen">False for a dependency that had to be created.</param>
/// <param name="Limitations">What is never restored for this kind of object.</param>
/// <param name="Candidates">The target objects to choose from when the match is ambiguous.</param>
/// <param name="Warnings">What the target warned about. A warning alone does not change the outcome.</param>
public sealed record ComposeEntry(
    string SourceKey,
    string? Class,
    string? Name,
    bool Chosen,
    ComposeOutcome Outcome,
    string? TargetId,
    IReadOnlyList<string> Limitations,
    IReadOnlyList<ValueDifference> Differences,
    IReadOnlyList<UnmetReference> UnmetReferences,
    IReadOnlyList<string> Candidates,
    string? Reason,
    IReadOnlyList<string> Warnings);

/// <param name="Entries">
/// One entry for each chosen key and for each dependency that had to be created or that a policy
/// override names, in ordinal order of source key. A dependency the target already had is only in
/// <paramref name="Remap"/>, and one that could not be had is in
/// <see cref="ComposeEntry.UnmetReferences"/> of whatever refers to it.
/// </param>
/// <param name="Remap">
/// Pass it to the next run as <see cref="ComposeRequest.Earlier"/>. It also keeps the entries of
/// this run's earlier table whose objects still exist.
/// </param>
/// <param name="RolledBack">True when the whole run was undone.</param>
public sealed record ComposeResult(IReadOnlyList<ComposeEntry> Entries, RemapTable Remap, bool RolledBack);
