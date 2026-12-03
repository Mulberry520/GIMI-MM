using System.Windows;
using System.Windows.Controls;

namespace ModManager;

public partial class MainWindow
{
    private readonly HashSet<ModSelection> batchSelection = [];
    private bool batchFiltersVisible;
    private bool BatchMode => ModsList.SelectionMode == SelectionMode.Multiple;
    private ModRow[] SelectedRows => BatchMode
        ? VisibleLibraryRows.Where(row => batchSelection.Contains(BatchKey(row.Selection))).ToArray()
        : ModsList.SelectedItems.OfType<ModRow>().ToArray();

    private static ModSelection BatchKey(ModSelection selection) => selection with { Name = selection.Name.ToUpperInvariant() };

    private void MoveBatchSelection(ModSelection before, ModSelection after)
    {
        if (batchSelection.Remove(BatchKey(before)))
            batchSelection.Add(BatchKey(after));
    }

    private sealed record BatchTargets(ModRow[] Eligible, OperationNotice[] Skipped);

    private static BatchTargets GetBatchTargets(ModRow[] rows, Func<ModRow, string?> skipReason)
    {
        var eligible = new List<ModRow>();
        var skipped = new List<OperationNotice>();
        foreach (var row in rows)
        {
            if (skipReason(row) is { } reason)
                skipped.Add(new(row.DisplayName, reason));
            else
                eligible.Add(row);
        }
        return new(eligible.ToArray(), skipped.ToArray());
    }

    private static string? SkipWorkingCopy(ModRow row) =>
        row.Entry is null ? TextFor("StatusArchived") : row.Entry.CanToggle ? null : TextFor("TheWorkspaceEntryIsReadOnly");

    private static BatchTargets ToggleTargets(ModRow[] selected, bool enable)
    {
        var competing = enable
            ? selected.Where(row => row.Entry is { Disabled: true, CanToggle: true } && row.Named.Object is not null)
                .GroupBy(row => row.Named.Object!.Id).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet()
            : [];
        return GetBatchTargets(selected, row => SkipWorkingCopy(row)
            ?? (row.Entry!.Disabled != enable ? FormatText("AlreadyNoDirectChangeNeeded", row.Status)
                : row.Named.Object is { } item && competing.Contains(item.Id) ? TextFor("MultipleModsForTheSameObjectWereSelected") : null));
    }

