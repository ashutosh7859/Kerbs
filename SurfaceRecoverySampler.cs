namespace Kerbs;

// Only Civil 3D's "point not on entity" is recoverable. A failed API call,
// nonfinite elevation or disagreement with the mesh must remain a failure.
internal sealed class MissingSurfaceElevationException(string message, Exception? inner = null)
    : InvalidOperationException(message, inner);

internal sealed partial class SurfaceCoverage
{
    // State belongs to a single source. Never carry a successful lookup to a neighbour.
    private sealed class RecoverySampler(SurfaceCoverage surface, SurfaceSampling options)
    {
        private const double Precision = 1e-8; // metres, for shared mesh edges at survey coordinates
        private readonly double limit = options.Limit;
        internal SurfaceSampling Options => options;
        internal SurfaceRecovery? Recovery { get; private set; }

        internal double Sample(Point3 point)
        {
            var box = Bounds.Around(point);
            var xy = XY.Of(point);
            var region = surface.Locate(null, xy, box);
            if (region == Region.Hole)
                return options.Gaps ? Resolve(point, RecoveryKind.Hole).Point.Z :
                    throw new RecoveryDisabledException($"Borders indicate a surface hole at {Location(point)}.");
            if (region == Region.Exterior)
                return options.Exterior ? Resolve(point, RecoveryKind.Exterior).Point.Z :
                    throw new RecoveryDisabledException($"The path leaves the visible surface at {Location(point)}.");
            if (!surface.faces.Find(box).Any(f => f.Contains(xy)))
                return options.Gaps ? Resolve(point, RecoveryKind.MissingFace).Point.Z :
                    throw new RecoveryDisabledException($"Continuous coverage is unverified. No visible face at {Location(point)}.");
            try
            {
                return surface.ElevationAt(point);
            }
            catch (MissingSurfaceElevationException) when (options.Gaps)
            {
                return Resolve(point, RecoveryKind.MissingElevation).Point.Z;
            }
        }

        private readonly record struct Reference(Edge Edge, Point3 Point, Face Face);

        private Reference Resolve(Point3 point, RecoveryKind kind)
        {
            double best = double.PositiveInfinity;
            var nearest = new List<(Edge Edge, Point3 Foot)>();
            int? loop = null;
            foreach (var edge in surface.ReferenceEdges(Bounds.Around(point).Expand(limit), kind))
            {
                var foot = Project(point, edge);
                double distance = Distance(point, foot);
                if (distance > limit)
                    continue;
                if (loop.HasValue && loop != edge.Loop)
                    throw new InvalidOperationException($"Continuous coverage is ambiguous near multiple surface borders at {Location(point)}.");
                loop = edge.Loop;
                if (distance < best - Precision)
                    nearest.Clear();
                best = Math.Min(best, distance);
                if (distance <= best + Precision)
                    nearest.Add((edge, foot));
            }
            if (nearest.Count == 0)
            {
                double distanceMm = surface.NearestEdgeDistance(point, kind) * 1000;
                string edgeType = kind == RecoveryKind.MissingFace ? "visible mesh edge" : "extracted border";
                throw new InvalidOperationException($"Continuous coverage is unverified ({kind}) at {Location(point)}. " +
                    $"No visible surface reference within {options.LimitMillimetres} mm. " +
                    $"Nearest {edgeType} at this sample is {distanceMm:G7} mm away.");
            }

            // At a narrow hole two banks can be equally close. Do not select a
            // different road level just because a face was enumerated first.
            Reference? chosen = null;
            foreach (var (edge, foot) in nearest.OrderBy(n => Distance(point, n.Foot))
                         .ThenBy(n => n.Foot.X).ThenBy(n => n.Foot.Y))
            {
                if (Distance(point, foot) > best + Precision)
                    continue;
                var candidate = VerifyReference(point, edge, foot, kind);
                if (chosen is { } prior && Math.Abs(prior.Point.Z - candidate.Point.Z) > ElevationTolerance)
                    throw new InvalidOperationException($"Equally near visible surface references disagree at {Location(point)}.");
                chosen ??= candidate;
            }

            var reference = chosen!.Value;
            double offset = Distance(point, reference.Point);
            var kinds = (Recovery?.Kind ?? 0) | kind;
            Recovery = Recovery is null || offset > Recovery.Distance
                ? new(kinds, point, reference.Point, offset)
                : Recovery with { Kind = kinds };
            return reference;
        }

