using System.Diagnostics;
using System.IO;
using System.Windows.Threading;

namespace ModManager;

public partial class MainWindow
{
    private FileSystemWatcher? workspaceFoldersWatcher;
    private FileSystemWatcher? modFoldersWatcher;
    private FileSystemWatcher? sensitiveMarksWatcher;
    private DispatcherTimer? workspaceChangesTimer;
    private readonly HashSet<(string Before, string After)> watchedRenames = [];
    private bool refreshingModDirectories;
    private bool workspaceMonitoringClosed;

    private void WatchModDirectories(ModWorkspace current)
    {
        if (workspaceMonitoringClosed)
            return;

        StopWatchingModDirectories();
        EnsureDirectoryWatchers(current);
        workspaceChangesTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };
        workspaceChangesTimer.Tick += RefreshChangedModDirectories;
        // Reconcile changes between the initial scan and enabling the watchers.
        workspaceChangesTimer.Start();
    }

    private void EnsureDirectoryWatchers(ModWorkspace current)
    {
        if (workspaceMonitoringClosed)
            return;

        workspaceFoldersWatcher ??= CreateDirectoryWatcher(current.Root, Path.GetFileName(current.ModsPath));
        modFoldersWatcher ??= CreateDirectoryWatcher(current.ModsPath, "*");
        sensitiveMarksWatcher ??= CreateDirectoryWatcher(current.SettingsDirectory, SensitiveMods.FileName,
            NotifyFilters.FileName | NotifyFilters.LastWrite);
    }

    private FileSystemWatcher? CreateDirectoryWatcher(string path, string filter, NotifyFilters changes = NotifyFilters.DirectoryName)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            var directory = new DirectoryInfo(path);
            if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return null;

            watcher = new FileSystemWatcher(path, filter)
            {
                NotifyFilter = changes,
                IncludeSubdirectories = false
            };
            watcher.Created += DirectoryEntryChanged;
            watcher.Deleted += DirectoryEntryChanged;
            watcher.Renamed += DirectoryEntryChanged;
            if (changes.HasFlag(NotifyFilters.LastWrite))
                watcher.Changed += DirectoryEntryChanged;
            watcher.Error += DirectoryWatcherFailed;
            watcher.EnableRaisingEvents = true;
            return watcher;
        }
        catch (Exception error) when (IsOperationError(error))
        {
            watcher?.Dispose();
            Trace.TraceWarning(TextFor("CouldNotWatchFolder"), path, error.Message);
            return null;
        }
    }

    private void DirectoryEntryChanged(object sender, FileSystemEventArgs e) => QueueDirectoryRefresh(sender, rename: e as RenamedEventArgs);

    private void DirectoryWatcherFailed(object sender, ErrorEventArgs e) => QueueDirectoryRefresh(sender, reconnect: true);

    private void QueueDirectoryRefresh(object watcher, bool reconnect = false, RenamedEventArgs? rename = null)
    {
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (workspaceChangesTimer is not { } timer)
                return;

            if (ReferenceEquals(watcher, workspaceFoldersWatcher))
            {
                if (reconnect)
                    DisposeWatcher(ref workspaceFoldersWatcher);
                // The watched Mods directory may have been deleted or replaced.
                DisposeWatcher(ref modFoldersWatcher);
                watchedRenames.Clear();
            }
            else if (ReferenceEquals(watcher, modFoldersWatcher))
            {
                if (reconnect)
                {
                    DisposeWatcher(ref modFoldersWatcher);
                    watchedRenames.Clear();
                }
                else if (rename?.OldName is { } before && rename.Name is { } after && before != after)
                    watchedRenames.Add((before, after));
            }
            else if (ReferenceEquals(watcher, sensitiveMarksWatcher))
            {
                if (reconnect)
                    DisposeWatcher(ref sensitiveMarksWatcher);
            }
            else
                return;

            timer.Stop();
            timer.Start();
        }, DispatcherPriority.Background);
    }

    private async void RefreshChangedModDirectories(object? sender, EventArgs e)
    {
        if (busy || refreshingModDirectories || workspace is not { } current
            || workspaceChangesTimer is not { } timer || !ReferenceEquals(sender, timer))
            return;

        timer.Stop();
        refreshingModDirectories = true;
        var previous = lastLibrary;
        var currentArchive = library;
        try
        {
            EnsureDirectoryWatchers(current);
            var result = await Task.Run(() => ScanLibrary(current, currentArchive, cachedArchives: previous?.Archives,
                favorites: previous?.FavoriteNames, favoriteObjects: previous?.FavoriteObjects));
            if (!ReferenceEquals(workspaceChangesTimer, timer))
                return;
            if (busy || !ReferenceEquals(lastLibrary, previous) || timer.IsEnabled)
            {
                timer.Start();
                return;
            }

            var renames = TakeWatchedRenameHistory(previous, result);
            if (previous is null || previous.Workspace.SupportsToggling != result.Workspace.SupportsToggling
                || previous.Workspace.LooseFiles != result.Workspace.LooseFiles
                || (result.SensitiveNames is { } marks ? previous.SensitiveNames?.SetEquals(marks) != true
                    : previous.SensitiveNames is not null)
                || !previous.Workspace.Entries.SequenceEqual(result.Workspace.Entries))
                ShowSnapshot(result, SelectedMod, TextFor("ModLibraryUpdatedExternally"));
            await WriteWatchedRenameHistory(current, renames);
        }
        catch (Exception error) when (IsOperationError(error))
        {
            if (!busy && ReferenceEquals(workspaceChangesTimer, timer) && !timer.IsEnabled)
                OperationStatus = FormatText("CouldNotUpdateTheModListAutomatically", error.Message);
        }
        finally { refreshingModDirectories = false; }
    }

    private HistoryItem[] TakeWatchedRenameHistory(LibrarySnapshot? previous, LibrarySnapshot result)
    {
        if (watchedRenames.Count == 0)
            return [];
        var renames = watchedRenames.ToArray();
        watchedRenames.Clear();
        return previous is null ? [] : ConfirmWatchedRenames(previous.Workspace.Entries, result.Workspace.Entries, renames);
    }

    private static HistoryItem[] ConfirmWatchedRenames(IReadOnlyList<ModEntry> previous, IReadOnlyList<ModEntry> current,
        (string Before, string After)[] renames)
    {
        var oldEntries = previous.ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        var newEntries = current.ToDictionary(entry => entry.Name, StringComparer.Ordinal);
        var next = renames.ToLookup(rename => rename.Before, rename => rename.After, StringComparer.Ordinal);
        var incoming = renames.ToLookup(rename => rename.After, StringComparer.Ordinal);
        var records = new List<HistoryItem>();
        foreach (var start in next)
        {
            if (!oldEntries.TryGetValue(start.Key, out var original) || newEntries.ContainsKey(start.Key))
                continue;
            var visited = new HashSet<string>(StringComparer.Ordinal) { start.Key };
            var name = start.Key;
            while (next.Contains(name))
            {
                var targets = next[name].ToArray();
                if (targets is not [var target] || incoming[target].Count() != 1
                    || oldEntries.ContainsKey(target) || !visited.Add(target))
                    break;
                name = target;
            }
            if (next.Contains(name) || !newEntries.TryGetValue(name, out var renamed) || original.CreationTime != renamed.CreationTime)
                continue;

            var action = original.DisplayName == renamed.DisplayName && original.Disabled != renamed.Disabled
                ? renamed.Disabled ? HistoryAction.Disable : HistoryAction.Enable
                : HistoryAction.ExternalRename;
            records.Add(new HistoryItem(action, HistoryResult.Success, renamed.DisplayName, TextFor("DetectedExternalModChange"),
                original.Name, renamed.Name, renamed.FullPath));
        }
        return records.ToArray();
    }

    private async Task WriteWatchedRenameHistory(ModWorkspace current, HistoryItem[] records)
    {
        if (records.Length == 0)
            return;
        try
        {
            await Task.Run(() =>
            {
                var history = new OperationHistory(current);
                foreach (var group in records.GroupBy(item => item.Action))
                    history.Append(new HistoryTask(Guid.NewGuid(), DateTimeOffset.Now, group.Key, group.ToArray(), Context: null));
            });
        }
        catch (Exception error) when (IsOperationError(error))
        {
            Trace.TraceWarning(TextFor("CouldNotWriteTheOperationHistory"), error.Message);
            if (!busy && ReferenceEquals(workspace, current))
                OperationStatus += $" {FormatText("SomeOperationHistoryCouldNotBeSaved", error.Message)}";
        }
    }

    private void StopWatchingModDirectories()
    {
        watchedRenames.Clear();
        if (workspaceChangesTimer is { } timer)
        {
            workspaceChangesTimer = null;
            timer.Stop();
            timer.Tick -= RefreshChangedModDirectories;
        }
        DisposeWatcher(ref workspaceFoldersWatcher);
        DisposeWatcher(ref modFoldersWatcher);
        DisposeWatcher(ref sensitiveMarksWatcher);
    }

    private static void DisposeWatcher(ref FileSystemWatcher? watcher)
    {
        var previous = watcher;
        watcher = null;
        previous?.Dispose();
    }
}
