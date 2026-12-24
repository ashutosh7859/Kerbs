using System.Collections;
using System.Reflection;
using Kerbs;

var surveyTin = FlatTin(700000, 600000, 700010, 600010);
var surveyArc = new PathSegment(new Point3(700002, 600001.5, 0),
    new Point3(700003.5, 600003.5, 0), 0.1);
CheckCoveredArc(surveyTin, surveyArc);
CheckCoveredArc(surveyTin, new PathSegment(surveyArc.End, surveyArc.Start, -surveyArc.Bulge));

var borderTin = FlatTin(0, -2, 2, 2, splitRightEdge: true);
var borderArc = new PathSegment(new Point3(0, 0, 0), new Point3(2, 0, 0), 0.05);
CheckCoveredArc(borderTin, borderArc);
CheckCoveredArc(borderTin, new PathSegment(borderArc.End, borderArc.Start, -borderArc.Bulge));

var twoCrossingTin = FlatTin(0, -2, 2, 0);
var semicircle = borderArc with { Bulge = 1 };
var plotCuts = twoCrossingTin.GetBreakFractions(semicircle);
Check(plotCuts.Any(cut => Math.Abs(cut - 0.5) < 1e-14),
    "An edge containing the arc endpoint can also cross the arc interior.");
CheckCoveredArc(twoCrossingTin, semicircle);

var tinWithHole = FlatTin(0, 0, 10, 10, (3.233, 4, 3.23301, 6));
try
{
    tinWithHole.GetBreakFractions(new PathSegment(new Point3(1, 5, 0), new Point3(9, 5, 0), 0));
    throw new Exception("A narrow hole was missed.");
}
catch (InvalidOperationException e) when (e.Message.Contains("hole", StringComparison.Ordinal))
{
    Check(e.Message.Contains("Tested interval 0.01 mm") && e.Message.Contains("Nearest border 0.005 mm"),
        "Distinguish the length of the rejected interval from the midpoint offset.");
}

const double east = 259960.32701469789;
const double north = 2709610.9059109837;
// Synthetic parallels at survey coordinates. A long interval can be just
// 2 mm inside a border, even with an intact face at the midpoint.
var parallel = new PathSegment(new(east - 4, north, 0), new(east + 4, north, 0), 0);
var rim = (east - 10, north - 0.002, east + 10, north + 2);
var conflict = FlatTin(east - 20, north - 10, east + 20, north + 30, rim);
foreach (var leg in new[] { parallel, new PathSegment(parallel.End, parallel.Start, 0) })
{
    string message = HoleMessage(conflict, leg);
    Check(message.Contains("Tested interval 8000 mm") && message.Contains("Nearest border 2 mm") &&
        message.Contains("Z=0 m agrees") && KerbRunLog.ReasonCode(message) == "surface_border_conflict",
        $"A border conflict must be reported without admitting the path. {message}");
}

var gap = FlatTin(east - 20, north - 10, east + 20, north + 30,
    (east - 10, north - 1, east + 10, north + 2), lookup: _ => throw new InvalidOperationException(),
    removeHoleFaces: true);
string missing = HoleMessage(gap, parallel);
Check(missing.Contains("No visible face or usable Z") && missing.Contains("Nearest border 1000 mm") &&
    KerbRunLog.ReasonCode(missing) == "surface_coverage", $"A true gap needs separate evidence. {missing}");
var disagreement = FlatTin(east - 20, north - 10, east + 20, north + 30, rim, lookup: _ => 10);
Check(HoleMessage(disagreement, parallel).Contains("disagrees"), "A mismatched elevation cannot verify the face.");
Console.WriteLine("Border conflict, interval length, nearest border and missing face checks passed.");

static string HoleMessage(SurfaceCoverage surface, PathSegment segment)
{
    try { surface.GetBreakFractions(segment); }
    catch (InvalidOperationException e) when (e.Message.Contains("hole")) { return e.Message; }
    throw new Exception("An interior gap was silently accepted.");
}

