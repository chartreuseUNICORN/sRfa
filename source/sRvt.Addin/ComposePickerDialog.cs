using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using sRvt.Compose;
// Revit has a Point too, and the project imports its namespace.
using Point = System.Drawing.Point;
using WinForms = System.Windows.Forms;

namespace sRvt.Addin;

/// <summary>Ticks what to create, out of a tree of what the capture holds by class. What can be created is decided in <see cref="ComposeCatalog"/>.</summary>
internal sealed class ComposePickerDialog : WinForms.Form
{
    private readonly ComposeCatalog _catalog;
    private readonly HashSet<string> _chosen = new(StringComparer.Ordinal);

    /// <summary>The classes that the person opened, so that a search does not lose them.</summary>
    private readonly HashSet<string> _open = new(StringComparer.Ordinal);
    private readonly WinForms.TextBox _search = new() { Dock = WinForms.DockStyle.Fill };
    private readonly Tree _tree = new()
    {
        Dock = WinForms.DockStyle.Fill, CheckBoxes = true, HideSelection = false, FullRowSelect = true, ShowLines = false
    };
    private readonly WinForms.TextBox _details = new()
    {
        Dock = WinForms.DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = WinForms.ScrollBars.Vertical, TabStop = false
    };
    private readonly WinForms.CheckBox _dependencies = new() { Text = "Also create what the ticked elements &use, where the document lacks it", AutoSize = true };
    private readonly WinForms.Label _others = new() { AutoSize = true, UseMnemonic = false };
    private readonly WinForms.Label _count = new() { AutoSize = true, UseMnemonic = false, Anchor = WinForms.AnchorStyles.Left };
    private readonly WinForms.Button _create = new() { Text = "&Create", AutoSize = true, DialogResult = WinForms.DialogResult.OK };

    /// <summary>The tree is being changed here, so a tick or an opened class is not the person's.</summary>
    private bool _filling;

    /// <summary>Null when the person cancelled.</summary>
    public static ComposeChoices? Ask(ComposeCatalog catalog)
    {
        using var dialog = new ComposePickerDialog(catalog);
        return dialog.ShowDialog() == WinForms.DialogResult.OK ? dialog.Choices : null;
    }