        private Reference VerifyReference(Point3 source, Edge edge, Point3 foot, RecoveryKind kind)
        {
            var box = Bounds.Around(foot);
            var xy = XY.Of(foot);
            if (kind == RecoveryKind.MissingFace && surface.Locate(null, xy, box) != Region.Covered)
                throw new InvalidOperationException($"Nearest visible surface face is outside the borders at {Location(foot)}.");

            Reference? verified = null;
            foreach (var face in surface.faces.Find(box.Expand(Precision)))
            {
                if (!face.Contains(xy, Precision))
                    continue;
                var query = foot;
                double z;
                try
                {
                    z = surface.ElevationAt(query);
                }
                catch (MissingSurfaceElevationException)
                {
                    // The host can reject the exact rim. Move at most 0.1 mm
                    // into this same visible face, still inside the user's limit.
                    XY inward = face.Centroid - xy;
                    double length = double.Hypot(inward.X, inward.Y);
                    if (length == 0)
                        continue;
                    double fraction = Math.Min(1, 0.0001 / length);
                    query = new(foot.X + fraction * inward.X, foot.Y + fraction * inward.Y, 0);
                    if (Distance(source, query) > limit || !face.Contains(XY.Of(query)) ||
                        surface.Locate(null, XY.Of(query), Bounds.Around(query)) != Region.Covered)
                        continue;
                    try { z = surface.ElevationAt(query); }
                    catch (MissingSurfaceElevationException) { continue; }
                }
                if (!MatchesElevation(face, query, z))
                    throw new InvalidOperationException($"The visible surface and reference elevation disagree at {Location(query)}.");
                if (verified.HasValue && Math.Abs(verified.Value.Point.Z - z) > ElevationTolerance)
                    throw new InvalidOperationException($"Visible surface faces give conflicting levels at {Location(foot)}.");
                if (verified == null || Distance(source, query) < Distance(source, verified.Value.Point))
                    verified = new(edge, query with { Z = z }, face);
            }
            return verified ?? throw new InvalidOperationException(
                $"No verified visible surface reference at {Location(foot)} for {kind} at {Location(source)}.");
        }

        internal void AddStations(PathSegment segment, double from, double to, List<double> stations,
            RecoveryKind kind, int depth = 0)
        {
            surface.checkCancellation?.Invoke();
            double mid = from + (to - from) / 2;
            Point3 middle = PathGeometry.Evaluate(segment, mid);
            if (stations.Count >= MaximumCuts || depth >= 24 || mid <= from || mid >= to)
                throw new InvalidOperationException($"Continuous coverage near the surface edge is unverified at {Location(middle)}.");

            var reference = Resolve(middle, kind);
            Point3 a = PathGeometry.Evaluate(segment, from);
            Point3 b = PathGeometry.Evaluate(segment, to);
            // Both feet must lie on one finite edge supported by one convex face.
            // Otherwise use the single verified point, a more conservative bound.
            // Distance is convex along a chord. Sagitta also bounds the intervening arc.
            double Bound(Point3 p)
            {
                var q = Project(p, reference.Edge);
                return reference.Face.Contains(XY.Of(q), Precision) ? Distance(p, q) : Distance(p, reference.Point);
            }
            double sweep = Math.Abs(4 * Math.Atan(segment.Bulge)) * (to - from);
            double chord = Distance(a, b);
            double sagitta = chord * Math.Tan(sweep / 4) / 2;
            if (sweep > Math.PI || Math.Max(Bound(a), Bound(b)) + sagitta > limit || chord > 0.25)
            {
                AddStations(segment, from, mid, stations, kind, depth + 1);
                AddStations(segment, mid, to, stations, kind, depth + 1);
                return;
            }
            stations.Add(to);
        }
    }
}