// Reproduce survey-coordinate rounding at the reported chainage and at a mitred vertex.
double crossing = 12.019002081557185 / 20;
var surveyCorner = new Point3(east + 20, north, 0);
var duplicateSource = new PathSource("ROUNDING", [
    new(new(east, north, 0), surveyCorner, 0), new(surveyCorner, surveyCorner with { Y = north + 2 }, 0)]);
var cleaned = PathGeometry.Prepare(duplicateSource, p => p.X - east,
    leg => leg.End == surveyCorner
        ? [1e-15, crossing, crossing + 1e-14, crossing + 0.000001, 1 - 1e-15]
        : [1e-15]);
Check(cleaned.Stations.Count == 5 &&
    Math.Abs(cleaned.Stations[1].Distance - 12.019002081557185) < 1e-12 &&
    cleaned.Stations[2].Distance > cleaned.Stations[1].Distance &&
    cleaned.Stations[3].Anchor == surveyCorner with { Z = 20 } &&
    Math.Abs(cleaned.Stations[3].MiterScale - Math.Sqrt(2)) < 1e-12,
    "Merge duplicate samples but retain the distinct 20 micrometre cut and exact mitred corner.");
var grade = PathGeometry.Prepare(new("GRADE", [duplicateSource.Segments[0]]),
    p => p.X > east + 10 ? 1 : 0, _ => [0.5, 0.5 + 1e-9]);
Check(grade.Stations.Count == 4 && grade.Stations[2].Anchor.Z == 1,
    "A distinct elevation event must survive even at very close cuts.");

var corridor = FlatTin(east - 1, north, east + 1, north + 1, lookup: p =>
{
    if (p.Y < north)
        throw new Exception("An exterior sample must query the projected edge.");
    return 80 + (p.X - east) * 0.02;
}, meshZ: (x, _) => 80 + (x - east) * 0.02);
var target = new PathSegment(new(east - 1, north, 0), new(east + 1, north, 0), 0.03);
var recovered = corridor.PreparePath(new PathSource("CURVE", [target]), 0.4, new(true, false));
Check(recovered.UsesEdgeElevation && PathGeometry.Reverse(recovered).UsesEdgeElevation &&
    recovered.Stations.Any(s => s.Anchor.Y < north - 0.029) &&
    recovered.Stations.All(s => Math.Abs(s.Anchor.Z - (80 + (s.Anchor.X - east) * 0.02)) < 1e-9),
    "A 30 mm bow must retain its original XY and follow the edge grade.");
ExpectExcluded(corridor, target, false, "leaves");
ExpectExcluded(corridor, target with { Bulge = 0.06 }, true, "50 mm");
ExpectExcluded(tinWithHole, new(new(1, 5, 0), new(9, 5, 0), 0), true, "hole");
// A gap narrower than the station merge tolerance must still fail coverage.
ExpectExcluded(FlatTin(0, 0, 10, 10, (3.233, 4, 3.23300001, 6)),
    new(new(1, 5, 0), new(9, 5, 0), 0), true, "hole");
Check(!borderTin.PreparePath(new("INSIDE", [borderArc]), 0.4, new(true, false)).UsesEdgeElevation,
    "Covered paths must retain ordinary surface sampling.");

CheckRecovery();
CheckRecoveryPreview();

