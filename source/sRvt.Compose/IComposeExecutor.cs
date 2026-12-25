using System;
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
/// <param name="Duplicated">
/// True when it was made by duplicating another object. It then has values of that one, and those
/// that the source does not have are reported as differences.
/// </param>
public sealed record CreatedObject(string TargetId, IReadOnlyDictionary<string, string>? Companions = null, bool Duplicated = false);

/// <summary>Work that is kept or undone as one.</summary>
public interface IComposeScope
{
    /// <summary>
    /// Keep the work, unless an enclosing scope is rolled back. If this throws, the work must already
    /// be undone; if it could not be, throw <see cref="ComposeUndoException"/>.
    /// </summary>
    void Commit();

    /// <exception cref="ComposeUndoException">The work could not be undone.</exception>
    void RollBack();
}

/// <summary>
/// Work that failed could not be undone, so the state of the target is unknown. It is never reported
/// as the failure of one object: it leaves <see cref="Composer"/>, and no result is returned.
/// </summary>
public sealed class ComposeUndoException : Exception
{
    public ComposeUndoException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>The work on one object.</summary>
public interface IObjectScope : IComposeScope
{
    /// <summary>
    /// What the target warned about when the work was committed; asked for only after
    /// <see cref="IComposeScope.Commit"/>. An error is not a warning: it makes the commit throw.
    /// </summary>
    IReadOnlyList<string> Warnings { get; }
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
/// Then the run is committed. An object is configured after the new and updated objects it refers to,
/// because they can change what its values mean: a level's elevation is measured from a base that its
/// type sets. In a cycle that cannot hold for all, so the objects that came too early are configured
/// once more at the end.
/// </para>
/// <para>
/// <b>Undoing one object after the create phase.</b> Revit's scopes only nest. Once an object's
/// scope is committed, nothing but the enclosing scope can undo it. So when configuring a new object
/// throws, the rest of the pass is finished to find any other failures, the whole run is rolled
/// back, and a new run starts without the objects that failed or that need them to be created. The
/// same is done when any failure leaves behind a dependency that nothing else pulls in. An object
/// that could not be created in the undone pass is tried again if another could not be configured,
/// because that one may have been in its way, for instance by its name. In the end the document is
/// as if the failed objects had never been asked for, apart from the limits for graphics styles
/// below and one exception: a reference to an object whose copy failed is left unmet, and does not
/// point at the original. Deleting the object instead was
/// rejected: in Revit that also deletes what depends on it and changes what refers to it, so
/// finished objects could change unnoticed. The cost is another pass, only after such a failure.
/// Expect <see cref="BeginRun"/> more than once, and new ids each time. Every further pass leaves
/// out at least one more object, so the passes end.
/// </para>
/// <para>
/// <b>A graphics style goes where its category goes.</b> If the run creates the category, the style
/// is the new one; otherwise it is resolved by itself. It exists because its category does, so if
/// configuring it throws, only that is undone, and it is reported as created with differences. If
/// the caller maps the style, the mapping stands, and the result does not mention the new style
/// that Revit makes all the same.
/// </para>
/// <para>
/// <b>Limits of this rule.</b> It is applied once, before the run. So when a category cannot be
/// created, references to its styles are left unmet, even to a style that the earlier table would
/// have found; and a style that is in use keeps its new category in the run even if the object that
/// pulled the category in fails. A category that only a chosen style pulls in is not updated when that
/// style fails.
/// </para>
/// <para>
/// <b>Exceptions.</b> What <see cref="Create"/>, <see cref="Configure"/>, <see cref="ReadBack"/> and
/// <see cref="IComposeScope.Commit"/> throw is reported for the object, or for the run. Anything
/// thrown by <see cref="BeginRun"/>, <see cref="BeginObject"/>, <see cref="IComposeScope.RollBack"/>,
/// <see cref="Target"/> or <see cref="NamesInUse"/> leaves <see cref="Composer"/>, and no result is
/// returned. So does a <see cref="ComposeUndoException"/> from anywhere. Composer first tries to
/// roll back an open run; if that fails too, the run stays open and the document is in an unknown state.
/// </para>
/// <para>
/// In Revit, <c>sRvt.Compose.Revit</c> makes a run a <c>TransactionGroup</c> and each object's work a
/// <c>Transaction</c>: Revit reports failures only when a transaction is committed, so with a
/// <c>SubTransaction</c> for each object they could not be told apart by object.
/// </para>
/// </remarks>
public interface IComposeExecutor
{
    /// <summary>The objects the target has before the run.</summary>
    ITargetIndex Target { get; }

    /// <summary>The names a new object of this class could clash with; needed to create a copy.</summary>
    IEnumerable<string> NamesInUse(string className);

    IComposeScope BeginRun();

    IObjectScope BeginObject(string sourceKey);

    /// <summary>
    /// Make the object from what its creation method needs, give it its name, and nothing more. The
    /// name cannot wait: Revit numbers new objects itself, and could give one the name that another
    /// is to have. The members in
    /// <see cref="SupportRow.ConstructionMembers"/> have their targets; others may not yet.
    /// </summary>
    CreatedObject Create(ComposeStep step);

    /// <summary>
    /// Set everything else. Skip a value that cannot be set, because the read-back reports it.
    /// Throw only when the object must not be kept. It can be called twice for one object, so leave
    /// alone what is already right.
    /// </summary>
    void Configure(ComposeStep step, string targetId);

    /// <summary>The object as a capture of the target would record it, with any pending changes applied first.</summary>
    Node ReadBack(string targetId);
}
