using Kerbs;
using static Kerbs.KerbReview;

internal static class SidePlanChecks
{
    private static void Check(bool ok, string message)
    {
        if (!ok)
            throw new Exception(message);
    }

    private static PreparedPath Line(string name, double x, double y, double x2, double y2) =>
        PathGeometry.Prepare(new(name, [new(new(x, y, 10), new(x2, y2, 11), 0)]));

    internal static void Run()
    {
        var top = Line("N", -20, 4, 20, 4);
        var bottom = Line("S", -20, -4, 20, -4);
        var shielded = Line("H", -20, 6, 20, 6);
        var plan = new KerbSidePlan([top, bottom, shielded]);
        var road = new KerbSidePlan.RoadStroke(plan, 8);
        road.Add(new(0, 0));
        Check(road.Choices.Count == 2 && road.Choices[0] == KerbSide.Left &&
            road.Choices[1] == KerbSide.Right, "Paint opposite verges and stop at the first edge.");
        var small = new KerbSidePlan.RoadStroke(plan, 3);
        small.Add(new(0, 0));
        Check(small.Choices.Count == 0, "Radius must limit road assignment.");
        Check(plan.Pick(new(0, 4.5), 2) == (0, KerbSide.Left) &&
            plan.Pick(new(0, 3.5), 2) == (0, KerbSide.Right) &&
            plan.Pick(new(0, 4), 2) == (0, null) &&
            plan.Pick(new(0, 5), 2) == null &&
            plan.Pick(new(0, 20), 2) == null, "Place one must handle ties, on-line clicks and misses.");
        var crossing = new KerbSidePlan.RoadStroke(plan, 8);
        crossing.Add(new(0, 0));
        crossing.Add(new(0, 5));
        Check(crossing.Choices[0] == null, "Opposite votes in a stroke must leave the kerb unset.");
        var tiny = new KerbSidePlan.RoadStroke(new([Line("SHORT", -0.01, 0, 0.01, 0)]), 8);
        tiny.Add(new(-1, -0.5));
        tiny.Add(new(1, 0.5));
        Check(tiny.Choices[0] == null, "Crossing a tiny return between brush samples must mark it ambiguous.");
        var overlap = new KerbSidePlan.RoadStroke(new([top, PathGeometry.Reverse(top)]), 8);
        overlap.Add(new(0, 0));
        Check(!overlap.Choices.Values.Any(s => s.HasValue), "Coincident sources require a manual choice.");

        const double x = 260488.36946, y = 2709733.82989;
        for (int degree = 0; degree < 360; degree += 7)
        {
            double tx = Math.Cos(degree * Math.PI / 180), ty = Math.Sin(degree * Math.PI / 180);
            var diagonal = Line("DIAGONAL", x - 10 * tx - 4 * ty, y - 10 * ty + 4 * tx,
                x + 10 * tx - 4 * ty, y + 10 * ty + 4 * tx);
            var angled = new KerbSidePlan.RoadStroke(new([diagonal]), 6);
            angled.Add(new(x, y));
            Check(angled.Choices[0] == KerbSide.Left, "Rotation must preserve physical placement.");
        }
        var curve = PathGeometry.Prepare(new("ISLAND", [new(new(x - 5, y, 2), new(x + 5, y, 6), 1)]));
        var arc = new KerbSidePlan([curve]);
        Check(arc.Pick(new(x, y - 4), 2) == (0, KerbSide.Left), "Place a block inside an island.");
        var outside = new KerbSidePlan.RoadStroke(arc, 6);
        outside.Add(new(x, y - 8));
        Check(outside.Choices[0] == KerbSide.Left, "Put the kerb inside a curved island from the road.");
        var junction = new KerbSidePlan.RoadStroke(new([top, bottom, Line("END", 5, -4, 5, 4)]), 8);
        junction.Add(new(0, 0));
        Check(junction.Choices.Count == 3 && junction.Choices[2] == KerbSide.Right,
            "A perpendicular end at a junction needs its own local normal.");

        // A fast drag over 240 separate paths, with gaps and alternating vertex order.
        var runs = new List<PreparedPath>();
        for (int i = 0; i < 120; i++)
        {
            foreach (int offset in new[] { -4, 4 })
            {
                var line = Line($"P{i}/{offset}", x + i * 10, y + offset, x + i * 10 + 9, y + offset);
                runs.Add((i + offset / 4) % 3 == 0 ? PathGeometry.Reverse(line) : line);
            }
        }
        var longRoad = new KerbSidePlan.RoadStroke(new(runs), 7);
        longRoad.Add(new(x, y));
        longRoad.Add(new(x + 1200, y));
        for (int i = 0; i < runs.Count; i++)
        {
            var expected = i % 2 == 0 ? KerbSide.Right : KerbSide.Left;
            Check(longRoad.Choices[i] == (runs[i].IsReversed ? KerbSidePlan.Opposite(expected) : expected),
                $"The stroke missed or inverted path {i}.");
        }

        var profile = KerbProfiles.Build(KerbType.RolledJ1,
            KerbProfiles.Dimensions(KerbType.RolledJ1).ToDictionary(item => item.Key, item => item.Default));
        var full = BuildRows(new PreparedBatch([top with { Handle = "A" }],
            [new("B", "hole") { Plan = bottom with { Handle = "B" } }, new("C", "unreadable")],
            Selection: ["C", "A", "B"]), profile);
        var fullPlan = new KerbSidePlan(full.Select(r => r.Path));
        Check(full.Select(r => r.Path.Handle).SequenceEqual(["C", "A", "B"]) &&
            fullPlan.Traces[2].Points.Length > 0 && double.IsFinite(fullPlan.Extents.Left),
            "Manual review must retain original order and the plan of a failed surface path.");
        var matcher = new CentrelineMatcher(fullPlan, new KerbSidePlan([bottom]).Traces, 1, 10);
        matcher.Match(1);
        foreach (var r in full) r.Place(KerbSide.Left);
        Check(ApproveReady(full) == 1 && ApprovedForGeneration(full).Single().Path.Handle == "A" &&
            full.All(r => !r.NeedsCheck) && full[2].Side == null && !full[0].Unset,
            "Excluded rows must never receive sides or approvals.");
        Console.WriteLine("Full kerb selection, excluded plan context and generation guards passed.");
        var corner = PathGeometry.Prepare(new("FOLD", [
            new(new(0,0,0), new(0.1,0,0), 0), new(new(0.1,0,0), new(0.1,1,0), 0)]));
        ReviewRow[] rows = [new(top, profile), new(bottom, profile), new(shielded, profile),
            new(top with { Recovery = new(RecoveryKind.Hole, default, default, 0.01) }, profile), new(corner, profile), new(top, profile),
            new(bottom, profile)];
        rows[1].Place(KerbSide.Left);
        rows[2].Status = ReviewStatus.Skipped;
        rows[5].Place(KerbSide.Right);
        rows[5].Status = ReviewStatus.Approved;
        var before = rows.Select(r => new RowState(r)).ToArray();
        Check(ApplyBrush(rows, new Dictionary<int, KerbSide?> {
            [0] = KerbSide.Left, [1] = KerbSide.Right, [2] = KerbSide.Left, [3] = KerbSide.Right,
            [4] = KerbSide.Left, [5] = KerbSide.Left, [6] = null }) == 3 &&
            rows[1].Side == KerbSide.Left && rows[2].Status == ReviewStatus.Skipped &&
            rows[5].Status == ReviewStatus.Approved && rows[5].Side == KerbSide.Right && rows[6].Unset,
            "The brush must preserve manual choices, skipped rows, approvals and ambiguous paths.");
        Check(ApproveReady(rows) == 2 && rows[3].NeedsCheck && rows[4].Issue != null && rows[4].NeedsCheck &&
            rows[6].NeedsCheck, "Bulk approval must exclude edge elevations, invalid sides and unset rows.");
        foreach (var result in new[] { CentrelineResult.Conflict, CentrelineResult.Crossing, CentrelineResult.TooClose })
        {
            var conflict = new ReviewRow(top, profile) { Match = new(result) };
            conflict.Place(KerbSide.Left);
            Check(ApproveReady([conflict]) == 0 && conflict.NeedsCheck,
                "A bulk default or brush stroke must not clear centreline warnings.");
        }
        rows[0].Reverse();
        Check(rows[0].Side == KerbSide.Right && rows[0].PlanSide == KerbSide.Left &&
            rows[0].Status == ReviewStatus.Pending, "Reversal must keep the physical side and reopen approval.");
        rows[0].SelectSide(KerbSide.Left);
        Check(rows[0].PlanSide == KerbSide.Right, "Translate direction-based input after reversal.");
        for (int i = 0; i < rows.Length; i++)
        {
            before[i].Restore(rows[i]);
            Check(new RowState(rows[i]) == before[i] && rows[i].Issue is null, "Undo must restore the prior state.");
        }
        CheckLocalCorrections(top, bottom, corner, profile);
        Console.WriteLine("Road brush, 240 mixed-direction paths, direct picks, visibility, review and undo passed.");
    }

