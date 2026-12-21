# Kerbs

**Design review in progress.** Start with the [technical design](./TECHNICAL-DESIGN.md), especially sections 6 and 7. The plug-in is still a starter scaffold.

## Standalone checkout

Documentation edits need no Civil 3D installation. For builds outside Codespaces, supply the matching Autodesk reference assemblies separately and pass `-p:C3DAssembliesPath="C:/path/to/assemblies"` to the build command below. The repository does not include Autodesk binaries.

## Build and load

AutoCAD Civil 3D .NET plug-in targeting `net8.0-windows`.

The project references the Civil 3D assemblies from
`.devcontainer/C3D ASSEMBLIES` through `Directory.Build.props`. Set
`C3DAssembliesPath` to a different local assembly folder when building outside
the workspace default.

Build the Civil 3D bundle from this project directory:

```powershell
dotnet build Kerbs.csproj -c Release
```

The generated bundle is `bin/Release/Kerbs.bundle`. Copy the entire bundle to
`%AppData%\Autodesk\ApplicationPlugins`, then restart Civil 3D. The generated
project currently exposes the `C3DHELLO` command as a starter command.

Codespaces runs Linux and cannot load the plug-in into Civil 3D. Validate the
bundle on a Windows machine with a compatible Civil 3D release.
