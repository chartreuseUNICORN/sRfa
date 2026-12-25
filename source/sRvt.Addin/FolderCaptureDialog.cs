using System.Drawing;
using WinForms = System.Windows.Forms;

namespace sRvt.Addin;

/// <summary>
/// Asks which folder to capture and where to. It only shows a <see cref="FolderCaptureRequest"/> and gives one back;
/// what it means is decided there.
/// </summary>
internal sealed class FolderCaptureDialog : WinForms.Form
{
    /// <summary>In pixels at 96 DPI. The form scales it.</summary>
    private const int PathWidth = 400;

    private readonly WinForms.TextBox _source = new() { Width = PathWidth, Anchor = WinForms.AnchorStyles.Left };
    private readonly WinForms.TextBox _destination = new() { Width = PathWidth, Anchor = WinForms.AnchorStyles.Left };
    private readonly WinForms.CheckBox _families = new() { Text = "&Families (.rfa)", AutoSize = true };
    private readonly WinForms.CheckBox _projects = new() { Text = "&Projects (.rvt)", AutoSize = true };
    private readonly WinForms.Label _problem = Paragraph("");
    private readonly WinForms.Button _ok = new() { Text = "OK", AutoSize = true, DialogResult = WinForms.DialogResult.OK };

    /// <summary>The request of the person, or null when they cancelled.</summary>
    /// <param name="start">What to show at first.</param>
    public static FolderCaptureRequest? Ask(FolderCaptureRequest start)
    {
        using var dialog = new FolderCaptureDialog(start);
        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.Request : null;
    }

    public FolderCaptureDialog(FolderCaptureRequest start)
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = WinForms.AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        Text = "Capture Document: folder";
        FormBorderStyle = WinForms.FormBorderStyle.FixedDialog;
        StartPosition = WinForms.FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink;
        Padding = new WinForms.Padding(12);

        _source.Text = start.Source;
        _destination.Text = start.Destination;
        _families.Checked = start.Families;
        _projects.Checked = start.Projects;

        var cancel = new WinForms.Button { Text = "Cancel", AutoSize = true, DialogResult = WinForms.DialogResult.Cancel };
        WinForms.FlowLayoutPanel kinds = Row(_families, _projects);
        kinds.Margin = new WinForms.Padding(0, 6, 0, 0);
        WinForms.FlowLayoutPanel buttons = Row(_ok, cancel);
        buttons.Anchor = WinForms.AnchorStyles.Right;
        buttons.Margin = new WinForms.Padding(0, 10, 0, 0);

        // Controls get their tab order from the order they are added in.
        var table = new WinForms.TableLayoutPanel
        {
            ColumnCount = 3, AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink, Dock = WinForms.DockStyle.Fill
        };
        AddFolder(table, "&Source directory:", _source, "&Browse...", "Choose the folder that has the Revit files.", canCreate: false);
        AddFolder(table, "&Destination directory:", _destination, "B&rowse...", "Choose the folder to write the captures to.", canCreate: true);
        foreach (WinForms.Control control in new WinForms.Control[]
                 {
                     kinds,
                     Paragraph("Subfolders are included. The next step asks what to read. Nothing is removed from these captures, so they can hold "
                               + "client names and paths."),
                     _problem, buttons
                 })
        {
            table.Controls.Add(control);
            table.SetColumnSpan(control, 3);
        }

        Controls.Add(table);
        AcceptButton = _ok;
        CancelButton = cancel;

        _source.TextChanged += (_, _) => ShowState();
        _destination.TextChanged += (_, _) => ShowState();
        _families.CheckedChanged += (_, _) => ShowState();
        _projects.CheckedChanged += (_, _) => ShowState();
        ShowState();
        ResumeLayout(performLayout: true);
    }

    /// <summary>What the controls say now.</summary>
    public FolderCaptureRequest Request => new()
    {
        Source = _source.Text.Trim(), Destination = _destination.Text.Trim(), Families = _families.Checked, Projects = _projects.Checked
    };

    private void ShowState()
    {
        string? problem = Request.Problem;
        _problem.Text = problem ?? "Ready.";
        _ok.Enabled = problem is null;
    }

    private void AddFolder(WinForms.TableLayoutPanel table, string label, WinForms.TextBox path, string browse, string description, bool canCreate)
    {
        var button = new WinForms.Button { Text = browse, AutoSize = true, Anchor = WinForms.AnchorStyles.Left };
        button.Click += (_, _) =>
        {
            using var dialog = new WinForms.FolderBrowserDialog
            {
                Description = description, ShowNewFolderButton = canCreate, SelectedPath = path.Text.Trim()
            };
            if (dialog.ShowDialog(this) == WinForms.DialogResult.OK)
                path.Text = dialog.SelectedPath;
        };
        table.Controls.Add(new WinForms.Label { Text = label, AutoSize = true, Anchor = WinForms.AnchorStyles.Left });
        table.Controls.Add(path);
        table.Controls.Add(button);
    }

    private static WinForms.FlowLayoutPanel Row(params WinForms.Control[] controls)
    {
        var row = new WinForms.FlowLayoutPanel { AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink, WrapContents = false };
        row.Controls.AddRange(controls);
        return row;
    }

    private static WinForms.Label Paragraph(string text) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(PathWidth + 200, 0), UseMnemonic = false, Margin = new WinForms.Padding(3, 8, 3, 3)
    };
}
