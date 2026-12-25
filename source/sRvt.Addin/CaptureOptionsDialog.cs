using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using sRvt.Capture.Project;
using WinForms = System.Windows.Forms;

namespace sRvt.Addin;

/// <summary>
/// Asks what goes into a capture, in the same way for a project, a family and a folder of files. It only shows a <see cref="CaptureChoices"/> and gives one back;
/// what the choices mean is decided there.
/// </summary>
internal sealed class CaptureOptionsDialog : WinForms.Form
{
    /// <summary>In pixels at 96 DPI. The form scales it.</summary>
    private const int TextWidth = 460;
    private const int Indent = 18;

    private readonly Dictionary<CaptureSubject, WinForms.RadioButton> _subjects = new()
    {
        [CaptureSubject.Settings] = Radio(""),
        [CaptureSubject.Everything] = Radio("&Every element in the model"),
        [CaptureSubject.Classes] = Radio("Elements of c&hosen classes"),
        [CaptureSubject.Query] = Radio("Elements that a &query selects")
    };
    private readonly WinForms.Button _chooseClasses = new() { Text = "Choose cl&asses...", AutoSize = true };
    private readonly WinForms.TextBox _query = new()
    {
        Multiline = true, AcceptsReturn = true, ScrollBars = WinForms.ScrollBars.Vertical, Width = TextWidth - Indent, Height = 56,
        Margin = new WinForms.Padding(Indent, 1, 3, 1)
    };
    private readonly WinForms.Label _queryHelp = Paragraph("It can use " + CollectorQuery.Supported + ".", Indent);
    private readonly WinForms.Label _matches = Paragraph("", Indent);
    private readonly WinForms.NumericUpDown _drillDepth = new() { Minimum = 0, Maximum = 10, Width = 50 };
    private readonly WinForms.FlowLayoutPanel _drill;
    private readonly WinForms.Label _drillHelp = Paragraph(
        "1 adds the types, levels, hosts, materials and systems that the elements name, 2 adds what those name. "
        + "Anything further, and every link, is recorded as a reference only.", Indent);
    private readonly WinForms.CheckBox _parameters = Check("&Parameters");
    private readonly WinForms.CheckBox _properties = Check("P&roperties (everything else the Revit API gives for an element)");

    private readonly WinForms.CheckBox _warnings = Check("&Warnings that Revit lists for the model");
    private readonly WinForms.CheckBox _viewElements = Check("Which elements each &view shows");
    private readonly WinForms.CheckBox _elementOverrides = Check("&Graphic overrides and hiding of single elements in views");
    private readonly WinForms.CheckBox _scheduleCells = Check("Text in the cells of &schedules");
    private readonly WinForms.Label _viewsHelp = Paragraph(
        "The last three can add a lot of time and file size. They need properties, and cover only the views and schedules that are read.");

    /// <summary>Waits until the person stops typing: a query goes through every element of the model.</summary>
    private readonly WinForms.Timer _typing = new() { Interval = 400 };

    /// <summary>What <see cref="ClassPickerDialog"/> gave last.</summary>
    private readonly HashSet<string> _classes;
    private readonly Func<ModelInventory> _readInventory;

    /// <summary>Read when it is first needed, because it goes through the whole model.</summary>
    private ModelInventory? _inventory;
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

    /// <summary>What it was opened with. What it does not show stays as it is there.</summary>
    private readonly CaptureChoices _start;

    /// <summary>The choices of the person, or null when they cancelled.</summary>
    /// <param name="start">What to show at first, and what is captured.</param>
    /// <param name="inventory">Reads what the document has. Called at most once, and only when elements are to be chosen.</param>
    public static CaptureChoices? Ask(CaptureChoices start, Func<ModelInventory> inventory)
    {
        using var dialog = new CaptureOptionsDialog(start, inventory);
        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.Choices : null;
    }

