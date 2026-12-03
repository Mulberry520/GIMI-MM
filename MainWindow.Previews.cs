using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ModManager;

public partial class MainWindow
{
    private int previewRequest;
    private string[] previewFiles = [];
    private int previewIndex;
    private string? displayedPreview;
    private Point? previewDragPoint;

    private async Task LoadSelectedPreview(string? preferredName = null, int fallbackIndex = 0)
    {
        var request = ++previewRequest;
        ResetPreviewView();
        PreviewImage.Source = null;
        displayedPreview = null;
        previewFiles = [];
        previewIndex = 0;
        UpdatePreviewNavigation();
        var row = BatchMode ? null : ModsList.SelectedItem as ModRow;
        if (workspace is not { } current || row?.Entry is not { } entry)
        {
            PreviewCaption.SetResourceReference(TextBlock.TextProperty,
                row?.IsArchived == true ? "Loc.PreviewAvailableAfterRestoringTheMod" : "Loc.SelectAModToSeeItsPreview");
            return;
        }

        PreviewCaption.SetResourceReference(TextBlock.TextProperty, "Loc.LoadingPreview");
        try
        {
            var files = await Task.Run(() => PreviewImages.List(current, entry));
            if (request != previewRequest)
                return;
            previewFiles = files;
            var preferred = Array.FindIndex(files, path => Path.GetFileName(path) == preferredName);
            await ShowPreview(preferred >= 0 ? preferred : Math.Min(fallbackIndex, Math.Max(0, files.Length - 1)), 1, request);
        }
        catch (Exception error) when (PreviewImages.IsImageError(error))
        {
            if (request == previewRequest)
                PreviewCaption.SetResourceReference(TextBlock.TextProperty, "Loc.CouldNotLoadThePreviewImage");
        }
    }

    private async void PreviousPreview(object sender, RoutedEventArgs e) => await MovePreview(-1);
    private async void NextPreview(object sender, RoutedEventArgs e) => await MovePreview(1);

    private Task MovePreview(int direction)
    {
        if (previewFiles.Length < 2)
            return Task.CompletedTask;
        var index = (previewIndex + direction + previewFiles.Length) % previewFiles.Length;
        return ShowPreview(index, direction, ++previewRequest);
    }

    private async Task ShowPreview(int index, int direction, int request)
    {
        var files = previewFiles;
        for (var attempt = 0; attempt < files.Length; attempt++)
        {
            try
            {
                var path = files[index];
                var preview = await Task.Run(() => PreviewImages.Read(path));
                if (request != previewRequest)
                    return;
                ResetPreviewView();
                PreviewImage.Source = preview.Image;
                PreviewCaption.Text = preview.FileName;
                displayedPreview = path;
                previewIndex = index;
                UpdatePreviewNavigation();
                return;
            }
            catch (Exception error) when (PreviewImages.IsImageError(error))
            {
                if (request != previewRequest)
                    return;
                index = (index + direction + files.Length) % files.Length;
            }
        }

        ResetPreviewView();
        PreviewImage.Source = null;
        displayedPreview = null;
        PreviewCaption.SetResourceReference(TextBlock.TextProperty,
            files.Length == 0 ? "Loc.PreviewDropOrPasteHint" : "Loc.CouldNotLoadThePreviewImage");
        UpdatePreviewDeleteButton();
    }

    private void UpdatePreviewNavigation()
    {
        var visibility = previewFiles.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        PreviousPreviewButton.Visibility = visibility;
        NextPreviewButton.Visibility = visibility;
        PreviewPositionBadge.Visibility = visibility;
        PreviewPosition.Text = $"{previewIndex + 1}/{previewFiles.Length}";
        UpdatePreviewDeleteButton();
    }

    private void UpdatePreviewDeleteButton() =>
        DeletePreviewButton.IsEnabled = PastePreviewButton.IsEnabled && displayedPreview is not null;

    private void ResetPreviewView()
    {
        if (PreviewViewport.IsMouseCaptured)
            PreviewViewport.ReleaseMouseCapture();
        SetPreviewView(1, new Vector());
    }

