using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace ModManager;

public partial class OperationHistoryView : UserControl
{
    private readonly OperationHistory history;
    private HistorySnapshot? snapshot;
    private ILookup<string, string>? aliases;
    private CancellationTokenSource? loading;

    private sealed record FilterChoice<T>(T? Value, string Label) where T : struct;
    private sealed record TaskRow(HistoryTask Task)
    {
        public string Title => ActionLabel(Task.Action) + (Task.Context is null ? "" : $" · {Task.Context}");
        public string When => Task.Time.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
        public string Counts => FormatText("HistorySucceededCount", Task.Items.Count(item => item.Result == HistoryResult.Success))
            + FormatText("HistoryFailedAndSkippedCounts", Task.Items.Count(item => item.Result == HistoryResult.Failed), Task.Items.Count(item => item.Result == HistoryResult.Skipped));
    }

    private sealed record DetailRow(HistoryItem Item)
    {
        public string Title => $"{ResultLabel(Item.Result)} · {ActionLabel(Item.Action)} · {Item.Name}";
        public string Text => string.Join(Environment.NewLine, new[]
        {
            Item.Before is not null && Item.After is not null ? $"{Item.Before} → {Item.After}" : Item.After ?? Item.Before,
            Item.Path, Item.Note,
            Item.ReplacedArchive switch { true => TextFor("ReplacedTheMatchingArchive"), false => TextFor("CreatedAnArchive"), _ => null }
        }.OfType<string>());
    }

    internal OperationHistoryView(ModWorkspace workspace, bool hideSensitive, Guid? initialTaskId = null)
    {
        history = new OperationHistory(workspace);
        InitializeComponent();
        WorkspacePath.Text = workspace.Root;
        ActionFilter.ItemsSource = Enum.GetValues<HistoryAction>()
            .Where(action => !hideSensitive || action is not (HistoryAction.MarkSensitive or HistoryAction.UnmarkSensitive))
            .Select(action => new FilterChoice<HistoryAction>(action, ActionLabel(action)))
            .Prepend(new(null, TextFor("AllActions")));
        ResultFilter.ItemsSource = Enum.GetValues<HistoryResult>().Select(result => new FilterChoice<HistoryResult>(result, ResultLabel(result)))
            .Prepend(new(null, TextFor("AllResults")));
        ActionFilter.SelectedIndex = ResultFilter.SelectedIndex = 0;
        Loaded += (_, _) => LoadHistory(workspace, hideSensitive, initialTaskId);
        Unloaded += (_, _) => loading?.Cancel();
    }

