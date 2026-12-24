using System.Drawing;
using System.Windows.Forms;
using Application = Autodesk.AutoCAD.ApplicationServices.Application;

namespace Kerbs;

internal static partial class KerbReview
{
    private enum ReviewAction
    {
        Left, Right, Direction, Markers, BulkLeft, BulkRight, Approve, Skip, Generate, Previous, Next, Zoom,
        Undo, Flip, ClearSide, RestoreSuggestion, PickCad, ApproveReady, NextCheck
    }

    private sealed class ReviewDialog : Form
    {
        private readonly ReviewRow[] rows;
        private readonly ReviewPlan plan;
        private readonly ListView list = new()
        {
            View = View.Details, MultiSelect = false, FullRowSelect = true, HideSelection = false,
            HeaderStyle = ColumnHeaderStyle.Nonclickable, Dock = DockStyle.Fill
        };
        private readonly Dictionary<ReviewAction, Button> buttons = new();
        private readonly Label counts = new() { AutoSize = true, Padding = new Padding(0, 6, 0, 6) };
        private readonly Label selection = new() { AutoSize = true, Padding = new Padding(0, 5, 0, 3) };
        private readonly Label hint = new() { AutoSize = true, Dock = DockStyle.Fill, MaximumSize = new Size(320, 0) };
        private readonly Label help = new() { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 5, 0, 6) };
        private readonly CheckBox autoZoom = new() { Text = "Auto zoom CAD", AutoSize = true };
        private bool syncing;
        private int currentIndex = -1;
        internal bool AutoZoom => autoZoom.Checked;
        internal Action<ReviewAction>? ActionRequested { get; set; }
        internal Action<int>? PathSelected { get; set; }
        internal Action<PlanEdit>? PlanEdited { get; set; }
        internal void FramePath(int index) => plan.Frame(index);

