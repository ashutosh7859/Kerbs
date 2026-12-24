namespace Kerbs;

internal sealed class RecoveryDisabledException(string message) : InvalidOperationException(message);

internal sealed record SurfaceCheck(string? Failure, SurfaceRecovery? Applied = null,
    SurfaceRecovery? Preview = null, string? PreviewFailure = null)
{
    internal static IEnumerable<string> Summary(IReadOnlyList<SurfaceCheck> results, SurfaceSampling sampling)
    {
        int failed = results.Count(c => c.Failure != null);
        int applied = results.Count(c => c.Applied != null);
        yield return $"{results.Count} checked, {failed} failed, {results.Count - failed} passed ({applied} need individual review).";
        if (failed == 0 || sampling.Exterior && sampling.Gaps)
            yield break;

        var candidates = results.Where(c => c.Preview != null).Select(c => c.Preview!.Kind).ToArray();
        int exterior = candidates.Count(kind => kind == RecoveryKind.Exterior);
        int gaps = candidates.Count(kind => !kind.HasFlag(RecoveryKind.Exterior));
        int both = candidates.Length - exterior - gaps;
        yield return $"Recovery preview with Exterior and Gaps on at {sampling.PreviewOptions.LimitMillimetres} mm. " +
            $"{candidates.Length} of {failed} failed paths would pass coverage with individual review, " +
            $"{failed - candidates.Length} remain unresolved.";
        if (candidates.Length > 0)
        {
            yield return $"Preview paths by option needed — Exterior only {exterior}, Gaps only {gaps}, both {both}.";
            yield return "Preview only. Enable the required options in KERBS and check each recovered path.";
        }
    }
}

internal sealed partial class SurfaceCoverage
{
    private const int MaximumCuts = 20_000;
    private const double ElevationTolerance = 0.001;

    private readonly Func<Point3, double> lookupElevation;
    private readonly Action? checkCancellation;
    private readonly SpatialIndex<Face> faces;
    private readonly SpatialIndex<Edge> borders;

    private SurfaceCoverage(Func<Point3, double> lookupElevation, List<Face> faces, List<Edge> borders,
        Action? checkCancellation)
    {
        this.lookupElevation = lookupElevation;
        this.checkCancellation = checkCancellation;
        this.faces = new(faces, face => face.Bounds, checkCancellation);
        this.borders = new(borders, edge => edge.Bounds, checkCancellation);
    }

    internal double ElevationAt(Point3 point)
    {
        double elevation = lookupElevation(point);
        if (!double.IsFinite(elevation))
            throw new InvalidOperationException($"The surface returned an invalid elevation at {Location(point)}.");
        return elevation;
    }

    internal PreparedPath PreparePath(PathSource source, double maximumLateralOffset, SurfaceSampling sampling)
    {
        if (!sampling.Enabled)
            return PathGeometry.Prepare(source, ElevationAt, GetBreakFractions, maximumLateralOffset);

        var sampler = new RecoverySampler(this, sampling);
        var path = PathGeometry.Prepare(source, sampler.Sample,
            segment => GetBreakFractions(segment, sampler), maximumLateralOffset, refineLineElevations: true);
        return path with { Recovery = sampler.Recovery };
    }

    // KERBSCHECK only. A preview never returns a path for generation, changes the
    // requested result or increases the operator's distance limit.
    internal SurfaceCheck CheckPath(PathSource source, SurfaceSampling sampling)
    {
        try
        {
            var path = PreparePath(source, maximumLateralOffset: 0, sampling);
            return new(null, Applied: path.Recovery);
        }
        catch (InvalidOperationException ex) when ((!sampling.Exterior || !sampling.Gaps) &&
            ex is RecoveryDisabledException or MissingSurfaceElevationException)
        {
            checkCancellation?.Invoke();
            try
            {
                // Test the whole path. A second gap may be wider than the first
                // reported interval or require the other recovery option.
                var preview = PreparePath(source, 0, sampling.PreviewOptions);
                return preview.Recovery is { } reference
                    ? new(ex.Message, Preview: reference)
                    : new(ex.Message, PreviewFailure: "Could not reproduce the original coverage failure.");
            }
            catch (Exception failure) when (failure is InvalidOperationException or ArgumentException or ArithmeticException)
            {
                return new(ex.Message, PreviewFailure: failure.Message);
            }
        }
    }

