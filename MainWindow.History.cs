using System.Windows;
using System.Windows.Controls;

namespace ModManager;

public partial class MainWindow
{
    private string? historyWarning;
    private Guid? operationHistoryId;
    private Guid? statusHistoryId;
    private CancellationTokenSource? statusCancellation;
    private bool operationStatusWritten;

    private CancellationToken BeginCancellableOperation()
    {
        statusCancellation = new CancellationTokenSource();
        StatusDetailsButton.SetResourceReference(ContentControl.ContentProperty, "Loc.InterruptOperation");
        StatusDetailsButton.SetResourceReference(FrameworkElement.ToolTipProperty, "Loc.InterruptOperationHint");
        SetStatusHistory(null);
        return statusCancellation.Token;
    }

    private void EndCancellableOperation()
    {
        if (statusCancellation is null)
            return;
        statusCancellation.Dispose();
        statusCancellation = null;
        StatusDetailsButton.SetResourceReference(ContentControl.ContentProperty, "Loc.StatusDetails");
        StatusDetailsButton.SetResourceReference(FrameworkElement.ToolTipProperty, "Loc.ViewOperationHistory");
        SetStatusHistory(null);
    }

    private string OperationStatus
    {
        get => StatusLabel.Text;
        set
        {
            StatusLabel.Text = value;
            operationStatusWritten = true;
            SetStatusHistory(null);
        }
    }

    private void SetStatusHistory(Guid? task)
    {
        statusHistoryId = task;
        StatusDetailsButton.IsEnabled = statusCancellation is { } cancellation
            ? !cancellation.IsCancellationRequested : task.HasValue;
    }

    private void OpenStatusDetails(object sender, RoutedEventArgs e)
    {
        if (statusCancellation is { IsCancellationRequested: false } cancellation)
        {
            cancellation.Cancel();
            OperationStatus = TextFor("InterruptOperationPending");
            return;
        }
        if (statusHistoryId is { } task && workspace is not null)
            OpenSettingsWindow(task);
    }

    private async Task RecordHistory(ModWorkspace current, HistoryAction action, IEnumerable<HistoryItem> items,
        string? context = null, bool linkToStatus = true)
    {
        var details = items.ToArray();
        if (details.Length == 0)
            return;
        var batch = new HistoryTask(Guid.NewGuid(), DateTimeOffset.Now, action, details, context);
        try
        {
            await Task.Run(() => new OperationHistory(current).Append(batch));
            if (linkToStatus && ReferenceEquals(current, workspace))
                operationHistoryId = batch.Id;
        }
        catch (Exception error) when (IsOperationError(error))
        {
            if (linkToStatus)
                operationHistoryId = null;
            historyWarning = FormatText("SomeOperationHistoryCouldNotBeSaved", error.Message);
            System.Diagnostics.Trace.TraceWarning(TextFor("CouldNotWriteTheOperationHistory"), error.Message);
        }
    }

    private async Task<T> WriteWithHistory<T>(ModWorkspace current, HistoryItem item, Func<T> write,
        Func<T, HistoryItem>? committed = null)
    {
        T result;
        try { result = await Task.Run(write); }
        catch (Exception error) when (IsOperationError(error))
        {
            await RecordHistory(current, item.Action, [item with { Result = HistoryResult.Failed, Note = error.Message, After = null }]);
            throw;
        }
        await RecordHistory(current, item.Action, [committed is null ? item : committed(result)]);
        return result;
    }

    private Task WriteWithHistory(ModWorkspace current, HistoryItem item, Action write) =>
        WriteWithHistory(current, item, () =>
        {
            write();
            return true;
        });
}
