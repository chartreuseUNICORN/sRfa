using System.Drawing;
using WinForms = System.Windows.Forms;

namespace sRvt.Addin;

/// <summary>
/// Runs a <see cref="FolderCaptureRun"/> and shows how far it is. It answers only between two files, because Revit can be
/// read only from the thread that also serves this window.
/// </summary>
/// <remarks>
/// It is modal, so the command that opened it has not returned and may still use the Revit API, and nobody can use Revit in
/// between. Each file is done in the tick of a timer: Windows gives a timer's message only after input and painting, so a click
/// on Stop during one file is handled before the next.
/// </remarks>
internal sealed class FolderCaptureProgress : WinForms.Form
{
    /// <summary>In pixels at 96 DPI. The form scales it.</summary>
    private const int ContentWidth = 460;

    private readonly FolderCaptureRun _run;
    private readonly WinForms.Label _file = new()
    {
        AutoSize = false, AutoEllipsis = true, UseMnemonic = false, Size = new Size(ContentWidth, 40)
    };
    private readonly WinForms.ProgressBar _bar = new() { Width = ContentWidth };
    private readonly WinForms.Button _stop = new() { Text = "&Stop", AutoSize = true, Anchor = WinForms.AnchorStyles.Right };
    private readonly WinForms.Timer _timer = new() { Interval = 15 };
    private bool _stopping;
    private bool _finished;

    /// <summary>Returns after the last file, or after the one in hand when the person stopped it.</summary>
    public static void Run(FolderCaptureRun run)
    {
        using var progress = new FolderCaptureProgress(run);
        progress.ShowDialog();
    }

    public FolderCaptureProgress(FolderCaptureRun run)
    {
        _run = run;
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

        _bar.Maximum = run.Total;
        var column = new WinForms.TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink, Dock = WinForms.DockStyle.Fill
        };
        column.Controls.Add(_file);
        column.Controls.Add(_bar);
        column.Controls.Add(new WinForms.Label
        {
            Text = "Revit and this window do not respond while a file is read. Stop takes effect after the file in hand.",
            AutoSize = true, MaximumSize = new Size(ContentWidth, 0), Margin = new WinForms.Padding(3, 8, 3, 8)
        });
        column.Controls.Add(_stop);
        Controls.Add(column);
        CancelButton = _stop;

        _stop.Click += (_, _) => Stop();
        _timer.Tick += (_, _) => Step();
        Shown += (_, _) => _timer.Start();
        ShowState();
        ResumeLayout(performLayout: true);
    }

    protected override void OnFormClosing(WinForms.FormClosingEventArgs e)
    {
        // The Stop button and the X only ask for the end; a file may be open.
        if (!_finished)
        {
            Stop();
            e.Cancel = true;
        }

        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _timer.Dispose();
        base.Dispose(disposing);
    }

    private void Stop()
    {
        _stopping = true;
        _stop.Enabled = false;
    }

    private void Step()
    {
        // Opening a file can serve messages, and the next file must not start inside this one.
        _timer.Stop();
        if (_stopping || _run.Next is null)
        {
            _finished = true;
            Close();
            return;
        }

        _run.Step();
        ShowState();
        _timer.Start();
    }

    private void ShowState()
    {
        _bar.Value = _run.Done;
        if (_run.Next is { } next)
            _file.Text = $"File {_run.Done + 1:N0} of {_run.Total:N0}\n{next.Name}";
    }
}
