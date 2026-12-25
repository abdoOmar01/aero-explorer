using System.IO;
using System.IO.Compression;
using System.Text;
using AeroExplorer.Services;

namespace AeroExplorer.Tests;

public class ZipTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public ZipTests() => FileOperationService.Silent = true;

    public void Dispose() => _temp.Dispose();

    private string At(params string[] parts) => Path.Combine([_temp.Path, .. parts]);

    private static Task<ZipResult> Extract(string zip, CancellationToken ct = default) => ZipService.ExtractAsync(zip, null, ct);

    private Task<ZipResult> Compress(params string[] paths) => ZipService.CompressAsync(paths, _temp.Path, null, default);

    private string MakeZip(string name, params (string Name, string Text)[] entries)
    {
        string path = At(name);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (entry, text) in entries)
        {
            using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
            writer.Write(text);
        }
        return path;
    }

    /// <summary>Nothing but these is in the folder, temporary files included.</summary>
    private void AssertOnly(params string[] names) =>
        Assert.Equal(names.Order(), Directory.GetFileSystemEntries(_temp.Path).Select(Path.GetFileName).Order());

    [Fact]
    public async Task RoundTrip()
    {
        string docs = _temp.Folder("docs");
        Directory.CreateDirectory(At("docs", "empty"));
        Directory.CreateDirectory(At("docs", "a", "b"));
        var big = new byte[3_000_000];
        new Random(1).NextBytes(big);
        File.WriteAllBytes(At("docs", "a", "b", "big.bin"), big);
        File.WriteAllText(At("docs", "ملف عربي – 日本.txt"), "hello");
        File.WriteAllText(At("docs", "nothing.txt"), "");
        var date = new DateTime(2020, 5, 4, 3, 2, 0);
        File.SetLastWriteTime(At("docs", "nothing.txt"), date);

        var reported = new List<double>();
        string zip = (await ZipService.CompressAsync([docs], _temp.Path, new Direct(reported.Add), default)).Path;
        Assert.Equal(At("docs.zip"), zip);
        Assert.False(FileSystemService.IsProtected(File.GetAttributes(zip)));
        Assert.All(reported, p => Assert.InRange(p, 0, 1));

        // The original is still there, so the copy gets another name.
        string copy = (await Extract(zip)).Path;
        Assert.Equal(At("docs (2)"), copy);
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(copy, "a", "b", "big.bin")));
        Assert.Equal("hello", File.ReadAllText(Path.Combine(copy, "ملف عربي – 日本.txt")));
        Assert.Equal(date, File.GetLastWriteTime(Path.Combine(copy, "nothing.txt")));
        Assert.True(Directory.Exists(Path.Combine(copy, "empty")));
        Assert.Equal(FileAttributes.Directory, File.GetAttributes(copy));
        AssertOnly("docs", "docs (2)", "docs.zip");
    }

    private sealed class Direct(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public async Task SeveralItems_AreNamedAfterTheFolder_AndExtractIntoOne()
    {
        string a = _temp.File("a.txt", "A"), b = _temp.File("b.txt", "B");
        string zip = (await Compress(a, b)).Path;
        Assert.Equal(Path.GetFileName(_temp.Path) + ".zip", Path.GetFileName(zip));
        string folder = (await Extract(zip)).Path;
        Assert.Equal("A", File.ReadAllText(Path.Combine(folder, "a.txt")));
        Assert.Equal("B", File.ReadAllText(Path.Combine(folder, "b.txt")));
        Assert.Equal(FileAttributes.Directory, File.GetAttributes(folder));
    }

    [Fact]
    public async Task NothingIsReplaced()
    {
        string file = _temp.File("a.txt", "mine");
        string zip = MakeZip("a.zip", ("a.txt", "theirs"));
        Assert.Equal(At("a (2).txt"), (await Extract(zip)).Path);
        Assert.Equal("mine", File.ReadAllText(file));
        Assert.Equal(At("a (2).zip"), (await Compress(file)).Path);
    }

    [Fact]
    public async Task NamesThatOnlyDifferInCase_AreBothKept()
    {
        string folder = (await Extract(MakeZip("z.zip", ("read.txt", "1"), ("READ.txt", "2")))).Path;
        Assert.Equal(["1", "2"], Directory.GetFiles(folder).Select(File.ReadAllText).Order());
    }

    [Theory]
    [InlineData("../evil.txt")]
    [InlineData("a/../../evil.txt")]
    [InlineData("a\\..\\..\\evil.txt")]
    [InlineData("a/.. /.. /evil.txt")]
    [InlineData("/evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("C:evil.txt")]
    public async Task EntriesPointingOutside_AreRefused(string name)
    {
        string zip = MakeZip("bad.zip", ("fine.txt", "x"), (name, "x"));
        var error = await Assert.ThrowsAsync<ZipException>(() => Extract(zip));
        Assert.Contains("outside", error.Message);
        AssertOnly("bad.zip");
    }

    [Theory]
    [InlineData("a/b.txt", "a\\b.txt")]
    [InlineData("./a.txt", "a.txt")]
    [InlineData("what?.txt", "what_.txt")]
    [InlineData("a/con.txt", "a\\_con.txt")]
    [InlineData("file.txt:stream", "file.txt_stream")]
    [InlineData("dots...", "dots")]
    public void NamesWindowsDoesNotAllow_AreChanged(string name, string expected) =>
        Assert.Equal(expected, ZipService.SafePath(name, "x.zip"));

    [Fact]
    public async Task DamagedFiles_AreRefusedAndLeaveNothing()
    {
        File.WriteAllText(At("text.zip"), "this isn't a ZIP");
        Assert.Contains("damaged", (await Assert.ThrowsAsync<ZipException>(() => Extract(At("text.zip")))).Message);
        File.Delete(At("text.zip"));

        // One changed byte in stored (not compressed) content: only the checksum gives it away.
        string zip = At("flipped.zip");
        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        using (var writer = new StreamWriter(archive.CreateEntry("a.txt", CompressionLevel.NoCompression).Open()))
            writer.Write("important text");
        var bytes = File.ReadAllBytes(zip);
        int at = Encoding.ASCII.GetString(bytes).IndexOf("important", StringComparison.Ordinal);
        bytes[at] ^= 1;
        File.WriteAllBytes(zip, bytes);
        Assert.Contains("damaged", (await Assert.ThrowsAsync<ZipException>(() => Extract(zip))).Message);

        bytes = bytes[..(bytes.Length / 2)];
        File.WriteAllBytes(zip, bytes);
        Assert.Contains("damaged", (await Assert.ThrowsAsync<ZipException>(() => Extract(zip))).Message);
        AssertOnly("flipped.zip");
    }

    [Fact]
    public async Task PasswordProtected_IsExplained()
    {
        string zip = MakeZip("secret.zip", ("a.txt", "x"));
        var bytes = File.ReadAllBytes(zip);
        // The "encrypted" flag, in the file's own header and in the list at the end.
        string text = Encoding.Latin1.GetString(bytes);
        bytes[text.IndexOf("PK\x3\x4", StringComparison.Ordinal) + 6] |= 1;
        bytes[text.IndexOf("PK\x1\x2", StringComparison.Ordinal) + 8] |= 1;
        File.WriteAllBytes(zip, bytes);
        Assert.Contains("password", (await Assert.ThrowsAsync<ZipException>(() => Extract(zip))).Message);
        AssertOnly("secret.zip");
    }

    [Fact]
    public async Task EmptyZip_IsExplained()
    {
        Assert.Contains("empty", (await Assert.ThrowsAsync<ZipException>(() => Extract(MakeZip("e.zip")))).Message);
        AssertOnly("e.zip");
    }

    [Fact]
    public async Task Cancelling_LeavesNothing()
    {
        string folder = _temp.Folder("data");
        var bytes = new byte[8_000_000];
        new Random(2).NextBytes(bytes);
        for (int i = 0; i < 4; i++) File.WriteAllBytes(Path.Combine(folder, i + ".bin"), bytes);

        using (var cts = new CancellationTokenSource())
        {
            var stop = new Direct(p => { if (p > 0.3) cts.Cancel(); });
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ZipService.CompressAsync([folder], _temp.Path, stop, cts.Token));
        }
        AssertOnly("data");
        // Other tests may be busy at the same time, but not for long.
        Assert.True(SpinWait.SpinUntil(() => !FileOperationService.IsBusy, 10_000));

        string zip = (await Compress(folder)).Path;
        using (var cts = new CancellationTokenSource())
        {
            // Cancelled at the first progress report: how far that is depends on the disk's speed.
            var stop = new Direct(_ => cts.Cancel());
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ZipService.ExtractAsync(zip, stop, cts.Token));
        }
        AssertOnly("data", "data.zip");
    }

    [Fact]
    public async Task UnreadableFile_IsNamedAndLeavesNothing()
    {
        string file = _temp.File("locked.txt");
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            Assert.Contains("locked.txt", (await Assert.ThrowsAsync<ZipException>(() => Compress(file))).Message);
        AssertOnly("locked.txt");
    }

    [Fact]
    public async Task InternetMark_IsCarriedOver()
    {
        string zip = MakeZip("web.zip", ("setup.exe", "x"), ("sub/other.exe", "y"));
        const string mark = "[ZoneTransfer]\r\nZoneId=3\r\n";
        File.WriteAllText(zip + ":Zone.Identifier", mark);
        string folder = (await Extract(zip)).Path;
        Assert.Equal(mark, File.ReadAllText(Path.Combine(folder, "setup.exe") + ":Zone.Identifier"));
        Assert.Equal(mark, File.ReadAllText(Path.Combine(folder, "sub", "other.exe") + ":Zone.Identifier"));

        string own = (await Extract(MakeZip("own.zip", ("a.txt", "x")))).Path;
        Assert.False(File.Exists(own + ":Zone.Identifier"));
    }

    [Fact]
    public async Task LinksToFolders_AreLeftOut()
    {
        string folder = _temp.Folder("loop");
        File.WriteAllText(Path.Combine(folder, "a.txt"), "x");
        // A junction back to its own parent, which would otherwise never end.
        using (var make = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",
                   $"/c mklink /J \"{Path.Combine(folder, "again")}\" \"{folder}\"") { CreateNoWindow = true, UseShellExecute = false })!)
            await make.WaitForExitAsync();
        try
        {
            Assert.NotNull(new DirectoryInfo(Path.Combine(folder, "again")).LinkTarget);
            var result = await Compress(folder);
            Assert.Equal(1, result.SkippedLinks);
            using var zip = ZipFile.OpenRead(result.Path);
            Assert.Equal(["loop/", "loop/a.txt"], zip.Entries.Select(e => e.FullName).Order());
        }
        finally
        {
            Directory.Delete(Path.Combine(folder, "again")); // the link only
        }
    }

    [Fact]
    public async Task UndoTakesBackBoth()
    {
        string file = _temp.File("a.txt");
        var undo = new UndoService();
        string zip = (await Compress(file)).Path;
        undo.Record(FileChangeKind.Compress, [new FileChange("", zip)]);
        string copy = (await Extract(zip)).Path;
        undo.Record(FileChangeKind.Extract, [new FileChange("", copy)]);
        Assert.Equal("Undo Extract", undo.Description);
        await undo.UndoAsync(IntPtr.Zero);
        AssertOnly("a.txt", "a.zip");
        await undo.UndoAsync(IntPtr.Zero);
        AssertOnly("a.txt");
    }
}
