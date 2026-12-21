using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace Kerbs;

internal static class KerbReview
{
    internal static IReadOnlyList<ApprovedPath>? Run(
        Document document, IReadOnlyList<PreparedPath> paths, KerbProfile profile, KerbRunLog log)
    {
        if (paths.Count == 0)
            return Array.Empty<ApprovedPath>();

        Editor editor = document.Editor;
        editor.WriteMessage("\nCyan arrows show the current path direction. Orange ticks mark the selected kerb side.");
        editor.WriteMessage($"\nMagenta shows the footprint and sample sections for {profile.Name}.");
        editor.WriteMessage("\nDirection reverses the focused path. Markers saves arrows on a drawing layer.");
        editor.WriteMessage("\nBulk fills unset sides. Approve each path you want to include.");

        ReviewRow[] rows = paths.Select(path => new ReviewRow(path)).ToArray();
        using var preview = new PathPreview();
        KerbDirectionArrows? markers = null;
        PreparedPath? displayedPath = null;
        KerbSide? displayedSide = null;
        string? clearanceIssue = null;
        int index = 0;
        while (true)
        {
            ReviewRow row = rows[index];
            if (displayedPath != row.Path || displayedSide != row.Side)
            {
                preview.Clear();
                preview.Draw(row.Path, row.Side, profile);
                editor.UpdateScreen();
                displayedPath = row.Path;
                displayedSide = row.Side;
                clearanceIssue = row.Side is KerbSide side
                    ? SectionGeometry.PathClearanceIssue(row.Path, profile, side)
                    : null;
                if (clearanceIssue is not null)
                {
                    editor.WriteMessage($"\nSource {row.Path.Handle}. {clearanceIssue}");
                    log.Write("side_invalid", new { row.Path.Handle, side = row.Side.ToString(), row.Path.IsReversed,
                        reason = KerbRunLog.ReasonCode(clearanceIssue) });
                }
            }

            var (action, _) = Prompt(
                document, preview,
                $"\nKerb {index + 1}/{rows.Length}, source {row.Path.Handle}, {row.Status}, " +
                $"side {row.Side?.ToString() ?? "unset"}, direction {(row.Path.IsReversed ? "reversed" : "as drawn")}",
                Keywords);
            switch (action)
            {
                case null:
                    return null;
                case "Left":
                case "Right":
                    row.SelectSide(action == "Left" ? KerbSide.Left : KerbSide.Right);
                    log.Write("side_selected", new { row.Path.Handle, side = action, row.Path.IsReversed });
                    break;
                case "Direction":
                    row.Reverse();
                    log.Write("direction_changed", new { row.Path.Handle, row.Path.IsReversed });
                    if (markers is not null)
                    {
                        try
                        {
                            markers.Refresh(row.Path);
                        }
                        catch (Exception exception)
                        {
                            editor.WriteMessage(
                                $"\nCould not refresh saved markers for source {row.Path.Handle} " +
                                $"on layer {markers.LayerName}. {exception.Message}");
                        }
                    }
                    break;
                case "Markers":
                    if (markers is not null)
                    {
                        editor.WriteMessage($"\nThis review already has direction marker layer {markers.LayerName}.");
                        break;
                    }

                    try
                    {
                        markers = KerbDirectionArrows.Create(document, rows.Select(candidate => candidate.Path).ToArray());
                    }
                    catch (Exception exception)
                    {
                        editor.WriteMessage($"\nCould not save direction markers. {exception.Message}");
                        break;
                    }
                    editor.WriteMessage($"\nDirection markers are on layer {markers.LayerName}.");
                    break;
                case "Bulk":
                    ReviewRow[] unsetRows = rows
                        .Where(candidate => candidate.Status == ReviewStatus.Pending && candidate.Side is null)
                        .ToArray();
                    if (unsetRows.Length == 0)
                    {
                        editor.WriteMessage("\nAll pending paths already have a side.");
                        break;
                    }

                    var (bulkSide, drawingDeactivated) = Prompt(
                        document, preview, $"\nSet the side for {unsetRows.Length} unassigned pending path(s)",
                        ["Left", "Right"]);
                    if (drawingDeactivated)
                        return null;
                    if (bulkSide is null)
                        break;

                    foreach (ReviewRow unsetRow in unsetRows)
                        unsetRow.SelectSide(bulkSide == "Left" ? KerbSide.Left : KerbSide.Right);
                    log.Write("bulk_side_selected", new { side = bulkSide, assigned = unsetRows.Length });
                    break;
                case "Approve":
                    if (row.Side is null)
                    {
                        editor.WriteMessage("\nChoose Left or Right before approving this path.");
                        break;
                    }

                    if (clearanceIssue is not null)
                    {
                        editor.WriteMessage($"\nChoose another side or skip this path. {clearanceIssue}");
                        break;
                    }

                    row.Status = ReviewStatus.Approved;
                    log.Write("path_approved", new { row.Path.Handle, side = row.Side.ToString(), row.Path.IsReversed });
                    index = NextPending(rows, index);
                    break;
                case "Skip":
                    row.Status = ReviewStatus.Skipped;
                    log.Write("path_skipped", new { row.Path.Handle });
                    index = NextPending(rows, index);
                    break;
                case "Previous":
                    index = Math.Max(index - 1, 0);
                    break;
                case "Next":
                    index = Math.Min(index + 1, rows.Length - 1);
                    break;
                case "Zoom":
                    preview.Zoom(editor);
                    break;
                case "Finish":
                    var approved = new List<ApprovedPath>();
                    int skipped = 0;
                    foreach (ReviewRow candidate in rows)
                    {
                        if (candidate.Status == ReviewStatus.Approved && candidate.Side is KerbSide selectedSide)
                            approved.Add(new ApprovedPath(candidate.Path, selectedSide));
                        else if (candidate.Status == ReviewStatus.Skipped)
                            skipped++;
                    }
                    editor.WriteMessage(
                        $"\nKerb review finished with {approved.Count} approved, {skipped} skipped, " +
                        $"and {rows.Length - approved.Count - skipped} pending.");
                    log.Write("review_finished", new { approved = approved.Count, skipped,
                        pending = rows.Length - approved.Count - skipped });
                    return approved;
            }
        }
    }

