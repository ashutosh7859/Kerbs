using Autodesk.AutoCAD.DatabaseServices;
using Autodesk.AutoCAD.Runtime;

namespace Kerbs;

internal sealed class PreparationProgress : IDisposable
{
    private readonly ProgressMeter meter = new();

    internal PreparationProgress(string message, int count)
    {
        meter.Start(message);
        meter.SetLimit(Math.Max(1, count));
    }

    internal static void CheckCancellation()
    {
        if (HostApplicationServices.Current.UserBreak())
            throw new OperationCanceledException();
    }

    internal void Advance()
    {
        CheckCancellation();
        meter.MeterProgress();
    }

    public void Dispose()
    {
        try
        {
            meter.Stop();
        }
        finally
        {
            meter.Dispose();
        }
    }
}