    internal IReadOnlyList<double> GetBreakFractions(PathSegment segment) => GetBreakFractions(segment, null);

    private IReadOnlyList<double> GetBreakFractions(PathSegment segment, RecoverySampler? sampler)
    {
        var curve = new SegmentPlan(segment);
        var edges = new HashSet<Edge>();
        var cuts = new SortedSet<double> { 0, 1 };
        int candidateCount = 0;

        void AddEdge(Edge edge)
        {
            if ((candidateCount++ & 255) == 0)
                checkCancellation?.Invoke();
            if (!edge.Bounds.Intersects(curve.SearchBounds) || !edges.Add(edge.Ordered))
                return;

            curve.Intersect(edge, cuts);
            if (cuts.Count > MaximumCuts)
                throw new InvalidOperationException("Continuous coverage is unverified because the path exceeds the surface crossing limit.");
        }

        foreach (Edge edge in borders.Find(curve.SearchBounds))
            AddEdge(edge);
        foreach (Face face in faces.Find(curve.SearchBounds))
        {
            AddEdge(face.AB);
            AddEdge(face.BC);
            AddEdge(face.CA);
            if (face.Grid != null)
                AddEdge(face.Grid.OtherDiagonal);
        }

        // Coverage is constant between these analytic intersections. Do not merge nearby
        // crossings: the open interval between them can be a hole in the surface.
        var stations = new List<double>(cuts.Count) { 0 };
        double start = 0;
        foreach (double end in cuts.Skip(1))
        {
            if ((candidateCount++ & 255) == 0)
                checkCancellation?.Invoke();
            double middle = start + (end - start) / 2;
            Point3 world = PathGeometry.Evaluate(segment, middle);
            if (middle <= start || middle >= end)
                throw new InvalidOperationException($"Continuous coverage is unverified between indistinguishable surface crossings near {Location(world)}.");

            XY local = curve.LocalPoint(middle);
            Bounds searchPoint = Bounds.Around(world);
            Face? face = faces.Find(searchPoint).FirstOrDefault(candidate => candidate.Contains(curve, local));
            Region region = Locate(curve, local, searchPoint);
            if (region != Region.Covered || face == null)
            {
                if (region == Region.Hole && sampler?.Options.Gaps != true)
                    throw HoleReport(segment, end - start, world, face);
                if (region == Region.Exterior && sampler?.Options.Exterior != true)
                    throw new RecoveryDisabledException($"The path leaves the visible surface at {Location(world)}.");
                if (region == Region.Covered && sampler?.Options.Gaps != true)
                    throw new RecoveryDisabledException($"Continuous coverage is unverified. No visible face at {Location(world)}.");

                RecoveryKind kind = region == Region.Hole ? RecoveryKind.Hole :
                    region == Region.Exterior ? RecoveryKind.Exterior : RecoveryKind.MissingFace;
                sampler!.AddStations(segment, start, end, stations, kind);
                start = end;
                continue;
            }

            try
            {
                VerifyElevation(face, world);
            }
            catch (MissingSurfaceElevationException) when (sampler?.Options.Gaps == true)
            {
                sampler.AddStations(segment, start, end, stations, RecoveryKind.MissingElevation);
                start = end;
                continue;
            }

            // A planar face projects contact-arc sagitta into Z by at most its gradient.
            double subdivisions = face.Grid == null
                ? curve.GradeSubdivisions(end - start, face.Gradient)
                : curve.GridSubdivisions(end - start, face.Grid);
            if (!double.IsFinite(subdivisions) || subdivisions > MaximumCuts - stations.Count)
                throw new InvalidOperationException($"The surface grade requires too many stations near {Location(world)}.");
            for (int i = 1; i <= (int)subdivisions; i++)
            {
                double next = i == subdivisions ? end : start + (end - start) * (i / subdivisions);
                if (face.Grid != null && subdivisions > 1)
                {
                    double previous = stations[^1];
                    var midpoint = PathGeometry.Evaluate(segment, previous + (next - previous) / 2);
                    try
                    {
                        VerifyElevation(face, midpoint);
                    }
                    catch (MissingSurfaceElevationException) when (sampler?.Options.Gaps == true)
                    {
                        sampler.AddStations(segment, previous, next, stations, RecoveryKind.MissingElevation);
                        continue;
                    }
                }
                stations.Add(next);
            }
            start = end;
        }
        return stations;
    }