    public CaptureOptionsDialog(CaptureChoices choices, Func<ModelInventory> inventory)
    {
        _start = choices;
        _inventory = choices.Inventory;
        _readInventory = inventory;
        _classes = new HashSet<string>(choices.Classes, StringComparer.Ordinal);
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = WinForms.AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        Text = "Capture Document: " + (choices.Folder ? "folder" : choices.Projects ? "project" : "family");
        FormBorderStyle = WinForms.FormBorderStyle.FixedDialog;
        StartPosition = WinForms.FormStartPosition.CenterScreen;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink;
        Padding = new WinForms.Padding(12);

        string settings = choices.SettingsLabel;
        _subjects[CaptureSubject.Settings].Text = char.ToUpperInvariant(settings[0]) + settings.Substring(1).Replace("types", "t&ypes");
        foreach (var subject in _subjects)
            subject.Value.Checked = subject.Key == choices.Subject;
        _chooseClasses.Margin = new WinForms.Padding(Indent, 3, 3, 3);
        _query.Text = choices.Query;
        _drillDepth.Value = choices.DrillDepth;
        _drill = new WinForms.FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink, WrapContents = false, Margin = new WinForms.Padding(Indent, 3, 0, 0)
        };
        _drill.Controls.Add(new WinForms.Label { Text = "&Drill depth:", AutoSize = true, Margin = new WinForms.Padding(0, 5, 3, 3) });
        _drill.Controls.Add(_drillDepth);
        _parameters.Checked = choices.Parameters;
        _properties.Checked = choices.Properties;
        _warnings.Checked = choices.RevitWarnings;
        _viewElements.Checked = choices.ViewElements;
        _elementOverrides.Checked = choices.ElementOverrides;
        _scheduleCells.Checked = choices.ScheduleCells;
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
        // Side by side, so that the dialog fits a small screen with everything shown.
        string only = choices.Families ? " (projects only)" : "";
        if (choices.Families)
            _drillHelp.Text = "For projects only. " + _drillHelp.Text;
        WinForms.GroupBox details = Group("Details of each element" + only, _parameters, _properties);
        WinForms.GroupBox extras = Group("Also read" + only, _warnings, _viewElements, _elementOverrides, _scheduleCells, _viewsHelp);
        WinForms.GroupBox removal = Group("Remove before saving", new WinForms.Control[] { _remove }
            .Concat(_categories.Values).Append(Paragraph(CaptureChoices.RemovalLimits)).ToArray());
        details.Visible = extras.Visible = choices.Projects;
        removal.Visible = choices.OffersRemoval;
        WinForms.TableLayoutPanel left = Column(
            Group("What to read", _subjects[CaptureSubject.Settings], _subjects[CaptureSubject.Everything],
                _subjects[CaptureSubject.Classes], _chooseClasses, _subjects[CaptureSubject.Query], _query, _queryHelp, _matches, _drill, _drillHelp),
            details, extras);
        WinForms.TableLayoutPanel right = Column(
            Group("Geometry", _shapes.Values.Take(1).Append<WinForms.Control>(_testRebuild).Concat(_shapes.Values.Skip(1)).ToArray()),
            removal);
        left.Dock = right.Dock = WinForms.DockStyle.None;
        var sides = new WinForms.TableLayoutPanel
        {
            ColumnCount = 2, RowCount = 1, AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink,
            Margin = WinForms.Padding.Empty
        };
        sides.Controls.Add(left);
        sides.Controls.Add(right);
        _notice.MaximumSize = _problem.MaximumSize = new Size(2 * TextWidth, 0);
        Controls.Add(Column(sides, _notice, _problem, buttons));
        AcceptButton = _capture;
        CancelButton = cancel;

