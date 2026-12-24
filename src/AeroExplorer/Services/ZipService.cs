using System.IO;
using System.IO.Compression;

namespace AeroExplorer.Services;

/// <summary>Why a ZIP couldn't be made or extracted, worded for the user.</summary>
public sealed class ZipException(string message) : Exception(message);

/// <param name="Path">The ZIP that was made, or the file or folder that was extracted.</param>
/// <param name="SkippedLinks">Links to other folders that were left out.</param>
public sealed record ZipResult(string Path, int SkippedLinks = 0);

/// <summary>
/// Makes and extracts ZIP files. Work happens under a temporary, hidden name next to the result and
/// is renamed at the end, so cancelling or failing never leaves half a file, and nothing that
/// already exists is ever replaced.
/// </summary>
public static class ZipService
{
    private const string TempPrefix = "~AeroExplorer-";

    // Neither shown by "Hidden items" while the work goes on.
    private const FileAttributes TempAttributes = FileAttributes.Hidden | FileAttributes.System;

    // ---- Compress ----------------------------------------------------------------------------

    /// <param name="folder">Where the ZIP goes. Paths inside it are relative to this folder.</param>
    public static Task<ZipResult> CompressAsync(IReadOnlyList<string> sources, string folder, IProgress<double>? progress, CancellationToken ct) =>
        RunAsync(() => Compress(sources, folder, progress, ct));

    private static ZipResult Compress(IReadOnlyList<string> sources, string folder, IProgress<double>? progress, CancellationToken ct)
    {
        int skipped = 0;
        var found = new List<FileSystemInfo>();
        foreach (var source in sources)
        {
            ct.ThrowIfCancellationRequested();
            Collect(Directory.Exists(source) ? new DirectoryInfo(source) : new FileInfo(source));
        }
        if (found.Count == 0) throw new ZipException("There's nothing to compress: the selection only has links to other folders.");

        long total = found.OfType<FileInfo>().Sum(f => f.Length);
        var meter = new Meter(total, progress);
        string temp = Path.Combine(folder, TempPrefix + Path.GetRandomFileName() + ".tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                File.SetAttributes(temp, TempAttributes);
                using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
                foreach (var item in found)
                {
                    ct.ThrowIfCancellationRequested();
                    string name = EntryName(folder, item.FullName);
                    if (item is DirectoryInfo)
                        zip.CreateEntry(name + "/").LastWriteTime = ZipTime(item.LastWriteTime);
                    else
                        AddFile(zip, name, item, meter, ct);
                }
            }
            File.SetAttributes(temp, FileAttributes.Normal);
            string baseName = sources.Count > 1 ? NameOf(folder)
                : Directory.Exists(sources[0]) ? Path.GetFileName(sources[0]) : Path.GetFileNameWithoutExtension(sources[0]);
            return new ZipResult(MoveToFreeName(temp, folder, baseName, ".zip"), skipped);
        }
        catch
        {
            Discard(temp);
            throw;
        }