    private async void LoadHistory(ModWorkspace workspace, bool hideSensitive, Guid? initialTaskId)
    {
        HistoryStatus.Text = TextFor("LoadingOperationHistory");
        using var request = new CancellationTokenSource();
        loading = request;
        var token = request.Token;
        try
        {
            var result = await Task.Run(() =>
            {
                var data = history.Read(token);
                if (SensitiveMods.LoadHidden(workspace, hideSensitive) is { } hidden)
                    data = data.HideSensitive(hidden);
                var links = data.ModRenames().SelectMany(change => new[]
                    {
                        (Name: change.Before, Alias: change.After), (Name: change.After, Alias: change.Before)
                    }).ToLookup(link => link.Name, link => link.Alias, StringComparer.OrdinalIgnoreCase);
                return (data, links);
            }, token);
            if (token.IsCancellationRequested)
                return;
            (snapshot, aliases) = result;
            ApplyFilters(initialTaskId);
            if (initialTaskId.HasValue && Tasks.SelectedItem is TaskRow selected && selected.Task.Id == initialTaskId)
                Tasks.ScrollIntoView(selected);
            Search.Focus();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!token.IsCancellationRequested)
                HistoryStatus.Text = FormatText("CouldNotReadOperationHistory", error.Message);
        }
        finally
        {
            if (ReferenceEquals(loading, request))
                loading = null;
        }
    }

    private void FilterChanged(object sender, RoutedEventArgs e)
    {
        if (snapshot is not null)
            ApplyFilters();
    }

    private void ApplyFilters(Guid? initialTaskId = null)
    {
        var query = Search.Text.Trim();
        var action = (ActionFilter.SelectedItem as FilterChoice<HistoryAction>)?.Value;
        var result = (ResultFilter.SelectedItem as FilterChoice<HistoryResult>)?.Value;
        var matchingNames = query.Length > 0 ? FindNames(query) : null;
        var previous = initialTaskId ?? (Tasks.SelectedItem as TaskRow)?.Task.Id;
        var matches = snapshot!.Tasks.Where(task => task.Items.Any(item =>
            (action is null || task.Action == action || item.Action == action) && (result is null || item.Result == result)
            && (query.Length == 0 || task.Context?.Contains(query, StringComparison.OrdinalIgnoreCase) == true
                || item.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
                || matchingNames!.Contains(ModNaming.BareName(item.Name))
                || (item.Before?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (item.After?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (item.Note?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))))
            .Select(task => new TaskRow(task)).ToArray();
        Tasks.ItemsSource = matches;
        Tasks.SelectedItem = matches.FirstOrDefault(row => row.Task.Id == previous) ?? matches.FirstOrDefault();
        var status = snapshot.Tasks.Length == 0 ? TextFor("ThisWorkspaceHasNoOperationHistoryYet")
            : matches.Length == 0 ? TextFor("NoMatchingRecords") : FormatText("ShowingOfTasks", matches.Length, snapshot.Tasks.Length);
        if (snapshot.UnreadableLines > 0)
            status += FormatText("SkippedInvalidRecords", snapshot.UnreadableLines);
        HistoryStatus.Text = status;
    }

    private HashSet<string> FindNames(string query)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var links = aliases!;
        var pending = new Queue<string>(links.Where(group => group.Key.Contains(query, StringComparison.OrdinalIgnoreCase))
            .Select(group => group.Key));
        while (pending.TryDequeue(out var name))
            if (found.Add(name))
                foreach (var alias in links[name])
                    pending.Enqueue(alias);
        return found;
    }

    private void TaskChanged(object sender, RoutedEventArgs e)
    {
        if (Details is null)
            return;
        var row = Tasks.SelectedItem as TaskRow;
        DetailsTitle.Text = row is null ? TextFor("ItemResults") : FormatText("ItemResultsFormat", row.Task.Items.Length);
        Details.ItemsSource = row?.Task.Items.Select(item => new DetailRow(item)).ToArray();
    }

    private static string ResultLabel(HistoryResult result) => result switch
    {
        HistoryResult.Success => TextFor("Success"),
        HistoryResult.Failed => TextFor("HistoryResultFailed"),
        _ => TextFor("SkipLabel")
    };

    private static string ActionLabel(HistoryAction action) => action switch
    {
        HistoryAction.Import => TextFor("Import"),
        HistoryAction.Archive => TextFor("Archive"),
        HistoryAction.Restore => TextFor("RestoreArchive"),
        HistoryAction.Enable => TextFor("Enable"),
        HistoryAction.Disable => TextFor("Disable"),
        HistoryAction.DeleteMod => TextFor("DeleteMod"),
        HistoryAction.DeleteArchive => TextFor("DeleteArchive"),
        HistoryAction.EditInfo => TextFor("RenameAndClassify"),
        HistoryAction.ExternalRename => TextFor("ExternalModRename"),
        HistoryAction.Favorite => TextFor("OperationHistoryFavorite"),
        HistoryAction.Unfavorite => TextFor("RemoveFromFavorites"),
        HistoryAction.ApplyProfile => TextFor("ApplyPreset"),
        HistoryAction.SaveProfile => TextFor("SavePreset"),
        HistoryAction.Recover => TextFor("RecoverInterruptedOperation"),
        HistoryAction.AddPreview => TextFor("AddPreviewImage"),
        HistoryAction.DeletePreview => TextFor("DeletePreviewImage"),
        HistoryAction.DeleteProfile => TextFor("DeletePreset"),
        HistoryAction.MarkSensitive => TextFor("MarkSensitiveMod"),
        HistoryAction.UnmarkSensitive => TextFor("UnmarkSensitiveMod"),
        _ => TextFor("ChangeArchiveLocation")
    };
}
