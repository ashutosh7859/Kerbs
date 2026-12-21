using System.Globalization;
using Autodesk.AutoCAD.ApplicationServices;
using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Geometry;

namespace Kerbs;

internal static class KerbOutput
{
    private const string ProvenanceKey = "KERBS_PROVENANCE";
    private const int ProvenanceVersion = 1;

    internal static string? FindPriorOutput(Transaction transaction, Entity source,
        Dictionary<ObjectId, Dictionary<ObjectId, string>> outputsByOwner, Action? checkCancellation = null)
    {
        if (!outputsByOwner.TryGetValue(source.OwnerId, out var outputs))
        {
            var owner = (BlockTableRecord)transaction.GetObject(source.OwnerId, OpenMode.ForRead);
            outputs = ReadPriorOutputs(transaction, owner, checkCancellation);
            outputsByOwner.Add(owner.ObjectId, outputs);
        }

        return outputs.GetValueOrDefault(source.ObjectId);
    }

    internal static IReadOnlyList<OutputResult> Generate(
        Document document, IReadOnlyList<ApprovedPath> paths, KerbProfile profile, InputMode inputMode, KerbRunLog log)
    {
        var database = document.Database;
        var priorOutputsByOwner = new Dictionary<ObjectId, Dictionary<ObjectId, string>>();
        var results = new List<OutputResult>(paths.Count);
        bool cancelled = false;
        foreach (var approved in paths)
        {
            cancelled = cancelled || HostApplicationServices.Current.UserBreak();
            if (cancelled)
            {
                results.Add(new OutputResult(approved.Path.Handle, null, "Generation cancelled before this path."));
                log.Write("output_skipped", new { sourceHandle = approved.Path.Handle, reason = "cancelled" });
                continue;
            }

            log.Write("output_started", new { sourceHandle = approved.Path.Handle, stations = approved.Path.Stations.Count });
            OutputResult result;
            try
            {
                result = GeneratePath(database, approved, profile, inputMode, priorOutputsByOwner);
            }
            catch (System.Exception exception)
            {
                result = new OutputResult(approved.Path.Handle, null, exception.Message);
            }
            results.Add(result);
            if (result.Failure is string failure)
                log.Write("output_skipped", new { result.SourceHandle, reason = KerbRunLog.ReasonCode(failure) });
            else
                log.Write("output_generated", new { result.SourceHandle, result.OutputHandle });
        }

        return results;
    }

    private static OutputResult GeneratePath(
        Database database, ApprovedPath approved, KerbProfile profile, InputMode inputMode,
        Dictionary<ObjectId, Dictionary<ObjectId, string>> priorOutputsByOwner)
    {
        string sourceHandle = approved.Path.Handle;
        if (!long.TryParse(sourceHandle, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture,
                out long handleValue) || handleValue == 0)
        {
            throw new InvalidOperationException("The source handle is invalid.");
        }

        using var transaction = database.TransactionManager.StartTransaction();
        var sourceId = database.GetObjectId(false, new Handle(handleValue), 0);
        var source = (Entity)transaction.GetObject(sourceId, OpenMode.ForRead);
        if ((inputMode == InputMode.Surface2D && source is not Polyline) ||
            (inputMode == InputMode.Polyline3D && source is not Polyline3d))
        {
            throw new InvalidOperationException("The source no longer matches the selected input mode.");
        }

        if (FindPriorOutput(transaction, source, priorOutputsByOwner) is string existingHandle)
        {
            return new OutputResult(sourceHandle, null, $"Existing Kerbs solid {existingHandle} was retained.");
        }

        using var solid = new Solid3d();
        solid.SetDatabaseDefaults(database);
        solid.RecordHistory = false;
        BuildSolid(solid, approved, profile);

        var owner = (BlockTableRecord)transaction.GetObject(source.OwnerId, OpenMode.ForWrite);
        owner.AppendEntity(solid);
        transaction.AddNewlyCreatedDBObject(solid, true);
        WriteProvenance(transaction, solid, sourceId, approved, profile, inputMode);
        string outputHandle = solid.Handle.ToString();
        transaction.Commit();
        priorOutputsByOwner[owner.ObjectId].Add(sourceId, outputHandle);

        return new OutputResult(sourceHandle, outputHandle, null);
    }

    private static void BuildSolid(Solid3d solid, ApprovedPath approved, KerbProfile profile)
    {
        if (SectionGeometry.PathClearanceIssue(approved.Path, profile, approved.Side) is string issue)
            throw new InvalidOperationException(issue);
        var stations = approved.Path.Stations;
        if (stations.Count < 2)
        {
            throw new InvalidOperationException("A solid requires at least two cross-sections.");
        }

        var anchor = stations[0].Anchor;
        var translation = new Vector3d(anchor.X, anchor.Y, anchor.Z);
        var outlines = new Entity[stations.Count];
        var expectedLocalExtents = new Extents3d();
        try
        {
            for (int index = 0; index < stations.Count; index++)
            {
                var station = stations[index];
                var localAnchor = new Point3(
                    station.Anchor.X - anchor.X, station.Anchor.Y - anchor.Y, station.Anchor.Z - anchor.Z);
                var points = SectionGeometry.Place(station with { Anchor = localAnchor }, profile, approved.Side).Points;

                // The section plane normal follows the plan tangent. Its vertical axis stays upright.
                var normal = new Vector3d(station.Tangent.X, station.Tangent.Y, 0).GetNormal();
                var worldToPlane = Matrix3d.WorldToPlane(normal);
                var outline = new Polyline(points.Count);
                outlines[index] = outline;
                outline.Normal = normal;
                outline.Elevation = new Point3d(localAnchor.X, localAnchor.Y, localAnchor.Z).TransformBy(worldToPlane).Z;
                for (int vertexIndex = 0; vertexIndex < points.Count; vertexIndex++)
                {
                    var point = points[vertexIndex];
                    var localPoint = new Point3d(point.X, point.Y, point.Z);
                    var planePoint = localPoint.TransformBy(worldToPlane);
                    outline.AddVertexAt(vertexIndex, new Point2d(planePoint.X, planePoint.Y), 0, 0, 0);
                    expectedLocalExtents.AddPoint(localPoint);
                }

                outline.Closed = true;
            }

            var options = new LoftOptionsBuilder { Ruled = true };
            solid.CreateLoftedSolid(outlines, Array.Empty<Entity>(), null, options.ToLoftOptions());
            var placement = Matrix3d.Displacement(translation);
            solid.TransformBy(placement);
            expectedLocalExtents.TransformBy(placement);
            ValidateSolid(solid, expectedLocalExtents);
        }
        finally
        {
            foreach (var outline in outlines)
            {
                outline?.Dispose();
            }
        }
    }

