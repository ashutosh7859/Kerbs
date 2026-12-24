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

internal static partial class CivilInput
{
    private sealed record SurfaceChoice(ObjectId Id, string Name);

    internal static ObjectId SelectSurface(Document document, out SurfaceSampling sampling, bool checkOnly = false)
    {
        sampling = default;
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
            Text = $"{KerbBuild.Label} – Select reference surface",
            StartPosition = Forms.FormStartPosition.CenterParent,
            MinimizeBox = false,
            MaximizeBox = false,
            ShowInTaskbar = false,
            Padding = new Forms.Padding(12),
            MinimumSize = new System.Drawing.Size(480, 330),
            ClientSize = new System.Drawing.Size(520, 370)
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
        var edgeOption = new Forms.CheckBox
        {
            Dock = Forms.DockStyle.Bottom,
            AutoSize = true,
            Text = "Exterior – use nearby surface Z outside the outer border"
        };
        var gapOption = new Forms.CheckBox
        {
            Dock = Forms.DockStyle.Bottom,
            AutoSize = true,
            Text = "Gaps – use nearby surface Z for holes and missing coverage"
        };
        var tolerance = new Forms.FlowLayoutPanel { Dock = Forms.DockStyle.Bottom, AutoSize = true };
        var limit = new Forms.NumericUpDown
        {
            Minimum = 1, Maximum = SurfaceSampling.MaximumMillimetres, Value = SurfaceSampling.MaximumMillimetres,
            Width = 65, Enabled = checkOnly
        };
        tolerance.Controls.AddRange([
            new Forms.Label { AutoSize = true, Text = "Maximum horizontal distance (mm)", Margin = new Forms.Padding(0, 6, 4, 0) },
            limit
        ]);
        edgeOption.CheckedChanged += (_, _) => limit.Enabled = checkOnly || edgeOption.Checked || gapOption.Checked;
        gapOption.CheckedChanged += (_, _) => limit.Enabled = checkOnly || edgeOption.Checked || gapOption.Checked;
        dialog.Controls.Add(list);
        dialog.Controls.Add(edgeOption);
        dialog.Controls.Add(gapOption);
        dialog.Controls.Add(tolerance);
        if (checkOnly)
            dialog.Controls.Add(new Forms.Label { Dock = Forms.DockStyle.Bottom, AutoSize = true,
                Text = "KERBSCHECK also previews recovery for failed paths at this limit." });
        dialog.Controls.Add(buttons);
        dialog.AcceptButton = ok;
        dialog.CancelButton = cancel;
        list.DoubleClick += (_, _) => ok.PerformClick();

        var result = Application.ShowModalDialog(dialog);
        sampling = new(edgeOption.Checked, gapOption.Checked, (int)limit.Value);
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

    internal static ObjectId[] TakePreselection(Editor editor)
    {
        var selection = editor.SelectImplied();
        if (selection.Status == PromptStatus.OK && selection.Value.Count > 0)
        {
            var ids = selection.Value.GetObjectIds();
            editor.SetImpliedSelection(Array.Empty<ObjectId>());
            return ids;
        }
        return [];
    }

    internal static PreparedBatch? Prepare(
        Document document, InputMode mode, double maximumLateralOffset, KerbRunLog log, KerbShapeLog? shapeLog,
        HashSet<ObjectId> tracked, ObjectId[] preselected)
    {
        Editor editor = document.Editor;
        var selected = SelectPaths(document, mode, preselected);
        if (selected.Length == 0)
            return null;

        if (!SelectCentrelines(document, selected.ToHashSet(), tracked, out var centrelines))
            return null;
        SurfaceSampling sampling = default;
        ObjectId surfaceId = ObjectId.Null;
        if (mode == InputMode.Surface2D)
        {
            surfaceId = SelectSurface(document, out sampling);
            if (surfaceId.IsNull)
                return null;
            tracked.Add(surfaceId);
        }

        try
        {
            var batch = PrepareSelected(document, mode, maximumLateralOffset, log, shapeLog, selected, surfaceId, tracked, sampling);
            return batch with { Centrelines = centrelines, Selection = selected.Select(id => id.Handle.ToString()).ToArray() };
        }
        catch (Exception exception) when (exception is OperationCanceledException or AcadException { ErrorStatus: AcadErrorStatus.UserBreak })
        {
            editor.WriteMessage("\nKerb preparation cancelled.");
            return null;
        }
    }

    private static PreparedBatch PrepareSelected(Document document, InputMode mode, double maximumLateralOffset,
        KerbRunLog log, KerbShapeLog? shapeLog, ObjectId[] selected, ObjectId surfaceId, HashSet<ObjectId> tracked, SurfaceSampling sampling)
    {
        using Transaction transaction = document.Database.TransactionManager.StartTransaction();
        var sources = new List<PathSource>();
        var rejected = new List<RejectedPath>();
        var paths = new List<PreparedPath>();
        var previews = new Dictionary<string, PathSource>();
        PreparedBatch Complete(string? description)
        {
            foreach (var failure in rejected)
            {
                PreparationProgress.CheckCancellation();
                if (!previews.TryGetValue(failure.Handle, out var source))
                    continue;
                try { failure.Plan = PathGeometry.Prepare(source, centreline: true); }
                catch (Exception ex) when (IsInputFailure(ex)) { /* Keep the handle and original reason. */ }
            }
            return new(paths, rejected, description);
        }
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
                    tracked.Add(id);
                    var source = mode == InputMode.Surface2D
                        ? Read2D(entity, handle)
                        : Read3D(entity, handle, transaction);
                    previews[handle] = source;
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
                        if (entity is Polyline3d spatial)
                            foreach (ObjectId vertexId in spatial)
                                tracked.Add(vertexId);
                    }
                }
                catch (Exception exception) when (IsInputFailure(exception))
                {
                    rejected.Add(new(handle, exception.Message));
                }
            }
        }

        SurfaceCoverage? coverage = null;
        string? surfaceDescription = null;
        if (mode == InputMode.Surface2D && sources.Count > 0)
        {
            try
            {
                DBObject surface = transaction.GetObject(surfaceId, OpenMode.ForRead);
                if (surface is CivilSurface reference)
                    surfaceDescription = DescribeSurface(reference, sampling);
                log.Write("surface_read_started", new
                {
                    type = surface is TinSurface ? "tin" : surface is GridSurface ? "grid" : "unsupported",
                    sampling.Exterior, sampling.Gaps, sampling.LimitMillimetres
                });
                document.Editor.WriteMessage("\nReading surface geometry and borders. Press Esc to cancel preparation.");
                coverage = ReadCoverage(surface, document.Database);
                log.Write("surface_read_finished", new { });
            }
            catch (Exception exception) when (IsInputFailure(exception))
            {
                string reason = $"Continuous coverage on surface {surfaceId.Handle} is unverified. {exception.Message}";
                rejected.AddRange(sources.Select(source => new RejectedPath(source.Handle, reason)));
                return Complete(surfaceDescription);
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
                    : coverage.PreparePath(source, maximumLateralOffset, sampling);
                if (path.Recovery is { } recovery)
                    document.Editor.WriteMessage($"\n{source.Handle} needs individual review. {DescribeRecovery(recovery)}");
                paths.Add(path);
                log.Write("path_ready", new { source.Handle, stations = path.Stations.Count, path.UsesEdgeElevation,
                    recovery = path.Recovery?.Kind.ToString(), maxSampleDistanceMm = path.Recovery?.Distance * 1000 });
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

        return Complete(surfaceDescription);
    }

    internal static string DescribeSurface(CivilSurface surface, SurfaceSampling sampling) =>
        $"{KerbBuild.Label}  |  Surface {surface.Name}  |  Exterior {(sampling.Exterior ? "on" : "off")}  |  " +
        $"Gaps {(sampling.Gaps ? "on" : "off")}" + (sampling.Enabled ? $"  |  Limit {sampling.LimitMillimetres} mm" : "");

    internal static string DescribeRecovery(SurfaceRecovery recovery) =>
        $"{recovery.Summary}. Kerb X={recovery.Source.X:G17}, Y={recovery.Source.Y:G17}. " +
        $"Surface X={recovery.Reference.X:G17}, Y={recovery.Reference.Y:G17}, Z={recovery.Reference.Z:G12} m.";

    internal static SurfaceCoverage ReadCoverage(DBObject surface, Database database) => surface switch
    {
        TinSurface tin => SurfaceCoverage.Read(tin, database),
        GridSurface grid => SurfaceCoverage.Read(grid, database),
        _ => throw new InvalidOperationException($"Surface type {surface.GetType().Name} is unsupported. Select a TIN or grid surface.")
    };

    private static bool IsHorizontal(Polyline line)
    {
        Vector3d normal = line.Normal;
        return normal.X == 0 && normal.Y == 0 && Math.Abs(normal.Z) == 1;
    }

    internal static PathSource Read2D(DBObject entity, string handle, bool centreline = false)
    {
        if (entity is not Polyline polyline)
            throw new InvalidOperationException("Select a lightweight 2D polyline for surface mode.");
        if (polyline.Closed && !centreline)
            throw new InvalidOperationException("Closed polylines are unsupported.");
        if (polyline.NumberOfVertices < 2)
            throw new InvalidOperationException("The polyline needs at least two vertices.");

        if (!IsHorizontal(polyline))
            throw new InvalidOperationException("The lightweight polyline must be horizontal in WCS.");

        double normalZ = polyline.Normal.Z;
        Point3d first = polyline.GetPoint3dAt(0);
        var start = new Point3(first.X, first.Y, 0);
        var segments = new PathSegment[polyline.NumberOfVertices - (polyline.Closed ? 0 : 1)];
        for (int i = 0; i < segments.Length; i++)
        {
            Point3d vertex = polyline.GetPoint3dAt((i + 1) % polyline.NumberOfVertices);
            var end = new Point3(vertex.X, vertex.Y, 0);
            segments[i] = new PathSegment(start, end, normalZ * polyline.GetBulgeAt(i));
            start = end;
        }
        return new PathSource(handle, segments);
    }

    private static PathSource Read3D(DBObject entity, string handle, Transaction transaction, bool centreline = false)
    {
        if (entity is not Polyline3d polyline || polyline.PolyType != Poly3dType.SimplePoly)
            throw new InvalidOperationException("Select a standard 3D polyline with straight segments for 3D mode.");
        if (polyline.Closed && !centreline)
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
        if (polyline.Closed)
            points.Add(points[0]);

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

    internal static bool IsInputFailure(Exception exception) =>
        exception is AcadException { ErrorStatus: not AcadErrorStatus.UserBreak }
            or ArgumentException or InvalidOperationException or ArithmeticException;
}
