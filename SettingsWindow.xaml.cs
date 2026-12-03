using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using Microsoft.Win32;

namespace ModManager;

public partial class SettingsWindow : Window
{
    private readonly Func<(string? Workspace, string? CustomArchive, string? Archive)> location;
    private readonly Func<bool, bool> saveImportMode;
    private readonly Func<bool, bool> saveDoubleClickToggle;
    private readonly Func<bool, bool> saveSensitiveMode;
    private readonly Func<bool, bool> savePreviewDeletePreference;
    private readonly Func<bool, bool> saveObjectFilterExpansionPreference;
    private readonly Func<bool, bool, bool> saveEmptyVisibility;
    private readonly Func<string, string?> saveLanguage;
    private readonly Action resetLayout;
    private readonly Action openArchiveFolder;
    private readonly Func<Guid?, OperationHistoryView?> createHistory;
    private readonly Func<string, Task> changeWorkspace;
    private readonly Func<string?, Task> changeArchive;
    private readonly Func<string, bool> saveAppearance;
    private string appearance;
    private bool directImport;
    private bool syncingImport = true;
    private bool changingArchive;
    private bool syncingLanguage = true;
    private string languagePreference;

    internal SettingsWindow(Func<(string? Workspace, string? CustomArchive, string? Archive)> location, AppSession preferences,
        Func<bool, bool> saveImportMode, Action resetLayout, Action openArchiveFolder,
        Func<Guid?, OperationHistoryView?> createHistory, Func<string, Task> changeWorkspace, Func<string?, Task> changeArchive,
        Func<bool, bool> saveDoubleClickToggle, Func<string, string?> saveLanguage,
        Func<bool, bool> saveSensitiveMode, Func<bool, bool> savePreviewDeletePreference,
        Func<bool, bool> saveObjectFilterExpansionPreference, Func<string, bool> saveAppearance,
        Func<bool, bool, bool> saveEmptyVisibility)
    {
        this.saveAppearance = saveAppearance;
        appearance = preferences.Appearance is "Light" or "Dark" ? preferences.Appearance : "System";
        this.location = location;
        directImport = preferences.ImportToUnclassified;
        this.saveImportMode = saveImportMode;
        this.saveDoubleClickToggle = saveDoubleClickToggle;
        this.saveSensitiveMode = saveSensitiveMode;
        this.savePreviewDeletePreference = savePreviewDeletePreference;
        this.saveObjectFilterExpansionPreference = saveObjectFilterExpansionPreference;
        this.saveEmptyVisibility = saveEmptyVisibility;
        this.saveLanguage = saveLanguage;
        languagePreference = NormalizeLanguagePreference(preferences.Language);
        this.resetLayout = resetLayout;
        this.openArchiveFolder = openArchiveFolder;
        this.createHistory = createHistory;
        this.changeWorkspace = changeWorkspace;
        this.changeArchive = changeArchive;
        Language = XmlLanguage.GetLanguage(LanguageCode);
        InitializeComponent();
        AppearanceChoice.SelectedValue = appearance;
        ImportMode.SelectedIndex = directImport ? 1 : 0;
        DoubleClickToggleOption.IsChecked = preferences.DoubleClickToggleEnabled;
        GentlemanModeOption.IsChecked = preferences.HideSensitiveMods;
        SkipPreviewDeleteConfirmationOption.IsChecked = preferences.SkipPreviewDeleteConfirmation;
        RememberObjectFilterExpansionOption.IsChecked = preferences.RememberObjectFilterExpansion;
        HideEmptyCategoriesOption.IsChecked = preferences.HideEmptyCategories;
        HideEmptyObjectsOption.IsChecked = preferences.HideEmptyObjects;
        LanguageChoice.SelectedValue = languagePreference;
        syncingLanguage = false;
        syncingImport = false;
        UpdateArchiveControls();
    }

    private void UpdateArchiveControls()
    {
        var (workspace, customArchive, archive) = location();
        WorkspacePath.Text = workspace is null ? TextFor("NoWorkspaceSelected") : FormatText("WorkspacePathLabel", workspace);
        ArchivePath.Text = FormatText("ArchivePathLabel", customArchive ?? "GIMI/Archive");
        ChooseArchiveButton.IsEnabled = HistoryButton.IsEnabled = workspace is not null;
        DefaultArchiveButton.IsEnabled = workspace is not null && customArchive is not null;
        OpenArchiveButton.IsEnabled = archive is not null;
    }

    private async void ChooseArchive(object sender, RoutedEventArgs e)
    {
        var (workspacePath, _, archivePath) = location();
        var picker = new OpenFolderDialog
        {
            Title = TextFor("ChooseArchiveLocation"),
            InitialDirectory = Directory.Exists(archivePath) ? archivePath : workspacePath
        };
        if (picker.ShowDialog(this) == true)
            await SetArchive(picker.FolderName);
    }

