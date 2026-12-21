using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using CivilSurface = Autodesk.Civil.DatabaseServices.Surface;
using GridSurface = Autodesk.Civil.DatabaseServices.GridSurface;
using TinSurface = Autodesk.Civil.DatabaseServices.TinSurface;

namespace Kerbs;

internal static class CivilInput
{
    internal static PreparedBatch? Prepare(Document document, InputMode mode, double maximumLateralOffset = 0)
    {
        Editor editor = document.Editor;
        var pathOptions = new PromptSelectionOptions
        {
            MessageForAdding = mode == InputMode.Surface2D
                ? "\nSelect 2D lightweight kerb polylines: "
                : "\nSelect 3D kerb polylines: "
        };
        PromptSelectionResult selection = editor.GetSelection(pathOptions);
        if (selection.Status != PromptStatus.OK)
            return null;

        ObjectId surfaceId = ObjectId.Null;
        if (mode == InputMode.Surface2D)
        {
            var surfaceOptions = new PromptEntityOptions("\nSelect a reference surface: ");
            surfaceOptions.SetRejectMessage("\nSelect a Civil 3D surface.");
            surfaceOptions.AddAllowedClass(typeof(CivilSurface), exactMatch: false);
            PromptEntityResult surfaceSelection = editor.GetEntity(surfaceOptions);
            if (surfaceSelection.Status != PromptStatus.OK)
                return null;
            surfaceId = surfaceSelection.ObjectId;
        }

        using Transaction transaction = document.Database.TransactionManager.StartTransaction();
        var sources = new List<PathSource>();
        var rejected = new List<RejectedPath>();
        var paths = new List<PreparedPath>();
        foreach (ObjectId id in selection.Value.GetObjectIds().Distinct())
        {
            string handle = id.Handle.ToString();
            try
            {
                DBObject entity = transaction.GetObject(id, OpenMode.ForRead);
                sources.Add(mode == InputMode.Surface2D
                    ? Read2D(entity, handle)
                    : Read3D(entity, handle, transaction));
            }
            catch (Exception exception) when (IsInputFailure(exception))
            {
                rejected.Add(new(handle, exception.Message));
            }
        }

        SurfaceCoverage? coverage = null;
        if (mode == InputMode.Surface2D && sources.Count > 0)
        {
            try
            {
                DBObject surface = transaction.GetObject(surfaceId, OpenMode.ForRead);
                coverage = surface switch
                {
                    TinSurface tin => SurfaceCoverage.Read(tin, document.Database),
                    GridSurface grid => SurfaceCoverage.Read(grid, document.Database),
                    _ => throw new InvalidOperationException($"Surface type {surface.GetType().Name} is unsupported. Select a TIN or grid surface.")
                };
            }
            catch (Exception exception) when (IsInputFailure(exception))
            {
                string reason = $"Continuous coverage on surface {surfaceId.Handle} is unverified. {exception.Message}";
                rejected.AddRange(sources.Select(source => new RejectedPath(source.Handle, reason)));
                return new PreparedBatch(paths, rejected);
            }
        }

        var uniqueSources = new Dictionary<(Point3, Point3, int), List<PathSource>>();
        foreach (PathSource source in sources)
        {
            try
            {
                Point3 start = source.Segments[0].Start;
                Point3 end = source.Segments[^1].End;
                int count = source.Segments.Count;
                if (uniqueSources.TryGetValue((start, end, count), out var forward))
                    RejectDuplicate(source, forward, reverse: false);
                if (uniqueSources.TryGetValue((end, start, count), out var backward))
                    RejectDuplicate(source, backward, reverse: true);

                PreparedPath path = coverage == null
                    ? PathGeometry.Prepare(source, maximumLateralOffset: maximumLateralOffset)
                    : PathGeometry.Prepare(source, coverage.ElevationAt, coverage.GetBreakFractions,
                        maximumLateralOffset: maximumLateralOffset);
                paths.Add(path);

                if (forward == null)
                {
                    forward = new List<PathSource>();
                    uniqueSources.Add((start, end, count), forward);
                }
                forward.Add(source);
            }
            catch (Exception exception) when (IsInputFailure(exception))
            {
                rejected.Add(new(source.Handle, exception.Message));
            }
        }

        return new PreparedBatch(paths, rejected);
    }

    private static PathSource Read2D(DBObject entity, string handle)
    {
        if (entity is not Polyline polyline)
            throw new InvalidOperationException("Select a lightweight 2D polyline for surface mode.");
        if (polyline.Closed)
            throw new InvalidOperationException("Closed polylines are unsupported.");
        if (polyline.NumberOfVertices < 2)
            throw new InvalidOperationException("The polyline needs at least two vertices.");

        Vector3d normal = polyline.Normal;
        if (normal.X != 0 || normal.Y != 0 || Math.Abs(normal.Z) != 1)
            throw new InvalidOperationException("The lightweight polyline must be horizontal in WCS.");

        Point3d first = polyline.GetPoint3dAt(0);
        var start = new Point3(first.X, first.Y, 0);
        var segments = new PathSegment[polyline.NumberOfVertices - 1];
        for (int i = 0; i < segments.Length; i++)
        {
            Point3d vertex = polyline.GetPoint3dAt(i + 1);
            var end = new Point3(vertex.X, vertex.Y, 0);
            segments[i] = new PathSegment(start, end, normal.Z * polyline.GetBulgeAt(i));
            start = end;
        }
        return new PathSource(handle, segments);
    }

    private static PathSource Read3D(DBObject entity, string handle, Transaction transaction)
    {
        if (entity is not Polyline3d polyline || polyline.PolyType != Poly3dType.SimplePoly)
            throw new InvalidOperationException("Select a standard 3D polyline with straight segments for 3D mode.");
        if (polyline.Closed)
            throw new InvalidOperationException("Closed polylines are unsupported.");

        var points = new List<Point3>();
        foreach (ObjectId id in polyline)
        {
            var vertex = (PolylineVertex3d)transaction.GetObject(id, OpenMode.ForRead);
            Point3d position = vertex.Position;
            points.Add(new Point3(position.X, position.Y, position.Z));
        }
        if (points.Count < 2)
            throw new InvalidOperationException("The polyline needs at least two vertices.");

        var segments = new PathSegment[points.Count - 1];
        for (int i = 0; i < segments.Length; i++)
            segments[i] = new PathSegment(points[i], points[i + 1], 0);
        return new PathSource(handle, segments);
    }

    private static void RejectDuplicate(PathSource source, IEnumerable<PathSource> candidates, bool reverse)
    {
        foreach (PathSource candidate in candidates)
        {
            if (SameSegments(source.Segments, candidate.Segments, reverse))
                throw new InvalidOperationException($"This path duplicates source {candidate.Handle}.");
        }
    }

    private static bool SameSegments(IReadOnlyList<PathSegment> left, IReadOnlyList<PathSegment> right, bool reverse)
    {
        for (int i = 0; i < left.Count; i++)
        {
            PathSegment other = reverse ? right[right.Count - 1 - i] : right[i];
            if (reverse)
                other = new PathSegment(other.End, other.Start, -other.Bulge);
            if (left[i] != other)
                return false;
        }
        return true;
    }

    private static bool IsInputFailure(Exception exception) =>
        exception is AcadException or ArgumentException or InvalidOperationException or ArithmeticException;
}
