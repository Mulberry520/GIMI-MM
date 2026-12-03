using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ModManager;

public partial class MainWindow
{
    public static readonly DependencyProperty HideSensitiveModsProperty = DependencyProperty.Register(
        nameof(HideSensitiveMods), typeof(bool), typeof(MainWindow), new PropertyMetadata(false));

    public bool HideSensitiveMods => (bool)GetValue(HideSensitiveModsProperty);

    private const string SensitiveView = "sensitiveMods";
    private bool BrowsingSensitive => SelectedView?.Id == SensitiveView;

    private IEnumerable<ModRow> VisibleLibraryRows => !HideSensitiveMods ? rows
        : lastLibrary?.SensitiveNames is null ? [] : rows.Where(row => !row.IsSensitive);

    private static HashSet<string>? ReadSensitiveMarks(ModWorkspace current)
    {
        try { return new SensitiveMods(current).Load(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private void UpdateSensitiveFlags(IReadOnlySet<string>? names)
    {
        foreach (var row in rows)
            row.IsSensitive = names?.Contains(row.DisplayName) == true;
    }

    private async void ToggleSensitive(object sender, RoutedEventArgs e)
    {
        if (busy || HideSensitiveMods || workspace is not { } current || sender is not Button { DataContext: ModRow row })
            return;

        var desired = !row.IsSensitive;
        var kind = desired ? HistoryAction.MarkSensitive : HistoryAction.UnmarkSensitive;
        await Run(async () =>
        {
            var names = await WriteWithHistory(current, new HistoryItem(kind, HistoryResult.Success, row.DisplayName),
                () => new SensitiveMods(current).Set(row.DisplayName, desired));
            if (lastLibrary is { } cached)
                ShowSnapshot(cached with { SensitiveNames = names }, SelectedMod);
            OperationStatus = TextFor(desired ? "SensitiveModMarked" : "SensitiveModUnmarked");
        });
    }

    private bool SaveSensitiveMode(bool enabled)
    {
        var warning = SaveSession(session with { HideSensitiveMods = enabled });
        if (warning is not null)
        {
            OperationStatus = warning;
            return false;
        }

        var selection = SelectedMod;
        SetValue(HideSensitiveModsProperty, enabled);
        if (workspace is { } current && lastLibrary is { } cached)
        {
            var marks = ReadSensitiveMarks(current);
            lastLibrary = cached with { SensitiveNames = marks };
            UpdateSensitiveFlags(marks);
        }
        if (enabled)
        {
            SetSearchSilently("");
            objectSearchBeforeOpening = "";
        }
        UpdateCategoryCounts(BrowsingSensitive && enabled ? ClassificationResources.DefaultCategory : SelectedView?.Id);
        batchSelection.IntersectWith(VisibleLibraryRows.Select(row => BatchKey(row.Selection)));
        ApplyFilter(selection);
        OperationStatus = TextFor(enabled && workspace is not null && lastLibrary?.SensitiveNames is null
            ? "CouldNotReadSensitiveMods" : enabled ? "SensitiveModsHidden" : "SensitiveModsShown");
        return true;
    }
}
