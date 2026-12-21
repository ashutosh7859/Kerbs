# Kerbs

Kerbs is a Civil 3D 2025 plug-in for creating independent native 3D solids for BIM visualization. See the [technical design](TECHNICAL-DESIGN.md) and [implementation plan](IMPLEMENTATION-PLAN.md).

## Run

Enter `KERBS` in a metre-based drawing. Choose **Surface** for 2D polylines with elevations from a selected surface, or **Spatial** for 3D polylines with XYZ from the linework. A 3D polyline exported from a corridor can be selected in Spatial mode. Review the direction and side in the drawing before finishing the batch. Use **Direction** to reverse the focused path for this run. Use **Markers** to place arrows along the eligible paths on a dedicated non-plotting `KERBS-DIRECTION` layer. The command prints the layer name so you can select and erase the arrows together. Surface types whose coverage cannot be verified are reported as unsupported. The command reports each excluded source and continues with eligible sources.

Choose **Upstand**, **Flush**, or **Rolled** in the section editor. Adjust the block dimensions in millimetres and check the live section preview before selecting **Use section**. **Reset defaults** restores the starter values for the current type. The sketches specify geometry without numeric dimensions, so verify the starter values against the project details before using them.

The output is one native solid for the precast kerb block per approved path. Previously generated outputs are flagged on reruns so they can be reviewed before regenerating.

## Build and load

The project targets `net8.0-windows` and references Autodesk libraries from `.devcontainer/C3D ASSEMBLIES` by default. The repository does not include those binaries. Supply the Civil 3D 2025 reference assemblies and set `C3DAssembliesPath` to their directory.

```powershell
dotnet build Kerbs.csproj -c Release -p:C3DAssembliesPath="C:/path/to/assemblies"
```

Copy `bin/Release/Kerbs.bundle` to `%AppData%\Autodesk\ApplicationPlugins` and restart Civil 3D 2025. Run the host checks in the implementation plan on Windows with a representative drawing.
