using System.IO;

namespace ModManager;

internal enum ArchiveFormat { Zip, SevenZip }

internal sealed partial class ArchiveLibrary
{
    private sealed class RecoveryFileException(string key, string? path = null)
        : IOException(path is null ? TextFor(key) : FormatText(key, path))
    {
        public string FailureKey { get; } = path is null ? key : $"{key}:{path}";
    }

    internal static string PackageName(string name, ArchiveFormat format) => ModNaming.BareName(name) + (format switch
    {
        ArchiveFormat.Zip => ".zip",
        ArchiveFormat.SevenZip => ".7z",
        _ => throw new ArgumentOutOfRangeException(nameof(format))
    });

    public string Archive(ModWorkspace workspace, ModEntry entry, ArchivedMod? replacement,
        ArchiveFormat format = ArchiveFormat.Zip, CancellationToken token = default)
    {
        using var guard = LibraryWriteLock.Acquire(workspace.Root, DirectoryPath);
        workspace.Operations.EnsureClear(workspace, DirectoryPath);
        workspace.ValidateArchiveDirectory(DirectoryPath);
        workspace.ValidateArchiveSource(entry);
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(DirectoryPath);
        if (FindReplacement(entry.DisplayName) != replacement)
            throw new IOException(TextFor("TheMatchingArchiveHasChangedConfirmTheOperation"));

        var transfer = new FileTransfer(Guid.NewGuid(), workspace.Id, workspace.Root, DirectoryPath, entry.Name,
            Restoring: false, SourceCreated: entry.CreationTime, PreviousName: replacement?.Name, Format: format,
            ArchiveFollowsWorkspace: followsWorkspace);
        var target = ArchiveTarget(transfer);
        if (Exists(target) && !target.Equals(replacement?.Path, StringComparison.OrdinalIgnoreCase))
            throw new IOException(FormatText("TheArchiveDestinationIsOccupied", target));
        workspace.Operations.Save(transfer);
        try
        {
            var pending = PendingPackage(transfer);
            var source = workspace.ValidateModDirectory(entry);
            var files = Snapshot(source, token);
            if (files.Count == 0)
                throw new IOException(TextFor("ThereAreNoFilesToArchive"));
            if (format == ArchiveFormat.SevenZip)
                ArchiveImport.CreateSevenZip(source, pending, token);
            else
                ArchiveImport.CreateZip(source, pending, token);
            using (var stream = File.Open(pending, FileMode.Open, FileAccess.Write, FileShare.None))
                stream.Flush(flushToDisk: true);
            VerifyTransferPackage(transfer, pending, files, token);
            workspace.ValidateArchiveSource(entry);
            if (!SameSnapshot(files, Snapshot(source, token)))
                throw new IOException(TextFor("TheModSFilesChangedDuringArchivingTry"));
            if (replacement is not null)
                Verify(replacement);

            transfer = transfer with
            {
                PackageDigest = Digest(pending, token),
                PreviousDigest = replacement is null ? null : Digest(replacement.Path, token),
                Stage = FileTransferStage.Verified
            };
            token.ThrowIfCancellationRequested();
            workspace.Operations.Save(transfer);
            if (replacement is not null)
            {
                File.Move(replacement.Path, BackupPackage(transfer));
                transfer = transfer with { Stage = FileTransferStage.PreviousBackedUp };
                workspace.Operations.Save(transfer);
            }
            File.Move(pending, target);
            transfer = transfer with { Stage = FileTransferStage.Published };
            workspace.Operations.Save(transfer);

            var parked = ParkedDirectory(transfer);
            Directory.Move(workspace.ValidateModDirectory(entry).FullName, parked);
            try
            {
                if (!SameSnapshot(files, Snapshot(new DirectoryInfo(parked), token)))
                    throw new IOException(TextFor("TheModSFilesChangedWhileItWas"));
                token.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException)
            {
                RequireDirectory(parked, transfer.SourceCreated);
                Directory.Move(parked, source.FullName);
                throw;
            }
            // From this point cleanup can remove the parked source and previous package.
            transfer = transfer with { Stage = FileTransferStage.WorkspaceMoved };
            workspace.Operations.Save(transfer);
            CompleteArchive(workspace, transfer);
        }
        catch (Exception error) when (IsTransferError(error) || error is OperationCanceledException)
        {
            if (!RecoverAfterFailure(workspace, transfer, error))
                throw;
        }
        return FormatText("ArchivedTo", target);
    }

