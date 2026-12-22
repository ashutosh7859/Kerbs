using Forms = System.Windows.Forms;
using Autodesk.Civil.ApplicationServices;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using AcadErrorStatus = Autodesk.AutoCAD.Runtime.ErrorStatus;
using CivilSurface = Autodesk.Civil.DatabaseServices.Surface;
using GridSurface = Autodesk.Civil.DatabaseServices.GridSurface;
using TinSurface = Autodesk.Civil.DatabaseServices.TinSurface;

namespace Kerbs;

internal static class CivilInput
{
    private sealed record SurfaceChoice(ObjectId Id, string Name);

    private static ObjectId SelectSurface(Document document)
    {
        var choices = new List<SurfaceChoice>();
        using (var transaction = document.Database.TransactionManager.StartOpenCloseTransaction())
        {
            foreach (ObjectId id in CivilApplication.ActiveDocument.GetSurfaceIds())
            {
                if (transaction.GetObject(id, OpenMode.ForRead) is CivilSurface surface &&
                    surface is TinSurface or GridSurface)
                    choices.Add(new SurfaceChoice(id, surface.Name));
            }
        }

        if (choices.Count == 0)
        {
            document.Editor.WriteMessage("\nNo TIN or grid surfaces in this drawing.");
            return ObjectId.Null;
        }

        using var dialog = new Forms.Form
        {
            Text = "Kerbs – Select reference surface",
            StartPosition = Forms.FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            Padding = new Forms.Padding(12),
            MinimumSize = new System.Drawing.Size(440, 260),
            ClientSize = new System.Drawing.Size(480, 300)
        };
        var list = new Forms.ListBox
        {
            Dock = Forms.DockStyle.Fill,
            IntegralHeight = false,
            HorizontalScrollbar = true,
            DisplayMember = nameof(SurfaceChoice.Name),
            DataSource = choices.OrderBy(choice => choice.Name, StringComparer.CurrentCultureIgnoreCase).ToList()
        };
        var buttons = new Forms.FlowLayoutPanel
        {
            Dock = Forms.DockStyle.Bottom,
            AutoSize = true,
            FlowDirection = Forms.FlowDirection.RightToLeft,
            Padding = new Forms.Padding(0, 8, 0, 0)
        };
        var cancel = new Forms.Button { Text = "Cancel", AutoSize = true, DialogResult = Forms.DialogResult.Cancel };
        var ok = new Forms.Button { Text = "OK", AutoSize = true, DialogResult = Forms.DialogResult.OK };
        var pick = new Forms.Button { Text = "Pick in drawing", AutoSize = true, DialogResult = Forms.DialogResult.Retry };
        buttons.Controls.AddRange([cancel, ok, pick]);
        dialog.Controls.Add(list);
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        list.DoubleClick += (_, _) => ok.PerformClick();

        var result = Application.ShowModalDialog(dialog);
        if (result == Forms.DialogResult.OK && list.SelectedItem is SurfaceChoice selected)
            return selected.Id;
        if (result != Forms.DialogResult.Retry)
            return ObjectId.Null;

        var options = new PromptEntityOptions("\nSelect a reference surface: ");
        options.SetRejectMessage("\nSelect a Civil 3D TIN or grid surface.");
        options.AddAllowedClass(typeof(TinSurface), exactMatch: false);
        options.AddAllowedClass(typeof(GridSurface), exactMatch: false);
        var selection = document.Editor.GetEntity(options);
        return selection.Status == PromptStatus.OK ? selection.ObjectId : ObjectId.Null;
    }

