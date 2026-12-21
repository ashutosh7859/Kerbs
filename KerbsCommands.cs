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

        var profiles = KerbProfiles.Available;
        var profile = PromptProfile(editor, profiles);
        if (profiles.Count > 0 && profile is null)
        {
            return;
        }

        double maximumLateralOffset = 0;
        if (profile is not null)
        {
            try
            {
                SectionGeometry.ValidateProfile(profile);
                maximumLateralOffset = profile.Outline.Max(point => Math.Abs(point.IntoKerb));
            }
            catch (System.Exception exception) when (exception is ArgumentException or InvalidOperationException)
            {
                editor.WriteMessage($"\nThe selected profile is invalid. {exception.Message}");
                return;
            }
        }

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

        if (profile is null)
        {
            editor.WriteMessage("\nThe profile catalogue is empty. Use this run to review path direction and side.");
        }

        var approved = KerbReview.Run(document, batch.Paths, profile);
        if (approved is null || approved.Count == 0 || profile is null)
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

    private static KerbProfile? PromptProfile(Editor editor, IReadOnlyList<KerbProfile> profiles)
    {
        if (profiles.Count == 0)
        {
            return null;
        }

        var options = new PromptKeywordOptions("\nChoose a kerb profile")
        {
            AppendKeywordsToMessage = true
        };
        for (int index = 0; index < profiles.Count; index++)
        {
            string keyword = $"P{index + 1}";
            options.Keywords.Add(keyword);
            editor.WriteMessage($"\n{keyword}  {profiles[index].Name}");
        }

        var result = editor.GetKeywords(options);
        return result.Status == PromptStatus.OK &&
               result.StringResult.Length > 1 &&
               int.TryParse(result.StringResult.AsSpan(1), out int choice) &&
               choice >= 1 && choice <= profiles.Count
            ? profiles[choice - 1]
            : null;
    }
}
