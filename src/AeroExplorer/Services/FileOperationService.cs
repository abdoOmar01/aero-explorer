using System.IO;
using System.Runtime.InteropServices;
using AeroExplorer.Interop;

namespace AeroExplorer.Services;

/// <summary>
/// Copy, move, delete and rename through the shell's IFileOperation, so users get the native
/// progress window, conflict dialogs, Recycle Bin and Explorer's undo history.
/// </summary>
public static class FileOperationService
{
    private static readonly Guid FileOperationClsid = new("3ad05575-8857-4850-9277-11b85bdb8e09");

    private const uint FOF_SILENT = 0x0004;
    private const uint FOF_NOERRORUI = 0x0400;
    private const uint FOF_NOCONFIRMATION = 0x0010;
    private const uint FOF_RENAMEONCOLLISION = 0x0008;
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOCONFIRMMKDIR = 0x0200;
    private const uint FOF_WANTNUKEWARNING = 0x4000;
    private const uint FOFX_SHOWELEVATIONPROMPT = 0x00040000;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;
    private const uint FOFX_ADDUNDORECORD = 0x20000000;

    private const uint CopyMoveFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_ADDUNDORECORD | FOFX_SHOWELEVATIONPROMPT;

    private static int _running;

    /// <summary>True while a copy, move, delete, rename or ZIP job is still going on.</summary>
    public static bool IsBusy => Volatile.Read(ref _running) > 0;

    /// <summary>Counts as a running operation until disposed, for work done without the shell.</summary>
    public static IDisposable BeginWork()
    {
        Interlocked.Increment(ref _running);
        return new Work();
    }

    private static void EndWork()
    {
        if (Interlocked.Decrement(ref _running) == 0) BecameIdle?.Invoke();
    }

