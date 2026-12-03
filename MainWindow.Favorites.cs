using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace ModManager;

public partial class MainWindow
{
    private const string FavoritesView = "favorites";
    private const string FavoriteObjectsView = "favoriteObjects";
    private HashSet<string> objectFavorites = new(StringComparer.OrdinalIgnoreCase);
    private string? favoriteObjectKind;
    private bool BrowsingFavorites => SelectedView?.Id == FavoritesView;
    private bool BrowsingFavoriteObjects => SelectedView?.Id == FavoriteObjectsView;

    private void AddFavoriteObjectKindFilter(StackPanel panel)
    {
        var options = AddFacetGroup(panel, ClassificationResources.FacetLabel("kind"), (FavoriteObjectsView, "", "kind"));
        foreach (var category in ClassificationResources.Categories.Where(category => category.IsObjectCategory))
        {
            var kind = category.Id;
            var choice = CreateFacetChoice(category.Label, favoriteObjectKind == kind);
            choice.Tag = kind;
            choice.Click += (_, _) =>
            {
                favoriteObjectKind = favoriteObjectKind == kind ? null : kind;
                foreach (ToggleButton button in options.Children)
                    button.IsChecked = Equals(button.Tag, favoriteObjectKind);
                panel.Children.RemoveRange(1, panel.Children.Count - 1);
                AddFavoriteObjectFacets(panel);
                ApplyFilter();
            };
            options.Children.Add(choice);
        }
        AddFavoriteObjectFacets(panel);
    }

    private void AddFavoriteObjectFacets(StackPanel panel)
    {
        if (favoriteObjectKind is { } kind)
            AddObjectFacetFilters(panel, FavoriteObjectsView, kind);
    }

    private async void ToggleFavorite(object sender, RoutedEventArgs e)
    {
        if (workspace is not { } current || sender is not Button { DataContext: ModRow row })
            return;

        var desired = !row.IsFavorite;
        await Run(async () =>
        {
            var store = new ModFavorites(current);
            var action = desired ? HistoryAction.Favorite : HistoryAction.Unfavorite;
            var names = await WriteWithHistory(current, new HistoryItem(action, HistoryResult.Success, row.DisplayName),
                () => store.Set(row.DisplayName, desired));
            UpdateFavoriteFlags(names);
            if (lastLibrary is { } cached)
                lastLibrary = cached with { FavoriteNames = names };
            UpdateCategoryCounts(SelectedView?.Id);
            ApplyFilter(SelectedMod);
            OperationStatus = desired ? FormatText("AddedToFavorites", row.DisplayName) : FormatText("RemovedFromFavorites", row.DisplayName);
        });
    }

    private async void ToggleObjectFavorite(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (workspace is not { } current || sender is not Button { DataContext: ObjectRow row })
            return;

        await Run(async () =>
        {
            var desired = !row.IsFavorite;
            var store = new ModFavorites(current, forObjects: true);
            var action = desired ? HistoryAction.Favorite : HistoryAction.Unfavorite;
            objectFavorites = await WriteWithHistory(current,
                new HistoryItem(action, HistoryResult.Success, row.Label, TextFor("ObjectFavorite")), () => store.Set(row.Object.Id, desired));
            if (lastLibrary is { } cached)
                lastLibrary = cached with { FavoriteObjects = objectFavorites };
            UpdateCategoryCounts(SelectedView?.Id);
            ApplyFilter();
            OperationStatus = desired ? FormatText("AddedObjectToFavorites", row.Label) : FormatText("RemovedObjectFromFavorites", row.Label);
        });
    }

    private void UpdateFavoriteFlags(IReadOnlySet<string> names)
    {
        foreach (var row in rows)
            row.IsFavorite = names.Contains(row.DisplayName);
    }
}