    private Vector PreviewOffset => new(PreviewPan.X, PreviewPan.Y);

    private void SetPreviewView(double scale, Vector offset)
    {
        var maxX = Math.Max(0, (PreviewImage.ActualWidth * scale - PreviewViewport.ActualWidth) / 2);
        var maxY = Math.Max(0, (PreviewImage.ActualHeight * scale - PreviewViewport.ActualHeight) / 2);
        PreviewScale.ScaleX = PreviewScale.ScaleY = scale;
        PreviewPan.X = Math.Clamp(offset.X, -maxX, maxX);
        PreviewPan.Y = Math.Clamp(offset.Y, -maxY, maxY);
        PreviewViewport.Cursor = scale > 1 ? Cursors.SizeAll : Cursors.Arrow;
    }

    private void ZoomPreview(object sender, MouseWheelEventArgs e)
    {
        if (PreviewImage.Source is null)
            return;

        e.Handled = true;
        var scale = Math.Clamp(PreviewScale.ScaleX * Math.Pow(1.2, e.Delta / 120.0), 1, 5);
        var anchor = e.GetPosition(PreviewViewport) - new Point(PreviewViewport.ActualWidth / 2, PreviewViewport.ActualHeight / 2);
        var offset = anchor - (anchor - PreviewOffset) * (scale / PreviewScale.ScaleX);
        SetPreviewView(scale, offset);
    }

    private void PreviewViewportResized(object sender, SizeChangedEventArgs e) =>
        SetPreviewView(PreviewScale.ScaleX, PreviewOffset);

    private void BeginPreviewDrag(object sender, MouseButtonEventArgs e)
    {
        PreviewFrame.Focus();
        if (PreviewScale.ScaleX <= 1 || !PreviewViewport.CaptureMouse())
            return;
        previewDragPoint = e.GetPosition(PreviewViewport);
        e.Handled = true;
    }

    private void DragPreview(object sender, MouseEventArgs e)
    {
        if (previewDragPoint is not { } lastPoint)
            return;
        var point = e.GetPosition(PreviewViewport);
        SetPreviewView(PreviewScale.ScaleX, PreviewOffset + (point - lastPoint));
        previewDragPoint = point;
    }

    private void EndPreviewDrag(object sender, MouseButtonEventArgs e)
    {
        if (PreviewViewport.IsMouseCaptured)
            PreviewViewport.ReleaseMouseCapture();
    }

    private void ClearPreviewDrag(object sender, MouseEventArgs e) => previewDragPoint = null;

    private async void PastePreview(object sender, RoutedEventArgs e) => await PasteSelectedPreview();

    private async void PreviewKeyPressed(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.V || Keyboard.Modifiers != ModifierKeys.Control || !PastePreviewButton.IsEnabled)
            return;