    private static readonly string[] Keywords =
        ["Left", "Right", "Direction", "Markers", "Bulk", "Approve", "Skip", "Previous", "Next", "Zoom", "Finish"];

    private static int NextPending(ReviewRow[] rows, int currentIndex)
    {
        for (int offset = 1; offset < rows.Length; offset++)
        {
            int index = (currentIndex + offset) % rows.Length;
            if (rows[index].Status == ReviewStatus.Pending)
                return index;
        }
        return currentIndex;
    }

    private static (string? Action, bool DrawingDeactivated) Prompt(
        Document document, PathPreview preview, string message, string[] keywords)
    {
        DocumentCollection documents = Application.DocumentManager;
        bool drawingDeactivated = false;
        void ClearOnDeactivation(object sender, DocumentCollectionEventArgs e)
        {
            if (e.Document != document)
                return;

            drawingDeactivated = true;
            preview.Clear();
        }

        var prompt = new PromptKeywordOptions(message) { AllowNone = false };
        foreach (string keyword in keywords)
            prompt.Keywords.Add(keyword);

        documents.DocumentToBeDeactivated += ClearOnDeactivation;
        try
        {
            PromptResult result = document.Editor.GetKeywords(prompt);
            return (!drawingDeactivated && result.Status == PromptStatus.OK ? result.StringResult : null, drawingDeactivated);
        }
        finally
        {
            documents.DocumentToBeDeactivated -= ClearOnDeactivation;
        }
    }

    private enum ReviewStatus { Pending, Approved, Skipped }

    private sealed class ReviewRow(PreparedPath path)
    {
        private readonly PreparedPath _source = path;
        private PreparedPath? _reversed;
        internal PreparedPath Path => _reversed ?? _source;
        internal KerbSide? Side { get; private set; }
        internal ReviewStatus Status { get; set; }

        internal void SelectSide(KerbSide side)
        {
            if (Side != side || Status == ReviewStatus.Skipped)
                Status = ReviewStatus.Pending;
            Side = side;
        }

        internal void Reverse()
        {
            _reversed = _reversed is null ? PathGeometry.Reverse(_source) : null;
            if (Status == ReviewStatus.Approved)
                Status = ReviewStatus.Pending;
        }
    }

    private sealed class PathPreview : IDisposable
    {
        private const int MaximumPreviewStations = 257;
        private const short DirectionColor = 4;
        private const short SideColor = 30;
        private const short ProfileColor = 6;
        private readonly TransientManager _manager = TransientManager.CurrentTransientManager;
        private readonly IntegerCollection _viewports = new();
        private readonly List<Line> _lines = new();

        internal void Draw(PreparedPath path, KerbSide? side, KerbProfile? profile)
        {
            IReadOnlyList<SectionStation> stations = path.Stations;
            if (stations.Count < 2)
                throw new InvalidOperationException($"Source {path.Handle} has fewer than two preview stations.");

            int count = Math.Min(stations.Count, MaximumPreviewStations);
            double length = stations[^1].Distance - stations[0].Distance;
            double markerSize = Math.Min(length / 5, Math.Max(length / 35, 0.12));
            Point3d previousAnchor = default;
            (Point3d Near, Point3d Far)? previousEdges = null;

            for (int index = 0; index < count; index++)
            {
                int stationIndex = index * (stations.Count - 1) / (count - 1);
                SectionStation station = stations[stationIndex];
                Point3d anchor = ToWorld(station.Anchor);
                Vector3d tangent = new(station.Tangent.X, station.Tangent.Y, 0);
                Vector3d left = new(-tangent.Y, tangent.X, 0);
                Vector3d inward = side == KerbSide.Right ? -left : left;
                bool representative = index == count / 4 || index == count / 2 || index == count * 3 / 4;

                if (index > 0)
                    DrawLine(previousAnchor, anchor, DirectionColor);
                if (representative)
                    DrawMarkers(anchor, tangent, inward, markerSize, side.HasValue);

                if (profile is not null && side is KerbSide selectedSide)
                {
                    KerbSection section = SectionGeometry.Place(station, profile, selectedSide);
                    (Point3d Near, Point3d Far) edges = FootprintEdges(section, anchor, inward);
                    if (previousEdges is { } prior)
                    {
                        DrawFootprintEdge(prior.Near, edges.Near, previousAnchor, anchor);
                        DrawFootprintEdge(prior.Far, edges.Far, previousAnchor, anchor);
                    }
                    if (representative)
                    {
                        for (int point = 0; point < section.Points.Count; point++)
                        {
                            int next = (point + 1) % section.Points.Count;
                            DrawLine(ToWorld(section.Points[point]), ToWorld(section.Points[next]), ProfileColor);
                        }
                    }
                    previousEdges = edges;
                }
                previousAnchor = anchor;
            }
        }

