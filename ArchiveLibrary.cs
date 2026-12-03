using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace ModManager;

internal sealed record ArchivedMod(string Path, string Name, long Length, DateTime Modified)
{
    public string DisplayName => ModNaming.BareName(System.IO.Path.GetFileNameWithoutExtension(Name));
    public override string ToString() => $"{Name}   ({Length / (1024d * 1024):N1} MB)";
}

internal sealed record ArchiveNameChange(ArchivedMod Before, string After);
internal sealed record ArchiveRenamePlan(string Directory, ArchiveNameChange[] Changes, bool FollowsWorkspace)
{
    public string RecoveryDirectory(ModWorkspace workspace) =>
        FollowsWorkspace ? ArchiveLibrary.DefaultPath(workspace.Root) : Directory;
}
internal sealed record ArchiveRenameRequest(ArchiveLibrary Library, ArchivedMod[] Packages);

internal sealed partial class ArchiveLibrary(string directory, bool followsWorkspace)
{
    public string DirectoryPath { get; } = Path.GetFullPath(directory);
    public static string DefaultPath(string workspaceRoot) => Path.Combine(workspaceRoot, "Archive");

    public static ArchiveLibrary Open(ModWorkspace workspace, string? customPath)
    {
        var directory = customPath ?? DefaultPath(workspace.Root);
        if (!Path.IsPathFullyQualified(directory))
            throw new IOException(TextFor("TheCustomArchiveLocationMustBeAnAbsolute"));
        var library = new ArchiveLibrary(directory, followsWorkspace: customPath is null);
        workspace.ValidateArchiveDirectory(library.DirectoryPath);
        return library;
    }

