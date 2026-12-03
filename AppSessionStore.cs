using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace ModManager;

internal sealed record SavedWindow(double Left, double Top, double Width, double Height, bool Maximized,
    double Sidebar, double Browser, double Details);

internal sealed record AppSession(string? Workspace = null, SavedWindow? Window = null,
    bool ImportToUnclassified = false, string? CustomArchivePath = null, bool DoubleClickToggleEnabled = true,
    string Language = SystemLanguage, bool HideSensitiveMods = false, bool AutoFillImportHash = false,
    bool AutoFillEditHash = false, bool SkipPreviewDeleteConfirmation = false,
    bool RememberObjectFilterExpansion = false, string[]? CollapsedObjectFilterGroups = null,
    ArchiveFormat PreferredArchiveFormat = ArchiveFormat.Zip, string Appearance = "System",
    bool HideEmptyCategories = false, bool HideEmptyObjects = false);

internal sealed class AppSessionStore(string? applicationData = null)
{
    private readonly string path = Path.Combine(UserDataPaths.Root(applicationData), "session.json");

    public AppSession Load()
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<AppSession>(File.ReadAllText(path)) ?? new() : new();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            Trace.TraceWarning(TextFor("CouldNotReadThePreviousSession"), path, error.Message);
            return new();
        }
    }

    public void Save(AppSession session)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporary = UserDataPaths.TemporaryFile(UserDataPaths.Temp(applicationData));
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(session, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
