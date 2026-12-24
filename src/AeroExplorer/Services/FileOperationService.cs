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

    private const uint FOF_RENAMEONCOLLISION = 0x0008;
    private const uint FOF_ALLOWUNDO = 0x0040;
    private const uint FOF_NOCONFIRMMKDIR = 0x0200;
    private const uint FOF_WANTNUKEWARNING = 0x4000;
    private const uint FOFX_SHOWELEVATIONPROMPT = 0x00040000;
    private const uint FOFX_RECYCLEONDELETE = 0x00080000;
    private const uint FOFX_ADDUNDORECORD = 0x20000000;

    private const uint CopyMoveFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMMKDIR | FOFX_ADDUNDORECORD | FOFX_SHOWELEVATIONPROMPT;

    private static int _running;

    /// <summary>True while a copy, move, delete or rename is still going on.</summary>
    public static bool IsBusy => Volatile.Read(ref _running) > 0;

    /// <summary>Raised (on a background thread) when the last running operation ends.</summary>
    public static event Action? BecameIdle;

    public static Task<bool> CopyAsync(IntPtr owner, IReadOnlyList<string> sources, string destinationFolder, bool renameOnCollision) =>
        RunAsync(owner, CopyMoveFlags | (renameOnCollision ? FOF_RENAMEONCOLLISION : 0), op =>
        {
            var destination = CreateItem(destinationFolder);
            foreach (var source in sources) op.CopyItem(CreateItem(source), destination, null, IntPtr.Zero);
        });

    public static Task<bool> MoveAsync(IntPtr owner, IReadOnlyList<string> sources, string destinationFolder) =>
        RunAsync(owner, CopyMoveFlags, op =>
        {
            var destination = CreateItem(destinationFolder);
            foreach (var source in sources) op.MoveItem(CreateItem(source), destination, null, IntPtr.Zero);
        });

    public static Task<bool> DeleteAsync(IntPtr owner, IReadOnlyList<string> paths, bool toRecycleBin)
    {
        uint flags = FOF_WANTNUKEWARNING | FOFX_SHOWELEVATIONPROMPT;
        if (toRecycleBin) flags |= FOF_ALLOWUNDO | FOFX_RECYCLEONDELETE | FOFX_ADDUNDORECORD;
        return RunAsync(owner, flags, op =>
        {
            foreach (var path in paths) op.DeleteItem(CreateItem(path), IntPtr.Zero);
        });
    }

    public static Task<bool> RenameAsync(IntPtr owner, string path, string newName) =>
        RunAsync(owner, FOF_ALLOWUNDO | FOFX_ADDUNDORECORD | FOFX_SHOWELEVATIONPROMPT,
            op => op.RenameItem(CreateItem(path), newName, IntPtr.Zero));

    private static IShellItem CreateItem(string path)
    {
        NativeMethods.SHCreateItemFromParsingName(path, IntPtr.Zero, typeof(IShellItem).GUID, out object item);
        return (IShellItem)item;
    }

    /// <summary>
    /// Runs on its own STA thread: PerformOperations blocks until the copy finishes,
    /// and the app must stay responsive meanwhile. Returns false when the user cancelled.
    /// </summary>
    private static Task<bool> RunAsync(IntPtr owner, uint flags, Action<IFileOperation> queue)
    {
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Increment(ref _running);
        var thread = new Thread(() =>
        {
            IFileOperation? op = null;
            try
            {
                var type = Type.GetTypeFromCLSID(FileOperationClsid, throwOnError: true)!;
                op = (IFileOperation)Activator.CreateInstance(type)!;
                op.SetOperationFlags(flags);
                if (owner != IntPtr.Zero) op.SetOwnerWindow(owner);
                queue(op);
                op.PerformOperations();
                tcs.SetResult(!op.GetAnyOperationsAborted());
            }
            catch (COMException ex) when (IsCancellation(ex.HResult))
            {
                tcs.SetResult(false);
            }
            catch (Exception ex)
            {
                tcs.SetException(ex);
            }
            finally
            {
                if (op != null) Marshal.ReleaseComObject(op);
                if (Interlocked.Decrement(ref _running) == 0) BecameIdle?.Invoke();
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
}
