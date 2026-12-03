using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ModManager;

internal sealed class LibraryWriteLock : IDisposable
{
    private readonly List<Mutex> held = [];

    public static LibraryWriteLock Acquire(string workspace, string? archive = null)
    {
        var guard = new LibraryWriteLock();
        var paths = new[] { workspace, archive }.OfType<string>().Select(PathKey)
            .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        try
        {
            foreach (var path in paths)
            {
                var name = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(path)));
                var mutex = new Mutex(false, $"Local\\ModManager.LibraryWrite.{name}");
                try
                {
                    try
                    {
                        if (!mutex.WaitOne(TimeSpan.FromSeconds(2)))
                            throw new IOException(TextFor("AnotherWindowIsWritingToTheSameWorkspace"));
                    }
                    catch (AbandonedMutexException) { }
                    guard.held.Add(mutex);
                }
                catch
                {
                    mutex.Dispose();
                    throw;
                }
            }
            return guard;
        }
        catch
        {
            guard.Dispose();
            throw;
        }
    }

    public static string PathKey(string path)
    {
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (full.StartsWith("\\\\?\\UNC\\", StringComparison.OrdinalIgnoreCase))
            full = "\\\\" + full[8..];
        else if (full.StartsWith("\\\\?\\", StringComparison.Ordinal) && full.Length > 5 && full[5] == ':')
            full = full[4..];
        return full.ToUpperInvariant();
    }

    public void Dispose()
    {
        for (var index = held.Count - 1; index >= 0; index--)
        {
            held[index].ReleaseMutex();
            held[index].Dispose();
        }
        held.Clear();
    }
}

internal enum FileTransferStage { Preparing, Verified, PreviousBackedUp, Published, WorkspaceMoved }

internal sealed record FileTransfer(Guid Id, string WorkspaceId, string Workspace, string Archive, string Name, bool Restoring,
    DateTime SourceCreated = default, string? PreviousName = null, string? PreviousDigest = null,
    string? PackageDigest = null, FileTransferStage Stage = FileTransferStage.Preparing,
    ArchiveFormat Format = ArchiveFormat.Zip, bool ArchiveFollowsWorkspace = false)
{
    public bool Affects(ModWorkspace workspace, string? archive)
    {
        if (WorkspaceId == workspace.Id)
            return true;

        var workspaceKey = LibraryWriteLock.PathKey(workspace.Root);
        var archiveKey = archive is null ? null : LibraryWriteLock.PathKey(archive);
        var origin = LibraryWriteLock.PathKey(Workspace);
        var destination = LibraryWriteLock.PathKey(Archive);
        return origin == workspaceKey || destination == workspaceKey || origin == archiveKey || destination == archiveKey;
    }
}

internal sealed class FileOperationJournal(string directory)
{
    private string PathFor(Guid id) => Path.Combine(directory, $"{id:N}.json");

    public FileTransfer[] Pending(ModWorkspace workspace, string? archive = null)
    {
        try
        {
            return Directory.EnumerateFiles(directory, "*.json")
                .Select(path => Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out var id) ? Read(id) : null)
                .OfType<FileTransfer>().Where(item => item.Affects(workspace, archive)).ToArray();
        }
        catch (DirectoryNotFoundException) { return []; }
    }

    public void EnsureClear(ModWorkspace workspace, string? archive = null)
    {
        if (Pending(workspace, archive).FirstOrDefault() is { } pending)
            throw new IOException(FormatText("HasAnInterruptedArchiveOrRestoreOperationRefresh", pending.Name));
    }

    public FileTransfer? Read(Guid id)
    {
        var path = PathFor(id);
        try
        {
            using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            var transfer = JsonSerializer.Deserialize<FileTransfer>(input);
            if (transfer is null || transfer.Id != id || !WorkspaceIdentity.IsValidHash(transfer.WorkspaceId)
                || string.IsNullOrEmpty(transfer.Workspace)
                || !Path.IsPathFullyQualified(transfer.Workspace) || string.IsNullOrEmpty(transfer.Archive)
                || !Path.IsPathFullyQualified(transfer.Archive) || string.IsNullOrEmpty(transfer.Name)
                || !ModWorkspace.IsSafeName(transfer.Name) || !Enum.IsDefined(transfer.Stage) || !Enum.IsDefined(transfer.Format)
                || (transfer.PreviousName is { } previous && !ModWorkspace.IsSafeName(previous)))
                throw new IOException(FormatText("InvalidFileOperationRecord", path));
            return transfer;
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
        catch (JsonException error) { throw new IOException(FormatText("CouldNotReadTheFileOperationRecord", path), error); }
    }

    public void Save(FileTransfer transfer)
    {
        Directory.CreateDirectory(directory);
        var path = PathFor(transfer.Id);
        var temporary = path + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, transfer);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Trace.TraceWarning(TextFor("CouldNotRemoveTemporaryOperationRecord"), temporary, error.Message);
            }
        }
    }

    public void Complete(FileTransfer transfer)
    {
        var path = PathFor(transfer.Id);
        File.Delete(path + ".tmp");
        File.Delete(path);
    }
}