    private static bool MatchesElevation(Face face, Point3 point, double elevation) =>
        face.Grid?.Matches(point, elevation) ??
        Math.Abs(elevation - face.ElevationAt(XY.Of(point))) <= ElevationTolerance;

    private void VerifyElevation(Face face, Point3 point)
    {
        if (MatchesElevation(face, point, ElevationAt(point)))
            return;
        if (face.Grid == null)
            throw new InvalidOperationException($"Continuous coverage is unverified because the visible TIN and surface lookup disagree at {Location(point)}.");
        throw new InvalidOperationException($"Grid interpolation is unverified at {Location(point)}.");
    }

    // A border parity result alone says nothing about the width of a gap.
    // Gather independent evidence at the actual reported XY, without projecting Z.
    private InvalidOperationException HoleReport(PathSegment segment, double fraction, Point3 point, Face? face)
    {
        double length = PathGeometry.GetPlanLength(segment) * fraction;
        double distance = NearestEdgeDistance(point, RecoveryKind.Hole);
        string reason = "Borders indicate a surface hole";
        string evidence;
        try
        {
            double elevation = ElevationAt(point);
            string z = $"Surface Z={elevation:G12} m";
            if (face is null)
                evidence = $"{z}, no visible face.";
            else if (MatchesElevation(face, point, elevation))
            {
                reason = "Border conflict (surface hole indicated)";
                evidence = $"{z} agrees with the visible face within 1 mm.";
            }
            else
                evidence = $"{z} disagrees with the visible face.";
        }
        catch (InvalidOperationException)
        {
            evidence = face is null ? "No visible face or usable Z." : "Visible face present, Z unavailable.";
        }

        return new RecoveryDisabledException($"{reason} at {Location(point)}. " +
            $"Tested interval {Millimetres(length)} along path. Nearest border {Millimetres(distance)} from midpoint. {evidence}");

        static string Millimetres(double metres) => metres < 1e-6 ? "<0.001 mm" : $"{metres * 1000:G6} mm";
    }

    private IEnumerable<Edge> ReferenceEdges(Bounds box, RecoveryKind kind)
    {
        if (kind == RecoveryKind.MissingFace)
        {
            // A gap in the mesh can lack an extracted border. From outside
            // the visible mesh its closest point lies on a finite face edge.
            foreach (var face in faces.Find(box))
            {
                yield return face.AB;
                yield return face.BC;
                yield return face.CA;
            }
        }
        else
        {
            foreach (var edge in borders.Find(box))
                yield return edge;
        }
    }

    // Distance for reporting only. Never borrow an elevation from this search.
    private double NearestEdgeDistance(Point3 point, RecoveryKind kind)
    {
        var box = Bounds.Around(point);
        double best = double.PositiveInfinity;
        // Both indexes are nonempty. A hit in a corner of the search square
        // need not be nearest until its distance fits inside the inscribed circle.
        for (double radius = 0.05; double.IsFinite(radius); radius *= 4)
        {
            checkCancellation?.Invoke();
            foreach (Edge edge in ReferenceEdges(box.Expand(radius), kind))
                best = Math.Min(best, Distance(point, Project(point, edge)));
            if (best <= radius)
                return best;
        }
        throw new InvalidOperationException($"Continuous coverage is unverified. Border distance unavailable at {Location(point)}.");
    }

