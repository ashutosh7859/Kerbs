using System.Text.Json;
using Kerbs;

internal static class ShapeLogChecks
{
    internal static void Run()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"kerbs-shapes-{Guid.NewGuid():N}");
        try
        {
            CheckSpatial(directory);
            CheckSurface(directory);
        }
        finally
        {
            if (Directory.Exists(directory))
                Directory.Delete(directory, recursive: true);
        }
    }

    private static void CheckSpatial(string directory)
    {
        var start = new Point3(701234, 612345, 321);
        var join = new Point3(701237, 612349, 333);
        var end = new Point3(701243, 612357, 334);
        var first = new PathSource("A", [new(start, join, 0)]);
        var second = new PathSource("B", [new(join, end, 0)]);
        using var log = new KerbRunLog(directory);
        var shapes = new KerbShapeLog(InputMode.Polyline3D);
        shapes.WriteSource(log, first);
        shapes.WriteSource(log, second);
        shapes.WritePreparedPath(log, PathGeometry.Prepare(first));

        JsonElement[] entries = Read(log);
        var a = entries[0].GetProperty("vertices");
        var b = entries[1].GetProperty("vertices");
        var stations = entries[2].GetProperty("stations");
        var origin = Point(a[0]);
        var shared = Point(a[1]);
        var furthest = Point(b[1]);
        Check(origin == default, "The first exported vertex must use a local origin.");
        Check(shared == Point(b[0]), "Paths must share one frame and retain shared vertices.");
        Near(5, double.Hypot(shared.X, shared.Y), "Horizontal segment length");
        Near(12, shared.Z, "Relative grade rise");
        Near(15, double.Hypot(furthest.X, furthest.Y), "Spacing across paths");
        Check(Point(stations[1].GetProperty("Point")) == shared, "Source and prepared geometry must align.");
        Check(!entries.Any(entry => entry.GetRawText().Contains("70123", StringComparison.Ordinal) ||
            entry.GetRawText().Contains("61234", StringComparison.Ordinal)),
            "The original drawing coordinates must not appear in the log.");
    }

    private static void CheckSurface(string directory)
    {
        var start = new Point3(700000, 600000, 0);
        var end = new Point3(700004, 600000, 0);
        var source = new PathSource("C", [new(start, end, 0.05)]);
        var next = new PathSource("D", [new(end, end with { X = end.X + 3 }, 0)]);
        using var log = new KerbRunLog(directory);
        var shapes = new KerbShapeLog(InputMode.Surface2D);
        shapes.WriteSource(log, source);
        shapes.WriteSource(log, next);
        shapes.WritePreparedPath(log, PathGeometry.Prepare(source, _ => 850));
        shapes.WritePreparedPath(log, PathGeometry.Prepare(next, _ => 853));

        JsonElement[] entries = Read(log);
        var sourceData = entries[0];
        Check(sourceData.GetProperty("vertices")[0].GetProperty("Z").ValueKind == JsonValueKind.Null,
            "Unsampled 2D input must carry no elevation.");
        Near(0.05, sourceData.GetProperty("bulges")[0].GetDouble(), "Signed bulge");
        var first = entries[2].GetProperty("stations")[0].GetProperty("Point");
        var second = entries[3].GetProperty("stations")[0].GetProperty("Point");
        Near(0, Point(first).Z, "The first valid surface elevation is the local datum.");
        Near(3, Point(second).Z, "Prepared paths must share one relative elevation datum.");
    }

    private static JsonElement[] Read(KerbRunLog log)
    {
        string path = log.FilePath ?? throw new Exception("Test usage log was not created.");
        // Reading while the writer is open also checks that events flush during the run.
        using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file);
        var entries = new List<JsonElement>();
        while (reader.ReadLine() is string line)
        {
            using var document = JsonDocument.Parse(line);
            entries.Add(document.RootElement.GetProperty("data").Clone());
        }
        return entries.ToArray();
    }

    private static Point3 Point(JsonElement point) =>
        new(point.GetProperty("X").GetDouble(), point.GetProperty("Y").GetDouble(), point.GetProperty("Z").GetDouble());

    private static void Near(double expected, double actual, string message) =>
        Check(Math.Abs(expected - actual) < 1e-10, message);

    private static void Check(bool condition, string message)
    {
        if (!condition)
            throw new Exception(message);
    }
}