        private void DrawMarkers(Point3d anchor, Vector3d tangent, Vector3d inward, double size, bool hasSide)
        {
            Point3d tip = anchor + tangent * (size * 0.6);
            Point3d tail = anchor - tangent * (size * 0.6);
            Point3d shoulders = tip - tangent * (size * 0.45);
            DrawLine(tail, tip, DirectionColor);
            DrawLine(tip, shoulders + inward * (size * 0.25), DirectionColor);
            DrawLine(tip, shoulders - inward * (size * 0.25), DirectionColor);
            if (hasSide)
            {
                Point3d tick = anchor + inward * size;
                Vector3d halfBar = tangent * (size * 0.15);
                DrawLine(anchor, tick, SideColor);
                DrawLine(tick - halfBar, tick + halfBar, SideColor);
            }
        }

        private static (Point3d Near, Point3d Far) FootprintEdges(
            KerbSection section, Point3d anchor, Vector3d inward)
        {
            Point3d near = ToWorld(section.Points[0]);
            Point3d far = near;
            double minimum = (near - anchor).DotProduct(inward);
            double maximum = minimum;
            foreach (Point3 point in section.Points)
            {
                Point3d world = ToWorld(point);
                double offset = (world - anchor).DotProduct(inward);
                if (offset < minimum || (offset == minimum && world.Z < near.Z))
                {
                    near = world;
                    minimum = offset;
                }
                if (offset > maximum || (offset == maximum && world.Z < far.Z))
                {
                    far = world;
                    maximum = offset;
                }
            }
            return (near, far);
        }

        private void DrawFootprintEdge(Point3d start, Point3d end, Point3d anchorStart, Point3d anchorEnd)
        {
            if (!start.IsEqualTo(anchorStart) || !end.IsEqualTo(anchorEnd))
                DrawLine(start, end, ProfileColor);
        }

        private static Point3d ToWorld(Point3 point) => new(point.X, point.Y, point.Z);

        private void DrawLine(Point3d start, Point3d end, short color)
        {
            if (start.IsEqualTo(end))
                return;

            var line = new Line(start, end);
            _lines.Add(line);
            line.ColorIndex = color;
            if (!_manager.AddTransient(line, TransientDrawingMode.Main, 128, _viewports))
                throw new InvalidOperationException("Civil 3D could not show the path preview.");
        }

        internal void Zoom(Editor editor)
        {
            if (_lines.Count == 0)
                return;

            using ViewTableRecord view = editor.GetCurrentView();
            Matrix3d displayToWorld = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target)
                * Matrix3d.Displacement(view.Target - Point3d.Origin)
                * Matrix3d.PlaneToWorld(view.ViewDirection);
            Matrix3d worldToDisplay = displayToWorld.Inverse();
            Point3d first = _lines[0].StartPoint.TransformBy(worldToDisplay);
            var extents = new Extents3d(first, first);
            foreach (Line line in _lines)
            {
                extents.AddPoint(line.StartPoint.TransformBy(worldToDisplay));
                extents.AddPoint(line.EndPoint.TransformBy(worldToDisplay));
            }

            Point3d minimum = extents.MinPoint;
            Point3d maximum = extents.MaxPoint;
            double aspectRatio = view.Width / view.Height;
            view.CenterPoint = new Point2d((minimum.X + maximum.X) / 2, (minimum.Y + maximum.Y) / 2);
            view.Height = 1.2 * Math.Max(0.1, Math.Max(maximum.Y - minimum.Y, (maximum.X - minimum.X) / aspectRatio));
            view.Width = view.Height * aspectRatio;
            editor.SetCurrentView(view);
        }

        public void Dispose() => Clear();

        internal void Clear()
        {
            Exception? failure = null;
            foreach (Line line in _lines)
            {
                try
                {
                    _manager.EraseTransient(line, _viewports);
                }
                catch (Exception exception)
                {
                    failure ??= exception;
                }
                finally
                {
                    line.Dispose();
                }
            }
            _lines.Clear();

            if (failure is not null)
                throw new InvalidOperationException("Civil 3D could not clear the path preview.", failure);
        }
    }
}
