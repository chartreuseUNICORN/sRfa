using Autodesk.Revit.DB;
using sRvt.Compose;
using sRvt.Compose.Revit;
using WinForms = System.Windows.Forms;
using TaskDialog = Autodesk.Revit.UI.TaskDialog;

namespace sRvt.Addin;

/// <summary>Creates chosen elements of a project capture in the open project: <see cref="ComposeFlow"/> with Revit and the dialogs.</summary>
internal static class ComposeRunner
{
    /// <summary>Call it with no transaction open.</summary>
    public static void Run(Document document)
    {
        if (document.IsReadOnly)
        {
            Show("The document is read-only", "Nothing can be created in it.");
            return;
        }

        new ComposeFlow(AskFile, Read, ComposePickerDialog.Ask, request => Waiting(() => Composer.Compose(request, new DocumentExecutor(document))), Show).Run();
    }

    private static string? AskFile()
    {
        using var dialog = new WinForms.OpenFileDialog
        {
            Title = "Choose a project capture",
            Filter = "Project capture (*.project.zip, *.project.json, *.project.json.gz)|*.project.zip;*.project.json;*.project.json.gz|All files (*.*)|*.*",
            CheckFileExists = true
        };
        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.FileName : null;
    }

    private static DocumentCapture Read(string path) => Waiting(() => ComposeSource.Read(path));

    private static T Waiting<T>(System.Func<T> work)
    {
        WinForms.Cursor? before = WinForms.Cursor.Current;
        WinForms.Cursor.Current = WinForms.Cursors.WaitCursor;
        try
        {
            return work();
        }
        finally
        {
            WinForms.Cursor.Current = before;
        }
    }

    private static void Show(string instruction, string content) =>
        new TaskDialog("sRvt") { MainInstruction = instruction, MainContent = content }.Show();
}
