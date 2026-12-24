using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;
using AcadException = Autodesk.AutoCAD.Runtime.Exception;
using CivilSurface = Autodesk.Civil.DatabaseServices.Surface;

namespace Kerbs;

public sealed class KerbsCheckCommands
{
    [CommandMethod("KERBSCHECK", CommandFlags.Modal | CommandFlags.UsePickSet | CommandFlags.Redraw)]
    public void Check()
    {
        var document = Application.DocumentManager.MdiActiveDocument;
        if (document is null)
            return;

        var editor = document.Editor;
        editor.WriteMessage($"\nKERBSCHECK – {KerbBuild.LoadedFrom}");
        var failures = new List<ObjectId>();
        var candidates = new List<ObjectId>();
        var report = new List<string>();
        try
        {
            var selected = CivilInput.SelectPaths(document, InputMode.Surface2D, CivilInput.TakePreselection(editor),
                checkOnly: true);
            if (selected.Length == 0)
                return;
            var surfaceId = CivilInput.SelectSurface(document, out SurfaceSampling sampling, checkOnly: true);
            if (surfaceId.IsNull)
                return;

            using var transaction = document.Database.TransactionManager.StartTransaction();
            var surface = (CivilSurface)transaction.GetObject(surfaceId, OpenMode.ForRead);
            report.Add(CivilInput.DescribeSurface(surface, sampling));
            var coverage = CivilInput.ReadCoverage(surface, document.Database);
            using var progress = new PreparationProgress("Checking kerb coverage", selected.Length);
            var checks = new List<SurfaceCheck>(selected.Length);
            var passed = new List<string>();
            foreach (var id in selected)
            {
                progress.Advance();
                string handle = id.Handle.ToString();
                SurfaceCheck check;
                try
                {
                    var source = CivilInput.Read2D(transaction.GetObject(id, OpenMode.ForRead), handle);
                    check = coverage.CheckPath(source, sampling);
                }
                catch (System.Exception ex) when (CivilInput.IsInputFailure(ex))
                {
                    check = new(ex.Message);
                }
                checks.Add(check);
                if (check.Failure == null)
                {
                    passed.Add($"{handle}: " + (check.Applied is { } recovery
                        ? $"Passed with individual review required. {CivilInput.DescribeRecovery(recovery)}" : "Passed."));
                    continue;
                }
                failures.Add(id);
                report.Add($"{handle}: {check.Failure}");
                if (check.Preview is { } preview)
                {
                    candidates.Add(id);
                    report.Add($"    Preview passes. {CivilInput.DescribeRecovery(preview)}");
                }
                else if (check.PreviewFailure != null)
                    report.Add($"    Preview fails. {check.PreviewFailure}");
            }
            report.InsertRange(1, SurfaceCheck.Summary(checks, sampling));
            report.AddRange(passed);
        }
        catch (System.Exception ex) when (ex is OperationCanceledException or AcadException { ErrorStatus: ErrorStatus.UserBreak })
        {
            editor.WriteMessage("\nKerb check cancelled.");
            return;
        }
        catch (System.Exception ex) when (CivilInput.IsInputFailure(ex))
        {
            editor.WriteMessage($"\nCould not check kerbs. {ex.Message}");
            return;
        }

        foreach (string line in report)
            editor.WriteMessage($"\n{line}");
        switch (KerbReview.ShowReport("KERBSCHECK – surface coverage", report, failures.Count, candidates.Count))
        {
            case KerbReview.ReportAction.SelectFailed:
                editor.SetImpliedSelection(failures.ToArray());
                break;
            case KerbReview.ReportAction.SelectCandidates:
                editor.SetImpliedSelection(candidates.ToArray());
                break;
            case KerbReview.ReportAction.SelectUnresolved:
                editor.SetImpliedSelection(failures.Except(candidates).ToArray());
                break;
        }
    }
}
