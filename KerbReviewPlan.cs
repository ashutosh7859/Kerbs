using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Kerbs;

internal static partial class KerbReview
{
    private sealed record PlanEdit(int? Single, IReadOnlyDictionary<int, KerbSide?> Choices);
    private enum PlanTool { Inspect, RoadBrush, PlaceOne }

    private sealed class ReviewPlan : Control
    {
        private readonly ReviewRow[] rows;
        private readonly KerbSidePlan plan;
        private readonly KerbSidePlan.Trace[] guides;
        private readonly double guideReach;
        private PlanVector centre;
        private double scale;
        private bool fitAll = true;
        private Point? cursor, pan;
        private bool drawing;
        private PlanTool gesture;
        private KerbSidePlan.RoadStroke? stroke;
        private Dictionary<int, KerbSide?> preview = new();
        private int? picked;
        private int current;
        internal PlanTool Tool { get; set; }
        internal double Radius { get; set; } = 8;
        internal Action<PlanEdit>? Edited { get; set; }

        internal ReviewPlan(ReviewRow[] rows, KerbSidePlan plan, KerbSidePlan.Trace[] guides, double guideReach)
        {
            this.rows = rows;
            this.plan = plan;
            this.guides = guides;
            this.guideReach = guideReach;
            DoubleBuffered = true;
            ResizeRedraw = true;
            BackColor = Color.FromArgb(20, 33, 46);
            Cursor = Cursors.Cross;
            Dock = DockStyle.Fill;
            Margin = Padding.Empty;
        }

        internal void SelectPath(int index)
        {
            current = index;
            ResetGesture();
        }

        internal void Frame(int? index = null)
        {
            if (index is int selected && plan.Traces[selected].Points.Length == 0)
                return;
            fitAll = index is null;
            var box = index is int i ? plan.Traces[i].Bounds : plan.Extents;
            centre = new((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
            // A short isolated kerb can otherwise fill the view with its guide off screen.
            // Keep long roads outside the search band from shrinking the whole review.
            scale = Math.Min(Math.Max(1, Width - 64) / Math.Max(2, box.Right - box.Left + 2 * guideReach),
                Math.Max(1, Height - 86) / Math.Max(2, box.Top - box.Bottom + 2 * guideReach));
            ResetGesture();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (fitAll)
                Frame();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (fitAll && plan is not null)
                Frame();
        }

        private PlanVector World(Point p) =>
            new(centre.X + (p.X - Width * 0.5) / scale, centre.Y - (p.Y - Height * 0.5) / scale);

        private PointF ScreenPoint(PlanVector p) =>
            new((float)(Width * 0.5 + (p.X - centre.X) * scale), (float)(Height * 0.5 - (p.Y - centre.Y) * scale));

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (drawing || pan.HasValue)
                return;
            var anchor = World(e.Location);
            fitAll = false;
            scale = Math.Clamp(scale * Math.Pow(1.25, e.Delta / 120d), 0.01, 2000);
            var moved = World(e.Location);
            centre = new(centre.X + anchor.X - moved.X, centre.Y + anchor.Y - moved.Y);
            Suggest(e.Location);
        }

        private void Suggest(Point p)
        {
            cursor = p;
            picked = null;
            if (!drawing)
            {
                gesture = ModifierKeys.HasFlag(Keys.Shift) ? PlanTool.PlaceOne : Tool;
                stroke = null;
            }
            if (gesture != PlanTool.RoadBrush)
            {
                var hit = plan.Pick(World(p), (gesture == PlanTool.Inspect ? 16 : 32) / scale);
                preview = new();
                if (hit is { } selection)
                {
                    picked = selection.Index;
                    if (gesture == PlanTool.PlaceOne && rows[selection.Index].Eligible)
                        preview[selection.Index] = selection.Side;
                }
            }
            else
            {
                stroke ??= new(plan, Radius);
                stroke.Add(World(p));
                preview = stroke.Choices;
            }
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (drawing || pan.HasValue)
                return;
            Focus();
            if (e.Button == MouseButtons.Middle)
            {
                ResetGesture();
                pan = e.Location;
                Capture = true;
                Cursor = Cursors.SizeAll;
            }
            else if (e.Button == MouseButtons.Left)
            {
                Suggest(e.Location);
                drawing = true;
                Capture = true;
            }
            else if (e.Button == MouseButtons.Right && plan.Pick(World(e.Location), 20 / scale) is { } hit)
            {
                var side = rows[hit.Index].PlanSide;
                var choices = new Dictionary<int, KerbSide?>();
                if (side.HasValue)
                    choices[hit.Index] = KerbSidePlan.Opposite(side.Value);
                ResetGesture();
                Edited?.Invoke(new(hit.Index, choices));
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (pan is Point start)
            {
                fitAll = false;
                centre = new(centre.X - (e.X - start.X) / scale, centre.Y + (e.Y - start.Y) / scale);
                pan = e.Location;
                Invalidate();
            }
            else if (!ClientRectangle.Contains(e.Location))
                ResetGesture();
            else if (cursor != e.Location)
                Suggest(e.Location);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Middle)
            {
                ResetGesture();
                return;
            }
            if (e.Button != MouseButtons.Left || !drawing)
                return;
            if (!ClientRectangle.Contains(e.Location))
            {
                ResetGesture();
                return;
            }
            if (cursor != e.Location)
                Suggest(e.Location);
            var edit = new PlanEdit(picked, preview);
            ResetGesture();
            if (edit.Single.HasValue || edit.Choices.Any(pair => rows[pair.Key].Unset && pair.Value.HasValue))
                Edited?.Invoke(edit);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (!drawing && !pan.HasValue)
                ResetGesture();
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && (drawing || pan.HasValue))
                ResetGesture();
        }