static void CheckRecoveryPreview()
{
    static PathSource Line(double x0, double y0, double x1, double y1) =>
        new("CHECK", [new(new(x0, y0, 0), new(x1, y1, 0), 0)]);

    var strict = new SurfaceSampling(false, false, 30);
    var both = new SurfaceSampling(true, true, 30);
    var surface = FlatTin(0, 0, 10, 10, (4, 4, 6, 6), removeHoleFaces: true);
    var clean = surface.CheckPath(Line(2, 2, 7, 2), strict);
    Check(clean == new SurfaceCheck(null), "Ordinary passes need no preview.");
    var nearRim = Line(4.25, 4.02, 5.75, 4.02);
    var hole = surface.CheckPath(nearRim, strict);
    Check(hole is { Failure: not null, Applied: null, Preview.Kind: RecoveryKind.Hole, PreviewFailure: null } &&
        hole.Failure.Contains("no visible face") && hole.Failure.Contains("Surface Z="),
        "A direct Z inside an invisible area must not change the strict result.");
    var enabled = surface.CheckPath(nearRim, both);
    Check(enabled.Failure == null && enabled.Applied == hole.Preview && enabled.Preview == null,
        "Preview must use the same verified reference as explicit recovery.");
    var exterior = surface.CheckPath(Line(2, -0.01, 4, -0.01), strict);
    Check(exterior.Failure?.Contains("leaves") == true && exterior.Preview?.Kind == RecoveryKind.Exterior,
        "An outside interval can qualify for preview without passing the selected check.");
    var mixed = Line(-0.01, 4.02, 5.5, 4.02);
    var twoOptions = surface.CheckPath(mixed, strict);
    // At x = 0 the long outer loop and a short mesh edge intersect this
    // source at fractions that round to adjacent doubles.
    Check(twoOptions.Preview?.Kind == (RecoveryKind.Exterior | RecoveryKind.Hole) &&
        surface.CheckPath(mixed, new(true, false, 30)).Preview == twoOptions.Preview &&
        surface.CheckPath(mixed, new(false, true, 30)).Preview == twoOptions.Preview,
        "Preview must test all intervals and both options even when one was already enabled.");
    Check(surface.CheckPath(Line(5.5, 4.02, -0.01, 4.02), strict).Preview?.Kind == twoOptions.Preview?.Kind,
        "A split border must also give a single crossing when the path is reversed.");
    var distinct = FlatTin(0, 0, 10, 10, (4, 4, Math.BitIncrement(4d), 6));
    RejectUnresolvedCuts();
    void RejectUnresolvedCuts()
    {
        try { distinct.GetBreakFractions(Line(0, 5, 8, 5).Segments[0]); }
        catch (InvalidOperationException e) when (e.Message.Contains("indistinguishable")) { return; }
        throw new Exception("Two distinct parallel boundaries one double apart cannot be collapsed.");
    }

    var laterGap = surface.CheckPath(Line(-0.01, 5, 7, 5), strict);
    Check(laterGap.Failure?.Contains("leaves") == true && laterGap.Preview == null &&
        laterGap.PreviewFailure?.Contains("1000 mm away") == true,
        "A small first gap must not hide a later wide hole or mark the path recoverable.");
    var stricter = surface.CheckPath(nearRim, new(false, false, 10));
    Check(stricter.Preview == null && stricter.PreviewFailure?.Contains("within 10 mm") == true &&
        stricter.PreviewFailure.Contains("20 mm away"), "Keep a stricter operator limit in the comparison.");
    var unboundedGap = FlatTin(0, 0, 10, 10, (4, 4, 6, 6), removeHoleFaces: true, includeHoleBorder: false);
    var absent = unboundedGap.CheckPath(nearRim, new(false, false, 10));
    Check(absent.PreviewFailure?.Contains("visible mesh edge at this sample is 20 mm away") == true,
        "Measure to a visible mesh edge when the gap has no border loop.");
    var missing = FlatTin(0, 0, 10, 10, lookup: p => p.Y == 0.02
        ? throw new MissingSurfaceElevationException("missing") : 0);
    Check(missing.CheckPath(Line(1, 0.02, 3, 0.02), strict).Preview?.Kind == RecoveryKind.MissingElevation,
        "A missing elevation at the first station is eligible for preview.");

    var summary = SurfaceCheck.Summary([clean, exterior, hole, twoOptions, laterGap, stricter], strict).ToArray();
    Check(summary[0].Contains("6 checked, 5 failed, 1 passed") &&
        summary[1].Contains("30 mm") && summary[1].Contains("3 of 5") && summary[1].Contains("2 remain unresolved") &&
        summary[2].Contains("Exterior only 1, Gaps only 1, both 1") &&
        SurfaceCheck.Summary([enabled], both).Single().Contains("1 need individual review"),
        "Keep selected passes, preview-only candidates and unresolved results distinct.");
    Console.WriteLine("Read-only recovery comparison, independent limits, mixed options and later gaps passed.");
}