    private enum Region { Covered, Hole, Exterior }

    private Region Locate(SegmentPlan? curve, XY point, Bounds searchPoint)
    {
        var ray = new Bounds(searchPoint.MinX, searchPoint.MinY, double.PositiveInfinity, searchPoint.MaxY);
        // Keep parity per extracted loop. Even parity inside nested loops is a hole.
        var containing = new HashSet<int>();
        XY origin = curve?.Origin ?? default;
        foreach (Edge edge in borders.Find(ray))
        {
            XY a = edge.A - origin;
            XY b = edge.B - origin;
            double side = curve?.SideOf(edge, point) ?? (b - a).Cross(point - a);
            if (side == 0 && Bounds.Between(a.X, a.Y, b.X, b.Y).Contains(point.X, point.Y))
                return Region.Covered;
            if ((a.Y > point.Y) != (b.Y > point.Y) && (b.Y > a.Y ? side > 0 : side < 0))
            {
                if (!containing.Add(edge.Loop))
                    containing.Remove(edge.Loop);
            }
        }
        return containing.Count == 0 ? Region.Exterior :
            containing.Count % 2 == 0 ? Region.Hole : Region.Covered;
    }

    private static Point3 Project(Point3 point, Edge edge)
    {
        XY delta = edge.B - edge.A;
        double t = Math.Clamp((XY.Of(point) - edge.A).Dot(delta) / delta.Dot(delta), 0, 1);
        if (t == 1)
            return new Point3(edge.B.X, edge.B.Y, point.Z);
        return new Point3(edge.A.X + t * delta.X, edge.A.Y + t * delta.Y, point.Z);
    }

    private static double Distance(Point3 a, Point3 b) => double.Hypot(a.X - b.X, a.Y - b.Y);

    private static string Location(Point3 point) => $"X={point.X:G17}, Y={point.Y:G17}";

    private static double DifferenceOfProducts(double a, double b, double c, double d)
    {
        double product = c * d;
        return Math.FusedMultiplyAdd(a, b, -product) + Math.FusedMultiplyAdd(-c, d, product);
    }

    private readonly record struct XY(double X, double Y)
    {
        internal static XY Of(Point3 p) => new(p.X, p.Y);
        public static XY operator -(XY a, XY b) => new(a.X - b.X, a.Y - b.Y);
        internal double Cross(XY other) => DifferenceOfProducts(X, other.Y, Y, other.X);
        internal double Dot(XY other) => Math.FusedMultiplyAdd(X, other.X, Y * other.Y);
    }

    private readonly record struct Edge(XY A, XY B)
    {
        internal int Loop { get; init; }
        internal Bounds Bounds => Bounds.Between(A.X, A.Y, B.X, B.Y);
        internal Edge Ordered => A.X < B.X || A.X == B.X && A.Y <= B.Y ? this : new Edge(B, A);
    }

    private sealed class Face
    {
        private readonly Point3 origin;
        private readonly XY gradient;
        internal Edge AB { get; }
        internal Edge BC { get; }
        internal Edge CA { get; }
        internal Bounds Bounds { get; }
        internal double Gradient { get; }
        internal GridGrade? Grid { get; }