    private static void CheckLocalCorrections(PreparedPath top, PreparedPath bottom, PreparedPath corner, KerbProfile profile)
    {
        var selected = new ReviewRow(top, profile) { Match = new(CentrelineResult.Matched, KerbSide.Left) };
        var neighbour = new ReviewRow(bottom, profile) { Match = new(CentrelineResult.Matched, KerbSide.Right) };
        ReviewRow[] batch = [selected, neighbour];
        foreach (var row in batch)
            row.RestoreSuggestion();
        Check(ApproveReady(batch) == 2, "Both unambiguous suggestions start ready.");
        var original = new RowState(selected);
        var other = new RowState(neighbour);

        selected.Flip();
        Check(selected.Source == SideSource.Manual && selected.Side == KerbSide.Right &&
            selected.SuggestedSide == KerbSide.Left && selected.CanRestoreSuggestion &&
            selected.Status == ReviewStatus.Pending && ApprovedForGeneration(batch).Single().Path == bottom,
            "A local correction must reopen only the edited kerb and remove its old side from generation.");
        Check(ApplyBrush(batch, new Dictionary<int, KerbSide?> { [0] = KerbSide.Left, [1] = KerbSide.Left }) == 0,
            "Painting over a local correction must not reset either side.");
        selected.Reverse();
        Check(selected.PlanSide == KerbSide.Right && selected.Side == KerbSide.Left &&
            selected.SuggestedSide == KerbSide.Right && selected.Source == SideSource.Manual,
            "Reversal translates both labels and preserves the local override.");
        Check(ApproveReady(batch) == 1 && ApprovedForGeneration(batch)[0] is { Side: KerbSide.Left, Path.IsReversed: true },
            "The corrected physical side must be used when the reversed path is reapproved.");
        selected.RestoreSuggestion();
        Check(selected.Source == SideSource.Centreline && selected.PlanSide == KerbSide.Left &&
            selected.Side == KerbSide.Right && !selected.CanRestoreSuggestion && selected.Status == ReviewStatus.Pending,
            "Restore the original physical suggestion in either direction, with approval reopened.");
        selected.Place(null);
        Check(selected.Unset && selected.Source == null && selected.CanRestoreSuggestion &&
            ApproveReady(batch) == 0, "A cleared side must not generate.");
        selected.Status = ReviewStatus.Skipped;
        selected.SelectSide(KerbSide.Left);
        Check(selected.Status == ReviewStatus.Pending && selected.Side == KerbSide.Left,
            "Skipped paths remain individually editable.");
        original.Restore(selected);
        Check(new RowState(selected) == original && new RowState(neighbour) == other &&
            ApprovedForGeneration(batch).Length == 2, "Undo must restore the source, approval and direction locally.");

        var blocked = new ReviewRow(corner, profile) { Match = new(CentrelineResult.Matched, KerbSide.Left) };
        blocked.RestoreSuggestion();
        Check(blocked.Issue != null && !blocked.Ready, "A matching centreline cannot waive section clearance.");
        blocked.Flip();
        Check(blocked.Ready && blocked.Issue == null, "A local flip must recompute section clearance.");
        blocked.RestoreSuggestion();
        Check(blocked.Issue != null, "Restoring a blocked side must reinstate the warning.");
        var recovered = new ReviewRow(top with { Recovery = new(RecoveryKind.Hole, default, default, 0.02) }, profile);
        recovered.SelectSide(KerbSide.Right, SideSource.Bulk);
        recovered.Status = ReviewStatus.Approved;
        recovered.Flip();
        Check(recovered.Source == SideSource.Manual && recovered.NeedsCheck && ApproveReady([recovered]) == 0 &&
            ApprovedForGeneration([recovered]).Length == 0, "A correction must retain the individual elevation check.");
        Console.WriteLine("Local kerb overrides, restore, undo, neighbouring approvals and generation passed.");
    }
}
