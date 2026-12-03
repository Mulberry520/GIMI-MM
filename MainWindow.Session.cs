using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;

namespace ModManager;

public partial class MainWindow
{
    private readonly string? applicationDataOverride;
    private readonly AppSessionStore sessionStore;
    private AppSession session;
    private readonly (double Width, double Height, GridLength Sidebar, GridLength Browser, GridLength Details) initialLayout;
    private WindowState lastVisibleState = WindowState.Normal;

    private void RestoreWindowLayout()
    {
        if (session.Window is not { } saved)
            return;

        if (ValidLength(saved.Sidebar) && ValidLength(saved.Browser) && ValidLength(saved.Details))
        {
            SidebarColumn.Width = new GridLength(saved.Sidebar, GridUnitType.Star);
            BrowserColumn.Width = new GridLength(saved.Browser, GridUnitType.Star);
            DetailsColumn.Width = new GridLength(saved.Details, GridUnitType.Star);
        }

        if (ValidLength(saved.Width) && ValidLength(saved.Height) && double.IsFinite(saved.Left) && double.IsFinite(saved.Top))
        {
            var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
                SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
            var caption = new Rect(saved.Left, saved.Top, Math.Min(160, saved.Width), Math.Min(32, saved.Height));
            caption.Intersect(screen);
            Width = Math.Clamp(saved.Width, MinWidth, Math.Max(MinWidth, screen.Width));
            Height = Math.Clamp(saved.Height, MinHeight, Math.Max(MinHeight, screen.Height));
            if (!caption.IsEmpty && caption.Width >= 48 && caption.Height >= 16)
            {
                WindowStartupLocation = WindowStartupLocation.Manual;
                Left = saved.Left;
                Top = saved.Top;
            }
        }

        if (saved.Maximized)
            WindowState = WindowState.Maximized;
    }

    private static bool ValidLength(double value) => double.IsFinite(value) && value > 0;

    private async void RestoreLastWorkspace(object sender, RoutedEventArgs e)
    {
        Loaded -= RestoreLastWorkspace;
        if (session.Workspace is not { Length: > 0 } folder || !Path.IsPathFullyQualified(folder))
            return;

        await OpenWorkspaceFolder(folder);
        if (workspace is null)
            OperationStatus = FormatText("CouldNotRestoreThePreviousWorkspace", OperationStatus);
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        if (WindowState != WindowState.Minimized)
            lastVisibleState = WindowState;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel)
            return;

        var bounds = RestoreBounds;
        if (!bounds.IsEmpty && ValidLength(bounds.Width) && ValidLength(bounds.Height)
            && double.IsFinite(bounds.Left) && double.IsFinite(bounds.Top))
        {
            session = session with
            {
                Window = new SavedWindow(bounds.Left, bounds.Top, bounds.Width, bounds.Height,
                    lastVisibleState == WindowState.Maximized, SidebarColumn.Width.Value, BrowserColumn.Width.Value, DetailsColumn.Width.Value)
            };
        }
        SaveSession();
    }

    private string? SaveSession(AppSession? updated = null)
    {
        try
        {
            sessionStore.Save(updated ?? session);
            if (updated is not null)
                session = updated;
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning(TextFor("CouldNotSaveTheSession"), error.Message);
            return FormatText("CouldNotSaveTheSessionFormat", error.Message);
        }
    }

    private void ResetWindowLayout()
    {
        WindowState = WindowState.Normal;
        var workArea = SystemParameters.WorkArea;
        Width = Math.Clamp(initialLayout.Width, MinWidth, Math.Max(MinWidth, workArea.Width));
        Height = Math.Clamp(initialLayout.Height, MinHeight, Math.Max(MinHeight, workArea.Height));
        Left = workArea.Left + Math.Max(0, (workArea.Width - Width) / 2);
        Top = workArea.Top + Math.Max(0, (workArea.Height - Height) / 2);
        SidebarColumn.Width = initialLayout.Sidebar;
        BrowserColumn.Width = initialLayout.Browser;
        DetailsColumn.Width = initialLayout.Details;
        var warning = SaveSession(session with { Window = null });
        OperationStatus = warning is null ? TextFor("ResetTheWindowAndColumnWidths") : FormatText("ResetTheWindowAndColumnWidthsFormat", warning);
    }
}