    public string Restore(ModWorkspace workspace, ArchivedMod item, CancellationToken token = default)
    {
        using var guard = LibraryWriteLock.Acquire(workspace.Root, DirectoryPath);
        workspace.Operations.EnsureClear(workspace, DirectoryPath);
        workspace.ValidateArchiveDirectory(DirectoryPath);
        Verify(item);
        token.ThrowIfCancellationRequested();
        var transfer = new FileTransfer(Guid.NewGuid(), workspace.Id, workspace.Root, DirectoryPath, item.Name, Restoring: true,
            ArchiveFollowsWorkspace: followsWorkspace);
        var unwrap = !Path.GetExtension(item.Name).Equals(".zip", StringComparison.OrdinalIgnoreCase);
        workspace.Operations.Save(transfer);
        string? restored = null;
        try
        {
            restored = workspace.RestoreArchive(item.Path, RestoreDirectory(transfer), unwrap, token);
            workspace.Operations.Save(transfer with { Stage = FileTransferStage.WorkspaceMoved });
            CompleteRestore(workspace, transfer);
        }
        catch (Exception error) when (IsTransferError(error) || error is OperationCanceledException)
        {
            RecoverAfterFailure(workspace, transfer, error);
            if (restored is null)
                throw;
        }
        return restored;
    }

    internal static string[] RecoverTransfers(ModWorkspace current, ArchiveLibrary? selectedArchive)
    {
        var messages = new List<string>();
        foreach (var pending in current.Operations.Pending(current, selectedArchive?.DirectoryPath))
        {
            var archive = pending.Archive;
            try
            {
                var root = pending.Workspace;
                if (pending.WorkspaceId == current.Id && WorkspaceIdentity.Read(root) != current.Id)
                    root = current.Root;
                archive = pending.ArchiveFollowsWorkspace ? DefaultPath(root) : pending.Archive;
                using var guard = LibraryWriteLock.Acquire(root, archive);
                if (current.Operations.Read(pending.Id) is not { } transfer)
                    continue;
                if (WorkspaceIdentity.Read(root) != transfer.WorkspaceId)
                    throw new RecoveryFileException("CouldNotVerifyTheIdentityOfTheFolder", root);
                var workspace = LibraryWriteLock.PathKey(root) == LibraryWriteLock.PathKey(current.Root)
                    ? current : new ModWorkspace(root, current.LocalData);
                var library = Open(workspace, transfer.ArchiveFollowsWorkspace ? null : archive);
                transfer = transfer with { Workspace = workspace.Root, Archive = library.DirectoryPath };
                var published = library.RecoverTransfer(workspace, transfer);
                var outcome = transfer.Restoring ? TextFor("RemovedTheStagingFolderFromTheInterruptedOperation")
                    : published ? TextFor("CompletedTheInterruptedArchiveOperation") : TextFor("RolledBackTheInterruptedArchiveOperation");
                var message = $"{outcome}「{transfer.Name}」。";
                messages.Add(message);
                try
                {
                    new OperationHistory(workspace).Append(new HistoryTask(transfer.Id,
                        DateTimeOffset.Now, HistoryAction.Recover,
                        [new(HistoryAction.Recover, HistoryResult.Success, transfer.Name, message, Path: transfer.Archive)],
                        Context: null, RecoveryTransferId: transfer.Id));
                }
                catch (Exception error) when (IsTransferError(error))
                {
                    messages.Add(FormatText("CouldNotLogTheRecoveryResult", error.Message));
                }
            }
            catch (Exception error) when (IsTransferError(error))
            {
                messages.Add(FormatText("StillNeedsRecovery", pending.Name, error.Message));
                try
                {
                    var history = new OperationHistory(UserDataPaths.Workspace(pending.WorkspaceId, current.LocalData));
                    var failureKey = error is RecoveryFileException known ? known.FailureKey
                        : FormattableString.Invariant($"{error.GetType().Name}:{error.HResult:X8}:{error.TargetSite?.DeclaringType?.FullName}.{error.TargetSite?.Name}");
                    history.AppendRecoveryFailure(pending.Id, pending.Name, archive, failureKey, error.Message);
                }
                catch (Exception logError) when (IsTransferError(logError))
                {
                    messages.Add(FormatText("CouldNotLogTheRecoveryResult", logError.Message));
                }
            }
        }
        return messages.ToArray();
    }

