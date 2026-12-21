namespace Kerbs;

internal static class SectionGeometry
{
    private const double MinimumEdgeLength = 1e-6;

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

        double normalX = -sideSign * tangent.Y / length;
        double normalY = sideSign * tangent.X / length;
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
