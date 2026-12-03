using System.IO;

namespace ModManager;

internal sealed record ModEntry(string Name, string FullPath, bool Disabled, bool CanToggle, DateTime CreationTime)
{
    public string DisplayName => Disabled ? Name[ModWorkspace.DisabledPrefix.Length..] : Name;
    public string StatusKey => Disabled ? "StatusDisabled" : "StatusEnabled";
    public string Status => TextFor(StatusKey);
}

internal sealed record WorkspaceSnapshot(IReadOnlyList<ModEntry> Entries, bool SupportsToggling, int LooseFiles);
internal sealed record ModRename(string Before, string After, DateTime CreationTime);

internal sealed class ModWorkspace
{
    public const string DisabledPrefix = "disabled-";
    private const StringComparison FileNameComparison = StringComparison.OrdinalIgnoreCase;

    public ModWorkspace(string root) : this(root, null) { }

    public ModWorkspace(string root, string? localData)
    {
        Root = Path.GetFullPath(root);
        LocalData = localData;
        ModsPath = Path.Combine(Root, "Mods");
        ConfigPath = Path.Combine(Root, "d3dx.ini");
        ValidateRoot();
        if (!File.Exists(ConfigPath))
            throw new IOException(TextFor("ChooseAGIMIFolderThatContainsD3dxIni"));

        (Id, IdentityWasReplaced) = WorkspaceIdentity.Open(Root);
        SettingsDirectory = UserDataPaths.Workspace(Id, localData);
        TempDirectory = Path.Combine(UserDataPaths.Temp(localData), Id);
        Directory.CreateDirectory(SettingsDirectory);
        Operations = new FileOperationJournal(Path.Combine(UserDataPaths.Temp(localData), "FileOperations"));
    }

    public string Root { get; }
    public string Id { get; }
    public bool IdentityWasReplaced { get; }
    internal string? LocalData { get; }
    internal string SettingsDirectory { get; }
    internal string TempDirectory { get; }
    internal FileOperationJournal Operations { get; }
    internal string ModsPath { get; }
    private string ConfigPath { get; }

    public WorkspaceSnapshot Scan()
    {
        var supportsToggling = HasStandardRules();
        if (!TryGetModsDirectory())
            return new WorkspaceSnapshot([], supportsToggling, 0);

        var entries = new List<ModEntry>();
        var looseFiles = 0;
        foreach (var item in new DirectoryInfo(ModsPath).EnumerateFileSystemInfos())
        {
            var attributes = item.Attributes;
            if (!attributes.HasFlag(FileAttributes.Directory))
            {
                looseFiles++;
                continue;
            }

            var disabled = item.Name.StartsWith(DisabledPrefix, FileNameComparison);
            var displayName = disabled ? item.Name[DisabledPrefix.Length..] : item.Name;
            var canToggle = supportsToggling
                && !attributes.HasFlag(FileAttributes.ReparsePoint)
                && IsToggleName(displayName);
            entries.Add(new ModEntry(item.Name, item.FullName, disabled, canToggle, item.CreationTimeUtc));
        }

        return new WorkspaceSnapshot(
            entries.OrderBy(item => item.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.Name, StringComparer.Ordinal).ToArray(),
            supportsToggling, looseFiles);
    }

    public ModRename Toggle(ModEntry entry)
    {
        if (!entry.CanToggle)
            throw new InvalidOperationException(TextFor("ThisFolderCannotBeToggled"));

        var target = entry.Disabled ? entry.DisplayName : DisabledPrefix + entry.Name;
        return Move(entry.Name, target, entry.CreationTime);
    }

    public ModRename PlanInfoRename(ModEntry entry, ModCategoryOption option, string description)
    {
        var (names, descriptions) = GetRenameConflicts(entry, option);
        var target = ModNaming.NameForInfo(entry.Name, option, description);
        if (ModNaming.Description(target).Length > 0 && !IsRenameTaken(target, names, descriptions))
            return new(entry.Name, target.Equals(entry.Name, FileNameComparison) ? entry.Name : target, entry.CreationTime);

        for (var attempt = 0; attempt < 16; attempt++)
        {
            target = ModNaming.NameForInfo(entry.Name, option, description, ModNaming.RandomSuffix());
            if (!target.Equals(entry.Name, FileNameComparison) && !IsRenameTaken(target, names, descriptions))
                return new(entry.Name, target, entry.CreationTime);
        }
        throw new IOException(TextFor("CouldNotGenerateAnAvailableModNameTry"));
    }

