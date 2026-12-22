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
    // Distinct crossings must survive the endpoint fix.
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
Check(KerbRunLog.ReasonCode("Surface elevation lookup failed at X=700001, Y=600001.") == "elevation_lookup",
    "Only the diagnostic code may be emitted for an elevation failure.");
Check(KerbRunLog.ReasonCode(@"Unrecognized Autodesk error in C:\Confidential\Site.dwg.") == "rejected",
    "Unrecognized diagnostics must not pass through their raw message.");
ProfileChecks.Run();
ShapeLogChecks.Run();
Console.WriteLine("TIN boundary, narrow hole, adjacent section, log reason, and local shape checks passed.");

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
    (double X0, double Y0, double X1, double Y1)? hole = null, bool splitRightEdge = false)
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
    faces.Add(Activator.CreateInstance(face, privateInstance, null, [a, b, c, null], null));
    faces.Add(Activator.CreateInstance(face, privateInstance, null, [a, c, d, null], null));

    AddLoop(splitRightEdge ? [a, b, new Point3(x1, 0, 0), c, d] : [a, b, c, d]);
    if (hole is { } h)
    {
        AddLoop([new(h.X0, h.Y0, 0), new(h.X1, h.Y0, 0), new(h.X1, h.Y1, 0), new(h.X0, h.Y1, 0)]);
    }

    Func<Point3, double> elevation = _ => 0;
    return (SurfaceCoverage)Activator.CreateInstance(coverage, privateInstance, null, [elevation, faces, borders, null], null)!;

    void AddLoop(Point3[] corners)
    {
        for (int index = 0; index < corners.Length; index++)
        {
            Point3 from = corners[index];
            Point3 to = corners[(index + 1) % corners.Length];
            object u = Activator.CreateInstance(xy, from.X, from.Y)!;
            object v = Activator.CreateInstance(xy, to.X, to.Y)!;
            borders.Add(Activator.CreateInstance(edge, u, v));
        }
    }
}
