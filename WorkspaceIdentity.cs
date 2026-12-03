using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace ModManager;

internal static class WorkspaceIdentity
{
    private const string MarkerName = ".GIMIMM";
    private const string Version = "GIMIMM1:";
    private const int HashLength = 64;
    private static readonly int RecordLength = Version.Length + HashLength + 1 + HashLength;

    public static bool IsValidHash(string? value) =>
        value is { Length: HashLength } && value.All(char.IsAsciiHexDigitUpper);

    public static (string Id, bool Replaced) Open(string root)
    {
        if (Read(root) is { } existing)
            return (existing, false);

        using var guard = LibraryWriteLock.Acquire(root);
        if (Read(root, out var hasMarker) is { } current)
            return (current, false);

        var id = Convert.ToHexString(SHA256.HashData(RandomNumberGenerator.GetBytes(32)));
        var record = Version + id;
        var temporary = Path.Combine(root, ".gimimm-" + Guid.NewGuid().ToString("N") + ".tmp");
        try
        {
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(Encoding.ASCII.GetBytes(record + ":" + Checksum(record) + "\n"));
                output.Flush(flushToDisk: true);
            }
            File.Move(temporary, Path.Combine(root, MarkerName), overwrite: true);
        }
        finally { File.Delete(temporary); }
        return (id, hasMarker);
    }

    public static string? Read(string root) => Read(root, out _);

    private static string? Read(string root, out bool hasMarker)
    {
        var path = Path.Combine(root, MarkerName);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        {
            hasMarker = false;
            return null;
        }

        if ((attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException(TextFor("WorkspaceIdentityMustBeARegularFile"));

        hasMarker = true;
        using var input = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        var length = input.Length;
        if (length < RecordLength || length > RecordLength + 2)
            return null;

        Span<byte> bytes = stackalloc byte[(int)length];
        input.ReadExactly(bytes);
        var text = Encoding.ASCII.GetString(bytes);
        if (text.EndsWith("\n", StringComparison.Ordinal))
            text = text.EndsWith("\r\n", StringComparison.Ordinal) ? text[..^2] : text[..^1];
        if (text.Length != RecordLength || !text.StartsWith(Version, StringComparison.Ordinal)
            || text[Version.Length + HashLength] != ':')
            return null;

        var id = text.Substring(Version.Length, HashLength);
        var checksum = text[^HashLength..];
        return IsValidHash(id) && checksum == Checksum(text[..(Version.Length + HashLength)]) ? id : null;
    }

    private static string Checksum(string record) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(record)));
}
