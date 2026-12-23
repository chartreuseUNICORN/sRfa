using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using sRvt.Capture.Project;
using WinForms = System.Windows.Forms;

namespace sRvt.Addin;

/// <summary>
/// Asks what goes into a project capture. It only shows a <see cref="CaptureChoices"/> and gives one back;
/// what the choices mean is decided there.
/// </summary>
internal sealed class CaptureOptionsDialog : WinForms.Form
{
    /// <summary>In pixels at 96 DPI. The form scales it.</summary>
    private const int TextWidth = 460;
    private const int Indent = 18;

    private readonly WinForms.RadioButton _everyElement = Radio("&Every element in the model");
    private readonly Dictionary<GeometryLevel, WinForms.RadioButton> _shapes = new()
    {
        [GeometryLevel.Full] = Radio("&Full"),
        [GeometryLevel.Summary] = Radio("&Outline only (the box around each element, and where it is)"),
        [GeometryLevel.None] = Radio("&None")
    };
    private readonly WinForms.CheckBox _testRebuild = Check("&Test that each shape can be rebuilt (reads every shape twice)");
    private readonly WinForms.CheckBox _remove = Check("&Remove client, people, paths and location");
    private readonly Dictionary<string, WinForms.CheckBox> _categories =
        CaptureChoices.AvailableCategories.ToDictionary(c => c, c => Check(CaptureChoices.Label(c)));
    private readonly WinForms.Label _notice = Paragraph("");
    private readonly WinForms.Label _problem = Paragraph("");
    private readonly WinForms.Button _capture = new() { Text = "&Capture", AutoSize = true, DialogResult = WinForms.DialogResult.OK };

    /// <summary>Elements of the document, for the time limit: see <see cref="CaptureChoices.Elements"/>.</summary>
    private readonly int _elements;

    /// <summary>The choices of the person, or null when they cancelled.</summary>
    /// <param name="elements">How many elements the document has, types included.</param>
    public static CaptureChoices? Ask(int elements)
    {
        using var dialog = new CaptureOptionsDialog(new CaptureChoices { Elements = elements });
        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.Choices : null;
    }

    public CaptureOptionsDialog(CaptureChoices choices)
    {
        _elements = choices.Elements;
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = WinForms.AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        Text = "Capture Document: project";
        FormBorderStyle = WinForms.FormBorderStyle.FixedDialog;
        StartPosition = WinForms.FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink;
        Padding = new WinForms.Padding(12);

        WinForms.RadioButton settings = Radio("&Project settings and types");
        settings.Checked = !choices.EveryElement;
        _everyElement.Checked = choices.EveryElement;
        foreach (var shape in _shapes)
            shape.Value.Checked = shape.Key == choices.Shapes;
        _testRebuild.Checked = choices.TestRebuild;
        _testRebuild.Margin = new WinForms.Padding(Indent, 1, 3, 1);
        _remove.Checked = choices.Remove;
        foreach (var category in _categories)
        {
            category.Value.Checked = choices.Categories.Contains(category.Key);
            category.Value.Margin = new WinForms.Padding(Indent, 1, 3, 1);
        }

        var cancel = new WinForms.Button { Text = "Cancel", AutoSize = true, DialogResult = WinForms.DialogResult.Cancel };
        var buttons = new WinForms.FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink, WrapContents = false,
            Anchor = WinForms.AnchorStyles.Right, Margin = new WinForms.Padding(0, 10, 0, 0)
        };
        buttons.Controls.AddRange(new WinForms.Control[] { _capture, cancel });

        // Controls get their tab order from the order they are added in.
        Controls.Add(Column(
            Group("What to read", settings, _everyElement),
            Group("Geometry", _shapes.Values.Take(1).Append<WinForms.Control>(_testRebuild).Concat(_shapes.Values.Skip(1)).ToArray()),
            Group("Remove before saving", new WinForms.Control[] { _remove }
                .Concat(_categories.Values).Append(Paragraph(CaptureChoices.RemovalLimits)).ToArray()),
            _notice, _problem, buttons));
        AcceptButton = _capture;
        CancelButton = cancel;

        _everyElement.CheckedChanged += (_, _) => ShowState();
        _remove.CheckedChanged += (_, _) => ShowState();
        foreach (WinForms.RadioButton shape in _shapes.Values)
            shape.CheckedChanged += (_, _) => ShowState();
        foreach (WinForms.CheckBox category in _categories.Values)
            category.CheckedChanged += (_, _) => ShowState();
        ShowState();
        ResumeLayout(performLayout: true);
    }

    /// <summary>What the controls say now.</summary>
    public CaptureChoices Choices
    {
        get
        {
            var choices = new CaptureChoices
            {
                Elements = _elements,
                EveryElement = _everyElement.Checked,
                Shapes = _shapes.Single(s => s.Value.Checked).Key,
                TestRebuild = _testRebuild.Checked,
                Remove = _remove.Checked
            };
            choices.Categories.Clear();
            choices.Categories.UnionWith(_categories.Where(c => c.Value.Checked).Select(c => c.Key));
            return choices;
        }
    }

    private void ShowState()
    {
        CaptureChoices choices = Choices;
        foreach (WinForms.CheckBox category in _categories.Values)
            category.Enabled = choices.Remove;
        _testRebuild.Enabled = choices.Shapes == GeometryLevel.Full;
        _notice.Text = choices.Notice;
        _problem.Text = choices.Problem ?? "";
        _problem.Visible = choices.Problem is not null;
        _capture.Enabled = choices.Problem is null;
    }

    private static WinForms.RadioButton Radio(string text) => new() { Text = text, AutoSize = true };

    private static WinForms.CheckBox Check(string text) => new() { Text = text, AutoSize = true };

    private static WinForms.Label Paragraph(string text) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(TextWidth, 0), UseMnemonic = false,
        Margin = new WinForms.Padding(3, 6, 3, 3)
    };

    private static WinForms.GroupBox Group(string title, params WinForms.Control[] controls)
    {
        var group = new WinForms.GroupBox
        {
            Text = title, AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink,
            Dock = WinForms.DockStyle.Fill, Padding = new WinForms.Padding(8, 4, 8, 6)
        };
        group.Controls.Add(Column(controls));
        return group;
    }

    private static WinForms.TableLayoutPanel Column(params WinForms.Control[] controls)
    {
        var column = new WinForms.TableLayoutPanel
        {
            ColumnCount = 1, AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink,
            Dock = WinForms.DockStyle.Fill
        };
        foreach (WinForms.Control control in controls)
            column.Controls.Add(control);
        return column;
    }
}