        internal bool ResetGesture()
        {
            bool active = drawing || pan.HasValue;
            cursor = pan = null;
            drawing = false;
            stroke = null;
            preview = new();
            picked = null;
            Cursor = Cursors.Cross;
            if (active)
                Capture = false;
            Invalidate();
            return active;
        }

        private static Color Colour(ReviewRow row) =>
            !row.Eligible ? Color.LightGray :
            row.Status == ReviewStatus.Skipped ? Color.SlateGray :
            row.Status == ReviewStatus.Approved ? Color.FromArgb(78, 225, 160) :
            row.Issue is not null || row.Path.UsesEdgeElevation || row.CheckCentreline ? Color.Salmon :
            row.Ready ? Color.FromArgb(255, 190, 82) : Color.FromArgb(163, 191, 216);

        protected override void OnPaint(PaintEventArgs e)
        {
            if (scale <= 0)
                return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (gesture == PlanTool.RoadBrush && cursor is Point p)
            {
                float r = (float)(Radius * scale);
                using var fill = new SolidBrush(Color.FromArgb(25, Color.Cyan));
                using var rim = new Pen(Color.CadetBlue) { DashStyle = DashStyle.Dash };
                g.FillEllipse(fill, p.X - r, p.Y - r, r * 2, r * 2);
                g.DrawEllipse(rim, p.X - r, p.Y - r, r * 2, r * 2);
            }

            using var line = new Pen(Color.White, 2) { LineJoin = LineJoin.Round };
            using var focus = new Pen(Color.FromArgb(130, Color.White), 6) { LineJoin = LineJoin.Round };
            using var marker = new SolidBrush(Color.White);
            double viewRadius = (Math.Max(Width, Height) / 2d + 12) / scale;
            using var guidePen = new Pen(Color.FromArgb(182, 150, 232), 1.5f) { DashStyle = DashStyle.Dash };
            foreach (var guide in guides)
                if (guide.Bounds.Near(centre, viewRadius))
                    g.DrawLines(guidePen, Array.ConvertAll(guide.Points, ScreenPoint));
            int proposed = 0, conflicts = 0;
            // Keep the selected side visible even if a second kerb shares its XY.
            for (int order = 1; order <= rows.Length; order++)
            {
                int i = (current + order) % rows.Length;
                var row = rows[i];
                var side = row.PlanSide;
                Color colour = Colour(row);
                if (preview.TryGetValue(i, out var vote) && (gesture == PlanTool.PlaceOne || row.Unset))
                {
                    if (vote.HasValue)
                    {
                        proposed++;
                        colour = Color.Cyan;
                        side = vote;
                    }
                    else if (gesture == PlanTool.RoadBrush)
                    {
                        conflicts++;
                        colour = Color.Salmon;
                    }
                }
                var trace = plan.Traces[i];
                if (!trace.Bounds.Near(centre, viewRadius))
                    continue;
                PointF[] points = Array.ConvertAll(trace.Points, ScreenPoint);
                if (i == current || i == picked)
                    g.DrawLines(focus, points);
                line.Color = marker.Color = colour;
                line.DashStyle = row.Eligible ? DashStyle.Solid : DashStyle.Dash;
                g.DrawLines(line, points);
                if (side.HasValue && (row.Status != ReviewStatus.Skipped || i == current || colour == Color.Cyan))
                    DrawSide(g, points, marker, side.Value);
            }
            string info = cursor == null ? $"Selected   {rows[current].Path.Handle}" :
                gesture == PlanTool.Inspect ? picked is int j
                    ? $"{rows[j].Path.Handle}    {rows[j].Side?.ToString() ?? "Unset"}    Click to inspect"
                    : "Click a kerb to inspect its side" :
                gesture == PlanTool.PlaceOne ? picked is int k ? $"{rows[k].Path.Handle}    " +
                    (proposed == 0 ? "Move off the line to choose a side" : "Place block here") : "Point beside a kerb" :
                $"{proposed} proposed" + (conflicts == 0 ? "" : $"    {conflicts} ambiguous");
            var size = TextRenderer.MeasureText(info, Font);
            TextRenderer.DrawText(g, info, Font, new Rectangle(8, 8, size.Width + 12, size.Height + 6),
                Color.White, BackColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }

        // Space the teeth by distance on screen, independent of TIN cut density.
        private static void DrawSide(Graphics g, PointF[] points, Brush brush, KerbSide side)
        {
            double length = 0;
            for (int i = 1; i < points.Length; i++)
                length += double.Hypot(points[i].X - points[i-1].X, points[i].Y - points[i-1].Y);
            if (length == 0)
                return;
            double spacing = length / Math.Max(1, Math.Ceiling(length / 34));
            double next = spacing / 2;
            var clip = g.VisibleClipBounds;
            clip.Inflate(10, 10);
            var triangle = new PointF[3];
            double sign = side == KerbSide.Left ? 1 : -1;
            for (int i = 1; i < points.Length; i++)
            {
                var a = points[i - 1];
                double dx = points[i].X - a.X, dy = points[i].Y - a.Y;
                double span = double.Hypot(dx, dy);
                if (span == 0)
                    continue;
                dx /= span;
                dy /= span;
                while (next < span)
                {
                    double x = a.X + next * dx, y = a.Y + next * dy;
                    next += spacing;
                    if (!clip.Contains((float)x, (float)y))
                        continue;
                    triangle[0] = new((float)(x - 4 * dx), (float)(y - 4 * dy));
                    triangle[1] = new((float)(x + 4 * dx), (float)(y + 4 * dy));
                    triangle[2] = new((float)(x + sign * 8 * dy), (float)(y - sign * 8 * dx));
                    g.FillPolygon(brush, triangle);
                }
                next -= span;
            }
        }
    }
}
