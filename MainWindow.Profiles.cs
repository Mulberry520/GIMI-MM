using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ModManager;

public partial class MainWindow
{
    private ModProfiles? profiles;
    private ProfileJournal profileJournal = new();
    private sealed record ProfileMenuRow(string Name, bool CanApply);

    private async Task<string?> LoadProfiles(ModWorkspace current)
    {
        profiles = null;
        profileJournal = new();
        ProfileList.ItemsSource = null;
        var candidate = new ModProfiles(current);
        try
        {
            var saved = await Task.Run(candidate.List);
            profileJournal = await Task.Run(candidate.Journal);
            profiles = candidate;
            ShowProfiles(saved);
            return !profileJournal.HasPending
                ? null : TextFor("AnInterruptedOperationWasDetectedUseRecoverInterrupted");
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return FormatText("CouldNotReadPresets", error.Message);
        }
    }

    private void ShowProfiles(ModProfile[] list)
    {
        var canApply = !profileJournal.HasPending && snapshot?.SupportsToggling == true;
        ProfileList.ItemsSource = list.Select(profile => new ProfileMenuRow(profile.Name, canApply)).ToArray();
        ProfilesEmpty.Visibility = list.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void OpenProfiles(object sender, RoutedEventArgs e)
    {
        if (busy || profiles is not { } store)
            return;
        var loaded = false;
        await Run(async () =>
        {
            profileJournal = await Task.Run(store.Journal);
            ShowProfiles(await Task.Run(store.List));
            OperationStatus = TextFor("WorkspacePresetsLoaded");
            loaded = true;
        });
        ProfilesPopup.IsOpen = loaded;
    }

    private async void SaveProfile(object sender, RoutedEventArgs e) => await OpenProfileEditor(null, captureCurrent: true);
    private async void NewProfile(object sender, RoutedEventArgs e) => await OpenProfileEditor(null, captureCurrent: false);

    private async void EditSavedProfile(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ProfileMenuRow row })
            await OpenProfileEditor(row.Name, captureCurrent: false);
    }

    private Task OpenProfileEditor(string? name, bool captureCurrent)
    {
        if (busy || profiles is not { } store || workspace is not { } current)
            return Task.CompletedTask;

        ProfilesPopup.IsOpen = false;
        return Run(async () =>
        {
            var data = await ReadPreset(current, store, name);
            var editor = new ProfileEditorWindow(data, captureCurrent) { Owner = this };
            if (editor.ShowDialog() != true)
            {
                OperationStatus = data.VisibleRenameCount == 0 ? TextFor("PresetClosed") :
                    FormatText("UpdatedRenamedReferencesInThePreset", data.VisibleRenameCount);
                return;
            }

            if (editor.DeleteRequested && data.Profile is { } original)
            {
                await WriteWithHistory(current, new HistoryItem(HistoryAction.DeleteProfile, HistoryResult.Success, original.Name),
                    () => store.Delete(original));
                OperationStatus = FormatText("DeletedPreset", original.Name);
            }
            else
            {
                var nameToSave = editor.SavedName;
                var enabled = editor.EnabledNames;
                var asCopy = editor.SaveAsCopy;
                var hideSensitive = HideSensitiveMods;
                var item = new HistoryItem(HistoryAction.SaveProfile, HistoryResult.Success, nameToSave);
                var profile = await WriteWithHistory(current, item,
                    () => store.SaveEdited(nameToSave, data.Profile, enabled, asCopy, hideSensitive),
                    saved => item with { Note = FormatText("PresetEnabledCount", hideSensitive ? enabled.Length : saved.EnabledMods.Length),
                        Before = data.Profile?.Name, After = saved.Name });
                OperationStatus = FormatText("PresetSavedSummary", profile.Name, enabled.Length);
            }
            ShowProfiles(await Task.Run(store.List));
        });
    }

    private async Task<ProfileEditorData> ReadPreset(ModWorkspace current, ModProfiles store, string? name, bool linkRenameToStatus = true)
    {
        var archiveLibrary = library;
        var hideSensitive = HideSensitiveMods;
        var data = await Task.Run(() => store.OpenEditor(name, archiveLibrary, hideSensitive));
        if (data.Renamed.Length > 0)
            await RecordHistory(current, HistoryAction.SaveProfile, data.Renamed.Select(change =>
                new HistoryItem(HistoryAction.SaveProfile, HistoryResult.Success, change.After, TextFor("UpdatedPresetReferencesUsingOperationHistory"),
                    change.Before, change.After)), name, linkToStatus: linkRenameToStatus);
        return data;
    }

    private async void ApplyProfile(object sender, RoutedEventArgs e)
    {
        if (busy || profiles is not { } store || workspace is not { } current
            || sender is not Button { DataContext: ProfileMenuRow { CanApply: true } row })
            return;

        ProfilesPopup.IsOpen = false;
        await Run(async () =>
        {
            var archiveLibrary = library;
            var hideSensitive = HideSensitiveMods;
            ProfilePlan plan;
            ModProfile profile;
            try
            {
                profile = (await ReadPreset(current, store, row.Name, linkRenameToStatus: false)).Profile!;
                plan = await Task.Run(() => store.Plan(profile, archiveLibrary, hideSensitive));
            }
            catch (Exception error) when (IsOperationError(error))
            {
                await RecordHistory(current, HistoryAction.ApplyProfile,
                    [new(HistoryAction.ApplyProfile, HistoryResult.Failed, row.Name, error.Message)], row.Name);
                throw;
            }
            var requested = profile.EnabledMods.Select(id => ModWorkspace.DisabledPrefix + id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);
            var records = SwitchHistory(HistoryAction.ApplyProfile, plan, plan.Skipped, requested);
            var lines = plan.VisibleChanges.Select(DescribeSwitch)
                .Concat(DescribeSkipped(plan.Skipped))
                .Concat(plan.Blockers.Select(item => FormatText("Blocked", item)));
            var visibleChangeCount = plan.VisibleChanges.Count();
            var stats = FormatText("PresetPlanSummary", visibleChangeCount, plan.Skipped.Length, plan.Blockers.Length);
            var noChangeMessage = plan.Skipped.Length > 0
                ? TextFor("PresetNoChangesSeeSkipped") : TextFor("TheCurrentModStatesAlreadyMatchThePreset");
            if (plan.Changes.Length == 0 && plan.Blockers.Length == 0)
                stats = $"{noChangeMessage} {stats}";
            var canApply = plan.Changes.Length > 0 && plan.Blockers.Length == 0;
            if (!ConfirmProfilePlan(profile.Name, stats, lines, canApply))
            {
                if (!canApply)
                    await RecordHistory(current, HistoryAction.ApplyProfile, records.Length > 0 ? records :
                        [new(HistoryAction.ApplyProfile, HistoryResult.Skipped, profile.Name, noChangeMessage)], profile.Name);
                OperationStatus = stats;
                return;
            }

            await RunProfileWrite(current, store, () => store.Apply(profile, plan, archiveLibrary, hideSensitive),
                FormatText("AppliedPresetChangedSkipped", profile.Name, visibleChangeCount, plan.Skipped.Length),
                HistoryAction.ApplyProfile, records, profile.Name, includesHiddenChanges: visibleChangeCount != plan.Changes.Length);
        });
    }

    private async void RecoverProfileOperation(object sender, RoutedEventArgs e)
    {
        if (busy || profiles is not { } store || workspace is not { } current || !profileJournal.HasPending)
            return;

        ProfilesPopup.IsOpen = false;
        await Run(async () =>
        {
            var lines = profileJournal.Pending is { } steps
                ? steps.Select(step => FormatText("Revert", step.Before))
                : [FormatText("VerifyRename", profileJournal.PendingRename!.Before, profileJournal.PendingRename.After)];
            if (profileJournal.PendingArchiveRename is { } archive)
                lines = lines.Concat(archive.Changes.Select(change => FormatText("VerifyArchive", change.Before.Name, change.After)));
            if (HideSensitiveMods)
                lines = [];
            if (!ConfirmProfilePlan(TextFor("RecoverInterruptedOperation"), TextFor("ConfirmToVerifyAndRecoverTheLastInterrupted"), lines, canApply: true))
                return;

            var records = profileJournal.Pending is { } changes
                ? changes.Select(change => new HistoryItem(HistoryAction.Recover, HistoryResult.Success,
                    ModNaming.BareName(change.Before), TextFor("VerifiedThatThePreviousStateWasRestored"), change.After, change.Before)).ToArray()
                : [new(HistoryAction.Recover, HistoryResult.Success, ModNaming.BareName(profileJournal.PendingRename!.Before),
                    TextFor("FoldersAndReferencesVerified"), profileJournal.PendingRename.Before, profileJournal.PendingRename.After)];
            await RunProfileWrite(current, store, store.Recover, TextFor("TheLastInterruptedOperationWasHandled"), HistoryAction.Recover, records);
            ShowProfiles(await Task.Run(store.List));
        });
    }

    private async Task RunProfileWrite(ModWorkspace current, ModProfiles store, Action write, string success,
        HistoryAction kind, HistoryItem[] records, string? context = null, string? selectedName = null,
        bool includesHiddenChanges = false)
    {
        try
        {
            try { await Task.Run(write); }
            catch (Exception error) when (IsOperationError(error))
            {
                await RecordHistory(current, kind, records.Select(item => item.Result == HistoryResult.Success
                    ? item with { Result = HistoryResult.Failed, After = null, Note = error.Message } : item), context);
                throw;
            }
            foreach (var item in records)
                if (item.Result == HistoryResult.Success && item.Action is HistoryAction.Enable or HistoryAction.Disable
                    && item.Before is { } before && item.After is { } after)
                    MoveBatchSelection(new(before), new(after));
            await RecordHistory(current, kind, records, context);
            var selection = selectedName is null ? SelectedMod : new ModSelection(selectedName);
            await RefreshAfterWrite(current, selection, success + TextFor("UseTheConfiguredInGameShortcutToReload"),
                refreshArchives: kind == HistoryAction.Recover, refreshFavorites: kind == HistoryAction.Recover);
        }
        catch (Exception error) when (IsOperationError(error))
        {
            var message = HideSensitiveMods && kind == HistoryAction.Recover ? TextFor("SensitiveRecoveryFailed")
                : includesHiddenChanges ? TextFor("CouldNotCompleteModSwitch") : error.Message;
            await RefreshAfterWrite(current, SelectedMod, message,
                refreshArchives: kind == HistoryAction.Recover, refreshFavorites: kind == HistoryAction.Recover);
            MessageBox.Show(this, message, TextFor("PresetChangeResults"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        finally
        {
            profileJournal = await Task.Run(store.Journal);
        }
    }

    private static HistoryItem[] SwitchHistory(HistoryAction kind, ProfilePlan plan, OperationNotice[] skipped,
        HashSet<string>? requested = null)
    {
        var blocked = plan.Blockers.Length > 0;
        var changes = plan.Changes.Select(change => new HistoryItem(
            ModNaming.IsDisabled(change.After) ? HistoryAction.Disable : HistoryAction.Enable,
            blocked ? HistoryResult.Skipped : HistoryResult.Success, ModNaming.BareName(change.Before),
            blocked ? TextFor("TheEntireSwitchWasBlocked")
                : requested is not null && !requested.Contains(change.Before)
                    ? TextFor(kind == HistoryAction.ApplyProfile ? "DisabledBecauseNotInPreset" : "DisabledAutomaticallyWhenSwitchingModsForTheSame")
                    : null,
            change.Before, blocked ? null : change.After));
        return [.. changes, .. HistoryItem.Skipped(kind, skipped),
            .. plan.Blockers.Select(reason => new HistoryItem(kind, HistoryResult.Failed, TextFor("SwitchBlocked"), reason))];
    }

    private static string DescribeSwitch(ProfileChange change) =>
        FormatText(ModNaming.IsDisabled(change.After) ? "PlanDisableItem" : "PlanEnableItem",
            ModNaming.ForDisplay(change.After).FullName);

    private bool ConfirmProfilePlan(string title, string summary, IEnumerable<string> lines, bool canApply,
        string? confirmLabel = null, UIElement? options = null)
    {
        var dialog = new Window
        {
            Owner = this, Title = title, Width = 550, Height = 420, MinWidth = 390, MinHeight = 270,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false
        };
        var layout = new DockPanel { Margin = new Thickness(14) };
        var header = new TextBlock { Text = summary, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        DockPanel.SetDock(header, Dock.Top);
        layout.Children.Add(header);
        if (options is not null)
        {
            DockPanel.SetDock(options, Dock.Top);
            layout.Children.Add(options);
        }
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 8, 0, 0)
        };
        DockPanel.SetDock(buttons, Dock.Bottom);
        layout.Children.Add(buttons);
        if (canApply)
        {
            var confirm = new Button { Content = confirmLabel ?? TextFor("ConfirmSwitch"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 8, 0) };
            confirm.Click += (_, _) => dialog.DialogResult = true;
            buttons.Children.Add(confirm);
        }
        buttons.Children.Add(new Button { Content = canApply ? TextFor("Cancel") : TextFor("Close"), IsCancel = true, Padding = new Thickness(10, 4, 10, 4) });
        layout.Children.Add(new ListBox { ItemsSource = lines.ToArray() });
        dialog.Content = layout;
        return dialog.ShowDialog() == true;
    }

    private void UpdateProfileButtons()
    {
        var available = !busy && profiles is not null;
        var pending = profileJournal.HasPending;
        ProfilesButton.IsEnabled = available;
        ProfileSaveButton.IsEnabled = available && !pending && snapshot?.SupportsToggling == true;
        ProfileNewButton.IsEnabled = available && !pending;
        ProfileRecoveryButton.Visibility = pending ? Visibility.Visible : Visibility.Collapsed;
        ProfileRecoveryButton.IsEnabled = available && pending;
    }
}
