using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

namespace Kerbs;

public sealed class KerbsCommands
{
    [CommandMethod("C3DHELLO")]
    public void Hello()
    {
        Application.DocumentManager.MdiActiveDocument?
            .Editor.WriteMessage("\nHello from your Civil 3D plugin.");
    }

    [CommandMethod("KERBS", CommandFlags.Modal | CommandFlags.UsePickSet)]
    public void Run()
    {
        var document = Application.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }

        var editor = document.Editor;
        editor.WriteMessage($"\n{KerbBuild.LoadedFrom}");
        if (KerbReview.FocusExisting())
            return;

        var log = new KerbRunLog();
        bool reviewing = false;
        if (log.FilePath is string path)
            editor.WriteMessage($"\nKerb usage log {path}");
        else if (log.Unavailable)
            editor.WriteMessage("\nThe local Kerb usage log could not be created.");
        log.Write("run_started", new { command = "KERBS", build = KerbBuild.Version });
        try
        {
            reviewing = Start(document, log);
        }
        catch
        {
            log.Write("run_failed", new { });
            throw;
        }
        finally
        {
            if (!reviewing)
                EndRun(log);
        }
    }

    private static void EndRun(KerbRunLog log)
    {
        log.Write("run_ended", new { });
        log.Dispose();
    }

    private static bool Start(Document document, KerbRunLog log)
    {
        var editor = document.Editor;
        var preselected = CivilInput.TakePreselection(editor);
        var mode = PromptMode(editor);
        if (mode is null)
        {
            log.Write("cancelled", new { phase = "mode" });
            return false;
        }

        log.Write("input_mode", new { mode = mode.Value.ToString() });
        using var profileDialog = new KerbProfileDialog();
        if (Application.ShowModalDialog(profileDialog) != System.Windows.Forms.DialogResult.OK ||
            profileDialog.Profile is not { } profile)
        {
            log.Write("cancelled", new { phase = "profile" });
            return false;
        }

        log.Write("profile_selected", new { type = profile.Name, dimensionsMm = profile.DimensionsMillimetres });
        var shapeLog = profileDialog.IncludeLocalGeometry && log.Available
            ? new KerbShapeLog(mode.Value)
            : null;
        if (shapeLog is not null)
            log.Write("local_geometry_enabled", new { units = "metres", frame = "rotated_local" });

        double maximumLateralOffset = profile.Outline.Max(point => Math.Abs(point.IntoKerb));
        var tracked = new HashSet<Autodesk.AutoCAD.DatabaseServices.ObjectId>();
        var batch = CivilInput.Prepare(document, mode.Value, maximumLateralOffset, log, shapeLog, tracked, preselected);
        if (batch is null)
        {
            log.Write("cancelled", new { phase = "preparation" });
            return false;
        }

        foreach (var rejection in batch.Rejected)
        {
            editor.WriteMessage($"\nExcluded {rejection.Handle}. {rejection.Reason}");
            log.Write("path_excluded", new { rejection.Handle, reason = KerbRunLog.ReasonCode(rejection.Reason) });
        }
        log.Write("preparation_finished", new { eligible = batch.Paths.Count, excluded = batch.Rejected.Count });

        editor.WriteMessage($"\n{batch.Paths.Count} eligible, {batch.Rejected.Count} excluded.");
        if (batch.Rejected.Count > 0)
            KerbReview.ShowReport($"{KerbBuild.Label} – {batch.Rejected.Count} excluded, {batch.Paths.Count} eligible",
                batch.Rejected.Select(r => $"{r.Handle}: {r.Reason}").Prepend(batch.SurfaceDescription ?? KerbBuild.Label));

        return KerbReview.Open(document, batch, profile, log, tracked,
            approved => Generate(document, approved, profile, mode.Value, log), () => EndRun(log));
    }

    private static void Generate(Document document, IReadOnlyList<ApprovedPath> approved, KerbProfile profile,
        InputMode mode, KerbRunLog log)
    {
        var editor = document.Editor;
        var results = KerbOutput.Generate(document, approved, profile, mode, log);
        foreach (var result in results)
        {
            if (result.Failure is not null)
            {
                editor.WriteMessage($"\nSkipped {result.SourceHandle}. {result.Failure}");
            }
            else
            {
                editor.WriteMessage($"\nSource {result.SourceHandle} produced solid {result.OutputHandle}.");
            }
        }

        int generated = results.Count(result => result.OutputHandle is not null);
        log.Write("generation_finished", new { generated, skipped = results.Count - generated });
        editor.WriteMessage($"\n{generated} solids generated, {results.Count - generated} approved paths skipped.");
        KerbReview.ShowReport($"Kerbs – {generated} generated, {results.Count - generated} skipped",
            results.Select(r => $"{r.SourceHandle}: " + (r.Failure ?? $"Solid {r.OutputHandle}")));
    }

    private static InputMode? PromptMode(Editor editor)
    {
        var options = new PromptKeywordOptions("\nChoose input mode [Surface/Spatial] <Surface>: ")
        {
            AllowNone = true,
            AppendKeywordsToMessage = false
        };
        options.Keywords.Add("Surface");
        options.Keywords.Add("Spatial");
        options.Keywords.Default = "Surface";
        editor.WriteMessage("\nSurface uses 2D polylines and a reference surface. Spatial uses 3D polylines.");
        var result = editor.GetKeywords(options);
        return result.Status switch
        {
            PromptStatus.None => InputMode.Surface2D,
            PromptStatus.OK => result.StringResult == "Spatial" ? InputMode.Polyline3D : InputMode.Surface2D,
            _ => null
        };
    }
}
