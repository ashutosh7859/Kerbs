# Kerbs | Technical design for review

**Draft 0.1 · 21 December 2026 · Not approved for implementation**

## 1. Decision to make

Can we deliver independent BIM solids from the three sets of directed 2D paths, or must the kerbs rebuild with the corridor? For a snapshot deliverable, prefer direct construction from explicit, upright sections. If dynamic corridor ownership is required, revisit that choice before developing a solid builder. Neither the construction method nor the accuracy limits have been demonstrated in Civil 3D.

**Confirmed workflow:** select paths and a finished surface → validate elevations → exclude and report the whole source on any sampling failure → review direction, side and section → generate solids for approved rows. Do not modify the roads. Proposed default: retain every source unchanged, including successes.

**Critical dependency:** validation before assignment works only if the sampled line is independent of type and side. If the surface contact is offset, first preflight the source, then validate the actual contact after assignment. A change of side or type must then invalidate elevations as well as preview. Decide whether the initial source itself must also have coverage.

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

## 3. Options

Qualitative expectations, not benchmarks. Compare on the same test drawing before committing.

| Method | Accuracy and reliability | Performance and model size | Maintenance |
|---|---|---|---|
| Corridor targets, profiles and assemblies; extract solids | Native design control if targets and assembly match the datum; frequency, corners and gaps still need checks | Setup and rebuild cost; additional baselines and regions | Best for design changes if the road team owns the corridor |
| Explicit section stations and ruled spans | Controls orientation and correspondence; joins, seams and kernel validity need proof | Cost scales with sections and faces; independent solids | Preferred for snapshots; requires provenance and rerun rules |
| Single native sweep on a draped path | Compact on smooth runs; frame rotation, grade breaks and tight turns may change the intended section | Potentially fewer operations and objects | Accept only if section cuts prove equivalence |
| Closed triangulated shell converted to solid | Predictable facets; non-manifold edges, conversion failure and excessive faces are risks | Higher face count and export cost | Candidate fallback only if native solid and tolerance checks pass |

A feature line can expose a draped reference for editing but does not itself produce the kerb. Avoid persistent intermediate objects unless requested.

## 4. Geometry contract proposed for review

- Work in WCS, station by **horizontal** length from the stored first vertex, including the closing segment once. Transform object coordinates before evaluation. Initially accept horizontal lightweight line/bulge polylines; flag other entities rather than silently flattening. Ignore constant source Z for road levels only by agreement.
- Define each versioned profile by units, closed ordered outline, identified surface contact, positive lateral direction into the kerb, vertical offsets, and any curved edges. Confirm whether bedding or backing is separate. Validate area, winding, closure and intersections. Convert once to drawing units; stop on unknown scale.
- For unit plan tangent (tx,ty), left is (-ty,tx), right its negative. Facing east, left is north. With contact on the path, place each section point at path XY plus its signed lateral offset along the chosen normal, and road Z plus its vertical offset. Mirror laterally, never upside down; correct winding. Proposed vertical axis is world Z, not the 3D path normal. This preserves vertical upstand, not slope-normal thickness. A crossfall-following section needs a second slope definition.
- Keep endpoints, vertices, tangencies, grade events and seam mandatory. On straight runs within one planar TIN face, linear Z is exact. Intersect original lines/arcs with visible triangle edges and coverage boundaries, sort by station, and classify every intervening interval, including holes. Handle edge-coincident runs and vertex hits explicitly. Query mandatory points and interval interiors; never merge away a gap. If the host cannot establish continuous coverage, report unverified rather than claiming point samples prove it.
- For arcs, constrain plan sagitta using the largest swept radius R: R × (1 − cos(Δθ/2)) ≤ allowed plan error. Also cap angle and station spacing. Inside one TIN plane, elevation interpolation error is bounded by plane gradient magnitude times contact-arc sagitta. Refine against vertical tolerance as well; use independent intermediate checks. Tight inside offsets reaching the centre or causing folds require review. Stop and report if limits cannot be met within resource or kernel constraints.
- Keep separate budgets for plan, elevation, profile approximation and final solid deviation; reserve error for construction. Numerical coincidence and minimum viable edge thresholds are not accuracy allowances. Calibrate in drawing units on survey-scale coordinates; construct near a local origin and verify after placement.
- At discontinuous tangents use incoming/outgoing frames. Test shared bisector mitres with a limit on extension and footprint intersections. Reject reversals, excessive mitres and unresolved junctions rather than rounding or bridging. Closed loops need a matching seam, not end caps. Treat separate sources independently; flag near gaps and overlapping footprints. Do not infer a taper between types.

## 5. Architecture and operator flow

Use the existing [.NET 8 Windows project](./Kerbs.csproj) subject to host compatibility. Keep Autodesk objects in document-bound command/transaction scope; pass immutable values to the geometry core.

