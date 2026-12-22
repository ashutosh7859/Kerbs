using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace Kerbs;

internal sealed class KerbProfileDialog : Form
{
    private readonly Label summary = new()
    {
        AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(14, 3, 3, 3)
    };
    private readonly Button smallF = new() { Text = "Load F 150 × 300", AutoSize = true };
    private readonly Label note = new() { AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.DarkSlateGray };
    private readonly ComboBox typeChoice = new() { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
    private readonly TableLayoutPanel fields = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
    private readonly Dictionary<string, TextBox> entries = new(StringComparer.Ordinal);
    private readonly PreviewPanel preview = new() { Dock = DockStyle.Fill, BackColor = Color.White };
    private readonly Label error = new() { AutoSize = true, Dock = DockStyle.Fill, ForeColor = Color.DarkRed };
    private readonly Button use = new() { Text = "Use section", AutoSize = true, DialogResult = DialogResult.OK };
    private readonly CheckBox includeLocalGeometry = new()
    {
        AutoSize = true,
        Text = "Include local path geometry in usage log"
    };
    private bool updating;
    internal bool IncludeLocalGeometry => includeLocalGeometry.Checked;
    internal KerbProfile? Profile { get; private set; }

    internal KerbProfileDialog()
    {
        Text = "Kerb section";
        ClientSize = new Size(810, 535);
        MinimumSize = new Size(740, 455);
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 6
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 345));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);

        var selector = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2 };
        selector.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
        selector.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        selector.Controls.Add(new Label { Text = "Kerb type", Anchor = AnchorStyles.Left, AutoSize = true }, 0, 0);
        selector.Controls.Add(typeChoice, 1, 0);
        layout.Controls.Add(selector, 0, 0);
        layout.Controls.Add(summary, 1, 0);

        var inputScroll = new Panel { AutoScroll = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 8, 4) };
        inputScroll.Controls.Add(fields);
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 72));
        fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 28));
        layout.Controls.Add(inputScroll, 0, 1);
        preview.Margin = new Padding(14, 12, 0, 4);
        layout.Controls.Add(preview, 1, 1);
        layout.Controls.Add(note, 0, 2);
        layout.SetColumnSpan(note, 2);
        layout.Controls.Add(error, 0, 3);
        layout.SetColumnSpan(error, 2);

        var buttons = new FlowLayoutPanel
        {
            AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft
        };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var defaults = new Button { Text = "Reset defaults", AutoSize = true };
        defaults.Click += (_, _) => LoadDimensions();
        smallF.Click += (_, _) => LoadDimensions(useSmallF: true);
        buttons.Controls.AddRange([use, cancel, defaults, smallF]);
        layout.Controls.Add(includeLocalGeometry, 0, 4);
        layout.SetColumnSpan(includeLocalGeometry, 2);
        layout.Controls.Add(buttons, 0, 5);
        layout.SetColumnSpan(buttons, 2);
        AcceptButton = use;
        CancelButton = cancel;

        typeChoice.FormattingEnabled = true;
        typeChoice.Format += (_, e) =>
        {
            if (e.ListItem is KerbType type)
                e.Value = KerbProfiles.Name(type);
        };
        typeChoice.DataSource = Enum.GetValues<KerbType>();
        typeChoice.SelectedIndexChanged += (_, _) => LoadDimensions();
        LoadDimensions();
    }

    private KerbType SelectedType => (KerbType)typeChoice.SelectedItem!;

    private void LoadDimensions(bool useSmallF = false)
    {
        updating = true;
        smallF.Visible = SelectedType == KerbType.FlushF;
        note.Text = SelectedType switch
        {
            KerbType.UpstandB => "Type B measures the top to the front radius tangent. The rear corner is square by default.",
            KerbType.FlushD => "Type D shows a 150 mm rise despite the flush title. Confirm the assumed 30 mm setback and R20.",
            KerbType.FlushF => "Reset defaults loads 200 × 400 mm. Load F 150 × 300 selects the smaller detail.",
            KerbType.RolledJ1 => "The level approach is at the road edge. The upper curve meets the rear edge.",
            _ => ""
        };
        fields.SuspendLayout();
        while (fields.Controls.Count > 0)
            fields.Controls[0].Dispose();
        fields.RowStyles.Clear();
        fields.RowCount = 0;
        entries.Clear();
        AddRow(new Label { Text = "Dimension (mm)", AutoSize = true, Margin = new Padding(3, 2, 3, 7) });

        foreach (var dimension in KerbProfiles.Dimensions(SelectedType, useSmallF))
        {
            var box = new TextBox
            {
                AccessibleName = $"{dimension.Key} {dimension.Label} in millimetres",
                Dock = DockStyle.Fill,
                ReadOnly = !dimension.Editable,
                TabStop = dimension.Editable,
                Text = dimension.Default.ToString("G", CultureInfo.CurrentCulture)
            };
            box.TextChanged += (_, _) => OnDimensionEdited(dimension.Key);
            entries.Add(dimension.Key, box);
            AddRow(new Label
            {
                Text = $"{dimension.Key}  {dimension.Label}",
                AutoSize = true,
                Anchor = AnchorStyles.Left
            }, box);
        }

        fields.ResumeLayout();
        updating = false;
        ValidateSection();
    }

    private void AddRow(Control label, Control? value = null)
    {
        int row = fields.RowCount++;
        fields.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        fields.Controls.Add(label, 0, row);
        if (value is not null)
            fields.Controls.Add(value, 1, row);
    }

    private void OnDimensionEdited(string key)
    {
        if (updating)
            return;

        updating = true;
        try
        {
            if (SelectedType is (KerbType.UpstandB or KerbType.FlushD) && TryRead(key, out double value))
            {
                switch (key)
                {
                    case "Wt" when TryRead("b", out double batter):
                        SetValue("W", value + batter);
                        break;
                    case "W" when TryRead("b", out double batter):
                        SetValue("Wt", value - batter);
                        break;
                    case "b" when TryRead("W", out double width):
                        SetValue("Wt", width - value);
                        break;
                }
            }
        }
        finally
        {
            updating = false;
        }
        ValidateSection();
    }

    private void SetValue(string key, double value) =>
        entries[key].Text = value.ToString("G", CultureInfo.CurrentCulture);

    private bool TryRead(string key, out double value) =>
        double.TryParse(entries[key].Text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
        && double.IsFinite(value);

    private void ValidateSection()
    {
        try
        {
            var values = new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (string key in entries.Keys)
            {
                if (!TryRead(key, out double value))
                    throw new ArgumentException($"Enter a number for {key}.");
                values.Add(key, value);
            }
            Profile = KerbProfiles.Build(SelectedType, values);
            summary.Text = $"Precast block   {values["W"]:0.##} × {values["Hu"] + values["D"]:0.##} mm (width × height)";
            error.Text = "";
        }
        catch (ArgumentException exception)
        {
            Profile = null;
            summary.Text = "Precast block at the road edge";
            error.Text = exception.Message;
        }

        use.Enabled = Profile is not null;
        preview.Profile = Profile;
        preview.Invalidate();
    }

    private sealed class PreviewPanel : Panel
    {
        internal KerbProfile? Profile { get; set; }

        internal PreviewPanel() => DoubleBuffered = true;

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Profile is not { } profile || Width < 80 || Height < 80)
                return;

            var outline = profile.Outline;
            double minX = outline.Min(point => point.IntoKerb);
            double maxX = outline.Max(point => point.IntoKerb);
            double minY = outline.Min(point => point.Height);
            double maxY = Math.Max(0, outline.Max(point => point.Height));
            double scale = Math.Min((Width - 90) / (maxX - minX), (Height - 70) / (maxY - minY));
            if (!(scale > 0))
                return;

            double left = (Width - (maxX - minX) * scale) / 2;
            double top = (Height - (maxY - minY) * scale) / 2;
            PointF DrawPoint(ProfilePoint point) => new(
                (float)(left + (point.IntoKerb - minX) * scale),
                (float)(top + (maxY - point.Height) * scale));

            var graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            PointF[] polygon = outline.Select(DrawPoint).ToArray();
            using var fill = new SolidBrush(Color.FromArgb(210, 225, 230));
            using var edge = new Pen(Color.FromArgb(30, 67, 80), 2);
            graphics.FillPolygon(fill, polygon);
            graphics.DrawPolygon(edge, polygon);

            PointF anchor = DrawPoint(new ProfilePoint(0, 0));
            using var roadLine = new Pen(Color.FromArgb(110, 122, 130)) { DashStyle = DashStyle.Dash };
            graphics.DrawLine(roadLine, 8, anchor.Y, anchor.X, anchor.Y);
            using var datum = new SolidBrush(Color.Firebrick);
            graphics.FillEllipse(datum, anchor.X - 3, anchor.Y - 3, 6, 6);
            graphics.DrawString("(0, 0)", Font, datum, Math.Max(4, anchor.X - 35), anchor.Y + 8);
        }
    }
}
