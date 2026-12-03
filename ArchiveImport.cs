using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace ModManager;

internal static class ArchiveImport
{
    private const int MaxEntries = 50_000;
    private const long MaxBytes = 16L * 1024 * 1024 * 1024;

    public static bool ContainsMergedIni(string archive, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (ReadFormat(archive) == ".zip")
        {
            using var zip = ZipFile.OpenRead(archive);
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.Name.Equals("merged.ini", StringComparison.OrdinalIgnoreCase)
                    && (entry.ExternalAttributes & 0x410) == 0 && ((uint)entry.ExternalAttributes >> 28) is 0 or 8)
                    return true;
            }
            return false;
        }

        using var reader = ListWith7Zip(archive, Path.GetDirectoryName(archive)!, token);
        var matching = false;
        var directory = false;
        var regular = true;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (line.StartsWith("Path = ", StringComparison.Ordinal))
            {
                if (matching && !directory && regular)
                    return true;
                matching = Path.GetFileName(line[7..].Replace('/', '\\')).Equals("merged.ini", StringComparison.OrdinalIgnoreCase);
                directory = false;
                regular = true;
            }
            else if (line.StartsWith("Folder = +", StringComparison.Ordinal)
                || line.StartsWith("Attributes = D", StringComparison.OrdinalIgnoreCase))
                directory = true;
            else if (HasValue(line, "Symbolic Link = ") || HasValue(line, "Hard Link = "))
                regular = false;
        }
        return matching && !directory && regular;
    }

    public static void Extract(string archive, string destination, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destination);
        switch (ReadFormat(archive))
        {
            case ".zip":
                using (var zip = ZipFile.OpenRead(archive))
                {
                    ValidateEntries(zip.Entries.Select(entry =>
                    {
                        var unixType = (uint)entry.ExternalAttributes >> 28;
                        if (unixType is not (0 or 4 or 8) || (entry.ExternalAttributes & 0x400) != 0)
                            throw new IOException(TextFor("TheArchiveContainsLinksOrSpecialFiles"));
                        return (entry.FullName, entry.Length);
                    }), token);
                    if (!token.CanBeCanceled)
                        zip.ExtractToDirectory(destination);
                    else
                        ExtractZip(zip, destination, token);
                }
                break;
            case ".7z":
            case ".rar":
                ExtractWith7Zip(archive, destination, token);
                break;
        }
    }

    private static void ExtractZip(ZipArchive zip, string destination, CancellationToken token)
    {
        foreach (var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();
            // ValidateEntries has checked every segment and rejected links before extraction.
            var name = entry.FullName.Replace('/', Path.DirectorySeparatorChar);
            var target = Path.Combine(destination, name);
            if (Path.EndsInDirectorySeparator(name))
            {
                Directory.CreateDirectory(target);
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            using (var input = entry.Open())
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyToAsync(output, token).GetAwaiter().GetResult();
            File.SetLastWriteTimeUtc(target, entry.LastWriteTime.UtcDateTime);
        }
    }

    internal static void CreateZip(DirectoryInfo source, string archive, CancellationToken token)
    {
        using var zip = ZipFile.Open(archive, ZipArchiveMode.Create);
        var pending = new Stack<DirectoryInfo>();
        pending.Push(source);
        while (pending.TryPop(out var directory))
        {
            token.ThrowIfCancellationRequested();
            var children = directory.GetFileSystemInfos();
            if (children.Length == 0 && directory != source)
                zip.CreateEntry(Path.GetRelativePath(source.FullName, directory.FullName).Replace('\\', '/') + "/");
            foreach (var child in children)
            {
                token.ThrowIfCancellationRequested();
                if (child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    throw new IOException(FormatText("CannotArchiveAModThatContainsLinks", child.FullName));
                if (child is DirectoryInfo folder)
                {
                    pending.Push(folder);
                    continue;
                }
                var entry = zip.CreateEntry(Path.GetRelativePath(source.FullName, child.FullName).Replace('\\', '/'), CompressionLevel.Optimal);
                var modified = child.LastWriteTime;
                if (modified.Year is >= 1980 and <= 2107)
                    entry.LastWriteTime = modified;
                entry.ExternalAttributes = (int)child.Attributes;
                using var input = File.OpenRead(child.FullName);
                using var output = entry.Open();
                input.CopyToAsync(output, token).GetAwaiter().GetResult();
            }
        }
    }

    internal static void CreateSevenZip(DirectoryInfo source, string archive, CancellationToken token = default)
    {
        // Include one wrapper so restoring preserves the Mod's internal folder layout.
        Run7Zip(source.Parent!.FullName, token, "a", "-t7z", "-sae", "-spd", "-sccUTF-8",
            "--", archive, @".\" + source.Name);
    }

    private static string ReadFormat(string archive)
    {
        using var stream = File.OpenRead(archive);
        Span<byte> header = stackalloc byte[8];
        var signature = header[..stream.ReadAtLeast(header, header.Length, false)];
        if (signature.StartsWith(new byte[] { 0x50, 0x4B, 0x03, 0x04 })
            || signature.StartsWith(new byte[] { 0x50, 0x4B, 0x05, 0x06 }))
            return ".zip";
        if (signature.StartsWith(new byte[] { 0x37, 0x7A, 0xBC, 0xAF, 0x27, 0x1C }))
            return ".7z";
        if (signature.StartsWith(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x00 })
            || signature.StartsWith(new byte[] { 0x52, 0x61, 0x72, 0x21, 0x1A, 0x07, 0x01, 0x00 }))
            return ".rar";
        throw new IOException(TextFor("TheFileIsNotARecognizedZIPZ"));
    }

    private static void ExtractWith7Zip(string archive, string destination, CancellationToken token)
    {
        using var reader = ListWith7Zip(archive, destination, token);
        var entries = new List<(string, long)>();
        string? path = null;
        while (reader.ReadLine() is { } line)
        {
            token.ThrowIfCancellationRequested();
            if (line.StartsWith("Path = ", StringComparison.Ordinal))
                path = line[7..];
            else if (line.StartsWith("Size = ", StringComparison.Ordinal))
            {
                if (path is null || !long.TryParse(line.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                    throw new IOException(TextFor("CouldNotReadTheZEntrySize"));
                entries.Add((path, size));
                path = null;
            }
            else if (HasValue(line, "Symbolic Link = ")
                || HasValue(line, "Hard Link = ")
                || HasValue(line, "Copy Link = ")
                || line.StartsWith("Alternate Stream = +", StringComparison.Ordinal)
                || line.StartsWith("Encrypted = +", StringComparison.Ordinal)
                || (line.StartsWith("Attributes = ", StringComparison.Ordinal)
                    && line[13..].Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Any(value => value.StartsWith('l') || value.StartsWith('p') || value.Contains('L'))))
                throw new IOException(TextFor("TheArchiveContainsLinksSpecialFilesOrEncrypted"));
        }

        if (path is not null)
            throw new IOException(TextFor("TheZEntryListIsIncomplete"));
        ValidateEntries(entries, token);
        Run7Zip(destination, token, "x", "-y", "-sccUTF-8", "-o" + destination, "--", archive);
    }

    private static StringReader ListWith7Zip(string archive, string workingDirectory, CancellationToken token)
    {
        var reader = new StringReader(Run7Zip(workingDirectory, token, "l", "-slt", "-sccUTF-8", "--", archive));
        while (reader.ReadLine() is { } line)
            if (line == "----------")
                return reader;
        reader.Dispose();
        throw new IOException(TextFor("CouldNotReadTheZipEntries"));
    }

    private static bool HasValue(string line, string prefix) =>
        line.StartsWith(prefix, StringComparison.Ordinal) && line[prefix.Length..].Trim().Length > 0;

    private static void ValidateEntries(IEnumerable<(string Path, long Size)> entries, CancellationToken token)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long total = 0;
        foreach (var (path, size) in entries)
        {
            token.ThrowIfCancellationRequested();
            var name = path.Replace('/', '\\').TrimEnd('\\');
            if (name.Split('\\').Any(part => !ModWorkspace.IsSafeName(part)) || !names.Add(name))
                throw new IOException(TextFor("TheArchiveContainsUnsafeOrDuplicatePaths"));
            if (size < 0 || size > MaxBytes - total || names.Count > MaxEntries)
                throw new IOException(TextFor("TheArchiveExceedsTheExtractionLimit"));
            total += size;
        }

        if (names.Count == 0)
            throw new IOException(TextFor("TheArchiveIsEmpty"));
    }

    private static string Run7Zip(string workingDirectory, CancellationToken token, params string[] arguments)
    {
        token.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo
        {
            WorkingDirectory = workingDirectory,
            CreateNoWindow = true,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            start.ArgumentList.Add(argument);

        using (var process = Start7Zip(start))
        {
            process.StandardInput.Close();
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromMinutes(5));
            try { process.WaitForExitAsync(deadline.Token).GetAwaiter().GetResult(); }
            catch (OperationCanceledException)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                process.WaitForExit();
                token.ThrowIfCancellationRequested();
                throw new IOException(TextFor("TheZipOperationTimedOut"));
            }

            if (process.ExitCode != 0)
            {
                var detail = stderr.GetAwaiter().GetResult().Trim();
                throw new IOException(FormatText("SevenZipFailed", process.ExitCode, detail));
            }
            return stdout.GetAwaiter().GetResult();
        }
    }

    private static Process Start7Zip(ProcessStartInfo start)
    {
        var bundledDirectory = Path.Combine(AppContext.BaseDirectory, "tools", "7zip");
        var bundled = Path.Combine(bundledDirectory, "7z.exe");
        var installed = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "7-Zip", "7z.exe");
        var candidates = new[]
        {
            File.Exists(bundled) && File.Exists(Path.Combine(bundledDirectory, "7z.dll")) ? bundled : null,
            File.Exists(installed) ? installed : null,
            "7z.exe"
        };

        System.ComponentModel.Win32Exception? lastError = null;
        foreach (var executable in candidates.OfType<string>())
        {
            start.FileName = executable;
            try
            {
                if (Process.Start(start) is { } process)
                    return process;
            }
            catch (System.ComponentModel.Win32Exception error) { lastError = error; }
        }

        throw new IOException(TextFor("SevenZipUnavailable"), lastError);
    }
}
