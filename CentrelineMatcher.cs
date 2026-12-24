namespace Kerbs;

internal enum CentrelineResult { Matched, Crossing, TooClose, Conflict, Insufficient }
internal readonly record struct CentrelineMatch(CentrelineResult Result, KerbSide? Side = null)
{
    internal string Description => Result switch
    {
        CentrelineResult.Matched => "Side suggested from the road centreline.",
        CentrelineResult.Crossing => "A centreline touches or crosses this kerb.",
        CentrelineResult.TooClose => "A parallel centreline is inside the minimum offset.",
        CentrelineResult.Conflict => "Centrelines suggest opposite sides.",
        _ => "Too little of this kerb has a clear centreline match."
    };
}

// Work in source order and plan metres. The direction of a guide is immaterial.
// Use chords, never section normals (these are fanned out at mitres).
internal sealed class CentrelineMatcher
{
    private const double ChordTolerance = 0.002; // Each prepared arc can deviate by 1 mm.
    private const double MinimumAlignment = 0.819152; // cos(35 degrees)
    private const double RequiredSupport = 0.70;
    private readonly double minimum, maximum;
    private readonly KerbSidePlan.Trace[] kerbs;
    private readonly SpatialIndex<Span> guides, obstacles;
    private readonly Action? checkCancellation;

    private readonly record struct Span(PlanVector A, PlanVector B, PlanVector? Previous = null, int TraceIndex = -1)
    {
        internal Bounds Box => Bounds.Between(A.X, A.Y, B.X, B.Y);
        internal PlanVector At(double f) => new(A.X + (B.X - A.X) * f, A.Y + (B.Y - A.Y) * f);

        // Only finite perpendicular feet count. At an exterior bend the nearest
        // point can be a shared vertex lying between the two segment normals.
        internal bool TryProject(PlanVector point, PlanVector tangent, out PlanVector foot)
        {
            PlanVector delta = B - A;
            double along = (point - A).Dot(delta);
            double lengthSquared = delta.Dot(delta);
            foot = A;
            if (along < 0)
                return Previous is { } previous && (point - A).Dot(A - previous) >= 0 &&
                    Aligned(A - previous, tangent);
            if (along > lengthSquared)
                return false;
            foot = At(along / lengthSquared);
            return true;
        }

        internal static bool Aligned(PlanVector a, PlanVector b) =>
            Math.Abs(a.Dot(b)) >= MinimumAlignment * a.Length * b.Length;

        internal bool Intersects(Span other, double tolerance)
        {
            // Separating axes of two finite line segments, including collinear overlap.
            return !Separates(other, tolerance) && !other.Separates(this, tolerance);
        }

        private bool Separates(Span other, double tolerance)
        {
            PlanVector d = B - A, u = other.A - A, v = other.B - A;
            double margin = tolerance * d.Length;
            double x = d.Cross(u), y = d.Cross(v);
            return Math.Min(x, y) > margin || Math.Max(x, y) < -margin ||
                Math.Max(d.Dot(u), d.Dot(v)) < -margin ||
                Math.Min(d.Dot(u), d.Dot(v)) > d.Dot(d) + margin;
        }
    }

    internal CentrelineMatcher(KerbSidePlan plan, KerbSidePlan.Trace[] centrelines,
        double minimum, double maximum, Action? checkCancellation = null)
    {
        if (!double.IsFinite(minimum) || !double.IsFinite(maximum) || minimum <= 0 || maximum < minimum)
            throw new ArgumentOutOfRangeException(nameof(minimum), "Enter positive offsets with maximum at least minimum.");
        this.minimum = minimum;
        this.maximum = maximum;
        this.checkCancellation = checkCancellation;
        kerbs = plan.Traces;
        guides = new(centrelines.SelectMany((trace, i) => Spans(trace, i)), s => s.Box, checkCancellation);
        obstacles = new(plan.Traces.SelectMany((trace, i) => Spans(trace, i)), s => s.Box, checkCancellation);
    }

    private static IEnumerable<Span> Spans(KerbSidePlan.Trace trace, int index)
    {
        var points = trace.Points;
        if (points.Length < 2) yield break;
        PlanVector? previous = points[0] == points[^1] ? points[^2] : null;
        for (int i = 1; i < points.Length; i++)
        {
            yield return new(points[i - 1], points[i], previous, index);
            previous = points[i - 1];
        }
    }

