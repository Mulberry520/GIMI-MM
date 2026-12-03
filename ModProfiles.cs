using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Security.Cryptography;
using System.Text;

namespace ModManager;

internal sealed record ModProfile(string Name, string[] EnabledMods);
internal sealed record ProfileChange(string Before, string After, DateTime? CreationTime = null, bool IsHidden = false);
internal sealed record ProfilePlan(ProfileChange[] Changes, OperationNotice[] Skipped, string[] Blockers)
{
    public IEnumerable<ProfileChange> VisibleChanges => Changes.Where(change => !change.IsHidden);
}
internal sealed record ProfileModInfo(string Name, string? Status = null)
{
    public ModLabel Label { get; } = ModNaming.ForDisplay(Name);

    public bool Matches(string query) => Name.Contains(query, StringComparison.OrdinalIgnoreCase) || Label.Matches(query);
}
internal sealed record ProfileEditorData(ModProfile? Profile, ModEntry[] Entries, ProfileModInfo[] Options,
    string[] PresetNames, (string Before, string After)[] Renamed, string? Warning, bool Pending,
    IReadOnlySet<string>? HiddenNames)
{
    public int VisibleRenameCount => Renamed.Count(change =>
        HiddenNames?.Contains(change.Before) != true && HiddenNames?.Contains(change.After) != true);
}
internal sealed record ProfileJournal(ProfileChange[]? Pending = null, ModRename? PendingRename = null,
    ArchiveRenamePlan? PendingArchiveRename = null)
{
    [JsonIgnore]
    public bool HasPending => Pending is not null || PendingRename is not null;
}

internal sealed class ModProfiles(ModWorkspace workspace)
{
    private static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    private string ProfileDirectory => Path.Combine(workspace.SettingsDirectory, "Profiles");
    private string JournalPath => Path.Combine(workspace.TempDirectory, "profile-journal.json");

