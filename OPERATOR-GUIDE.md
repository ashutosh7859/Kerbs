# Kerbs operator guide

`KERBS` creates one independent native 3D solid for the precast kerb block on each approved polyline. The PCC haunch, mortar bed, and foundation are outside the output scope. Use Civil 3D 2025 and a metre-based drawing. See the [README](README.md#build-and-load) for build and installation.

## Run the command

1. Enter `KERBS` and choose an input mode.
   - **Surface** uses the XY of open, horizontal lightweight 2D polylines and takes elevations from a selected Civil 3D TIN or grid surface.
   - **Spatial** uses the XYZ of open, standard 3D polylines, including corridor exports.
2. Choose one kerb type for the batch. Edit its dimensions in **millimetres**, check the preview at the road-edge datum, and select **Use section**. **Reset defaults** restores the selected project detail. The heading shows overall width and height. Dimension marks update in millimetres as you edit. Radius leaders point to the curves and disappear for square corners.
3. Select the polylines. In Surface mode, choose a TIN or grid surface by name and click **OK**, or choose **Pick in drawing** to select it directly. The command shows progress during preparation. Press Esc to cancel. Paths with existing Kerbs solids, insufficient coverage, or failed elevation queries are reported by handle before review.
4. Review the eligible paths, approve the ones to generate, and choose **Finish**.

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

Cyan arrows show direction, orange ticks show the selected side, and magenta lines show the profile footprint and sample sections.

| Control | Action |
| --- | --- |
| **Left / Right** | Set the side relative to the current path direction and refresh its preview. A side that makes adjacent sections fold or reaches an arc centre cannot be approved. |
| **Direction** | Reverse the focused path for this run. The source polyline stays as drawn. Review and approve the new direction before generation. |
| **Markers** | Place removable arrows along eligible paths on a dedicated non-plotting layer. The command prints the layer name. Select that layer’s arrow entities and erase them when finished. |
| **Bulk** | Set a default side for pending paths that have no side yet. Each path still requires approval. Esc closes the Bulk picker and returns to the current path with earlier approvals intact. |
| **Previous / Next / Zoom** | Navigate the batch or fit the focused path in the view. |
| **Approve / Skip** | Mark the focused path and advance to the next pending path. Approve requires a side. |
| **Finish / Esc** | Finish generates solids for approved paths. Esc cancels review. Arrows saved with Markers are drawing entities and can be erased separately. |

Generation reports each new solid by handle and identifies paths it skipped. A failed path leaves no partial solid and the batch can continue. On a rerun, Kerbs reports an existing matching solid and retains it.

## Share pilot feedback

Each run writes a local JSON Lines (`.jsonl`) usage log to `%LOCALAPPDATA%\Kerbs\Logs`. The command prints the full log location. The file updates as the run progresses. To report a test run, share that file and describe what you expected to happen.

By default the log records timestamps and elapsed times, mode, profile settings, drawing handles, segment and station counts, review choices, and fixed result codes. Kerbs saves it locally. Share the JSONL file when you want feedback.

For a shape-related issue, enable **Include local path geometry in usage log** in the section editor. This option starts off for each run. It adds supported source vertices and arc bulges, plus prepared stations and tangents, to the same JSONL file. In Surface mode, source vertices have no elevation and prepared stations use a common relative elevation datum. In Spatial mode, both use a common relative elevation datum.

Kerbs shifts and randomly rotates the whole selection together. The local geometry preserves dimensions, grades, arc direction, and spacing between the paths. The file omits the original coordinates, rotation, datum, drawing name and path, surface mesh, and raw error text. A distinctive shape can still be matched against other geometry if someone already knows the site. Review the shape records before sharing them.