    // Split where a perpendicular foot enters or leaves a finite guide, or
    // crosses an offset limit. Even a short opposing guide then gets a vote.
    private void AddCuts(Span kerb, Span guide, SortedSet<double> cuts)
    {
        var axis = guide.B - guide.A;
        var direction = kerb.B - kerb.A;
        if (!Span.Aligned(axis, direction))
            return;
        var start = kerb.A - guide.A;
        double along = direction.Dot(axis);
        Add(-start.Dot(axis) / along);
        Add((axis.Dot(axis) - start.Dot(axis)) / along);
        double rate = axis.Cross(direction);
        if (rate == 0)
            return;
        double offset = axis.Cross(start);
        AddLimits((minimum - ChordTolerance) * axis.Length);
        AddLimits((maximum + ChordTolerance) * axis.Length);

        void AddLimits(double value)
        {
            Add((value - offset) / rate);
            Add((-value - offset) / rate);
        }
        void Add(double fraction)
        {
            if (fraction is > 0 and < 1)
                cuts.Add(fraction);
        }
    }

    internal CentrelineMatch Match(int index)
    {
        var trace = kerbs[index];
        double length = Spans(trace, index).Sum(s => (s.B - s.A).Length);
        double step = Math.Min(1, length / 5);
        double support = 0;
        KerbSide? side = null;
        int work = 0;
        var cuts = new SortedSet<double>();
        foreach (var kerb in Spans(trace, index))
        {
            if ((work++ & 255) == 0)
                checkCancellation?.Invoke();
            cuts.Clear();
            foreach (var guide in guides.Find(kerb.Box.Expand(maximum + ChordTolerance)))
            {
                if ((work++ & 255) == 0)
                    checkCancellation?.Invoke();
                if (kerb.Intersects(guide, ChordTolerance))
                    return new(CentrelineResult.Crossing);
                AddCuts(kerb, guide, cuts);
            }

            PlanVector delta = kerb.B - kerb.A;
            double span = delta.Length;
            double steps = Math.Ceiling(span / step);
            if (steps > 100_000)
                return new(CentrelineResult.Insufficient);
            for (int i = 1; i <= steps; i++)
                cuts.Add(i / steps);
            double from = 0;
            foreach (double to in cuts)
            {
                if ((work++ & 255) == 0)
                    checkCancellation?.Invoke();
                double weight = (to - from) * span;
                var point = kerb.At((from + to) / 2);
                from = to;
                if (weight < 1e-8)
                    continue;
                var box = Bounds.Between(point.X, point.Y, point.X, point.Y).Expand(maximum + ChordTolerance);
                bool supported = false;
                foreach (var guide in guides.Find(box))
                {
                    if ((work++ & 255) == 0)
                        checkCancellation?.Invoke();
                    PlanVector direction = guide.B - guide.A;
                    if (!Span.Aligned(delta, direction) || !guide.TryProject(point, delta, out var foot))
                        continue;
                    var offset = point - foot;
                    double distance = offset.Length;
                    double signed = delta.Cross(offset);
                    if (distance > maximum + ChordTolerance ||
                        Math.Abs(signed) < MinimumAlignment * span * distance ||
                        Blocked(kerb, new(point, foot)))
                        continue;
                    if (distance < minimum - ChordTolerance)
                        return new(CentrelineResult.TooClose);
                    var vote = signed > 0 ? KerbSide.Left : KerbSide.Right;
                    if (side.HasValue && side != vote)
                        return new(CentrelineResult.Conflict);
                    side = vote;
                    supported = true;
                }
                // Count a piece of road only once, even at overlapping junctions.
                if (supported)
                    support += weight;
            }
        }
        return side.HasValue && support >= RequiredSupport * length
            ? new(CentrelineResult.Matched, side)
            : new(CentrelineResult.Insufficient);
    }

    private bool Blocked(Span kerb, Span sight)
    {
        foreach (var other in obstacles.Find(sight.Box.Expand(1e-8)))
            if (other != kerb && sight.Intersects(other, 1e-8))
                return true;
        return false;
    }
}
