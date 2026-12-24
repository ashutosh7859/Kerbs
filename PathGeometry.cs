namespace Kerbs;

internal static class PathGeometry
{
    private const double DuplicateCutTolerance = 1e-7; // 0.1 micrometre in metre drawings
    private const double MinimumPlanLength = 1e-6;

    // Provisional limits for metre drawings, pending Civil 3D pilot verification.
    private const double PlanTolerance = 0.001;
    private const double ElevationTolerance = 0.001;
    private const double MaximumArcSpacing = 0.5;
    private const double MaximumArcAngle = Math.PI / 36;
    private const int MaximumStations = 20_000;
    private const int MaximumRefinementDepth = 20;

    internal static PreparedPath Prepare(
        PathSource source,
        Func<Point3, double>? elevation = null,
        Func<PathSegment, IReadOnlyList<double>>? breakFractions = null,
        double maximumLateralOffset = 0,
        bool refineLineElevations = false,
        bool centreline = false)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(source.Segments);
        if (!double.IsFinite(maximumLateralOffset) || maximumLateralOffset < 0)
            throw new ArgumentOutOfRangeException(nameof(maximumLateralOffset));

        int segmentCount = source.Segments.Count;
        if (segmentCount == 0)
            throw new InvalidOperationException("The path contains no segments.");
        if (segmentCount >= MaximumStations)
            throw StationLimitExceeded();

        Point3 start = source.Segments[0].Start;
        Point3 end = source.Segments[^1].End;
        if (!centreline && segmentCount > 1 && IsFinite(start) && IsFinite(end) &&
            double.Hypot(end.X - start.X, end.Y - start.Y) <= MinimumPlanLength)
        {
            throw new InvalidOperationException("Closed paths are unsupported.");
        }

        var segments = new SegmentGeometry[segmentCount];
        var sectionNormals = new PlanVector[segmentCount + 1];
        double minimumLeftArcRadius = double.PositiveInfinity;
        double minimumRightArcRadius = double.PositiveInfinity;
        for (int index = 0; index < segmentCount; index++)
        {
            PathSegment segment = source.Segments[index];
            var geometry = new SegmentGeometry(segment);
            segments[index] = geometry;
            if (geometry.HalfSweep > 0)
                minimumLeftArcRadius = Math.Min(minimumLeftArcRadius, geometry.ArcRadius);
            if (geometry.HalfSweep < 0)
                minimumRightArcRadius = Math.Min(minimumRightArcRadius, geometry.ArcRadius);
            if (index == 0)
                continue;

            if (segments[index - 1].Source.End != segment.Start)
                throw new InvalidOperationException($"The path is disconnected at vertex {index + 1}.");

            PlanVector incoming = segments[index - 1].TangentAt(1);
            PlanVector outgoing = segments[index].TangentAt(0);
            // Scale the bisector so its projection on either leg is one.
            // Rotating this vector 90° gives the intersection of the two unit offsets.
            double x = incoming.X + outgoing.X;
            double y = incoming.Y + outgoing.Y;
            double squaredLength = x * x + y * y;
            if (squaredLength <= 1e-12)
                throw new InvalidOperationException($"The turn at vertex {index + 1} doubles back on itself.");

            sectionNormals[index] = new PlanVector(2 * x / squaredLength, 2 * y / squaredLength);
        }

        sectionNormals[0] = segments[0].TangentAt(0);
        sectionNormals[^1] = segments[^1].TangentAt(1);
        var stations = new List<SectionStation>(segmentCount + 1)
        {
            new SectionStation(0, ApplyElevation(start, elevation, 0), sectionNormals[0])
        };

        double distance = 0;
        for (int index = 0; index < segmentCount; index++)
        {
            SegmentGeometry segment = segments[index];
            var intervalEnds = new SortedSet<double> { 1 };
            if (breakFractions is not null)
            {
                IReadOnlyList<double> fractions = breakFractions(segment.Source)
                    ?? throw new InvalidOperationException("The segment interval boundaries are missing.");
                foreach (double fraction in fractions)
                {
                    CheckFraction(fraction);
                    if (fraction > 0)
                        intervalEnds.Add(fraction);
                    if (intervalEnds.Count > MaximumStations - stations.Count)
                        throw StationLimitExceeded();
                }
            }

            AppendSegmentStations(segment, distance, sectionNormals[index], sectionNormals[index + 1], intervalEnds,
                segment.MaximumStepFraction(maximumLateralOffset), elevation, stations, refineLineElevations);
            distance += segment.Length;
        }

