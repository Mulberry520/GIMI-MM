using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace ModManager;

public partial class MainWindow
{
    private CancellationTokenSource? detailCancellation;

    private static readonly Dictionary<string, Geometry> ModIcons = new Dictionary<string, string>
    {
        ["character"] = "M6,5 A3,3 0 1 0 12,5 A3,3 0 1 0 6,5 M2,16 Q3,10 9,10 Q15,10 16,16 Z",
        ["outfit"] = "M6,3 Q9,7 12,3 L16.5,5.5 L15,9 L12.5,8 L12.5,15 L5.5,15 L5.5,8 L3,9 L1.5,5.5 Z",
        ["weapon"] = "M4,13 L12,5 L16,3 L14,7 L6,15 M3,10 L8,15 M2,17 L5,14",
        ["item"] = "M2,6 L9,2 L16,6 L16,14 L9,18 L2,14 Z M2,6 L9,10 L16,6 M9,10 L9,18",
        ["enemy"] = "M2,5 L5,8 L9,4 L13,8 L16,5 L16,12 L12,16 L6,16 L2,12 Z M5,10 L7,11 M11,11 L13,10",
        ["npc"] = "M2,3 L16,3 L16,12 L8,12 L4,16 L4,12 L2,12 Z M5,7 L13,7 M5,9 L10,9",
        ["scene"] = "M1,15 L6,6 L9,11 L12,7 L17,15 Z M12,3 A2,2 0 1 0 16,3 A2,2 0 1 0 12,3",
        ["system"] = "M2,4 L16,4 M2,9 L16,9 M2,14 L16,14 M6,2 L6,6 M12,7 L12,11 M8,12 L8,16",
        ["other"] = "M2,4 L6,4 L8,6 L16,6 L16,15 L2,15 Z",
        ["unclassified"] = "M9,1 A8,8 0 1 0 9,17 A8,8 0 1 0 9,1 M6,6 Q6,4 9,4 Q13,4 12,7 Q11,9 9,9 L9,11 M9,14 L9,14.2"
    }.ToDictionary(pair => pair.Key, pair =>
    {
        var icon = Geometry.Parse(pair.Value);
        icon.Freeze();
        return icon;
    });

    protected override void OnClosed(EventArgs e)
    {
        workspaceMonitoringClosed = true;
        StopWatchingModDirectories();
        detailCancellation?.Cancel();
        base.OnClosed(e);
    }

