using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace ModManager;

internal static class ObjectCardImages
{
    private static readonly Dictionary<string, Thumbnail> Cache = new(StringComparer.Ordinal);
    private static readonly SemaphoreSlim DecodeSlots = new(2);

    public static Thumbnail Get(CatalogObject item)
    {
        if (!Cache.TryGetValue(item.Id, out var thumbnail))
        {
            thumbnail = new Thumbnail();
            Cache.Add(item.Id, thumbnail);
            thumbnail.Load(item, Application.Current.Dispatcher);
        }
        return thumbnail;
    }

    internal sealed class Thumbnail : INotifyPropertyChanged
    {
        public BitmapSource? Source { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        public async void Load(CatalogObject item, Dispatcher dispatcher)
        {
            await DecodeSlots.WaitAsync().ConfigureAwait(false);
            BitmapSource? source;
            try { source = await Task.Run(() => Read(item)).ConfigureAwait(false); }
            finally { DecodeSlots.Release(); }

            if (source is not null)
                _ = dispatcher.InvokeAsync(() =>
                {
                    Source = source;
                    PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Source)));
                }, DispatcherPriority.Background);
        }
    }

    private static BitmapSource? Read(CatalogObject item)
    {
        var folder = ClassificationResources.Category(item.Kind).ArtFolder;
        if (folder is null)
            return null;
        var uri = new Uri($"/GIMIMM;component/Resources/ObjectArt/{folder}/{item.Id}.png", UriKind.Relative);
        try
        {
            using var stream = Application.GetResourceStream(uri)?.Stream;
            if (stream is null)
                return null;
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.StreamSource = stream;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.DecodePixelWidth = 160;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch (Exception error) when (PreviewImages.IsImageError(error)) { return null; }
    }
}
