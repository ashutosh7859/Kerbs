using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Geometry;
using Autodesk.AutoCAD.GraphicsInterface;

namespace Kerbs;

internal static partial class KerbReview
{
    private static ReviewDialog? active;

    internal static bool FocusExisting()
    {
        if (active is null)
            return false;
        active.WindowState = System.Windows.Forms.FormWindowState.Normal;
        active.Activate();
        return true;
    }

    internal static bool Open(Document document, PreparedBatch batch, KerbProfile profile,
        KerbRunLog log, HashSet<ObjectId> tracked, Action<IReadOnlyList<ApprovedPath>> generate, Action endRun)
    {
        Editor editor = document.Editor;

        ReviewRow[] rows = BuildRows(batch, profile);
        var history = new Stack<(int Index, (int Index, RowState State)[] Changes)>();
        var plan = new KerbSidePlan(rows.Select(r => r.Path));
        KerbSidePlan.Trace[] guides = [];
        if (batch.Centrelines is { } input)
        {
            guides = new KerbSidePlan(input.Lines).Traces;
            try
            {
                using var progress = new PreparationProgress("Matching road centrelines", rows.Length);
                var matcher = new CentrelineMatcher(plan, guides, input.MinimumOffset, input.MaximumOffset,
                    PreparationProgress.CheckCancellation);
                var changes = new List<(int, RowState)>();
                for (int i = 0; i < rows.Length; i++)
                {
                    progress.Advance();
                    if (!rows[i].Eligible) continue;
                    var match = matcher.Match(i);
                    rows[i].Match = match;
                    if (match.Side.HasValue)
                    {
                        changes.Add((i, new RowState(rows[i])));
                        rows[i].RestoreSuggestion();
                    }
                    log.Write("centreline_match", new { rows[i].Path.Handle, result = match.Result.ToString(),
                        side = match.Side?.ToString() });
                }
                if (changes.Count > 0)
                    history.Push((0, changes.ToArray()));
                editor.WriteMessage($"\nCentreline sides suggested for {changes.Count} kerbs. " +
                    $"{batch.Paths.Count - changes.Count} left unset. Check the triangles before approval.");
                log.Write("centrelines", new { count = guides.Length, input.MinimumOffset, input.MaximumOffset,
                    assigned = changes.Count });
            }
            catch (OperationCanceledException)
            {
                editor.WriteMessage("\nCentreline matching cancelled.");
                return false;
            }
        }
        var preview = new PathPreview();
        KerbDirectionArrows? markers = null;
        PreparedPath? displayedPath = null;
        KerbSide? displayedSide = null;
        int index = Math.Max(0, Array.FindIndex(rows, r => r.Eligible));
        var dialog = new ReviewDialog(rows, profile.Name, plan, guides, batch.Centrelines?.MaximumOffset ?? 0);
        void RefreshPreview()
        {
            ReviewRow row = rows[index];
            if (displayedPath != row.Path || displayedSide != row.Side)
            {
                preview.Clear();
                if (row.Eligible) preview.Draw(row.Path, row.Side, profile);
                if (dialog.AutoZoom && displayedPath?.Handle != row.Path.Handle)
                    preview.Zoom(editor);
                editor.UpdateScreen();
                displayedPath = row.Path;
                displayedSide = row.Side;
                if (row.Issue is { } clearanceIssue)
                {
                    editor.WriteMessage($"\nSource {row.Path.Handle}. {clearanceIssue}");
                    log.Write("side_invalid", new { row.Path.Handle, side = row.Side.ToString(), row.Path.IsReversed,
                        reason = KerbRunLog.ReasonCode(clearanceIssue) });
                }
            }

            dialog.UpdateState(index, markers?.LayerName, history.Count > 0);
        }

        void RefreshMarkers(ReviewRow row)
        {
            if (markers is null)
                return;
            try { markers.Refresh(row.Path); }
            catch (Exception exception)
            {
                dialog.ShowError($"Could not refresh saved markers for source {row.Path.Handle} " +
                    $"on layer {markers.LayerName}. {exception.Message}");
            }
        }

        void Edit(Action change)
        {
            int prior = index;
            var before = rows.Select(r => new RowState(r)).ToArray();
            change();
            var changes = before.Select((state, i) => (Index: i, State: state))
                .Where(entry => entry.State != new RowState(rows[entry.Index])).ToArray();
            if (changes.Length > 0)
                history.Push((prior, changes));
            RefreshPreview();
        }

        void ApplyPlan(PlanEdit edit)
        {
            if (edit.Single is int selected)
            {
                index = selected;
                if (edit.Choices.TryGetValue(selected, out var choice) && choice is { } side)
                {
                    rows[index].Place(side);
                    log.Write("plan_side_selected", new { rows[index].Path.Handle, side = rows[index].Side.ToString() });
                }
                return;
            }
            int assigned = ApplyBrush(rows, edit.Choices);
            log.Write("road_brush", new { assigned });
        }

        void Apply(ReviewAction action)
        {
            ReviewRow row = rows[index];
            if (!row.Eligible && action is ReviewAction.Left or ReviewAction.Right or ReviewAction.Direction
                or ReviewAction.Approve or ReviewAction.Skip or ReviewAction.Flip or ReviewAction.ClearSide
                or ReviewAction.RestoreSuggestion)
                return;
            switch (action)
            {
                case ReviewAction.Left:
                case ReviewAction.Right:
                    row.SelectSide(action == ReviewAction.Left ? KerbSide.Left : KerbSide.Right);
                    log.Write("side_selected", new { row.Path.Handle, side = action.ToString(), row.Path.IsReversed });
                    break;
                case ReviewAction.Direction:
                    row.Reverse();
                    log.Write("direction_changed", new { row.Path.Handle, row.Path.IsReversed });
                    RefreshMarkers(row);
                    break;
                case ReviewAction.Flip:
                    row.Flip();
                    log.Write("side_flipped", new { row.Path.Handle, side = row.Side.ToString() });
                    break;
                case ReviewAction.ClearSide:
                    row.Place(null);
                    log.Write("side_cleared", new { row.Path.Handle });
                    break;
                case ReviewAction.RestoreSuggestion:
                    row.RestoreSuggestion();
                    log.Write("centreline_restored", new { row.Path.Handle, side = row.Side.ToString() });
                    break;
                case ReviewAction.Undo:
                    if (!history.TryPop(out var previous))
                        break;
                    index = previous.Index;
                    foreach (var (i, state) in previous.Changes)
                    {
                        bool reversed = rows[i].Path.IsReversed != state.Reversed;
                        state.Restore(rows[i]);
                        if (reversed)
                            RefreshMarkers(rows[i]);
                    }
                    log.Write("review_undo", new { rows[index].Path.Handle });
                    break;
                case ReviewAction.ApproveReady:
                    int approved = ApproveReady(rows);
                    log.Write("approved_ready", new { approved });
                    if (!rows[index].Eligible || rows[index].Status != ReviewStatus.Pending)
                        index = NextPending(rows, index);
                    break;
                case ReviewAction.NextCheck:
                    for (int offset = 1; offset <= rows.Length; offset++)
                    {
                        int candidate = (index + offset) % rows.Length;
                        if (rows[candidate].NeedsCheck)
                        {
                            index = candidate;
                            dialog.FramePath(index);
                            break;
                        }
                    }
                    break;
                case ReviewAction.Markers:
                    if (markers is not null)
                    {
                        editor.WriteMessage($"\nThis review already has direction marker layer {markers.LayerName}.");
                        break;
                    }

                    try
                    {
                        markers = KerbDirectionArrows.Create(document, rows.Where(r => r.Eligible).Select(candidate => candidate.Path).ToArray());
                    }
                    catch (Exception exception)
                    {
                        dialog.ShowError($"\nCould not save direction markers. {exception.Message}");
                        break;
                    }
                    editor.WriteMessage($"\nDirection markers are on layer {markers.LayerName}.");
                    break;
                case ReviewAction.BulkLeft:
                case ReviewAction.BulkRight:
                    ReviewRow[] unsetRows = rows
                        .Where(candidate => candidate.Unset)
                        .ToArray();
                    if (unsetRows.Length == 0)
                    {
                        editor.WriteMessage("\nAll pending paths already have a side.");
                        break;
                    }

                    var bulkSide = action == ReviewAction.BulkLeft ? KerbSide.Left : KerbSide.Right;
                    foreach (ReviewRow unsetRow in unsetRows)
                        unsetRow.SelectSide(bulkSide, SideSource.Bulk);
                    log.Write("bulk_side_selected", new { side = bulkSide.ToString(), assigned = unsetRows.Length });
                    break;
                case ReviewAction.Approve:
                    if (row.Side is null)
                    {
                        editor.WriteMessage("\nPlace the block before approving this path.");
                        break;
                    }

                    if (row.Issue is { } clearanceIssue)
                    {
                        editor.WriteMessage($"\nChoose another side or skip this path. {clearanceIssue}");
                        break;
                    }

                    row.Status = ReviewStatus.Approved;
                    log.Write("path_approved", new { row.Path.Handle, side = row.Side.ToString(), row.Path.IsReversed });
                    index = NextPending(rows, index);
                    break;
                case ReviewAction.Skip:
                    row.Status = ReviewStatus.Skipped;
                    log.Write("path_skipped", new { row.Path.Handle });
                    index = NextPending(rows, index);
                    break;
                case ReviewAction.Previous:
                    index = Math.Max(index - 1, 0);
                    break;
                case ReviewAction.Next:
                    index = Math.Min(index + 1, rows.Length - 1);
                    break;
                case ReviewAction.Zoom:
                    preview.Zoom(editor);
                    editor.UpdateScreen();
                    break;
            }
        }

        var documents = Application.DocumentManager;
        var database = document.Database;
        var reviewSpace = database.CurrentSpaceId;
        bool ownsLog = false;
        bool closed = false, busy = false, stale = false, generating = false;

        // Resolve the actual entity, even when several kerbs overlap in plan.
        // This is a focus operation only. No side, approval or undo entry changes.
        void InspectInDrawing()
        {
            int selected;
            try
            {
                Application.MainWindow.Focus();
                while (true)
                {
                    var picked = editor.GetEntity("\nPick a kerb in this review to inspect its side, or Esc to return: ");
                    if (picked.Status != PromptStatus.OK || closed || stale ||
                        documents.MdiActiveDocument != document || database.CurrentSpaceId != reviewSpace)
                        return;
                    string handle = picked.ObjectId.Handle.ToString();
                    selected = Array.FindIndex(rows, r => r.Path.Handle == handle);
                    if (selected >= 0)
                        break;
                    editor.WriteMessage("\nThat object is not a selected kerb in this review.");
                }
            }
            catch (Autodesk.AutoCAD.Runtime.Exception ex)
            {
                if (!closed && ex.ErrorStatus != Autodesk.AutoCAD.Runtime.ErrorStatus.UserBreak)
                    editor.WriteMessage($"\nCould not pick a kerb. {ex.Message}");
                return;
            }
            index = selected;
            dialog.FramePath(index);
            RefreshPreview();
        }

        void MarkStale(ObjectId id)
        {
            if (closed || generating || stale || !tracked.Contains(id))
                return;
            stale = true;
            // Never erase transients or open a transaction inside a database notification.
            Application.Idle += ShowStale;
        }

        void Modified(object sender, ObjectEventArgs e) => MarkStale(e.DBObject.ObjectId);
        void Erased(object sender, ObjectErasedEventArgs e) => MarkStale(e.DBObject.ObjectId);

        void ClearPreview()
        {
            try { preview.Clear(); }
            catch (Exception) { log.Write("preview_cleanup_failed", new { }); }
        }

        void ShowStale(object? sender, EventArgs e)
        {
            if (busy || (!closed && !editor.IsQuiescent))
                return;
            Application.Idle -= ShowStale;
            if (closed)
                return;
            ClearPreview();
            dialog.InvalidateInputs();
        }

        void Cleanup()
        {
            if (closed)
                return;
            closed = true;
            active = null;
            Application.Idle -= ShowStale;
            documents.DocumentToBeDeactivated -= OnLeave;
            documents.DocumentToBeDestroyed -= OnLeave;
            database.ObjectModified -= Modified;
            database.ObjectErased -= Erased;
            ClearPreview();
            if (!generating && ownsLog)
                log.Write("cancelled", new { phase = "review" });
            if (ownsLog)
                endRun();
        }

        void OnLeave(object sender, DocumentCollectionEventArgs e)
        {
            if (e.Document != document || closed)
                return;
            Cleanup();
            dialog.Close();
        }

        void Finish()
        {
            var approved = ApprovedForGeneration(rows);
            if (approved.Length == 0)
                return;
            int skipped = rows.Count(r => r.Status == ReviewStatus.Skipped);
            log.Write("review_finished", new { approved = approved.Length, skipped, pending = batch.Paths.Count - approved.Length - skipped });
            generating = true;
            preview.Clear();
            dialog.Hide();
            generate(approved);
        }

        // Return to Civil 3D's command context for drawing work. Never let exceptions
        // escape the host callback, or hold a document lock while the user navigates.
        async Task Dispatch(Action action)
        {
            if (busy || closed || stale)
                return;
            busy = true;
            try
            {
                if (documents.MdiActiveDocument != document || !editor.IsQuiescent)
                {
                    dialog.UpdateState(index, markers?.LayerName, history.Count > 0);
                    dialog.ShowError("Finish the current drawing command before using the review controls.");
                    return;
                }
                if (database.CurrentSpaceId != reviewSpace)
                {
                    dialog.UpdateState(index, markers?.LayerName, history.Count > 0);
                    dialog.ShowError("Return to the original drawing space before continuing review.");
                    return;
                }
                dialog.Enabled = false;
                Exception? failure = null;
                await documents.ExecuteInCommandContextAsync(_ =>
                {
                    try
                    {
                        if (!closed && !stale && documents.MdiActiveDocument == document && database.CurrentSpaceId == reviewSpace)
                            action();
                    }
                    catch (Exception ex) { failure = ex; }
                    return Task.CompletedTask;
                }, null);
                if (failure is not null)
                    throw new InvalidOperationException(failure.Message, failure);
            }
            catch (Exception ex)
            {
                if (!closed)
                {
                    log.Write("run_failed", new { });
                    Application.ShowAlertDialog($"Kerb review stopped. {ex.Message}");
                    dialog.Close();
                }
            }
            finally
            {
                busy = false;
                if (!closed)
                {
                    if (generating)
                        dialog.Close();
                    else
                        dialog.Enabled = true;
                }
            }
        }

        dialog.PlanEdited = edit => _ = Dispatch(() => Edit(() => ApplyPlan(edit)));
        dialog.ActionRequested = action => _ = Dispatch(() =>
        {
            if (action == ReviewAction.Generate)
                Finish();
            else if (action == ReviewAction.PickCad)
                InspectInDrawing();
            else if (action is ReviewAction.Undo or ReviewAction.Markers or ReviewAction.Previous or
                ReviewAction.Next or ReviewAction.NextCheck or ReviewAction.Zoom)
            {
                Apply(action);
                RefreshPreview();
            }
            else
                Edit(() => Apply(action));
        });
        dialog.PathSelected = selected => _ = Dispatch(() =>
        {
            index = selected;
            RefreshPreview();
        });
        dialog.FormClosed += (_, _) => Cleanup();
        try
        {
            active = dialog;
            documents.DocumentToBeDeactivated += OnLeave;
            documents.DocumentToBeDestroyed += OnLeave;
            database.ObjectModified += Modified;
            database.ObjectErased += Erased;
            RefreshPreview();
            Application.ShowModelessDialog(dialog);
            ownsLog = true;
            if (closed)
                endRun();
            return true;
        }
        catch
        {
            Cleanup();
            dialog.Dispose();
            throw;
        }
    }

    private static int NextPending(ReviewRow[] rows, int currentIndex)
    {
        for (int offset = 1; offset < rows.Length; offset++)
        {
            int index = (currentIndex + offset) % rows.Length;
            if (rows[index].Eligible && rows[index].Status == ReviewStatus.Pending)
                return index;
        }
        return currentIndex;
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