    private bool RecoverAfterFailure(ModWorkspace workspace, FileTransfer transfer, Exception originalError)
    {
        try
        {
            return workspace.Operations.Read(transfer.Id) is { } pending && RecoverTransfer(workspace, pending);
        }
        catch (Exception error) when (IsTransferError(error))
        {
            var staging = transfer.Restoring ? RestoreDirectory(transfer) : ParkedDirectory(transfer);
            throw new IOException(FormatText("TheOperationStillNeedsRecoveryReopenOrRefresh", originalError.Message)
                + FormatText("WorkspaceStagingLocation", staging, error.Message), error);
        }
    }

    private bool RecoverTransfer(ModWorkspace workspace, FileTransfer transfer)
    {
        RequireDirectory(workspace.Root);
        workspace.ValidateArchiveDirectory(DirectoryPath);
        if (transfer.Restoring)
        {
            CompleteRestore(workspace, transfer);
            return transfer.Stage == FileTransferStage.WorkspaceMoved;
        }

        RequireDirectory(DirectoryPath);
        if (transfer.Stage == FileTransferStage.Preparing)
        {
            RemoveTemporaryDirectory(VerificationDirectory(transfer));
            RemoveFile(PendingPackage(transfer));
            workspace.Operations.Complete(transfer);
            return false;
        }

        var parked = ParkedDirectory(transfer);
        if (transfer.Stage == FileTransferStage.WorkspaceMoved || Exists(parked))
        {
            if (transfer.Stage != FileTransferStage.WorkspaceMoved)
            {
                RequireDirectory(parked, transfer.SourceCreated);
                if (!Exists(ArchiveTarget(transfer)))
                {
                    var mods = Path.Combine(workspace.Root, "Mods");
                    RequireDirectory(mods);
                    Directory.Move(parked, Path.Combine(mods, transfer.Name));
                    RollbackArchive(workspace, transfer);
                    return false;
                }
                VerifyDigest(ArchiveTarget(transfer), transfer.PackageDigest);
                VerifyTransferPackage(transfer, ArchiveTarget(transfer), Snapshot(new DirectoryInfo(parked)));
                transfer = transfer with { Stage = FileTransferStage.WorkspaceMoved };
                workspace.Operations.Save(transfer);
            }
            CompleteArchive(workspace, transfer);
            return true;
        }

        RollbackArchive(workspace, transfer);
        return false;
    }

    private void RollbackArchive(ModWorkspace workspace, FileTransfer transfer)
    {
        var mods = Path.Combine(workspace.Root, "Mods");
        RequireDirectory(mods);
        var source = Path.Combine(mods, transfer.Name);
        RequireDirectory(source, transfer.SourceCreated);

        var backup = BackupPackage(transfer);
        var target = ArchiveTarget(transfer);
        var previous = transfer.PreviousName is { } name ? Path.Combine(DirectoryPath, name) : null;
        var backedUp = Exists(backup);
        if (backedUp)
        {
            if (previous is null || (!target.Equals(previous, StringComparison.OrdinalIgnoreCase) && Exists(previous)))
                throw new RecoveryFileException("TheOriginalArchiveNameIsOccupiedTheOld");
            VerifyDigest(backup, transfer.PreviousDigest);
        }
        else if (previous is not null)
            VerifyDigest(previous, transfer.PreviousDigest);

        var originalStillAtTarget = !backedUp && target.Equals(previous, StringComparison.OrdinalIgnoreCase);
        if (!originalStillAtTarget && Exists(target))
        {
            VerifyDigest(target, transfer.PackageDigest);
            VerifyTransferPackage(transfer, target, Snapshot(new DirectoryInfo(source)));
            File.Delete(target);
        }
        if (backedUp)
            File.Move(backup, previous!);
        RemoveTemporaryDirectory(VerificationDirectory(transfer));
        RemoveFile(PendingPackage(transfer));
        workspace.Operations.Complete(transfer);
    }

