using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;
using Autodesk.Civil;
using Autodesk.Civil.DatabaseServices;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using CivilSurface = Autodesk.Civil.DatabaseServices.Surface;
using DBObject = Autodesk.AutoCAD.DatabaseServices.DBObject;

namespace Kerbs;

internal sealed partial class SurfaceCoverage
{
    internal static SurfaceCoverage Read(TinSurface surface, Database database)
    {
        var faces = new List<Face>();
        PreparationProgress.CheckCancellation();
        using (TinSurfaceTriangleCollection triangles = surface.GetTriangles(false))
        using (var progress = new PreparationProgress("Reading TIN triangles", triangles.Count))
        {
            foreach (TinSurfaceTriangle triangle in triangles)
            {
                using var face = triangle;
                progress.Advance();
                using var a = face.Vertex1;
                using var b = face.Vertex2;
                using var c = face.Vertex3;
                faces.Add(new Face(ToPoint(a.Location), ToPoint(b.Location), ToPoint(c.Location)));
            }
        }

        if (faces.Count == 0)
            throw new InvalidOperationException("The TIN has no visible triangles.");
        return new SurfaceCoverage(point => LookupElevation(surface, point), faces,
            ReadBorders(database, () => surface.ExtractBorder(SurfaceExtractionSettingsType.Plan)),
            PreparationProgress.CheckCancellation);
    }

    internal static SurfaceCoverage Read(GridSurface surface, Database database)
    {
        var faces = new List<Face>();
        PreparationProgress.CheckCancellation();
        var cells = surface.GetCells(false);
        using (var progress = new PreparationProgress("Reading grid cells", cells.Count))
        foreach (GridSurfaceCell cell in cells)
        {
            using var gridCell = cell;
            progress.Advance();
            using var topLeft = gridCell.TopLeftVertex;
            using var topRight = gridCell.TopRightVertex;
            using var bottomLeft = gridCell.BottomLeftVertex;
            using var bottomRight = gridCell.BottomRightVertex;
            Point3 a = ToPoint(topLeft.Location);
            Point3 b = ToPoint(topRight.Location);
            Point3 c = ToPoint(bottomRight.Location);
            Point3 d = ToPoint(bottomLeft.Location);
            var grid = new GridGrade(a, b, c, d);
            faces.Add(new Face(a, b, c, grid));
            faces.Add(new Face(a, c, d, grid));
        }

        if (faces.Count == 0)
            throw new InvalidOperationException("The grid has no visible cells.");
        return new SurfaceCoverage(point => LookupElevation(surface, point), faces,
            ReadBorders(database, () => surface.ExtractBorder(SurfaceExtractionSettingsType.Plan)),
            PreparationProgress.CheckCancellation);
    }

    private static double LookupElevation(CivilSurface surface, Point3 point)
    {
        try
        {
            return surface.FindElevationAtXY(point.X, point.Y);
        }
        catch (PointNotOnEntityException exception)
        {
            throw new MissingSurfaceElevationException($"The surface has no elevation at {Location(point)}.", exception);
        }
        catch (Exception exception) when (exception is AcadException or ArgumentException or InvalidOperationException)
        {
            throw new InvalidOperationException($"Surface elevation lookup failed at {Location(point)}. {exception.Message}", exception);
        }

    }

    private static List<Edge> ReadBorders(Database database, Func<ObjectIdCollection> extract)
    {
        var result = new List<Edge>();
        using Transaction scratch = database.TransactionManager.StartTransaction();
        try
        {
            PreparationProgress.CheckCancellation();
            using ObjectIdCollection ids = extract();
            int loop = 0;
            foreach (ObjectId id in ids)
            {
                PreparationProgress.CheckCancellation();
                loop++;
                List<XY> points = ReadBorder(scratch.GetObject(id, OpenMode.ForRead), scratch);
                for (int i = 0; i < points.Count; i++)
                {
                    XY a = points[i];
                    XY b = points[(i + 1) % points.Count];
                    if (a != b)
                        result.Add(new Edge(a, b).Ordered with { Loop = loop });
                }
            }
        }
        finally
        {
            // ExtractBorder adds entities to this drawing. Roll back even if a loop is unusable.
            scratch.Abort();
        }

        if (result.Count == 0)
            throw new InvalidOperationException("Civil 3D returned no closed plan borders for the surface.");
        return result;
    }

    private static List<XY> ReadBorder(DBObject entity, Transaction transaction)
    {
        var points = new List<XY>();
        bool closed;
        switch (entity)
        {
            case Polyline polyline:
                closed = polyline.Closed;
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                {
                    if (polyline.GetBulgeAt(i) != 0)
                        throw new InvalidOperationException("Civil 3D returned a curved surface border.");
                    points.Add(XY.Of(ToPoint(polyline.GetPoint3dAt(i))));
                }
                break;

            case Polyline3d polyline when polyline.PolyType == Poly3dType.SimplePoly:
                closed = polyline.Closed;
                foreach (ObjectId id in polyline)
                    points.Add(XY.Of(ToPoint(((PolylineVertex3d)transaction.GetObject(id, OpenMode.ForRead)).Position)));
                break;

            default:
                throw new InvalidOperationException($"Civil 3D returned a surface border of type {entity.GetType().Name}.");
        }

        if (points.Count > 1 && points[0] == points[^1])
        {
            points.RemoveAt(points.Count - 1);
            closed = true;
        }
        if (!closed || points.Distinct().Count() < 3)
            throw new InvalidOperationException("Civil 3D returned an open or degenerate surface border.");
        return points;
    }

    private static Point3 ToPoint(Point3d p)
    {
        if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z))
            throw new InvalidOperationException("Civil 3D returned a surface vertex with invalid coordinates.");
        return new Point3(p.X, p.Y, p.Z);
    }
}
