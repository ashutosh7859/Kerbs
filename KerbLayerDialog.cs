using System.Drawing;
using System.Windows.Forms;

namespace Kerbs;

internal sealed class KerbLayerDialog : Form
{
    internal KerbLayerDialog(string role, LayerChoices choices)
    {
        Text = $"{KerbBuild.Label} – Choose layers for {role}";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(560, 430);
        MinimumSize = new Size(445, 310);
        Padding = new Padding(12);
        var selected = choices.Selected;
        var search = new TextBox { Dock = DockStyle.Top, PlaceholderText = "Search layer names" };
        var instructions = new Label { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, 0, 0, 8),
            Text = $"Choose one or more layers for {role}. Counts include the whole current space." };
        var list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true,
            HorizontalScrollbar = true, IntegralHeight = false };
        var summary = new Label { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 6) };
        var review = new Button { Text = "Review selection", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var clear = new Button { Text = "Clear all", AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, review, clear]);
        Controls.AddRange([list, search, instructions, summary, buttons]);
        AcceptButton = review;
        CancelButton = cancel;
        bool filtering = false;

        void UpdateSummary()
        {
            int count = choices.ObjectCount;
            int hidden = selected.Count - list.Items.Cast<LayerChoices.Layer>().Count(l => selected.Contains(l.Name));
            summary.Text = $"{selected.Count} layers selected    •    {count} polylines" +
                (hidden == 0 ? "" : $"    •    {hidden} selected layers hidden by search");
            review.Enabled = clear.Enabled = count > 0;
        }

        void Filter()
        {
            filtering = true;
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var layer in choices.Search(search.Text))
                list.Items.Add(layer, selected.Contains(layer.Name));
            list.EndUpdate();
            filtering = false;
            UpdateSummary();
        }

        list.ItemCheck += (_, e) =>
        {
            if (filtering || list.Items[e.Index] is not LayerChoices.Layer layer)
                return;
            if (e.NewValue == CheckState.Checked)
                selected.Add(layer.Name);
            else
                selected.Remove(layer.Name);
            UpdateSummary();
        };
        search.TextChanged += (_, _) => Filter();
        clear.Click += (_, _) => { selected.Clear(); Filter(); };
        Filter();
    }
}

internal sealed class KerbLayerReviewDialog : Form
{
    private readonly LayerSelection selection;
    private readonly LayerPlan plan;
    private readonly ListView list = new() { View = View.Details, Dock = DockStyle.Fill, FullRowSelect = true,
        CheckBoxes = true, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable,
        HideSelection = false, ShowItemToolTips = true };
    private readonly Label counts = new() { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 8, 0, 6) };
    private readonly Button keep = new() { AutoSize = true, DialogResult = DialogResult.OK };
    private readonly Button undo = new() { Text = "Undo", AutoSize = true };
    private readonly Button all = new() { Text = "Restore all", AutoSize = true };
    private bool syncing;

    internal KerbLayerReviewDialog(string role, LayerSelection selection)
    {
        this.selection = selection;
        Text = $"{KerbBuild.Label} – Review {role} by layer";
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(985, 570);
        MinimumSize = new Size(785, 440);
        Padding = new Padding(10);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 315));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        plan = new LayerPlan(selection);
        layout.Controls.Add(plan, 0, 0);
        layout.Controls.Add(list, 1, 0);
        list.Columns.Add("Keep / handle", 115);
        list.Columns.Add("Layer", 173);
        foreach (var item in selection.Items)
        {
            string handle = item.Preview == null ? $"{item.Handle} *" : item.Handle;
            list.Items.Add(new ListViewItem([handle, item.Layer]) { Checked = true, ToolTipText = item.Layer });
        }
        var instructions = new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 3, 0, 8),
            Text = "Click a line or checkbox to exclude or restore it. Blue is kept. Grey is excluded. Wheel to zoom, middle drag to pan." };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var remove = new Button { Text = "Remove in CAD", AutoSize = true, DialogResult = DialogResult.Retry };
        var fit = new Button { Text = "Fit all", AutoSize = true };
        var fitOne = new Button { Text = "Fit selected", AutoSize = true, Enabled = false };
        buttons.Controls.AddRange([cancel, keep, remove, all, undo, fitOne, fit]);
        Controls.AddRange([layout, instructions, counts, buttons]);
        AcceptButton = keep;
        CancelButton = cancel;

        list.SelectedIndexChanged += (_, _) =>
        {
            plan.FocusedRow = list.SelectedIndices.Count == 1 ? list.SelectedIndices[0] : null;
            fitOne.Enabled = plan.FocusedRow is int index && selection.Items[index].Preview != null;
            plan.Invalidate();
        };
        list.ItemChecked += (_, e) =>
        {
            if (syncing || e.Item.Index < 0 || e.Item.Checked == selection.Kept(e.Item.Index))
                return;
            selection.Toggle(e.Item.Index);
            UpdateCounts();
        };
        plan.Picked = i =>
        {
            list.Items[i].Selected = true;
            list.EnsureVisible(i);
            list.Items[i].Checked = !selection.Kept(i);
        };
        fit.Click += (_, _) => plan.Fit();
        fitOne.Click += (_, _) => plan.Fit(plan.FocusedRow);
        all.Click += (_, _) => { selection.RestoreAll(); RefreshSelection(); };
        undo.Click += (_, _) => { selection.Undo(); RefreshSelection(); };
        UpdateCounts();
    }

    internal void RefreshSelection()
    {
        syncing = true;
        list.BeginUpdate();
        try
        {
            for (int i = 0; i < list.Items.Count; i++)
                list.Items[i].Checked = selection.Kept(i);
        }
        finally
        {
            list.EndUpdate();
            syncing = false;
        }
        UpdateCounts();
    }

    private void UpdateCounts()
    {
        int count = selection.Count;
        int total = selection.Items.Length;
        counts.Text = $"{count} of {total} kept    •    {total - count} excluded" +
            (selection.PlanRows.Length == total ? "" : "    •    * No preview. Checked paths still undergo validation.");
        keep.Text = $"Keep {count}";
        keep.Enabled = count > 0;
        all.Enabled = count < total;
        undo.Enabled = selection.CanUndo;
        plan.Invalidate();
    }
}

