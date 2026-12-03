using System.IO;
using System.Text.Json;

namespace ModManager;

internal sealed class ModCatalog
{
    private readonly Dictionary<string, string> assignments;

    public ModCatalog(ModWorkspace workspace)
    {
        var path = Path.Combine(workspace.SettingsDirectory, "subjects.json");
        using var stream = File.Exists(path) ? File.OpenRead(path) : null;
        assignments = stream is null
            ? new(StringComparer.OrdinalIgnoreCase)
            : new(JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? [], StringComparer.OrdinalIgnoreCase);
    }

    public string? GetLegacyObjectLabel(ModEntry entry) =>
        assignments.TryGetValue(entry.DisplayName, out var id) && !string.IsNullOrEmpty(id)
            ? ClassificationResources.LegacyObjectLabel(id) : null;
}
