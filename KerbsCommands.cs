using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.EditorInput;
using Autodesk.AutoCAD.Runtime;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]

namespace Kerbs;

public sealed class KerbsCommands
{
    [CommandMethod("C3DHELLO")]
    public void Hello()
    {
        Application.DocumentManager.MdiActiveDocument?
            .Editor.WriteMessage("\nHello from your Civil 3D plugin.");
    }

    [CommandMethod("KERBS", CommandFlags.Modal)]
    public void Run()
    {
        var document = Application.DocumentManager.MdiActiveDocument;
        if (document is null)
        {
            return;
        }

        var editor = document.Editor;
        var mode = PromptMode(editor);
        if (mode is null)
        {
            return;
        }

        using var profileDialog = new KerbProfileDialog();
        if (Application.ShowModalDialog(profileDialog) != System.Windows.Forms.DialogResult.OK ||
            profileDialog.Profile is not { } profile)
        {
            return;
        }

        double maximumLateralOffset = profile.Outline.Max(point => Math.Abs(point.IntoKerb));
        var batch = CivilInput.Prepare(document, mode.Value, maximumLateralOffset);
        if (batch is null)
        {
            return;
        }

        foreach (var rejection in batch.Rejected)
        {
            editor.WriteMessage($"\nExcluded {rejection.Handle}. {rejection.Reason}");
        }

        editor.WriteMessage($"\n{batch.Paths.Count} eligible, {batch.Rejected.Count} excluded.");
        if (batch.Paths.Count == 0)
        {
            return;
        }

        var approved = KerbReview.Run(document, batch.Paths, profile);
        if (approved is null || approved.Count == 0)
        {
            return;
        }

        var results = KerbOutput.Generate(document, approved, profile, mode.Value);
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
        editor.WriteMessage($"\n{generated} solids generated, {results.Count - generated} approved paths skipped.");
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
