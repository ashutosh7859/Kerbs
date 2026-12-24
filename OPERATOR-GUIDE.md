# Kerbs operator guide

`KERBS` creates one independent native 3D solid for the precast kerb block on each approved polyline. The PCC haunch, mortar bed, and foundation are outside the output scope. Use Civil 3D 2025 and a metre-based drawing. See the [README](README.md#build-and-load) for build and installation.

Straight legs meet at a mitre, including at 90° turns. The source polyline stays unchanged. Check the preview for long mitres at tight turns. If the kerb folds on the inside, check the available leg length against the kerb width. Paths that double back on themselves are rejected.

## Surface gaps and edges

Start with `KERBSCHECK`. Leave both boxes off for a strict baseline and set the preview distance. The checker compares the failed coverage checks with recovery on the same surface in one run. Both `KERBSCHECK` and `KERBS` use the same surface picker. The two options start off and apply independently.

- **Exterior** covers kerbs that stray beyond the corridor surface, such as curves outside a straight boundary chord.
- **Gaps** covers interior holes, gaps in visible faces and missing point elevations near a border.
- **Maximum horizontal distance (mm)** applies to both options. Enter 1–50 mm. The initial 50 mm is the pilot ceiling inherited from the outer-edge option. Choose a smaller value if the project requires it. This limit measures plan distance to the surface reference. The centreline offset and the project's vertical tolerances are separate.

Kerbs keeps the source XY. For a gap, it projects onto the nearest finite border in plan, using a perpendicular where possible or the nearest endpoint at a corner. A missing face without a hole loop uses the nearest visible mesh edge. If Civil 3D cannot return Z on the exact rim, Kerbs can try up to 0.1 mm inside the adjacent face, still within the limit. The reference Z must agree with the visible face or grid within 1 mm. If any interval cannot be verified, the whole source stays excluded.

**Check Z** means at least one part of the path used this option. The report gives the reason, the largest sampled distance, the kerb XY and the corresponding surface XYZ. Check the actual road level there and along the recovered stretch. A short horizontal offset can cross a grade break or pick up a different road level. Inspect the surface, crossfall and any nearby steps. Use **Approve** individually or skip the source. If a corridor export has the intended levels, use **Spatial** mode.

### Reading a surface hole report

The reported XY marks the midpoint of the first interval rejected by the border check. **Tested interval** measures that stretch along the path between successive surface cuts. **Nearest border** is the shortest horizontal distance from that midpoint to an extracted boundary. A long interval can be very close to a border. Neither number measures the full size of a hole.

**Border conflict** means that the boundary loops indicate a hole while a visible face and the direct Civil 3D elevation agree at the midpoint within 1 mm. Strict mode excludes the path because a single elevation cannot establish coverage across that interval. With gap recovery on, the same distance and reference checks apply as for a hole. Compare the surface triangles and boundaries there. Use **Copy report** to copy the results, including reported XY coordinates. The local usage log records a reason code only.

### Check a selection without creating solids

Start `KERBSCHECK` and choose **Pick** or **Layers**, or preselect objects and choose **Use**. Choose the reference surface once. The first count shows the settings you chose. When one or both options are off, the **Recovery preview** checks eligible failures again with both options enabled at your limit. Each preview candidate must pass the whole path. If a sample exceeds the limit, the report gives the nearest border or mesh edge distance at that sample. This distance alone cannot establish usable Z.

**Select failed** selects all failures under the chosen settings. **Select candidates** selects just those failures that pass the recovery preview. **Select unresolved** selects the remaining failures when the report has both groups. The preview creates no solids and leaves the original results intact. When running `KERBS`, choose the same surface, enable the indicated options and enter the same distance. Check each recovered path in review. Coverage checks exclude section clearance and existing-solid checks.

## Run the command

1. Enter `KERBS` and choose an input mode.
   - **Surface** uses the XY of open, horizontal lightweight 2D polylines and takes elevations from a selected Civil 3D TIN or grid surface.
   - **Spatial** uses the XYZ of open, standard 3D polylines, including corridor exports.
2. Choose one kerb type for the batch. Edit its dimensions in **millimetres**, check the preview at the road-edge datum, and select **Use section**. **Reset defaults** restores the selected project detail. The heading shows overall width and height. Dimension marks update in millimetres as you edit. Radius leaders point to the curves and disappear for square corners.
3. Choose **Layers** for [selection by layer](#select-by-layer), **Pick** to select directly or **Use** to keep a preselection. Choose **Centrelines** to suggest sides, or press Enter for **Manual** to start with all sides unset.
4. For **Centrelines**, choose **Layers** or **Pick** independently to select the road centrelines. Enter the minimum offset from the centreline to the kerb in metres, then accept or edit the maximum search offset. See [Centreline placement](#centreline-placement).
5. In Surface mode, choose a TIN or grid by name and click **OK**, or choose **Pick in drawing**. Set any [surface recovery options](#surface-gaps-and-edges) before confirming. Press Esc to cancel preparation. The command reports exclusions by handle before review.
6. Check the triangles and [correct individual kerbs](#inspect-and-correct-one-kerb). Use **Approve ready** for the clear cases. Check the flagged cases individually before **Generate approved**.

## Select by layer

1. At the selection prompt in `KERBS` or `KERBSCHECK`, choose **Layers**. Search for a layer by name and check one or more rows. Search preserves checks, including those hidden by a new search. **Clear all** resets the selection. Counts cover compatible polylines in the current drawing space, including objects outside the view.
2. Select **Review selection**. The plan shows only your chosen layers. Click a blue line to exclude it. Click its grey dashed trace to restore it. Zoom with the wheel and pan with the middle mouse button.
3. For overlapping lines, use the handle and layer in the list. Select a row and click **Fit selected** to inspect it. Tick or clear the checkbox beside the handle. An asterisk means no preview is available. Keeping the row sends it through the usual input checks.
4. To exclude several objects at once, choose **Remove in CAD**. Pick objects or use a window or crossing selection and press Enter. Only matching objects from this set are excluded. Esc during the pick returns to the list. **Undo** restores the previous edit, including a whole window removal. **Restore all** brings back every object in the selected layers.
5. Check the remaining count and click **Keep**. For automatic placement, choose **Centrelines** and repeat with the road centreline layers. Your first selection stays assigned to kerbs. A second pick of the same object appears as a CL issue.

Layer selection reads visible top-level polylines on layers that are on and thawed. Surface mode and the checker use open horizontal lightweight polylines. Spatial mode uses open simple 3D polylines. Guides accept either type, including closed guides. Excluding objects changes only the current selection. Drawing entities and layer settings remain untouched.

## Centreline placement

Choose one or more horizontal lightweight 2D polylines or simple 3D polylines in either input mode. A closed centreline can guide an open kerb around a roundabout. Valid guides appear as dashed purple lines. Their drawing direction and Z do not affect placement. The minimum applies symmetrically. For a minimum of 4 m, the suggested search limit is 12 m. Increase it to cover wider flares or reduce it to avoid a neighbouring road.

When guides have problems, review the handles and reasons before entering offsets. **Replace problem CL** lets you pick replacement guides directly or by layer while keeping the valid ones. **Reselect all CL** replaces the guide selection. **Continue with … valid CL** skips the listed guides. Check junctions near skipped guides because a missing road can hide a conflict. **Manual** keeps all kerbs and clears the guides. If every guide failed, choose replacement or Manual. These choices leave the drawing unchanged.

Blocks point **away from the road** regardless of how the kerbs were drawn. Kerbs looks for roughly parallel guides with a clear view of the kerb. At least 70% of the path length must support one side. Conflicting sides, a centreline crossing or an aligned guide inside the minimum leave the whole path unset. A side road that ends short of the kerb and runs perpendicular to it does not determine its side. A kerb with too little support also stays unset.

Use **Next check** to inspect unresolved paths. **Check CL** requires individual approval even after setting a side. Shift-click beside the kerb to place the block or use the road brush. Check junctions, returns, medians and stacked roads carefully. The matcher only sees selected guides and eligible kerbs in plan. **Undo** can remove the initial suggestions as a group. No solid is created until you approve and generate.

## Project sections

The road edge is (0, 0). Positive offsets go into the block on the chosen side. All dimensions below are in mm. Overall height is the rise **Hu** plus the depth **D**. Enter the rise once in **Hu**. The former duplicate **H** field is omitted.

| Section | Width × height | Hu / D | Shape and controls |
| --- | --- | --- | --- |
| **B · Upstand** | 150 × 300 | 100 / 200 | 120 flat top to the R20 front tangent, 30 from the tangent to the road face. The rear is square. |
| **D · Flush** | 150 × 350 | 150 / 200 | The section dimensions show a raised face despite the title. The setback is 50 before rounding (Wt 100). Confirm the assumed R20 front. Rear corner is square. The 8.3% maximum applies to adjacent paving. |
| **F · Flush** | 200 × 400 or 150 × 300 | 0 / 400 or 0 / 300 | Square corners and a fixed zero rise. **Load F 150 × 300** loads the parenthesized pair. **Reset defaults** returns to 200 × 400. Both actions replace current edits. |
| **J1 · Rolled** | 400 × 150 | 50 / 100 | R620 lower curve at the road and R570 upper curve at the rear. The 341.32 roll is centred between two equal 29.34 flats by default. |

For B and D, **W** equals **b** plus **Wt**. Editing W or b updates Wt. Editing Wt updates W. Type B measures b to the start of the flat top. Type D measures b to the projected sharp corner before rounding. For B, D and F, **R1** and **R2** are the front and rear top radii. A zero radius gives a square corner. For J1, R1 and R2 are the lower and upper roll radii.

The dialog enables **Use section** only for valid outlines. See the [geometry rules](TECHNICAL-DESIGN.md#parametric-precast-block). The review message, usage log and solid metadata identify the selected type. The recorded dimensions distinguish the two F sizes and any custom edits.

## Batch review controls

### Inspect and correct one kerb

You can change any eligible kerb until you select **Generate approved**. A correction applies to the whole selected polyline. Other kerbs keep their sides and approval status.

1. Choose **Inspect** and click a kerb in the plan. Centreline runs start in this mode. Clicking only selects the kerb. For closely spaced or overlapping lines, use **Pick in CAD** to select the original polyline in the drawing, or double-click its list row. Press Esc during a CAD pick to return to the review.
2. Check the handle, current side and how it was assigned below the plan. Where available, the original centreline suggestion stays visible. Compare the triangles with the footprint in Civil 3D. **Fit path** and **Zoom CAD** help check a return or junction.
3. Use **Left**, **Right** or **Flip** below the plan. Left and right follow the current path direction. You can also Shift-click beside one kerb where its block belongs, or right-click to flip. Inspect the new footprint before approving.
4. **Clear side** removes the current choice. **Restore CL** reapplies just this kerb's original suggestion when available. It preserves the physical placement even if the path has since been reversed. **Undo** restores the previous edit and approval state.
5. Changing an approved side reopens that kerb. Assigning a side to a skipped kerb also returns it to review. Approve the corrected placement again before generation. Section clearance is checked again. Centreline and elevation warnings still require individual approval.

The road brush and bulk defaults fill only unset paths. They leave manual choices in place.

### Paint the road

Manual and centreline review list the full original selection in order. Select an **Excluded** row to read its reason. Grey dashed kerbs provide plan context only. **No plan** means the source could not be drawn. Excluded kerbs cannot be approved or generated. The plan shows kerbs and selected centrelines in drawing XY, with positive Y up. Each triangle points **into the kerb block**. The triangles show side, with their size exaggerated for readability. The focused path also has a detailed Civil 3D preview with cyan direction arrows, orange side ticks and a magenta footprint.

1. In **Road brush**, hover over the carriageway between kerbs. Cyan previews the affected paths. Set the radius just beyond the distance to the verges. The default is 8 m.
2. Drag along the road and release. Each visible edge takes its own side away from the brush. One stroke can set both sides of a street across many separate, mixed-direction sources. Click for a single brush position. Repeat down side streets. The brush fills only unset paths. A path crossed by the stroke or seen from opposite sides stays unset.
3. Inspect the amber triangles. Each assignment applies to the **whole** source. Check junctions, gaps, short returns, islands and overlapping levels carefully. The plan cannot see unreadable paths, other drawing objects or differences in grade. Use a smaller radius on narrow streets.
4. **Shift-click** just beside a path where you want the block, or switch to **Place one** for repeated corrections. Right-click near a path to flip its assigned side. Zoom in for closely spaced paths. Clicking directly on a path in Place one focuses it without guessing a side. Changing the side reopens approval.
5. **Approve ready** approves every amber path in the batch, including those outside the current view. Ready means a side is assigned, passes section clearance and has no outstanding CL or Z warning. Check the intended placement before approving. **Next check** fits each remaining unset, blocked or flagged path. Flip a blocked side or skip the path. Check flagged sides and elevations individually and use **Approve** if satisfied. **Generate approved** creates only the approved solids.

### Review shortcuts

| Control | Action |
| --- | --- |
| **Wheel / middle drag** | Zoom around the pointer or pan the review plan. |
| **Fit all / Fit path** | Show the whole batch or fit the focused path. Double-click a list row to fit it. |
| **Undo / Ctrl+Z** | Undo a review change, including a complete stroke or batch approval. Saved direction marker creation is separate. |
| **Previous / Next / Zoom CAD** | Change focus or fit the current path in Civil 3D. Enable **Auto zoom CAD** to follow selection changes. |
| **Approve / Skip** | Approve or skip the current kerb and advance to the next pending path. |
| **Direction controls** | Access Reverse, Save markers and the two bulk defaults. Reversing preserves physical placement and clears approval. Bulk defaults fill unset paths by direction. |
| **Esc** | Cancel an active gesture. Otherwise cancel review while the window has focus. In the drawing, Esc belongs to Civil 3D. |

Saved direction arrows are drawing entities on a dedicated non-plotting layer. The command prints its name. Select and erase those arrows when finished.

You can still pan, zoom, orbit and select in the drawing. Finish active commands and return to the original drawing space before using the review controls. Changing or erasing a tracked path, centreline, 3D vertex or reference surface invalidates the review. Close it and run **KERBS** again. Switching drawings or closing the drawing ends the review without generating solids. Running **KERBS** again brings the active review forward.

The results window reports each new solid by handle and identifies paths it skipped. A failed path leaves no partial solid and the batch can continue. On a rerun, Kerbs reports an existing matching solid and retains it.

## Share pilot feedback

Each run writes a local JSON Lines (`.jsonl`) usage log to `%LOCALAPPDATA%\Kerbs\Logs`. The command prints the full log location. The file updates as the run progresses. To report a test run, share that file and describe what you expected to happen.

By default the log records timestamps and elapsed times, mode, profile settings, drawing handles, segment and station counts, centreline offset settings and results, recovery type and maximum sampled distance, review choices, and fixed result codes. Kerbs saves it locally. Share the JSONL file when you want feedback.

For a shape-related issue, enable **Include local path geometry in usage log** in the section editor. This option starts off for each run. It adds supported source vertices and arc bulges, plus prepared stations and tangents, to the same JSONL file. In Surface mode, source vertices have no elevation and prepared stations use a common relative elevation datum. In Spatial mode, both use a common relative elevation datum.

Kerbs shifts and randomly rotates the whole selection together. The local geometry preserves dimensions, grades, arc direction, and spacing between the paths. The file omits the original coordinates, rotation, datum, drawing name and path, surface mesh, and raw error text. A distinctive shape can still be matched against other geometry if someone already knows the site. Review the shape records before sharing them.
