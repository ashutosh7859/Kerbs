namespace Kerbs;

internal enum KerbType { UpstandB, FlushD, FlushF, RolledJ1 }

internal sealed record KerbDimension(string Key, string Label, double Default, bool Editable = true);

internal static class KerbProfiles
{
    // Enter and report dimensions in millimetres. Section placement uses metres.
    private const double ArcTolerance = 0.05;
    private const double Coincidence = 1e-7;
    private const int MaximumArcSteps = 512;

    internal static string Name(KerbType type) => type switch
    {
        KerbType.UpstandB => "Type B - Upstand",
        KerbType.FlushD => "Type D - Flush",
        KerbType.FlushF => "Type F - Flush",
        KerbType.RolledJ1 => "Type J1 - Rolled",
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    internal static IReadOnlyList<KerbDimension> Dimensions(KerbType type, bool smallF = false) => type switch
    {
        KerbType.UpstandB or KerbType.FlushD =>
        [
            new("W", "Block width", 150),
            new("b", type == KerbType.UpstandB ? "Setback to top tangent" : "Front batter setback", type == KerbType.UpstandB ? 30 : 50),
            new("Wt", type == KerbType.UpstandB ? "Top width to tangent" : "Top width before rounding", type == KerbType.UpstandB ? 120 : 100),
            new("Hu", "Upstand above road", type == KerbType.UpstandB ? 100 : 150),
            new("D", "Depth below road", 200),
            new("R1", "Front top radius", 20), new("R2", "Rear top radius", 0)
        ],
        KerbType.FlushF =>
        [
            new("W", "Block width", smallF ? 150 : 200), new("Hu", "Upstand (flush)", 0, Editable: false),
            new("D", "Depth below road", smallF ? 300 : 400),
            new("R1", "Road-side top radius", 0), new("R2", "Rear top radius", 0)
        ],
        KerbType.RolledJ1 =>
        [
            new("W", "Block width", 400), new("Hu", "Rise above road", 50),
            new("D", "Depth below road", 100),
            new("R1", "Lower roll radius", 620), new("R2", "Upper roll radius", 570)
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(type))
    };

    internal static KerbProfile Build(KerbType type, IReadOnlyDictionary<string, double> dimensions)
    {
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var dimension in Dimensions(type))
        {
            if (!dimensions.TryGetValue(dimension.Key, out double value) ||
                !double.IsFinite(value) || value < 0)
            {
                throw new ArgumentException($"{dimension.Key} must be a finite, nonnegative dimension.");
            }
            values.Add(dimension.Key, value);
        }

        double width = Positive("W");
        double depth = Positive("D");
        double rise = values["Hu"];
        double frontRadius = values["R1"];
        double rearRadius = values["R2"];
        var radiusPoints = new ProfilePoint?[2];
        List<ProfilePoint> points;
        switch (type)
        {
            case KerbType.UpstandB:
            case KerbType.FlushD:
                double batter = values["b"];
                double topWidth = Positive("Wt");
                Positive("Hu");
                if (Math.Abs((width - batter) - topWidth) > Coincidence)
                {
                    throw new ArgumentException("W must equal b + Wt.");
                }
                if (type == KerbType.UpstandB && frontRadius > 0)
                {
                    // B dimensions the top tangent, but RoundCorners takes a sharp vertex.
                    // The line from the road edge touches the circle centred at (b, Hu - R1).
                    double centreY = rise - frontRadius;
                    if (frontRadius > batter || centreY <= 0)
                        throw new ArgumentException("For Type B, R1 must be at most b and smaller than Hu.");
                    double angle = Math.Atan2(centreY, batter) +
                        Math.Asin(frontRadius / double.Hypot(batter, centreY));
                    batter = Math.Max(0, batter - frontRadius * Math.Tan(angle / 2));
                }
                points = RoundCorners(
                    [new(0, -depth), new(width, -depth), new(width, rise), new(batter, rise), new(0, 0)],
                    [0, 0, rearRadius, frontRadius, 0], radiusPoints);
                break;
            case KerbType.FlushF:
                if (rise != 0)
                    throw new ArgumentException("A flush kerb has zero upstand.");
                points = RoundCorners(
                    [new(0, -depth), new(width, -depth), new(width, 0), new(0, 0)],
                    [0, 0, rearRadius, frontRadius], radiusPoints);
                break;
            case KerbType.RolledJ1:
                points = RolledOutline(width, depth, Positive("Hu"), Positive("R1"), Positive("R2"), radiusPoints);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(type));
        }

        var outline = points.Select(point => new ProfilePoint(point.IntoKerb / 1000, point.Height / 1000)).ToArray();
        var profile = new KerbProfile(Name(type), Array.AsReadOnly(outline))
        {
            FrontRadiusPoint = radiusPoints[0],
            RearRadiusPoint = radiusPoints[1],
            DimensionsMillimetres = new System.Collections.ObjectModel.ReadOnlyDictionary<string, double>(values)
        };
        SectionGeometry.ValidateProfile(profile);
        return profile;