static void CheckRecovery()
{
    var gaps = new SurfaceSampling(false, true);
    var narrow = new SurfaceSampling(false, true, 10);
    const double x = 260488.36, y = 2709733.83;
    static double Grade(double a, double b) => 80 + (a - x) * 0.03 + (b - y) * 0.02;
    var parallel = new PathSegment(new(x - 4, y + 0.02, 0), new(x + 4, y + 0.02, 0), 0);
    var rim = (x - 5, y, x + 5, y + 1);
    static PreparedPath Prepare(SurfaceCoverage surface, PathSegment segment, SurfaceSampling options) =>
        surface.PreparePath(new("RECOVER", [segment]), 0.4, options);

    static void Reject(SurfaceCoverage surface, PathSegment segment, SurfaceSampling options, string reason)
    {
        try { Prepare(surface, segment, options); }
        catch (InvalidOperationException ex) when (ex.Message.Contains(reason, StringComparison.OrdinalIgnoreCase)) { return; }
        throw new Exception($"Expected bounded recovery to reject {reason}.");
    }

    foreach (bool border in new[] { true, false })
    {
        var surface = FlatTin(x - 10, y - 10, x + 10, y + 10, rim, lookup: p =>
        {
            if (p.Y > y && p.Y < y + 1 && p.X > x - 5 && p.X < x + 5)
                throw new Exception("No direct lookup inside a known gap.");
            return Grade(p.X, p.Y);
        }, removeHoleFaces: true, meshZ: Grade, includeHoleBorder: border);
        Reject(surface, parallel, narrow, "10 mm");
        Reject(surface, parallel, new(true, false), border ? "hole" : "no visible face");
        foreach (var leg in new[] { parallel, new PathSegment(parallel.End, parallel.Start, 0) })
        {
            var result = Prepare(surface, leg, gaps);
            Check(result.Recovery is { } recovered &&
                recovered.Kind == (border ? RecoveryKind.Hole : RecoveryKind.MissingFace) &&
                Math.Abs(recovered.Distance - 0.02) < 1e-8 && recovered.Reference.Y == y &&
                recovered.Source.X == recovered.Reference.X && result.Stations.Count > 2 &&
                result.Stations.All(s => s.Anchor.Y == y + 0.02 && Math.Abs(s.Anchor.Z - Grade(s.Anchor.X, y)) < 1e-8) &&
                PathGeometry.Reverse(result).Recovery == recovered,
                "Borrow only verified perpendicular Z, preserving XY, grades and review on reversal.");
        }
        // Endpoints are valid. The original arc deviates another 40 mm at midspan.
        Reject(surface, parallel with { Bulge = -0.01 }, gaps, "50 mm");
    }

    var tiny = FlatTin(0, 0, 10, 10, (4.98, 4, 5.02, 6), removeHoleFaces: true);
    var across = new PathSegment(new(3, 5, 0), new(7, 5, 0), 0);
    var recoveredGap = Prepare(tiny, across, gaps);
    Check(recoveredGap.Recovery is { Kind: RecoveryKind.Hole } &&
        Math.Abs(recoveredGap.Recovery.Distance - 0.02) < 1e-8,
        "A narrow hole across the path needs review even when both cut endpoints are covered.");
    Reject(tiny, across, default, "hole");
    Reject(FlatTin(0, 0, 10, 10, (4.94, 4, 5.06, 6), removeHoleFaces: true), across, gaps, "50 mm");
    var splitLevel = FlatTin(0, 0, 10, 10, (4.98, 4, 5.02, 6), removeHoleFaces: true,
        lookup: p => p.X, meshZ: (a, _) => a);
    Reject(splitLevel, across, gaps, "equally near");
    var conflict = FlatTin(x - 10, y - 10, x + 10, y + 10, rim);
    Check(Prepare(conflict, parallel, gaps).Recovery?.Kind == RecoveryKind.Hole,
        "A border conflict must use a verified border even when direct Z would succeed.");
    Reject(FlatTin(x - 10, y - 10, x + 10, y + 10, rim, lookup: _ => 9), parallel, gaps, "disagree");
    Reject(FlatTin(x - 10, y - 10, x + 10, y + 10, rim, lookup: _ => double.NaN), parallel, gaps, "invalid elevation");
    Reject(FlatTin(x - 10, y - 10, x + 10, y + 10, rim, lookup: _ => throw new MissingSurfaceElevationException("none")),
        parallel, gaps, "no verified");
    Reject(FlatTin(0, 0, 10, 10, (3, 0.02, 6, 3), removeHoleFaces: true),
        new(new(4, 0.03, 0), new(5, 0.03, 0), 0), gaps, "ambiguous");

    var inside = new PathSegment(new(1, 0.02, 0), new(6, 0.02, 0), 0);
    var missing = FlatTin(0, 0, 10, 10, lookup: p => p.Y == 0.02
        ? throw new MissingSurfaceElevationException("missing") : 0);
    var borrowed = Prepare(missing, inside, gaps);
    Check(borrowed.Recovery is { Kind: RecoveryKind.MissingElevation, Distance: 0.02 },
        "Host no-elevation results close to a border can use its verified Z.");
    Reject(missing, inside, default, "missing");
    Reject(missing, inside, narrow, "10 mm");
    Reject(FlatTin(0, 0, 10, 10, lookup: _ => throw new InvalidOperationException("API failure")), inside, gaps, "API failure");
    var discardedBorder = FlatTin(0, 0, 10, 10, lookup: p => p.Y <= 0
        ? throw new MissingSurfaceElevationException("missing") : 0);
    var outside = new PathSegment(new(1, -0.02, 0), new(6, -0.02, 0), 0);
    Reject(discardedBorder, outside, gaps, "leaves");
    var nudged = Prepare(discardedBorder, outside, new(true, true));
    Check(nudged.Recovery is { Kind: RecoveryKind.Exterior, Distance: > 0.02 and <= 0.0201 },
        "When the border lookup fails, verify any tiny inward offset and count it against the limit.");
    Reject(discardedBorder, outside, new(true, true, 20), "no verified");
    var corner = new PathSegment(new(-0.03, -0.02, 0), new(-0.03, -0.03, 0), 0);
    var flat = FlatTin(0, 0, 10, 10);
    Reject(flat, corner, new(true, false, 40), "40 mm");
    Check(Prepare(flat, corner, new(true, false)).Recovery is { Reference.X: 0, Reference.Y: 0 },
        "Project to the actual corner, never to an infinite continuation of the border.");
    var grid = FlatTin(0, 0, 10, 10, (3, 4, 7, 6), removeHoleFaces: true, grid: true,
        lookup: p => p.X * p.Y, meshZ: (a, b) => a * b);
    var gridLeg = new PathSegment(new(3.5, 4.02, 0), new(6.5, 4.02, 0), 0);
    Check(Prepare(grid, gridLeg, gaps).Stations.All(s => Math.Abs(s.Anchor.Z - 4 * s.Anchor.X) < 1e-9),
        "A grid gap must query the verified grid border and retain its varying grade.");
    Check(!Prepare(missing, across, new(true, true)).UsesEdgeElevation, "A failed previous path must not contaminate a later one.");
    try { Prepare(tiny, across, new(false, true, 51)); throw new Exception("Allowed more than 50 mm."); }
    catch (ArgumentOutOfRangeException) { }
    Console.WriteLine("Bounded hole, absent mesh, grade, border conflict, tie, missing elevation and review checks passed.");
}

