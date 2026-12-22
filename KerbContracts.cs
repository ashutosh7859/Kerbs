namespace Kerbs;

internal enum InputMode { Surface2D, Polyline3D }
internal enum KerbSide { Left, Right }

internal readonly record struct Point3(double X, double Y, double Z);
internal readonly record struct PlanVector(double X, double Y);
internal readonly record struct ProfilePoint(double IntoKerb, double Height);
internal readonly record struct PathSegment(Point3 Start, Point3 End, double Bulge);
internal readonly record struct SectionStation(double Distance, Point3 Anchor, PlanVector Tangent);
internal sealed record PathSource(string Handle, IReadOnlyList<PathSegment> Segments);
internal sealed record PreparedPath(string Handle, IReadOnlyList<SectionStation> Stations)
{
    internal bool IsReversed { get; init; }
    internal double MinimumLeftArcRadius { get; init; } = double.PositiveInfinity;
    internal double MinimumRightArcRadius { get; init; } = double.PositiveInfinity;
}
internal sealed record KerbProfile(string Name, IReadOnlyList<ProfilePoint> Outline)
{
    internal ProfilePoint? FrontRadiusPoint { get; init; }
    internal ProfilePoint? RearRadiusPoint { get; init; }
    internal IReadOnlyDictionary<string, double> DimensionsMillimetres { get; init; } =
        new Dictionary<string, double>();
}
internal sealed record KerbSection(IReadOnlyList<Point3> Points);
internal sealed record RejectedPath(string Handle, string Reason);
internal sealed record PreparedBatch(IReadOnlyList<PreparedPath> Paths, IReadOnlyList<RejectedPath> Rejected);
internal sealed record ApprovedPath(PreparedPath Path, KerbSide Side);
internal sealed record OutputResult(string SourceHandle, string? OutputHandle, string? Failure);
