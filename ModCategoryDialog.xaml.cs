using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ModManager;

public partial class ModCategoryDialog : Window
{
    private readonly string currentName;
    private readonly Func<bool, string?> saveAutoFill;
    private readonly IReadOnlyList<ModCategoryOption> options = ModNaming.CreateOptions();
    private sealed record HashSuggestion(ModCategoryOption Option, string Caption);
    private readonly HashSuggestion[] suggestions;
    internal enum ImportDismissal { Cancel, Skip, SkipRemaining }

    internal ModCategoryDialog(ModEntry entry, int archiveCount, ModAnchorMatches? matches,
        bool autoFill, Func<bool, string?> saveAutoFill)
        : this(entry.Name, matches, autoFill, saveAutoFill, null, false)
    {
        if (archiveCount > 0)
        {
            SyncArchiveOption.Visibility = Visibility.Visible;
            SyncArchiveOption.ToolTip = FormatText("AlsoRenameTheMatchingArchiveS", archiveCount);
        }
    }

    internal ModCategoryDialog(ModWorkspace.PreparedImport prepared, ModAnchorMatches? matches, bool hasMore,
        bool autoFill, Func<bool, string?> saveAutoFill)
        : this(prepared.ProposedName, matches, autoFill, saveAutoFill, prepared, hasMore) { }

    private ModCategoryDialog(string name, ModAnchorMatches? matches, bool autoFill, Func<bool, string?> saveAutoFill,
        ModWorkspace.PreparedImport? prepared, bool hasMore)
    {
        currentName = name;
        this.saveAutoFill = saveAutoFill;
        InitializeComponent();
        CurrentName.Text = currentName;
        CategoryChoice.ItemsSource = ClassificationResources.Categories
            .Where(category => category.Id != ClassificationResources.AllCategory).ToArray();
        var current = ModNaming.Classify(ModNaming.BareName(currentName));
        var description = ModNaming.Description(currentName);
        if (prepared is not null)
        {
            Title = DialogHeading.Text = TextFor("EditImportedModInfo");
            CancelButton.Content = TextFor("CancelImport");
            CancelButton.ToolTip = TextFor("CancelStagedImportHint");
            ApplyButton.Content = TextFor("SaveInfo");
            SkipButton.Visibility = Visibility.Visible;
            SkipRemainingButton.Visibility = hasMore ? Visibility.Visible : Visibility.Collapsed;

            var source = ModNaming.Classify(prepared.SourceName);
            var named = source.Prefix is not null ? source : ModNaming.Classify(prepared.InputName);
            current = named.Prefix is not null ? named : current;
            if (source.Prefix is not null)
                description = ModNaming.Description(prepared.SourceName);
        }

        var byObject = options.Where(option => option.Object is not null).ToDictionary(option => option.Object!.Id);
        suggestions = matches is null ? []
            : [.. matches.Matches.Select(item => new HashSuggestion(byObject[item.Id], FormatText("ExactMatch", item.Label))),
                .. matches.SharedCandidates.Select(item => new HashSuggestion(byObject[item.Id], FormatText("SharedHash", item.Label)))];
        SuggestedObjects.ItemsSource = suggestions;
        SuggestionNotice.Text = matches is null ? TextFor("CouldNotLoadHashSuggestionsYouCanStill")
            : !matches.Complete ? TextFor("SomeINIFilesCouldNotBeReadReview")
            : suggestions.Length == 0 ? TextFor("NoMatchingCharactersOutfitsOrWeapons") : TextFor("SelectASuggestionToFillInTheCategory");
        AutoFillFirstMatch.IsEnabled = suggestions.Length > 0;
        AutoFillFirstMatch.IsChecked = autoFill;
        ChooseCategory(current.Category, current.Object?.Id);
        DescriptionInput.Text = ModNaming.LimitDescriptionInput(description);
        if (autoFill)
            FillFirstMatch();
        UpdatePreview();
        Loaded += (_, _) => Search.Focus();
    }

    internal ModCategoryOption? Selection => CategoryChoice.SelectedItem is CatalogCategory category
        ? category.IsObjectCategory
            ? ObjectChoice.SelectedItem as ModCategoryOption
            : options.FirstOrDefault(option => option.Category == category.Id)
        : null;
    internal string Description => DescriptionInput.Text;
    internal bool SyncArchive => SyncArchiveOption.IsChecked == true;
    internal ImportDismissal Dismissal { get; private set; }