    private void CompleteArchive(ModWorkspace workspace, FileTransfer transfer)
    {
        VerifyDigest(ArchiveTarget(transfer), transfer.PackageDigest);
        RemoveTemporaryDirectory(VerificationDirectory(transfer));
        var parked = ParkedDirectory(transfer);
        if (Exists(parked))
        {
            RequireDirectory(parked, transfer.SourceCreated);
            Directory.Delete(parked, recursive: true);
        }
        var backup = BackupPackage(transfer);
        if (Exists(backup))
        {
            VerifyDigest(backup, transfer.PreviousDigest);
            File.Delete(backup);
        }
        RemoveFile(PendingPackage(transfer));
        workspace.Operations.Complete(transfer);
    }

    private static void CompleteRestore(ModWorkspace workspace, FileTransfer transfer)
    {
        RemoveTemporaryDirectory(RestoreDirectory(transfer));
        workspace.Operations.Complete(transfer);
    }

    private static void VerifyTransferPackage(FileTransfer transfer, string path, Dictionary<string, string> files, CancellationToken token = default)
    {
        if (transfer.Format == ArchiveFormat.Zip)
        {
            VerifyPackage(path, files, token);
            return;
        }

        var staging = VerificationDirectory(transfer);
        RemoveTemporaryDirectory(staging);
        try
        {
            ArchiveImport.Extract(path, staging, token);
            if (new DirectoryInfo(staging).GetFileSystemInfos() is not [DirectoryInfo wrapper]
                || !wrapper.Name.Equals(transfer.Name, StringComparison.Ordinal)
                || !SameSnapshot(files, Snapshot(wrapper, token)))
                throw new RecoveryFileException("ZVerificationFailedTheArchiveCouldNotBe");
        }
        finally { RemoveTemporaryDirectory(staging); }
    }

    private static void RemoveTemporaryDirectory(string path)
    {
        if (Exists(path))
        {
            RequireDirectory(path);
            Directory.Delete(path, recursive: true);
        }
    }

    private string ArchiveTarget(FileTransfer transfer) => Path.Combine(DirectoryPath, PackageName(transfer.Name, transfer.Format));
    private string PendingPackage(FileTransfer transfer) => Path.Combine(DirectoryPath, $".pending-{transfer.Id:N}");
    private string BackupPackage(FileTransfer transfer) => Path.Combine(DirectoryPath, $".backup-{transfer.Id:N}");
    private static string ParkedDirectory(FileTransfer transfer) => Path.Combine(transfer.Workspace, $".gimi-archived-{transfer.Id:N}");
    private static string RestoreDirectory(FileTransfer transfer) => Path.Combine(transfer.Workspace, $".gimi-restore-{transfer.Id:N}");
    private static string VerificationDirectory(FileTransfer transfer) => Path.Combine(transfer.Workspace, $".gimi-verify-{transfer.Id:N}");

    private static void RequireDirectory(string path, DateTime? created = null)
    {
        var directory = new DirectoryInfo(path);
        if (!directory.Exists || directory.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || (created is { } expected && directory.CreationTimeUtc != expected))
            throw new RecoveryFileException("CouldNotVerifyTheIdentityOfTheFolder", path);
    }

    private static string Digest(string path, CancellationToken token = default)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new RecoveryFileException("TheArchiveMustBeARegularFile", path);
        using var input = File.OpenRead(path);
        return HashStream(input, token);
    }

    private static void VerifyDigest(string path, string? expected)
    {
        if (expected is null || Digest(path) != expected)
            throw new RecoveryFileException("TheFileDiffersFromTheOperationRecordAnd", path);
    }

    private static void RemoveFile(string path)
    {
        if (!Exists(path))
            return;
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new RecoveryFileException("CannotRemoveANonRegularFile", path);
        File.Delete(path);
    }

    private static bool IsTransferError(Exception error) => error is IOException or UnauthorizedAccessException
        or InvalidDataException or InvalidOperationException or NotSupportedException or ArgumentException;
}
