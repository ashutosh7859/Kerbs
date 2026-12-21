namespace Kerbs;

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

    internal IReadOnlyList<double> GetBreakFractions(PathSegment segment)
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
            if (face == null || !WithinBorder(curve, local, searchPoint))
                throw new InvalidOperationException($"The path leaves the visible surface or crosses a hole at {Location(world)}.");

            VerifyElevation(face, world);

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
                    VerifyElevation(face, PathGeometry.Evaluate(segment, previous + (next - previous) / 2));
                }
                stations.Add(next);
            }
            start = end;
        }
        return stations;
    }

    private void VerifyElevation(Face face, Point3 point)
    {
        double elevation = ElevationAt(point);
        if (face.Grid == null)
        {
            if (Math.Abs(elevation - face.ElevationAt(XY.Of(point))) > ElevationTolerance)
                throw new InvalidOperationException($"Continuous coverage is unverified because the visible TIN and surface lookup disagree at {Location(point)}.");
        }
        else if (!face.Grid.Matches(point, elevation))
        {
            throw new InvalidOperationException($"Grid interpolation is unverified at {Location(point)}.");
        }
    }

    private bool WithinBorder(SegmentPlan curve, XY point, Bounds searchPoint)
    {
        var ray = new Bounds(searchPoint.MinX, searchPoint.MinY, double.PositiveInfinity, searchPoint.MaxY);
        bool inside = false;
        foreach (Edge edge in borders.Find(ray))
        {
            XY a = edge.A - curve.Origin;
            XY b = edge.B - curve.Origin;
            double side = curve.SideOf(edge, point);
            if (side == 0 && Bounds.Between(a, b).Contains(point))
                return true;
            if ((a.Y > point.Y) != (b.Y > point.Y) && (b.Y > a.Y ? side > 0 : side < 0))
                inside = !inside;
        }
        return inside;
    }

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
        internal Bounds Bounds => Bounds.Between(A, B);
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
            SearchBounds = Bounds.Between(Origin, destination).Expand(pad);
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
                if (fraction is > 0 and < 1)
                    cuts.Add(fraction);
            }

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

    private readonly record struct Bounds(double MinX, double MinY, double MaxX, double MaxY)
    {
        internal static Bounds Between(XY a, XY b) =>
            new(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));

        internal static Bounds Around(Point3 point) => Between(XY.Of(point), XY.Of(point)).Expand(0);

        internal Bounds Expand(double pad) => new(Math.BitDecrement(MinX - pad), Math.BitDecrement(MinY - pad),
            Math.BitIncrement(MaxX + pad), Math.BitIncrement(MaxY + pad));

        internal Bounds Union(Bounds other) => new(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY),
            Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));

        internal bool Intersects(Bounds other) =>
            MinX <= other.MaxX && MaxX >= other.MinX && MinY <= other.MaxY && MaxY >= other.MinY;

        internal bool Contains(XY point) => MinX <= point.X && point.X <= MaxX && MinY <= point.Y && point.Y <= MaxY;
    }

    private sealed class SpatialIndex<T>
    {
        private sealed record Node(Bounds Bounds, int Start, int Count, Node? Left, Node? Right);
        private readonly (T Value, Bounds Bounds)[] entries;
        private readonly Node root;
        private readonly Action? checkCancellation;

        internal SpatialIndex(IEnumerable<T> values, Func<T, Bounds> getBounds, Action? checkCancellation)
        {
            this.checkCancellation = checkCancellation;
            entries = values.Select(value => (value, getBounds(value))).ToArray();
            root = Build(0, entries.Length);
        }

        internal IEnumerable<T> Find(Bounds query) => Find(root, query);

        private IEnumerable<T> Find(Node node, Bounds query)
        {
            if (!node.Bounds.Intersects(query))
                yield break;
            if (node.Left != null && node.Right != null)
            {
                foreach (T value in Find(node.Left, query))
                    yield return value;
                foreach (T value in Find(node.Right, query))
                    yield return value;
                yield break;
            }
            for (int i = node.Start; i < node.Start + node.Count; i++)
            {
                if (entries[i].Bounds.Intersects(query))
                    yield return entries[i].Value;
            }
        }

        private Node Build(int start, int count)
        {
            Bounds bounds = entries[start].Bounds;
            for (int i = start + 1; i < start + count; i++)
            {
                if ((i & 1023) == 0)
                    checkCancellation?.Invoke();
                bounds = bounds.Union(entries[i].Bounds);
            }
            if (count <= 16)
                return new(bounds, start, count, null, null);

            bool splitX = bounds.MaxX - bounds.MinX >= bounds.MaxY - bounds.MinY;
            Array.Sort(entries, start, count, Comparer<(T Value, Bounds Bounds)>.Create((a, b) => splitX
                ? a.Bounds.MinX.CompareTo(b.Bounds.MinX)
                : a.Bounds.MinY.CompareTo(b.Bounds.MinY)));
            int half = count / 2;
            return new(bounds, start, count, Build(start, half), Build(start + half, count - half));
        }
    }
}
