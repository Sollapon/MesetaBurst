using System.IO;

namespace MesetaOverlayProbe;

internal static class PortablePaths
{
    // The apphost is in the root, managed code and bundled assets live in bin.
    // A developer running "dotnet MesetaBurst.dll" must never write next to dotnet.exe.
    internal static string RootFor(string? executable, string assemblyDirectory) =>
        executable is not null && !Path.GetFileNameWithoutExtension(executable).Equals("dotnet", StringComparison.OrdinalIgnoreCase)
            ? Path.GetDirectoryName(executable)! : assemblyDirectory;

    internal static readonly string Root = RootFor(Environment.ProcessPath, AppContext.BaseDirectory);
    internal static readonly string Data = Path.Combine(Root, "data");
}
