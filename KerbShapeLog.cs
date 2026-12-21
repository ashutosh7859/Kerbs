using System.Security.Cryptography;

namespace Kerbs;

internal sealed class KerbShapeLog
{
    private readonly InputMode mode;
    private readonly double sin;
    private readonly double cos;
    private PlanVector? origin;
    private double? elevationDatum;

    internal KerbShapeLog(InputMode mode)
    {
        this.mode = mode;
        double angle = RandomNumberGenerator.GetInt32(1, int.MaxValue) * (Math.Tau / int.MaxValue);
        (sin, cos) = Math.SinCos(angle);
    }

    internal void WriteSource(KerbRunLog log, PathSource source)
    {
        if (!log.Available || source.Segments.Count == 0)
            return;

        bool spatial = mode == InputMode.Polyline3D;
        var vertices = new LocalPoint[source.Segments.Count + 1];
        var bulges = new double[source.Segments.Count];
        if (!TryProject(source.Segments[0].Start, spatial, out vertices[0]))
        {
            Omit(log, source.Handle, "source");
            return;
        }

        for (int index = 0; index < source.Segments.Count; index++)
        {
            var segment = source.Segments[index];
            if (!double.IsFinite(segment.Bulge) || !TryProject(segment.End, spatial, out vertices[index + 1]))
            {
                Omit(log, source.Handle, "source");
                return;
            }
            bulges[index] = segment.Bulge;
        }

        log.Write("local_source_geometry", new { source.Handle, vertices, bulges });
    }

    internal void WritePreparedPath(KerbRunLog log, PreparedPath path)
    {
        if (!log.Available)
            return;

        var stations = new LocalStation[path.Stations.Count];
        for (int index = 0; index < path.Stations.Count; index++)
        {
            var station = path.Stations[index];
            var tangent = Rotate(station.Tangent.X, station.Tangent.Y);
            if (!double.IsFinite(station.Distance) || !double.IsFinite(tangent.X) ||
                !double.IsFinite(tangent.Y) || !TryProject(station.Anchor, true, out var point))
            {
                Omit(log, path.Handle, "prepared");
                return;
            }
            stations[index] = new LocalStation(station.Distance, point, tangent.X, tangent.Y);
        }

        log.Write("local_prepared_geometry", new { path.Handle, stations });
    }

    private bool TryProject(Point3 point, bool includeElevation, out LocalPoint local)
    {
        local = default;
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) ||
            (includeElevation && !double.IsFinite(point.Z)))
            return false;

        var anchor = origin ??= new PlanVector(point.X, point.Y);
        PlanVector xy = Rotate(point.X - anchor.X, point.Y - anchor.Y);
        double? height = includeElevation ? point.Z - (elevationDatum ??= point.Z) : null;
        if (!double.IsFinite(xy.X) || !double.IsFinite(xy.Y) ||
            (height is double relativeZ && !double.IsFinite(relativeZ)))
            return false;

        local = new LocalPoint(xy.X, xy.Y, height);
        return true;
    }

    private PlanVector Rotate(double x, double y) => new(cos * x - sin * y, sin * x + cos * y);

    private static void Omit(KerbRunLog log, string handle, string geometry) =>
        log.Write("local_geometry_omitted", new { handle, geometry, reason = "invalid_geometry" });

    private readonly record struct LocalPoint(double X, double Y, double? Z);
    private readonly record struct LocalStation(double Distance, LocalPoint Point, double TangentX, double TangentY);
}
