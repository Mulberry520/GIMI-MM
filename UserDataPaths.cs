using System.IO;

namespace ModManager;

internal static class UserDataPaths
{
    public static string Root(string? applicationData = null) =>
        Path.Combine(applicationData ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GIMIMM");

    public static string Temp(string? applicationData = null) => Path.Combine(Root(applicationData), "temp");

    public static string Workspace(string id, string? applicationData = null) =>
        Path.Combine(Root(applicationData), "Workspaces", id);

    public static string TemporaryFile(string directory)
    {
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
    }
}