        internal Face(Point3 a, Point3 b, Point3 c, GridGrade? grid = null)
        {
            origin = a;
            Grid = grid;
            double determinant = (XY.Of(b) - XY.Of(a)).Cross(XY.Of(c) - XY.Of(a));
            if (determinant < 0)
            {
                (b, c) = (c, b);
                determinant = -determinant;
            }
            if (determinant <= 0 || !double.IsFinite(determinant))
                throw new InvalidOperationException("Civil 3D returned a degenerate visible triangle.");

            XY u = XY.Of(b) - XY.Of(a);
            XY v = XY.Of(c) - XY.Of(a);
            double du = b.Z - a.Z;
            double dv = c.Z - a.Z;
            gradient = new XY(DifferenceOfProducts(du, v.Y, dv, u.Y) / determinant,
                DifferenceOfProducts(u.X, dv, v.X, du) / determinant);
            Gradient = double.Hypot(gradient.X, gradient.Y);
            if (!double.IsFinite(Gradient))
                throw new InvalidOperationException("A visible triangle has an invalid grade.");

            AB = new Edge(XY.Of(a), XY.Of(b));
            BC = new Edge(XY.Of(b), XY.Of(c));
            CA = new Edge(XY.Of(c), XY.Of(a));
            Bounds = AB.Bounds.Union(BC.Bounds);
        }

        internal bool Contains(SegmentPlan curve, XY point) =>
            curve.SideOf(AB, point) >= 0 && curve.SideOf(BC, point) >= 0 && curve.SideOf(CA, point) >= 0;

        internal bool Contains(XY point, double tolerance = 0) =>
            Inside(AB, point, tolerance) && Inside(BC, point, tolerance) && Inside(CA, point, tolerance);

        private static bool Inside(Edge edge, XY point, double tolerance)
        {
            XY d = edge.B - edge.A;
            return d.Cross(point - edge.A) >= -tolerance * double.Hypot(d.X, d.Y);
        }

        internal XY Centroid => new((AB.A.X + BC.A.X + CA.A.X) / 3, (AB.A.Y + BC.A.Y + CA.A.Y) / 3);

        internal double ElevationAt(XY point) => origin.Z + gradient.Dot(point - XY.Of(origin));
    }

    private sealed class GridGrade
    {
        private readonly Point3 origin;
        private readonly XY gradientU;
        private readonly XY gradientV;
        private readonly double riseU;
        private readonly double riseV;
        private readonly double mixedRise;
        internal Edge OtherDiagonal { get; }
        internal double Gradient { get; }
        internal double Hessian { get; }

        internal GridGrade(Point3 a, Point3 b, Point3 c, Point3 d)
        {
            origin = a;
            XY u = XY.Of(b) - XY.Of(a);
            XY v = XY.Of(d) - XY.Of(a);
            double det = u.Cross(v);
            if (det == 0 || !double.IsFinite(det))
                throw new InvalidOperationException("Civil 3D returned a degenerate visible grid cell.");
            gradientU = new XY(v.Y / det, -v.X / det);
            gradientV = new XY(-u.Y / det, u.X / det);
            riseU = b.Z - a.Z;
            riseV = d.Z - a.Z;
            mixedRise = (c.Z - d.Z) - riseU;
            OtherDiagonal = new Edge(XY.Of(b), XY.Of(d));

            // These bounds cover bilinear interpolation and either planar diagonal.
            double lengthU = double.Hypot(gradientU.X, gradientU.Y);
            double lengthV = double.Hypot(gradientV.X, gradientV.Y);
            Gradient = lengthU * Math.Max(Math.Abs(riseU), Math.Abs(riseU + mixedRise)) +
                lengthV * Math.Max(Math.Abs(riseV), Math.Abs(riseV + mixedRise));
            Hessian = 2 * Math.Abs(mixedRise) * lengthU * lengthV;
            if (!double.IsFinite(Gradient) || !double.IsFinite(Hessian))
                throw new InvalidOperationException("A visible grid cell has an invalid grade.");
        }

        internal bool Matches(Point3 point, double elevation)
        {
            XY offset = XY.Of(point) - XY.Of(origin);
            double u = gradientU.Dot(offset);
            double v = gradientV.Dot(offset);
            double linear = origin.Z + riseU * u + riseV * v;
            return Math.Abs(elevation - (linear + mixedRise * u * v)) <= ElevationTolerance ||
                Math.Abs(elevation - (linear + mixedRise * Math.Min(u, v))) <= ElevationTolerance ||
                Math.Abs(elevation - (linear + mixedRise * Math.Max(0, u + v - 1))) <= ElevationTolerance;
        }
    }

