using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using MaterialDesignThemes.Wpf;
using Microsoft.Win32;

namespace ModManager;

public partial class App : Application
{
    internal bool SkipPreviewDeleteConfirmationForRun { get; set; }
    private string appearance = "System";
    private bool? dark;

    protected override void OnStartup(StartupEventArgs e)
    {
        SystemEvents.UserPreferenceChanged += SystemPreferenceChanged;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(WindowLoaded));
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.UserPreferenceChanged -= SystemPreferenceChanged;
        base.OnExit(e);
    }

    internal void ApplyAppearance(string choice)
    {
        appearance = choice is "Light" or "Dark" ? choice : "System";
        var useDark = appearance == "Dark" || appearance == "System" && Theme.GetSystemTheme() == BaseTheme.Dark;
        if (dark == useDark)
            return;

        var dictionaries = Resources.MergedDictionaries;
        var material = dictionaries.OfType<CustomColorTheme>().Single();
        material.BaseTheme = useDark ? BaseTheme.Dark : BaseTheme.Light;
        material.PrimaryColor = useDark ? Color.FromRgb(168, 199, 250) : Color.FromRgb(11, 87, 208);
        material.SecondaryColor = useDark ? Color.FromRgb(183, 200, 224) : Color.FromRgb(82, 100, 127);

        var palette = dictionaries.Single(d => d.Source?.OriginalString.Contains("Resources/Colors.", StringComparison.Ordinal) == true);
        var path = useDark ? "Resources/Colors.Dark.xaml" : "Resources/Colors.Light.xaml";
        if (!palette.Source.OriginalString.EndsWith(path, StringComparison.Ordinal))
            dictionaries[dictionaries.IndexOf(palette)] = new ResourceDictionary
            {
                Source = new Uri("/GIMIMM;component/" + path, UriKind.Relative)
            };
        dark = useDark;
        foreach (Window window in Windows)
            ApplyTitleBar(window);
    }

    private void SystemPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted)
            Dispatcher.InvokeAsync(() =>
            {
                if (appearance == "System")
                    ApplyAppearance(appearance);
            });
    }

    private void WindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window && e.OriginalSource == window)
            ApplyTitleBar(window);
    }

    private void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041))
            return;
        int enabled = dark == true ? 1 : 0;
        DwmSetWindowAttribute(handle, 20, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}
