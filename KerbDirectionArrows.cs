using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.Colors;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Kerbs;

internal sealed class KerbDirectionArrows
{
    private const string LayerPrefix = "KERBS-DIRECTION";
    private readonly Database database;
    private readonly ObjectId spaceId;
    private readonly ObjectId layerId;
    private readonly Dictionary<string, ObjectId[]> arrowsBySource = new(StringComparer.Ordinal);

    private KerbDirectionArrows(Database database, ObjectId spaceId, ObjectId layerId, string layerName)
    {
        this.database = database;
        this.spaceId = spaceId;
        this.layerId = layerId;
        LayerName = layerName;
    }

    internal string LayerName { get; }

    internal static KerbDirectionArrows Create(Document document, IReadOnlyList<PreparedPath> paths)
    {
        Database database = document.Database;
        using var transaction = database.TransactionManager.StartTransaction();
        var layers = (LayerTable)transaction.GetObject(database.LayerTableId, OpenMode.ForRead);
        string layerName = LayerPrefix;
        for (int suffix = 2; layers.Has(layerName); suffix++)
        {
            layerName = $"{LayerPrefix}-{suffix}";
        }

        layers.UpgradeOpen();
        using var layer = new LayerTableRecord
        {
            Name = layerName,
            Color = Color.FromColorIndex(ColorMethod.ByAci, 4),
            IsPlottable = false
        };
        ObjectId layerId = layers.Add(layer);
        transaction.AddNewlyCreatedDBObject(layer, true);

        var space = (BlockTableRecord)transaction.GetObject(database.CurrentSpaceId, OpenMode.ForWrite);
        var markers = new KerbDirectionArrows(database, space.ObjectId, layerId, layerName);
        foreach (var path in paths)
        {
            markers.arrowsBySource.Add(path.Handle, markers.Draw(path, space, transaction));
        }

        transaction.Commit();
        return markers;
    }

    internal void Refresh(PreparedPath path)
    {
        using var transaction = database.TransactionManager.StartTransaction();
        if (arrowsBySource.TryGetValue(path.Handle, out var oldArrows))
        {
            foreach (var id in oldArrows)
            {
                if (!id.IsErased)
                {
                    transaction.GetObject(id, OpenMode.ForWrite).Erase();
                }
            }
        }

        var space = (BlockTableRecord)transaction.GetObject(spaceId, OpenMode.ForWrite);
        ObjectId[] arrows = Draw(path, space, transaction);
        transaction.Commit();
        arrowsBySource[path.Handle] = arrows;
    }

    private ObjectId[] Draw(PreparedPath path, BlockTableRecord space, Transaction transaction)
    {
        var stations = path.Stations;
        double length = stations[^1].Distance;
        int arrowCount = length < 3 ? 1 : (int)Math.Clamp(Math.Ceiling(length / 25), 3, 12);
        double arrowSize = Math.Min(length / (arrowCount + 1) * 0.3, 1.5);
        var ids = new ObjectId[arrowCount];
        int next = 1;

        for (int index = 0; index < arrowCount; index++)
        {
            double distance = length * ((index + 1.0) / (arrowCount + 1));
            while (next < stations.Count - 1 && stations[next].Distance < distance)
            {
                next++;
            }

            var from = stations[next - 1];
            var to = stations[next];
            double fraction = (distance - from.Distance) / (to.Distance - from.Distance);
            var centre = new Point2d(
                from.Anchor.X + (to.Anchor.X - from.Anchor.X) * fraction,
                from.Anchor.Y + (to.Anchor.Y - from.Anchor.Y) * fraction);
            double elevation = from.Anchor.Z + (to.Anchor.Z - from.Anchor.Z) * fraction;
            // A mitred section normal can point across the leg. Follow the sampled path.
            var direction = new Vector2d(
                to.Anchor.X - from.Anchor.X, to.Anchor.Y - from.Anchor.Y).GetNormal();
            var normal = new Vector2d(-direction.Y, direction.X);
            Point2d tip = centre + direction * (arrowSize * 0.5);
            Point2d tail = centre - direction * (arrowSize * 0.5);
            Point2d shoulder = tip - direction * (arrowSize * 0.38);
            Vector2d wing = normal * (arrowSize * 0.2);

            using var arrow = new Polyline(5);
            arrow.SetDatabaseDefaults(database);
            arrow.LayerId = layerId;
            arrow.Elevation = elevation;
            arrow.AddVertexAt(0, tail, 0, 0, 0);
            arrow.AddVertexAt(1, tip, 0, 0, 0);
            arrow.AddVertexAt(2, shoulder + wing, 0, 0, 0);
            arrow.AddVertexAt(3, tip, 0, 0, 0);
            arrow.AddVertexAt(4, shoulder - wing, 0, 0, 0);
            ids[index] = space.AppendEntity(arrow);
            transaction.AddNewlyCreatedDBObject(arrow, true);
        }

        return ids;
    }
}