        return new PreparedPath(source.Handle, stations.AsReadOnly())
        {
            MinimumLeftArcRadius = minimumLeftArcRadius,
            MinimumRightArcRadius = minimumRightArcRadius
        };
    }

    internal static PreparedPath Reverse(PreparedPath path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var stations = new SectionStation[path.Stations.Count];
        double length = stations.Length == 0 ? 0 : path.Stations[^1].Distance;
        for (int index = 0; index < stations.Length; index++)
        {
            SectionStation original = path.Stations[stations.Length - 1 - index];
            var tangent = new PlanVector(-original.Tangent.X, -original.Tangent.Y);
            stations[index] = original with { Distance = length - original.Distance, Tangent = tangent };
        }

        return path with
        {
            Stations = Array.AsReadOnly(stations),
            MinimumLeftArcRadius = path.MinimumRightArcRadius,
            MinimumRightArcRadius = path.MinimumLeftArcRadius,
            IsReversed = !path.IsReversed
        };
    }

    internal static double GetPlanLength(PathSegment segment) => new SegmentGeometry(segment).Length;

    internal static Point3 Evaluate(PathSegment segment, double fraction)
    {
        CheckFraction(fraction);
        return new SegmentGeometry(segment).PointAt(fraction);
    }

    private static void AppendSegmentStations(
        SegmentGeometry segment,
        double startDistance,
        PlanVector startNormal,
        PlanVector endNormal,
        SortedSet<double> intervalEnds,
        double stepFraction,
        Func<Point3, double>? elevation,
        List<SectionStation> stations,
        bool refineLineElevations)
    {
        bool checkElevation = elevation is not null && (segment.HalfSweep != 0 || refineLineElevations);
        double intervalStart = 0;
        foreach (double intervalEnd in intervalEnds)
        {
            double intervalLength = intervalEnd - intervalStart;
            // Coverage has already checked every interval. Coalesce only redundant
            // interior samples, always keeping exact source vertices and their mitres.
            if (intervalEnd < 1)
            {
                if (intervalLength * segment.Length <= DuplicateCutTolerance &&
                    SameSample(stations[^1], StationAt(intervalEnd)))
                    continue;
                if ((1 - intervalEnd) * segment.Length <= DuplicateCutTolerance &&
                    SameSample(StationAt(intervalEnd), StationAt(1)))
                    continue;
            }

            double steps = Math.Ceiling(intervalLength / stepFraction);
            if (steps > MaximumStations - stations.Count)
                throw StationLimitExceeded();

            double previous = intervalStart;
            for (int index = 1; index <= (int)steps; index++)
            {
                double fraction = index == steps ? intervalEnd : intervalStart + intervalLength * (index / steps);
                SectionStation station = StationAt(fraction);
                AppendSpan(previous, fraction, station, 0);
                previous = fraction;
            }

            intervalStart = intervalEnd;
        }

        static bool SameSample(SectionStation a, SectionStation b) =>
            double.Hypot(a.Anchor.X - b.Anchor.X, a.Anchor.Y - b.Anchor.Y) <= DuplicateCutTolerance &&
            Math.Abs(a.Anchor.Z - b.Anchor.Z) <= DuplicateCutTolerance;

        SectionStation StationAt(double fraction)
        {
            double distance = startDistance + segment.Length * fraction;
            if (!double.IsFinite(distance))
                throw new InvalidOperationException("The cumulative path length is outside the supported range.");

            Point3 anchor = ApplyElevation(segment.PointAt(fraction), elevation, distance);
            if (fraction < 1 && segment.HalfSweep != 0)
                return new SectionStation(distance, anchor, segment.TangentAt(fraction));

            // Fan intermediate surface cuts between the two mitres. A perpendicular
            // cut close to an inside corner could otherwise cross the end section.
            PlanVector normal = fraction == 1 ? endNormal : new PlanVector(
                (1 - fraction) * startNormal.X + fraction * endNormal.X,
                (1 - fraction) * startNormal.Y + fraction * endNormal.Y);
            double scale = double.Hypot(normal.X, normal.Y);
            return new SectionStation(distance, anchor, new PlanVector(normal.X / scale, normal.Y / scale), scale);
        }

        void AppendSpan(double from, double to, SectionStation end, int depth)
        {
            SectionStation start = stations[^1];
            if (end.Distance <= start.Distance || (end.Anchor.X == start.Anchor.X && end.Anchor.Y == start.Anchor.Y))
                throw new InvalidOperationException($"Section stations coincide near {end.Distance:G17} m along the path.");
            if (stations.Count >= MaximumStations)
                throw StationLimitExceeded();

            double middleFraction = from + (to - from) / 2;
            if (checkElevation && middleFraction > from && middleFraction < to)
            {
                SectionStation middle = StationAt(middleFraction);
                double interpolated = start.Anchor.Z / 2 + end.Anchor.Z / 2;
                if (Math.Abs(middle.Anchor.Z - interpolated) > ElevationTolerance)
                {
                    if (depth == MaximumRefinementDepth)
                        throw new InvalidOperationException($"The path elevation cannot meet the sampling tolerance near {middle.Distance:G17} m.");

                    AppendSpan(from, middleFraction, middle, depth + 1);
                    AppendSpan(middleFraction, to, end, depth + 1);
                    return;
                }
            }

            stations.Add(end);
        }
    }

    private static Point3 ApplyElevation(Point3 point, Func<Point3, double>? elevation, double distance)
    {
        double height = elevation is null ? point.Z : elevation(point);
        if (!double.IsFinite(height))
            throw new InvalidOperationException($"The reference elevation is invalid at {distance:G17} m along the path.");
        return new Point3(point.X, point.Y, height);
    }

    private static bool IsFinite(Point3 point) =>
        double.IsFinite(point.X) && double.IsFinite(point.Y) && double.IsFinite(point.Z);

    private static void CheckFraction(double fraction)
    {
        if (!double.IsFinite(fraction) || fraction < 0 || fraction > 1)
            throw new ArgumentOutOfRangeException(nameof(fraction), "A segment fraction must be between 0 and 1.");
    }

    private static InvalidOperationException StationLimitExceeded() =>
        new($"The path needs more than {MaximumStations:N0} section stations.");

    private readonly struct SegmentGeometry
    {
        internal PathSegment Source { get; }
        internal double HalfSweep { get; }
        internal double Length { get; }
        internal double ArcRadius => Length / (2 * Math.Abs(HalfSweep));
        private PlanVector ChordDirection { get; }

        internal SegmentGeometry(PathSegment source)
        {
            if (!IsFinite(source.Start) || !IsFinite(source.End) || !double.IsFinite(source.Bulge))
                throw new InvalidOperationException("The path contains a nonfinite coordinate or bulge.");

            double dx = source.End.X - source.Start.X;
            double dy = source.End.Y - source.Start.Y;
            double chord = double.Hypot(dx, dy);
            if (!double.IsFinite(chord) || chord <= MinimumPlanLength)
                throw new InvalidOperationException("A segment has unusable horizontal length.");

            Source = source;
            HalfSweep = 2 * Math.Atan(source.Bulge);
            double bulge = Math.Abs(source.Bulge);
            double scaledBulge = bulge <= 1 ? bulge : 1 / bulge;
            // Obtain sin(|HalfSweep|) from bulge to keep the length stable near a full circle.
            double sine = 2 * scaledBulge / (1 + scaledBulge * scaledBulge);
            Length = bulge == 0 ? chord : chord * (Math.Abs(HalfSweep) / sine);
            if (Math.Abs(HalfSweep) >= Math.PI || !double.IsFinite(Length))
                throw new InvalidOperationException("An arc is outside the supported range.");

            ChordDirection = new PlanVector(dx / chord, dy / chord);
        }

        internal Point3 PointAt(double fraction)
        {
            if (fraction == 0)
                return Source.Start;
            if (fraction == 1)
                return Source.End;

            // Evaluate from the nearer endpoint to limit cancellation on long arcs.
            bool fromStart = fraction <= 0.5;
            Point3 origin = fromStart ? Source.Start : Source.End;
            double span = fromStart ? fraction : fraction - 1;
            double directionAngle = (fromStart ? fraction - 1 : fraction) * HalfSweep;
            PlanVector direction = Rotate(ChordDirection, directionAngle);
            double chord = Length * span * Sinc(span * HalfSweep);
            var point = new Point3(origin.X + chord * direction.X, origin.Y + chord * direction.Y,
                (1 - fraction) * Source.Start.Z + fraction * Source.End.Z);
            if (!IsFinite(point))
                throw new InvalidOperationException("A segment point is outside the supported coordinate range.");

            return point;
        }

        internal PlanVector TangentAt(double fraction) => Rotate(ChordDirection, (2 * fraction - 1) * HalfSweep);

        internal double MaximumStepFraction(double maximumLateralOffset)
        {
            if (HalfSweep == 0)
                return 1;

            double sweep = 2 * Math.Abs(HalfSweep);
            double radius = ArcRadius;
            double largerRadiusTerm = Math.Max(radius, maximumLateralOffset);
            double smallerRadiusTerm = Math.Min(radius, maximumLateralOffset);
            double sagittaRatio = 0.5 * PlanTolerance / largerRadiusTerm / (1 + smallerRadiusTerm / largerRadiusTerm);
            // Sagitta = 2 R sin²(angle / 4), with R bounded by radius plus the largest lateral offset.
            double angleForSagitta = sagittaRatio > 0 ? 4 * Math.Asin(Math.Sqrt(Math.Min(1, sagittaRatio))) : Math.PI;
            return Math.Min(1, Math.Min(MaximumArcSpacing / Length, Math.Min(MaximumArcAngle, angleForSagitta) / sweep));
        }

        private static double Sinc(double angle) => angle == 0 ? 1 : Math.Sin(angle) / angle;

        private static PlanVector Rotate(PlanVector vector, double angle)
        {
            (double sin, double cos) = Math.SinCos(angle);
            return new PlanVector(cos * vector.X - sin * vector.Y, sin * vector.X + cos * vector.Y);
        }
    }
}
