[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows6.1")]
[assembly: System.Reflection.AssemblyVersion(Kerbs.KerbBuild.Version)]
[assembly: System.Reflection.AssemblyFileVersion(Kerbs.KerbBuild.Version)]

namespace Kerbs;

internal static class KerbBuild
{
    internal const string Version = "1.2";
    internal const string Label = "Kerbs " + Version;
    internal static string LoadedFrom => $"{Label} loaded from {typeof(KerbBuild).Assembly.Location}";
}
