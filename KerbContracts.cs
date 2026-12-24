namespace Kerbs;

internal enum InputMode { Surface2D, Polyline3D }
internal enum KerbSide { Left, Right }

internal readonly record struct Point3(double X, double Y, double Z);
internal readonly record struct PlanVector(double X, double Y)
{
    public static PlanVector operator -(PlanVector a, PlanVector b) => new(a.X - b.X, a.Y - b.Y);
    internal double Length => double.Hypot(X, Y);
    internal double Dot(PlanVector other) => X * other.X + Y * other.Y;
    internal double Cross(PlanVector other) => X * other.Y - Y * other.X;
}
internal readonly record struct ProfilePoint(double IntoKerb, double Height);
internal readonly record struct PathSegment(Point3 Start, Point3 End, double Bulge);
internal readonly record struct SectionStation(double Distance, Point3 Anchor, PlanVector Tangent, double MiterScale = 1);
internal sealed record PathSource(string Handle, IReadOnlyList<PathSegment> Segments);
internal readonly record struct SurfaceSampling(bool Exterior, bool Gaps, int LimitMillimetres = 50)
{
    internal const int MaximumMillimetres = 50;
    internal bool Enabled => Exterior || Gaps;
    internal SurfaceSampling PreviewOptions =>
        new(true, true, this == default ? MaximumMillimetres : LimitMillimetres);
    internal double Limit => LimitMillimetres is > 0 and <= MaximumMillimetres
        ? LimitMillimetres / 1000d
        : throw new ArgumentOutOfRangeException(nameof(LimitMillimetres));
}
[Flags]
internal enum RecoveryKind { Exterior = 1, Hole = 2, MissingFace = 4, MissingElevation = 8 }
internal sealed record SurfaceRecovery(RecoveryKind Kind, Point3 Source, Point3 Reference, double Distance)
{
    internal string Summary => $"{Kind.ToString().Replace("MissingFace", "Missing face").Replace("MissingElevation", "Missing elevation")}" +
        $" · furthest sampled reference {Distance * 1000:G5} mm away";
}
internal sealed record PreparedPath(string Handle, IReadOnlyList<SectionStation> Stations)
{
    internal SurfaceRecovery? Recovery { get; init; }
    internal bool UsesEdgeElevation => Recovery != null;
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
internal sealed record RejectedPath(string Handle, string Reason)
{
    internal PreparedPath? Plan { get; set; }
}
internal sealed record CentrelineInput(PreparedPath[] Lines, double MinimumOffset, double MaximumOffset);
internal sealed record PreparedBatch(IReadOnlyList<PreparedPath> Paths, IReadOnlyList<RejectedPath> Rejected,
    string? SurfaceDescription = null, CentrelineInput? Centrelines = null, string[]? Selection = null);
internal sealed record ApprovedPath(PreparedPath Path, KerbSide Side);
internal sealed record OutputResult(string SourceHandle, string? OutputHandle, string? Failure);