    public ModProfile[] List()
    {
        using var guard = LockSettings();
        return ReadProfiles().Select(file => file.Profile).OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public ProfileJournal Journal() => Read<ProfileJournal>(JournalPath) ?? new();

    private sealed record LegacyMember(string Name, bool Disabled);
    private sealed record PresetFile(string Name, string[]? EnabledMods, LegacyMember[]? Members);
    private sealed record StoredPreset(string Path, ModProfile Profile, bool Legacy);

    private StoredPreset[] ReadProfiles()
    {
        Directory.CreateDirectory(ProfileDirectory);
        var profiles = Directory.EnumerateFiles(ProfileDirectory, "*.json").Select(path =>
        {
            var stored = Read<PresetFile>(path) ?? throw new IOException(FormatText("CouldNotReadThePresetFile", path));
            var enabled = stored.EnabledMods ?? stored.Members?.Where(member => !member.Disabled).Select(member => member.Name).ToArray();
            if (string.IsNullOrWhiteSpace(stored.Name) || enabled is null || enabled.Any(string.IsNullOrWhiteSpace))
                throw new IOException(TextFor("APresetIsMissingItsNameOrMember"));
            return new StoredPreset(path, new ModProfile(stored.Name, enabled), stored.EnabledMods is null);
        }).ToArray();
        if (profiles.GroupBy(file => file.Profile.Name, Names).Any(group => group.Count() > 1))
            throw new IOException(TextFor("ThePresetFolderContainsDuplicatePresetNamesResolve"));
        return profiles;
    }

    private string ProfileFile(string name)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(name.ToUpperInvariant())));
        var path = Path.Combine(ProfileDirectory, key + ".json");
        return File.Exists(path) ? Path.Combine(ProfileDirectory, $"{key}-{Guid.NewGuid():N}.json") : path;
    }

    public ProfileEditorData OpenEditor(string? name, ArchiveLibrary? archiveLibrary, bool hideSensitive = false)
    {
        using var guard = LockSettings();
        var hidden = SensitiveMods.LoadHidden(workspace, hideSensitive);
        var files = ReadProfiles();
        var existing = name is null ? null : files.FirstOrDefault(file => Names.Equals(file.Profile.Name, name));
        if (name is not null && existing is null)
            throw new IOException(FormatText("PresetNoLongerExists", name));

        var entries = workspace.Scan().Entries.ToArray();
        var archived = ReadArchives(archiveLibrary, out var warning);
        var installed = entries.ToLookup(entry => entry.DisplayName, Names);
        var options = installed.Select(group => new ProfileModInfo(group.Key,
                group.Count() > 1 ? TextFor("DuplicateFolders") : group.First().CanToggle ? null : TextFor("StatusReadOnly")))
            .Concat(archived.Where(id => !installed.Contains(id)).Select(id => new ProfileModInfo(id, TextFor("StatusArchived"))))
            .OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        var pending = Journal().HasPending;
        var renamed = new List<(string Before, string After)>();
        var current = existing?.Profile;
        var live = options.Select(item => item.Name).ToHashSet(Names);
        var hasMissing = current?.EnabledMods.Any(id => !live.Contains(id)) == true;
        if (current is not null && !pending && (existing!.Legacy || hasMissing))
        {
            try
            {
                var latestNames = new Dictionary<string, string>(Names);
                if (hasMissing)
                {
                    // Walk newest to oldest so a rename can reuse the already-resolved destination.
                    foreach (var (before, after) in new OperationHistory(workspace).Read(CancellationToken.None).ModRenames().Reverse())
                        latestNames[before] = latestNames.GetValueOrDefault(after, after);
                }
                var resolved = current.EnabledMods.Select(id =>
                {
                    if (live.Contains(id))
                        return id;

                    if (!latestNames.TryGetValue(id, out var latest) || Names.Equals(id, latest) || !live.Contains(latest))
                        return id;
                    renamed.Add((id, latest));
                    return latest;
                }).ToArray();
                if (renamed.Count > 0 || existing.Legacy)
                {
                    var updated = current with { EnabledMods = resolved.Distinct(Names).ToArray() };
                    Write(existing.Path, updated);
                    current = updated;
                }
            }
            catch (Exception error) when (IsOperationError(error))
            {
                warning = string.Join(" ", new[] { warning, FormatText("CouldNotUpdateRenamedReferencesFromHistory", error.Message) }.OfType<string>());
                renamed.Clear();
            }
        }
        return new(current, entries, options, files.Select(file => file.Profile.Name).ToArray(), renamed.ToArray(), warning, pending,
            hidden);
    }

    public ModProfile SaveEdited(string name, ModProfile? original, string[] enabled, bool asCopy,
        bool hideSensitive = false)
    {
        name = name.Trim();
        if (name.Length is 0 or > 80)
            throw new InvalidOperationException(TextFor("EnterAPresetNameBetweenAndCharacters"));
        using var guard = LockSettings();
        EnsureNoPending();
        var hidden = SensitiveMods.LoadHidden(workspace, hideSensitive);
        var chosen = enabled.Where(name => hidden?.Contains(name) != true).ToHashSet(Names);
        if (EnabledConflicts(chosen).FirstOrDefault() is { } conflict)
            throw new InvalidOperationException(conflict);

        var files = ReadProfiles();
        var existing = FindOriginal(files, original);
        var target = files.FirstOrDefault(file => Names.Equals(file.Profile.Name, name));
        if (target is not null && (asCopy || target.Path != existing))
            throw new InvalidOperationException(TextFor("ThisPresetNameIsAlreadyInUseChoose"));

        var preserved = original?.EnabledMods.Where(id => hidden?.Contains(id) == true).ToArray() ?? [];
        if (preserved.Length > 0 && EnabledConflicts(chosen.Concat(preserved)).Any())
            throw new InvalidOperationException(TextFor("SensitivePresetConflict"));
        var profile = new ModProfile(name, chosen.Concat(preserved).Order(Names).ToArray());
        Write(asCopy ? ProfileFile(name) : existing ?? ProfileFile(name), profile);
        return profile;
    }

    public void Delete(ModProfile original)
    {
        using var guard = LockSettings();
        EnsureNoPending();
        File.Delete(FindOriginal(ReadProfiles(), original)!);
    }

    private static string? FindOriginal(StoredPreset[] files, ModProfile? original)
    {
        if (original is null)
            return null;
        var matching = files.FirstOrDefault(file => Names.Equals(file.Profile.Name, original.Name));
        if (matching is null || !matching.Profile.EnabledMods.SequenceEqual(original.EnabledMods))
            throw new IOException(TextFor("ThePresetChangedWhileYouWereEditingIt"));
        return matching.Path;
    }

    internal static IEnumerable<string> EnabledConflicts(IEnumerable<string> names) =>
        names.Distinct(Names).Select(name => (Name: name, Object: ModNaming.Classify(name).Object))
            .Where(item => item.Object is not null).GroupBy(item => item.Object!.Id)
            .Where(group => group.Count() > 1)
            .Select(group => FormatText("OnlyOneModCanBeEnabledFor", group.First().Object!.Label, string.Join(TextFor("ListSeparator"), group.Select(item => ModNaming.ForDisplay(item.Name).FullName))));

    public ProfilePlan Plan(ModProfile profile, ArchiveLibrary? archiveLibrary = null, bool hideSensitive = false)
    {
        var installed = workspace.Scan().Entries;
        var hidden = SensitiveMods.LoadHidden(workspace, hideSensitive);
        var entries = installed.Where(entry => hidden?.Contains(entry.DisplayName) != true).ToArray();
        var matches = entries.ToLookup(entry => entry.DisplayName, Names);
        var archived = ReadArchives(archiveLibrary, out var archiveWarning);
        var changes = new List<ProfileChange>();
        var skipped = new List<OperationNotice>();
        var blockers = new List<string>();
        var desiredByObject = new Dictionary<string, List<string>>();
        var desiredEntries = new HashSet<string>(Names);
        foreach (var members in profile.EnabledMods.GroupBy(id => id, Names))
        {
            if (hidden?.Contains(members.Key) == true)
                continue;
            if (members.Count() != 1)
            {
                blockers.Add(FormatText("ThePresetContainsDuplicateNames", members.Key));
                continue;
            }
            var id = members.Key;
            var matching = matches[id].ToArray();
            if (matching is not [var entry])
            {
                skipped.Add(new(id, matching.Length == 0
                    ? archived.Contains(id) ? TextFor("StatusArchived") : archiveWarning is null ? TextFor("WorkspaceModMissing") : TextFor("WorkspaceModMissingCouldNotReadTheArchive")
                    : TextFor("MultipleFoldersHaveTheSameName")));
                continue;
            }
            desiredEntries.Add(entry.Name);
            if (ModNaming.Classify(entry.DisplayName).Object is { } item)
            {
                if (!desiredByObject.TryGetValue(item.Id, out var desired))
                    desiredByObject.Add(item.Id, desired = []);
                desired.Add(entry.Name);
            }
            if (entry.Disabled)
                AddChange(entry, changes, blockers);
        }
        // An intentionally empty preset clears enabled mods. An unavailable preset should never clear them.
        if (profile.EnabledMods.Length > 0 && desiredEntries.Count == 0)
            return Order(changes, skipped, blockers);

        var enabling = changes.Select(change => change.Before).ToHashSet(Names);
        foreach (var entry in installed.Where(entry => !entry.Disabled && !desiredEntries.Contains(entry.Name)))
        {
            var isHidden = hidden?.Contains(entry.DisplayName) == true;
            if (!isHidden || (ModNaming.Classify(entry.DisplayName).Object is { } item
                && desiredByObject.TryGetValue(item.Id, out var desired) && desired is [var target]
                && enabling.Contains(target)))
                AddChange(entry, changes, blockers, isHidden);
        }
        blockers.AddRange(Conflicts(entries, changes, desiredByObject.Keys.ToHashSet()));
        return Order(changes, skipped, blockers);
    }

    private HashSet<string> ReadArchives(ArchiveLibrary? library, out string? warning)
    {
        warning = null;
        if (library is not null)
        {
            try
            {
                workspace.ValidateArchiveDirectory(library.DirectoryPath);
                return library.Scan().Select(item => item.DisplayName).ToHashSet(Names);
            }
            catch (Exception error) when (IsOperationError(error))
            {
                warning = FormatText("CouldNotReadTheArchive", error.Message);
            }
        }
        return new(Names);
    }

    public ProfilePlan PlanToggle(IReadOnlyList<ModEntry> selected, bool hideSensitive = false)
    {
        var installed = workspace.Scan().Entries;
        var hidden = SensitiveMods.LoadHidden(workspace, hideSensitive);
        var index = Index(installed);
        var requested = selected.Where(item => hidden?.Contains(item.DisplayName) != true)
            .Select(item => index.TryGetValue(item.Name, out var current) && current == item
            ? current : throw new IOException(FormatText("TheModFolderOrStateHasChanged", item.DisplayName))).ToArray();
        var duplicateGroups = requested.Where(entry => entry.Disabled)
            .Select(entry => ModNaming.Classify(entry.DisplayName).Object)
            .OfType<CatalogObject>().GroupBy(item => item.Id).Where(group => group.Count() > 1)
            .ToDictionary(group => group.Key, group => group.First().Label);
        var changes = new List<ProfileChange>();
        var blockers = new List<string>();
        var skipped = new List<OperationNotice>();
        foreach (var entry in requested)
        {
            if (entry.Disabled && ModNaming.Classify(entry.DisplayName).Object is { } target)
            {
                if (duplicateGroups.ContainsKey(target.Id))
                {
                    skipped.Add(new(entry.DisplayName, TextFor("MultipleModsForTheSameObjectWereSelected")));
                    continue;
                }

                foreach (var active in installed.Where(item => !item.Disabled
                             && ModNaming.Classify(item.DisplayName).Object?.Id == target.Id))
                    AddChange(active, changes, blockers, hidden?.Contains(active.DisplayName) == true);
            }
            AddChange(entry, changes, blockers);
        }
        return Order(changes, skipped, blockers);
    }

    public void Apply(ModProfile profile, ProfilePlan preview, ArchiveLibrary? archiveLibrary = null, bool hideSensitive = false) =>
        ApplyPlan(() =>
        {
            FindOriginal(ReadProfiles(), profile);
            return Plan(profile, archiveLibrary, hideSensitive);
        }, preview, archiveLibrary?.DirectoryPath);

    public void Toggle(IReadOnlyList<ModEntry> selected, ProfilePlan preview, bool hideSensitive = false) =>
        ApplyPlan(() => PlanToggle(selected, hideSensitive), preview);

    private void ApplyPlan(Func<ProfilePlan> makePlan, ProfilePlan preview, string? archivePath = null)
    {
        using var libraryGuard = LibraryWriteLock.Acquire(workspace.Root, archivePath);
        workspace.Operations.EnsureClear(workspace, archivePath);
        using var guard = LockSettings();
        EnsureNoPending();
        var current = makePlan();
        if (current.Blockers.Length != 0 || !current.Changes.SequenceEqual(preview.Changes)
            || !current.Skipped.SequenceEqual(preview.Skipped))
            throw new IOException(TextFor("TheWorkspaceChangedAfterThePreviewPreviewThe"));
        if (current.Changes.Length > 0)
            Execute(current.Changes);
    }

    public ModRename Rename(ModEntry entry, ModCategoryOption option, string description, ArchiveRenameRequest? archive = null)
    {
        var archivePath = archive?.Library.DirectoryPath;
        using var libraryGuard = LibraryWriteLock.Acquire(workspace.Root, archivePath);
        workspace.Operations.EnsureClear(workspace, archivePath);
        using var guard = LockSettings();
        EnsureNoPending();
        _ = ReadProfiles();
        var rename = workspace.PlanInfoRename(entry, option, description);
        if (rename.After == rename.Before)
            return rename;
        _ = new ModFavorites(workspace).Load();
        _ = new SensitiveMods(workspace).Load();
        var archivePlan = archive?.Library.PlanRename(workspace, rename, archive.Packages);
        Write(JournalPath, new ProfileJournal(PendingRename: rename, PendingArchiveRename: archivePlan));
        try
        {
            if (archivePlan is not null)
                ArchiveLibrary.RenamePackages(workspace, archivePlan, complete: true);
            workspace.RenameForInfo(entry, option, rename);
        }
        catch (Exception error) when (IsOperationError(error))
        {
            try
            {
                if (workspace.Scan().Entries.Any(item => Names.Equals(item.Name, rename.Before) && item.CreationTime == rename.CreationTime))
                {
                    if (archivePlan is not null)
                        ArchiveLibrary.RenamePackages(workspace, archivePlan, complete: false);
                    File.Delete(JournalPath);
                }
            }
            catch (Exception recoveryError) when (IsOperationError(recoveryError))
            {
                throw new IOException(FormatText("RenameFailedTheRenameStillNeedsRecovery", error.Message, recoveryError.Message), recoveryError);
            }
            throw;
        }
        UpdateProfileReferences(rename, archivePlan is not null);
        File.Delete(JournalPath);
        return rename;
    }

    private void UpdateProfileReferences(ModRename rename, bool renamedArchive)
    {
        var oldName = ModNaming.BareName(rename.Before);
        var newName = ModNaming.BareName(rename.After);
        new SensitiveMods(workspace).Rename(oldName, newName, keepOriginal: !renamedArchive);
        foreach (var file in ReadProfiles())
        {
            if (!file.Profile.EnabledMods.Contains(oldName, Names))
                continue;
            var members = file.Profile.EnabledMods.Select(id => Names.Equals(id, oldName) ? newName : id);
            Write(file.Path, file.Profile with { EnabledMods = members.Distinct(Names).ToArray() });
        }
        new ModFavorites(workspace).Rename(oldName, newName);
    }

    public void Recover()
    {
        var archivePath = Journal().PendingArchiveRename?.RecoveryDirectory(workspace);
        using var libraryGuard = LibraryWriteLock.Acquire(workspace.Root, archivePath);
        workspace.Operations.EnsureClear(workspace, archivePath);
        using var guard = LockSettings();
        var journal = Journal();
        if (!Names.Equals(journal.PendingArchiveRename?.RecoveryDirectory(workspace), archivePath))
            throw new IOException(TextFor("TheRecoveryRecordHasChangedTryRecoveryAgain"));
        if (journal.Pending is { } changes)
            Rollback(changes);
        if (journal.PendingRename is { } rename)
        {
            var entries = Index(workspace.Scan().Entries);
            if (entries.TryGetValue(rename.After, out var renamed) && renamed.CreationTime == rename.CreationTime
                && !entries.ContainsKey(rename.Before))
            {
                if (journal.PendingArchiveRename is { } archive)
                    ArchiveLibrary.RenamePackages(workspace, archive, complete: true);
                UpdateProfileReferences(rename, journal.PendingArchiveRename is not null);
            }
            else if (!entries.TryGetValue(rename.Before, out var initial) || initial.CreationTime != rename.CreationTime)
                throw new IOException(TextFor("CouldNotVerifyTheInterruptedRenameCheckThe"));
            else if (journal.PendingArchiveRename is { } archive)
                ArchiveLibrary.RenamePackages(workspace, archive, complete: false);
        }
        File.Delete(JournalPath);
    }

    private void Execute(ProfileChange[] changes)
    {
        var attempted = new List<ProfileChange>();
        try
        {
            foreach (var change in changes)
            {
                var entries = workspace.Scan().Entries;
                var entry = RequireEntry(Index(entries), change);
                if (!ModNaming.IsDisabled(change.After) && ModNaming.Classify(entry.DisplayName).Object is { } target
                    && entries.Any(other => !other.Disabled && ModNaming.Classify(other.DisplayName).Object?.Id == target.Id))
                    throw new IOException(FormatText("AlreadyHasAnEnabledModRefreshAndTry", target.Label));

                Write(JournalPath, new ProfileJournal([.. attempted, change]));
                attempted.Add(change);
                workspace.Toggle(entry);
            }
            File.Delete(JournalPath);
        }
        catch (Exception error) when (IsOperationError(error))
        {
            try
            {
                if (attempted.Count > 0)
                    Rollback(attempted.ToArray());
                File.Delete(JournalPath);
            }
            catch (Exception recoveryError) when (IsOperationError(recoveryError))
            {
                throw new IOException(FormatText("CouldNotSwitchModsSomeChangesStillNeed", error.Message, recoveryError.Message), recoveryError);
            }
            throw new IOException(FormatText("CouldNotSwitchModsThePreviousStateWas", error.Message), error);
        }
    }

    private void Rollback(ProfileChange[] changes)
    {
        var entries = Index(workspace.Scan().Entries);
        var failures = new List<string>();
        foreach (var change in changes.Reverse())
        {
            try
            {
                if (entries.TryGetValue(change.Before, out var original))
                {
                    if (change.CreationTime is { } creation && original.CreationTime != creation)
                        throw new IOException(TextFor("TheOriginalFolderWasReplacedByAnotherFolder"));
                    if (entries.ContainsKey(change.After))
                        throw new IOException(TextFor("BothTheEnabledAndDisabledFoldersExistResolve"));
                    continue;
                }
                workspace.Toggle(RequireEntry(entries, new(change.After, change.Before, change.CreationTime)));
            }
            catch (Exception error) when (IsOperationError(error))
            {
                failures.Add(FormatText("LabelAndValue", change.Before, error.Message));
            }
        }
        if (failures.Count > 0)
            throw new IOException(string.Join("\n", failures));
    }

    private static IEnumerable<string> Conflicts(IReadOnlyList<ModEntry> entries, IReadOnlyList<ProfileChange> changes,
        HashSet<string> groups)
    {
        var targets = changes.ToDictionary(change => change.Before, change => change.After, Names);
        foreach (var group in entries.Where(entry => !ModNaming.IsDisabled(targets.GetValueOrDefault(entry.Name, entry.Name)))
                     .Select(entry => (Entry: entry, Object: ModNaming.Classify(entry.DisplayName).Object))
                     .Where(item => item.Object is not null)
                     .GroupBy(item => item.Object!.Id))
        {
            var affected = groups.Contains(group.Key) || group.Any(item => targets.ContainsKey(item.Entry.Name));
            if (affected && group.Count() > 1)
                yield return FormatText("OnlyOneModCanBeEnabledFor", group.First().Object!.Label, string.Join(TextFor("ListSeparator"), group.Select(item => item.Entry.DisplayName)));
        }
    }

    private static ProfilePlan Order(List<ProfileChange> changes, List<OperationNotice> skipped, List<string> blockers) =>
        new(changes.OrderByDescending(change => ModNaming.IsDisabled(change.After)).ToArray(), skipped.ToArray(), blockers.ToArray());

    private static Dictionary<string, ModEntry> Index(IEnumerable<ModEntry> entries) =>
        entries.ToDictionary(entry => entry.Name, Names);

    private void EnsureNoPending()
    {
        if (Journal().HasPending)
            throw new InvalidOperationException(TextFor("RecoverTheLastInterruptedSwitchFirst"));
    }

    private static void AddChange(ModEntry entry, List<ProfileChange> changes, List<string> blockers, bool isHidden = false)
    {
        var target = ExpectedTarget(entry);
        if (!entry.CanToggle)
            blockers.Add(isHidden ? TextFor("CouldNotCompleteModSwitch") :
                FormatText("TheCurrentRulesDoNotSupportSwitching", entry.DisplayName));
        else if (TargetExists(entry, target))
            blockers.Add(isHidden ? TextFor("CouldNotCompleteModSwitch") :
                FormatText("TheDestinationFolderIsOccupied", entry.DisplayName, target));
        else
            changes.Add(new(entry.Name, target, entry.CreationTime, isHidden));
    }

    private static ModEntry RequireEntry(Dictionary<string, ModEntry> entries, ProfileChange change)
    {
        if (!entries.TryGetValue(change.Before, out var entry) || !entry.CanToggle
            || !Names.Equals(ExpectedTarget(entry), change.After)
            || (change.CreationTime is { } creation && entry.CreationTime != creation))
            throw new IOException(FormatText("TheModFolderOrStateHasChanged", change.Before));
        return entry;
    }

    private static string ExpectedTarget(ModEntry entry) =>
        entry.Disabled ? entry.DisplayName : ModWorkspace.DisabledPrefix + entry.Name;

    private static bool TargetExists(ModEntry entry, string name)
    {
        var target = Path.Combine(Path.GetDirectoryName(entry.FullPath)!, name);
        try { _ = File.GetAttributes(target); return true; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    private FileStream LockSettings()
    {
        Directory.CreateDirectory(workspace.TempDirectory);
        return new FileStream(Path.Combine(workspace.TempDirectory, "profile.lock"), FileMode.OpenOrCreate, FileAccess.Write, FileShare.None);
    }

    private static T? Read<T>(string path) =>
        File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : default;

    private void Write<T>(string path, T value)
    {
        var temporary = UserDataPaths.TemporaryFile(workspace.TempDirectory);
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    private static bool IsOperationError(Exception error) =>
        error is IOException or UnauthorizedAccessException or InvalidOperationException;
}