        void Collect(FileSystemInfo item)
        {
            if (item is not DirectoryInfo dir)
            {
                found.Add(item);
                return;
            }
            // Links can lead back to a folder they're in, without end. (Cloud folders aren't links.)
            if (dir.LinkTarget != null)
            {
                skipped++;
                return;
            }
            FileSystemInfo[] children;
            try
            {
                children = dir.GetFileSystemInfos();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new ZipException($"Couldn't read the folder '{dir.Name}': {ex.Message}");
            }
            found.Add(dir); // so empty folders and their dates are kept too
            foreach (var child in children)
            {
                ct.ThrowIfCancellationRequested();
                Collect(child);
            }
        }
    }

    private static void AddFile(ZipArchive zip, string name, FileSystemInfo file, Meter meter, CancellationToken ct)
    {
        FileStream input;
        try
        {
            input = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ZipException($"Couldn't read '{file.Name}': {ex.Message}");
        }
        using (input)
        {
            var entry = zip.CreateEntry(name);
            entry.LastWriteTime = ZipTime(file.LastWriteTime);
            using var output = entry.Open();
            var buffer = new byte[128 * 1024];
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                int read;
                try
                {
                    read = input.Read(buffer);
                }
                catch (IOException ex) // locked in part by another program, or a bad disk
                {
                    throw new ZipException($"Couldn't read '{file.Name}': {ex.Message}");
                }
                if (read == 0) break;
                output.Write(buffer, 0, read);
                meter.Add(read);
            }
        }
    }

    private static string EntryName(string folder, string path)
    {
        string relative = Path.GetRelativePath(folder, path);
        if (relative.StartsWith("..") || Path.IsPathRooted(relative)) relative = Path.GetFileName(path);
        return relative.Replace('\\', '/');
    }

    /// <summary>ZIP files can only hold dates from 1980 to 2107.</summary>
    private static DateTimeOffset ZipTime(DateTime time) =>
        time.Year is < 1980 or > 2107 ? new DateTime(1980, 1, 1) : time;

    private static string NameOf(string folder) =>
        Path.GetFileName(Path.TrimEndingDirectorySeparator(folder)) is { Length: > 0 } name ? name : "Archive"; // a whole drive

    // ---- Extract -----------------------------------------------------------------------------

    /// <summary>
    /// Extracts next to the ZIP. A single file or folder inside comes out as it is; anything more
    /// goes into a new folder named after the ZIP.
    /// </summary>
    public static Task<ZipResult> ExtractAsync(string zipPath, IProgress<double>? progress, CancellationToken ct) =>
        RunAsync(() => Extract(zipPath, progress, ct));

    private static ZipResult Extract(string zipPath, IProgress<double>? progress, CancellationToken ct)
    {
        string zipName = Path.GetFileName(zipPath), folder = Path.GetDirectoryName(zipPath)!;
        string temp = Path.Combine(folder, TempPrefix + Path.GetRandomFileName());
        try
        {
            using (var stream = new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var zip = new ZipArchive(stream, ZipArchiveMode.Read))
            {
                if (zip.Entries.Count == 0) throw new ZipException($"'{zipName}' is empty.");
                if (zip.Entries.Any(e => e.IsEncrypted))
                    throw new ZipException($"'{zipName}' is protected with a password. Open it with another program to extract it.");

                long total = 0;
                foreach (var entry in zip.Entries) total = checked(total + entry.Length);
                if (FreeSpace(folder) is { } free && total > free)
                    throw new ZipException($"There isn't enough space to extract '{zipName}': it needs {Formatting.HumanSize(total)}, and {Formatting.HumanSize(free)} is free.");

                // Checked before anything is written.
                var targets = zip.Entries.Select(e => (Entry: e, Path: SafePath(e.FullName, zipName))).ToList();

                byte[]? mark = ReadInternetMark(zipPath);
                Directory.CreateDirectory(temp);
                File.SetAttributes(temp, FileAttributes.Directory | TempAttributes);
                var meter = new Meter(total, progress);
                foreach (var (entry, relative) in targets)
                {
                    ct.ThrowIfCancellationRequested();
                    if (relative.Length == 0) continue;
                    string path = Path.Combine(temp, relative);
                    if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                    {
                        Directory.CreateDirectory(path);
                        continue;
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    if (File.Exists(path) || Directory.Exists(path)) // the same name twice, or only differing in case
                        path = NewFileTemplate.FreePath(Path.GetDirectoryName(path)!, Path.GetFileNameWithoutExtension(path), Path.GetExtension(path));
                    ExtractFile(entry, path, zipName, mark, meter, ct);
                }
            }

            var top = Directory.GetFileSystemEntries(temp);
            if (top.Length == 0) throw new ZipException($"'{zipName}' is empty.");
            string result;
            if (top.Length == 1)
            {
                bool isFolder = Directory.Exists(top[0]);
                result = MoveToFreeName(top[0], folder,
                    isFolder ? Path.GetFileName(top[0]) : Path.GetFileNameWithoutExtension(top[0]), isFolder ? "" : Path.GetExtension(top[0]));
                Discard(temp);
            }
            else
            {
                File.SetAttributes(temp, FileAttributes.Directory);
                result = MoveToFreeName(temp, folder, Path.GetFileNameWithoutExtension(zipPath), "");
            }
            return new ZipResult(result);
        }
        catch (Exception ex)
        {
            Discard(temp);
            // Damaged data shows up in several ways, depending on where in the file it is.
            if (ex is InvalidDataException or OverflowException or EndOfStreamException or ArgumentException)
                throw new ZipException($"'{zipName}' is damaged or isn't a ZIP file this app can read.");
            throw;
        }
    }

    private static void ExtractFile(ZipArchiveEntry entry, string path, string zipName, byte[]? mark, Meter meter, CancellationToken ct)
    {
        using (var input = entry.Open())
        using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            var buffer = new byte[128 * 1024];
            uint crc = 0;
            long written = 0;
            int read;
            while ((read = input.Read(buffer)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                written += read;
                // More than it said it holds: made to fill up the disk.
                if (written > entry.Length) throw new InvalidDataException();
                crc = Crc32(crc, buffer.AsSpan(0, read));
                output.Write(buffer, 0, read);
                meter.Add(read);
            }
            if (written != entry.Length || crc != entry.Crc32)
                throw new ZipException($"'{zipName}' is damaged: '{entry.Name}' couldn't be read correctly. Nothing was extracted.");
        }
        try
        {
            if (mark != null) File.WriteAllBytes(path + ":Zone.Identifier", mark);
            File.SetLastWriteTime(path, entry.LastWriteTime.LocalDateTime);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // Not every drive keeps these (a USB stick has no place for the mark).
        }
    }

    /// <summary>
    /// The path an entry gets below the target folder, with characters Windows doesn't allow
    /// replaced. Refuses names that would lead out of that folder.
    /// </summary>
    internal static string SafePath(string entryName, string zipName)
    {
        string name = entryName.Replace('\\', '/');
        if (name.StartsWith('/') || (name.Length > 1 && name[1] == ':')) throw Unsafe();
        var parts = new List<string>();
        foreach (var part in name.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            // Windows ignores dots and spaces at the end, so ".. " is ".." too.
            string clean = part.TrimEnd('.', ' ');
            if (clean.Length == 0)
            {
                if (part.Trim() == ".") continue;
                throw Unsafe();
            }
            clean = string.Concat(clean.Select(c => Array.IndexOf(InvalidChars, c) >= 0 ? '_' : c));
            string stem = clean.Split('.')[0].TrimEnd();
            if (ReservedNames.Contains(stem)) clean = "_" + clean;
            parts.Add(clean);
        }
        return string.Join('\\', parts);

        ZipException Unsafe() => new($"'{zipName}' has a file that would end up outside the folder ('{entryName}'). It may not be safe, so nothing was extracted.");
    }

    private static readonly char[] InvalidChars = Path.GetInvalidFileNameChars();

    // Names of devices, which Windows doesn't allow for files.
    private static readonly HashSet<string> ReservedNames = new(
        new[] { "CON", "PRN", "AUX", "NUL" }.Concat(Enumerable.Range(0, 10).SelectMany(n => new[] { "COM" + n, "LPT" + n })),
        StringComparer.OrdinalIgnoreCase);

    /// <summary>Windows' note that a file came from the internet, which its warnings are based on.</summary>
    private static byte[]? ReadInternetMark(string path)
    {
        try
        {
            using var stream = new FileStream(path + ":Zone.Identifier", FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var mark = new byte[Math.Min(stream.Length, 64 * 1024)];
            stream.ReadExactly(mark);
            return mark;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null; // made on this PC
        }
    }

    private static long? FreeSpace(string folder)
    {
        try
        {
            return new DriveInfo(folder).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null; // a network folder: running out shows up while writing
        }
    }

    // ---- Shared ------------------------------------------------------------------------------

    private static async Task<ZipResult> RunAsync(Func<ZipResult> work)
    {
        using var busy = FileOperationService.BeginWork(); // the window waits for this before closing
        return await Task.Run(work).ConfigureAwait(false);
    }

    /// <summary>Moves a finished item to its name, or "name (2)" and so on if that's taken.</summary>
    private static string MoveToFreeName(string temp, string folder, string name, string extension)
    {
        bool isFolder = Directory.Exists(temp);
        for (int attempt = 0; ; attempt++)
        {
            string path = NewFileTemplate.FreePath(folder, name, extension);
            try
            {
                if (isFolder) Directory.Move(temp, path);
                else File.Move(temp, path, overwrite: false);
                return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10)
            {
                // Someone took the name just now, or a virus scanner is still looking at the files.
                Thread.Sleep(100);
            }
        }
    }

    private static void Discard(string temp)
    {
        try
        {
            if (Directory.Exists(temp)) Directory.Delete(temp, recursive: true);
            else File.Delete(temp);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorLog.Write(ex);
        }
    }

    private sealed class Meter(long total, IProgress<double>? progress)
    {
        private long _done;
        private long _reportedAt;

        public void Add(int bytes)
        {
            _done += bytes;
            if (progress == null || Environment.TickCount64 - _reportedAt < 50) return;
            _reportedAt = Environment.TickCount64;
            progress.Report(total > 0 ? Math.Min(1, (double)_done / total) : 1);
        }
    }

    private static readonly uint[] CrcTable = Enumerable.Range(0, 256).Select(n =>
    {
        uint c = (uint)n;
        for (int k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    /// <summary>The checksum ZIP files carry. .NET doesn't compare it while reading.</summary>
    private static uint Crc32(uint crc, ReadOnlySpan<byte> data)
    {
        crc = ~crc;
        foreach (byte b in data) crc = CrcTable[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}
