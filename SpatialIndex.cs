namespace Kerbs;

internal readonly record struct Bounds(double MinX, double MinY, double MaxX, double MaxY)
{
    internal static Bounds Between(double ax, double ay, double bx, double by) =>
        new(Math.Min(ax, bx), Math.Min(ay, by), Math.Max(ax, bx), Math.Max(ay, by));

    internal static Bounds Around(Point3 point) => Between(point.X, point.Y, point.X, point.Y).Expand(0);

    internal Bounds Expand(double pad) => new(Math.BitDecrement(MinX - pad), Math.BitDecrement(MinY - pad),
        Math.BitIncrement(MaxX + pad), Math.BitIncrement(MaxY + pad));

    internal Bounds Union(Bounds other) => new(Math.Min(MinX, other.MinX), Math.Min(MinY, other.MinY),
        Math.Max(MaxX, other.MaxX), Math.Max(MaxY, other.MaxY));

    internal bool Intersects(Bounds other) =>
        MinX <= other.MaxX && MaxX >= other.MinX && MinY <= other.MaxY && MaxY >= other.MinY;

    internal bool Contains(double x, double y) => MinX <= x && x <= MaxX && MinY <= y && y <= MaxY;
}

internal sealed class SpatialIndex<T>
{
    private sealed record Node(Bounds Bounds, int Start, int Count, Node? Left, Node? Right);
    private readonly (T Value, Bounds Bounds)[] entries;
    private readonly Node root;
    private readonly Action? checkCancellation;

    internal SpatialIndex(IEnumerable<T> values, Func<T, Bounds> getBounds, Action? checkCancellation)
    {
        this.checkCancellation = checkCancellation;
        entries = values.Select(value => (value, getBounds(value))).ToArray();
        root = Build(0, entries.Length);
    }

    internal IEnumerable<T> Find(Bounds query) => Find(root, query);

    private IEnumerable<T> Find(Node node, Bounds query)
    {
        if (!node.Bounds.Intersects(query))
            yield break;
        if (node.Left != null && node.Right != null)
        {
            foreach (T value in Find(node.Left, query))
                yield return value;
            foreach (T value in Find(node.Right, query))
                yield return value;
            yield break;
        }
        for (int i = node.Start; i < node.Start + node.Count; i++)
        {
            if (entries[i].Bounds.Intersects(query))
                yield return entries[i].Value;
        }
    }

    private Node Build(int start, int count)
    {
        Bounds bounds = entries[start].Bounds;
        for (int i = start + 1; i < start + count; i++)
        {
            if ((i & 1023) == 0)
                checkCancellation?.Invoke();
            bounds = bounds.Union(entries[i].Bounds);
        }
        if (count <= 16)
            return new(bounds, start, count, null, null);

        bool splitX = bounds.MaxX - bounds.MinX >= bounds.MaxY - bounds.MinY;
        Array.Sort(entries, start, count, Comparer<(T Value, Bounds Bounds)>.Create((a, b) => splitX
            ? a.Bounds.MinX.CompareTo(b.Bounds.MinX)
            : a.Bounds.MinY.CompareTo(b.Bounds.MinY)));
        int half = count / 2;
        return new(bounds, start, count, Build(start, half), Build(start + half, count - half));
    }
}
