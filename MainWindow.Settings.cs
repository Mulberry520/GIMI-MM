using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Markup;

namespace ModManager;

public partial class MainWindow
{
    private void OpenSettings(object sender, RoutedEventArgs e) => OpenSettingsWindow();

    private void OpenSettingsWindow(Guid? historyTaskId = null)
    {
        if (busy)
            return;

        var dialog = new SettingsWindow(
            () => (workspace?.Root, session.CustomArchivePath, library?.DirectoryPath), session,
            SaveDefaultImportMode, ResetWindowLayout, OpenSettingsArchiveFolder,
            task => workspace is { } current
                ? new OperationHistoryView(current, HideSensitiveMods, task) : null,
            OpenWorkspaceFolder, path => workspace is { } current ? SetArchiveLocation(current, path) : Task.CompletedTask,
            SaveDoubleClickToggle, SaveInterfaceLanguage, SaveSensitiveMode, SavePreviewDeletePreference,
            remember => SaveObjectFilterExpansionPreference(remember, announce: true), SaveAppearance, SaveEmptyVisibility)
        { Owner = this };
        if (historyTaskId is { } taskId)
            dialog.OpenHistoryPage(taskId);
        dialog.ShowDialog();
    }

    private bool SaveEmptyVisibility(bool hideCategories, bool hideObjects)
    {
        if (SaveSession(session with { HideEmptyCategories = hideCategories, HideEmptyObjects = hideObjects }) is { } warning)
        {
            OperationStatus = warning;
            return false;
        }
        var selection = SelectedMod;
        UpdateCategoryCounts(SelectedView?.Id);
        ApplyFilter(selection);
        return true;
    }

    private bool SaveAppearance(string choice)
    {
        if (SaveSession(session with { Appearance = choice }) is { } warning)
        {
            OperationStatus = warning;
            return false;
        }
        ((App)Application.Current).ApplyAppearance(choice);
        return true;
    }

    private bool SaveDefaultImportMode(bool importToUnclassified)
    {
        var warning = SaveSession(session with { ImportToUnclassified = importToUnclassified });
        OperationStatus = warning ?? TextFor("DefaultImportMethodSaved");
        return warning is null;
    }

    private bool SaveDoubleClickToggle(bool enabled)
    {
        var warning = SaveSession(session with { DoubleClickToggleEnabled = enabled });
        OperationStatus = warning ?? (enabled ? TextFor("DoubleClickToToggleModsIsEnabled") : TextFor("DoubleClickToToggleModsIsDisabled"));
        return warning is null;
    }

    private bool SavePreviewDeletePreference(bool skip)
    {
        var warning = SaveSession(session with { SkipPreviewDeleteConfirmation = skip });
        if (warning is null && !skip && Application.Current is App app)
            app.SkipPreviewDeleteConfirmationForRun = false;
        OperationStatus = warning ?? TextFor("PreviewDeleteConfirmationPreferenceSaved");
        return warning is null;
    }

    private bool SaveObjectFilterExpansionPreference(bool remember, bool announce)
    {
        var warning = SaveSession(session with
        {
            RememberObjectFilterExpansion = remember,
            CollapsedObjectFilterGroups = remember ? collapsedObjectFilterGroups.Order(StringComparer.Ordinal).ToArray() : null
        });
        if (warning is not null || announce)
            OperationStatus = warning ?? TextFor("ObjectFilterExpansionPreferenceSaved");
        return warning is null;
    }

    private string? SaveInterfaceLanguage(string language)
    {
        var warning = SaveSession(session with { Language = NormalizeLanguagePreference(language) });
        if (warning is not null)
            return warning;

        var selection = SelectedMod;
        UiText.ApplyLanguage(language);
        Language = XmlLanguage.GetLanguage(LanguageCode);
        UpdateCategoryCounts(SelectedView?.Id);
        facetPanels.Clear();
        RebuildFilters();

        updatingModList = true;
        try { ModsList.Items.Refresh(); }
        finally { updatingModList = false; }
        ObjectList.Items.Refresh();
        BatchSelectedList.Items.Refresh();
        ApplyFilter(selection);
        UpdateButtons();

        var row = BatchMode ? null : ModsList.SelectedItem as ModRow;
        UpdateSelectionDetails(row);
        if (row?.Entry is not null)
            _ = LoadSelectedMetadata(row);
        OperationStatus = TextFor("InterfaceLanguageUpdated");
        return null;
    }

    private void OpenSettingsArchiveFolder()
    {
        if (library?.DirectoryPath is not { } directory || !Directory.Exists(directory))
        {
            OperationStatus = TextFor("TheArchiveFolderIsUnavailableItWillBe");
            return;
        }
        try { Process.Start(new ProcessStartInfo { FileName = directory, UseShellExecute = true }); }
        catch (Win32Exception error) { OperationStatus = FormatText("CouldNotOpenTheArchiveFolder", error.Message); }
    }
}
