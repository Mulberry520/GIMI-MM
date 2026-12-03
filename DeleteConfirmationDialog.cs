using System.Windows;
using System.Windows.Controls;

namespace ModManager;

internal sealed class DeleteConfirmationDialog : Window
{
    private readonly CheckBox? skip;
    public bool ArchiveRequested { get; private set; }
    public bool SkipForRun => skip?.IsChecked == true;

    public DeleteConfirmationDialog(Window owner, string title, string summary, string advice,
        IEnumerable<string>? items = null, IEnumerable<string>? skippedItems = null,
        bool offerArchive = false, bool offerSkipForRun = false)
    {
        Owner = owner;
        Title = title;
        Width = 480;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        SetResourceReference(BackgroundProperty, "Surface");

        var layout = new StackPanel { Margin = new Thickness(20) };
        var heading = WrappedText(summary);
        heading.SetResourceReference(StyleProperty, "Heading");
        layout.Children.Add(heading);
        AddItems(layout, items, 156);

        var notes = new StackPanel();
        notes.Children.Add(WrappedText(advice));
        AddItems(notes, skippedItems, 92);
        if (offerArchive)
        {
            var archive = new Button
            {
                Content = TextFor("ArchiveInstead"), HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 8, 0, 0)
            };
            archive.Click += (_, _) =>
            {
                ArchiveRequested = true;
                DialogResult = true;
            };
            notes.Children.Add(archive);
        }
        if (offerSkipForRun)
        {
            skip = new CheckBox
            {
                Content = WrappedText(TextFor("DoNotConfirmPreviewDeletionForRun")),
                Margin = new Thickness(0, 8, 0, 0)
            };
            notes.Children.Add(skip);
        }
        var advicePanel = new Border
        {
            Child = notes, CornerRadius = new CornerRadius(10), Padding = new Thickness(12),
            Margin = new Thickness(0, 12, 0, 0)
        };
        advicePanel.SetResourceReference(BackgroundProperty, "TonalSurface");
        layout.Children.Add(advicePanel);

        var cancel = new Button { Content = TextFor("Cancel"), IsCancel = true, IsDefault = true };
        var confirm = new Button { Content = TextFor("DeletePermanently"), Margin = new Thickness(8, 0, 0, 0) };
        confirm.Click += (_, _) => DialogResult = true;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 16, 0, 0)
        };
        buttons.Children.Add(cancel);
        buttons.Children.Add(confirm);
        layout.Children.Add(buttons);
        Content = layout;
        Loaded += (_, _) => cancel.Focus();
    }

    private static TextBlock WrappedText(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

    private static void AddItems(Panel panel, IEnumerable<string>? items, double maxHeight)
    {
        if (items is null)
            return;
        var lines = string.Join(Environment.NewLine, items);
        if (lines.Length > 0)
            panel.Children.Add(new ScrollViewer
            {
                Content = WrappedText(lines), MaxHeight = maxHeight, Margin = new Thickness(0, 8, 0, 0),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
            });
    }
}
