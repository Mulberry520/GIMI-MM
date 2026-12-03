using System.IO;
using System.IO.Enumeration;

namespace ModManager;

internal sealed record ModAnchorMatches(
    IReadOnlyList<CatalogObject> Matches, IReadOnlyList<CatalogObject> SharedCandidates, bool Complete);

internal sealed record ModFileDetails(long? Size, bool? IsMerged, ModAnchorMatches? Anchors);

internal static class ModAttribution
{
    private static readonly Lazy<Dictionary<string, string[]>> AnchorIndex = new(() =>
        ClassificationResources.Read<Dictionary<string, string[]>>("ModelAnchorIndex")
            .SelectMany(item => item.Value.Select(hash => (Hash: hash, ObjectId: item.Key)))
            .GroupBy(anchor => anchor.Hash, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Select(anchor => anchor.ObjectId).Distinct().ToArray(),
                StringComparer.OrdinalIgnoreCase));

    // The mod root is depth zero. Import and edit suggestions search all active INIs.
    internal const int DetailIniDepth = 3;
    private static readonly EnumerationOptions Options = new() { AttributesToSkip = 0, IgnoreInaccessible = false };

    public static ModAnchorMatches Scan(DirectoryInfo root, CancellationToken token = default) =>
        Inspect(root, includeFileDetails: false, token).Anchors!;

    public static ModFileDetails InspectDetails(DirectoryInfo root, CancellationToken token) =>
        Inspect(root, includeFileDetails: true, token);

    private static ModFileDetails Inspect(DirectoryInfo root, bool includeFileDetails, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var index = AnchorIndex.Value.GetAlternateLookup<ReadOnlySpan<char>>();
        var matches = new HashSet<string>();
        var shared = new HashSet<string>();
        var hashesComplete = true;
        long? size = 0;
        bool? merged = false;
        var directories = new Stack<(string Path, int Depth, bool Active)>();
        directories.Push((root.FullName, 0, true));
        while (directories.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            var inspectIni = !includeFileDetails || directory.Depth <= DetailIniDepth;
            try
            {
                // Windows directory enumeration already supplies file lengths. Allocate paths only
                // for directories we enter and INIs we inspect, even when counting large asset trees.
                var entries = new FileSystemEnumerable<(string? Path, bool Directory, long Length)>(directory.Path,
                    (ref FileSystemEntry entry) =>
                    {
                        var needsPath = entry.IsDirectory || (inspectIni && entry.FileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase));
                        return (needsPath ? entry.ToFullPath() : null, entry.IsDirectory,
                            includeFileDetails && !entry.IsDirectory ? entry.Length : 0L);
                    }, Options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) => (entry.Attributes & FileAttributes.ReparsePoint) == 0
                };
                foreach (var entry in entries)
                {
                    token.ThrowIfCancellationRequested();
                    size += entry.Length;
                    if (entry.Path is null)
                        continue;
                    var name = Path.GetFileName(entry.Path.AsSpan());
                    var active = directory.Active && !name.StartsWith("DISABLED", StringComparison.OrdinalIgnoreCase);
                    if (entry.Directory)
                    {
                        if (includeFileDetails || active)
                            directories.Push((entry.Path, directory.Depth + 1, active));
                        continue;
                    }

                    if (includeFileDetails && name.Equals("merged.ini", StringComparison.OrdinalIgnoreCase))
                        merged = true;
                    if (active && !name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    {
                        try { ReadAnchors(entry.Path, index, matches, shared, token); }
                        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { hashesComplete = false; }
                    }
                }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                size = null;
                if (inspectIni)
                {
                    if (directory.Active)
                        hashesComplete = false;
                    if (merged == false)
                        merged = null;
                }
            }
        }

        token.ThrowIfCancellationRequested();
        return new(size, merged, new(ObjectsFor(matches), ObjectsFor(shared.Except(matches)), hashesComplete));
    }

    private static CatalogObject[] ObjectsFor(IEnumerable<string> ids) =>
        ids.Select(id => ClassificationResources.Objects[id]).OrderBy(item => item.Label).ToArray();

    private static void ReadAnchors(string path,
        Dictionary<string, string[]>.AlternateLookup<ReadOnlySpan<char>> index,
        HashSet<string> matches, HashSet<string> shared, CancellationToken token)
    {
        var isTextureOverride = false;
        using var reader = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        while (reader.ReadLine() is { } raw)
        {
            token.ThrowIfCancellationRequested();
            var line = raw.AsSpan().Trim();
            var comment = line.IndexOf(';');
            if (comment >= 0)
                line = line[..comment].TrimEnd();
            if (line.StartsWith("[", StringComparison.Ordinal))
            {
                isTextureOverride = line.EndsWith("]", StringComparison.Ordinal)
                    && line[1..^1].Trim().StartsWith("TextureOverride", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!isTextureOverride)
                continue;
            var separator = line.IndexOf('=');
            if (separator < 0 || !line[..separator].Trim().Equals("hash", StringComparison.OrdinalIgnoreCase))
                continue;

            var hash = line[(separator + 1)..].Trim();
            if (hash.Length != 8 || !index.TryGetValue(hash, out var ids))
                continue;
            if (ids.Length == 1)
                matches.Add(ids[0]);
            else
                shared.UnionWith(ids);
        }
    }
}
