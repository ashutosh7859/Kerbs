# Kerbs operator guide

`KERBS` creates one independent native 3D solid for the precast kerb block on each approved polyline. The PCC haunch, mortar bed, and foundation are outside the output scope. Use Civil 3D 2025 and a metre-based drawing. See the [README](README.md#build-and-load) for build and installation.

## Run the command

1. Enter `KERBS` and choose an input mode.
   - **Surface** uses the XY of open, horizontal lightweight 2D polylines and takes elevations from a selected Civil 3D TIN or grid surface.
   - **Spatial** uses the XYZ of open, standard 3D polylines, including corridor exports.
2. Choose one kerb type for the batch. Edit its dimensions in **millimetres**, check the preview at the road-edge datum, and select **Use section**. **Reset defaults** restores the provisional values for that type. The reference sketches contain no numeric dimensions.
3. Select the polylines. In Surface mode, also select the reference surface. The command shows progress during preparation. Press Esc to cancel. Paths with existing Kerbs solids, insufficient coverage, or failed elevation queries are reported by handle before review.
4. Review the eligible paths, approve the ones to generate, and choose **Finish**.

## Profile fields

| Profile | Fields |
| --- | --- |
| **Upstand** | **W** is the block width. **b** is the front batter setback, and **Wt** is the nominal top width. The editor keeps W equal to b + Wt. **Hu** and **H** are linked upstand fields. **D** is the depth below the road edge. **R1** and **R2** are the front and rear top radii. |
| **Flush** | **W** is the block width and **D** is the depth below the road edge. **Hu** is fixed at zero. **R1** and **R2** are the road-side and rear top radii. |
| **Rolled** | **W** is the block width, **Hu** is the rise, and **D** is the depth below the road edge. **R1** and **R2** are the lower and upper roll radii. Both arcs must fit within the section width and rise. |

The dialog explains why an outline is invalid and enables **Use section** when the dimensions form a valid block. The [technical design](TECHNICAL-DESIGN.md#parametric-precast-block) lists the provisional defaults and the profile geometry rules.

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
