# Kerbs technical design

## 1. Agreed workflow

Kerbs targets Civil 3D 2025 and uses a metre-based drawing without a unit prompt. The operator selects a B, D, F or J1 profile, sets its dimensions, and selects the input polylines.

- **Surface mode** takes plan coordinates from the selected 2D polylines and elevations at those coordinates from a user-selected Civil 3D surface. Separate opt-ins allow bounded recovery of Z for exterior points and for interior gaps or missing elevations. Exclude and report the entire source if coverage cannot be established anywhere along it or a required elevation fails. Continue with the other sources.
- **Spatial mode** takes XYZ directly from the selected 3D polylines, including lines exported from a corridor. Preserve exported vertices and interpolate along their segments as needed. Fidelity depends on the export capturing the relevant bends and grades.
- Review physical placement in an XY plan. Select road centrelines to suggest sides, paint the road to place blocks away from it, or point to the desired side for a single path. Preserve physical placement on review reversal. Retain manual direction controls, optional saved markers and the focused drawing preview.
- Generate independent native 3D solids for BIM visualization. Keep the source polylines, surface, road and corridor unchanged.

The first version keeps sections upright in world Z. Superelevation-driven tilt and pavement overlap adjustments are deferred, along with automatic handling of closed loops, dropped kerbs and transitions.

### Selection by layer

Read the current space in a short read-only transaction and count eligible polylines by layer. Resolve selected layer names by exact case-insensitive comparison. Snapshot geometry for the chosen layers before opening the isolated plan. Map every displayed trace to its original row. A missing preview leaves the row in the list. The CAD removal pass intersects picks with retained object IDs. Undo records changed indices per gesture, preserving the original order. Only kept objects proceed to normal preparation. Centreline selections are independent and take precedence over matching kerb IDs.

## 2. Evidence from Solids_From_Polylines

Local source review at commit a597bd9; not a host test. Links point to the reviewed GitHub revision.