static void ExpectExcluded(SurfaceCoverage surface, PathSegment segment, bool allowEdge, string reason)
{
    try
    {
        surface.PreparePath(new("TEST", [segment]), 0.4, new(allowEdge, false));
        throw new Exception($"Expected surface rejection for {reason}.");
    }
    catch (InvalidOperationException ex) when (ex.Message.Contains(reason, StringComparison.Ordinal)) { }
}

var dimensions = KerbProfiles.Dimensions(KerbType.RolledJ1).ToDictionary(item => item.Key, item => item.Default);
KerbProfile profile = KerbProfiles.Build(KerbType.RolledJ1, dimensions);
double turn = 20 * Math.PI / 180;
var start = new Point3(0, 0, 0);
var join = new Point3(0.05, 0, 0);
var end = new Point3(join.X + Math.Cos(turn), Math.Sin(turn), 0);
var tight = PathGeometry.Prepare(new PathSource("TEST1", [new(start, join, 0), new(join, end, 0)]));
Check(SectionGeometry.PathClearanceIssue(tight, profile, KerbSide.Left)?.Contains(
    "fold", StringComparison.Ordinal) == true, "The 50 mm inside span must be flagged.");
Check(SectionGeometry.PathClearanceIssue(tight, profile, KerbSide.Right) is null,
    "The same path must remain usable on the outside.");
