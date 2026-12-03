using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Microsoft.Win32;
using MaterialDesignThemes.Wpf;

namespace ModManager;

public partial class MainWindow : Window
{
    private const double DefaultObjectCardWidth = 144;
    private static readonly DependencyPropertyKey ObjectCardWidthPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(ObjectCardWidth), typeof(double), typeof(MainWindow), new PropertyMetadata(DefaultObjectCardWidth));
    public static readonly DependencyProperty ObjectCardWidthProperty = ObjectCardWidthPropertyKey.DependencyProperty;
    public double ObjectCardWidth => (double)GetValue(ObjectCardWidthProperty);

    private ModWorkspace? workspace;
    private WorkspaceSnapshot? snapshot;
    private ModCatalog? catalog;
    private bool busy;

    private readonly Dictionary<(string Category, string Kind, string Facet), HashSet<string>> facetFilters = new();
    private readonly HashSet<string> collapsedObjectFilterGroups = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Facet, string[] Choices)[]> objectFacetChoices = new();
    private ModRow[] rows = [];
    private ObservableCollection<ModRow> visibleMods = [];
    private LibrarySnapshot? lastLibrary;
    private NavigationCategory? activeView;
    private readonly Dictionary<string, StackPanel> facetPanels = new(StringComparer.Ordinal);
    private bool updatingFilters;
    private bool updatingModList;
    private CatalogObject? selectedObject;
    private ObjectRow[] objectCards = [];
    private readonly ObservableCollection<ObjectRow[]> objectCardRows = [];
    private int cardsPerRow;
    private string objectSearchBeforeOpening = "";
    private double objectScrollBeforeOpening;

    private sealed record NavigationCategory(string Id, string Title, int EnabledCount, int TotalCount, CatalogCategory? Category = null)
    {
        public PackIconKind NavigationIcon => Id switch
        {
            FavoritesView => PackIconKind.StarOutline,
            FavoriteObjectsView => PackIconKind.AccountStarOutline,
            SensitiveView => PackIconKind.Cancel,
            "character" => PackIconKind.AccountOutline,
            "outfit" => PackIconKind.TshirtCrewOutline,
            "weapon" => PackIconKind.Sword,
            "item" => PackIconKind.CubeOutline,
            "enemy" => PackIconKind.SkullOutline,
            "npc" => PackIconKind.AccountGroupOutline,
            "scene" => PackIconKind.ImageOutline,
            "system" => PackIconKind.Tune,
            "other" => PackIconKind.DotsHorizontal,
            "unclassified" => PackIconKind.FolderQuestionOutline,
            _ => PackIconKind.ViewGridOutline
        };

        public string CountLabel => Id == FavoriteObjectsView ? TotalCount.ToString() : $"{EnabledCount}/{TotalCount}";
    }

    private readonly record struct ModSelection(string Name, bool IsArchived = false);
    private sealed record LibrarySnapshot(WorkspaceSnapshot Workspace, ArchivedMod[] Archives, HashSet<string> FavoriteNames,
        HashSet<string> FavoriteObjects, HashSet<string>? SensitiveNames, string[] Warnings);

    private sealed class ModRow : INotifyPropertyChanged
    {
        private bool isFavorite;
        private bool isSensitive;
        public event PropertyChangedEventHandler? PropertyChanged;

        private ModRow(string displayName)
        {
            DisplayName = displayName;
            Named = ModNaming.Classify(displayName);
            Label = ModNaming.ForDisplay(displayName, Named);
        }

        public ModRow(ModEntry entry) : this(entry.DisplayName)
        {
            Entry = entry;
        }

        public ModRow(ArchivedMod archive) : this(archive.DisplayName)
        {
            Archive = archive;
        }

        public ModEntry? Entry { get; }
        public ArchivedMod? Archive { get; }
        public NamedMod Named { get; }

        public bool IsFavorite
        {
            get => isFavorite;
            set
            {
                if (isFavorite == value)
                    return;
                isFavorite = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsFavorite)));
            }
        }

        public bool IsSensitive
        {
            get => isSensitive;
            set
            {
                if (isSensitive == value)
                    return;
                isSensitive = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsSensitive)));
            }
        }

        public bool IsArchived => Archive is not null;
        public bool IsEnabledMod => Entry is { Disabled: false };
        public string Name => Entry?.Name ?? Archive!.Name;
        public string DisplayName { get; }
        public ModLabel Label { get; }
        public string FullPath => Entry?.FullPath ?? Archive!.Path;
        public string StatusKey => Entry?.StatusKey ?? "StatusArchived";
        public string Status => TextFor(StatusKey);
        public ModSelection Selection => new(Name, IsArchived);
        public string SubjectLabel => Named.Object?.Label ?? CategoryLabel;
        public string CategoryLabel => ModNaming.CategoryLabel(Named.Category);
        public string ListingSubtitle => Named.Object is null ? CategoryLabel : $"{CategoryLabel} · {SubjectLabel}";
        public System.Windows.Media.Geometry CategoryIcon => ModIcons.GetValueOrDefault(Named.Category, ModIcons["other"]);
        public bool MatchesSearch(string query) => query.Length == 0 || DisplayName.Contains(query, StringComparison.OrdinalIgnoreCase)
            || Label.Matches(query);
    }

    public MainWindow() : this(null) { }

    internal MainWindow(string? applicationData)
    {
        applicationDataOverride = applicationData;
        sessionStore = new AppSessionStore(applicationData);
        session = sessionStore.Load();
        ((App)Application.Current).ApplyAppearance(session.Appearance);
        if (session.RememberObjectFilterExpansion && session.CollapsedObjectFilterGroups is { } collapsedGroups)
            collapsedObjectFilterGroups.UnionWith(collapsedGroups);
        SetValue(HideSensitiveModsProperty, session.HideSensitiveMods);
        UiText.ApplyLanguage(session.Language);
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(LanguageCode);
        InitializeComponent();
        ModsList.ItemsSource = visibleMods;
        ObjectList.ItemsSource = objectCardRows;
        initialLayout = (Width, Height, SidebarColumn.Width, BrowserColumn.Width, DetailsColumn.Width);
        RestoreWindowLayout();
        updatingFilters = true;
        UpdateCategoryCounts(ClassificationResources.DefaultCategory);
        ResultsTitle.Text = SelectedView?.Title;

        updatingFilters = false;
        RebuildFilters();
        UpdateButtons();
        Loaded += RestoreLastWorkspace;
    }

    private async void OpenWorkspace(object sender, RoutedEventArgs e)
    {
        if (busy)
            return;

        var picker = new OpenFolderDialog { Title = TextFor("ChooseAGIMIWorkspace") };
        if (picker.ShowDialog(this) != true)
            return;

        await OpenWorkspaceFolder(picker.FolderName);
    }

    private Task OpenWorkspaceFolder(string folder) => Run(async () =>
    {
        var candidate = await Task.Run(() => new ModWorkspace(folder, applicationDataOverride));
        await LoadWorkspace(candidate);
    });

    private async Task LoadWorkspace(ModWorkspace candidate)
    {
        ArchiveLibrary? candidateLibrary = null;
        string? archiveWarning = null;
        try { candidateLibrary = await Task.Run(() => ArchiveLibrary.Open(candidate, session.CustomArchivePath)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException)
        {
            archiveWarning = FormatText("CouldNotOpenTheArchiveLocation", error.Message);
        }
        var recovery = await RecoverArchiveOperations(candidate, candidateLibrary);
        var result = await Task.Run(() => ScanLibrary(candidate, candidateLibrary));
        catalog = new ModCatalog(candidate);
        workspace = candidate;
        library = candidateLibrary;
        WorkspaceLabel.Text = candidate.Root;
        var profileWarning = await LoadProfiles(candidate);
        session = session with { Workspace = candidate.Root };
        var sessionWarning = SaveSession();
        var identityWarning = candidate.IdentityWasReplaced ? TextFor("WorkspaceIdentityRecreated") : null;
        var warnings = string.Join(" ", new[] { identityWarning, archiveWarning, recovery, profileWarning, sessionWarning }.OfType<string>());
        ShowSnapshot(result, message: warnings.Length == 0 ? null : warnings, resetNavigation: true);
        WatchModDirectories(candidate);
    }

    private async void Refresh(object sender, RoutedEventArgs e)
    {
        if (workspace is { } current)
            await Run(async () =>
            {
                if (await Task.Run(() => WorkspaceIdentity.Read(current.Root)) != current.Id)
                {
                    var refreshed = await Task.Run(() => new ModWorkspace(current.Root, applicationDataOverride));
                    await LoadWorkspace(refreshed);
                    return;
                }

                var selected = ModsList.SelectedItem as ModRow;
                EnsureDirectoryWatchers(current);
                var recovery = await RecoverArchiveOperations(current, library);
                var result = await Task.Run(() => ScanLibrary(current, library));
                var renames = TakeWatchedRenameHistory(lastLibrary, result);
                ShowSnapshot(result, SelectedMod,
                    recovery is null ? TextFor("ModLibraryRefreshed") : $"{TextFor("ModLibraryRefreshed")} {recovery}");
                await WriteWatchedRenameHistory(current, renames);
                if (selected is not null && ReferenceEquals(selected, ModsList.SelectedItem) && !BatchMode)
                    OnModSelectionChanged();
            });
    }

    private async void Toggle(object sender, RoutedEventArgs e)
    {
        if (ModsList.SelectedItem is ModRow { Entry: { } entry })
            await ToggleEntries([entry], entry.Disabled);
    }

    private Task ToggleEntries(ModEntry[] entries, bool enable, OperationNotice[]? skippedSelection = null)
    {
        if (workspace is not { } current || profiles is not { } store || entries.Length == 0)
            return Task.CompletedTask;

        var batch = skippedSelection is not null;
        var kind = enable ? HistoryAction.Enable : HistoryAction.Disable;
        return Run(async () =>
        {
            ProfilePlan plan;
            var hideSensitive = HideSensitiveMods;
            try { plan = await Task.Run(() => store.PlanToggle(entries, hideSensitive)); }
            catch (Exception error) when (IsOperationError(error))
            {
                await RecordHistory(current, kind, entries.Select(entry => new HistoryItem(kind, HistoryResult.Failed, entry.DisplayName, error.Message))
                    .Concat(HistoryItem.Skipped(kind, skippedSelection ?? [])));
                throw;
            }
            var skipped = plan.Skipped.Concat(skippedSelection ?? []).ToArray();
            var requested = entries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var records = SwitchHistory(kind, plan, skipped, requested);
            var visibleChangeCount = plan.VisibleChanges.Count();
            var summary = FormatText("TogglePlanSummary", visibleChangeCount, skipped.Length, plan.Blockers.Length);
            if (batch || plan.Changes.Length == 0 || plan.Blockers.Length > 0 || plan.Skipped.Length > 0)
            {
                var lines = plan.VisibleChanges.Select(DescribeSwitch)
                    .Concat(DescribeSkipped(skipped))
                    .Concat(plan.Blockers.Select(item => FormatText("Blocked", item)));
                var canApply = plan.Changes.Length > 0 && plan.Blockers.Length == 0;
                var title = !batch ? TextFor("ToggleMods") : enable ? TextFor("BatchEnableMods") : TextFor("BatchDisableMods");
                if (!ConfirmProfilePlan(title, summary, lines, canApply))
                {
                    if (!canApply)
                        await RecordHistory(current, kind, records);
                    OperationStatus = summary;
                    return;
                }
            }

            var target = entries.Length == 1 ? plan.Changes
                .FirstOrDefault(change => change.Before.Equals(entries[0].Name, StringComparison.OrdinalIgnoreCase))?.After : null;
            await RunProfileWrite(current, store, () => store.Toggle(entries, plan, hideSensitive),
                FormatText("UpdatedSkipped", visibleChangeCount, skipped.Length), kind, records, selectedName: target,
                includesHiddenChanges: visibleChangeCount != plan.Changes.Length);
        });
    }

    private async Task RefreshAfterWrite(ModWorkspace current, ModSelection? selection, string message,
        bool refreshArchives = false, bool refreshWorking = true, bool refreshFavorites = false,
        (string Category, CatalogObject? Object)? navigateTo = null)
    {
        try
        {
            var cached = lastLibrary;
            ShowSnapshot(await Task.Run(() => ScanLibrary(current, library,
                refreshWorking ? null : cached?.Workspace, refreshArchives ? null : cached?.Archives,
                refreshFavorites ? null : cached?.FavoriteNames, cached?.FavoriteObjects)), selection, message, navigateTo: navigateTo);
        }
        catch
        {
            // Do not leave stale rows actionable after a failed rescan.
            snapshot = null;
            lastLibrary = null;
            rows = [];
            batchSelection.Clear();
            UpdateCategoryCounts(SelectedView?.Id);
            ApplyFilter();
            throw;
        }
    }

    private async Task Run(Func<Task> action)
    {
        if (busy)
            return;

        busy = true;
        historyWarning = null;
        operationHistoryId = null;
        UpdateButtons();
        operationStatusWritten = false;
        StatusLabel.SetResourceReference(TextBlock.TextProperty, "Loc.Working");
        SetStatusHistory(null);
        try
        {
            await action();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
            or JsonException or NotSupportedException or InvalidDataException)
        {
            OperationStatus = error.Message;
        }
        finally
        {
            EndCancellableOperation();
            busy = false;
            var hasResult = operationStatusWritten;
            if (!hasResult)
                StatusLabel.SetResourceReference(TextBlock.TextProperty, "Loc.OperationStatusReady");
            if (historyWarning is { } warning)
                OperationStatus += $" {warning}";
            SetStatusHistory(hasResult ? operationHistoryId : null);
            UpdateButtons();
        }
    }

    private ModSelection? SelectedMod => (ModsList.SelectedItem as ModRow)?.Selection;
    private string? SelectedStatus => (StateFilter.SelectedItem as ComboBoxItem)?.Tag as string;

    private LibrarySnapshot ScanLibrary(ModWorkspace current, ArchiveLibrary? archiveLibrary,
        WorkspaceSnapshot? installed = null, ArchivedMod[]? cachedArchives = null,
        HashSet<string>? favorites = null, HashSet<string>? favoriteObjects = null)
    {
        installed ??= current.Scan();
        var warnings = new List<string>();
        var archives = cachedArchives ?? [];
        if (cachedArchives is null && archiveLibrary is not null)
        {
            try
            {
                current.ValidateArchiveDirectory(archiveLibrary.DirectoryPath);
                archives = archiveLibrary.Scan();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                warnings.Add(FormatText("CouldNotReadTheArchiveFolder", error.Message));
            }
        }

        HashSet<string> LoadFavorites(bool forObjects)
        {
            try { return new ModFavorites(current, forObjects).Load(); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
            {
                warnings.Add(FormatText("CouldNotReadFavorites", error.Message));
                return new(StringComparer.OrdinalIgnoreCase);
            }
        }

        var sensitive = ReadSensitiveMarks(current);
        if (sensitive is null)
            warnings.Add(TextFor("CouldNotReadSensitiveMods"));

        return new(installed, archives, favorites ?? LoadFavorites(false), favoriteObjects ?? LoadFavorites(true), sensitive, warnings.ToArray());
    }

    private void ShowSnapshot(LibrarySnapshot result, ModSelection? selection = null, string? message = null,
        bool resetNavigation = false, (string Category, CatalogObject? Object)? navigateTo = null)
    {
        snapshot = result.Workspace;
        lastLibrary = result;
        objectFavorites = result.FavoriteObjects;
        var previous = (resetNavigation ? [] : rows).ToDictionary(row => row.Selection);
        rows = snapshot.Entries.Select(entry => previous.TryGetValue(new(entry.Name), out var row) && row.Entry == entry
                ? row : new ModRow(entry))
            .Concat(result.Archives.Select(archive => previous.TryGetValue(new(archive.Name, true), out var row) && row.Archive == archive
                ? row : new ModRow(archive))).ToArray();
        UpdateFavoriteFlags(result.FavoriteNames);
        UpdateSensitiveFlags(result.SensitiveNames);
        UpdateCategoryCounts(resetNavigation ? ClassificationResources.DefaultCategory : navigateTo?.Category ?? SelectedView?.Id);
        if (resetNavigation)
        {
            EndBatchMode();
            selectedObject = null;
            RebuildFilters();
        }
        else if (navigateTo is { } target && SelectedView?.Id == target.Category)
        {
            selectedObject = target.Object;
            RebuildFilters();
        }
        var visible = VisibleLibraryRows.ToArray();
        batchSelection.IntersectWith(visible.Select(row => BatchKey(row.Selection)));
        ApplyFilter(selection);
        var summary = message ?? (visible.Length == 0 ? TextFor("TheLibraryIsEmpty") :
            FormatText("WorkspaceModsArchivedMods", visible.Count(row => !row.IsArchived), visible.Count(row => row.IsArchived)));
        if (snapshot.LooseFiles > 0)
            summary += FormatText("LooseFilesAtTheTopLevel", snapshot.LooseFiles);
        if (!snapshot.SupportsToggling)
            summary += TextFor("TheCurrentLoadingRulesAllowBrowsingOnly");
        foreach (var warning in result.Warnings)
            summary += $" {warning}";

        var conflicts = visible.Where(row => row.Entry is { Disabled: false } && row.Named.Object is not null)
            .GroupBy(row => row.Named.Object!.Id).Count(group => group.Count() > 1);
        if (conflicts > 0)
            summary += FormatText("SomeObjectsHaveMoreThanOneEnabledMod", conflicts);

        OperationStatus = summary;
    }

    private NavigationCategory? SelectedView => activeView;
    private ListBox[] NavigationLists => [NavigationTop, CategoryList, NavigationBottom];

    private void UpdateCategoryCounts(string? selection)
    {
        var visible = VisibleLibraryRows.ToArray();
        var counts = visible.GroupBy(row => row.Named.Category).ToDictionary(group => group.Key,
            group => (Enabled: CountMods(group.Where(row => row.Entry is { Disabled: false })), Total: CountMods(group)));
        counts[ClassificationResources.AllCategory] = (CountMods(visible.Where(row => row.Entry is { Disabled: false })), CountMods(visible));
        var categories = ClassificationResources.Categories.Select(category =>
        {
            var count = counts.GetValueOrDefault(category.Id);
            return new NavigationCategory(category.Id, category.Label, count.Enabled, count.Total, category);
        }).Where(item => !session.HideEmptyCategories || item.Id == ClassificationResources.AllCategory || item.TotalCount > 0)
            .ToArray();
        var favoriteRows = visible.Where(row => row.IsFavorite).ToArray();
        var top = new List<NavigationCategory>
        {
            new(FavoritesView, TextFor("FavoriteMods"), CountMods(favoriteRows.Where(row => row.Entry is { Disabled: false })), CountMods(favoriteRows)),
            new(FavoriteObjectsView, TextFor("FavoriteObjects"), 0, objectFavorites.Count),
        };
        if (!HideSensitiveMods)
        {
            var sensitive = visible.Where(row => row.IsSensitive).ToArray();
            top.Add(new(SensitiveView, TextFor("SensitiveMods"), CountMods(sensitive.Where(row => row.IsEnabledMod)), CountMods(sensitive)));
        }
        var previous = updatingFilters;
        var previousView = SelectedView?.Id;
        updatingFilters = true;
        try
        {
            SetNavigationItems(NavigationTop, top.ToArray());
            SetNavigationItems(CategoryList, categories.Where(item => item.Id != ClassificationResources.UnclassifiedCategory).ToArray());
            SetNavigationItems(NavigationBottom, categories.Where(item => item.Id == ClassificationResources.UnclassifiedCategory).ToArray());
            NavigationBottom.Visibility = NavigationBottom.Items.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            System.Windows.Automation.AutomationProperties.SetName(NavigationBottom,
                ModNaming.CategoryLabel(ClassificationResources.UnclassifiedCategory));
            if (!SelectNavigation(selection ?? ClassificationResources.AllCategory))
                SelectNavigation(ClassificationResources.AllCategory);
        }
        finally { updatingFilters = previous; }
        if (SelectedView?.Id != previousView)
        {
            selectedObject = null;
            batchFiltersVisible = false;
            RebuildFilters();
        }
    }

    private static void SetNavigationItems(ListBox list, NavigationCategory[] items)
    {
        if (!list.Items.Cast<NavigationCategory>().SequenceEqual(items))
            list.ItemsSource = items;
    }

    private bool SelectNavigation(string id)
    {
        foreach (var list in NavigationLists)
            if (list.Items.Cast<NavigationCategory>().FirstOrDefault(item => item.Id == id) is { } item)
            {
                list.SelectedItem = item;
                if (updatingFilters)
                    SetActiveNavigation(list, item);
                return true;
            }
        return false;
    }

    private void SetActiveNavigation(ListBox selected, NavigationCategory item)
    {
        activeView = item;
        var previous = updatingFilters;
        updatingFilters = true;
        try
        {
            foreach (var list in NavigationLists)
                if (list != selected)
                    list.SelectedIndex = -1;
        }
        finally { updatingFilters = previous; }
    }

    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ModsList is null || updatingFilters || sender is not ListBox list
            || e.AddedItems.OfType<NavigationCategory>().FirstOrDefault() is not { } selected)
            return;
        SetActiveNavigation(list, selected);
        selectedObject = null;
        batchFiltersVisible = false;
        RebuildFilters();
        ApplyFilter();
    }

    private void RebuildFilters()
    {
        if (!BrowsingObjects || SelectedView is not { } view)
            return;

        if (!facetPanels.TryGetValue(view.Id, out var panel))
        {
            panel = new StackPanel();
            if (view.Id == FavoriteObjectsView)
                AddFavoriteObjectKindFilter(panel);
            else
                AddObjectFacetFilters(panel, view.Id, view.Id);
            facetPanels.Add(view.Id, panel);
        }
        FacetContent.Content = panel;
    }

    private void AddObjectFacetFilters(StackPanel panel, string category, string kind)
    {
        if (!objectFacetChoices.TryGetValue(kind, out var filters))
        {
            filters = BuildObjectFacetChoices(kind);
            objectFacetChoices.Add(kind, filters);
        }

        foreach (var (facet, choices) in filters)
            AddFacetFilter(panel, (category, kind, facet), choices);
    }

    private static (string Facet, string[] Choices)[] BuildObjectFacetChoices(string kind)
    {
        var filters = new List<(string Facet, string[] Choices)>();
        var objects = ClassificationResources.Objects.Values.Where(item => item.Kind == kind).ToArray();
        foreach (var facet in ClassificationResources.Category(kind).Facets ?? [])
        {
            var values = objects.Select(item => item.GetFacet(facet)).OfType<string>().ToHashSet(StringComparer.Ordinal);
            if (values.Count > 0)
                filters.Add((facet, ClassificationResources.FacetChoices(facet, values).ToArray()));
        }
        return filters.ToArray();
    }

    private WrapPanel AddFacetGroup(StackPanel panel, string title, (string Category, string Kind, string Facet) filter)
    {
        var key = $"{filter.Category}/{filter.Kind}/{filter.Facet}";
        var options = new WrapPanel { Margin = new Thickness(0, 1, 0, 2) };
        var group = new Expander
        {
            Header = title,
            Style = (Style)FindResource("ObjectFacetGroup"),
            IsExpanded = !collapsedObjectFilterGroups.Contains(key),
            Content = options
        };
        void RememberExpansion(object sender, RoutedEventArgs e)
        {
            var changed = group.IsExpanded ? collapsedObjectFilterGroups.Remove(key) : collapsedObjectFilterGroups.Add(key);
            if (changed && session.RememberObjectFilterExpansion)
                SaveObjectFilterExpansionPreference(remember: true, announce: false);
        }
        group.Expanded += RememberExpansion;
        group.Collapsed += RememberExpansion;
        panel.Children.Add(group);
        return options;
    }

    private ToggleButton CreateFacetChoice(string label, bool selected) => new()
    {
        Content = label, IsChecked = selected, Style = (Style)FindResource("FacetChoice")
    };

    private void AddFacetFilter(StackPanel panel, (string Category, string Kind, string Facet) filter, IEnumerable<string> choices)
    {
        var title = ClassificationResources.FacetLabel(filter.Facet, filter.Kind);
        var options = AddFacetGroup(panel, title, filter);
        var selected = facetFilters.GetValueOrDefault(filter) ?? [];
        foreach (var value in choices)
        {
            var choice = CreateFacetChoice(ClassificationResources.ValueLabel(filter.Facet, value), selected.Contains(value));
            void UpdateSelection(object sender, RoutedEventArgs e)
            {
                if (choice.IsChecked == true)
                    selected.Add(value);
                else
                    selected.Remove(value);
                if (selected.Count == 0)
                    facetFilters.Remove(filter);
                else
                    facetFilters[filter] = selected;
                ApplyFilter(SelectedMod);
            }
            choice.Checked += UpdateSelection;
            choice.Unchecked += UpdateSelection;
            options.Children.Add(choice);
        }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (ModsList is not null && !updatingFilters)
            ApplyFilter(SelectedMod);
    }

    private static int CountMods(IEnumerable<ModRow> items) =>
        items.Select(row => row.DisplayName).Distinct(StringComparer.OrdinalIgnoreCase).Count();

    private static IOrderedEnumerable<ModRow> OrderMods(IEnumerable<ModRow> items) =>
        items.OrderByDescending(row => row.IsFavorite)
            .ThenBy(row => row.IsArchived ? 2 : row.IsEnabledMod ? 0 : 1)
            .ThenBy(row => row.Label.FullName, DisplayNameComparer)
            .ThenBy(row => row.Name, StringComparer.Ordinal);

    private sealed record ObjectRow(CatalogObject Object, int Count, bool HasInstalled, ModRow? ActiveMod, bool HasManageableMod, bool IsFavorite)
    {
        public string Label => Object.Label;
        public string AlternateLabel
        {
            get
            {
                var alternate = Object.LocalizedName(LanguageCode == English ? Chinese : English);
                var name = alternate == Object.Label ? "" : alternate;
                return Object.Kind == "outfit" ? (name.Length == 0 ? ModNaming.CategoryLabel(Object.Kind) : FormatText("OutfitSubtitle", name)) : name;
            }
        }
        public string CountLabel => FormatText("ModCount", Count);
        public bool HasEnabledMod => ActiveMod is not null;
        public string ActiveDescription => ActiveMod is null ? "" : ModNaming.Description(ActiveMod.DisplayName);
        public int SortRank => HasEnabledMod ? 0 : Count > 0 ? 1 : 2;
        public string ApplicationStatus => HasEnabledMod ? "applied" : Count > 0 ? "notApplied" : "noMods";
        public string? StatusKey => HasEnabledMod ? "StatusEnabled" : Count == 0 ? null
            : !HasInstalled ? "StatusArchived" : HasManageableMod ? "StatusDisabled" : "StatusReadOnly";
        public string StatusLabel => StatusKey is { } key ? TextFor(key) : "";
        public string AccessibleLabel => FormatText("ObjectCardAccessibleLabel", Label, AlternateLabel, CountLabel, StatusLabel, ActiveDescription);
        public ObjectCardImages.Thumbnail Art => ObjectCardImages.Get(Object);
    }

    private bool BrowsingObjects => selectedObject is null
        && (SelectedView?.Category?.IsObjectCategory == true || BrowsingFavoriteObjects);

    private void SetObjectCards(ObjectRow[] cards)
    {
        if (objectCards.SequenceEqual(cards))
            return;
        var offset = ObjectScrollViewer?.VerticalOffset ?? 0;
        objectCards = cards;
        if (cards.Length == 0)
            objectCardRows.Clear();
        else
        {
            UpdateObjectGrid(cardsChanged: true);
            ObjectScrollViewer?.ScrollToVerticalOffset(offset);
        }
    }

    private void ObjectGridResized(object sender, SizeChangedEventArgs e)
    {
        if (e.WidthChanged)
            UpdateObjectGrid();
    }

    private void UpdateObjectGrid(bool cardsChanged = false)
    {
        if (objectCards.Length == 0 || ObjectList.ActualWidth <= 0)
            return;

        var systemBarWidth = SystemParameters.VerticalScrollBarWidth;
        var expandedBarWidth = VerticalScrollBarWidthConverter.ExpandedWidth(systemBarWidth);
        var slimBarWidth = VerticalScrollBarWidthConverter.SlimWidth(systemBarWidth);
        var availableWidth = ObjectList.ActualWidth - ObjectList.Padding.Left - ObjectList.Padding.Right - expandedBarWidth;
        var columns = Math.Max(1, (int)(availableWidth / DefaultObjectCardWidth));
        // Spread the space reclaimed by the slim scrollbar across the cards in a full row.
        SetValue(ObjectCardWidthPropertyKey, DefaultObjectCardWidth + (expandedBarWidth - slimBarWidth) / columns);
        if (!cardsChanged && columns == cardsPerRow && objectCardRows.Count > 0)
            return;

        cardsPerRow = columns;
        var groups = objectCards.Chunk(columns).ToArray();
        while (objectCardRows.Count > groups.Length)
            objectCardRows.RemoveAt(objectCardRows.Count - 1);
        for (var index = 0; index < groups.Length; index++)
        {
            if (index == objectCardRows.Count)
                objectCardRows.Add(groups[index]);
            else if (!objectCardRows[index].SequenceEqual(groups[index]))
                objectCardRows[index] = groups[index];
        }
    }

    private void ApplyFilter(ModSelection? selection = null)
    {
        var visible = VisibleLibraryRows;
        if (session.HideEmptyObjects && selectedObject is { } openObject
            && !visible.Any(row => row.Named.Object?.Id == openObject.Id))
        {
            selectedObject = null;
            SetSearchSilently(objectSearchBeforeOpening);
            RebuildFilters();
        }

        var query = SearchBox.Text.Trim();
        var status = SelectedStatus;
        var category = SelectedView?.Category?.Id;
        var showingFavorites = BrowsingFavorites;
        var showingSensitive = BrowsingSensitive;

        var showObjects = BrowsingObjects && snapshot is not null;
        ObjectList.Visibility = showObjects ? Visibility.Visible : Visibility.Collapsed;
        ModsList.Visibility = showObjects ? Visibility.Collapsed : Visibility.Visible;
        StateFilter.Visibility = showObjects ? Visibility.Collapsed : Visibility.Visible;
        ObjectStateFilter.Visibility = showObjects ? Visibility.Visible : Visibility.Collapsed;
        if (showObjects)
        {
            var objectStatus = (ObjectStateFilter.SelectedItem as ComboBoxItem)?.Tag as string;
            var favorites = BrowsingFavoriteObjects;
            var kind = favorites ? favoriteObjectKind : category;
            var filters = facetFilters.Where(filter => filter.Key.Category == SelectedView?.Id && filter.Key.Kind == kind).ToArray();
            var modsByObject = visible.Where(row => row.Named.Object is not null).ToLookup(row => row.Named.Object!.Id);
            var objects = ClassificationResources.Objects.Values.Where(item => (!favorites || objectFavorites.Contains(item.Id))
                    && (kind is null || item.Kind == kind)
                    && (!session.HideEmptyObjects || modsByObject.Contains(item.Id))
                    && (query.Length == 0 || item.MatchesName(query)))
                .Select(item =>
                {
                    var mods = modsByObject[item.Id];
                    return new ObjectRow(item, CountMods(mods), mods.Any(mod => !mod.IsArchived),
                        mods.FirstOrDefault(mod => mod.Entry is { Disabled: false }),
                        mods.Any(mod => mod.Entry?.CanToggle == true), objectFavorites.Contains(item.Id));
                })
                .Where(row => (objectStatus is null || row.ApplicationStatus == objectStatus)
                    && filters.All(filter => row.Object.GetFacet(filter.Key.Facet) is { } value && filter.Value.Contains(value)))
                .OrderByDescending(row => row.IsFavorite).ThenBy(row => row.SortRank)
                .ThenBy(row => row.Label, DisplayNameComparer)
                .ThenBy(row => row.Object.Id, StringComparer.Ordinal).ToArray();
            SetVisibleMods(null);
            SetObjectCards(objects);
            UpdateResults(objects.Length, objects: true);
            return;
        }

        SetObjectCards([]);
        var items = OrderMods(visible.Where(row =>
            (string.IsNullOrEmpty(category) || row.Named.Category == category)
            && (!showingFavorites || row.IsFavorite)
            && (!showingSensitive || row.IsSensitive)
            && (selectedObject is null || row.Named.Object?.Id == selectedObject.Id)
            && (status is null || row.StatusKey == status)
            && row.MatchesSearch(query))).ToArray();

        UpdateResults(CountMods(items), entries: items.Length);
        SetVisibleMods(items, selection);
    }

    private void SetVisibleMods(ModRow[]? items, ModSelection? selection = null)
    {
        var previous = ModsList.SelectedItem;
        updatingModList = true;
        try
        {
            SynchronizeVisibleMods(items ?? []);
            if (BatchMode)
            {
                if (batchSelection.Count > 0 && items is { Length: > 0 })
                {
                    var selected = items.Where(row => batchSelection.Contains(BatchKey(row.Selection))).ToArray();
                    // Retained rows keep their selection while the collection is synchronized.
                    if (selected.Length != ModsList.SelectedItems.Count)
                        SelectVisibleBatchRows(selected);
                }
            }
            else
                ModsList.SelectedItem = selection is { } key ? items?.FirstOrDefault(item => item.IsArchived == key.IsArchived
                    && item.Name.Equals(key.Name, StringComparison.OrdinalIgnoreCase)) : null;
        }
        finally { updatingModList = false; }

        if (BatchMode || !ReferenceEquals(previous, ModsList.SelectedItem))
            OnModSelectionChanged();
        else
            UpdateBatchButtons();
    }

    private void SynchronizeVisibleMods(ModRow[] items)
    {
        if (items.Length == 0)
        {
            if (visibleMods.Count > 0)
                visibleMods.Clear();
            return;
        }
        if (visibleMods.Count == 0)
        {
            ReplaceVisibleMods(items);
            return;
        }
        if (visibleMods.SequenceEqual(items))
            return;

        var desired = items.ToHashSet();
        var existing = visibleMods.ToHashSet();
        const int MaxIndividualChanges = 32;
        var changes = visibleMods.Where(row => !desired.Contains(row)).Take(MaxIndividualChanges + 1).Count()
            + items.Where(row => !existing.Contains(row)).Take(MaxIndividualChanges + 1).Count();
        if (changes > MaxIndividualChanges)
        {
            ReplaceVisibleMods(items);
            return;
        }

        for (var index = visibleMods.Count - 1; index >= 0; index--)
            if (!desired.Contains(visibleMods[index]))
                visibleMods.RemoveAt(index);
        for (var index = 0; index < items.Length; index++)
        {
            if (index < visibleMods.Count && ReferenceEquals(visibleMods[index], items[index]))
                continue;
            if (!existing.Contains(items[index]))
                visibleMods.Insert(index, items[index]);
            else if (++changes <= MaxIndividualChanges)
                visibleMods.Move(visibleMods.IndexOf(items[index]), index);
            else
            {
                ReplaceVisibleMods(items);
                return;
            }
        }
    }

    private void ReplaceVisibleMods(ModRow[] items)
    {
        visibleMods = new(items);
        ModsList.ItemsSource = visibleMods;
    }

    private void ObjectSelected(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ObjectRow row })
            return;
        objectSearchBeforeOpening = SearchBox.Text;
        objectScrollBeforeOpening = ObjectScrollViewer?.VerticalOffset ?? 0;
        selectedObject = row.Object;
        SetSearchSilently("");
        RebuildFilters();
        ApplyFilter();
        if (!BatchMode && ModsList.Items.Count > 0)
            ModsList.SelectedIndex = 0;
    }

    private void BackToObjects(object sender, RoutedEventArgs e)
    {
        selectedObject = null;
        SetSearchSilently(objectSearchBeforeOpening);
        RebuildFilters();
        ApplyFilter();
        var view = SelectedView?.Id;
        var offset = objectScrollBeforeOpening;
        Dispatcher.InvokeAsync(() =>
        {
            if (BrowsingObjects && SelectedView?.Id == view)
                ObjectScrollViewer?.ScrollToVerticalOffset(offset);
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private ScrollViewer? ObjectScrollViewer =>
        ObjectList.Template.FindName("ObjectScroll", ObjectList) as ScrollViewer;

    private void SetSearchSilently(string value)
    {
        updatingFilters = true;
        try { SearchBox.Text = value; }
        finally { updatingFilters = false; }
    }

    private void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (updatingModList || !ReferenceEquals(e.Source, ModsList))
            return;

        if (BatchMode)
        {
            batchSelection.ExceptWith(e.RemovedItems.OfType<ModRow>().Select(row => BatchKey(row.Selection)));
            batchSelection.UnionWith(e.AddedItems.OfType<ModRow>().Select(row => BatchKey(row.Selection)));
        }
        OnModSelectionChanged();
    }

    private async void OnModSelectionChanged()
    {
        var selected = BatchMode ? null : ModsList.SelectedItem as ModRow;
        UpdateButtons();
        UpdateSelectionDetails(selected);
        await Task.WhenAll(LoadSelectedPreview(), LoadSelectedMetadata(selected));
    }

    private async void ChangeModInfo(object sender, RoutedEventArgs e)
    {
        if (busy || BatchMode || workspace is not { } current || profiles is not { } store
            || ModsList.SelectedItem is not ModRow { Entry: { } entry })
            return;

        await Run(async () =>
        {
            var archiveLibrary = library;
            ArchivedMod[] packages = [];
            string? archiveWarning = null;
            if (archiveLibrary is not null)
            {
                try
                {
                    packages = await Task.Run(() =>
                    {
                        current.ValidateArchiveDirectory(archiveLibrary.DirectoryPath);
                        return archiveLibrary.FindCopies(entry.DisplayName);
                    });
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    archiveWarning = FormatText("CouldNotCheckForMatchingArchives", error.Message);
                }
            }
            var matches = await TryScanModHashes(() => current.ValidateModDirectory(entry), entry.DisplayName);
            var dialog = new ModCategoryDialog(entry, packages.Length, matches, session.AutoFillEditHash,
                enabled => SaveSession(session with { AutoFillEditHash = enabled })) { Owner = this };
            if (dialog.ShowDialog() != true || dialog.Selection is not { } option)
            {
                OperationStatus = archiveWarning ?? TextFor("ModInformationEditCanceled");
                return;
            }

            var archive = dialog.SyncArchive && archiveLibrary is not null ? new ArchiveRenameRequest(archiveLibrary, packages) : null;
            try
            {
                var description = dialog.Description;
                var note = FormatText("ModCategoryUpdated", ModNaming.CategoryLabel(option.Category));
                if (archive is not null)
                    note += FormatText("RenamedMatchingArchives", packages.Length);
                var item = new HistoryItem(HistoryAction.EditInfo, HistoryResult.Success, entry.DisplayName, Before: entry.Name);
                var renamed = await WriteWithHistory(current, item, () => store.Rename(entry, option, description, archive),
                    result => result.After == result.Before ? item with { Result = HistoryResult.Skipped, Note = TextFor("TheFolderNameWasKept") }
                        : item with { After = result.After, Note = note });
                if (renamed.After == renamed.Before)
                {
                    OperationStatus = FormatText("ModInformationSaved", archiveWarning);
                    return;
                }
                (string Category, CatalogObject? Object)? target = !BrowsingFavorites && !BrowsingSensitive
                    ? (option.Category, option.Object) : null;
                await RefreshAfterWrite(current, new ModSelection(renamed.After), FormatText("UpdatedModInformation", renamed.After, note, archiveWarning),
                    refreshArchives: archive is not null, refreshFavorites: true, navigateTo: target);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
            {
                await RefreshAfterWrite(current, SelectedMod, error.Message, refreshArchives: archive is not null, refreshFavorites: true);
            }
            finally
            {
                profileJournal = await Task.Run(store.Journal);
            }
        });
    }

    private void UpdateButtons()
    {
        var row = BatchMode ? null : ModsList.SelectedItem as ModRow;
        var selected = row?.Entry;
        var archived = row?.IsArchived == true;
        DetailFavoriteButton.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        DetailFavoriteButton.IsEnabled = !busy;
        DetailSensitiveButton.IsEnabled = !busy;
        var canEditPreview = !busy && workspace is not null && selected is not null;
        PastePreviewButton.IsEnabled = canEditPreview;
        RefreshButton.IsEnabled = !busy && workspace is not null;
        EmptyOpenButton.IsEnabled = !busy;
        ImportButton.IsEnabled = !busy && snapshot?.SupportsToggling == true;
        EmptyImportButton.IsEnabled = ImportButton.IsEnabled;
        WorkspaceButton.IsEnabled = !busy;
        SettingsButton.IsEnabled = !busy;
        var writable = !busy && !profileJournal.HasPending && selected?.CanToggle == true;
        ArchiveButton.IsEnabled = writable && library is not null;
        DeleteInstalledButton.IsEnabled = writable;
        DeleteInstalledButton.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        DetailActions.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        InstalledActions.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        ArchivedActions.Visibility = archived ? Visibility.Visible : Visibility.Collapsed;
        RestoreSelectedButton.IsEnabled = archived && ImportButton.IsEnabled && library is not null && !profileJournal.HasPending;
        DeleteSelectedArchiveButton.IsEnabled = archived && !busy && library is not null;
        DeleteSelectedArchiveButton.Visibility = archived ? Visibility.Visible : Visibility.Collapsed;
        PreviewActions.Visibility = selected is null ? Visibility.Collapsed : Visibility.Visible;
        UpdatePreviewDeleteButton();
        ToggleButton.IsEnabled = writable && profiles is not null;
        ToggleButton.Content = selected?.Disabled == false ? TextFor("Disable") : TextFor("Enable");
        CategoryEditButton.IsEnabled = writable && profiles is not null;
        DetailFileActions.Visibility = row is null ? Visibility.Collapsed : Visibility.Visible;
        OpenModLocationButton.IsEnabled = !busy;
        var hasCounterpart = row is not null && Counterparts(row).Any();
        OpenCounterpartButton.Visibility = hasCounterpart ? Visibility.Visible : Visibility.Collapsed;
        OpenCounterpartButton.IsEnabled = !busy && hasCounterpart;
        OpenCounterpartButton.Content = archived ? TextFor("LocateWorkspaceCopy") : TextFor("LocateArchive");
        UpdateBatchButtons();
        UpdateProfileButtons();
    }
}