        foreach (WinForms.RadioButton subject in _subjects.Values)
            subject.CheckedChanged += (_, _) => ShowState();
        _chooseClasses.Click += (_, _) => ChooseClasses();
        _query.TextChanged += (_, _) =>
        {
            _capture.Enabled = false;
            _typing.Stop();
            _typing.Start();
        };
        _typing.Tick += (_, _) => ShowState();
        _drillDepth.ValueChanged += (_, _) => ShowState();
        _parameters.CheckedChanged += (_, _) => ShowState();
        _properties.CheckedChanged += (_, _) => ShowState();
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
                Projects = _start.Projects,
                Families = _start.Families,
                Folder = _start.Folder,
                Elements = _start.Elements,
                // None is, for a moment, while one takes over from another.
                Subject = _subjects.FirstOrDefault(s => s.Value.Checked).Key,
                Inventory = _inventory,
                Query = _query.Text,
                DrillDepth = (int)_drillDepth.Value,
                Parameters = _parameters.Checked,
                Properties = _properties.Checked,
                RevitWarnings = _warnings.Checked,
                ViewElements = _viewElements.Checked,
                ElementOverrides = _elementOverrides.Checked,
                ScheduleCells = _scheduleCells.Checked,
                Shapes = _shapes.Single(s => s.Value.Checked).Key,
                TestRebuild = _testRebuild.Checked,
                Remove = _remove.Checked
            };
            choices.Classes.UnionWith(_classes);
            choices.Categories.Clear();
            choices.Categories.UnionWith(_categories.Where(c => c.Value.Checked).Select(c => c.Key));
            return choices;
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            _typing.Dispose();
        base.Dispose(disposing);
    }

    private ModelInventory Inventory()
    {
        if (_inventory is null)
        {
            UseWaitCursor = true;
            WinForms.Cursor.Current = WinForms.Cursors.WaitCursor;
            try
            {
                _inventory = _readInventory();
            }
            finally
            {
                UseWaitCursor = false;
                WinForms.Cursor.Current = WinForms.Cursors.Default;
            }
        }

        return _inventory;
    }

    private void ChooseClasses()
    {
        if (ClassPickerDialog.Ask(this, Inventory(), _classes) is not { } chosen)
            return;

        // A copy, because it can be the set itself.
        var now = chosen.ToList();
        _classes.Clear();
        _classes.UnionWith(now);
        ShowState();
    }

    private void ShowState()
    {
        _typing.Stop();
        // The other radio button was unticked first: this is called again when the new one is ticked.
        if (!_subjects.Values.Any(s => s.Checked) || !_shapes.Values.Any(s => s.Checked))
            return;

        if (_subjects[CaptureSubject.Classes].Checked || _subjects[CaptureSubject.Query].Checked)
            Inventory();
        CaptureChoices choices = Choices;
        _chooseClasses.Visible = choices.Subject == CaptureSubject.Classes;
        _query.Visible = _queryHelp.Visible = choices.Subject == CaptureSubject.Query;
        _matches.Visible = choices.Narrowed;
        _drill.Visible = _drillHelp.Visible = choices.Narrowed && choices.Projects;
        _matches.Text = choices.Matches is not { } matches
            ? choices.Inventory is { HasModel: false } && choices.Problem is null ? "Each file is searched for them." : "Nothing selected yet."
            : string.Format(CultureInfo.CurrentCulture, "{0:N0} elements selected{1}.", matches,
                choices.Subject == CaptureSubject.Classes ? ": " + Shortened(choices.Classes.Select(CaptureChoices.ClassLabel)) : "");
        foreach (WinForms.CheckBox category in _categories.Values)
            category.Enabled = choices.Remove;
        _viewElements.Enabled = _elementOverrides.Enabled = _scheduleCells.Enabled = choices.ReadsViews;
        _testRebuild.Enabled = choices.Shapes == GeometryLevel.Full;
        _notice.Text = choices.Notice;
        _problem.Text = choices.Problem ?? "";
        _problem.Visible = choices.Problem is not null;
        _capture.Enabled = choices.Problem is null;
    }

    private static string Shortened(IEnumerable<string> names)
    {
        const int shown = 5;
        var sorted = names.OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        return string.Join(", ", sorted.Take(shown)) + (sorted.Count > shown ? $" and {sorted.Count - shown} more" : "");
    }

    private static WinForms.RadioButton Radio(string text) => new() { Text = text, AutoSize = true };

    private static WinForms.CheckBox Check(string text) => new() { Text = text, AutoSize = true };

    private static WinForms.Label Paragraph(string text, int indent = 0) => new()
    {
        Text = text, AutoSize = true, MaximumSize = new Size(TextWidth - indent, 0), UseMnemonic = false,
        Margin = new WinForms.Padding(3 + indent, 6, 3, 3)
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