        double Positive(string key) => values[key] > 0
            ? values[key]
            : throw new ArgumentException($"{key} must be greater than zero.");
    }

    private static List<ProfilePoint> RoundCorners(ProfilePoint[] corners, double[] radii, ProfilePoint?[] radiusPoints)
    {
        var trims = new double[corners.Length];
        var starts = new ProfilePoint[corners.Length];
        var ends = new ProfilePoint[corners.Length];
        var centres = new ProfilePoint[corners.Length];
        var sweeps = new double[corners.Length];

        for (int index = 0; index < corners.Length; index++)
        {
            ProfilePoint corner = corners[index];
            if (radii[index] == 0)
            {
                starts[index] = ends[index] = corner;
                continue;
            }

            var back = Unit(Subtract(corners[(index + corners.Length - 1) % corners.Length], corner));
            var forward = Unit(Subtract(corners[(index + 1) % corners.Length], corner));
            double halfAngle = Math.Acos(Math.Clamp(back.IntoKerb * forward.IntoKerb + back.Height * forward.Height, -1, 1)) / 2;
            double radius = radii[index];
            trims[index] = radius / Math.Tan(halfAngle);
            starts[index] = Offset(corner, back, trims[index]);
            ends[index] = Offset(corner, forward, trims[index]);
            centres[index] = Offset(corner, Unit(Offset(back, forward, 1)), radius / Math.Sin(halfAngle));
            sweeps[index] = Math.PI - 2 * halfAngle;
        }

        var points = new List<ProfilePoint>();
        for (int index = 0; index < corners.Length; index++)
        {
            int next = (index + 1) % corners.Length;
            if (trims[index] + trims[next] > Length(Subtract(corners[next], corners[index])) + Coincidence)
                throw new ArgumentException("The corner radii do not fit the adjacent face or top width.");

            AddPoint(points, starts[index]);
            if (radii[index] > 0)
                radiusPoints[index == 3 ? 0 : 1] = AddArc(points, centres[index], radii[index], starts[index], ends[index], sweeps[index]);
        }
        if (Length(Subtract(points[0], points[^1])) <= Coincidence)
            points.RemoveAt(points.Count - 1);
        return points;
    }

    private static List<ProfilePoint> RolledOutline(double width, double depth, double rise, double lower, double upper, ProfilePoint?[] radiusPoints)
    {
        double sum = lower + upper;
        if (!double.IsFinite(sum) || rise > sum)
            throw new ArgumentException("The roll rise exceeds the two radii combined.");

        double riseRatio = rise / sum;
        double sine = Math.Sqrt(riseRatio * (2 - riseRatio));
        double angle = Math.Atan2(sine, 1 - riseRatio);
        double run = sum * sine;
        if (run > width + Coincidence)
            throw new ArgumentException("The roll does not fit the block width. Increase W or adjust Hu, R1, or R2.");

        double lead = Math.Max(0, width - run) / 2;
        ProfilePoint start = new(lead, 0);
        ProfilePoint tangency = new(lead + lower * sine, lower * riseRatio);
        ProfilePoint end = new(width - lead, rise);
        var top = new List<ProfilePoint> { new(0, 0) };
        AddPoint(top, start);
        radiusPoints[0] = AddArc(top, new(lead, lower), lower, start, tangency, angle);
        radiusPoints[1] = AddArc(top, new(end.IntoKerb, rise - upper), upper, tangency, end, -angle);
        AddPoint(top, new(width, rise));

        var outline = new List<ProfilePoint> { new(0, -depth), new(width, -depth) };
        top.Reverse();
        outline.AddRange(top);
        return outline;
    }

    private static ProfilePoint AddArc(List<ProfilePoint> points, ProfilePoint centre, double radius,
        ProfilePoint start, ProfilePoint end, double sweep)
    {
        double stepAngle = 4 * Math.Asin(Math.Sqrt(Math.Min(1, ArcTolerance / (2 * radius))));
        double steps = Math.Max(2, Math.Ceiling(Math.Abs(sweep) / stepAngle));
        if (!double.IsFinite(steps) || steps > MaximumArcSteps)
            throw new ArgumentException("The radius requires too many points at the section tolerance.");

        int first = points.Count - 1;
        double from = Math.Atan2(start.Height - centre.Height, start.IntoKerb - centre.IntoKerb);
        for (int index = 1; index < (int)steps; index++)
        {
            double angle = from + sweep * index / steps;
            AddPoint(points, new(centre.IntoKerb + radius * Math.Cos(angle), centre.Height + radius * Math.Sin(angle)));
        }
        AddPoint(points, end);
        // Anchor the preview leader on the sampled arc, in section metres.
        var middle = points[(first + points.Count - 1) / 2];
        return new(middle.IntoKerb / 1000, middle.Height / 1000);
    }

    private static void AddPoint(List<ProfilePoint> points, ProfilePoint point)
    {
        if (points.Count == 0 || Length(Subtract(point, points[^1])) > Coincidence)
            points.Add(point);
    }

    private static ProfilePoint Subtract(ProfilePoint a, ProfilePoint b) =>
        new(a.IntoKerb - b.IntoKerb, a.Height - b.Height);

    private static ProfilePoint Offset(ProfilePoint origin, ProfilePoint direction, double scale) =>
        new(origin.IntoKerb + direction.IntoKerb * scale, origin.Height + direction.Height * scale);

    private static double Length(ProfilePoint point) => double.Hypot(point.IntoKerb, point.Height);

    private static ProfilePoint Unit(ProfilePoint point)
    {
        double length = Length(point);
        if (!(length > 0) || !double.IsFinite(length))
            throw new ArgumentException("A profile corner has an unusable edge or angle.");
        return new(point.IntoKerb / length, point.Height / length);
    }
}
