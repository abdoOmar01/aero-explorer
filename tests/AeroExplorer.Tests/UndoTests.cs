using System.IO;
using AeroExplorer.Services;

namespace AeroExplorer.Tests;

/// <summary>Runs real shell operations on real (temporary) files, and takes them back.</summary>
public class UndoTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly UndoService _undo = new();

    public UndoTests() => FileOperationService.Silent = true;

    public void Dispose() => _temp.Dispose();

    private Task<(IReadOnlyList<string> Folders, IReadOnlyList<string> Restored, int Missing)> Undo() => _undo.UndoAsync(IntPtr.Zero);

    [Fact]
    public async Task Rename()
    {
        string file = _temp.File("old.txt", "hello");
        var result = await FileOperationService.RenameAsync(IntPtr.Zero, file, "new.txt");
        string renamed = Path.Combine(_temp.Path, "new.txt");
        Assert.Equal([new FileChange(file, renamed)], result.Changes);

        _undo.Record(FileChangeKind.Rename, result.Changes);
        Assert.Equal("Undo Rename", _undo.Description);
        await Undo();
        Assert.True(File.Exists(file));
        Assert.False(File.Exists(renamed));
        Assert.False(_undo.CanUndo);
    }

    [Fact]
    public async Task Move_FilesAndFolders()
    {
        string file = _temp.File("a.txt"), folder = _temp.Folder("sub"), target = _temp.Folder("target");
        File.WriteAllText(Path.Combine(folder, "inner.txt"), "x");
        var result = await FileOperationService.MoveAsync(IntPtr.Zero, [file, folder], target);
        Assert.True(result.Completed);
        Assert.Equal(2, result.Changes.Count);
        Assert.True(File.Exists(Path.Combine(target, "sub", "inner.txt")));

        _undo.Record(FileChangeKind.Move, result.Changes);
        await Undo();
        Assert.True(File.Exists(file));
        Assert.True(File.Exists(Path.Combine(folder, "inner.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(target));
    }

    [Fact]
    public async Task Copy_IntoTheSameFolder_RemovesOnlyTheCopy()
    {
        string file = _temp.File("a.txt", "original");
        var result = await FileOperationService.CopyAsync(IntPtr.Zero, [file], _temp.Path, renameOnCollision: true);
        string copy = Assert.Single(result.Changes).After;
        Assert.NotEqual(file, copy);
        Assert.True(File.Exists(copy));

        _undo.Record(FileChangeKind.Copy, result.Changes);
        await Undo();
        Assert.False(File.Exists(copy));
        Assert.Equal("original", File.ReadAllText(file));
    }

    [Fact]
    public async Task Copy_OfAFolder_IsOneChange()
    {
        string folder = _temp.Folder("sub"), target = _temp.Folder("target");
        for (int i = 0; i < 5; i++) File.WriteAllText(Path.Combine(folder, i + ".txt"), "x");
        var result = await FileOperationService.CopyAsync(IntPtr.Zero, [folder], target, renameOnCollision: false);
        Assert.Equal([new FileChange(folder, Path.Combine(target, "sub"))], result.Changes);
        _undo.Record(FileChangeKind.Copy, result.Changes);
        await Undo();
        Assert.Empty(Directory.GetFileSystemEntries(target));
        Assert.Equal(5, Directory.GetFiles(folder).Length);
    }

    [Fact]
    public async Task Delete_ComesBackFromTheRecycleBin()
    {
        string file = _temp.File("precious.txt", "keep me"), folder = _temp.Folder("sub");
        File.WriteAllText(Path.Combine(folder, "inner.txt"), "me too");
        var result = await FileOperationService.DeleteAsync(IntPtr.Zero, [file, folder], toRecycleBin: true);
        Assert.False(File.Exists(file) || Directory.Exists(folder));
        Assert.Equal(2, result.Changes.Count);
        Assert.All(result.Changes, c => Assert.Contains("$Recycle.Bin", c.After, StringComparison.OrdinalIgnoreCase));

        _undo.Record(FileChangeKind.Delete, result.Changes);
        var undone = await Undo();
        Assert.Equal(0, undone.Missing);
        Assert.Equal("keep me", File.ReadAllText(file));
        Assert.Equal("me too", File.ReadAllText(Path.Combine(folder, "inner.txt")));
        foreach (var change in result.Changes) // nothing left behind in the Recycle Bin
        {
            string record = Path.Combine(Path.GetDirectoryName(change.After)!, "$I" + Path.GetFileName(change.After)[2..]);
            Assert.False(File.Exists(change.After) || Directory.Exists(change.After) || File.Exists(record));
        }
    }

    [Fact]
    public async Task ReplacedFiles_AreNotOfferedForUndo()
    {
        string file = _temp.File("a.txt", "new"), target = _temp.Folder("target");
        File.WriteAllText(Path.Combine(target, "a.txt"), "old");
        var result = await FileOperationService.CopyAsync(IntPtr.Zero, [file], target, renameOnCollision: false);
        Assert.Empty(result.Changes);
        Assert.Equal(1, result.Lasting);
        Assert.Equal("new", File.ReadAllText(Path.Combine(target, "a.txt")));
    }

    [Fact]
    public async Task PermanentDelete_IsNotOfferedForUndo()
    {
        string file = _temp.File("a.txt");
        var result = await FileOperationService.DeleteAsync(IntPtr.Zero, [file], toRecycleBin: false);
        Assert.False(File.Exists(file));
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task ItemsThatAreGone_AreSkippedAndCounted()
    {
        string a = _temp.File("a.txt"), b = _temp.File("b.txt"), target = _temp.Folder("target");
        var result = await FileOperationService.MoveAsync(IntPtr.Zero, [a, b], target);
        _undo.Record(FileChangeKind.Move, result.Changes);
        File.Delete(Path.Combine(target, "a.txt"));
        var undone = await Undo();
        Assert.Equal(1, undone.Missing);
        Assert.True(File.Exists(b));
        Assert.False(File.Exists(a));
    }

    [Fact]
    public async Task NewestComesBackFirst()
    {
        string file = _temp.File("1.txt");
        _undo.Record(FileChangeKind.Rename, (await FileOperationService.RenameAsync(IntPtr.Zero, file, "2.txt")).Changes);
        _undo.Record(FileChangeKind.Rename, (await FileOperationService.RenameAsync(IntPtr.Zero, Path.Combine(_temp.Path, "2.txt"), "3.txt")).Changes);
        await Undo();
        Assert.True(File.Exists(Path.Combine(_temp.Path, "2.txt")));
        await Undo();
        Assert.True(File.Exists(file));
    }
}