        e.Handled = true;
        if (!e.IsRepeat)
            await PasteSelectedPreview();
    }

    private async Task PasteSelectedPreview()
    {
        if (busy || BatchMode || workspace is not { } current || ModsList.SelectedItem is not ModRow { Entry: { } entry })
            return;

        await Run(async () =>
        {
            try
            {
                if (Clipboard.GetImage() is not { } image)
                {
                    OperationStatus = TextFor("TheClipboardDoesNotContainAnImage");
                    await RecordHistory(current, HistoryAction.AddPreview,
                        [new(HistoryAction.AddPreview, HistoryResult.Skipped, entry.DisplayName, OperationStatus)]);
                    return;
                }
                if (!image.IsFrozen)
                    image.Freeze();
                var item = new HistoryItem(HistoryAction.AddPreview, HistoryResult.Success, entry.DisplayName, TextFor("PastedFromTheClipboard"));
                var name = await WriteWithHistory(current, item, () => PreviewImages.Paste(current, entry, image),
                    saved => item with { After = saved });
                OperationStatus = FormatText("SavedAScreenshotFor", entry.DisplayName, name);
                if ((ModsList.SelectedItem as ModRow)?.Entry == entry && !BatchMode)
                    await LoadSelectedPreview(name);
            }
            catch (ExternalException)
            {
                OperationStatus = TextFor("CouldNotReadTheClipboardCopyTheScreenshot");
                await RecordHistory(current, HistoryAction.AddPreview,
                    [new(HistoryAction.AddPreview, HistoryResult.Failed, entry.DisplayName, OperationStatus)]);
            }
        });
    }

    private async void DeletePreview(object sender, RoutedEventArgs e)
    {
        if (busy || BatchMode || workspace is not { } current || displayedPreview is not { } path
            || ModsList.SelectedItem is not ModRow { Entry: { } entry })
            return;

        var name = Path.GetFileName(path);
        var index = previewIndex;
        if (!ConfirmPreviewDeletion(name))
            return;

        await Run(async () =>
        {
            await WriteWithHistory(current, new HistoryItem(HistoryAction.DeletePreview, HistoryResult.Success,
                entry.DisplayName, Path: path), () => PreviewImages.Delete(current, entry, path));
            OperationStatus = FormatText("DeletedPreviewImage", name);
            if ((ModsList.SelectedItem as ModRow)?.Entry == entry && !BatchMode)
                await LoadSelectedPreview(fallbackIndex: index);
        });
    }

    private bool ConfirmPreviewDeletion(string name)
    {
        var app = Application.Current as App;
        if (session.SkipPreviewDeleteConfirmation || app?.SkipPreviewDeleteConfirmationForRun == true)
            return true;

        var dialog = new DeleteConfirmationDialog(this, TextFor("DeletePreviewImage"),
            FormatText("DeletePreviewImageFormat", name), TextFor("DeletionCannotBeUndone"), offerSkipForRun: true);
        if (dialog.ShowDialog() != true)
            return false;

        if (app is not null)
            app.SkipPreviewDeleteConfirmationForRun = dialog.SkipForRun;
        return true;
    }

    private void ImageDragOver(object sender, DragEventArgs e) =>
        ShowDropEffect(e, PastePreviewButton.IsEnabled && DropFiles(e).Any(PreviewImages.CanImport));

    private async void ImageDrop(object sender, DragEventArgs e)
    {
        var files = DropFiles(e);
        var accepted = ShowDropEffect(e, PastePreviewButton.IsEnabled && files.Any(PreviewImages.CanImport));
        if (accepted && workspace is { } current && ModsList.SelectedItem is ModRow { Entry: { } entry })
            await ImportPreviewFiles(current, entry, files);
    }

    private Task ImportPreviewFiles(ModWorkspace current, ModEntry entry, string[] paths) => Run(async () =>
    {
        var failures = new List<string>();
        var history = new List<HistoryItem>();
        var importedCount = 0;
        string? lastName = null;
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                lastName = await Task.Run(() => PreviewImages.Import(current, entry, path));
                history.Add(new(HistoryAction.AddPreview, HistoryResult.Success, entry.DisplayName, After: lastName, Path: path));
                importedCount++;
            }
            catch (Exception error) when (PreviewImages.IsImageError(error))
            {
                failures.Add(FormatText("LabelAndValue", Path.GetFileName(path), error.Message));
                history.Add(new(HistoryAction.AddPreview, HistoryResult.Failed, entry.DisplayName, error.Message, Path: path));
            }
        }

        await RecordHistory(current, HistoryAction.AddPreview, history);
        if (lastName is not null && (ModsList.SelectedItem as ModRow)?.Entry == entry && !BatchMode)
            await LoadSelectedPreview(lastName);

        var summary = FormatText("ImportedPreviewImageSFor", entry.DisplayName, importedCount);
        OperationStatus = failures.Count == 0 ? summary : FormatText("PreviewImportPartialFailure", summary, failures.Count);
        if (failures.Count > 0)
            ConfirmProfilePlan(TextFor("PreviewImportResults"), OperationStatus, failures, false);
    });
}
