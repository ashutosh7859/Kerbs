using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using AcadErrorStatus = Autodesk.AutoCAD.Runtime.ErrorStatus;
using Forms = System.Windows.Forms;

namespace Kerbs;

internal static partial class CivilInput
{
    private sealed record LayerObject(ObjectId Id, string Layer);

    // A guide accepts either supported polyline type, independent of the kerb input mode.
    internal static ObjectId[] SelectPaths(Document document, InputMode? mode, ObjectId[] preselected,
        bool checkOnly = false)
    {
        var editor = document.Editor;
        string role = mode switch
        {
            InputMode.Surface2D => "2D kerbs",
            InputMode.Polyline3D => "3D kerbs",
            _ => "road centrelines"
        };
        if (checkOnly)
            preselected = preselected.Where(id => id.ObjectClass.DxfName == "LWPOLYLINE").ToArray();
        bool hasSelection = preselected.Length > 0;
        string prompt = hasSelection
            ? $"\nSelect {role} ({preselected.Length} preselected) [Use/Pick/Layers] <Use>: "
            : $"\nSelect {role} [Pick/Layers] <Pick>: ";
        var options = new PromptKeywordOptions(prompt) { AllowNone = true, AppendKeywordsToMessage = false };
        if (hasSelection)
            options.Keywords.Add("Use");
        options.Keywords.Add("Pick");
        options.Keywords.Add("Layers");
        options.Keywords.Default = hasSelection ? "Use" : "Pick";
        var result = editor.GetKeywords(options);
        if (result.Status is not (PromptStatus.OK or PromptStatus.None))
            return [];
        if (hasSelection && (result.Status == PromptStatus.None || result.StringResult == "Use"))
            return preselected.Distinct().ToArray();

        if (result.StringResult != "Layers")
        {
            var pick = editor.GetSelection(new PromptSelectionOptions
            {
                MessageForAdding = $"\nSelect {role} polylines: ",
                RejectObjectsFromNonCurrentSpace = true
            }, PolylineFilter(mode));
            return pick.Status == PromptStatus.OK ? pick.Value.GetObjectIds().Distinct().ToArray() : [];
        }

        try
        {
            return SelectByLayer(document, mode, role);
        }
        catch (Exception ex) when (ex is OperationCanceledException or AcadException { ErrorStatus: AcadErrorStatus.UserBreak })
        {
            editor.WriteMessage("\nLayer selection cancelled.");
            return [];
        }
        catch (Exception ex) when (IsInputFailure(ex))
        {
            editor.WriteMessage($"\nCould not select {role} by layer. {ex.Message}");
            return [];
        }
    }

    private static SelectionFilter PolylineFilter(InputMode? mode)
    {
        string types = mode switch
        {
            InputMode.Surface2D => "LWPOLYLINE",
            InputMode.Polyline3D => "POLYLINE",
            _ => "LWPOLYLINE,POLYLINE"
        };
        return new SelectionFilter([new TypedValue((int)DxfCode.Start, types)]);
    }

