using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Media.Imaging;

namespace ModManager;

internal sealed record ModPreview(string FileName, BitmapSource Image);

internal static class PreviewImages
{
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".bmp", ".gif"
    };

    public static string[] List(ModWorkspace workspace, ModEntry entry)
    {
        var root = workspace.ValidateModDirectory(entry);
        var files = new List<string>();
        foreach (var folderName in new[] { "preview", "previews", "" })
        {
            var folder = new DirectoryInfo(Path.Combine(root.FullName, folderName));
            if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                continue;

            files.AddRange(folder.EnumerateFiles().Where(file => IsImage(file.Extension)
                    && !file.Attributes.HasFlag(FileAttributes.ReparsePoint)
                    && (folderName.Length > 0 || file.Name.StartsWith("preview", StringComparison.OrdinalIgnoreCase)))
                .OrderByDescending(file => file.LastWriteTimeUtc).ThenByDescending(file => file.Name, StringComparer.OrdinalIgnoreCase)
                .Select(file => file.FullName));
        }
        return files.ToArray();
    }

    public static ModPreview Read(string path)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(TextFor("ThePreviewImageMustBeARegularFile"));
        return new(Path.GetFileName(path), Decode(path, maxDimension: 2048));
    }

    public static void Delete(ModWorkspace workspace, ModEntry entry, string path)
    {
        using var guard = LibraryWriteLock.Acquire(workspace.Root);
        workspace.Operations.EnsureClear(workspace);
        if (!List(workspace, entry).Contains(path, StringComparer.OrdinalIgnoreCase))
            throw new IOException(TextFor("TheCurrentPreviewImageCouldNotBeFound"));
        var file = new FileInfo(path);
        VerifyFolder(file.Directory!);
        if (!file.Exists || file.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(TextFor("ThePreviewImageChangedRefreshAndTryAgain"));
        file.Delete();
    }

    public static string Paste(ModWorkspace workspace, ModEntry entry, BitmapSource bitmap) =>
        Save(workspace, entry, ".png", output =>
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            encoder.Save(output);
        });

    public static string Import(ModWorkspace workspace, ModEntry entry, string source)
    {
        var extension = Path.GetExtension(source);
        if (!CanImport(source))
            throw new IOException(TextFor("ChooseAPNGJPEGBMPOrGIFImage"));

        return Save(workspace, entry, extension.ToLowerInvariant(), output =>
        {
            using var input = File.OpenRead(source);
            input.CopyTo(output);
        });
    }

    public static bool IsImageError(Exception error) => error is IOException or UnauthorizedAccessException
        or FormatException or NotSupportedException or ExternalException or ArgumentException;

    public static bool CanImport(string path) => IsImage(Path.GetExtension(path));

    private static bool IsImage(string extension) => Extensions.Contains(extension);

    private static string Save(ModWorkspace workspace, ModEntry entry, string extension, Action<Stream> write)
    {
        using var guard = LibraryWriteLock.Acquire(workspace.Root);
        workspace.Operations.EnsureClear(workspace);
        var root = workspace.ValidateModDirectory(entry);
        var folder = Directory.CreateDirectory(Path.Combine(root.FullName, "preview"));
        VerifyFolder(folder);

        var id = Guid.NewGuid().ToString("N");
        var name = $"preview-{DateTime.Now:yyyyMMdd-HHmmss}-{id[..8]}{extension}";
        var temporary = Path.Combine(folder.FullName, $".preview-{id}.tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                write(output);

            _ = Decode(temporary);
            workspace.ValidateModDirectory(entry);
            VerifyFolder(folder);
            File.Move(temporary, Path.Combine(folder.FullName, name));
            return name;
        }
        catch (Exception error) when (IsImageError(error))
        {
            throw new IOException(FormatText("CouldNotSaveThePreviewImage", error.Message), error);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning(TextFor("CouldNotRemoveTemporaryPreviewFile"), temporary, error.Message);
            }
        }
    }

    private static void VerifyFolder(DirectoryInfo folder)
    {
        folder.Refresh();
        if (!folder.Exists || folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(TextFor("ThePreviewFolderMustBeARegularFolder"));
    }

    private static BitmapSource Decode(string file, int maxDimension = 640)
    {
        using var stream = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var metadata = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
        var width = metadata.PixelWidth;
        var height = metadata.PixelHeight;
        stream.Position = 0;

        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = stream;
        if (width > maxDimension && width >= height)
            image.DecodePixelWidth = maxDimension;
        else if (height > maxDimension)
            image.DecodePixelHeight = maxDimension;
        image.EndInit();
        image.Freeze();
        return image;
    }
}
