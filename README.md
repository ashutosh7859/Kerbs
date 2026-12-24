# Kerbs

Kerbs is a Civil 3D 2025 plug-in for creating independent native 3D solids for BIM visualization. See the [technical design](TECHNICAL-DESIGN.md) and [implementation plan](IMPLEMENTATION-PLAN.md).

## Run

Enter `KERBS` in a metre-based drawing. The [operator guide](OPERATOR-GUIDE.md) explains the input modes, profile fields, preview controls, and output reports.

For crowded drawings, choose **Layers** in `KERBS` or `KERBSCHECK`. Search and check the kerb layers, then [review the selection](OPERATOR-GUIDE.md#select-by-layer) and remove unwanted paths. Repeat independently for centrelines.

After selecting kerbs, choose **Centrelines** for [automatic side suggestions](OPERATOR-GUIDE.md#centreline-placement) or **Manual** for the road brush. Use **Inspect** or **Pick in CAD** to [review and correct any individual kerb](OPERATOR-GUIDE.md#inspect-and-correct-one-kerb) before generating. Both surface commands offer [bounded elevation recovery](OPERATOR-GUIDE.md#surface-gaps-and-edges). It starts off, retains kerb XY and flags every recovered path for individual review.

## Build and load

The project targets `net8.0-windows` and references Autodesk libraries from `.devcontainer/C3D ASSEMBLIES` by default. The repository does not include those binaries. Supply the Civil 3D 2025 reference assemblies and set `C3DAssembliesPath` to their directory.

```powershell
dotnet build Kerbs.csproj -c Release -p:C3DAssembliesPath="C:/path/to/assemblies"
```

Copy `bin/Release/Kerbs.bundle` to `%AppData%\Autodesk\ApplicationPlugins` and restart Civil 3D 2025. Run the host checks in the implementation plan on Windows with a representative drawing.

## Coverage checks

One bundle includes both commands. On upgrade, close Civil 3D, replace the previous Kerbs bundle and restart. Retire the old separate checker if it was installed. Both `KERBS` and `KERBSCHECK` print the running build and DLL path. Check for **Kerbs 1.2** in both commands and the **Layers** option at the selection prompt. If an older build still appears, inspect the printed location for a second bundle or an old manually loaded DLL.

`KERBS` checks selected paths automatically in Surface mode. To check coverage without choosing a profile or creating solids, run `KERBSCHECK`. Select one or more lightweight 2D polylines in the drawing before or after starting the command. Choose the surface and horizontal limit. Leave both options off to see strict results alongside a recovery preview. **Select failed** preselects all failed objects under the chosen settings. **Select candidates** and **Select unresolved** separate the failures by preview outcome. **Copy report** copies the results to the clipboard, including any reported drawing coordinates.