        internal ReviewDialog(ReviewRow[] rows, string profile, KerbSidePlan sidePlan, KerbSidePlan.Trace[] guides,
            double guideReach)
        {
            this.rows = rows;
            Text = $"Kerbs   /   Side review   /   {profile}";
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1060, 655);
            MinimumSize = new Size(890, 555);
            StartPosition = FormStartPosition.Manual;
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            Location = new Point(area.Left + 12, area.Top + Math.Max(0, (area.Height - Height) / 2));
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(8) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 358));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(layout);

            TableLayoutPanel Column(int column)
            {
                var panel = new TableLayoutPanel { ColumnCount = 1, Dock = DockStyle.Fill, AutoScroll = true };
                panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.Controls.Add(panel, column, 0);
                return panel;
            }
            var left = Column(0);
            var right = Column(1);
            static void Add(TableLayoutPanel panel, Control control, bool expand = false)
            {
                panel.RowStyles.Add(new RowStyle(expand ? SizeType.Percent : SizeType.AutoSize, 100));
                panel.Controls.Add(control, 0, panel.RowCount++);
            }
            static void Bar(TableLayoutPanel panel, params Control[] controls)
            {
                var bar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, Margin = Padding.Empty };
                bar.Controls.AddRange(controls);
                Add(panel, bar);
            }
            static Button ClickButton(string text, Action action)
            {
                var button = new Button { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    Padding = new Padding(5, 2, 5, 2), Margin = new Padding(2) };
                button.Click += (_, _) => action();
                return button;
            }
            Button Command(string text, ReviewAction action)
            {
                var button = ClickButton(text, () => ActionRequested?.Invoke(action));
                buttons.Add(action, button);
                return button;
            }

            plan = new ReviewPlan(rows, sidePlan, guides, guideReach) { Edited = edit => PlanEdited?.Invoke(edit) };
            var inspect = new RadioButton { Text = "Inspect", Appearance = Appearance.Button, AutoSize = true,
                Checked = guides.Length > 0, Padding = new Padding(5, 2, 5, 2) };
            var road = new RadioButton { Text = "Road brush", Appearance = Appearance.Button, AutoSize = true,
                Checked = guides.Length == 0, Padding = new Padding(5, 2, 5, 2) };
            var one = new RadioButton { Text = "Place one", Appearance = Appearance.Button, AutoSize = true,
                Padding = new Padding(5, 2, 5, 2) };
            var radius = new NumericUpDown { Minimum = 1, Maximum = 100, Value = 8, Width = 55,
                DecimalPlaces = 1, Increment = 0.5m, Margin = new Padding(2, 6, 2, 0) };
            void Mode()
            {
                plan.Tool = inspect.Checked ? PlanTool.Inspect : one.Checked ? PlanTool.PlaceOne : PlanTool.RoadBrush;
                plan.Radius = (double)radius.Value;
                radius.Enabled = road.Checked;
                plan.ResetGesture();
                help.Text = plan.Tool switch
                {
                    PlanTool.Inspect => "Click a kerb to review it. Use the controls below or Shift-click where the block belongs.",
                    PlanTool.PlaceOne => "Click just beside one kerb where the block belongs. Right-click to flip.",
                    _ => "Drag along the road to fill unset sides. Shift-click to correct one kerb."
                };
            }
            inspect.CheckedChanged += (_, _) => Mode();
            road.CheckedChanged += (_, _) => Mode();
            one.CheckedChanged += (_, _) => Mode();
            radius.ValueChanged += (_, _) => Mode();
            Mode();
            Bar(left, inspect, road, one, new Label { AutoSize = true, Text = "Radius (m)", Margin = new Padding(8, 9, 0, 0) },
                radius, ClickButton("Fit all", () => plan.Frame()), ClickButton("Fit path", () => plan.Frame(currentIndex)));
            Add(left, help);
            Add(left, plan, true);
            Add(left, selection);
            var restore = Command("Restore CL", ReviewAction.RestoreSuggestion);
            restore.Visible = guides.Length > 0;
            Bar(left, Command("Pick in CAD", ReviewAction.PickCad), Command("Left", ReviewAction.Left),
                Command("Right", ReviewAction.Right), Command("Flip", ReviewAction.Flip),
                Command("Clear side", ReviewAction.ClearSide), restore);
            Add(left, new Label { AutoSize = true, Padding = new Padding(0, 6, 0, 2),
                Text = "Triangles point into the block     •     Wheel to zoom     •     Middle drag to pan     •     Right-click to flip" });
            static Label Key(string text, Color color) => new() { Text = text, ForeColor = color, AutoSize = true,
                BackColor = Color.FromArgb(20, 33, 46), Padding = new Padding(7, 4, 7, 4), Margin = new Padding(0) };
            Bar(left, Key("Unset", Color.LightSteelBlue), Key("Preview", Color.Cyan), Key("Ready", Color.FromArgb(255,190,82)),
                Key("Check", Color.Salmon), Key("Approved", Color.MediumSpringGreen), Key("Skipped", Color.LightSlateGray));

            if (rows.Any(r => !r.Eligible))
                Bar(left, Key("– –  Excluded kerbs · view only", Color.LightGray));
            if (guides.Length > 0)
                Bar(left, Key("– –  Road centrelines", Color.FromArgb(182, 150, 232)));
            Add(right, counts);
            Bar(right, Command("Undo", ReviewAction.Undo), Command("Next check", ReviewAction.NextCheck),
                Command("Approve ready", ReviewAction.ApproveReady));
            list.Columns.Add("Source", 78);
            list.Columns.Add("Status", 90);
            list.Columns.Add("Side", 64);
            list.Columns.Add("Direction", 85);
            foreach (var row in rows)
                list.Items.Add(new ListViewItem(new[] { row.Path.Handle, "", "", "" }));
            list.SelectedIndexChanged += (_, _) =>
            {
                if (!syncing && list.SelectedIndices.Count == 1 && list.SelectedIndices[0] != currentIndex)
                    PathSelected?.Invoke(list.SelectedIndices[0]);
            };
            list.DoubleClick += (_, _) => plan.Frame(currentIndex);
            Add(right, list, true);
            Add(right, hint);
            Bar(right, Command("Previous", ReviewAction.Previous), Command("Next", ReviewAction.Next),
                Command("Zoom CAD", ReviewAction.Zoom), autoZoom);
            Bar(right, Command("Approve", ReviewAction.Approve), Command("Skip", ReviewAction.Skip));
            var advanced = new CheckBox { Text = "Direction controls", AutoSize = true };
            Add(right, advanced);
            var tools = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Visible = false };
            tools.Controls.AddRange([Command("Reverse", ReviewAction.Direction), Command("Save markers", ReviewAction.Markers),
                Command("Unset → Left", ReviewAction.BulkLeft), Command("Unset → Right", ReviewAction.BulkRight)]);
            advanced.CheckedChanged += (_, _) => tools.Visible = advanced.Checked;
            Add(right, tools);
            var generate = Command("Generate approved", ReviewAction.Generate);
            generate.BackColor = Color.Teal;
            generate.ForeColor = Color.White;
            var cancel = ClickButton("Cancel", Close);
            Bar(right, generate, cancel);
            CancelButton = cancel;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape && plan.ResetGesture())
                return true;
            if (keyData == (Keys.Control | Keys.Z) && buttons[ReviewAction.Undo].Enabled)
            {
                buttons[ReviewAction.Undo].PerformClick();
                return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        internal void InvalidateInputs()
        {
            hint.Text = "Drawing inputs changed. Close this review and run KERBS again.";
            hint.ForeColor = Color.Firebrick;
            plan.ResetGesture();
            plan.Enabled = list.Enabled = false;
            foreach (var button in buttons.Values)
                button.Enabled = false;
        }

        internal void ShowError(string message) =>
            MessageBox.Show(this, message.Trim(), "Kerbs", MessageBoxButtons.OK, MessageBoxIcon.Warning);

        internal void UpdateState(int index, string? layer, bool canUndo)
        {
            syncing = true;
            currentIndex = index;
            plan.SelectPath(index);
            list.BeginUpdate();
            try
            {
                for (int i = 0; i < rows.Length; i++)
                {
                    var item = list.Items[i];
                    var row = rows[i];
                    if (!row.Eligible)
                    {
                        item.SubItems[1].Text = "Excluded";
                        item.SubItems[3].Text = row.Path.Stations.Count == 0 ? "No plan" : "Plan only";
                        item.ForeColor = Color.DimGray;
                        continue;
                    }
                    item.SubItems[1].Text = row.Status != ReviewStatus.Pending ? row.Status.ToString() :
                        row.Issue is not null ? "Blocked" : row.Path.UsesEdgeElevation ? "Check Z" :
                        row.CheckCentreline ? "Check CL" : row.Ready ? "Ready" : "Unset";
                    item.SubItems[2].Text = row.Side?.ToString() ?? "—";
                    item.SubItems[3].Text = row.Path.IsReversed ? "Reversed" : "As drawn";
                    item.ForeColor = row.Status == ReviewStatus.Approved ? Color.DarkGreen :
                        row.Status == ReviewStatus.Skipped ? Color.DimGray :
                        row.Issue is not null || row.Path.UsesEdgeElevation || row.CheckCentreline ? Color.Firebrick :
                        row.Ready ? Color.SaddleBrown : SystemColors.WindowText;
                }
                list.Items[index].Selected = true;
                list.Items[index].Focused = true;
                list.EnsureVisible(index);
            }
            finally
            {
                list.EndUpdate();
                syncing = false;
            }
            int approved = rows.Count(r => r.Status == ReviewStatus.Approved);
            int skipped = rows.Count(r => r.Status == ReviewStatus.Skipped);
            int ready = rows.Count(r => r.Ready);
            int checks = rows.Count(r => r.NeedsCheck);
            int excluded = rows.Count(r => !r.Eligible);
            counts.Text = $"{rows.Length} selected    •    {excluded} excluded\n{approved} approved    •    {skipped} skipped";
            var focused = rows[index];
            string current = focused.Side is { } side ? $"{side} ({focused.Source})" : "Unset";
            selection.Text = $"Selected kerb {focused.Path.Handle}    •    {current}" +
                (focused.SuggestedSide is { } suggestion ? $"    •    CL suggested {suggestion}" : "");
            hint.ForeColor = focused.Issue is null ? Color.DarkSlateGray : Color.Firebrick;
            hint.Text = focused.Issue ?? "Double-click a row to fit it in the plan.";
            if (focused.Issue is null && focused.Match is { } match)
            {
                if (focused.Unset && !match.Side.HasValue)
                    hint.Text = match.Description + " Shift-click to place the block.";
                else if (focused.CheckCentreline)
                    hint.Text = match.Description + " Check the side before individual approval.";
                else if (match.Side.HasValue && match.Side == focused.PlanSide)
                    hint.Text = match.Description + " Check the triangles.";
            }
            if (focused.Path.Recovery is { } recovery)
            {
                hint.ForeColor = Color.Firebrick;
                hint.Text += $"\n{recovery.Summary}. Check Z before individual approval.";
            }
            foreach (var action in new[] { ReviewAction.Left, ReviewAction.Right, ReviewAction.Direction,
                         ReviewAction.Skip, ReviewAction.Zoom })
                buttons[action].Enabled = focused.Eligible;
            if (!focused.Eligible)
            {
                selection.Text = $"Kerb {focused.Path.Handle}    •    Excluded from generation";
                hint.ForeColor = Color.Firebrick;
                hint.Text = focused.Exclusion;
            }
            buttons[ReviewAction.Previous].Enabled = index > 0;
            buttons[ReviewAction.Next].Enabled = index < rows.Length - 1;
            buttons[ReviewAction.Flip].Enabled = focused.PlanSide.HasValue;
            buttons[ReviewAction.ClearSide].Enabled = focused.PlanSide.HasValue;
            buttons[ReviewAction.RestoreSuggestion].Enabled = focused.CanRestoreSuggestion;
            buttons[ReviewAction.Undo].Enabled = canUndo;
            buttons[ReviewAction.NextCheck].Enabled = checks > 0;
            buttons[ReviewAction.NextCheck].Text = $"Next check ({checks})";
            buttons[ReviewAction.ApproveReady].Enabled = ready > 0;
            buttons[ReviewAction.ApproveReady].Text = $"Approve ready ({ready})";
            buttons[ReviewAction.Approve].Enabled = focused.Side.HasValue && focused.Issue is null &&
                focused.Status != ReviewStatus.Approved;
            buttons[ReviewAction.BulkLeft].Enabled = buttons[ReviewAction.BulkRight].Enabled = rows.Any(r => r.Unset);
            buttons[ReviewAction.Markers].Enabled = layer is null && rows.Length > excluded;
            if (layer is not null)
                hint.Text += $"\nMarkers on {layer}";
            buttons[ReviewAction.Generate].Text = $"Generate approved ({approved})";
            buttons[ReviewAction.Generate].Enabled = approved > 0;
        }
    }

    internal enum ReportAction { Close, SelectFailed, SelectCandidates, SelectUnresolved }

    internal static ReportAction ShowReport(string title, IEnumerable<string> lines, int selectableFailures = 0,
        int candidates = 0)
    {
        using var report = new Form { Text = title, ClientSize = new Size(740, 400),
            StartPosition = FormStartPosition.CenterParent, Padding = new Padding(10) };
        var text = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = ScrollBars.Vertical, Lines = lines.ToArray() };
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true,
            FlowDirection = FlowDirection.RightToLeft };
        var close = new Button { Text = "Close", DialogResult = DialogResult.OK, AutoSize = true };
        var copy = new Button { Text = "Copy report", AutoSize = true };
        copy.Click += (_, _) =>
        {
            try
            {
                Clipboard.SetText(text.Text);
                copy.Text = "Copied";
            }
            catch (System.Runtime.InteropServices.ExternalException)
            {
                text.Focus();
                text.SelectAll();
                copy.Text = "Press Ctrl+C";
            }
        };
        actions.Controls.Add(close);
        actions.Controls.Add(copy);
        if (selectableFailures > 0)
            actions.Controls.Add(new Button { Text = $"Select failed ({selectableFailures})",
                DialogResult = DialogResult.Yes, AutoSize = true });
        if (candidates > 0)
        {
            actions.Controls.Add(new Button { Text = $"Select candidates ({candidates})",
                DialogResult = DialogResult.Retry, AutoSize = true });
            if (candidates < selectableFailures)
                actions.Controls.Add(new Button { Text = $"Select unresolved ({selectableFailures - candidates})",
                    DialogResult = DialogResult.No, AutoSize = true });
        }
        report.Controls.Add(text);
        report.Controls.Add(actions);
        report.AcceptButton = report.CancelButton = close;
        return Application.ShowModalDialog(report) switch
        {
            DialogResult.Yes => ReportAction.SelectFailed,
            DialogResult.Retry => ReportAction.SelectCandidates,
            DialogResult.No => ReportAction.SelectUnresolved,
            _ => ReportAction.Close
        };
    }
}
