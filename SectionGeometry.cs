namespace Kerbs;

internal static class SectionGeometry
{
    private const double MinimumEdgeLength = 1e-6;

    internal static string? PathClearanceIssue(PreparedPath path, KerbProfile profile, KerbSide side)
    {
        double direction = side == KerbSide.Left ? 1 : -1;
        double minimumOffset = double.PositiveInfinity;
        double maximumOffset = double.NegativeInfinity;
        foreach (ProfilePoint point in profile.Outline)
        {
            double offset = point.IntoKerb * direction;
            minimumOffset = Math.Min(minimumOffset, offset);
            maximumOffset = Math.Max(maximumOffset, offset);
        }

        if (maximumOffset >= path.MinimumLeftArcRadius || -minimumOffset >= path.MinimumRightArcRadius)
            return "The profile reaches or crosses the centre of a path arc on this side.";

        for (int index = 1; index < path.Stations.Count; index++)
        {
            var first = path.Stations[index - 1];
            var second = path.Stations[index];
            double dx = second.Anchor.X - first.Anchor.X;
            double dy = second.Anchor.Y - first.Anchor.Y;
            double turn = first.Tangent.X * second.Tangent.Y - first.Tangent.Y * second.Tangent.X;

            // At both lateral edges, the ruled span must advance across both section planes.
            double greatestSetback = Math.Max(minimumOffset * turn, maximumOffset * turn);
            double firstAdvance = dx * first.Tangent.X + dy * first.Tangent.Y;
            double secondAdvance = dx * second.Tangent.X + dy * second.Tangent.Y;
            if (firstAdvance <= greatestSetback * second.MiterScale ||
                secondAdvance <= greatestSetback * first.MiterScale)
                return $"Adjacent sections fold on this side near station {second.Distance:G6} m.";
        }

        return null;
    }

    internal static void ValidateProfile(KerbProfile profile)
    {
        int count = ReadOutline(profile, out _);
        IReadOnlyList<ProfilePoint> outline = profile.Outline;
        for (int index = 0; index < count; index++)
        {
            ProfilePoint previous = outline[(index + count - 1) % count];
            ProfilePoint start = outline[index];
            ProfilePoint end = outline[(index + 1) % count];
            if (SideOf(previous, start, end) == 0 &&
                ((start.IntoKerb - previous.IntoKerb) * (end.IntoKerb - start.IntoKerb) +
                 (start.Height - previous.Height) * (end.Height - start.Height)) < 0)
            {
                throw new ArgumentException("The profile has overlapping adjacent edges.", nameof(profile));
            }

            for (int other = index + 2; other < count; other++)
            {
                int otherEnd = (other + 1) % count;
                if (otherEnd != index && Intersects(start, end, outline[other], outline[otherEnd]))
                    throw new ArgumentException("The profile outline crosses or touches itself.", nameof(profile));
            }
        }
    }

    internal static KerbSection Place(SectionStation station, KerbProfile profile, KerbSide side)
    {
        int count = ReadOutline(profile, out double doubledArea);
        double sideSign = side switch
        {
            KerbSide.Left => 1,
            KerbSide.Right => -1,
            _ => throw new ArgumentOutOfRangeException(nameof(side))
        };

        PlanVector tangent = station.Tangent;
        double length = double.Hypot(tangent.X, tangent.Y);
        if (!double.IsFinite(length) || length == 0)
            throw new ArgumentException("The section station has an invalid plan tangent.", nameof(station));

        double normalX = -sideSign * tangent.Y * station.MiterScale / length;
        double normalY = sideSign * tangent.X * station.MiterScale / length;
        // Orient the section normal with the path tangent on either side, preserving the first vertex.
        bool reversed = doubledArea * sideSign < 0;
        var points = new Point3[count];
        for (int index = 0; index < count; index++)
        {
            int profileIndex = reversed && index > 0 ? count - index : index;
            ProfilePoint local = profile.Outline[profileIndex];
            var point = new Point3(station.Anchor.X + local.IntoKerb * normalX,
                station.Anchor.Y + local.IntoKerb * normalY, station.Anchor.Z + local.Height);
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z))
                throw new ArgumentException("The section has a coordinate outside the supported range.", nameof(station));

            points[index] = point;
        }

        return new KerbSection(Array.AsReadOnly(points));
    }

    private static int ReadOutline(KerbProfile profile, out double doubledArea)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(profile.Outline);
        IReadOnlyList<ProfilePoint> outline = profile.Outline;
        int count = outline.Count;
        if (count > 1 && outline[0] == outline[^1])
            count--;
        if (count < 3)
            throw new ArgumentException("A profile outline needs at least three vertices.", nameof(profile));

        ProfilePoint origin = outline[0];
        double extent = 0;
        doubledArea = 0;
        for (int index = 0; index < count; index++)
        {
            ProfilePoint start = outline[index];
            ProfilePoint end = outline[(index + 1) % count];
            if (!double.IsFinite(start.IntoKerb) || !double.IsFinite(start.Height))
                throw new ArgumentException("The profile has a nonfinite offset.", nameof(profile));

            double length = double.Hypot(end.IntoKerb - start.IntoKerb, end.Height - start.Height);
            if (!double.IsFinite(length) || length <= MinimumEdgeLength)
                throw new ArgumentException("The profile has an edge with unusable length.", nameof(profile));

            double x = start.IntoKerb - origin.IntoKerb;
            double y = start.Height - origin.Height;
            extent = Math.Max(extent, double.Hypot(x, y));
            doubledArea += x * (end.Height - origin.Height) - y * (end.IntoKerb - origin.IntoKerb);
        }

        if (!double.IsFinite(doubledArea) || Math.Abs(doubledArea) <= MinimumEdgeLength * extent)
            throw new ArgumentException("The profile outline has unusable area.", nameof(profile));

        return count;
    }

    private static bool Intersects(ProfilePoint a, ProfilePoint b, ProfilePoint c, ProfilePoint d)
    {
        int cSide = SideOf(a, b, c);
        int dSide = SideOf(a, b, d);
        int aSide = SideOf(c, d, a);
        int bSide = SideOf(c, d, b);

        return (cSide * dSide < 0 && aSide * bSide < 0) ||
            (cSide == 0 && WithinEdgeBounds(a, b, c)) || (dSide == 0 && WithinEdgeBounds(a, b, d)) ||
            (aSide == 0 && WithinEdgeBounds(c, d, a)) || (bSide == 0 && WithinEdgeBounds(c, d, b));
    }

    private static int SideOf(ProfilePoint start, ProfilePoint end, ProfilePoint point)
    {
        double x = end.IntoKerb - start.IntoKerb;
        double y = end.Height - start.Height;
        double length = double.Hypot(x, y);
        double distance = (x / length) * (point.Height - start.Height) - (y / length) * (point.IntoKerb - start.IntoKerb);
        return Math.Abs(distance) <= MinimumEdgeLength ? 0 : Math.Sign(distance);
    }

    private static bool WithinEdgeBounds(ProfilePoint start, ProfilePoint end, ProfilePoint point) =>
        point.IntoKerb >= Math.Min(start.IntoKerb, end.IntoKerb) - MinimumEdgeLength &&
        point.IntoKerb <= Math.Max(start.IntoKerb, end.IntoKerb) + MinimumEdgeLength &&
        point.Height >= Math.Min(start.Height, end.Height) - MinimumEdgeLength &&
        point.Height <= Math.Max(start.Height, end.Height) + MinimumEdgeLength;
}