    internal static PreparedBatch? Prepare(
        Document document, InputMode mode, double maximumLateralOffset, KerbRunLog log, KerbShapeLog? shapeLog)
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
            surfaceId = SelectSurface(document);
            if (surfaceId.IsNull)
                return null;
        }

        try
        {
            return PrepareSelected(document, mode, maximumLateralOffset, log, shapeLog, selection.Value.GetObjectIds(), surfaceId);
        }
        catch (Exception exception) when (exception is OperationCanceledException or AcadException { ErrorStatus: AcadErrorStatus.UserBreak })
        {
            editor.WriteMessage("\nKerb preparation cancelled.");
            return null;
        }
    }

    private static PreparedBatch PrepareSelected(Document document, InputMode mode, double maximumLateralOffset,
        KerbRunLog log, KerbShapeLog? shapeLog, ObjectId[] selected, ObjectId surfaceId)
    {
        using Transaction transaction = document.Database.TransactionManager.StartTransaction();
        var sources = new List<PathSource>();
        var rejected = new List<RejectedPath>();
        var paths = new List<PreparedPath>();
        var unique = selected.Distinct().ToArray();
        log.Write("selection", new { selected = unique.Length, surface = surfaceId.IsNull ? null : surfaceId.Handle.ToString() });
        var outputsByOwner = new Dictionary<ObjectId, Dictionary<ObjectId, string>>();
        using (var progress = new PreparationProgress("Reading selected kerb paths", unique.Length))
        {
            foreach (ObjectId id in unique)
            {
                progress.Advance();
                string handle = id.Handle.ToString();
                try
                {
                    DBObject entity = transaction.GetObject(id, OpenMode.ForRead);
                    var source = mode == InputMode.Surface2D
                        ? Read2D(entity, handle)
                        : Read3D(entity, handle, transaction);
                    log.Write("source_read", new
                    {
                        handle,
                        segments = source.Segments.Count,
                        arcs = source.Segments.Count(segment => segment.Bulge != 0)
                    });
                    shapeLog?.WriteSource(log, source);
                    if (KerbOutput.FindPriorOutput(transaction, (Entity)entity, outputsByOwner,
                        PreparationProgress.CheckCancellation) is string existing)
                    {
                        rejected.Add(new(handle, $"Existing Kerbs solid {existing} was retained."));
                        log.Write("existing_output", new { handle, existing });
                    }
                    else
                    {
                        sources.Add(source);
                    }
                }
                catch (Exception exception) when (IsInputFailure(exception))
                {
                    rejected.Add(new(handle, exception.Message));
                }
            }
        }

        SurfaceCoverage? coverage = null;
        if (mode == InputMode.Surface2D && sources.Count > 0)
        {
            try
            {
                DBObject surface = transaction.GetObject(surfaceId, OpenMode.ForRead);
                log.Write("surface_read_started", new
                {
                    type = surface is TinSurface ? "tin" : surface is GridSurface ? "grid" : "unsupported"
                });
                document.Editor.WriteMessage("\nReading surface geometry and borders. Press Esc to cancel preparation.");
                coverage = surface switch
                {
                    TinSurface tin => SurfaceCoverage.Read(tin, document.Database),
                    GridSurface grid => SurfaceCoverage.Read(grid, document.Database),
                    _ => throw new InvalidOperationException($"Surface type {surface.GetType().Name} is unsupported. Select a TIN or grid surface.")
                };
                log.Write("surface_read_finished", new { });
            }
            catch (Exception exception) when (IsInputFailure(exception))
            {
                string reason = $"Continuous coverage on surface {surfaceId.Handle} is unverified. {exception.Message}";
                rejected.AddRange(sources.Select(source => new RejectedPath(source.Handle, reason)));
                return new PreparedBatch(paths, rejected);
            }
        }

        var uniqueSources = new Dictionary<(Point3, Point3, int), List<PathSource>>();
        using var pathProgress = new PreparationProgress("Validating kerb paths", sources.Count);
        foreach (PathSource source in sources)
        {
            pathProgress.Advance();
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
                log.Write("path_ready", new { source.Handle, stations = path.Stations.Count });
                shapeLog?.WritePreparedPath(log, path);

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
        exception is AcadException { ErrorStatus: not AcadErrorStatus.UserBreak }
            or ArgumentException or InvalidOperationException or ArithmeticException;
}
