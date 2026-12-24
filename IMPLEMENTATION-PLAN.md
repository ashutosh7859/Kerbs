# Kerbs implementation plan

## Scope

Implement the agreed workflow for Civil 3D 2025 in metre-based drawings. The user chooses 2D polylines and a reference surface or 3D polylines with their own XYZ, then configures a B, D, F or J1 profile for the run. Show direction and side in a live drawing preview while the operator works through the batch. Use the batch line prep workflow in the pinned [reference project](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/README.md#L52) for navigation, zoom and assignment patterns. Generate independent native solids from approved paths, isolating and reporting failures per path. The section editor supplies project defaults and validates custom block dimensions. Output covers the precast block. Straight legs meet at mitred corners. Closed loops, dropped kerbs, profile transitions and crossfall tilt are deferred.

## Work packages

The integration agent owns the contracts, profile editor integration, command wiring, persistent direction markers, documentation and verification. Each package reads this scope, its own row and the listed dependencies.

| Package | Files owned | Read | Deliver and verify |
|---|---|---|---|
| Geometry | PathGeometry.cs, SectionGeometry.cs | KerbContracts.cs, design §4, pinned marking engine station logic | Plan stations, tangents and upright sections. Check arc signs, grade breaks, side flips and mitred corners. |
| Civil input | CivilInput.cs, CivilLayerSelection.cs, KerbLayerDialog.cs, LayerSelection.cs, CivilCentrelines.cs, CivilSurfaceInput.cs, SurfaceCoverage.cs, SurfaceRecoverySampler.cs, SpatialIndex.cs | KerbContracts.cs, design §4–5, pinned surface lookup | Select, validate and snapshot inputs. Prove coverage or exclude the whole 2D path with a location and reason. Keep 3D mode independent of the surface. |
| Review | KerbReview.cs, KerbReviewDialog.cs, KerbReviewPlan.cs, KerbReviewState.cs, KerbSidePlan.cs, CentrelineMatcher.cs | KerbContracts.cs, design §5 review steps | Interactive side selection with direction, side and profile preview where available. Support direction reversal, a dedicated marker layer, direct side changes, focused zoom, bulk defaults that preserve existing assignments, and approval or skipping as the operator advances through the batch. Clear transient graphics on every exit. |
| Section editor | KerbProfiles.cs, KerbProfileDialog.cs | KerbContracts.cs, design §4 | Build the four project profiles, validate dimensions, and preview the block at the road edge. |
| Native output | KerbOutput.cs | KerbContracts.cs, design §3 and §5 output steps | Construct native solids and validate them per source. Keep reruns safe and roll back failed rows. |

Agents work in disjoint files and do not change shared contracts without coordinating with the integration agent. Finish with file names, checks run, observed outcomes and open dependencies. The integration agent checks command flow, build and the combined diff before publication.

## Verification

Run the host-independent regression checks with .NET 8. They exercise B, D, both F sizes and J1, including mirrored placement, radii, edited dimensions and invalid combinations. They also cover TIN-edge arc endpoints in both directions, narrow coverage gaps, square returns with tangent arcs and nearby surface cuts, inside section folds, redaction of diagnostic reasons, and preservation of shape and spacing in the optional local log geometry.

```sh
dotnet run --project RegressionChecks/RegressionChecks.csproj -c Release
```

Verify the defaults, valid custom dimensions, rejected geometry and left/right section placement for each profile. On Windows, compile with the Civil 3D 2025 references and exercise 2D surface coverage, 3D corridor exports, preview flips, direction reversal, marker layer cleanup, cancellation, positive solid volume and a mixed-success batch. Confirm pilot sampling tolerances, rerun replacement and downstream BIM requirements before accepting production output.

The .NET 8 release build compiled using Civil 3D 2025 managed references. Build validation used reference assemblies on Linux. Host-independent checks exercised stationing, arcs, side placement, direction reversal, TIN and grid crossings, coincident edges, narrow holes, survey coordinates and the original three parametric profiles. The native Civil 3D tests above remain open.

The Windows pilot also needs to verify that Esc can interrupt surface preparation and existing outputs are flagged before review. Paint a street with both source directions, compare the plan triangles to the CAD footprint, check wheel zoom and pan, cancel a stroke with Esc, undo a batch approval and verify edge elevations still require individual approval. Check that switching documents or modifying a tracked input prevents stale output. Use the [operator guide](OPERATOR-GUIDE.md#share-pilot-feedback) to collect run logs with the optional local geometry when relevant.

### Centreline and surface verification

The .NET 8 checks also exercise guide reversal, widening, split guides, obstructed views, roundabouts, short conflicting overlaps, crossings, minimum offsets and length weighting. Surface cases include narrow and over-limit holes, TIN and grid grades, missing mesh, missing host elevations, rim retries, disagreements, finite corners, competing borders and manual approval. The release build uses the Civil 3D 2025 references on Linux.

On Windows in Civil 3D 2025, verify these cases before production use.

1. Select kerbs and one or more centrelines in each mode. Include a guide in the kerb preselection, a curved widening, a split street, a junction and a 3D guide. Verify the overlapping pick stays a kerb and appears in the CL issue list. Verify accepted guides are dashed and tracked for edits. Check side triangles against the CAD footprint and undo the suggestions.
2. Compare strict and recovery runs in `KERBSCHECK` and `KERBS` on the same corridor. Check both named and picked surfaces. Vary the horizontal limit, inspect reported reference XYZ on the actual surface, and check short gaps, long paths near a rim, missing faces, grade breaks and over-limit exclusions.
3. Verify that **Check CL** and **Check Z** stay out of **Approve ready** after a bulk default, flip or reversal. Check individual approval, cancellation, solid elevations and the coordinate-free usage log.
4. Inspect a suggested, approved and skipped kerb in turn. Use **Pick in CAD** on overlapping kerbs, an unrelated entity, and Esc. Check that inspection preserves the side, approval and undo history. Correct a side with the buttons and a plan click. Reverse it, restore the CL suggestion and undo. Verify the plan and CAD preview agree, neighbouring approvals remain intact and generation uses only reapproved corrections.

### Recovery preview verification

Compare the strict baseline and read-only recovery preview on a fixed selection. Check the candidate count against a second run on those failures with Exterior and Gaps enabled at the same limit. Confirm the selection buttons preserve object identity. Check an over-limit reference, an early small gap followed by a wider one and a split surface border. The .NET 8 checks include collinear duplicates and distinct boundaries separated by one representable double. Windows checks on the actual drawing remain open.

### Layer selection verification

The .NET 8 checks cover layer name matching, isolated picks, overlapping lines, no-preview rows, exclusion groups, restoration and undo. In Civil 3D 2025 on Windows, verify both commands print Kerbs 1.2 and the same DLL location. Select layers separately for kerbs and guides, search with hidden checks, zoom to a row, remove one line and use a crossing window across several layers. Check Esc, undo, retained counts, closed guide support, overlapping roles, direct picks, preselection and untouched layer settings.

### Full selection and guide corrections on Windows

Compare Manual and Centrelines with the same selection, including surface failures and an existing solid. Verify the original count and order, dashed exclusions, reasons and generation guards. Try an all-excluded batch. Pick two valid guides and a malformed one by layer and by hand. Test replacement, cancelled replacement, continuation, reselection, and Manual with every guide invalid. Verify only accepted guides affect matching.
