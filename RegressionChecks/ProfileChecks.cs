using Kerbs;

internal static class ProfileChecks
{
    internal static void Run()
    {
        var b = CheckSection(KerbType.UpstandB, "Type B - Upstand", 150, 100, 200);
        Check(HasPoint(b, 30, 100) && HasPoint(b, 150, 100), "B needs a 120 mm flat top.");
        Check(b.Outline.Skip(3).SkipLast(1).All(p => OnCircle(p, 30, 80, 20)), "B front R20.");
        var face = b.Outline[^2];
        Check(Near((face.IntoKerb - 0.030) * face.IntoKerb + (face.Height - 0.080) * face.Height, 0),
            "B batter must be tangent to R20 at the lower contact.");

        var d = CheckSection(KerbType.FlushD, "Type D - Flush", 150, 150, 200);
        Check(HasPoint(d, 150, 150) && Near(d.Outline[^2].IntoKerb / d.Outline[^2].Height, 50.0 / 150),
            "D has a square back and a battered face above road level.");
        Check(d.DimensionsMillimetres["b"] == 50 && d.DimensionsMillimetres["Wt"] == 100, "D projected widths.");
        Check(d.DimensionsMillimetres["R1"] == 20 && d.Outline.Count > 5, "D front radius.");

        foreach (bool small in new[] { false, true })
        {
            var f = CheckSection(KerbType.FlushF, "Type F - Flush", small ? 150 : 200, 0, small ? 300 : 400, small);
            Check(f.Outline.Count == 4 && HasPoint(f, small ? 150 : 200, 0), "F must have square corners.");
        }

        var j = CheckSection(KerbType.RolledJ1, "Type J1 - Rolled", 400, 50, 100);
        double run = Math.Sqrt(50 * (2 * 1190 - 50));
        double lead = (400 - run) / 2;
        double joinX = lead + 620 * run / 1190;
        Check(HasPoint(j, lead, 0) && HasPoint(j, joinX, 620.0 * 50 / 1190) && HasPoint(j, 400 - lead, 50) && HasPoint(j, 400, 50),
            "J1 must have equal end flats and the common tangent point.");
        foreach (var point in j.Outline.Skip(3).SkipLast(1))
            Check(point.IntoKerb * 1000 < joinX ? OnCircle(point, lead, 620, 620) : OnCircle(point, 400 - lead, -520, 570),
                "J1 must use lower R620 and upper R570.");

        var custom = Defaults(KerbType.UpstandB);
        custom["b"] = 35;
        custom["Wt"] = 115;
        Check(HasPoint(KerbProfiles.Build(KerbType.UpstandB, custom), 35, 100), "Edited B top tangent.");
        Reject(KerbType.UpstandB, "R1", 31);
        Reject(KerbType.FlushD, "Wt", 130);
        Reject(KerbType.FlushD, "R1", 300);
        Reject(KerbType.FlushF, "Hu", 1);
        Reject(KerbType.RolledJ1, "W", 340);
        Console.WriteLine("B, D, both F sizes and J1 passed geometry, placement and validation checks.");
    }

    private static KerbProfile CheckSection(KerbType type, string name, double width, double rise, double depth,
        bool small = false)
    {
        var profile = KerbProfiles.Build(type, Defaults(type, small));
        foreach (var (key, point) in new[] { ("R1", profile.FrontRadiusPoint), ("R2", profile.RearRadiusPoint) })
            Check(profile.DimensionsMillimetres[key] == 0 ? point is null : point.HasValue && profile.Outline.Contains(point.Value),
                $"{type} {key} leader must end on the outline or be omitted for square corners.");
        Check(profile.Name == name && HasPoint(profile, 0, 0) &&
            HasPoint(profile, 0, -depth) && HasPoint(profile, width, -depth), $"{type} identity, datum and base.");
        var station = new SectionStation(0, new Point3(10, 20, 30), new PlanVector(1, 0));
        foreach (var side in Enum.GetValues<KerbSide>())
        {
            var points = SectionGeometry.Place(station, profile, side).Points;
            var offsets = points.Select(p => (p.Y - 20) * (side == KerbSide.Left ? 1 : -1));
            Check(Near(offsets.Min(), 0) && Near(offsets.Max(), width / 1000) &&
                Near(points.Max(p => p.Z), 30 + rise / 1000) && Near(points.Min(p => p.Z), 30 - depth / 1000),
                $"{type} placed extents on {side}.");
        }
        return profile;
    }

    private static Dictionary<string, double> Defaults(KerbType type, bool small = false) =>
        KerbProfiles.Dimensions(type, small).ToDictionary(item => item.Key, item => item.Default);

    private static void Reject(KerbType type, string key, double value)
    {
        var values = Defaults(type);
        values[key] = value;
        try { KerbProfiles.Build(type, values); }
        catch (ArgumentException) { return; }
        throw new Exception($"{type} accepted invalid {key}.");
    }

    private static bool HasPoint(KerbProfile profile, double x, double y) =>
        profile.Outline.Any(p => Near(p.IntoKerb * 1000, x) && Near(p.Height * 1000, y));

    private static bool OnCircle(ProfilePoint p, double x, double y, double radius) =>
        Near(double.Hypot(p.IntoKerb * 1000 - x, p.Height * 1000 - y), radius);

    private static bool Near(double a, double b) => Math.Abs(a - b) < 1e-8;

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
