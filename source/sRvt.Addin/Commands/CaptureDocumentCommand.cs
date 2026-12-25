using Autodesk.Revit.Attributes;
using Nice3point.Revit.Toolkit.External;

namespace sRvt.Addin.Commands;

/// <summary>
/// Capture the active document to canonical JSON, whatever kind of document it is: a family is
/// written as <c>&lt;name&gt;.family.json</c> and read back and diffed against what was captured;
/// a project is written as a <c>&lt;name&gt;.project.json</c> capture (<c>kind: "project"</c>).
/// With no document open it asks for a folder and does the same for each file in it (<see cref="FolderCaptureRunner"/>).
/// </summary>
/// <remarks>
/// <para>
/// For a family the round trip is the point. Writing a file only proves <c>sRvt.Model</c> loaded;
/// reading it back and comparing exercises the serializer, both legacy readers and
/// <c>sRvt.Compare</c> — so a successful run is evidence that <b>both</b> shared assemblies
/// resolved and executed inside Revit's AppDomain, which is the one thing this repository's headless
/// tests cannot establish. The report also names the folder each assembly loaded from, because
/// "they loaded" and "ours loaded" are different claims on net48.
/// </para>
/// <para>
/// This class is the ribbon shell only. <see cref="CaptureRunner"/> owns the dispatch, the save
/// dialog and the report dialog; the family work itself lives in <see cref="SerializeRunner"/> so
/// the unattended path (<see cref="Dev.SerializeHeadlessCommand"/>) cannot drift from this one.
/// Replaces the family-only Serialize Family command.
/// </para>
/// <para>
/// Read-only: <see cref="TransactionMode.Manual"/> is declared because Revit requires a mode, not
/// because a transaction is opened. Nothing here modifies the document.
/// </para>
/// </remarks>
[Transaction(TransactionMode.Manual)]
public class CaptureDocumentCommand : ExternalCommand
{
    public override void Execute() => CaptureRunner.Run(Application);
}
