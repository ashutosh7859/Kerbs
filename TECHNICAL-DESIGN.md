# Kerbs technical design

## 1. Agreed workflow

Kerbs targets Civil 3D 2025 and uses a metre-based drawing without a unit prompt. The operator selects an Upstand, Flush, or Rolled profile, sets its dimensions, and selects the input polylines.

- **Surface mode** takes plan coordinates from the selected 2D polylines and elevations at those coordinates from a user-selected Civil 3D surface. Exclude and report the entire source if coverage cannot be established anywhere along it or a required elevation fails. Continue with the other sources.
- **Spatial mode** takes XYZ directly from the selected 3D polylines, including lines exported from a corridor. Preserve exported vertices and interpolate along their segments as needed. Fidelity depends on the export capturing the relevant bends and grades.
- Show path direction and an interactive left/right preview in the drawing. The operator can flip sides in place, zoom to a focused path, and approve or skip paths while stepping through the batch. A bulk default fills unassigned sides while preserving individual choices. The operator can reverse a path within the review, which updates the arrows and clears its approval. Optional persistent markers go on a dedicated non-plotting layer so they can be erased together.
- Generate independent native 3D solids for BIM visualization. Keep the source polylines, surface, road and corridor unchanged.

The first version keeps sections upright in world Z. Superelevation-driven tilt and pavement overlap adjustments are deferred, along with automatic handling of sharp corners, closed loops, dropped kerbs and transitions.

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
- Include source vertices and grade events. Adapt arc spacing to angular limits and chord error. Use the plan-point and elevation-query approach in `Solids_From_Polylines` as a reference. Kerb-specific spacing and final error limits remain open. Implementation thresholds are provisional until the pilot.
- In Surface mode, check continuous source-line coverage, including holes and boundary crossings, before generation. The adapter handles visible TIN faces and grid cells. Volume surfaces are reported as unverified. Treat exact source endpoints on mesh edges as existing cuts and preserve distinct crossings around holes. Point sampling alone does not establish continuous coverage. If coverage cannot be proven for the chosen surface type or any required query fails, exclude that path. In Spatial mode there is no surface coverage check.
- Carry enough plan geometry through preview and output for the selected side to be visible. Check that each ruled span advances across both section planes at the lateral edges of the profile. Reject a folded side during review and recheck it before native lofting.

### Parametric precast block

The supplied TR-514 sketches use the nominal road edge as the section origin. The editor shows the block outline and datum with dimensions in millimetres. The sketch dimensions for haunch, bedding and foundation are outside the model scope. Widths are nominal before rounding and depth is measured below the road edge.

| Type | Editable block dimensions | Starter values in mm |
|---|---|---|
| Upstand | Block width W, batter setback b, top width Wt, upstand Hu/H, depth D, front radius R1, rear radius R2 | W 150, b 25, Wt 125, Hu/H 150, D 150, R1 10, R2 10 |
| Flush | Width W, depth D, road-side radius R1, rear radius R2. Hu is fixed at zero. | W 150, D 150, R1 8, R2 8 |
| Rolled | Width W, rise Hu, depth D, lower radius R1, upper radius R2 | W 300, Hu 75, D 150, R1 200, R2 200 |

The upstand fields enforce W = b + Wt and link H with Hu because the reference sketch shows both between the road edge and the top of the block. Upstand and flush allow zero-radius corners, and their fillets must fit the adjacent faces. The rolled profile uses two oppositely curved tangent arcs and splits any spare width into level ends. The section rounds are sampled to 0.05 mm chord error before lofting. The numeric defaults are provisional since the sketches provide no values.

## 5. Implementation and host verification

The [implementation plan](IMPLEMENTATION-PLAN.md) defines file ownership, shared contracts and the agent handoffs. Keep selection and Autodesk objects within the command and transaction scope. Use value data for sampling and profile placement. Validate each source independently. Commit the output and its provenance in one transaction per source and continue after an independent source fails. Report preparation progress and check for cancellation as mesh elements and paths are processed. Record fixed diagnostic codes and non-coordinate run data in a local usage log. An opt-in records source and prepared geometry in a shared local frame, using a random plan rotation and relative elevations. Keep the transformation parameters in memory for the run.

Run `KERBS` in Civil 3D 2025 on Windows with a representative DWG. Verify a flat straight run against section area times length, a graded arc against section cuts, and a 3D corridor export against its vertices. Check both sides, slope changes, a surface hole shorter than nominal spacing, surface boundaries, cancellation, a mixed-success batch, rerun detection and large drawing coordinates.

## 6. Decision register

| ID | Decision or open item |
|---|---|
| A1 | User-selected 2D polylines with Z sampled at the path XY, or user-selected 3D polylines supplying XYZ. |
| A2 | One editable Upstand, Flush, or Rolled precast block per run. Confirm the provisional defaults against project details. |
| A3 | Upright world-Z sections. Continuous path coverage in Surface mode. Superelevation tilt deferred. |
| A4 | Independent native 3D solids for BIM visualization. |
| B1 | Civil 3D 2025 with matching assemblies, metre-based drawing, user-selected surface in 2D mode, per-source exclusion on insufficient coverage or elevation failure. |
| B2 | Refer to `Solids_From_Polylines` for station and surface elevation logic. Confirm spacing, tolerances and allowable facets during the pilot. |
| B3 | Choose the side with immediate drawing feedback before generation. |
| B4 | Sharp corners, closed loops, dropped kerbs and transitions are deferred. |
| C1 | A single native solid per source is the initial implementation choice. Confirm segmentation needs after host trials. |
| C2 | Output layer conventions, BIM properties, exchange format and replacement ownership are open. |
| C3 | Representative drawing sizes, benchmark targets and production handoff requirements are open. |