    public ArchivedMod[] Scan()
    {
        try
        {
            return new DirectoryInfo(DirectoryPath).EnumerateFiles()
                .Where(file => file.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase)
                    || file.Extension.Equals(".7z", StringComparison.OrdinalIgnoreCase)
                    || file.Extension.Equals(".rar", StringComparison.OrdinalIgnoreCase))
                .Where(file => !file.Attributes.HasFlag(FileAttributes.ReparsePoint))
                .OrderBy(file => file.Name, StringComparer.CurrentCultureIgnoreCase)
                .Select(file => new ArchivedMod(file.FullName, file.Name, file.Length, file.LastWriteTimeUtc))
                .ToArray();
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    public (ModEntry Entry, ArchivedMod? Replacement)[] PlanReplacements(ModEntry[] entries)
    {
        var archives = Scan().ToLookup(item => item.DisplayName, StringComparer.OrdinalIgnoreCase);
        return entries.Select(entry => (entry, SingleReplacement(archives[entry.DisplayName]))).ToArray();
    }

    public ArchivedMod? FindReplacement(string name) => SingleReplacement(FindCopies(name));

    private static ArchivedMod? SingleReplacement(IEnumerable<ArchivedMod> matches)
    {
        using var items = matches.GetEnumerator();
        if (!items.MoveNext())
            return null;
        var match = items.Current;
        if (items.MoveNext())
            throw new IOException(TextFor("MultipleArchivesHaveTheSameModNameResolve"));
        return match;
    }

    public ArchivedMod[] FindCopies(string name) =>
        Scan().Where(item => item.DisplayName.Equals(name, StringComparison.OrdinalIgnoreCase)).ToArray();

    public ArchiveRenamePlan PlanRename(ModWorkspace workspace, ModRename rename, ArchivedMod[] expected)
    {
        workspace.ValidateArchiveDirectory(DirectoryPath);
        var archives = Scan();
        var before = ModNaming.BareName(rename.Before);
        var after = ModNaming.BareName(rename.After);
        var sources = archives.Where(item => item.DisplayName.Equals(before, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (sources.Length == 0 || !sources.SequenceEqual(expected))
            throw new IOException(TextFor("TheMatchingArchiveHasChangedReopenEditMod"));
        if (archives.Any(item => item.DisplayName.Equals(after, StringComparison.OrdinalIgnoreCase)))
            throw new IOException(FormatText("AnArchiveAlreadyExistsForTheTargetName", after));

        var changes = sources.Select(item => new ArchiveNameChange(item, after + Path.GetExtension(item.Name))).ToArray();
        var targets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in changes)
        {
            if (!ModWorkspace.IsSafeName(change.After) || !targets.Add(change.After)
                || Exists(Path.Combine(DirectoryPath, change.After)))
                throw new IOException(FormatText("TheNewArchivePathIsOccupiedOrUnavailable", change.After));
        }
        return new(DirectoryPath, changes, followsWorkspace);
    }

    internal static void RenamePackages(ModWorkspace workspace, ArchiveRenamePlan plan, bool complete)
    {
        var library = Open(workspace, plan.FollowsWorkspace ? null : plan.Directory);
        foreach (var change in complete ? plan.Changes.AsEnumerable() : plan.Changes.Reverse())
        {
            if (!ModWorkspace.IsSafeName(change.Before.Name) || !ModWorkspace.IsSafeName(change.After))
                throw new IOException(TextFor("TheRecoveryRecordContainsAnInvalidArchiveName"));
            var before = Path.Combine(library.DirectoryPath, change.Before.Name);
            var after = Path.Combine(library.DirectoryPath, change.After);
            var original = change.Before with { Path = before };
            var renamed = change.Before with { Path = after, Name = change.After };
            if (Exists(before))
            {
                library.Verify(original);
                if (complete)
                    File.Move(before, after);
            }
            else
            {
                library.Verify(renamed);
                if (!complete)
                    File.Move(after, before);
            }
        }
    }

    private static bool Exists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    public void Delete(ModWorkspace workspace, ArchivedMod item)
    {
        using var guard = LibraryWriteLock.Acquire(workspace.Root, DirectoryPath);
        workspace.Operations.EnsureClear(workspace, DirectoryPath);
        workspace.ValidateArchiveDirectory(DirectoryPath);
        Verify(item);
        File.Delete(item.Path);
    }

    public void Verify(ArchivedMod item)
    {
        var file = new FileInfo(item.Path);
        if (!string.Equals(file.DirectoryName, Path.TrimEndingDirectorySeparator(DirectoryPath), StringComparison.OrdinalIgnoreCase)
            || !file.Name.Equals(item.Name, StringComparison.OrdinalIgnoreCase) || !file.Exists
            || file.Attributes.HasFlag(FileAttributes.ReparsePoint) || file.Length != item.Length || file.LastWriteTimeUtc != item.Modified)
            throw new IOException(TextFor("TheArchiveFileHasChangedRefreshTheArchive"));
    }

    private static Dictionary<string, string> Snapshot(DirectoryInfo root, CancellationToken token = default)
    {
        var files = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.TryPop(out var directory))
        {
            foreach (var child in directory.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(FormatText("CannotArchiveAModThatContainsLinks", child.FullName));
                if (child is DirectoryInfo subdirectory)
                {
                    pending.Push(subdirectory);
                    continue;
                }
                using var input = File.OpenRead(child.FullName);
                files.Add(Path.GetRelativePath(root.FullName, child.FullName), HashStream(input, token));
            }
        }
        return files;
    }

    private static bool SameSnapshot(Dictionary<string, string> expected, Dictionary<string, string> actual) =>
        expected.Count == actual.Count && expected.All(file => actual.GetValueOrDefault(file.Key) == file.Value);

    private static void VerifyPackage(string path, Dictionary<string, string> files, CancellationToken token)
    {
        using var archive = ZipFile.OpenRead(path);
        var verified = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries.Where(entry => entry.Name.Length > 0))
        {
            using var stream = entry.Open();
            verified.Add(entry.FullName.Replace('/', Path.DirectorySeparatorChar),
                HashStream(stream, token));
        }
        if (!SameSnapshot(files, verified))
            throw new IOException(TextFor("ArchiveVerificationFailedTheWorkspaceModWasKept"));
    }

    private static string HashStream(Stream stream, CancellationToken token) => Convert.ToHexString(
        token.CanBeCanceled ? SHA256.HashDataAsync(stream, token).GetAwaiter().GetResult() : SHA256.HashData(stream));

}
