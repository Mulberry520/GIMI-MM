using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ModManager;

public partial class MainWindow
{
    private ArchiveLibrary? library;

    private async Task<string?> RecoverArchiveOperations(ModWorkspace current, ArchiveLibrary? selectedArchive)
    {
        try
        {
            var messages = await Task.Run(() => ArchiveLibrary.RecoverTransfers(current, selectedArchive));
            return messages.Length == 0 ? null : HideSensitiveMods ? TextFor("SensitiveRecoveryChecked") : string.Join(" ", messages);
        }
        catch (Exception error) when (IsOperationError(error))
        {
            return HideSensitiveMods ? TextFor("SensitiveRecoveryFailed") : FormatText("CouldNotCheckForInterruptedArchiveOrRestore", error.Message);
        }
    }

    private IEnumerable<ModRow> Counterparts(ModRow row) => VisibleLibraryRows.Where(other => other.IsArchived != row.IsArchived
        && other.DisplayName.Equals(row.DisplayName, StringComparison.OrdinalIgnoreCase));

    private void LocateCounterpart(object sender, RoutedEventArgs e)
    {
        if (busy || BatchMode || ModsList.SelectedItem is not ModRow row)
            return;

        var counterparts = Counterparts(row).ToArray();
        if ((counterparts.FirstOrDefault(visibleMods.Contains) ?? counterparts.FirstOrDefault()) is not { } target)
            return;

        if (visibleMods.Contains(target))
        {
            ModsList.SelectedItem = target;
            ModsList.ScrollIntoView(target);
            return;
        }

        updatingFilters = true;
        try
        {
            if (SelectedStatus is { } status && status != target.StatusKey)
                StateFilter.SelectedIndex = 0;
        }
        finally { updatingFilters = false; }
        ApplyFilter(target.Selection);
        if (ReferenceEquals(ModsList.SelectedItem, target))
            ModsList.ScrollIntoView(target);
    }

    private Task SetArchiveLocation(ModWorkspace current, string? customPath) => Run(async () =>
    {
        var change = new HistoryItem(HistoryAction.ChangeArchiveLocation, HistoryResult.Success, TextFor("ArchiveLocation"),
            Note: customPath is null ? TextFor("FollowsTheWorkspace") : TextFor("UsesAFixedPath"),
            Before: library?.DirectoryPath, After: customPath ?? ArchiveLibrary.DefaultPath(current.Root));
        var selected = await WriteWithHistory(current, change, () =>
        {
            var next = ArchiveLibrary.Open(current, customPath);
            sessionStore.Save(session with { CustomArchivePath = customPath is null ? null : next.DirectoryPath });
            return next;
        });
        session = session with { CustomArchivePath = customPath is null ? null : selected.DirectoryPath };
        if (!string.Equals(library?.DirectoryPath, selected.DirectoryPath, StringComparison.OrdinalIgnoreCase))
            batchSelection.RemoveWhere(key => key.IsArchived);
        library = selected;
        var selection = SelectedMod is { IsArchived: false } installed ? installed : (ModSelection?)null;
        var recovery = await RecoverArchiveOperations(current, selected);
        await RefreshAfterWrite(current, selection, FormatText("ArchiveLocationSetTo", selected.DirectoryPath, recovery),
            refreshArchives: true, refreshWorking: recovery is not null);
    });

    private async void ArchiveSelected(object sender, RoutedEventArgs e)
    {
        if (BatchMode)
        {
            var targets = GetBatchTargets(SelectedRows, SkipWorkingCopy);
            await ArchiveEntries(targets.Eligible.Select(row => row.Entry!).ToArray(), targets.Skipped);
            return;
        }
        await ArchiveEntries(SelectedRows.Select(row => row.Entry).OfType<ModEntry>().ToArray());
    }

