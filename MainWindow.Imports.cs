using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;

namespace ModManager;

public partial class MainWindow
{
    private async void Import(object sender, RoutedEventArgs e)
    {
        if (!ImportButton.IsEnabled || workspace is not { } current)
            return;

        var picker = CreateArchivePicker();
        if (picker.ShowDialog(this) == true)
            await ImportBatch(current, picker.FileNames);
    }

    private static OpenFileDialog CreateArchivePicker()
    {
        var allFiles = TextFor("ArchivePickerAllFiles").Replace('|', '｜');
        var archives = TextFor("ArchivePickerArchives").Replace('|', '｜');
        return new OpenFileDialog
        {
            Title = TextFor("SelectOneOrMoreModArchives"),
            Filter = $"{allFiles}|*.*|{archives}|*.zip;*.7z;*.rar",
            Multiselect = true
        };
    }

    private void ModDragOver(object sender, DragEventArgs e) =>
        ShowDropEffect(e, ImportButton.IsEnabled && DropFiles(e).Length > 0);

    private async void ModDrop(object sender, DragEventArgs e)
    {
        var files = DropFiles(e);
        var accepted = ShowDropEffect(e, ImportButton.IsEnabled && files.Length > 0);
        if (accepted && workspace is { } current)
            await ImportBatch(current, files);
    }

    private static string[] DropFiles(DragEventArgs e) =>
        e.Data.GetDataPresent(DataFormats.FileDrop) && e.Data.GetData(DataFormats.FileDrop) is string[] paths ? paths : [];

    private static bool ShowDropEffect(DragEventArgs e, bool canCopy)
    {
        var accepted = canCopy && e.AllowedEffects.HasFlag(DragDropEffects.Copy);
        e.Effects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
        return accepted;
    }