    private sealed class SegmentPlan
    {
        private readonly PathSegment local;
        private readonly Dictionary<double, Edge> straightCrossings = new();
        private readonly XY chord;
        private readonly XY destination;
        private readonly XY tangent;
        private readonly double sweep;
        private readonly double signedCurvature;
        private readonly double length;
        internal XY Origin { get; }
        internal Bounds SearchBounds { get; }

        internal SegmentPlan(PathSegment segment)
        {
            Origin = XY.Of(segment.Start);
            destination = XY.Of(segment.End);
            chord = destination - Origin;
            local = new PathSegment(new Point3(0, 0, 0), new Point3(chord.X, chord.Y, 0), segment.Bulge);

            length = PathGeometry.GetPlanLength(segment);
            double halfSweep = 2 * Math.Atan(segment.Bulge);
            sweep = 2 * halfSweep;
            signedCurvature = sweep / length;
            double chordLength = double.Hypot(chord.X, chord.Y);
            XY axis = new XY(chord.X / chordLength, chord.Y / chordLength);
            (double sine, double cosine) = Math.SinCos(halfSweep);
            tangent = new XY(axis.X * cosine + axis.Y * sine, axis.Y * cosine - axis.X * sine);

            // For a minor arc, the chord box expanded by sagitta encloses the whole arc.
            // Arc length is a conservative expansion for a major arc.
            double pad = Math.Abs(segment.Bulge) <= 1 ? chordLength * (Math.Abs(segment.Bulge) / 2) : length;
            SearchBounds = Bounds.Between(Origin.X, Origin.Y, destination.X, destination.Y).Expand(pad);
        }

        internal XY LocalPoint(double fraction) => XY.Of(PathGeometry.Evaluate(local, fraction));

        internal double SideOf(Edge edge, XY localPoint)
        {
            XY edgeStart = edge.A - Origin;
            XY edgeVector = edge.B - edge.A;
            if (sweep == 0 && chord.Cross(edgeVector) == 0 && chord.Cross(edgeStart) == 0)
                return 0;
            return edgeVector.Cross(localPoint - edgeStart);
        }