    private BatchTargets RestoreTargets(ModRow[] selected)
    {
        var installed = rows.Where(row => !row.IsArchived).Select(row => row.DisplayName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ambiguous = selected.Where(row => row.IsArchived)
            .GroupBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return GetBatchTargets(selected, row => !row.IsArchived ? TextFor("WorkspaceEntry")
            : installed.Contains(row.DisplayName) ? TextFor("TheWorkspaceAlreadyHasAModWithThis")
            : ambiguous.Contains(row.DisplayName) ? TextFor("MoreThanOneArchiveHasTheSameName") : null);
    }

    private static BatchTargets DeleteArchiveTargets(ModRow[] rows) =>
        GetBatchTargets(rows, row => row.IsArchived ? null : TextFor("WorkspaceEntry"));

    private void ToggleBatchMode(object sender, RoutedEventArgs e)
    {
        if (busy || snapshot is null)
            return;
        SetBatchMode(!BatchMode);
    }

    private void EndBatchMode()
    {
        if (BatchMode)
            SetBatchMode(false);
    }

    private void SetBatchMode(bool enabled)
    {
        var previous = updatingModList;
        updatingModList = true;
        try
        {
            ModsList.SelectionMode = enabled ? SelectionMode.Multiple : SelectionMode.Single;
            batchSelection.Clear();
            batchFiltersVisible = false;
            if (enabled)
                batchSelection.UnionWith(ModsList.SelectedItems.OfType<ModRow>().Select(row => BatchKey(row.Selection)));
        }
        finally { updatingModList = previous; }
        OnModSelectionChanged();
    }

    private void SelectAllMods(object sender, RoutedEventArgs e)
    {
        if (!busy && BatchMode && !BrowsingObjects)
            ModsList.SelectAll();
    }

    private void InvertSelection(object sender, RoutedEventArgs e)
    {
        if (busy || !BatchMode || BrowsingObjects)
            return;

        foreach (var row in ModsList.Items.OfType<ModRow>())
        {
            var key = BatchKey(row.Selection);
            if (!batchSelection.Remove(key))
                batchSelection.Add(key);
        }
        updatingModList = true;
        try
        {
            SelectVisibleBatchRows(visibleMods.Where(row => batchSelection.Contains(BatchKey(row.Selection))).ToArray());
        }
        finally { updatingModList = false; }
        UpdateBatchButtons();
    }

    private void SelectVisibleBatchRows(ModRow[] selected)
    {
        if (selected.Length == 0)
            ModsList.UnselectAll();
        else if (selected.Length == ModsList.Items.Count)
            ModsList.SelectAll();
        else
            ModsList.ReplaceSelection(selected);
    }

    private void ShowBatchFilters(object sender, RoutedEventArgs e)
    {
        batchFiltersVisible = true;
        UpdateBatchButtons();
    }

    private void BackToBatch(object sender, RoutedEventArgs e)
    {
        batchFiltersVisible = false;
        UpdateBatchButtons();
    }

    private void RemoveBatchItem(object sender, RoutedEventArgs e)
    {
        if (busy || !BatchMode || sender is not Button { DataContext: ModRow row })
            return;

        if (ModsList.SelectedItems.Contains(row))
            ModsList.SelectedItems.Remove(row);
        else if (batchSelection.Remove(BatchKey(row.Selection)))
            UpdateBatchButtons();
    }

    private async void EnableBatchEntries(object sender, RoutedEventArgs e) => await ToggleBatchEntries(enable: true);
    private async void DisableBatchEntries(object sender, RoutedEventArgs e) => await ToggleBatchEntries(enable: false);

    private async Task ToggleBatchEntries(bool enable)
    {
        if (BatchMode)
        {
            var targets = ToggleTargets(SelectedRows, enable);
            await ToggleEntries(targets.Eligible.Select(row => row.Entry!).ToArray(), enable, targets.Skipped);
        }
    }

    private void UpdateBatchButtons()
    {
        MultiSelectButton.Visibility = workspace is not null ? Visibility.Visible : Visibility.Collapsed;
        MultiSelectButton.IsEnabled = !busy && snapshot is not null;
        MultiSelectButton.Content = BatchMode ? TextFor("Cancel") : TextFor("MultiSelect");
        if (BatchMode)
        {
            MultiSelectButton.SetResourceReference(Control.BackgroundProperty, "Accent");
            MultiSelectButton.SetResourceReference(Control.ForegroundProperty, "OnAccent");
        }
        else
        {
            MultiSelectButton.ClearValue(Control.BackgroundProperty);
            MultiSelectButton.ClearValue(Control.ForegroundProperty);
        }
        SelectAllButton.Visibility = InvertSelectionButton.Visibility = BrowsingObjects ? Visibility.Collapsed : Visibility.Visible;
        SelectAllButton.IsEnabled = InvertSelectionButton.IsEnabled = !busy && ModsList.Items.Count > 0;
        ExitBatchButton.IsEnabled = !busy;
        BatchFiltersButton.Visibility = BrowsingObjects ? Visibility.Visible : Visibility.Collapsed;
        BackToBatchButton.Visibility = BatchMode ? Visibility.Visible : Visibility.Collapsed;

        var showFacets = BrowsingObjects && (!BatchMode || batchFiltersVisible);
        var selectedMod = ModsList.SelectedItem as ModRow;
        DetailName.Text = showFacets ? TextFor("FilterObjects") : BatchMode ? TextFor("BatchActions")
            : selectedMod?.Label.Description ?? TextFor("NoModSelected");
        FacetPanel.Visibility = showFacets ? Visibility.Visible : Visibility.Collapsed;
        BatchPanel.Visibility = BatchMode && !showFacets ? Visibility.Visible : Visibility.Collapsed;
        var showDetails = !BatchMode && !showFacets;
        DetailLayout.Visibility = showDetails && selectedMod is not null ? Visibility.Visible : Visibility.Collapsed;
        UpdateIdleImageVisibility(showDetails && selectedMod is null);
        if (!BatchMode)
        {
            BatchSelectedList.ItemsSource = null;
            return;
        }

        var selected = OrderMods(SelectedRows).ToArray();
        if (BatchSelectedList.ItemsSource is not ModRow[] previous || !previous.SequenceEqual(selected))
            BatchSelectedList.ItemsSource = selected;
        BatchSelectedList.IsEnabled = !busy;
        BatchEmpty.Visibility = selected.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        var canChangeInstalled = !busy && !profileJournal.HasPending && profiles is not null;
        BatchSelectionCount.Text = FormatText("SelectedCount", selected.Length);
        UpdateBatchAction(BatchEnableButton, TextFor("Enable"), ToggleTargets(selected, enable: true), canChangeInstalled);
        UpdateBatchAction(BatchDisableButton, TextFor("Disable"), ToggleTargets(selected, enable: false), canChangeInstalled);
        UpdateBatchAction(BatchArchiveButton, TextFor("Archive"), GetBatchTargets(selected, SkipWorkingCopy),
            !busy && !profileJournal.HasPending && library is not null);
        UpdateBatchAction(BatchRestoreButton, TextFor("Restore"), RestoreTargets(selected),
            !busy && !profileJournal.HasPending && library is not null && snapshot?.SupportsToggling == true);
        UpdateBatchAction(BatchDeleteButton, TextFor("DeleteArchive"), DeleteArchiveTargets(selected), !busy && library is not null);
    }


    private static void UpdateBatchAction(Button button, string action, BatchTargets targets, bool available)
    {
        button.Content = FormatText("BatchActionCount", action, targets.Eligible.Length);
        button.IsEnabled = available && targets.Eligible.Length > 0;
        button.ToolTip = targets.Skipped.Length == 0 ? null : targets.Eligible.Length == 0
            ? string.Join("\n", targets.Skipped.Take(4).Select(DescribeNotice)
                .Concat(targets.Skipped.Length > 4 ? [FormatText("TotalCount", targets.Skipped.Length)] : []))
            : FormatText("BatchIneligibleCount", targets.Skipped.Length);
    }

    private static string SkipSummary(OperationNotice[] skipped) => skipped.Length == 0 ? "" : FormatText("Skipped", skipped.Length);

    private static string DescribeNotice(OperationNotice item) =>
        FormatText("LabelAndValue", ModNaming.ForDisplay(item.Name).FullName, item.Reason);

    private static IEnumerable<string> DescribeSkipped(IEnumerable<OperationNotice> skipped) =>
        skipped.Select(item => FormatText("Skip", DescribeNotice(item)));
}