// Only the chosen layers are painted, so a nearby guide on another layer
// cannot intercept a kerb pick. Excluded traces remain available to restore.
internal sealed class LayerPlan : Control
{
    private readonly LayerSelection selection;
    private PlanVector centre;
    private double scale;
    private bool fitAll = true;
    private Point? pan;
    private int? hover;
    internal Action<int>? Picked { get; set; }
    internal int? FocusedRow { get; set; }

    internal LayerPlan(LayerSelection selection)
    {
        this.selection = selection;
        Dock = DockStyle.Fill;
        BackColor = Color.FromArgb(20, 33, 46);
        DoubleBuffered = ResizeRedraw = true;
        Cursor = Cursors.Cross;
    }

    internal void Fit(int? row = null)
    {
        if (selection.Plan is not { } plan)
            return;
        int index = row.HasValue ? Array.IndexOf(selection.PlanRows, row.Value) : -1;
        var box = index < 0 ? plan.Extents : plan.Traces[index].Bounds;
        centre = new((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
        scale = Math.Min(Math.Max(1, Width - 45) / Math.Max(1, box.Right - box.Left),
            Math.Max(1, Height - 65) / Math.Max(1, box.Top - box.Bottom));
        fitAll = index < 0;
        hover = null;
        Invalidate();
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (fitAll && selection != null)
            Fit();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (fitAll)
            Fit();
    }

    private PlanVector World(Point p) =>
        new(centre.X + (p.X - Width / 2d) / scale, centre.Y - (p.Y - Height / 2d) / scale);

    private PointF ScreenPoint(PlanVector p) =>
        new((float)(Width / 2d + (p.X - centre.X) * scale), (float)(Height / 2d - (p.Y - centre.Y) * scale));

    protected override void OnMouseWheel(MouseEventArgs e)
    {
        if (scale <= 0 || pan.HasValue)
            return;
        var anchor = World(e.Location);
        scale = Math.Clamp(scale * Math.Pow(1.25, e.Delta / 120d), 0.0001, 2000);
        var shift = anchor - World(e.Location);
        centre = new(centre.X + shift.X, centre.Y + shift.Y);
        fitAll = false;
        hover = selection.Pick(anchor, 9 / scale);
        Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (scale <= 0)
            return;
        Focus();
        if (e.Button == MouseButtons.Middle)
        {
            pan = e.Location;
            Cursor = Cursors.SizeAll;
            Capture = true;
        }
        else if (e.Button == MouseButtons.Left && pan == null && e.Clicks == 1 &&
                 selection.Pick(World(e.Location), 9 / scale) is int i)
            Picked?.Invoke(i);
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (scale <= 0)
            return;
        if (pan is { } start)
        {
            centre = new(centre.X - (e.X - start.X) / scale, centre.Y + (e.Y - start.Y) / scale);
            fitAll = false;
            hover = null;
            pan = e.Location;
        }
        else
        {
            int? next = selection.Pick(World(e.Location), 9 / scale);
            if (hover == next)
                return;
            hover = next;
        }
        Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        hover = null;
        Invalidate();
    }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Middle)
            Capture = false;
    }

    protected override void OnMouseCaptureChanged(EventArgs e)
    {
        if (!Capture)
        {
            pan = null;
            Cursor = Cursors.Cross;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (selection.Plan is not { } plan || scale <= 0)
        {
            TextRenderer.DrawText(e.Graphics, "No preview available. Use the list to choose objects.", Font,
                ClientRectangle, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            return;
        }
        var g = e.Graphics;
        g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        using var kept = new Pen(Color.DeepSkyBlue, 2);
        using var removed = new Pen(Color.SlateGray, 2) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash };
        using var outline = new Pen(Color.FromArgb(150, Color.White), 6);
        double radius = (Math.Max(Width, Height) / 2d + 10) / scale;
        int? focus = hover ?? FocusedRow;
        for (int j = 0; j < plan.Traces.Length; j++)
        {
            int i = selection.PlanRows[j];
            var trace = plan.Traces[j];
            if (!trace.Bounds.Near(centre, radius))
                continue;
            var points = Array.ConvertAll(trace.Points, ScreenPoint);
            if (focus == i)
                g.DrawLines(outline, points);
            g.DrawLines(selection.Kept(i) ? kept : removed, points);
        }
        if (focus is int index)
        {
            var item = selection.Items[index];
            var status = selection.Kept(index) ? "Kept" : "Excluded";
            TextRenderer.DrawText(g, $"{status}    {item.Handle}    {item.Layer}", Font,
                new Rectangle(6, 5, Math.Max(1, Width - 12), Font.Height + 6), Color.White, BackColor,
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
        }
    }
}
