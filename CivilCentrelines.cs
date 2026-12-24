using Forms = System.Windows.Forms;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.EditorInput;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using AcadErrorStatus = Autodesk.AutoCAD.Runtime.ErrorStatus;

namespace Kerbs;

internal static partial class CivilInput
{
    private static bool SelectCentrelines(Document document, HashSet<ObjectId> kerbs, HashSet<ObjectId> tracked, out CentrelineInput? result)
    {
        result = null;
        var editor = document.Editor;
        var mode = new PromptKeywordOptions("\nPlace kerbs away from road centrelines or review manually [Centrelines/Manual] <Manual>: ")
        {
            AllowNone = true,
            AppendKeywordsToMessage = false
        };
        mode.Keywords.Add("Centrelines");
        mode.Keywords.Add("Manual");
        mode.Keywords.Default = "Manual";
        var choice = editor.GetKeywords(mode);
        if (choice.Status == PromptStatus.None || choice is { Status: PromptStatus.OK, StringResult: "Manual" })
            return true;
        if (choice.Status != PromptStatus.OK)
            return false;

        var ids = SelectPaths(document, mode: null, preselected: []);
        if (ids.Length == 0)
            return false;

        var lines = new List<PreparedPath>();
        var accepted = new HashSet<ObjectId>();
        var dependencies = new HashSet<ObjectId>();
        while (true)
        {
            var issues = new List<string>();
            {
                using var transaction = document.Database.TransactionManager.StartOpenCloseTransaction();
                foreach (var id in ids)
                {
                    try
                    {
                        PreparationProgress.CheckCancellation();
                        if (kerbs.Contains(id))
                        {
                            issues.Add($"{id.Handle} — Already selected as a kerb. Kept as a kerb.");
                            continue;
                        }
                        var entity = transaction.GetObject(id, OpenMode.ForRead);
                        string handle = id.Handle.ToString();
                        var source = entity is Polyline
                            ? Read2D(entity, handle, centreline: true)
                            : Read3D(entity, handle, transaction, centreline: true);
                        var path = PathGeometry.Prepare(source, centreline: true);
                        var vertices = entity is Polyline3d spatial ? spatial.Cast<ObjectId>().ToArray() : [];
                        lines.Add(path);
                        accepted.Add(id);
                        dependencies.Add(id);
                        dependencies.UnionWith(vertices);
                    }
                    catch (Exception ex) when (ex is OperationCanceledException or AcadException { ErrorStatus: AcadErrorStatus.UserBreak })
                    {
                        return false;
                    }
                    catch (Exception ex) when (IsInputFailure(ex) || ex is InvalidCastException)
                    {
                        issues.Add($"{id.Handle} — {ex.Message}");
                    }
                }
            }
            if (issues.Count == 0)
                break;

            foreach (string issue in issues)
                editor.WriteMessage($"\nUnused CL {issue}");
            while (true)
            {
                var action = ReviewGuideIssues(issues, lines.Count, kerbs.Count);
                if (action == Forms.DialogResult.Ignore)
                    return true;
                if (action == Forms.DialogResult.OK && lines.Count > 0)
                {
                    ids = [];
                    break;
                }
                if (action is not (Forms.DialogResult.Retry or Forms.DialogResult.Yes))
                    return false;
                var replacement = SelectPaths(document, mode: null, preselected: []);
                if (replacement.Length == 0)
                    continue;
                if (action == Forms.DialogResult.Yes)
                {
                    accepted.Clear();
                    dependencies.Clear();
                    lines.Clear();
                }
                ids = replacement.Where(id => !accepted.Contains(id)).ToArray();
                if (ids.Length > 0)
                    break;
                editor.WriteMessage("\nThose guides are already retained.");
            }
            if (ids.Length == 0)
                break;
        }

        var minimum = editor.GetDouble(new PromptDoubleOptions("\nMinimum centreline to kerb offset on either side (m): ")
        {
            AllowNegative = false, AllowZero = false, AllowNone = false
        });
        if (minimum.Status != PromptStatus.OK || !double.IsFinite(3 * minimum.Value))
            return false;
        double limit = 3 * minimum.Value;
        while (true)
        {
            var maximum = editor.GetDouble(new PromptDoubleOptions($"\nMaximum search offset including widening (m) <{limit:G6}>: ")
            {
                AllowNegative = false, AllowZero = false, AllowNone = true, UseDefaultValue = true, DefaultValue = limit
            });
            if (maximum.Status == PromptStatus.None)
                break;
            if (maximum.Status != PromptStatus.OK)
                return false;
            if (double.IsFinite(maximum.Value) && maximum.Value >= minimum.Value)
            {
                limit = maximum.Value;
                break;
            }
            editor.WriteMessage("\nThe search limit must be at least the minimum offset.");
        }

        tracked.UnionWith(dependencies);
        result = new(lines.ToArray(), minimum.Value, limit);
        return lines.Count > 0;
    }

    private static Forms.DialogResult ReviewGuideIssues(List<string> issues, int usable, int kerbs)
    {
        using var dialog = new Forms.Form
        {
            Text = $"{KerbBuild.Label} – {usable} usable centrelines, {issues.Count} issues",
            StartPosition = Forms.FormStartPosition.CenterParent, Padding = new Forms.Padding(10),
            ClientSize = new System.Drawing.Size(780, 365), MinimumSize = new System.Drawing.Size(570, 300)
        };
        var message = new Forms.Label { Dock = Forms.DockStyle.Top, AutoSize = true,
            Padding = new Forms.Padding(0, 0, 0, 8),
            Text = $"All {kerbs} kerbs are retained. You can pick replacements and keep the {usable} valid guides.\n" +
                "A missing guide can hide a junction conflict. Check the sides near skipped guides." };
        var details = new Forms.TextBox { Dock = Forms.DockStyle.Fill, Multiline = true, ReadOnly = true,
            ScrollBars = Forms.ScrollBars.Vertical, Lines = issues.ToArray() };
        var buttons = new Forms.FlowLayoutPanel { Dock = Forms.DockStyle.Bottom, AutoSize = true };
        Forms.Button Add(string text, Forms.DialogResult result)
        {
            var button = new Forms.Button { Text = text, AutoSize = true, DialogResult = result };
            buttons.Controls.Add(button);
            return button;
        }
        if (usable > 0)
            Add($"Continue with {usable} valid CL", Forms.DialogResult.OK);
        Add("Replace problem CL", Forms.DialogResult.Retry);
        if (usable > 0)
            Add("Reselect all CL", Forms.DialogResult.Yes);
        Add("Manual", Forms.DialogResult.Ignore);
        dialog.CancelButton = Add("Cancel", Forms.DialogResult.Cancel);
        dialog.Controls.AddRange([details, message, buttons]);
        return Application.ShowModalDialog(dialog);
    }
}
