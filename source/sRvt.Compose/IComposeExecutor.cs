using System.Collections.Generic;
using sRvt.Identity;

namespace sRvt.Compose;

/// <summary>One object to create or configure.</summary>
/// <param name="SourceKey">Its key in the source capture.</param>
/// <param name="Source">The captured node as it is. Its references are source keys: never write them to the target.</param>
/// <param name="Node">
/// The values to write. Every reference is a target id or a built-in name. A value that must not
/// be written is <c>denied</c>: a reference with no target yet, a raw element id or a workset id.
/// Use <see cref="sRvt.Node.Name"/> for the name; for a copy it differs from the captured one, which
/// a parameter may still hold.
/// </param>
public sealed record ComposeStep(string SourceKey, Node Source, Node Node);

/// <param name="TargetId">The new object's id.</param>
/// <param name="Companions">
/// Source key to target id of the objects Revit made along with it. A new line style must give the
/// graphics styles that <see cref="ComposeStep.Source"/> refers to in <c>GetGraphicsStyle</c>.
/// </param>
public sealed record CreatedObject(string TargetId, IReadOnlyDictionary<string, string>? Companions = null);

/// <summary>Work that is kept or undone as one.</summary>
public interface IComposeScope
{
    /// <summary>Keep the work, unless an enclosing scope is rolled back. If this throws, the work must already be undone.</summary>
    void Commit();

    void RollBack();
}

/// <summary>The target document: <see cref="Composer"/> decides what happens, and this does it.</summary>
/// <remarks>
/// <para>
/// A target id is the key a capture of the target would give the object, so that
/// <see cref="ReadBack"/>, <see cref="Target"/> and the remap table agree.
/// </para>
/// <para>
/// <b>Order of calls.</b> <see cref="Target"/> and <see cref="NamesInUse"/> are asked only before
/// the first <see cref="BeginRun"/>. In a run, every object is created, then every object is
/// configured, each in its own <see cref="BeginObject"/> scope, then every object is read back.
/// Then the run is committed.
/// </para>
/// <para>
/// <b>Undoing one object after the create phase.</b> Revit's scopes only nest. Once an object's
/// scope is committed, nothing but the enclosing scope can undo it. So when configuring a new object
/// throws, the rest of the pass is finished to find any other failures, the whole run is rolled
/// back, and a new run starts without the objects that failed or that need them to be created. The
/// same is done when any failure leaves behind a dependency that nothing else pulls in. The document
/// then is what it would have been had they never been asked for. Deleting the object instead was
/// rejected: in Revit that also deletes what depends on it and changes what refers to it, so
/// finished objects could change unnoticed. The cost is another pass, only after such a failure.
/// Expect <see cref="BeginRun"/> more than once, and new ids each time. Every further pass leaves
/// out at least one more object, so the passes end.
/// </para>
/// <para>
/// In Revit, a run can be a <c>TransactionGroup</c> with a <c>Transaction</c> for each object, or a
/// <c>Transaction</c> with a <c>SubTransaction</c> for each. Neither has been tried.
/// </para>
/// </remarks>
public interface IComposeExecutor
{
    /// <summary>The objects the target has before the run.</summary>
    ITargetIndex Target { get; }

    /// <summary>The names a new object of this class could clash with; needed to create a copy.</summary>
    IEnumerable<string> NamesInUse(string className);

    IComposeScope BeginRun();

    IComposeScope BeginObject(string sourceKey);

    /// <summary>
    /// Make the object from what its creation method needs, and nothing more. The members in
    /// <see cref="SupportRow.ConstructionMembers"/> have their targets; others may not yet.
    /// </summary>
    CreatedObject Create(ComposeStep step);

    /// <summary>
    /// Set everything else. Skip a value that cannot be set, because the read-back reports it.
    /// Throw only when the object must not be kept.
    /// </summary>
    void Configure(ComposeStep step, string targetId);

    /// <summary>The object as a capture of the target would record it, with any pending changes applied first.</summary>
    Node ReadBack(string targetId);
}