    private Task ArchiveEntries(ModEntry[] entries, OperationNotice[]? skippedSelection = null)
    {
        if (workspace is not { } current || library is not { } currentLibrary || entries.Length == 0 || profileJournal.HasPending)
            return Task.CompletedTask;

        return Run(async () =>
        {
            var skipped = skippedSelection ?? [];
            (ModEntry Entry, ArchivedMod? Replacement)[] planned;
            try
            {
                planned = await Task.Run(() =>
                {
                    current.ValidateArchiveDirectory(currentLibrary.DirectoryPath);
                    return currentLibrary.PlanReplacements(entries);
                });
            }
            catch (Exception error) when (IsOperationError(error))
            {
                await RecordHistory(current, HistoryAction.Archive, entries.Select(entry =>
                    new HistoryItem(HistoryAction.Archive, HistoryResult.Failed, entry.DisplayName, error.Message, Path: entry.FullPath))
                    .Concat(HistoryItem.Skipped(HistoryAction.Archive, skipped)));
                throw;
            }

            var lines = planned.Select(item => item.Replacement is { } existing
                ? FormatText("Replace", ModNaming.ForDisplay(item.Entry.DisplayName).FullName, existing.Name)
                : FormatText("CreateArchive", ModNaming.ForDisplay(item.Entry.DisplayName).FullName)).Concat(DescribeSkipped(skipped));
            if (ConfirmArchiveFormat(FormatText("CompressModSIntoTheArchiveLibraryAnd", planned.Length) + SkipSummary(skipped), lines)
                is not { } format)
                return;

            string? formatWarning = null;
            if (session.PreferredArchiveFormat != format)
            {
                session = session with { PreferredArchiveFormat = format };
                formatWarning = SaveSession();
            }

            await ApplyFileActions(current, planned, TextFor("Archive"), HistoryAction.Archive, item =>
            {
                var name = ArchiveLibrary.PackageName(item.Entry.Name, format);
                return new(HistoryAction.Archive, HistoryResult.Success, item.Entry.DisplayName, Before: item.Entry.Name,
                    After: name, Path: Path.Combine(currentLibrary.DirectoryPath, name),
                    ReplacedArchive: item.Replacement is not null);
            }, (item, token) =>
            {
                var message = currentLibrary.Archive(current, item.Entry, item.Replacement, format, token);
                return (new ModSelection(ArchiveLibrary.PackageName(item.Entry.Name, format), IsArchived: true), message, null);
            }, skipped);
            if (formatWarning is not null)
                OperationStatus += $" {formatWarning}";
        });
    }

    private static string DescribeArchiveMod(ArchivedMod item) =>
        $"{ModNaming.ForDisplay(item.DisplayName).FullName} ({Path.GetExtension(item.Name).TrimStart('.')})";

    private ArchiveFormat? ConfirmArchiveFormat(string summary, IEnumerable<string> lines)
    {
        var options = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        var preferSevenZip = session.PreferredArchiveFormat == ArchiveFormat.SevenZip;
        var zip = ArchiveFormatOption(TextFor("ZipArchiveFormatDescription"));
        var sevenZip = ArchiveFormatOption(TextFor("ZUsuallySmallerFilesCompressionAndVerificationCan"));
        options.Children.Add(zip);
        options.Children.Add(sevenZip);
        zip.IsChecked = !preferSevenZip;
        sevenZip.IsChecked = preferSevenZip;

        if (!ConfirmProfilePlan(TextFor("ConfirmArchive"), summary, lines, canApply: true, confirmLabel: TextFor("ConfirmArchive"), options: options))
            return null;
        return sevenZip.IsChecked == true ? ArchiveFormat.SevenZip : ArchiveFormat.Zip;
    }

