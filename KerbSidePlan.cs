namespace Kerbs;

// All sides here refer to the original station order. Reversal in the reviewer
// changes the label used for output, never the physical side of a plan mark.
internal sealed class KerbSidePlan
{
    private const double Epsilon = 1e-7;
    private const double OnLine = 0.002; // includes the 1 mm chord error
    private static readonly PlanVector[] Rays = Enumerable.Range(0, 72)
        .Select(i => new PlanVector(Math.Cos(i * Math.PI / 36), Math.Sin(i * Math.PI / 36))).ToArray();

    internal readonly record struct Box(double Left, double Bottom, double Right, double Top)
    {
        internal bool Near(PlanVector p, double r) =>
            p.X + r >= Left && p.X - r <= Right && p.Y + r >= Bottom && p.Y - r <= Top;
    }

    internal sealed class Trace(PlanVector[] points)
    {
        internal PlanVector[] Points { get; } = points;
        internal Box Bounds { get; } = points.Length == 0
            ? new(double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity)
            : new(points.Min(p => p.X), points.Min(p => p.Y),
            points.Max(p => p.X), points.Max(p => p.Y));
    }

    internal Trace[] Traces { get; }
    internal Box Extents { get; }

    internal KerbSidePlan(IEnumerable<PreparedPath> paths)
    {
        Traces = paths.Select(path => new Trace(path.Stations.Select(s =>
            new PlanVector(s.Anchor.X, s.Anchor.Y)).ToArray())).ToArray();
        Extents = Traces.All(t => t.Points.Length == 0) ? new(-1, -1, 1, 1) : new(Traces.Min(t => t.Bounds.Left), Traces.Min(t => t.Bounds.Bottom),
            Traces.Max(t => t.Bounds.Right), Traces.Max(t => t.Bounds.Top));
    }

    internal static KerbSide Opposite(KerbSide side) =>
        side == KerbSide.Left ? KerbSide.Right : KerbSide.Left;

    private readonly record struct Span2(int Index, PlanVector A, double X, double Y, double Length);

    private IEnumerable<Span2> Nearby(PlanVector p, double radius)
    {
        for (int i = 0; i < Traces.Length; i++)
        {
            if (!Traces[i].Bounds.Near(p, radius))
                continue;
            var points = Traces[i].Points;
            for (int j = 1; j < points.Length; j++)
            {
                var a = points[j - 1];
                var b = points[j];
                if (Math.Min(a.X, b.X) > p.X + radius || Math.Max(a.X, b.X) < p.X - radius ||
                    Math.Min(a.Y, b.Y) > p.Y + radius || Math.Max(a.Y, b.Y) < p.Y - radius)
                    continue;
                double x = b.X - a.X, y = b.Y - a.Y;
                double length = double.Hypot(x, y);
                if (length > Epsilon)
                    yield return new(i, a, x / length, y / length, length);
            }
        }
    }

    // A direct pick puts the block towards the cursor. Never break a tie by row order.
    internal (int Index, KerbSide? Side)? Pick(PlanVector p, double radius)
    {
        double best = radius;
        int index = -1;
        KerbSide? side = null;
        bool tied = false;
        foreach (var span in Nearby(p, radius))
        {
            double x = p.X - span.A.X, y = p.Y - span.A.Y;
            double along = Math.Clamp(x * span.X + y * span.Y, 0, span.Length);
            double distance = double.Hypot(x - along * span.X, y - along * span.Y);
            if (distance > radius || distance > best + Epsilon)
                continue;
            double signed = span.X * y - span.Y * x;
            KerbSide? choice = Math.Abs(signed) <= OnLine ? null : signed > 0 ? KerbSide.Left : KerbSide.Right;
            if (index >= 0 && Math.Abs(distance - best) <= Epsilon)
            {
                tied |= index != span.Index;
                if (choice != side)
                    side = null;
                continue;
            }
            (index, side, best, tied) = (span.Index, choice, distance, false);
        }
        return index < 0 || tied ? null : (index, side);
    }

    internal sealed class RoadStroke(KerbSidePlan plan, double radius)
    {
        // A null vote is sticky for this stroke. Crossing the same kerb from
        // opposite sides must never make the mouse event order decide its side.
        internal Dictionary<int, KerbSide?> Choices { get; } = new();
        private PlanVector? previous;
        private readonly Hit[] hits = new Hit[Rays.Length];
        private readonly record struct Hit(int Index, double Distance, KerbSide? Side);

        internal void Add(PlanVector point)
        {
            var start = previous ?? point;
            double dx = point.X - start.X, dy = point.Y - start.Y;
            // Test the whole movement, even when a short return falls between samples.
            double distance = double.Hypot(dx, dy);
            if (distance > Epsilon)
            {
                foreach (var span in plan.Nearby(start, distance))
                {
                    double det = dx * span.Y - dy * span.X;
                    if (Math.Abs(det) < 1e-12)
                        continue;
                    double x = span.A.X - start.X, y = span.A.Y - start.Y;
                    double t = (x * span.Y - y * span.X) / det;
                    double along = (x * dy - y * dx) / det;
                    if (t >= 0 && t <= 1 && along >= -Epsilon && along <= span.Length + Epsilon)
                        Choices[span.Index] = null;
                }
            }
            int steps = Math.Max(1, (int)Math.Ceiling(distance / (radius * 0.35)));
            for (int i = 1; i <= steps; i++)
                Sample(new(start.X + dx * i / steps, start.Y + dy * i / steps));
            previous = point;
        }

        private void Sample(PlanVector p)
        {
            bool onEdge = false;
            Array.Fill(hits, new Hit(-1, radius, null));
            foreach (var span in plan.Nearby(p, radius))
            {
                double x = span.A.X - p.X, y = span.A.Y - p.Y;
                double cross = x * span.Y - y * span.X;
                double along = -(x * span.X + y * span.Y);
                if (Math.Abs(cross) <= OnLine && along >= 0 && along <= span.Length)
                {
                    Choices[span.Index] = null;
                    onEdge = true;
                    continue;
                }
                for (int i = 0; i < Rays.Length; i++)
                {
                    var ray = Rays[i];
                    double det = ray.X * span.Y - ray.Y * span.X;
                    if (Math.Abs(det) < 1e-12)
                        continue;
                    double distance = cross / det;
                    var best = hits[i];
                    if (distance < 0 || distance > radius || distance > best.Distance + Epsilon)
                        continue;
                    double position = (x * ray.Y - y * ray.X) / det;
                    if (position < -Epsilon || position > span.Length + Epsilon)
                        continue;
                    // Even oblique hits and already-reviewed paths block a ray.
                    // Only near-normal hits can assign a side, away from the road.
                    KerbSide? side = Math.Abs(det) < 0.8660254 ? null :
                        cross > 0 ? KerbSide.Right : KerbSide.Left;
                    if (best.Index >= 0 && Math.Abs(distance - best.Distance) <= Epsilon &&
                        (span.Index != best.Index || best.Side != side))
                        side = null;
                    hits[i] = new(span.Index, distance, side);
                }
            }
            if (onEdge)
                return;
            foreach (var hit in hits)
            {
                if (hit.Side is null)
                    continue;
                if (Choices.TryGetValue(hit.Index, out var existing) && existing != hit.Side)
                    Choices[hit.Index] = null;
                else
                    Choices[hit.Index] = hit.Side;
            }
        }
    }
}