    private static void ValidateSolid(Solid3d solid, Extents3d expected)
    {
        if (solid.IsNull)
        {
            throw new InvalidOperationException("The native loft returned an empty solid.");
        }

        double volume = solid.MassProperties.Volume;
        if (!double.IsFinite(volume) || volume <= 0)
        {
            throw new InvalidOperationException("The native loft has no finite positive volume.");
        }

        var actual = solid.GeometricExtents;
        if (!MatchesExtentsPoint(actual.MinPoint, expected.MinPoint) ||
            !MatchesExtentsPoint(actual.MaxPoint, expected.MaxPoint))
        {
            throw new InvalidOperationException("The native loft extents differ from the placed sections.");
        }
    }

    private static bool MatchesExtentsPoint(Point3d actual, Point3d expected) =>
        MatchesCoordinate(actual.X, expected.X) && MatchesCoordinate(actual.Y, expected.Y) &&
        MatchesCoordinate(actual.Z, expected.Z);

    private static bool MatchesCoordinate(double actual, double expected)
    {
        // Allow numerical noise from kernel bounds and translation at survey coordinates.
        double tolerance = Math.Max(1e-6, Math.Abs(expected) * 4e-15);
        return double.IsFinite(actual) && double.IsFinite(expected) && Math.Abs(actual - expected) <= tolerance;
    }

    private static Dictionary<ObjectId, string> ReadPriorOutputs(
        Transaction transaction, BlockTableRecord owner, Action? checkCancellation)
    {
        var outputs = new Dictionary<ObjectId, string>();
        int scanned = 0;
        foreach (ObjectId id in owner)
        {
            if ((scanned++ & 255) == 0)
                checkCancellation?.Invoke();
            if (id.IsErased || id.ObjectClass.DxfName != "3DSOLID")
            {
                continue;
            }

            var solid = transaction.GetObject(id, OpenMode.ForRead);
            if (solid.ExtensionDictionary.IsNull)
            {
                continue;
            }

            var dictionary = (DBDictionary)transaction.GetObject(solid.ExtensionDictionary, OpenMode.ForRead);
            if (!dictionary.Contains(ProvenanceKey) ||
                transaction.GetObject(dictionary.GetAt(ProvenanceKey), OpenMode.ForRead) is not Xrecord record)
            {
                continue;
            }

            using var data = record.Data;
            var values = data?.AsArray();
            if (values is { Length: >= 2 } && values[0].TypeCode == (int)DxfCode.Int32 &&
                values[0].Value is ProvenanceVersion && values[1].TypeCode == (int)DxfCode.SoftPointerId &&
                values[1].Value is ObjectId sourceId && !sourceId.IsNull)
            {
                outputs.TryAdd(sourceId, solid.Handle.ToString());
            }
        }

        return outputs;
    }

    private static void WriteProvenance(
        Transaction transaction, Solid3d solid, ObjectId sourceId, ApprovedPath approved,
        KerbProfile profile, InputMode inputMode)
    {
        solid.CreateExtensionDictionary();
        var dictionary = (DBDictionary)transaction.GetObject(solid.ExtensionDictionary, OpenMode.ForWrite);
        // DWG reference translation can remap the source ID on cloning. The text preserves its original handle.
        var fields = new List<TypedValue>
        {
            new TypedValue((int)DxfCode.Int32, ProvenanceVersion),
            new TypedValue((int)DxfCode.SoftPointerId, sourceId),
            new TypedValue((int)DxfCode.Text, approved.Path.Handle),
            new TypedValue((int)DxfCode.Text, profile.Name),
            new TypedValue((int)DxfCode.Text, approved.Side.ToString()),
            new TypedValue((int)DxfCode.Text, inputMode.ToString()),
            new TypedValue((int)DxfCode.Int16, (short)(approved.Path.IsReversed ? 1 : 0))
        };
        foreach (var dimension in profile.DimensionsMillimetres)
        {
            fields.Add(new TypedValue((int)DxfCode.Text, dimension.Key));
            fields.Add(new TypedValue((int)DxfCode.Real, dimension.Value));
        }
        using var data = new ResultBuffer(fields.ToArray());
        using var record = new Xrecord { XlateReferences = true, Data = data };
        dictionary.SetAt(ProvenanceKey, record);
        transaction.AddNewlyCreatedDBObject(record, true);
    }
}
