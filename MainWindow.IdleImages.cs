using System.Windows;
using System.Windows.Media.Imaging;

namespace ModManager;

public partial class MainWindow
{
    private const string IdleImageResourcePrefix = "GIMIMM.IdleImages.";
    private static readonly Lazy<string[]> IdleImageResources = new(() =>
        typeof(MainWindow).Assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(IdleImageResourcePrefix, StringComparison.OrdinalIgnoreCase)
                && name.EndsWith(".png", StringComparison.OrdinalIgnoreCase))
            .ToArray());

    private int displayedIdleImage = -1;

    private void UpdateIdleImageVisibility(bool visible)
    {
        if (visible && IdleImageButton.Visibility != Visibility.Visible)
            ShowRandomIdleImage();
        IdleImageButton.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChangeIdleImage(object sender, RoutedEventArgs e) => ShowRandomIdleImage();

    private void ShowRandomIdleImage()
    {
        var resources = IdleImageResources.Value;
        if (resources.Length == 0 || (resources.Length == 1 && displayedIdleImage == 0))
            return;

        var next = Random.Shared.Next(resources.Length - (displayedIdleImage >= 0 ? 1 : 0));
        if (displayedIdleImage >= 0 && next >= displayedIdleImage)
            next++;

        displayedIdleImage = next;
        try
        {
            using var stream = typeof(MainWindow).Assembly.GetManifestResourceStream(resources[next]);
            if (stream is null)
            {
                IdleImage.SetResourceReference(System.Windows.Controls.Image.SourceProperty, "MissingImage");
                return;
            }
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            IdleImage.Source = image;
        }
        catch (Exception error) when (PreviewImages.IsImageError(error))
        {
            IdleImage.SetResourceReference(System.Windows.Controls.Image.SourceProperty, "MissingImage");
        }
    }
}
