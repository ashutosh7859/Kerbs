# Kerbs

Kerbs is a Civil 3D 2025 plug-in for creating independent native 3D solids for BIM visualization. See the [technical design](TECHNICAL-DESIGN.md) and [implementation plan](IMPLEMENTATION-PLAN.md).

## Run

Enter `KERBS` in a metre-based drawing. The [operator guide](OPERATOR-GUIDE.md) explains the input modes, profile fields, preview controls, and output reports.

## Build and load

The project targets `net8.0-windows` and references Autodesk libraries from `.devcontainer/C3D ASSEMBLIES` by default. The repository does not include those binaries. Supply the Civil 3D 2025 reference assemblies and set `C3DAssembliesPath` to their directory.

```powershell
dotnet build Kerbs.csproj -c Release -p:C3DAssembliesPath="C:/path/to/assemblies"
```

Copy `bin/Release/Kerbs.bundle` to `%AppData%\Autodesk\ApplicationPlugins` and restart Civil 3D 2025. Run the host checks in the implementation plan on Windows with a representative drawing.