    private Task ImportBatch(ModWorkspace current, string[] files) => Run(async () =>
    {
        var paths = files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var details = new List<string>();
        var history = new List<HistoryItem>();
        var importedCount = 0;
        var pendingCount = 0;
        var failures = 0;
        var cancelledCount = 0;
        var infoErrors = 0;
        var infoUnavailable = false;
        var skipRemaining = session.ImportToUnclassified;
        var selection = SelectedMod;
        var store = profiles;
        var token = BeginCancellableOperation();

        void CancelRemaining(int index)
        {
            cancelledCount = paths.Length - index;
            history.AddRange(paths.Skip(index).Select(path => new HistoryItem(HistoryAction.Import,
                HistoryResult.Skipped, Path.GetFileName(Path.TrimEndingDirectorySeparator(path)), TextFor("ImportCancelled"), Path: path)));
        }

        for (var index = 0; index < paths.Length; index++)
        {
            if (token.IsCancellationRequested)
            {
                CancelRemaining(index);
                break;
            }
            var path = paths[index];
            var label = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
            OperationStatus = FormatText("Importing", index + 1, paths.Length, label);
            ModWorkspace.PreparedImport staged;
            try { staged = await Task.Run(() => current.PrepareImport(path, token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                CancelRemaining(index);
                break;
            }
            catch (Exception error) when (IsOperationError(error))
            {
                failures++;
                details.Add(FormatText("ImportFailedFor", label, error.Message));
                history.Add(new(HistoryAction.Import, HistoryResult.Failed, label, error.Message, Path: path));
                continue;
            }

            await using var prepared = staged;
            var canSetInfo = store is not null && !profileJournal.HasPending;
            ModCategoryOption? option = null;
            string description = "";
            if (!skipRemaining && canSetInfo)
            {
                OperationStatus = FormatText("ImportHashCheckProgress", index + 1, paths.Length, label);
                var matches = await TryScanModHashes(() => prepared.Payload, label, token);
                if (token.IsCancellationRequested)
                {
                    CancelRemaining(index);
                    break;
                }
                var dialog = new ModCategoryDialog(prepared, matches, index + 1 < paths.Length,
                    session.AutoFillImportHash, enabled => SaveSession(session with { AutoFillImportHash = enabled })) { Owner = this };
                if (dialog.ShowDialog() == true)
                {
                    option = dialog.Selection;
                    description = dialog.Description;
                }
                else if (dialog.Dismissal == ModCategoryDialog.ImportDismissal.Cancel)
                {
                    CancelRemaining(index);
                    break;
                }
                else
                {
                    skipRemaining = dialog.Dismissal == ModCategoryDialog.ImportDismissal.SkipRemaining;
                }
            }

            ModEntry imported;
            try { imported = await Task.Run(() => current.CommitImport(prepared, token)); }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                CancelRemaining(index);
                break;
            }
            catch (Exception error) when (IsOperationError(error))
            {
                failures++;
                details.Add(FormatText("ImportFailedFor", label, error.Message));
                history.Add(new(HistoryAction.Import, HistoryResult.Failed, label, error.Message, Path: path));
                continue;
            }

            importedCount++;
            selection = new(imported.Name);
            var recordIndex = history.Count;
            var record = new HistoryItem(HistoryAction.Import, HistoryResult.Success, imported.DisplayName,
                TextFor("ImportedAsDisabledAndLeftInUnclassified"), After: imported.Name, Path: path);
            history.Add(record);
            if (option is null)
            {
                var unavailable = !skipRemaining && !canSetInfo;
                infoUnavailable |= unavailable;
                pendingCount++;
                details.Add(FormatText(unavailable ? "UnclassifiedClassificationCouldNotBeSavedCheckPresets" : "Unclassified",
                    label, imported.Name));
                continue;
            }

            try
            {
                var rename = await Task.Run(() => store!.Rename(imported, option, description));
                selection = new(rename.After);
                if (option.Category == ClassificationResources.UnclassifiedCategory)
                    pendingCount++;
                history[recordIndex] = record with
                {
                    Name = ModNaming.BareName(rename.After),
                    Before = rename.After != rename.Before ? rename.Before : null,
                    After = rename.After,
                    Note = FormatText("ImportedAsDisabledAndClassifiedAs", ModNaming.CategoryLabel(option.Category))
                };
                var actionLabel = option.Category == ClassificationResources.UnclassifiedCategory ? option.Label : TextFor("Imported");
                details.Add($"{actionLabel}  {label} → {rename.After}");
            }
            catch (Exception error) when (IsOperationError(error))
            {
                infoErrors++;
                history[recordIndex] = record with { Note = TextFor("ImportedAsDisabledClassificationCouldNotBeSaved") };
                history.Add(new(HistoryAction.EditInfo, HistoryResult.Failed, imported.DisplayName, error.Message,
                    Before: imported.Name));
                details.Add(FormatText("ImportedButCouldNotSaveItsInformation", label, error.Message));
                try { profileJournal = await Task.Run(store!.Journal); }
                catch (Exception journalError) when (IsOperationError(journalError))
                {
                    skipRemaining = true;
                    details.Add(FormatText("TheRemainingModsInThisBatchWillStay", journalError.Message));
                }
            }
        }

        EndCancellableOperation();
        var summary = FormatText("ImportedUnclassifiedFailed", importedCount, pendingCount, failures);
        if (infoErrors > 0)
            summary += FormatText("ModInformationNotSaved", infoErrors);
        if (cancelledCount > 0)
            summary += FormatText("ImportCancelledCount", cancelledCount);
        await RecordHistory(current, HistoryAction.Import, history);
        await RefreshAfterWrite(current, selection, summary,
            refreshFavorites: history.Any(item => item.Action == HistoryAction.Import && item.Before is not null));
        if (cancelledCount == 0 && (paths.Length > 1 || failures > 0 || infoErrors > 0 || infoUnavailable))
        {
            var viewPending = pendingCount > 0 && ConfirmProfilePlan(TextFor("ImportResults"), summary, details, true, TextFor("ViewUnclassified"));
            if (viewPending)
                SelectNavigation(ClassificationResources.UnclassifiedCategory);
            else if (pendingCount == 0)
                ConfirmProfilePlan(TextFor("ImportResults"), summary, details, false);
        }
    });

    private static async Task<ModAnchorMatches?> TryScanModHashes(Func<DirectoryInfo> folder, string name, CancellationToken token = default)
    {
        try { return await Task.Run(() => ModAttribution.Scan(folder(), token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        catch (Exception error) when (IsOperationError(error))
        {
            System.Diagnostics.Trace.TraceWarning(TextFor("CouldNotIdentifyHashesForMod"), name, error.Message);
            return null;
        }
    }

    private static bool IsOperationError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidOperationException or ArgumentException or NotSupportedException or InvalidDataException or JsonException;
}
