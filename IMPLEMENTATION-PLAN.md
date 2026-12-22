# Kerbs implementation plan

## Scope

Implement the agreed workflow for Civil 3D 2025 in metre-based drawings. The user chooses 2D polylines and a reference surface or 3D polylines with their own XYZ, then configures a B, D, F or J1 profile for the run. Show direction and side in a live drawing preview while the operator works through the batch. Use the batch line prep workflow in the pinned [reference project](https://github.com/ashutosh7859/Solids_From_Polylines/blob/a597bd92fb10fd096bb23ae97607cd28308755cc/README.md#L52) for navigation, zoom and assignment patterns. Generate independent native solids from approved paths, isolating and reporting failures per path. The section editor supplies project defaults and validates custom block dimensions. Output covers the precast block. Sharp corners, closed loops, dropped kerbs, profile transitions and crossfall tilt are deferred.

## Work packages

The integration agent owns the contracts, profile editor integration, command wiring, persistent direction markers, documentation and verification. Each package reads this scope, its own row and the listed dependencies.

| Package | Files owned | Read | Deliver and verify |
|---|---|---|---|
| Geometry | PathGeometry.cs, SectionGeometry.cs | KerbContracts.cs, design §4, pinned marking engine station logic | Plan stations, tangents and upright sections. Check arc signs, grade breaks, side flips and unsupported corners. |
| Civil input | CivilInput.cs, SurfaceCoverage.cs | KerbContracts.cs, design §4–5, pinned surface lookup | Select, validate and snapshot inputs. Prove coverage or exclude the whole 2D path with a location and reason. Keep 3D mode independent of the surface. |
| Review | KerbReview.cs | KerbContracts.cs, design §5 review steps | Interactive side selection with direction, side and profile preview where available. Support direction reversal, a dedicated marker layer, direct side changes, focused zoom, bulk defaults that preserve existing assignments, and approval or skipping as the operator advances through the batch. Clear transient graphics on every exit. |
| Section editor | KerbProfiles.cs, KerbProfileDialog.cs | KerbContracts.cs, design §4 | Build the four project profiles, validate dimensions, and preview the block at the road edge. |
| Native output | KerbOutput.cs | KerbContracts.cs, design §3 and §5 output steps | Construct native solids and validate them per source. Keep reruns safe and roll back failed rows. |

Agents work in disjoint files and do not change shared contracts without coordinating with the integration agent. Finish with file names, checks run, observed outcomes and open dependencies. The integration agent checks command flow, build and the combined diff before publication.

## Verification

Run the host-independent regression checks with .NET 8. They exercise B, D, both F sizes and J1, including mirrored placement, radii, edited dimensions and invalid combinations. They also cover TIN-edge arc endpoints in both directions, narrow coverage gaps, inside section folds, redaction of diagnostic reasons, and preservation of shape and spacing in the optional local log geometry.

```sh
dotnet run --project RegressionChecks/RegressionChecks.csproj -c Release
```

Verify the defaults, valid custom dimensions, rejected geometry and left/right section placement for each profile. On Windows, compile with the Civil 3D 2025 references and exercise 2D surface coverage, 3D corridor exports, preview flips, direction reversal, marker layer cleanup, cancellation, positive solid volume and a mixed-success batch. Confirm pilot sampling tolerances, rerun replacement and downstream BIM requirements before accepting production output.

The .NET 8 release build compiled using Civil 3D 2025 managed references. Build validation used reference assemblies on Linux. Host-independent checks exercised stationing, arcs, side placement, direction reversal, TIN and grid crossings, coincident edges, narrow holes, survey coordinates and the original three parametric profiles. The native Civil 3D tests above remain open.

The Windows pilot also needs to verify that Esc can interrupt surface preparation, existing outputs are flagged before review, and Esc in the Bulk picker preserves prior approvals. Use the [operator guide](OPERATOR-GUIDE.md#share-pilot-feedback) to collect run logs with the optional local geometry when relevant.
