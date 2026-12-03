using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ModManager;

internal enum HistoryAction
{
    Import, Archive, Restore, Enable, Disable, DeleteMod, DeleteArchive, EditInfo, Favorite, Unfavorite,
    ApplyProfile, SaveProfile, Recover, AddPreview, DeletePreview, ChangeArchiveLocation, DeleteProfile,
    MarkSensitive, UnmarkSensitive, ExternalRename
}

internal enum HistoryResult { Success, Failed, Skipped }

internal sealed record OperationNotice(string Name, string Reason)
{
    public override string ToString() => FormatText("LabelAndValue", Name, Reason);
}

internal sealed record HistoryItem(HistoryAction Action, HistoryResult Result, string Name, string? Note = null,
    string? Before = null, string? After = null, string? Path = null, bool? ReplacedArchive = null)
{
    public static HistoryItem[] Skipped(HistoryAction action, IEnumerable<OperationNotice> notices) =>
        notices.Select(notice => new HistoryItem(action, HistoryResult.Skipped, notice.Name, notice.Reason)).ToArray();
}

internal sealed record HistoryTask(Guid Id, DateTimeOffset Time, HistoryAction Action, HistoryItem[] Items, string? Context,
    Guid? RecoveryTransferId = null, string? RecoveryFailureKey = null);
internal sealed record HistorySnapshot(HistoryTask[] Tasks, int UnreadableLines)
{
    public IEnumerable<(string Before, string After)> ModRenames() => Tasks.Reverse().SelectMany(task => task.Items)
        .Where(item => item.Result == HistoryResult.Success
            && item.Action is HistoryAction.EditInfo or HistoryAction.Import or HistoryAction.ExternalRename
            && item.Before is not null && item.After is not null)
        .Select(item => (ModNaming.BareName(item.Before!), ModNaming.BareName(item.After!)));

    public HistorySnapshot HideSensitive(IReadOnlySet<string> hidden)
    {
        var links = ModRenames().SelectMany(rename => new[]
        {
            (Name: rename.Before, Alias: rename.After), (Name: rename.After, Alias: rename.Before)
        }).ToLookup(link => link.Name, link => link.Alias, StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(hidden, StringComparer.OrdinalIgnoreCase);
        var pending = new Queue<string>(hidden);
        while (pending.TryDequeue(out var name))
            foreach (var alias in links[name])
                if (names.Add(alias))
                    pending.Enqueue(alias);

        bool MentionsSensitive(string? text) => text is not null
            && names.Any(name => text.Contains(name, StringComparison.OrdinalIgnoreCase));
        return this with
        {
            Tasks = Tasks.Where(task => task.Action is not (HistoryAction.MarkSensitive or HistoryAction.UnmarkSensitive)
                && !MentionsSensitive(task.Context) && !task.Items.Any(item => MentionsSensitive(item.Name)
                    || MentionsSensitive(item.Before) || MentionsSensitive(item.After) || MentionsSensitive(item.Path)
                    || MentionsSensitive(item.Note))).ToArray()
        };
    }
}

internal sealed class OperationHistory(string settingsDirectory)
{
    private readonly string path = Path.Combine(settingsDirectory, "operation-history.jsonl");

    public OperationHistory(ModWorkspace workspace) : this(workspace.SettingsDirectory) { }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    public void Append(HistoryTask task)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = OpenWriter();
        WriteTask(stream, task);
    }

    public void AppendRecoveryFailure(Guid transferId, string name, string archivePath, string failureKey, string reason)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = OpenWriter();
        using var reader = new StreamReader(stream, Encoding.UTF8, leaveOpen: true);
        var key = transferId.ToString("D");
        while (reader.ReadLine() is { } line)
        {
            if (!line.Contains(key, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var existing = JsonSerializer.Deserialize<HistoryTask>(line, JsonOptions);
                if (existing?.RecoveryTransferId == transferId && existing.RecoveryFailureKey == failureKey)
                    return;
            }
            catch (JsonException) { }
        }
        WriteTask(stream, new HistoryTask(Guid.NewGuid(), DateTimeOffset.Now, HistoryAction.Recover,
            [new(HistoryAction.Recover, HistoryResult.Failed, name, reason, Path: archivePath)], Context: null, transferId, failureKey));
    }

    private static void WriteTask(FileStream stream, HistoryTask task)
    {
        var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(task, JsonOptions) + "\n");
        // A previous process may have stopped in the middle of a line. Keep later records readable.
        if (stream.Length > 0)
        {
            stream.Seek(-1, SeekOrigin.End);
            if (stream.ReadByte() != '\n')
                stream.WriteByte((byte)'\n');
        }
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    private FileStream OpenWriter()
    {
        for (var attempt = 0; ; attempt++)
        {
            try { return File.Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException error) when (attempt < 5 && (error.HResult & 0xFFFF) is 32 or 33)
            {
                Thread.Sleep(40);
            }
        }
    }

    public HistorySnapshot Read(CancellationToken cancellationToken)
    {
        try
        {
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var tasks = new List<HistoryTask>();
            var unreadable = 0;
            while (reader.ReadLine() is { } line)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                try
                {
                    var task = JsonSerializer.Deserialize<HistoryTask>(line, JsonOptions);
                    if (task is not null && task.Id != Guid.Empty && task.Time != default && task.Items is { Length: > 0 }
                        && task.Items.All(item => item is not null && !string.IsNullOrWhiteSpace(item.Name)))
                        tasks.Add(task);
                    else
                        unreadable++;
                }
                catch (JsonException) { unreadable++; }
            }
            return new(tasks.OrderByDescending(task => task.Time).ToArray(), unreadable);
        }
        catch (FileNotFoundException) { return new([], 0); }
        catch (DirectoryNotFoundException) { return new([], 0); }
    }
}