    private async void UseDefaultArchive(object sender, RoutedEventArgs e)
    {
        await SetArchive(null);
    }

    private Task SetArchive(string? path) => ChangeLocation(() => changeArchive(path));

    private async void ChooseWorkspace(object sender, RoutedEventArgs e)
    {
        var picker = new OpenFolderDialog { Title = TextFor("ChooseAGIMIWorkspace"), InitialDirectory = location().Workspace };
        if (picker.ShowDialog(this) == true)
            await ChangeLocation(() => changeWorkspace(picker.FolderName));
    }

    private async Task ChangeLocation(Func<Task> change)
    {
        if (changingArchive)
            return;
        changingArchive = true;
        Sections.IsEnabled = CloseButton.IsEnabled = false;
        try
        {
            await change();
            UpdateArchiveControls();
        }
        finally
        {
            changingArchive = false;
            Sections.IsEnabled = CloseButton.IsEnabled = true;
        }
    }

    private void OpenArchiveFolder(object sender, RoutedEventArgs e) => openArchiveFolder();

    private void ImportModeChanged(object sender, RoutedEventArgs e)
    {
        if (syncingImport || ImportMode.SelectedIndex is not (0 or 1))
            return;

        var selected = ImportMode.SelectedIndex == 1;
        if (saveImportMode(selected))
        {
            directImport = selected;
            return;
        }
        syncingImport = true;
        ImportMode.SelectedIndex = directImport ? 1 : 0;
        syncingImport = false;
    }

    private void DoubleClickToggleChanged(object sender, RoutedEventArgs e)
    {
        var enabled = DoubleClickToggleOption.IsChecked == true;
        if (!saveDoubleClickToggle(enabled))
            DoubleClickToggleOption.IsChecked = !enabled;
    }

    private void GentlemanModeChanged(object sender, RoutedEventArgs e)
    {
        var enabled = GentlemanModeOption.IsChecked == true;
        if (!saveSensitiveMode(enabled))
            GentlemanModeOption.IsChecked = !enabled;
    }

    private void PreviewDeletePreferenceChanged(object sender, RoutedEventArgs e)
    {
        var skip = SkipPreviewDeleteConfirmationOption.IsChecked == true;
        if (!savePreviewDeletePreference(skip))
            SkipPreviewDeleteConfirmationOption.IsChecked = !skip;
    }

    private void ObjectFilterExpansionPreferenceChanged(object sender, RoutedEventArgs e)
    {
        var remember = RememberObjectFilterExpansionOption.IsChecked == true;
        if (!saveObjectFilterExpansionPreference(remember))
            RememberObjectFilterExpansionOption.IsChecked = !remember;
    }

    private void EmptyVisibilityChanged(object sender, RoutedEventArgs e)
    {
        if (!saveEmptyVisibility(HideEmptyCategoriesOption.IsChecked == true, HideEmptyObjectsOption.IsChecked == true)
            && sender is CheckBox option)
            option.IsChecked = option.IsChecked != true;
    }

    private void AppearanceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (AppearanceChoice.SelectedValue is not string selected || selected == appearance)
            return;
        if (saveAppearance(selected))
            appearance = selected;
        else
            AppearanceChoice.SelectedValue = appearance;
    }

    private void LanguageChanged(object sender, RoutedEventArgs e)
    {
        if (syncingLanguage || LanguageChoice.SelectedValue is not string selected || selected == languagePreference)
            return;

        var warning = saveLanguage(selected);
        if (warning is null)
        {
            languagePreference = selected;
            Language = XmlLanguage.GetLanguage(LanguageCode);
            LanguageError.Visibility = Visibility.Collapsed;
            UpdateArchiveControls();
            return;
        }

        LanguageError.Text = warning;
        LanguageError.Visibility = Visibility.Visible;
        syncingLanguage = true;
        LanguageChoice.SelectedValue = languagePreference;
        syncingLanguage = false;
    }

    private void ResetLayout(object sender, RoutedEventArgs e) => resetLayout();

    private void ShowHistory(object sender, RoutedEventArgs e) => OpenHistoryPage();

    internal void OpenHistoryPage(Guid? taskId = null)
    {
        if (createHistory(taskId) is not { } view)
            return;

        SettingsPage.Visibility = Visibility.Collapsed;
        HistoryPage.Content = view;
        HistoryPage.Visibility = BackToSettingsButton.Visibility = Visibility.Visible;
        PageTitle.Text = TextFor("OperationHistory");
        BackToSettingsButton.Focus();
    }

    private void BackToSettings(object sender, RoutedEventArgs e)
    {
        HistoryPage.Content = null;
        HistoryPage.Visibility = BackToSettingsButton.Visibility = Visibility.Collapsed;
        SettingsPage.Visibility = Visibility.Visible;
        PageTitle.SetResourceReference(TextBlock.TextProperty, "Loc.Settings");
        HistoryButton.Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (changingArchive)
            e.Cancel = true;
    }
}