    private void WorkspaceKeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin && SearchBox.Text.Length > 0)
        {
            SearchBox.Clear();
            e.Handled = true;
        }
    }

    private void ClearSearch(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void UpdateScrollbarVisibility(object sender, ScrollChangedEventArgs e)
    {
        if ((e.ExtentHeightChange != 0 || e.ViewportHeightChange != 0) && e.OriginalSource is ScrollViewer viewer
            && viewer.Template.FindName("PART_VerticalScrollBar", viewer) is ScrollBar bar)
        {
            var hide = viewer.ExtentHeight > 0 && viewer.ViewportHeight > viewer.ExtentHeight / 2;
            bar.Opacity = hide ? 0 : 1;
            bar.IsHitTestVisible = !hide;
            bar.Focusable = !hide;
        }
    }

    private async void ModDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (!session.DoubleClickToggleEnabled || busy || BatchMode
            || e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject source)
            return;
        for (var parent = source; parent is not null; parent = parent is Visual visual
            ? VisualTreeHelper.GetParent(visual) : (parent as FrameworkContentElement)?.Parent)
        {
            if (parent is Button)
                return;
            if (parent is ListViewItem { DataContext: ModRow { Entry: { CanToggle: true } entry } })
            {
                e.Handled = true;
                await ToggleEntries([entry], enable: entry.Disabled);
                return;
            }
            if (parent == ModsList)
                return;
        }
    }

    private void UpdateResults(int count, bool objects = false, int? entries = null)
    {
        var hasWorkspace = workspace is not null;
        var visible = VisibleLibraryRows;
        var emptyWorkspace = snapshot is not null && !visible.Any();
        ResultsTitle.Text = selectedObject is { } item
            ? $"{SelectedView?.Title} / {item.Label}" : SelectedView?.Title ?? ModNaming.CategoryLabel(ClassificationResources.AllCategory);
        BackButton.Visibility = selectedObject is null ? Visibility.Collapsed : Visibility.Visible;
        ResultsCount.Text = !hasWorkspace ? "" : objects ? FormatText("ObjectCount", count)
            : entries > count ? FormatText("ModAndEntryCount", count, entries) : FormatText("ModCount", count);
        EmptyState.Visibility = count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyOpenButton.Visibility = hasWorkspace ? Visibility.Collapsed : Visibility.Visible;
        var activeStateFilter = objects ? ObjectStateFilter : StateFilter;
        ResetFiltersButton.IsEnabled = SearchBox.Text.Length > 0 || activeStateFilter.SelectedIndex > 0 || facetFilters.Count > 0
            || favoriteObjectKind is not null;
        EmptyImportButton.Visibility = !objects && !BrowsingFavorites && !BrowsingSensitive && emptyWorkspace && snapshot?.SupportsToggling == true
            ? Visibility.Visible : Visibility.Collapsed;

        if (!hasWorkspace)
        {
            EmptyTitle.Text = TextFor("OpenYourModLibrary");
            EmptyDescription.Text = TextFor("ChooseAGIMIFolderThatContainsD3dxIni");
        }
        else if (snapshot is null)
        {
            EmptyTitle.Text = TextFor("UpdatingWorkspace");
            EmptyDescription.Text = "";
        }
        else if (SelectedView?.Id == FavoriteObjectsView && objectFavorites.Count == 0)
        {
            EmptyTitle.Text = TextFor("NoFavoriteObjectsYet");
            EmptyDescription.Text = TextFor("ClickTheStarOnACharacterOutfitOr");
        }
        else if (BrowsingFavorites && !visible.Any(row => row.IsFavorite))
        {
            EmptyTitle.Text = TextFor("NoFavoriteModsYet");
            EmptyDescription.Text = TextFor("ClickTheStarNextToAModTo");
        }
        else if (BrowsingSensitive && !visible.Any(row => row.IsSensitive))
        {
            EmptyTitle.Text = TextFor("NoSensitiveModsYet");
            EmptyDescription.Text = TextFor("HowToMarkSensitiveMod");
        }
        else if (selectedObject is { } emptyObject && !visible.Any(row => row.Named.Object?.Id == emptyObject.Id))
        {
            EmptyTitle.Text = FormatText("NoModsForYet", emptyObject.Label);
            EmptyDescription.Text = TextFor("UseTheObjectNameAsTheModFolder");
        }
        else if (emptyWorkspace && !objects)
        {
            EmptyTitle.Text = TextFor("NoModsInThisWorkspaceYet");
            EmptyDescription.Text = TextFor("DropArchivesOrModFoldersHereOrSelect");
        }
        else
        {
            EmptyTitle.Text = objects ? TextFor("NoMatchingObjects") : TextFor("NoMatchingMods");
            EmptyDescription.Text = TextFor("TryAnotherCategoryOrAdjustYourSearchAnd");
        }
    }

    private void ResetFilters(object sender, RoutedEventArgs e)
    {
        var selection = SelectedMod;
        updatingFilters = true;
        try
        {
            facetFilters.Clear();
            favoriteObjectKind = null;
            SearchBox.Clear();
            (BrowsingObjects ? ObjectStateFilter : StateFilter).SelectedIndex = 0;
        }
        finally { updatingFilters = false; }

        facetPanels.Clear();
        RebuildFilters();
        ApplyFilter(selection);
        SearchBox.Focus();
    }

    private void UpdateSelectionDetails(ModRow? selected)
    {
        DetailPreviewRow.Height = selected is null ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        DetailSubject.Text = selected?.ListingSubtitle ?? "";
        DetailSubject.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        DetailFavoriteButton.DataContext = selected;
        DetailSensitiveButton.DataContext = selected;
        DetailStatusBadge.DataContext = selected;
        DetailStatusBadge.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        DetailMetadata.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        PreviewFrame.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        DetailPath.Text = selected?.FullPath ?? "";
        DetailSubject.ToolTip = DetailSubject.Text;
        if (selected is null)
            return;

        DetailStatus.Text = selected.Status;
        if (selected.Entry is { } entry)
        {
            if (!entry.CanToggle)
                DetailStatus.Text += TextFor("ReadOnlySuffix");
            if (catalog?.GetLegacyObjectLabel(entry) is { } label && label != selected.Named.Object?.Label)
                DetailSubject.ToolTip = FormatText("PreviousObjectAssignment", DetailSubject.Text, label);
        }
    }

    private async Task LoadSelectedMetadata(ModRow? row)
    {
        detailCancellation?.Cancel();
        var scope = row?.Entry is not null ? FormatText("DetailIniScope", ModAttribution.DetailIniDepth) : null;
        HashCheckResult.ToolTip = null;
        DetailSize.ToolTip = null;
        DetailMerged.ToolTip = scope;
        DetailMerged.SetResourceReference(TextBlock.TextProperty, "Loc.Checking");
        if (row?.Archive is { } archive)
            DetailSize.Text = FormatSize(archive.Length);
        else
            DetailSize.SetResourceReference(TextBlock.TextProperty, "Loc.Calculating");
        if (row?.IsArchived == true)
            HashCheckResult.SetResourceReference(TextBlock.TextProperty, "Loc.CheckedAfterRestore");
        else
            HashCheckResult.Text = row is null ? "" : TextFor("HashCheckInProgress");
        if (workspace is not { } current || row is null)
            return;

        using var request = new CancellationTokenSource();
        detailCancellation = request;
        var token = request.Token;
        var currentLibrary = library;
        try
        {
            var details = await Task.Run(() =>
            {
                if (row.Entry is { } entry)
                    return ModAttribution.InspectDetails(current.ValidateModDirectory(entry), token);
                if (row.Archive is not { } package || currentLibrary is null)
                    throw new IOException(TextFor("TheArchiveLocationIsUnavailable"));
                current.ValidateArchiveDirectory(currentLibrary.DirectoryPath);
                currentLibrary.Verify(package);
                return new ModFileDetails(package.Length, ArchiveImport.ContainsMergedIni(package.Path, token), null);
            }, token);
            if (token.IsCancellationRequested)
                return;

            DetailSize.Text = details.Size is { } size ? FormatSize(size) : TextFor("Unreadable");
            DetailMerged.SetResourceReference(TextBlock.TextProperty, details.IsMerged switch
            {
                true => "Loc.Yes",
                false => "Loc.No",
                null => "Loc.UnableToVerify"
            });
            if (details.Anchors is { } anchors)
            {
                HashCheckResult.Text = FormatHashMatches(anchors);
                HashCheckResult.ToolTip = $"{scope}\n{DescribeHashCheck(row.Named.Object, anchors)}";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            if (token.IsCancellationRequested)
                return;
            if (row.Entry is not null)
            {
                DetailSize.Text = TextFor("Unreadable");
                DetailSize.ToolTip = error.Message;
                HashCheckResult.Text = TextFor("HashCheckFailed");
                HashCheckResult.ToolTip = error.Message;
            }
            DetailMerged.SetResourceReference(TextBlock.TextProperty, "Loc.UnableToVerify");
            DetailMerged.ToolTip = error.Message;
        }
        finally
        {
            if (ReferenceEquals(detailCancellation, request))
                detailCancellation = null;
        }
    }

    private static string FormatSize(long bytes) => bytes switch
    {
        >= 1073741824 => $"{bytes / 1073741824d:N1} GB",
        >= 1048576 => $"{bytes / 1048576d:N1} MB",
        >= 1024 => $"{bytes / 1024d:N1} KB",
        _ => $"{bytes} B"
    };

    private static string FormatHashMatches(ModAnchorMatches result)
    {
        var names = string.Join(TextFor("ListSeparator"), result.Matches.Select(item => item.Label).Distinct());
        if (result.SharedCandidates.Count > 0)
        {
            var candidates = string.Join(TextFor("ListSeparator"), result.SharedCandidates.Select(item => item.Label).Distinct());
            var shared = FormatText("SharedCandidates", candidates);
            return names.Length > 0 ? $"{names} · {shared}" : shared;
        }
        return names.Length > 0 ? names : result.Complete ? TextFor("NoMatch") : TextFor("UnableToVerify");
    }

    private static string DescribeHashCheck(CatalogObject? named, ModAnchorMatches result)
    {
        var lines = new List<string>();
        if (named is not null)
        {
            lines.Add(result.Matches.Any(item => item.Id == named.Id)
                ? FormatText("TheAnchorMatches", named.Label)
                : FormatText("NoUniqueAnchorForWasFound", named.Label));
        }
        var matches = result.Matches.Where(item => item.Id != named?.Id).Select(item => item.Label).Distinct().ToArray();
        if (matches.Length > 0)
            lines.Add(FormatText("LabelAndValue", (named is null ? TextFor("MatchedObjects") : TextFor("OtherMatchedObjects")), string.Join(TextFor("ListSeparator"), matches)));
        if (result.SharedCandidates.Count > 0)
            lines.Add(FormatText("SharedAnchorCandidates", string.Join(TextFor("ListSeparator"), result.SharedCandidates.Select(item => item.Label).Distinct())));
        if (lines.Count == 0)
            lines.Add(TextFor("NoKnownCharacterOutfitOrWeaponAnchorMatched"));
        if (!result.Complete)
            lines.Add(TextFor("SomeFoldersOrINIFilesCouldNotBe"));
        return string.Join("\n", lines);
    }
}