| Reference behaviour | Kerbs implication |
|---|---|
| [MarkingSolidEngine](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/MarkingSolidEngine.cs#L308) derives radius from bulge and limits angular steps by chord error; enclosing outlines can use outward tangents. [ArcProfile](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/MarkingSolidEngine.cs#L505) separately retains original arcs for extrusion. | Adapt angular bounds, not enclosing tangents. Keep exact line/arc evaluators for positions and tangents. An exact plan arc does not imply an exact graded solid. |
| [Elevation lookup](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/MarkingSolidEngine.cs#L139) distinguishes outside-TIN exceptions, other failures and nonfinite values. [Settings](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/MarkingSolidEngine.cs#L39) include 4 m grade steps and 10 mm fit tolerance. | Reuse error classification with station and handle. Neither planar fitting nor the marking clearance of 1 mm defines a kerb datum. |
| [LocalTerrainPatch](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/LocalTerrainPatch.cs) walks adjacent triangles in a bounded area and uses local coordinates. [Solid workflow](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/README.md#L84) tries grade fitting, local terrain clipping and native bounded extraction. | Investigate local triangle access and coordinate translation. Do not clip a shaped kerb to pavement or use a fallback that hides missing elevations. |
| [Commands](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/MarkingCommands.cs#L131) flag straight overlaps; [ring validation](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/MarkingSolidEngine.cs#L900) checks self-intersection. | Extend to directed open paths, arc overlaps, reversed duplicates and resulting footprints. Do not inherit marking-specific erasure or repair. |
| [Batch dialog](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/BatchPreparationDialog.cs) and [workflow](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/README.md#L52) support modeless review, drawing selection, multi-row edits and stale snapshots. | Retain interaction patterns; groups are filters, not the unit of approval. Add per-path navigation, side graphics and failure locations. Spreadsheet profiles are optional, not a dependency. |

Reuse at the algorithm or adapter level first. The terrain helper is nested in the marking engine; avoid coupling the plug-ins or changing the reference repository.

## 3. Solid construction

Use corresponding upright sections and trial a ruled loft through them. Translate the sections to a local origin for construction and verify the resulting native solid after moving it into the drawing. Validate positive finite volume and section shape on the Windows host. A native loft is a provisional implementation choice pending those trials.

An independent solid is a snapshot. Associate each successful output with its drawing source and record profile, dimensions in millimetres, side, direction and input mode. Flag an existing output on rerun to prevent duplicates. Replacement behavior and downstream BIM properties are open.

## 4. Geometry and coverage

- Work in WCS, with stations measured in horizontal metres from the stored start. Keep selected 2D line and bulge geometry and 3D polyline grade vertices. Reject unsupported or degenerate geometry with a per-source reason.
- A profile outline uses lateral and vertical offsets from its anchor. For a plan tangent (tx, ty), left is (-ty, tx). Mirror the lateral placement for right and preserve the vertical axis and outline winding.
- At a corner, use the unit tangent bisector as the section plane normal. Scale lateral offsets by the secant of half the turn angle so the two straight legs meet at their offset intersection. Interpolate the scaled normals at intermediate surface cuts on straight legs. Reject reversals where the bisector is undefined.
- Include source vertices and grade events. Adapt arc spacing to angular limits and chord error. Use the plan-point and elevation-query approach in `Solids_From_Polylines` as a reference. Kerb-specific spacing and final error limits remain open. Implementation thresholds are provisional until the pilot.
- In Surface mode, check continuous source-line coverage, including holes and boundary crossings, before generation. The adapter handles visible TIN faces and grid cells. Volume surfaces are reported as unverified. Treat exact source endpoints on mesh edges as existing cuts and preserve distinct crossings around holes. Point sampling alone does not establish continuous coverage. If direct coverage or explicitly enabled recovery cannot be established, exclude that path. In Spatial mode there is no surface coverage check.
- For a straight path crossing a border and a mesh edge on the same supporting line, intersection parameters can round to adjacent double values. Deduplicate only when the two edges are collinear and the path crosses them transversely. Preserve distinct crossings. If their midpoint cannot be represented, reject the interval. After coverage checks, coalesce redundant interior cuts within 0.0000001 m in chainage, plan and elevation. Always retain source vertices and their section orientation.
- In `KERBSCHECK`, a disabled recovery option or missing elevation can trigger a separate full-path preview with both options on at the chosen limit. The primary result stays unchanged. Report measured distances beyond the limit only as diagnostics. The preview supplies no path to generation.
- Optional recovery uses the parity of extracted loops to distinguish exterior intervals from nested holes. The two options default off and share a configurable 1–50 mm horizontal limit. Only Z changes. Project onto finite plan borders, clamping to segment endpoints. In a region missing visible faces without a hole loop, search visible face edges. A missing point elevation inside a face uses a nearby border. Only a point-not-on-entity failure can trigger a retry. Keep all other API errors, nonfinite Z, unverified faces, multiple nearby border loops and tied references with conflicting Z as failures.
- Verify the projected Z against visible TIN or grid geometry within 1 mm. If an exact rim lookup fails, try a point up to 0.1 mm towards the adjacent face centroid, checking containment, border parity and actual distance again. Bound each uncovered chord using the greater endpoint distance to a finite edge within one convex face, or to a verified point on the face. Add arc sagitta and subdivide until inside the limit with chord length at most 250 mm. Retain elevation refinement, depth and station limits. Report recovery kinds and the largest sampled offset, keeping original XY and reference XYZ out of the usage log. Require individual approval even if only an interval midpoint used recovery.
- Carry enough plan geometry through preview and output for the selected side to be visible. Check that each ruled span advances across both section planes at the lateral edges of the profile. Reject a folded side during review and recheck it before native lofting.

### Side review

Optional centreline matching uses selected lightweight polylines and simple 3D polylines in plan. Guides can be closed. The initial kerb set takes precedence. Collect guide failures by handle and track only accepted guides and their 3D vertices. Keep excluded kerb rows in source order, with plan geometry where available. The surface checker stays independent of guides.

Build spatial indexes for guide chords and visible kerb chords. Test crossings and touches along entire chords. Split at finite perpendicular projection limits and offset thresholds, adding samples at up to 1 m spacing with at least five intervals per path. Match within 35° of parallel in either direction, allowing shared vertices at bends. The offset band starts at the entered minimum, with an editable upper limit initially three times that minimum. Allow 2 mm for the two chord approximations. Block sight through another kerb. The sign of the cross product of the kerb tangent with the vector from the guide foot to the kerb selects the physical side. Count support once per interval by plan length. Require at least 70% support, with no opposite vote, crossing or aligned guide below the minimum. These last three cases stay flagged for individual approval after manual placement. The review can undo the initial suggestions together. These thresholds are pilot heuristics. Check real junctions, elevated roads and medians on the host.

The plan uses XY chords from the prepared stations in source order. Sample a road stroke at intervals up to 35% of its radius. At each sample cast 72 equally spaced rays, stopping at the first visible path on each ray, including already assigned and skipped paths. Use hits within 30 degrees of the local normal to place the block away from the road. Ignore glancing hits and coincident ties. Suppress a path for the stroke if it receives conflicting votes or the stroke crosses it. Short segments can fall between rays. These are suggestions for visual review, with no inference of road topology or grade separation.

The review retains the initial match independently of the current placement. Inspect focuses a plan hit without changing it. Pick in CAD resolves the selected entity by handle in the original drawing. Both can focus approved or skipped rows. A manual change affects one complete source, reopens approval and repeats the clearance check. Record the placement source, physical side, review status and direction in undo history. Restore CL reads the original match in plan order. Reversal translates both labels together. Generation takes only approved paths with a side and a clear section.

A direct pick projects onto the closest chord and uses the sign of its cross product. Ambiguous ties across paths select neither. Within 2 mm of the supporting line, focus the path without assigning a side. Convert the plan side to the reviewed direction for clearance, drawing preview and output. Validate each change, keep recovered elevations and centreline warnings out of batch approval and keep approval separate from generation.

### Parametric precast block

Use the nominal road edge as the origin. The [operator guide](OPERATOR-GUIDE.md#project-sections) lists the four project details, the two size pairs for F, and the assumptions pending review. All dimensions enter the editor in millimetres and convert to metres for section placement. The precast outline excludes bedding, haunching, foundation and adjoining pavement.

- **B and D** enforce W = b + Wt. For B, the top tangent is at (b, Hu) and the circle centre is (b, Hu − R1). Solve for the tangent from the road edge to the circle before rounding the projected corner. The editor requires R1 ≤ b and R1 < Hu. For D the projected corner is (b, Hu). Its default b is 50 mm and Wt is 100 mm. The front radius is an estimate. In both profiles the back is square by default.
- **F** fixes Hu at zero. The alternate size loads paired width and depth values. B, D and F allow zero corner radii and reject fillets that exceed the available edge lengths.
- **J1** joins two tangent arcs at a common slope, with horizontal tangents at road level and the upper flat. For S = R1 + R2, the horizontal run is √(Hu × (2S − Hu)). Each end flat takes half the remaining width. Reject a rise above S or a run wider than W.
- Sample curved faces to 0.05 mm chord error before lofting. Section preview, review and output use the same point sequence.

## 5. Implementation and host verification

The [implementation plan](IMPLEMENTATION-PLAN.md) defines file ownership, shared contracts and the agent handoffs. Keep selection and Autodesk objects within the command and transaction scope. Use value data for sampling and profile placement. Validate each source independently. Commit the output and its provenance in one transaction per source and continue after an independent source fails. Report preparation progress and check for cancellation as mesh elements and paths are processed. Record fixed diagnostic codes and non-coordinate run data in a local usage log. An opt-in records source and prepared geometry in a shared local frame, using a random plan rotation and relative elevations. Keep the transformation parameters in memory for the run.

Run `KERBS` in Civil 3D 2025 on Windows with a representative DWG. Verify a flat straight run against section area times length, a graded arc against section cuts, and a 3D corridor export against its vertices. Check both sides, slope changes, a surface hole shorter than nominal spacing, surface boundaries, cancellation, a mixed-success batch, rerun detection and large drawing coordinates.

## 6. Decision register

| ID | Decision or open item |
|---|---|
| A1 | User-selected 2D polylines with Z sampled at the path XY, or user-selected 3D polylines supplying XYZ. |
| A2 | One editable B, D, F or J1 block per run. Confirm the section interpretations in the operator guide. |
| A3 | Upright world-Z sections. Continuous path coverage in Surface mode. Superelevation tilt deferred. |
| A4 | Independent native 3D solids for BIM visualization. |
| B1 | Civil 3D 2025 with matching assemblies, metre-based drawing, user-selected surface in 2D mode, per-source exclusion on insufficient coverage or elevation failure. |
| B2 | Refer to `Solids_From_Polylines` for station and surface elevation logic. Confirm spacing, tolerances and allowable facets during the pilot. |
| B3 | Choose the side with immediate drawing feedback before generation. |
| B4 | Closed loops, dropped kerbs and transitions are deferred. |
| C1 | A single native solid per source is the initial implementation choice. Confirm segmentation needs after host trials. |
| C2 | Output layer conventions, BIM properties, exchange format and replacement ownership are open. |
| C3 | Representative drawing sizes, benchmark targets and production handoff requirements are open. |
