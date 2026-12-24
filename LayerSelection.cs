namespace Kerbs;

internal sealed class LayerChoices(IEnumerable<string> names)
{
    internal sealed record Layer(string Name, int Count)
    {
        public override string ToString() => $"{Name}    ({Count})";
    }

    private readonly Layer[] layers = names.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
        .Select(g => new Layer(g.Key, g.Count())).OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();

    internal HashSet<string> Selected { get; } = new(StringComparer.OrdinalIgnoreCase);
    internal int ObjectCount => layers.Where(l => Selected.Contains(l.Name)).Sum(l => l.Count);
    internal IEnumerable<Layer> Search(string text) =>
        layers.Where(l => l.Name.Contains(text.Trim(), StringComparison.OrdinalIgnoreCase));
}

internal sealed record LayerPath(string Handle, string Layer, PreparedPath? Preview);

// All indices refer to the unfiltered list, including rows with no preview.
// The retained object order is independent of click order and undo.
internal sealed class LayerSelection
{
    internal LayerPath[] Items { get; }
    internal KerbSidePlan? Plan { get; }
    internal int[] PlanRows { get; }
    private readonly HashSet<int> excluded = new();
    private readonly Stack<int[]> edits = new();
    internal int Count => Items.Length - excluded.Count;
    internal bool CanUndo => edits.Count > 0;

    internal LayerSelection(LayerPath[] items)
    {
        Items = items;
        PlanRows = Enumerable.Range(0, items.Length).Where(i => items[i].Preview != null).ToArray();
        if (PlanRows.Length > 0)
            Plan = new KerbSidePlan(PlanRows.Select(i => items[i].Preview!));
    }

    internal bool Kept(int index) => !excluded.Contains(index);
    internal IEnumerable<int> KeptIndices() => Enumerable.Range(0, Items.Length).Where(Kept);
    internal int? Pick(PlanVector point, double radius) =>
        Plan?.Pick(point, radius) is { } hit ? PlanRows[hit.Index] : null;

    internal void Toggle(int index) => Change([index]);

    internal int Exclude(IEnumerable<int> indices)
    {
        int[] changed = indices.Where(i => i >= 0 && i < Items.Length && Kept(i)).Distinct().ToArray();
        Change(changed);
        return changed.Length;
    }

    internal void RestoreAll() => Change(excluded.ToArray());

    private void Change(int[] indices)
    {
        if (indices.Length == 0)
            return;
        edits.Push(indices);
        Flip(indices);
    }

    internal void Undo()
    {
        if (edits.TryPop(out var indices))
            Flip(indices);
    }

    private void Flip(int[] indices)
    {
        foreach (int index in indices)
            if (!excluded.Add(index))
                excluded.Remove(index);
    }
}