        internal void Intersect(Edge edge, SortedSet<double> cuts)
        {
            XY start = edge.A - Origin;
            XY vector = edge.B - edge.A;
            if (sweep == 0)
            {
                double denominator = chord.Cross(vector);
                if (denominator == 0)
                {
                    if (chord.Cross(start) == 0)
                    {
                        Add(LineFraction(start));
                        Add(LineFraction(edge.B - Origin));
                    }
                    return;
                }

                // Use a common projected station whenever a TIN vertex lies on the path.
                if (chord.Cross(start) == 0)
                {
                    Add(LineFraction(start));
                    return;
                }
                XY end = edge.B - Origin;
                if (chord.Cross(end) == 0)
                {
                    Add(LineFraction(end));
                    return;
                }

                double alongEdge = start.Cross(chord) / denominator;
                if (alongEdge is > 0 and < 1)
                    Add(start.Cross(vector) / denominator);
                return;
            }

            // In the frame defined by the start tangent, the circle is
            // k * (x*x + y*y) - 2*y = 0. The curvature form stays stable for shallow arcs.
            XY a = new XY(tangent.Dot(start), tangent.Cross(start));
            XY d = new XY(tangent.Dot(vector), tangent.Cross(vector));
            double qa = signedCurvature * d.Dot(d);
            double qb = 2 * Math.FusedMultiplyAdd(signedCurvature, a.Dot(d), -d.Y);
            double qc = Math.FusedMultiplyAdd(signedCurvature, a.Dot(a), -2 * a.Y);
            // The source endpoints are already cuts. If an edge contains either exactly,
            // factor out that known root instead of producing a nearby rounded duplicate.
            // Solve for the other root because this same edge can cross the arc twice.
            double? sourceStart = EdgeParameter(Origin);
            double? sourceEnd = EdgeParameter(destination);
            if (sourceStart.HasValue && sourceEnd.HasValue)
                return;
            if ((sourceStart ?? sourceEnd) is double knownRoot && qa != 0)
            {
                double otherRoot = knownRoot >= 0.5 ? qc / qa / knownRoot : -qb / qa - knownRoot;
                if (otherRoot != knownRoot)
                    AddRoot(otherRoot);
                return;
            }

            double discriminant = DifferenceOfProducts(qb, qb, 4 * qa, qc);
            if (!double.IsFinite(discriminant) || qa == 0)
                throw new InvalidOperationException("Continuous coverage is unverified at a numerically unresolved arc crossing.");
            if (discriminant < 0)
                return;

            if (discriminant == 0)
            {
                AddRoot(-qb / (2 * qa));
                return;
            }

            double q = -(qb + Math.CopySign(Math.Sqrt(discriminant), qb)) / 2;
            AddRoot(q / qa);
            AddRoot(qc / q);

            void Add(double fraction)
            {
                if (!(fraction is > 0 and < 1))
                    return;
                if (sweep == 0 && chord.Cross(vector) != 0)
                {
                    // A long border and a shorter TIN edge on the same line can
                    // round their one crossing to adjacent doubles. Require the
                    // same supporting line, never just a small station difference.
                    if (SameLineAt(Math.BitDecrement(fraction)) || SameLineAt(Math.BitIncrement(fraction)))
                        return;
                    straightCrossings.TryAdd(fraction, edge);
                }
                cuts.Add(fraction);
            }

            bool SameLineAt(double fraction) =>
                straightCrossings.TryGetValue(fraction, out var previous) &&
                vector.Cross(previous.B - previous.A) == 0 &&
                vector.Cross(previous.A - edge.A) == 0;

            double? EdgeParameter(XY point)
            {
                if (point == edge.A)
                    return 0;
                if (point == edge.B)
                    return 1;

                XY offset = point - edge.A;
                if (offset.Cross(vector) != 0)
                    return null;
                double fraction = Math.Abs(vector.X) >= Math.Abs(vector.Y)
                    ? offset.X / vector.X
                    : offset.Y / vector.Y;
                return fraction is >= 0 and <= 1 ? fraction : null;
            }

            void AddRoot(double alongEdge)
            {
                if (alongEdge is < 0 or > 1 || !double.IsFinite(alongEdge))
                    return;
                double x = Math.FusedMultiplyAdd(d.X, alongEdge, a.X);
                double y = Math.FusedMultiplyAdd(d.Y, alongEdge, a.Y);
                double angle = Math.Atan2(signedCurvature * x, Math.FusedMultiplyAdd(-signedCurvature, y, 1));
                if (angle * sweep < 0)
                    angle += Math.CopySign(2 * Math.PI, sweep);
                Add(angle / sweep);
            }
        }

        private double LineFraction(XY point) => Math.Abs(chord.X) > Math.Abs(chord.Y)
            ? point.X / chord.X
            : point.Y / chord.Y;

        internal double GradeSubdivisions(double fraction, double gradient)
        {
            if (sweep == 0 || gradient == 0)
                return 1;
            double argument = Math.Sqrt((ElevationTolerance / 2) * (Math.Abs(signedCurvature) / gradient));
            double angle = 4 * Math.Asin(Math.Min(argument, 1));
            return Math.Max(1, Math.Ceiling(fraction * Math.Abs(sweep) / angle));
        }

        internal double GridSubdivisions(double fraction, GridGrade grid)
        {
            // Uniform interpolation error on an interval of length h is bounded by h² |z''| / 8.
            double secondDerivative = grid.Hessian + grid.Gradient * Math.Abs(signedCurvature);
            double step = Math.Min(0.5, Math.Sqrt(8 * ElevationTolerance / secondDerivative));
            return Math.Max(1, Math.Ceiling(fraction * length / step));
        }
    }
}