    public ComposePickerDialog(ComposeCatalog catalog)
    {
        _catalog = catalog;

        SuspendLayout();
        AutoScaleDimensions = new SizeF(96, 96);
        AutoScaleMode = WinForms.AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont ?? Font;
        Text = "Create From Serialized: choose elements";
        StartPosition = WinForms.FormStartPosition.CenterScreen;
        MinimizeBox = ShowInTaskbar = false;
        ClientSize = new Size(620, 640);
        MinimumSize = new Size(460, 440);
        Padding = new WinForms.Padding(12);

        var clear = new WinForms.Button { Text = "C&lear", AutoSize = true };
        var cancel = new WinForms.Button { Text = "Cancel", AutoSize = true, DialogResult = WinForms.DialogResult.Cancel };
        var buttons = new WinForms.TableLayoutPanel
        {
            Dock = WinForms.DockStyle.Fill, AutoSize = true, AutoSizeMode = WinForms.AutoSizeMode.GrowAndShrink, ColumnCount = 4, RowCount = 1
        };
        for (var i = 0; i < 4; i++)
            buttons.ColumnStyles.Add(i == 1 ? new WinForms.ColumnStyle(WinForms.SizeType.Percent, 100) : new WinForms.ColumnStyle());
        buttons.Controls.Add(clear, 0, 0);
        buttons.Controls.Add(_count, 1, 0);
        buttons.Controls.Add(_create, 2, 0);
        buttons.Controls.Add(cancel, 3, 0);

        var rows = new WinForms.TableLayoutPanel { Dock = WinForms.DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        rows.ColumnStyles.Add(new WinForms.ColumnStyle(WinForms.SizeType.Percent, 100));
        for (var i = 0; i < 7; i++)
            rows.RowStyles.Add(i == 2 ? new WinForms.RowStyle(WinForms.SizeType.Percent, 100) : i == 4 ? new WinForms.RowStyle(WinForms.SizeType.Absolute, 120) : new WinForms.RowStyle());
        // Controls get their tab order from the order they are added in.
        rows.Controls.Add(new WinForms.Label { Text = "S&earch by name or element id:", AutoSize = true });
        rows.Controls.Add(_search);
        rows.Controls.Add(_tree);
        rows.Controls.Add(_others);
        rows.Controls.Add(_details);
        rows.Controls.Add(_dependencies);
        rows.Controls.Add(buttons);
        Controls.Add(rows);
        CancelButton = cancel;

        _search.TextChanged += (_, _) => Fill();
        // There is no default button: Enter after a search must not create what was ticked before it.
        _search.KeyDown += (_, e) =>
        {
            if (e.KeyCode is not (WinForms.Keys.Enter or WinForms.Keys.Down)) return;
            e.SuppressKeyPress = true;
            _tree.Focus();
        };
        _tree.AfterCheck += (_, e) => Tick(e.Node!);
        _tree.AfterSelect += (_, e) => Describe(e.Node);
        _tree.AfterExpand += (_, e) => Remember(e.Node!, open: true);
        _tree.AfterCollapse += (_, e) => Remember(e.Node!, open: false);
        clear.Click += (_, _) =>
        {
            _chosen.Clear();
            Fill();
        };
        Fill();
        ResumeLayout(performLayout: true);
    }

    public ComposeChoices Choices => new(_chosen.ToList(), _dependencies.Checked);

    /// <summary>Shows what the search leaves. What is ticked and not shown stays ticked.</summary>
    private void Fill()
    {
        string search = _search.Text.Trim();
        IReadOnlyList<CandidateClass> found = _catalog.Find(search);
        var classes = new List<WinForms.TreeNode>();
        foreach (CandidateClass group in found)
        {
            string count = group.Items.Count == group.Total ? Number(group.Total) : $"{Number(group.Items.Count)} of {Number(group.Total)}";
            var parent = new WinForms.TreeNode($"{group.Title} ({count})") { Tag = group };
            foreach (ComposeCandidate item in group.Items)
                parent.Nodes.Add(new WinForms.TreeNode(item.Label) { Tag = item, Checked = _chosen.Contains(item.Key) });
            parent.Checked = AllTicked(parent);
            classes.Add(parent);
        }

        _filling = true;
        _tree.BeginUpdate();
        _tree.Nodes.Clear();
        _tree.Nodes.AddRange(classes.ToArray());
        foreach (WinForms.TreeNode node in classes)
        {
            if (search.Length > 0 || _open.Contains(((CandidateClass)node.Tag!).Class))
                node.Expand();
        }

        if (classes.Count > 0)
            _tree.TopNode = classes[0];
        _tree.EndUpdate();
        _filling = false;

        int others = _catalog.CountOthers(search);
        _others.Text = others == 0 ? found.Count == 0 ? "Nothing matches." : ""
            : search.Length == 0 ? $"{Number(others)} other elements of the capture cannot be created yet."
            : $"{Number(others)} other elements match, but cannot be created yet.";
        Describe(null);
        ShowCount();
    }

    /// <summary>A tick on a class is a tick on all of it that is shown.</summary>
    private void Tick(WinForms.TreeNode node)
    {
        if (_filling) return;

        _filling = true;
        if (node.Tag is ComposeCandidate item)
        {
            Choose(item, node.Checked);
            node.Parent!.Checked = AllTicked(node.Parent);
        }
        else
        {
            foreach (WinForms.TreeNode child in node.Nodes)
            {
                child.Checked = node.Checked;
                Choose((ComposeCandidate)child.Tag!, node.Checked);
            }
        }

        _filling = false;
        ShowCount();
    }

    private void Choose(ComposeCandidate item, bool ticked)
    {
        if (ticked)
            _chosen.Add(item.Key);
        else
            _chosen.Remove(item.Key);
    }

    private void Remember(WinForms.TreeNode node, bool open)
    {
        // A search opens every class, so what is opened or closed meanwhile says nothing of the whole tree.
        if (_filling || _search.Text.Trim().Length > 0 || node.Tag is not CandidateClass group) return;
        if (open)
            _open.Add(group.Class);
        else
            _open.Remove(group.Class);
    }

    private void Describe(WinForms.TreeNode? node)
    {
        if (node?.Tag is not ComposeCandidate item)
        {
            _details.Text = node?.Tag is CandidateClass group ? group.Class : "Select an element to see what it uses and what is not restored.";
            return;
        }

        var lines = new List<string> { $"{item.Label}, {item.Support.Kind}" };
        lines.AddRange(item.Support.Limitations.Select(l => "Limit: " + l));
        IReadOnlyList<CandidateUse> uses = _catalog.Uses(item.Key);
        if (uses.Count > 0)
            lines.Add("Uses:");
        lines.AddRange(uses.Select(u => $"    {ComposeCatalog.ShortClass(u.Class)} '{u.Name}'" + (u.CanCreate ? "" : ", which the document must have")));
        _details.Text = string.Join(Environment.NewLine, lines);
    }

    private void ShowCount()
    {
        _count.Text = _chosen.Count == 0 ? "Nothing ticked." : $"{Number(_chosen.Count)} ticked.";
        _create.Enabled = _chosen.Count > 0;
    }

    private static bool AllTicked(WinForms.TreeNode parent) => parent.Nodes.Cast<WinForms.TreeNode>().All(n => n.Checked);

    private static string Number(int value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>
    /// Windows changes the box at the second click of a double-click without telling <c>AfterCheck</c>, so what is shown
    /// and what is chosen would differ. Without the double-click, the second one does nothing.
    /// </summary>
    private sealed class Tree : WinForms.TreeView
    {
        private const int LeftButtonDoubleClick = 0x0203;

        protected override void WndProc(ref WinForms.Message m)
        {
            if (m.Msg == LeftButtonDoubleClick && HitTest(Position(m.LParam)).Location == WinForms.TreeViewHitTestLocations.StateImage)
            {
                m.Result = IntPtr.Zero;
                return;
            }

            base.WndProc(ref m);
        }

        private static Point Position(IntPtr lParam)
        {
            var both = lParam.ToInt64();
            return new Point((short)(both & 0xFFFF), (short)((both >> 16) & 0xFFFF));
        }
    }
}