    private void SelectSuggestion(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: HashSuggestion suggestion })
            ChooseResult(suggestion.Option);
    }

    private void AutoFillChanged(object sender, RoutedEventArgs e)
    {
        var enabled = AutoFillFirstMatch.IsChecked == true;
        var warning = saveAutoFill(enabled);
        AutoFillSaveError.Text = warning ?? "";
        AutoFillSaveError.Visibility = warning is null ? Visibility.Collapsed : Visibility.Visible;
        if (warning is not null)
            AutoFillFirstMatch.IsChecked = !enabled;
        else if (enabled)
            FillFirstMatch();
    }

    private void FillFirstMatch()
    {
        if (suggestions.FirstOrDefault()?.Option is { } match)
            ChooseCategory(match.Category, match.Object?.Id);
    }

    private void SkipItem(object sender, RoutedEventArgs e)
    {
        Dismissal = ImportDismissal.Skip;
        DialogResult = false;
    }

    private void SkipRest(object sender, RoutedEventArgs e)
    {
        Dismissal = ImportDismissal.SkipRemaining;
        DialogResult = false;
    }

    private void ChooseCategory(string categoryId, string? objectId)
    {
        CategoryChoice.SelectedItem = CategoryChoice.Items.OfType<CatalogCategory>().First(category => category.Id == categoryId);
        if (objectId is not null)
            ObjectChoice.SelectedItem = ObjectChoice.Items.OfType<ModCategoryOption>().FirstOrDefault(option => option.Object?.Id == objectId);
    }

    private void CategoryChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ApplyButton is null)
            return;

        SearchPopup.IsOpen = false;
        var category = CategoryChoice.SelectedItem as CatalogCategory;
        var needsObject = category?.IsObjectCategory == true;
        ObjectField.Visibility = needsObject ? Visibility.Visible : Visibility.Collapsed;
        ObjectChoice.ItemsSource = needsObject
            ? options.Where(option => option.Category == category!.Id).ToArray() : [];
        UpdatePreview();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (SearchResults is null)
            return;

        var query = Search.Text.Trim();
        SearchResults.ItemsSource = query.Length == 0 ? [] : options
            .Where(option => option.Matches(query))
            .OrderByDescending(option => option.Label.Equals(query, StringComparison.OrdinalIgnoreCase)
                || option.Prefix.Equals(query, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(option => option.Label.StartsWith(query, StringComparison.OrdinalIgnoreCase))
            .ToArray();
        SearchPopup.IsOpen = query.Length > 0;
    }

    private void SearchKeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SearchPopup.IsOpen)
        {
            SearchPopup.IsOpen = false;
            Search.Focus();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Enter && (SearchPopup.IsOpen || ReferenceEquals(sender, Search)))
        {
            if (SearchPopup.IsOpen && SearchResults.Items.Count > 0)
                ChooseResult((ModCategoryOption)(SearchResults.SelectedItem ?? SearchResults.Items[0]));
            e.Handled = true;
            return;
        }
        if (SearchResults.Items.Count == 0)
            return;

        if (e.Key is Key.Down or Key.Up)
        {
            SearchPopup.IsOpen = true;
            var offset = e.Key == Key.Down ? 1 : -1;
            SearchResults.SelectedIndex = Math.Clamp(SearchResults.SelectedIndex + offset, 0, SearchResults.Items.Count - 1);
            SearchResults.ScrollIntoView(SearchResults.SelectedItem);
            e.Handled = true;
        }
    }

    private void SearchResultClicked(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(SearchResults, source) is ListBoxItem { Content: ModCategoryOption option })
        {
            ChooseResult(option);
            e.Handled = true;
        }
    }

    private void ChooseResult(ModCategoryOption option)
    {
        SearchPopup.IsOpen = false;
        ChooseCategory(option.Category, option.Object?.Id);
        Search.Clear();
        DescriptionInput.Focus();
    }

    private void InputChanged(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(sender, DescriptionInput) && ModNaming.LimitDescriptionInput(Description) is { } limited
            && limited != Description)
        {
            var caret = DescriptionInput.CaretIndex;
            DescriptionInput.Text = limited;
            DescriptionInput.CaretIndex = Math.Min(caret, limited.Length);
            return;
        }
        if (ApplyButton is not null)
            UpdatePreview();
    }

    private void UpdatePreview()
    {
        ApplyButton.IsEnabled = false;
        DescriptionCount.Text = $"{ModNaming.DescriptionLength(Description)}/{ModNaming.MaxDescriptionLength}";
        ProposedName.Text = TextFor("SelectACategoryAndObject");
        Notice.Text = "";
        if (Selection is not { } option)
            return;

        try
        {
            var proposed = ModNaming.NameForInfo(currentName, option, Description);
            if (ModNaming.Description(proposed).Length == 0)
            {
                ProposedName.Text = proposed + TextFor("RandomValue");
                Notice.Text = TextFor("ARandomHexadecimalValueIsGeneratedWhenThe");
            }
            else
            {
                ProposedName.Text = proposed;
                Notice.Text = TextFor("LettersAndNumbersAreKeptOtherCharactersBecome");
            }
            ApplyButton.IsEnabled = true;
        }
        catch (InvalidOperationException error)
        {
            ProposedName.Text = error.Message;
        }
    }

    private void Apply(object sender, RoutedEventArgs e)
    {
        if (ApplyButton.IsEnabled)
            DialogResult = true;
    }
}
