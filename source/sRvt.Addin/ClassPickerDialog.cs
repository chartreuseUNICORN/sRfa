using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using sRvt.Capture.Project;
using WinForms = System.Windows.Forms;

namespace sRvt.Addin;

/// <summary>Ticks classes out of those that the model has elements of, and the object styles.</summary>
internal sealed class ClassPickerDialog : WinForms.Form
{
    private readonly ModelInventory _inventory;
    private readonly HashSet<string> _chosen;
    private readonly WinForms.TextBox _search = new() { Dock = WinForms.DockStyle.Fill };
    private readonly WinForms.ListView _list = new()
    {
        Dock = WinForms.DockStyle.Fill, View = WinForms.View.Details, CheckBoxes = true, FullRowSelect = true,
        HideSelection = false, ShowItemToolTips = true, HeaderStyle = WinForms.ColumnHeaderStyle.Nonclickable
    };
    private readonly WinForms.Label _count = new() { AutoSize = true, UseMnemonic = false, Margin = new WinForms.Padding(3, 8, 3, 3) };

    /// <summary>The list is being filled, so a tick is not the person's.</summary>
    private bool _filling;

    /// <summary>What is ticked, as <see cref="CaptureChoices.Classes"/> has it; null when the person cancelled.</summary>
    public static IReadOnlyCollection<string>? Ask(WinForms.IWin32Window owner, ModelInventory inventory, IEnumerable<string> chosen)
    {
        using var dialog = new ClassPickerDialog(inventory, chosen);
        return dialog.ShowDialog(owner) == WinForms.DialogResult.OK ? dialog._chosen : null;
    }

    public ClassPickerDialog(ModelInventory inventory, IEnumerable<string> chosen)
    {
        _inventory = inventory;
        _chosen = new HashSet<string>(chosen, StringComparer.Ordinal);

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = WinForms.AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        Text = "Choose classes";
        StartPosition = WinForms.FormStartPosition.CenterParent;
        MinimizeBox = ShowInTaskbar = false;
        ClientSize = new Size(620, 560);
        MinimumSize = new Size(460, 360);
        Padding = new WinForms.Padding(12);

        _list.Columns.Add("Class", 220);
        _list.Columns.Add("Elements", 80, WinForms.HorizontalAlignment.Right);
        _list.Columns.Add("Categories of its elements", 270);

        var standards = new WinForms.Button { Text = "Tick &standards and settings", AutoSize = true };
        var clear = new WinForms.Button { Text = "C&lear", AutoSize = true };
        var ok = new WinForms.Button { Text = "OK", AutoSize = true, DialogResult = WinForms.DialogResult.OK };
        var cancel = new WinForms.Button { Text = "Cancel", AutoSize = true, DialogResult = WinForms.DialogResult.Cancel };

        string note = "A class also selects the classes derived from it.";
        if (inventory.Unclassified > 0)
            note += string.Format(CultureInfo.InvariantCulture,
                " {0:N0} elements have no class of their own and are not listed; a query can select them by category.", inventory.Unclassified);

        var rows = new WinForms.TableLayoutPanel { Dock = WinForms.DockStyle.Fill, ColumnCount = 1, RowCount = 6 };
        rows.ColumnStyles.Add(new WinForms.ColumnStyle(WinForms.SizeType.Percent, 100));
        for (var i = 0; i < 6; i++)
            rows.RowStyles.Add(i == 2 ? new WinForms.RowStyle(WinForms.SizeType.Percent, 100) : new WinForms.RowStyle());
        // Controls get their tab order from the order they are added in.
        rows.Controls.Add(new WinForms.Label { Text = "S&earch by class or category:", AutoSize = true });
        rows.Controls.Add(_search);
        rows.Controls.Add(_list);
        rows.Controls.Add(_count);
        rows.Controls.Add(new WinForms.Label
        {
            Text = note, AutoSize = true, UseMnemonic = false, Dock = WinForms.DockStyle.Fill, Margin = new WinForms.Padding(3, 3, 3, 8)
        });
        rows.Controls.Add(Buttons(standards, clear, ok, cancel));
        Controls.Add(rows);
        AcceptButton = ok;
        CancelButton = cancel;

        _search.TextChanged += (_, _) => Fill();
        _list.ItemChecked += (_, e) => Tick(e.Item);
        standards.Click += (_, _) =>
        {
            _chosen.Add(CaptureChoices.ObjectStyles);
            _chosen.UnionWith(inventory.Classes.Select(c => c.FullName).Intersect(CaptureChoices.Standards));
            Fill();
        };
        clear.Click += (_, _) =>
        {
            _chosen.Clear();
            Fill();
        };
        Fill();
        ResumeLayout(performLayout: true);
    }

    private static WinForms.TableLayoutPanel Buttons(WinForms.Button standards, WinForms.Button clear, WinForms.Button ok, WinForms.Button cancel)
    {
        var buttons = new WinForms.TableLayoutPanel
        {
            Dock = WinForms.DockStyle.Fill, AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink, ColumnCount = 5, RowCount = 1
        };
        for (var i = 0; i < 5; i++)
            buttons.ColumnStyles.Add(i == 2 ? new WinForms.ColumnStyle(WinForms.SizeType.Percent, 100) : new WinForms.ColumnStyle());
        buttons.Controls.Add(standards, 0, 0);
        buttons.Controls.Add(clear, 1, 0);
        buttons.Controls.Add(ok, 3, 0);
        buttons.Controls.Add(cancel, 4, 0);
        return buttons;
    }

    /// <summary>Shows what the search leaves. What is ticked and not shown stays ticked.</summary>
    private void Fill()
    {
        const string stylesNote = "Colours, line weights and patterns of each category";
        string search = _search.Text.Trim();
        var items = new List<WinForms.ListViewItem>();
        string styles = CaptureChoices.ClassLabel(CaptureChoices.ObjectStyles);
        if ((styles + " " + stylesNote).IndexOf(search, StringComparison.CurrentCultureIgnoreCase) >= 0)
            items.Add(Item(CaptureChoices.ObjectStyles, styles, "", stylesNote, stylesNote));
        foreach (InventoryClass found in _inventory.Classes.Where(c => c.Matches(search)))
            items.Add(Item(found.FullName, found.Name, _inventory.HasModel ? found.Count.ToString("N0", CultureInfo.CurrentCulture) : "",
                string.Join(", ", found.Categories), found.FullName));

        _filling = true;
        _list.BeginUpdate();
        _list.Items.Clear();
        _list.Items.AddRange(items.ToArray());
        _list.EndUpdate();
        _filling = false;
        ShowCount();
    }

    private WinForms.ListViewItem Item(string key, string name, string count, string categories, string tip) =>
        new(new[] { name, count, categories }) { Tag = key, Checked = _chosen.Contains(key), ToolTipText = tip };

    private void Tick(WinForms.ListViewItem item)
    {
        if (_filling)
            return;
        if (item.Checked)
            _chosen.Add((string)item.Tag!);
        else
            _chosen.Remove((string)item.Tag!);
        ShowCount();
    }

    private void ShowCount() => _count.Text = _chosen.Count == 0 ? "Nothing chosen."
        : !_inventory.HasModel ? string.Format(CultureInfo.CurrentCulture, "{0:N0} chosen.", _chosen.Count)
        : string.Format(CultureInfo.CurrentCulture, "{0:N0} chosen, with {1:N0} elements.", _chosen.Count, _inventory.Count(_chosen));
}
