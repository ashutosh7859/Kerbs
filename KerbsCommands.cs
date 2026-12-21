using Autodesk.AutoCAD.Runtime;

namespace Kerbs;

public sealed class KerbsCommands
{
    [CommandMethod("C3DHELLO")]
    public void Hello()
    {
        Autodesk.AutoCAD.ApplicationServices.Application
            .DocumentManager.MdiActiveDocument?
            .Editor.WriteMessage("\nHello from your Civil 3D plugin.");
    }
}