Check(SectionGeometry.PathClearanceIssue(PathGeometry.Reverse(tight), profile, KerbSide.Right) is not null,
    "Reversing the path must preserve which physical side folds.");

var longJoin = new Point3(0.5, 0, 0);
var longEnd = end with { X = longJoin.X + Math.Cos(turn) };
var longSpan = PathGeometry.Prepare(new PathSource("TEST2", [new(start, longJoin, 0), new(longJoin, longEnd, 0)]));
Check(SectionGeometry.PathClearanceIssue(longSpan, profile, KerbSide.Left) is null,
    "A shallow turn with adequate clearance must remain usable.");
// Tangent quarter arcs lead into and out of a return with square corners at vertices 4 and 5.
double quarter = Math.Tan(Math.PI / 8);
var a = new Point3(1, 0, 0);
var b = new Point3(2, 1, 0);
var c = new Point3(2, 2, 0);
var d = new Point3(7, 2, 0);
var arcStart = new Point3(7, 1, 0);
var f = new Point3(8, 0, 0);
var source = new PathSource("RETURN", [
    new(start, a, 0), new(a, b, quarter), new(b, c, 0), new(c, d, 0),
    new(d, arcStart, 0), new(arcStart, f, quarter), new(f, new Point3(9, 0, 0), 0)]);
var path = PathGeometry.Prepare(source, p => p.X / 10,
    segment => segment.Bulge == 0 ? [0.001, 0.999] : []);
foreach (KerbSide side in Enum.GetValues<KerbSide>())
{
    Check(SectionGeometry.PathClearanceIssue(path, profile, side) is null,
        "Surface cuts close to square corners must preserve clearance.");
    double offset = side == KerbSide.Right ? 0.4 : -0.4;
    foreach (var (corner, x) in new[] { (c, c.X + offset), (d, d.X - offset) })
    {
        var station = path.Stations.Single(s => s.Anchor == corner with { Z = corner.X / 10 });
        var points = SectionGeometry.Place(station, profile, side).Points;
        Check(points.Any(p => Math.Abs(p.X - x) < 1e-10 && Math.Abs(p.Y - (corner.Y - offset)) < 1e-10),
            "The J1 back edge must stay 400 mm from both legs.");
        var reversed = PathGeometry.Reverse(path).Stations.Single(s => s.Anchor == station.Anchor);
        var opposite = side == KerbSide.Left ? KerbSide.Right : KerbSide.Left;
        Check(points.All(SectionGeometry.Place(reversed, profile, opposite).Points.Contains),
            "Reversing direction and flipping sides must preserve the mitre.");
    }
}

var shortLeg = new Point3(0.35, 0, 0);
var square = PathGeometry.Prepare(new PathSource("SHORT", [
    new(start, shortLeg, 0), new(shortLeg, shortLeg with { Y = 1 }, 0)]));
Check(SectionGeometry.PathClearanceIssue(square, profile, KerbSide.Left) is not null &&
    SectionGeometry.PathClearanceIssue(square, profile, KerbSide.Right) is null,
    "A 350 mm leg cannot accommodate a 400 mm inside mitre.");
try
{
    PathGeometry.Prepare(new PathSource("REVERSAL", [new(start, a, 0), new(a, longJoin, 0)]));
    throw new Exception("A doubled-back path was accepted.");
}
catch (InvalidOperationException ex) when (KerbRunLog.ReasonCode(ex.Message) == "corner") { }

Check(KerbRunLog.ReasonCode("Surface elevation lookup failed at X=700001, Y=600001.") == "elevation_lookup",
    "Only the diagnostic code may be emitted for an elevation failure.");
Check(KerbRunLog.ReasonCode(@"Unrecognized Autodesk error in C:\Confidential\Site.dwg.") == "rejected",
    "Unrecognized diagnostics must not pass through their raw message.");