    private static ObjectId[] SelectByLayer(Document document, InputMode? mode, string role)
    {
        var editor = document.Editor;
        var objects = ReadLayerObjects(document.Database, mode);
        if (objects.Count == 0)
        {
            editor.WriteMessage($"\nNo visible polylines for {role} in the current space.");
            return [];
        }

        var choices = new LayerChoices(objects.Select(o => o.Layer));
        using var layers = new KerbLayerDialog(role, choices);
        if (Application.ShowModalDialog(layers) != Forms.DialogResult.OK)
            return [];
        var candidates = objects.Where(o => choices.Selected.Contains(o.Layer)).ToArray();
        if (candidates.Length == 0)
            return [];

        var items = new LayerPath[candidates.Length];
        using (var transaction = document.Database.TransactionManager.StartOpenCloseTransaction())
        using (var progress = new PreparationProgress($"Preparing {role} preview", candidates.Length))
        {
            for (int i = 0; i < candidates.Length; i++)
            {
                progress.Advance();
                var item = candidates[i];
                string handle = item.Id.Handle.ToString();
                try
                {
                    var entity = transaction.GetObject(item.Id, OpenMode.ForRead);
                    var source = entity is Polyline
                        ? Read2D(entity, handle, centreline: mode == null)
                        : Read3D(entity, handle, transaction, centreline: mode == null);
                    items[i] = new(handle, item.Layer, PathGeometry.Prepare(source, centreline: mode == null));
                }
                catch (Exception ex) when (IsInputFailure(ex))
                {
                    // Keep failures visible and selectable. Normal input validation
                    // must still report a retained path or reject a bad guide.
                    items[i] = new(handle, item.Layer, null);
                }
            }
        }

        var selection = new LayerSelection(items);
        using var review = new KerbLayerReviewDialog(role, selection);
        while (true)
        {
            review.DialogResult = Forms.DialogResult.None;
            var action = Application.ShowModalDialog(review);
            if (action == Forms.DialogResult.OK)
            {
                var ids = selection.KeptIndices().Select(i => candidates[i].Id).ToArray();
                editor.WriteMessage($"\n{role} — kept {ids.Length} of {items.Length} from {choices.Selected.Count} layers.");
                return ids;
            }
            if (action != Forms.DialogResult.Retry)
                return [];

            // Window and crossing selections can include objects from other layers.
            // Only IDs in this exact set can ever be removed or returned.
            PromptSelectionResult remove;
            try
            {
                remove = editor.GetSelection(new PromptSelectionOptions
                {
                    MessageForAdding = $"\nSelect {role} to exclude, then Enter. Esc returns to the list: ",
                    RejectObjectsFromNonCurrentSpace = true
                }, PolylineFilter(mode));
            }
            catch (AcadException ex) when (ex.ErrorStatus == AcadErrorStatus.UserBreak)
            {
                continue;
            }
            if (remove.Status == PromptStatus.OK)
            {
                var picked = remove.Value.GetObjectIds().ToHashSet();
                int removed = selection.Exclude(selection.KeptIndices().Where(i => picked.Contains(candidates[i].Id)));
                editor.WriteMessage($"\nExcluded {removed} matching polylines from this selection.");
                review.RefreshSelection();
            }
        }
    }

    private static List<LayerObject> ReadLayerObjects(Database database, InputMode? mode)
    {
        var objects = new List<LayerObject>();
        using var transaction = database.TransactionManager.StartOpenCloseTransaction();
        var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForRead);
        var visibleLayers = new Dictionary<ObjectId, string?>();
        int scanned = 0;
        foreach (ObjectId id in space)
        {
            if ((scanned++ & 255) == 0)
                PreparationProgress.CheckCancellation();
            if (id.IsErased || id.ObjectClass.DxfName is not ("LWPOLYLINE" or "POLYLINE"))
                continue;
            if (transaction.GetObject(id, OpenMode.ForRead) is not Entity { Visible: true } entity)
                continue;
            bool eligible = entity switch
            {
                // Keep malformed guide candidates available for the issue dialog.
                Polyline or Polyline3d when mode == null => true,
                Polyline line => mode != InputMode.Polyline3D && !line.Closed &&
                    line.NumberOfVertices >= 2 && IsHorizontal(line),
                Polyline3d spatial => mode != InputMode.Surface2D && spatial.PolyType == Poly3dType.SimplePoly &&
                    !spatial.Closed,
                _ => false
            };
            if (!eligible)
                continue;
            if (!visibleLayers.TryGetValue(entity.LayerId, out string? layerName))
            {
                var layer = (LayerTableRecord)transaction.GetObject(entity.LayerId, OpenMode.ForRead);
                layerName = layer.IsFrozen || layer.IsOff ? null : layer.Name;
                visibleLayers.Add(entity.LayerId, layerName);
            }
            if (layerName != null)
                objects.Add(new(id, layerName));
        }
        return objects;
    }
}
