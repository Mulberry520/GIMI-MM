using System.IO;
using System.Text.Json;

namespace ModManager;

internal sealed class ModFavorites(ModWorkspace workspace, bool forObjects = false)
    : ModNameSet(workspace, forObjects ? "favorite-objects.json" : "favorites.json");

internal sealed class SensitiveMods(ModWorkspace workspace)
    : ModNameSet(workspace, FileName)
{
    public const string FileName = "sensitive-mods.json";

    public static HashSet<string>? LoadHidden(ModWorkspace workspace, bool hide)
    {
        if (!hide)
            return null;

        try { return new SensitiveMods(workspace).Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new IOException(TextFor("CouldNotReadSensitiveMods"), error);
        }
    }
}

internal class ModNameSet(ModWorkspace workspace, string fileName)
{
    private string FilePath => Path.Combine(workspace.SettingsDirectory, fileName);

    public HashSet<string> Load()
    {
        string[] names;
        try { names = JsonSerializer.Deserialize<string[]>(File.ReadAllText(FilePath)) ?? throw new JsonException(); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { names = []; }
        return new HashSet<string>(names.Where(name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase);
    }

    public HashSet<string> Set(string name, bool isMarked)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException(TextFor("ThisModHasNoNameThatCanBe"));

        using var guard = Lock();
        var names = Load();
        var changed = isMarked ? names.Add(name) : names.Remove(name);
        if (changed)
            Write(names);
        return names;
    }

    public void Rename(string before, string after, bool keepOriginal = false)
    {
        using var guard = Lock();
        var names = Load();
        if (!names.Contains(before) || StringComparer.OrdinalIgnoreCase.Equals(before, after))
            return;

        if (!keepOriginal)
            names.Remove(before);
        names.Add(after);
        Write(names);
    }

    private FileStream Lock()
    {
        Directory.CreateDirectory(workspace.TempDirectory);
        return new FileStream(Path.Combine(workspace.TempDirectory, "favorites.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    private void Write(HashSet<string> names)
    {
        var temporary = UserDataPaths.TemporaryFile(workspace.TempDirectory);
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(names.Order(StringComparer.OrdinalIgnoreCase).ToArray(),
                new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, FilePath, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