    private static RadioButton ArchiveFormatOption(string description) => new()
    {
        Content = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap },
        Margin = new Thickness(0, 3, 0, 3)
    };

    private async void RestoreSelectedArchive(object sender, RoutedEventArgs e)
    {
        if (workspace is not { } current || library is not { } currentLibrary || profileJournal.HasPending)
            return;

        var batch = BatchMode;
        var targets = batch ? RestoreTargets(SelectedRows) : DeleteArchiveTargets(SelectedRows);
        var items = targets.Eligible.Select(row => row.Archive!).ToArray();
        if (items.Length == 0)
            return;
        var keepArchiveSelected = SelectedStatus == "StatusArchived";
        await Run(async () =>
        {
            if (batch && !ConfirmProfilePlan(TextFor("BatchRestore"),
                    FormatText("RestoreModSToTheWorkspaceAsDisabled", items.Length) + SkipSummary(targets.Skipped),
                    items.Select(DescribeArchiveMod).Concat(DescribeSkipped(targets.Skipped)), true, TextFor("ConfirmRestore")))
                return;
            await ApplyFileActions(current, items, TextFor("Restore"), HistoryAction.Restore, item =>
                new(HistoryAction.Restore, HistoryResult.Success, item.DisplayName, Before: item.Name, Path: item.Path), (item, token) =>
            {
                var restored = currentLibrary.Restore(current, item, token);
                var selection = keepArchiveSelected ? new ModSelection(item.Name, IsArchived: true) : new ModSelection(restored);
                return (selection, FormatText("RestoredAsDisabledTheArchiveWasKept", item.DisplayName), restored);
            }, targets.Skipped);
        });
    }

    private async void DeleteSelectedArchive(object sender, RoutedEventArgs e)
    {
        if (workspace is not { } current || library is not { } currentLibrary)
            return;

        var targets = DeleteArchiveTargets(SelectedRows);
        var items = targets.Eligible.Select(row => row.Archive!).ToArray();
        if (items.Length == 0)
            return;
        await Run(async () =>
        {
            var dialog = new DeleteConfirmationDialog(this, TextFor("DeleteArchive"),
                FormatText("TheFollowingArchiveSWillBeDeleted", items.Length), TextFor("DeletionCannotBeUndone"),
                items.Select(DescribeArchiveMod), DescribeSkipped(targets.Skipped));
            if (dialog.ShowDialog() != true)
                return;

            await ApplyFileActions(current, items, TextFor("DeleteArchive"), HistoryAction.DeleteArchive, item =>
                new(HistoryAction.DeleteArchive, HistoryResult.Success, item.DisplayName, Path: item.Path), (item, _) =>
            {
                currentLibrary.Delete(current, item);
                return (null, TextFor("TheArchiveWasPermanentlyDeleted"), null);
            }, targets.Skipped);
        });
    }

    private async void DeleteInstalledMod(object sender, RoutedEventArgs e)
    {
        if (busy || workspace is not { } current || profileJournal.HasPending
            || ModsList.SelectedItem is not ModRow { Entry: { } entry } || BatchMode)
            return;

        var canArchive = library is not null;
        var dialog = new DeleteConfirmationDialog(this, TextFor("DeleteWorkspaceMod"),
            FormatText("DeleteWorkspaceModFormat", ModNaming.ForDisplay(entry.DisplayName).FullName),
            TextFor(canArchive ? "ConsiderArchivingBeforeDeletion" : "DeletionCannotBeUndone"), offerArchive: canArchive);
        if (dialog.ShowDialog() != true)
            return;
        if (dialog.ArchiveRequested)
            await ArchiveEntries([entry]);
        else
            await Run(async () => await ApplyFileActions(current, [entry], TextFor("Delete"), HistoryAction.DeleteMod, item =>
                new(HistoryAction.DeleteMod, HistoryResult.Success, item.DisplayName, Path: item.FullPath), (item, _) =>
            {
                current.Delete(item);
                return (null, TextFor("TheWorkspaceFolderWasPermanentlyDeleted"), null);
            }));
    }

    private async Task ApplyFileActions<T>(ModWorkspace current, T[] items, string verb, HistoryAction kind,
        Func<T, HistoryItem> describe, Func<T, CancellationToken, (ModSelection? Selection, string? Note, string? After)> action,
        OperationNotice[]? skipped = null)
    {
        var failures = new List<string>();
        var notes = new List<string>();
        var history = new List<HistoryItem>();
        var selection = SelectedMod;
        var token = kind is HistoryAction.Archive or HistoryAction.Restore ? BeginCancellableOperation() : CancellationToken.None;
        var cancelled = 0;
        for (var index = 0; index < items.Length; index++)
        {
            var item = items[index];
            var record = describe(item);
            try
            {
                token.ThrowIfCancellationRequested();
                OperationStatus = FormatText("FileActionProgress", verb, index + 1, items.Length, record.Name);
                var result = await Task.Run(() => action(item, token));
                selection = result.Selection;
                if (kind == HistoryAction.Archive && record.Before is { } before && selection is { } archived)
                    MoveBatchSelection(new(before), archived);
                history.Add(record with { Note = result.Note, After = result.After ?? record.After });
                if (result.Note is { } note)
                    notes.Add(note);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                cancelled = items.Length - index;
                history.AddRange(items.Skip(index).Select(describe).Select(skippedItem => skippedItem with
                {
                    Result = HistoryResult.Skipped, Note = TextFor("OperationInterrupted"), After = null, ReplacedArchive = null
                }));
                break;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException
                or InvalidDataException or NotSupportedException)
            {
                failures.Add(FormatText("LabelAndValue", record.Name, error.Message));
                history.Add(record with { Result = HistoryResult.Failed, Note = error.Message, After = null, ReplacedArchive = null });
            }
        }

        EndCancellableOperation();
        var summary = items.Length == 1 && failures.Count == 0 && notes.Count == 1
            ? notes[0] : FormatText("FileActionSummary", verb, items.Length - failures.Count - cancelled, failures.Count);
        if (cancelled > 0)
            summary += FormatText("InterruptedCount", cancelled);
        summary += SkipSummary(skipped ?? []);
        await RecordHistory(current, kind, history.Concat(HistoryItem.Skipped(kind, skipped ?? [])));
        await RefreshAfterWrite(current, BatchMode ? null : selection, summary,
            refreshArchives: kind is HistoryAction.Archive or HistoryAction.DeleteArchive,
            refreshWorking: kind != HistoryAction.DeleteArchive);
        if (failures.Count > 0)
            MessageBox.Show(this, summary + "\n\n" + string.Join("\n", failures), FormatText("Results", verb), MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void OpenModLocation(object sender, RoutedEventArgs e)
    {
        if (busy || BatchMode || workspace is not { } current || ModsList.SelectedItem is not ModRow row)
            return;
        try
        {
            if (row.Entry is { } entry)
            {
                var folder = current.ValidateModDirectory(entry);
                Process.Start(new ProcessStartInfo { FileName = folder.FullName, UseShellExecute = true });
            }
            else if (row.Archive is { } archive && library is { } currentLibrary)
            {
                current.ValidateArchiveDirectory(currentLibrary.DirectoryPath);
                currentLibrary.Verify(archive);
                var explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                Process.Start(new ProcessStartInfo(explorer, $"/select,\"{archive.Path}\"") { UseShellExecute = true });
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception)
        {
            OperationStatus = FormatText("CouldNotOpenTheModLocation", error.Message);
        }
    }
}
