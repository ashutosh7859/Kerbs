using Kerbs;

internal static class LayerChecks
{
    internal static void Run()
    {
        var choices = new LayerChoices(["Road-Kerb", "ROAD-KERB", "Road-Kerb-return", "Road-CL", "Survey-CL"]);
        Check(choices.Search(" kerb ").Count() == 2 && choices.Search("cl").Count() == 2 &&
            choices.ObjectCount == 0, "Group and search layer names independently of case.");
        choices.Selected.Add("road-kerb");
        Check(choices.ObjectCount == 2 && !choices.Selected.Contains("Road-Kerb-return"),
            "Selecting a layer must not select a name with the same prefix.");
        choices.Search("-CL").ToArray();
        choices.Selected.Add("Road-Kerb-return");
        Check(choices.ObjectCount == 3 && choices.Selected.Count == 2,
            "Changing the search must preserve checks across multiple layers.");

        static LayerPath Line(string handle, string layer, double y) =>
            new(handle, layer, PathGeometry.Prepare(new(handle, [new(new(0, y, 0), new(100, y, 0), 0)])));
        LayerPath[] objects = [Line("A", "Road-Kerb", 0), Line("B", "Road-CL", 0.01),
            new("C", "ROAD-KERB", null), Line("D", "Road-Kerb-return", 2)];
        var batch = new LayerSelection(objects.Where(o => choices.Selected.Contains(o.Layer)).ToArray());
        Check(batch.Count == 3 && !batch.CanUndo && batch.Pick(new(50, 0.01), 0.02) == 0 &&
            batch.Pick(new(50, 2), 0.02) == 2, "Exclude the closer guide and preserve indices around absent previews.");
        batch.Toggle(2);
        Check(batch.Pick(new(50, 2), 0.02) == 2 && batch.KeptIndices().SequenceEqual([0, 1]),
            "Excluded geometry must remain pickable for restoration.");
        batch.Toggle(2);
        batch.Undo();
        Check(batch.Exclude([0, 0, 2, -1, 9]) == 1 && batch.KeptIndices().Single() == 1,
            "A CAD removal group must be bounded by the retained set and ignore duplicate hits.");
        batch.Undo();
        Check(batch.KeptIndices().SequenceEqual([0, 1]), "Undo a window removal without resetting earlier exclusions.");
        batch.Toggle(1);
        batch.Toggle(0);
        Check(batch.Count == 0, "Removing every path must not fall back to selecting the layer.");
        batch.RestoreAll();
        Check(batch.KeptIndices().Select(i => batch.Items[i].Handle).SequenceEqual(["A", "C", "D"]),
            "Restore the original order and keep other layers out.");
        batch.Undo();
        Check(batch.Count == 0, "Restore all should be undoable.");
        var overlap = new LayerSelection([objects[0], Line("E", "Road-Kerb", 0)]);
        Check(overlap.Pick(new(5, 0), 1) == null, "An exact overlap must leave the decision to the list.");
        overlap.Toggle(1);
        Check(overlap.KeptIndices().Single() == 0, "Rows must remain independent for coincident sources.");
        var missing = new LayerSelection([objects[2]]);
        Check(missing.Plan == null && missing.Pick(new(0, 0), 1) == null && missing.Count == 1,
            "Do not silently drop a selected entity without a preview.");
        Console.WriteLine("Layer search, exact selection, isolated picking, window removal, overlap and undo passed.");
    }

    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new Exception(message);
    }
}