SidePlanChecks.Run();
LayerChecks.Run();
CentrelineChecks.Run();
ProfileChecks.Run();
ShapeLogChecks.Run();
Console.WriteLine("TIN boundary, duplicate station, corridor edge, narrow hole, adjacent section, mitred corner, log reason, and local shape checks passed.");

static void CheckCoveredArc(SurfaceCoverage surface, PathSegment segment)
{
    var path = PathGeometry.Prepare(new PathSource("ARC", [segment]), surface.ElevationAt, surface.GetBreakFractions);
    Check(path.Stations.Count > 2 && path.Stations[^1].Anchor == segment.End, "A covered arc lost its exact endpoint.");
}

static void Check(bool condition, string message)
{
    if (!condition)
        throw new Exception(message);
}

static SurfaceCoverage FlatTin(double x0, double y0, double x1, double y1,
    (double X0, double Y0, double X1, double Y1)? hole = null, bool splitRightEdge = false, Func<Point3, double>? lookup = null,
    bool removeHoleFaces = false, Func<double, double, double>? meshZ = null, bool includeHoleBorder = true,
    bool grid = false)
{
    // Populate the private coverage snapshot using synthetic faces and borders.
    // The native Autodesk loader is outside this host-independent test.
    const BindingFlags privateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    Type coverage = typeof(SurfaceCoverage);
    Type face = coverage.GetNestedType("Face", BindingFlags.NonPublic)!;
    Type edge = coverage.GetNestedType("Edge", BindingFlags.NonPublic)!;
    Type xy = coverage.GetNestedType("XY", BindingFlags.NonPublic)!;
    IList faces = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(face))!;
    IList borders = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(edge))!;

    var a = new Point3(x0, y0, 0);
    var b = new Point3(x1, y0, 0);
    var c = new Point3(x1, y1, 0);
    var d = new Point3(x0, y1, 0);
    if (removeHoleFaces && hole is { } cut)
    {
        AddFaces(x0, y0, x1, cut.Y0);
        AddFaces(x0, cut.Y1, x1, y1);
        AddFaces(x0, cut.Y0, cut.X0, cut.Y1);
        AddFaces(cut.X1, cut.Y0, x1, cut.Y1);
    }
    else
        AddFaces(x0, y0, x1, y1);

    void AddFaces(double left, double bottom, double right, double top)
    {
        Point3 Vertex(double x, double y) => new(x, y, meshZ?.Invoke(x, y) ?? 0);
        Point3 p = Vertex(left, bottom), q = Vertex(right, bottom);
        Point3 r = Vertex(right, top), s = Vertex(left, top);
        object? cell = grid ? Activator.CreateInstance(coverage.GetNestedType("GridGrade", BindingFlags.NonPublic)!,
            privateInstance, null, [p, q, r, s], null) : null;
        faces.Add(Activator.CreateInstance(face, privateInstance, null, [p, q, r, cell], null));
        faces.Add(Activator.CreateInstance(face, privateInstance, null, [p, r, s, cell], null));
    }

    int loop = 0;
    AddLoop(splitRightEdge ? [a, b, new Point3(x1, 0, 0), c, d] : [a, b, c, d]);
    if (includeHoleBorder && hole is { } h)
    {
        AddLoop([new(h.X0, h.Y0, 0), new(h.X1, h.Y0, 0), new(h.X1, h.Y1, 0), new(h.X0, h.Y1, 0)]);
    }

    Func<Point3, double> elevation = lookup ?? (_ => 0);
    return (SurfaceCoverage)Activator.CreateInstance(coverage, privateInstance, null, [elevation, faces, borders, null], null)!;

    void AddLoop(Point3[] corners)
    {
        loop++;
        for (int index = 0; index < corners.Length; index++)
        {
            Point3 from = corners[index];
            Point3 to = corners[(index + 1) % corners.Length];
            object u = Activator.CreateInstance(xy, from.X, from.Y)!;
            object v = Activator.CreateInstance(xy, to.X, to.Y)!;
            object border = Activator.CreateInstance(edge, u, v)!;
            edge.GetProperty("Loop", privateInstance)!.SetValue(border, loop);
            borders.Add(border);
        }
    }
}