    public void RenameForInfo(ModEntry entry, ModCategoryOption option, ModRename plan)
    {
        var (names, descriptions) = GetRenameConflicts(entry, option);
        if (IsRenameTaken(plan.After, names, descriptions))
            throw new IOException(TextFor("TheMatchingModChangedWhileSavingTryAgain"));

        Move(entry.Name, plan.After, entry.CreationTime);
    }

    private (HashSet<string> Names, HashSet<string> Descriptions) GetRenameConflicts(ModEntry entry, ModCategoryOption option)
    {
        var source = ValidateModDirectory(entry);
        var entries = Scan().Entries;
        var current = entries.FirstOrDefault(item => item.Name.Equals(source.Name, FileNameComparison)
            && item.CreationTime == entry.CreationTime);
        if (current?.CanToggle != true)
            throw new IOException(TextFor("TheModFolderOrLoadingRulesChangedRefresh"));

        var others = entries.Where(item => !item.Name.Equals(current.Name, FileNameComparison))
            .Select(item => (Entry: item, Named: ModNaming.Classify(item.DisplayName))).ToArray();
        if (!current.Disabled && option.Object is { } selected && others.Any(item =>
                !item.Entry.Disabled && item.Named.Object?.Id == selected.Id))
            throw new IOException(FormatText("AlreadyHasAnEnabledModDisableOneOf", selected.Label));

        var names = new DirectoryInfo(ModsPath).EnumerateFileSystemInfos()
            .Where(item => !item.Name.Equals(current.Name, FileNameComparison))
            .Select(item => ModNaming.BareName(item.Name)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var descriptions = others.Where(item => option.Category != ClassificationResources.UnclassifiedCategory && item.Named.Category == option.Category
                && item.Named.Object?.Id == option.Object?.Id)
            .Select(item => ModNaming.Description(item.Entry.DisplayName)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (names, descriptions);
    }

    private static bool IsRenameTaken(string target, HashSet<string> names, HashSet<string> descriptions) =>
        names.Contains(ModNaming.BareName(target)) || descriptions.Contains(ModNaming.Description(target));

    internal string RestoreArchive(string archive, string staging, bool unwrapSingleDirectory, CancellationToken token)
    {
        using var prepared = PrepareImport(archive, directory: false, unwrapSingleDirectory, staging, token);
        token.ThrowIfCancellationRequested();
        return PublishImport(prepared, restoring: true).Name;
    }

    public PreparedImport PrepareImport(string path, CancellationToken token = default)
    {
        using var guard = LibraryWriteLock.Acquire(Root);
        Operations.EnsureClear(this);
        return PrepareImport(path, File.GetAttributes(path).HasFlag(FileAttributes.Directory), token: token);
    }

    public ModEntry CommitImport(PreparedImport prepared, CancellationToken token = default)
    {
        using var guard = LibraryWriteLock.Acquire(Root);
        Operations.EnsureClear(this);
        token.ThrowIfCancellationRequested();
        return PublishImport(prepared, restoring: false);
    }

    internal sealed class PreparedImport(
        ModWorkspace workspace, DirectoryInfo payload, DirectoryInfo staging, DateTime stagingCreated, bool cleanUp,
        string sourceName, string inputName, string description) : IDisposable, IAsyncDisposable
    {
        private readonly DateTime payloadCreated = payload.CreationTimeUtc;
        public ModWorkspace Workspace { get; } = workspace;
        public DirectoryInfo Payload { get; } = payload;
        public string SourceName { get; } = sourceName;
        public string InputName { get; } = inputName;
        public string Description { get; } = description;
        public string ProposedName => DisabledPrefix + "_" + Description;

        public bool VerifyPayload() =>
            IsOriginalImportDirectory(staging, stagingCreated) && IsOriginalImportDirectory(Payload, payloadCreated);

        public void Dispose()
        {
            if (cleanUp)
                RemoveImportStaging(staging, stagingCreated);
        }

        public ValueTask DisposeAsync() => new(Task.Run(Dispose));
    }

    private PreparedImport PrepareImport(string input, bool directory, bool unwrapSingleDirectory = true,
        string? recoveryStaging = null, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (!HasStandardRules())
            throw new InvalidOperationException(TextFor("TheCurrentLoadingRulesCannotKeepImportedFolders"));
        TryGetModsDirectory();

        var path = Path.TrimEndingDirectorySeparator(Path.GetFullPath(input));
        if (directory)
            ValidateImportFolder(path);

        // Use same-volume staging for the final directory move.
        var staging = Directory.CreateDirectory(recoveryStaging ?? Path.Combine(Root, ".gimi-import-" + Guid.NewGuid().ToString("N")));
        var stagingCreated = staging.CreationTimeUtc;
        try
        {
            var payload = Path.Combine(staging.FullName, "payload");
            if (directory)
                CopyImportFolder(new DirectoryInfo(path), payload, token);
            else
            {
                var source = Path.Combine(staging.FullName, "source" + Path.GetExtension(path));
                CopyImportFile(path, source, token);
                ArchiveImport.Extract(source, payload, token);
            }

            var staged = new DirectoryInfo(payload);
            if (!ContainsIni(staged, token))
                throw new IOException(directory ? TextFor("NoINIFilesWereFoundInTheFolder") : TextFor("NoINIFilesWereFoundInTheArchive"));

            var wrapper = !directory && unwrapSingleDirectory && staged.GetFileSystemInfos() is [DirectoryInfo folder] ? folder : null;
            var inputName = ModNaming.BareName(directory ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path));
            var sourceName = wrapper is null ? inputName : ModNaming.BareName(wrapper.Name);
            var description = ModNaming.LimitDescription(ModNaming.NormalizeDescription(sourceName), 255 - DisabledPrefix.Length - 1)
                .TrimEnd('_');
            if (description.Length == 0)
                description = ModNaming.RandomSuffix();

            return new(this, wrapper ?? staged, staging, stagingCreated, cleanUp: recoveryStaging is null, sourceName, inputName, description);
        }
        catch
        {
            if (recoveryStaging is null)
                RemoveImportStaging(staging, stagingCreated);
            throw;
        }
    }

    private ModEntry PublishImport(PreparedImport prepared, bool restoring)
    {
        var name = restoring ? prepared.InputName : "_" + prepared.Description;
        if (!IsToggleName(name))
            throw new IOException(TextFor("RenameTheArchiveToAValidModName"));
        if (!ReferenceEquals(prepared.Workspace, this) || !HasStandardRules())
            throw new InvalidOperationException(TextFor("TheLoadingRulesChangedDuringImport"));
        if (!prepared.VerifyPayload())
            throw new IOException(FormatText("CouldNotVerifyTheIdentityOfTheFolder", prepared.Payload.FullName));

        if (!TryGetModsDirectory())
            Directory.CreateDirectory(ModsPath);
        TryGetModsDirectory();

        var existing = new DirectoryInfo(ModsPath).EnumerateFileSystemInfos()
            .Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (restoring && (existing.Contains(name) || existing.Contains(DisabledPrefix + name)))
            throw new IOException(TextFor("RestoreDuplicateMod"));
        var unique = name;
        for (var index = 2; existing.Contains(unique) || existing.Contains(DisabledPrefix + unique); index++)
        {
            var suffix = $"_{index}";
            var shortened = ModNaming.NormalizeDescription(prepared.Description, ModNaming.MaxDescriptionLength - suffix.Length);
            unique = "_" + ModNaming.LimitDescription(shortened, 255 - DisabledPrefix.Length - 1 - suffix.Length).TrimEnd('_') + suffix;
        }

        var target = DisabledPrefix + unique;
        if (target.Length > 255)
            throw new IOException(TextFor("TheImportedModFolderNameIsTooLong"));
        var destination = Path.Combine(ModsPath, target);
        Directory.Move(prepared.Payload.FullName, destination);
        return new ModEntry(target, destination, Disabled: true, CanToggle: true, Directory.GetCreationTimeUtc(destination));
    }

    private static bool IsOriginalImportDirectory(DirectoryInfo directory, DateTime created)
    {
        directory.Refresh();
        return directory.Exists && !directory.Attributes.HasFlag(FileAttributes.ReparsePoint) && directory.CreationTimeUtc == created;
    }

    private static void RemoveImportStaging(DirectoryInfo staging, DateTime created)
    {
        try
        {
            if (IsOriginalImportDirectory(staging, created))
                staging.Delete(recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning(TextFor("CouldNotRemoveImportStagingFolder"), staging.FullName, error.Message);
        }
    }

    private void ValidateImportFolder(string path)
    {
        if (IsWithin(Root, path) || IsWithin(path, ModsPath))
            throw new IOException(TextFor("ChooseAModSourceOutsideTheWorkspaceOr"));

        for (var parent = new DirectoryInfo(path); parent is not null; parent = parent.Parent)
            if (parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(TextFor("TheImportFolderAndItsParentFoldersMust"));
    }

    private static bool IsWithin(string path, string parent)
    {
        var relative = Path.GetRelativePath(parent, path);
        return !Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal);
    }

    private static void CopyImportFolder(DirectoryInfo source, string destination, CancellationToken token)
    {
        var pending = new Stack<(DirectoryInfo Source, string Destination)>();
        pending.Push((source, destination));
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            if (File.GetAttributes(folder.Source.FullName).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(TextFor("TheImportFolderContainsLinks"));
            Directory.CreateDirectory(folder.Destination);
            foreach (var item in folder.Source.EnumerateFileSystemInfos())
            {
                if (File.GetAttributes(item.FullName).HasFlag(FileAttributes.ReparsePoint) || !IsSafeName(item.Name))
                    throw new IOException(FormatText("TheImportFolderContainsALinkOrAn", item.Name));
                var target = Path.Combine(folder.Destination, item.Name);
                if (item is DirectoryInfo child)
                    pending.Push((child, target));
                else
                    CopyImportFile(item.FullName, target, token);
            }
        }
    }

    private static void CopyImportFile(string source, string target, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using (var input = File.OpenRead(source))
        using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            input.CopyToAsync(output, token).GetAwaiter().GetResult();
        File.SetLastWriteTimeUtc(target, File.GetLastWriteTimeUtc(source));
    }

    public void ValidateArchiveDirectory(string directory)
    {
        var relative = Path.GetRelativePath(ModsPath, directory);
        if (!Path.IsPathRooted(relative) && relative != ".."
            && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new IOException(TextFor("TheArchiveLocationMustBeOutsideTheMods"));

        for (var parent = new DirectoryInfo(directory); parent is not null; parent = parent.Parent)
        {
            if (parent.Exists && parent.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(TextFor("TheArchiveLocationMustBeARegularFolder"));
        }
    }

    public void ValidateArchiveSource(ModEntry entry)
    {
        if (!entry.CanToggle || !HasStandardRules() || !TryGetModsDirectory())
            throw new InvalidOperationException(TextFor("TheCurrentFolderOrLoadingRulesDoNot"));

        var source = ValidateModDirectory(entry);
        if (!ContainsIni(source))
            throw new IOException(TextFor("NoModINIFilesWereFoundToRestore"));
    }

    public DirectoryInfo ValidateModDirectory(ModEntry entry)
    {
        if (File.GetAttributes(Root).HasFlag(FileAttributes.ReparsePoint)
            || !TryGetModsDirectory() || !IsSafeName(entry.Name))
            throw new IOException(TextFor("TheModFolderHasChangedRefreshAndTry"));

        var source = new DirectoryInfo(Path.Combine(ModsPath, entry.Name));
        if (!source.FullName.Equals(entry.FullPath, FileNameComparison) || !source.Exists
            || source.Attributes.HasFlag(FileAttributes.ReparsePoint)
            || source.CreationTimeUtc != entry.CreationTime)
            throw new IOException(TextFor("TheModFolderHasChangedRefreshAndTry"));
        return source;
    }

    public void Delete(ModEntry entry)
    {
        using var guard = LibraryWriteLock.Acquire(Root);
        Operations.EnsureClear(this);
        if (!entry.CanToggle || !HasStandardRules())
            throw new InvalidOperationException(TextFor("ThisModIsReadOnly"));
        var directory = ValidateModDirectory(entry);
        if (EnumerateModContents(directory, CancellationToken.None)
            .Any(item => item.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new IOException(TextFor("TheModContainsLinksResolveTheLinksBefore"));
        var retired = Path.Combine(Root, ".gimi-deleting-" + Guid.NewGuid().ToString("N"));
        Directory.Move(ValidateModDirectory(entry).FullName, retired);
        try { Directory.Delete(retired, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new IOException(FormatText("TheModWasRemovedFromTheWorkspaceRemaining", retired, error.Message), error);
        }
    }

    private static IEnumerable<FileSystemInfo> EnumerateModContents(DirectoryInfo root, CancellationToken token)
    {
        var pending = new Stack<DirectoryInfo>();
        pending.Push(root);
        while (pending.TryPop(out var folder))
        {
            token.ThrowIfCancellationRequested();
            foreach (var item in folder.EnumerateFileSystemInfos())
            {
                token.ThrowIfCancellationRequested();
                if (item is DirectoryInfo child && !item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    pending.Push(child);
                yield return item;
            }
        }
    }

    private static bool ContainsIni(DirectoryInfo directory, CancellationToken token = default)
    {
        var found = false;
        foreach (var child in EnumerateModContents(directory, token))
        {
            if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(TextFor("TheImportDirectoryContainsLinks"));
            found |= child is FileInfo && child.Extension.Equals(".ini", FileNameComparison)
                && !child.Name.Equals("desktop.ini", FileNameComparison);
        }
        return found;
    }

    private ModRename Move(string before, string after, DateTime creationTime)
    {
        if (!HasStandardRules() || !TryGetModsDirectory())
            throw new InvalidOperationException(TextFor("TheLoadingRulesOrModsFolderHaveChanged"));

        var source = new DirectoryInfo(Path.Combine(ModsPath, before));
        var attributes = File.GetAttributes(source.FullName);
        if (!attributes.HasFlag(FileAttributes.Directory)
            || attributes.HasFlag(FileAttributes.ReparsePoint)
            || source.CreationTimeUtc != creationTime)
            throw new InvalidOperationException(TextFor("TheSourceFolderChangedRefreshAndTryAgain"));

        var target = Path.Combine(ModsPath, after);
        if (new DirectoryInfo(ModsPath).EnumerateFileSystemInfos()
            .Any(item => item.Name.Equals(after, FileNameComparison)))
            throw new IOException(FormatText("TheDestinationNameIsAlreadyInUse", after));

        Directory.Move(source.FullName, target);
        return new ModRename(before, after, creationTime);
    }

    private bool TryGetModsDirectory()
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(ModsPath);
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }

        if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(TextFor("ModsMustBeARegularFolder"));

        return true;
    }

    private void ValidateRoot()
    {
        var attributes = File.GetAttributes(Root);
        if (!attributes.HasFlag(FileAttributes.Directory) || attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new IOException(TextFor("TheWorkspaceRootMustBeARegularFolder"));
    }

    private bool HasStandardRules()
    {
        ValidateRoot();
        var section = "";
        var recursive = new List<string>();
        var exclusions = new List<string>();
        foreach (var rawLine in File.ReadLines(ConfigPath))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                section = line[1..^1].Trim();
                continue;
            }

            var equals = line.IndexOf('=');
            if (equals < 0 || !section.Equals("Include", FileNameComparison))
                continue;

            var key = line[..equals].Trim();
            var value = line[(equals + 1)..].Trim();
            if (key.Equals("include_recursive", FileNameComparison))
                recursive.Add(value);
            if (key.Equals("exclude_recursive", FileNameComparison))
                exclusions.Add(value);
        }

        return recursive.Count == 1 && recursive[0].Equals("Mods", FileNameComparison)
            && exclusions.Contains("DISABLED*", StringComparer.OrdinalIgnoreCase)
            && exclusions.All(value => value.Equals("DISABLED*", FileNameComparison)
                || value.Equals("desktop.ini", FileNameComparison));
    }

    private static bool IsToggleName(string name) =>
        IsSafeName(name) && !name.StartsWith("disabled", FileNameComparison)
        && !name.Equals("desktop.ini", FileNameComparison);

    internal static bool IsSafeName(string name)
    {
        if (name.Length == 0 || name.EndsWith('.') || name.EndsWith(' ')
            || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return false;

        var stem = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        return stem is not ("CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$")
            && !(stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT"))
                && "0123456789¹²³".Contains(stem[3]));
    }
}