    private sealed class Work : IDisposable
    {
        private int _ended;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _ended, 1) == 0) EndWork();
        }
    }

    /// <summary>Raised (on a background thread) when the last running operation ends.</summary>
    public static event Action? BecameIdle;

    /// <summary>Never shows a window. For tests, where nobody is there to answer.</summary>
    internal static bool Silent { get; set; }

    public static Task<FileOperationResult> CopyAsync(IntPtr owner, IReadOnlyList<string> sources, string destinationFolder, bool renameOnCollision) =>
        RunAsync(owner, CopyMoveFlags | (renameOnCollision ? FOF_RENAMEONCOLLISION : 0), sources, op =>
        {
            var destination = CreateItem(destinationFolder);
            foreach (var source in sources) op.CopyItem(CreateItem(source), destination, null, IntPtr.Zero);
        });

    public static Task<FileOperationResult> MoveAsync(IntPtr owner, IReadOnlyList<string> sources, string destinationFolder) =>
        RunAsync(owner, CopyMoveFlags, sources, op =>
        {
            var destination = CreateItem(destinationFolder);
            foreach (var source in sources) op.MoveItem(CreateItem(source), destination, null, IntPtr.Zero);
        });

    public static Task<FileOperationResult> DeleteAsync(IntPtr owner, IReadOnlyList<string> paths, bool toRecycleBin)
    {
        uint flags = FOF_WANTNUKEWARNING | FOFX_SHOWELEVATIONPROMPT;
        if (toRecycleBin) flags |= FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD;
        return RunAsync(owner, flags, paths, op =>
        {
            foreach (var path in paths) op.DeleteItem(CreateItem(path), IntPtr.Zero);
        });
    }

    public static Task<FileOperationResult> RenameAsync(IntPtr owner, string path, string newName) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD | FOFX_SHOWELEVATIONPROMPT, [path],
            op => op.RenameItem(CreateItem(path), newName, IntPtr.Zero));

    /// <summary>Undoes a rename, move or delete: every item goes back to its old folder and name.</summary>
    public static Task<FileOperationResult> PutBackAsync(IntPtr owner, IReadOnlyList<FileChange> changes) =>
        RunAsync(owner, FOF_NOCONFIRMMKDIR | FOFX_SHOWELEVATIONPROMPT, [], op =>
        {
            var folders = new Dictionary<string, IShellItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var change in changes)
            {
                string folder = Path.GetDirectoryName(change.Before)!;
                if (string.Equals(folder, Path.GetDirectoryName(change.After), StringComparison.OrdinalIgnoreCase))
                {
                    op.RenameItem(CreateItem(change.After), Path.GetFileName(change.Before), IntPtr.Zero);
                    continue;
                }
                if (!folders.TryGetValue(folder, out var destination))
                {
                    Directory.CreateDirectory(folder); // it may have been deleted since
                    destination = folders[folder] = CreateItem(folder);
                }
                op.MoveItem(CreateItem(change.After), destination, Path.GetFileName(change.Before), IntPtr.Zero);
            }
        });

    /// <summary>
    /// Undoes a copy: the copies go to the Recycle Bin without asking. Windows still asks if they
    /// can't be recycled and would be gone for good.
    /// </summary>
    public static Task<FileOperationResult> RecycleForUndoAsync(IntPtr owner, IReadOnlyList<string> paths) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_WANTNUKEWARNING | FOFX_RECYCLEONDELETE | FOFX_SHOWELEVATIONPROMPT, [], op =>
        {
            foreach (var path in paths) op.DeleteItem(CreateItem(path), IntPtr.Zero);
        });

    private static IShellItem CreateItem(string path)
    {
        NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID, out object item);
        return (IShellItem)item;
    }

    /// <summary>
    /// Runs on its own STA thread: PerformOperations blocks until the copy finishes,
    /// and the app must stay responsive meanwhile. The result also says what was done before a cancel.
    /// </summary>
    private static Task<FileOperationResult> RunAsync(IntPtr owner, uint flags, IReadOnlyList<string> sources, Action<IFileOperation> queue)
    {
        var tcs = new TaskCompletionSource<FileOperationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        BeginWork();
        var thread = new Thread(() =>
        {
            IFileOperation? op = null;
            var recorder = new Recorder(sources);
            try
            {
                var type = Type.GetTypeFromCLSID(FileOperationClsid, throwOnError: true)!;
                op = (IFileOperation)Activator.CreateInstance(type)!;
                op.SetOperationFlags(Silent ? flags | FOF_SILENT | FOF_NOERRORUI | FOF_NOCONFIRMATION : flags);
                op.Advise(recorder);
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                queue(op);
                op.PerformOperations();
                tcs.SetResult(recorder.Result(!op.GetAnyOperationsAborted()));
            }
            catch (COMException ex) when (IsCancellation(ex.HResult))
            {
                tcs.SetResult(recorder.Result(completed: false));
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
            finally
            {
                if (op != null) Marshal.ReleaseComObject(op);
                EndWork();
            }
        })
        {
            IsBackground = true,
            Name = "FileOperation",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return tcs.Task;
    }

    private static bool IsCancellation(int hr) =>
        hr == unchecked((int)0x800704C7) || // ERROR_CANCELLED
        hr == unchecked((int)0x80270000);   // COPYENGINE_E_USER_CANCELLED

    /// <summary>
    /// Notes where each item really ended up. The shell reports files inside copied folders too;
    /// only the items the operation was asked to handle are kept.
    /// </summary>
    private sealed class Recorder(IReadOnlyList<string> sources) : IFileOperationProgressSink
    {
        private readonly HashSet<string> _sources = new(sources, StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _occupied = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<FileChange> _changes = [];
        private int _lasting;

        public FileOperationResult Result(bool completed) => new(completed, _changes, _lasting);

        /// <summary>Remembers targets that already exist: replacing or merging into them can't be undone.</summary>
        private int Before(IShellItem item, IShellItem folder, string? newName)
        {
            if (PathOf(item) is { } source && _sources.Contains(source) && PathOf(folder) is { } target)
            {
                string path = Path.Combine(target, string.IsNullOrEmpty(newName) ? Path.GetFileName(source) : newName);
                if (File.Exists(path) || Directory.Exists(path)) _occupied.Add(path);
            }
            return 0;
        }

        private int After(IShellItem item, int result, IShellItem? created)
        {
            if (result < 0 || PathOf(item) is not { } source || !_sources.Contains(source)) return 0;
            string? path = created != null ? PathOf(created) : null;
            if (path == null || _occupied.Contains(path)) _lasting++;
            else _changes.Add(new FileChange(source, path));
            return 0;
        }

        private static string? PathOf(IShellItem item)
        {
            try
            {
                item.GetDisplayName(SIGDN.FILESYSPATH, out IntPtr name);
                try
                {
                    return Marshal.PtrToStringUni(name);
                }
                finally
                {
                    Marshal.FreeCoTaskMem(name);
                }
            }
            catch (Exception ex) when (ex is COMException or ArgumentException)
            {
                return null; // not something with a path
            }
        }

        public int PostRenameItem(uint flags, IShellItem item, string? newName, int result, IShellItem? created) => After(item, result, created);
        public int PreMoveItem(uint flags, IShellItem item, IShellItem folder, string? newName) => Before(item, folder, newName);
        public int PostMoveItem(uint flags, IShellItem item, IShellItem folder, string? newName, int result, IShellItem? created) => After(item, result, created);
        public int PreCopyItem(uint flags, IShellItem item, IShellItem folder, string? newName) => Before(item, folder, newName);
        public int PostCopyItem(uint flags, IShellItem item, IShellItem folder, string? newName, int result, IShellItem? created) => After(item, result, created);
        public int PostDeleteItem(uint flags, IShellItem item, int result, IShellItem? created) => After(item, result, created);

        public int StartOperations() => 0;
        public int FinishOperations(int result) => 0;
        public int PreRenameItem(uint flags, IShellItem item, string? newName) => 0;
        public int PreDeleteItem(uint flags, IShellItem item) => 0;
        public int PreNewItem(uint flags, IShellItem folder, string? newName) => 0;
        public int PostNewItem(uint flags, IShellItem folder, string? newName, string? template, uint attributes, int result, IShellItem? created) => 0;
        public int UpdateProgress(uint total, uint done) => 0;
        public int ResetTimer() => 0;
        public int PauseTimer() => 0;
        public int ResumeTimer() => 0;
    }
}
