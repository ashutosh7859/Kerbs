using System.Diagnostics;
using System.Security;
using System.Text.Json;

namespace Kerbs;

internal sealed class KerbRunLog : IDisposable
{
    private readonly long started = Stopwatch.GetTimestamp();
    private StreamWriter? writer;

    internal string? FilePath { get; }
    internal bool Unavailable { get; private set; }
    internal bool Available => writer is not null;

    internal KerbRunLog(string? logDirectory = null)
    {
        try
        {
            string localData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (logDirectory is null && string.IsNullOrEmpty(localData))
            {
                Unavailable = true;
                return;
            }

            string folder = logDirectory ?? Path.Combine(localData, "Kerbs", "Logs");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, $"Kerbs-{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.jsonl");
            writer = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read))
            {
                AutoFlush = true
            };
            FilePath = path;
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            Unavailable = true;
        }
    }

    // Keep drawing coordinates, paths, names, and raw Autodesk messages out of all payloads.
    // Only the opt-in shape writer emits geometry, after converting it to a local frame.
    internal void Write(string stage, object data)
    {
        if (writer is null)
            return;
        try
        {
            writer.WriteLine(JsonSerializer.Serialize(new
            {
                schema = 1,
                timestamp = DateTime.UtcNow,
                elapsedMs = (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                stage,
                data
            }));
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            Unavailable = true;
            Dispose();
        }
    }

    internal static string ReasonCode(string message)
    {
        if (message.Contains("Existing Kerbs solid", StringComparison.Ordinal))
            return "existing_solid";
        if (message.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
            return "cancelled";
        if (message.Contains("Adjacent sections", StringComparison.Ordinal))
            return "section_fold";
        if (message.Contains("centre of a path arc", StringComparison.Ordinal))
            return "inside_arc";
        if (message.Contains("no elevation", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("elevation lookup", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("invalid elevation", StringComparison.OrdinalIgnoreCase))
            return "elevation_lookup";
        if (message.StartsWith("Border conflict", StringComparison.Ordinal))
            return "surface_border_conflict";
        if (message.Contains("visible surface", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("hole", StringComparison.OrdinalIgnoreCase) ||
            message.Contains("Continuous coverage", StringComparison.OrdinalIgnoreCase))
            return "surface_coverage";
        if (message.Contains("coincide", StringComparison.OrdinalIgnoreCase))
            return "coincident_stations";
        if (message.Contains("station", StringComparison.OrdinalIgnoreCase))
            return "station_limit";
        if (message.Contains("Closed", StringComparison.OrdinalIgnoreCase))
            return "closed_path";
        if (message.Contains("duplicates", StringComparison.OrdinalIgnoreCase))
            return "duplicate_path";
        if (message.Contains("turn at", StringComparison.OrdinalIgnoreCase))
            return "corner";
        if (message.Contains("native loft", StringComparison.OrdinalIgnoreCase))
            return "native_loft";
        if (message.Contains("polyline", StringComparison.OrdinalIgnoreCase))
            return "unsupported_path";
        return "rejected";
    }

    private static bool IsStorageFailure(Exception exception) =>
        exception is IOException or UnauthorizedAccessException or SecurityException;

    public void Dispose()
    {
        var openWriter = writer;
        writer = null;
        try
        {
            openWriter?.Dispose();
        }
        catch (Exception exception) when (IsStorageFailure(exception))
        {
            Unavailable = true;
        }
    }
}
