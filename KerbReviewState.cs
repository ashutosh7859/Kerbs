namespace Kerbs;

internal static partial class KerbReview
{
    internal static ReviewRow[] BuildRows(PreparedBatch batch, KerbProfile profile)
    {
        var rows = batch.Paths.ToDictionary(p => p.Handle, p => new ReviewRow(p, profile));
        foreach (var failure in batch.Rejected)
            rows.Add(failure.Handle, new ReviewRow(failure.Plan ?? new(failure.Handle, []), profile, failure.Reason));
        return (batch.Selection ?? rows.Keys.ToArray()).Select(handle => rows[handle]).ToArray();
    }

    internal enum ReviewStatus { Pending, Approved, Skipped }
    internal enum SideSource { Centreline, Brush, Bulk, Manual }

    internal sealed class ReviewRow(PreparedPath path, KerbProfile profile, string? exclusion = null)
    {
        internal string? Exclusion { get; } = exclusion;
        internal bool Eligible => Exclusion is null;
        private PreparedPath? reversed;
        internal PreparedPath Path => reversed ?? path;
        internal CentrelineMatch? Match { get; set; }
        internal bool CheckCentreline => Match?.Result is CentrelineResult.Crossing or
            CentrelineResult.Conflict or CentrelineResult.TooClose;
        internal KerbSide? PlanSide { get; private set; }
        internal SideSource? Source { get; private set; }
        internal KerbSide? Side => TranslateSide(PlanSide);
        internal KerbSide? SuggestedSide => TranslateSide(Match?.Side);
        internal bool CanRestoreSuggestion => Match?.Side is { } side &&
            (PlanSide != side || Status == ReviewStatus.Skipped);
        internal ReviewStatus Status { get; set; }
        internal string? Issue { get; private set; }
        internal bool Unset => Eligible && Status == ReviewStatus.Pending && PlanSide is null;
        internal bool Ready => Eligible && Status == ReviewStatus.Pending && PlanSide.HasValue && Issue is null &&
            !Path.UsesEdgeElevation && !CheckCentreline;
        internal bool NeedsCheck => Eligible && Status == ReviewStatus.Pending && !Ready;

        // The same reflection maps original plan order to reviewed order and back.
        private KerbSide? TranslateSide(KerbSide? side) =>
            reversed != null && side.HasValue ? KerbSidePlan.Opposite(side.Value) : side;

        internal void SelectSide(KerbSide side, SideSource source = SideSource.Manual) =>
            Place(TranslateSide(side), source);

        internal void RestoreSuggestion()
        {
            if (Match?.Side is { } suggestion)
                Place(suggestion, SideSource.Centreline);
        }

        internal void Flip()
        {
            if (PlanSide is { } side)
                Place(KerbSidePlan.Opposite(side));
        }

        internal void Place(KerbSide? planSide, SideSource source = SideSource.Manual)
        {
            if (!Eligible) return;
            if (PlanSide != planSide || Status == ReviewStatus.Skipped)
                Status = ReviewStatus.Pending;
            PlanSide = planSide;
            Source = planSide.HasValue ? source : null;
            Validate();
        }

        internal void Reverse()
        {
            if (!Eligible) return;
            reversed = reversed is null ? PathGeometry.Reverse(path) : null;
            if (Status == ReviewStatus.Approved)
                Status = ReviewStatus.Pending;
            Validate();
        }

        private void Validate() => Issue = Side is { } side
            ? SectionGeometry.PathClearanceIssue(Path, profile, side) : null;
    }

    internal readonly record struct RowState(KerbSide? PlanSide, SideSource? Source, ReviewStatus Status, bool Reversed)
    {
        internal RowState(ReviewRow row) : this(row.PlanSide, row.Source, row.Status, row.Path.IsReversed) { }

        internal void Restore(ReviewRow row)
        {
            if (row.Path.IsReversed != Reversed)
                row.Reverse();
            row.Place(PlanSide, Source ?? SideSource.Manual);
            row.Status = Status;
        }
    }

    internal static int ApplyBrush(ReviewRow[] rows, IReadOnlyDictionary<int, KerbSide?> choices)
    {
        int assigned = 0;
        foreach (var (index, side) in choices)
        {
            if (side is { } value && rows[index].Unset)
            {
                rows[index].Place(value, SideSource.Brush);
                assigned++;
            }
        }
        return assigned;
    }

    internal static int ApproveReady(ReviewRow[] rows)
    {
        int approved = 0;
        foreach (var row in rows)
        {
            if (!row.Ready)
                continue;
            row.Status = ReviewStatus.Approved;
            approved++;
        }
        return approved;
    }

    internal static ApprovedPath[] ApprovedForGeneration(ReviewRow[] rows) =>
        rows.Where(r => r.Eligible && r.Status == ReviewStatus.Approved && r.Side.HasValue && r.Issue == null)
            .Select(r => new ApprovedPath(r.Path, r.Side!.Value)).ToArray();
}
