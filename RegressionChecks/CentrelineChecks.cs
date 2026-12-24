using Kerbs;

internal static class CentrelineChecks
{
    private static PreparedPath Line(double x, double y, double endX, double endY) =>
        PathGeometry.Prepare(new("LINE", [new(new(x, y, 0), new(endX, endY, 1), 0)]));

    internal static void Run()
    {
        var main = Line(-20, 0, 20, 0);
        var north = Line(-10, 4, 10, 4);
        var south = Line(-10, -6, 10, -6);
        var flare = Line(-10, 4, 10, 11);
        var behind = Line(-10, 6, 10, 6);
        var other = Line(-20, 9, 20, 9);
        var sideRoad = Line(0.02, -10, 0.02, 10);

        static CentrelineMatch Match(PreparedPath path, PreparedPath[] guides, PreparedPath? obstacle = null,
            double min = 4, double max = 12)
        {
            var plan = new KerbSidePlan(obstacle == null ? [path] : [path, obstacle]);
            return new CentrelineMatcher(plan, new KerbSidePlan(guides).Traces, min, max).Match(0);
        }

        foreach (var guide in new[] { main, PathGeometry.Reverse(main) })
        {
            foreach (var path in new[] { north, flare })
            {
                Check(Match(path, [guide]).Side == KerbSide.Left &&
                    Match(PathGeometry.Reverse(path), [guide]).Side == KerbSide.Right,
                    "A widening verge should keep its physical side with either source direction.");
            }
            Check(Match(south, [guide]).Side == KerbSide.Right, "A kerb south of an eastbound guide points south.");
        }
        Check(Match(north, [main, other]).Result == CentrelineResult.Conflict &&
            Match(north, [other, main]).Result == CentrelineResult.Conflict,
            "Competing parallel roads must not be decided by selection order.");
        var stub = Line(0.01, 9, 0.08, 9);
        Check(Match(north, [main, stub]).Result == CentrelineResult.Conflict &&
            Match(PathGeometry.Reverse(north), [PathGeometry.Reverse(stub), main]).Result == CentrelineResult.Conflict,
            "Do not skip a conflicting finite parallel overlap between regular samples.");
        Check(Match(Line(-10, 3.98, 10, 8), [main]).Result == CentrelineResult.TooClose,
            "A short section below the minimum offset must be detected near the start.");
        Check(Match(north, [main, sideRoad]).Result == CentrelineResult.Crossing &&
            Match(north, [main, Line(0.02, 3.99, 0.02, 4.01)]).Result == CentrelineResult.Crossing,
            "A crossing between samples, even on a short guide, vetoes assignment.");
        Check(Match(north, [main, Line(0.02, -4, 0.02, 3)]).Side == KerbSide.Left,
            "A perpendicular side road ending short of the kerb should not vote.");
        Check(Match(behind, [main], north).Side == null && Match(north, [main, other], behind).Side == KerbSide.Left,
            "Do not see through another kerb.");
        Check(Match(north, [main], min: 4.1).Result == CentrelineResult.TooClose &&
            Match(south, [main], max: 5.9).Side == null && Match(north, [Line(-10, 0, -8, 0)]).Side == null &&
            Match(north, [Line(11, 0, 30, 0)]).Side == null, "Enforce distance bounds and real finite overlap.");
        var split = new[] { Line(-20, 0, 0, 0), Line(20, 0, 0, 0) };
        Check(Match(north, split).Side == KerbSide.Left, "Opposite drawing directions on a split centreline.");
        var island = PathGeometry.Prepare(new("ISLAND", [new(new(-10, 0, 1), new(10, 0, 0), 1)]));
        var circle = PathGeometry.Prepare(new("ROUNDABOUT", [
            new(new(-6, 0, 0), new(6, 0, 0), 1), new(new(6, 0, 0), new(-6, 0, 0), 1)]), centreline: true);
        Check(Match(island, [circle]).Side == KerbSide.Right &&
            Match(island, [PathGeometry.Reverse(circle)]).Side == KerbSide.Right,
            "Concentric arcs should face away from a closed centreline.");
        const double x = 260488.36, y = 2709733.83;
        var withCuts = PathGeometry.Prepare(new("TINY", [new(new(x, y, 0), new(x + 20, y, 0), 0)]),
            breakFractions: _ => Enumerable.Range(1, 1000).Select(i => i / 100000d).ToArray());
        Check(Match(withCuts, [Line(x, y - 4, x + 1, y - 4)]).Side == null,
            "A dense cluster of TIN stations must not outweigh the remaining length.");
        Check(Match(withCuts, [Line(x, y - 4, x + 20, y - 4)]).Side == KerbSide.Left,
            "A guide at the minimum offset should survive survey coordinates and TIN cuts.");
        Console.WriteLine("Centreline offsets, widening, crossings, shielding, junctions and arcs passed.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new Exception(message);
    }
}