1. **Drawing adapter:** select one surface and multiple sources. Snapshot document identity, handles, layer, ordered geometry, units and surface revision evidence. Deduplicate selections. Check malformed segments, self-crossings, coincident lines/arcs and duplicates including reversed paths and shifted loop starts. Use bounding boxes before exact tests. Distinguish a shared endpoint from overlap.
2. **Surface adapter and station planner:** produce stations, tangents, elevations and coverage evidence under §4. Any failed required query excludes the entire path, even if later points succeed. No extrapolation, splitting around gaps or substitution. Keep excluded rows in a separate navigable report.
3. **Batch controller:** one row per handle with layer, length, closure, type, side, inclusion, status and reason. Filter by source set or layer. Apply bulk assignments to selected rows with explicit protection for overrides. Never assume left means outside a loop. Require both assignments before Ready.
4. **Modeless review:** select/highlight, zoom, previous/next and next failure. Draw transient tangent arrows and a distinct side tick, footprint and representative section cuts from the same station data as generation. Label the seam. Clear graphics on close, cancellation or document switch. Revalidate affected rows on edits; block stale generation. Recheck surface and source before writing, resampling if revision tracking is unreliable.
5. **Solid adapter:** test ruled construction between corresponding sections, cap open ends and check joins. Compare against a controlled shell if needed. Avoid assuming that repeated Boolean unions are reliable. Check native solid type, nonzero positive volume, expected extents, section cuts and seam continuity. No mesh-only success. Roll back all pieces of a failed source; continue independent rows. Propose cancellation between rows with completed rows retained.
6. **BIM writer and report:** commit geometry and identifying data together. Record source, surface, type/version, side, settings and output handles. Report counts and per-source stage, reason, station/XY when available, and fallback used. Detect prior outputs before reruns; default to flagging rather than overwriting or duplicating.

## 6. Bounded work packages

D0 is complete. D1 is in progress. D1 is discussion and documentation only. **No implementation without a separate go-ahead.** Each later row is a separate work session; stop at its exit check.

| ID | Read only | Activity → exit evidence |
|---|---|---|
| D0 | Brief and targeted reference files | Record findings, options and unknowns → this draft |
| D1 | §7 and supplied examples | Resolve decisions in rounds → user-reviewed contract and acceptance values |
| P1 | Approved datum, host and output decisions; §3 | Windows feasibility test on straight, graded arc, corner and loop → measured cuts, valid solid and chosen builder |
| P2 | §4 and profile examples | Isolate path/profile math → direction, reversal, radius, seam and duplicate tests |
| P3 | §4 coverage rules and reference terrain helper | Implement surface adapter → known plane, breakline, hidden hole, edge and outside tests; measure query cost |
| P4 | P1 choice and P2/P3 value contracts | Build and validate solids → independent section checks, junctions, rollback and failure cases |
| P5 | §5 steps 1–4 and reference dialog events | Review interface → bulk/override, graphics cleanup, exclusions and stale-state walkthrough |
| P6 | §5 steps 5–6 and BIM decisions | Integrate output → rerun, cancellation, undo, metadata and export checks |
| P7 | Acceptance matrix and representative DWG | Pilot all three types → measured error, runtime, file growth, failure report and user sign-off |

**Context budget:** keep one short handoff per package: decision IDs and values, changed interfaces, fixture IDs, measured result, blockers and next task. Start the next session with that handoff and the indicated section, not the full chat, DWG dump or reference repository. Store detailed logs separately. Reopen only decisions affected by new evidence.

**Acceptance examples:** a flat straight run must have volume equal to section area × plan length within agreed tolerance. Reversing a path and swapping side must preserve physical geometry. A gap shorter than nominal spacing must still exclude the entire source. Check inner and outer edges on both arc signs, a sloping plane, grade break, acute bend, closed island and large coordinates. Test a mixed batch with one failed row and no orphan geometry. Benchmark on agreed hardware and drawing size; Linux build success alone cannot validate Civil 3D.

## 7. Open decision register

All entries are open. Record answers here before finalising; suggested defaults are not commitments.

| ID | Question | Proposed starting point |
|---|---|---|
| A1 | What does each line represent, and where is road Z taken? | Mark plan reference and surface contact separately on each section. |
| A2 | What are the three profiles, units, radii, upstands and included components? | Supply dimensioned sketches or DWG sections; identify any variable height. |
| A3 | Vertical, crossfall-following or normal to 3D grade? Where must coverage exist? | Upright; continuous contact-line coverage, not full footprint unless specified. |
| A4 | Static BIM issue or live corridor dependency? | Independent native solids with controlled reruns. |
| B1 | Civil 3D release, drawing units, surface class, references and source entity types? | One resolved finished TIN; confirm data shortcuts, boundaries and rebuild behaviour. |
| B2 | Maximum XY, Z, section and volume errors? Are facets acceptable? | Use project BIM specification; no inherited marking tolerances. |
| B3 | How are sets identified, and is side encoded? | Layer suggestions if unambiguous; explicit review and overrides. |
| B4 | Required corners, loops, dropped kerbs, transitions, gap and overlap policy? | Flag ambiguous cases; agree examples and mitre limits. |
| C1 | One solid per path, per construction length, or multiple pieces? | Prefer one per path if reliable; agree fallback segmentation. |
| C2 | Output layers, materials, property sets, exchange format and rerun ownership? | Confirm downstream viewer and required identifiers before choosing storage. |
| C3 | Typical and largest batches, runtime target, undo, reporting and saved rules? | Supply representative DWG and expected results; agree pilot thresholds. |

Review A first because it changes the sampling and modelling strategy. Then settle B against examples and C against the BIM delivery requirements. Distinguish user decisions from feasibility questions that only P1 can answer.
