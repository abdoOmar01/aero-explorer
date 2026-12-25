using System.IO;
using System.Runtime.InteropServices;
using AeroExplorer.Interop;
using Microsoft.Win32.SafeHandles;

namespace AeroExplorer.Services;

/// <summary>
/// Windows won't eject a drive while a program is watching a folder on it. This asks to be told
/// first, so the watching can stop in time (and start again if the drive stays after all).
/// </summary>
public sealed class DriveEjection(IntPtr window) : IDisposable
{
    private sealed class Drive(string root)
    {
        public string Root { get; } = root;
        public SafeFileHandle? Handle;
        public IntPtr Notification;
    }

    private static readonly string SystemRoot =
        Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.Windows)) ?? "";

    private readonly Dictionary<string, Drive> _drives = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The drive is about to go: let go of everything on it. The argument is its root, like "E:\".</summary>
    public event Action<string>? Leaving;

    /// <summary>Another program kept the drive from being ejected.</summary>
    public event Action<string>? Stayed;

    /// <summary>Starts listening for the drive a folder is on. Network and Windows' own drives can't be ejected.</summary>
    public void Include(string folder)
    {
        string? root = Path.GetPathRoot(folder);
        if (root is not { Length: 3 } || root[1] != ':' || _drives.ContainsKey(root) ||
            string.Equals(root, SystemRoot, StringComparison.OrdinalIgnoreCase) ||
            new DriveInfo(root).DriveType is not (DriveType.Removable or DriveType.Fixed)) return;

        var drive = new Drive(root);
        if (Register(drive)) _drives[root] = drive;
    }

    private bool Register(Drive drive)
    {
        var handle = NativeMethods.CreateFile(drive.Root, NativeMethods.FILE_READ_ATTRIBUTES,
            FileShare.ReadWrite | FileShare.Delete, IntPtr.Zero, FileMode.Open, NativeMethods.FILE_FLAG_BACKUP_SEMANTICS, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            return false;
        }
        var filter = new NativeMethods.DEV_BROADCAST_HANDLE
        {
            dbch_size = Marshal.SizeOf<NativeMethods.DEV_BROADCAST_HANDLE>(),
            dbch_devicetype = NativeMethods.DBT_DEVTYP_HANDLE,
            dbch_handle = handle.DangerousGetHandle(),
        };
        drive.Notification = NativeMethods.RegisterDeviceNotification(window, ref filter, 0);
        drive.Handle = handle;
        if (drive.Notification != IntPtr.Zero) return true;
        handle.Dispose();
        return false;
    }

    /// <summary>Handles WM_DEVICECHANGE.</summary>
    public void OnDeviceChange(int what, IntPtr data)
    {
        if (data == IntPtr.Zero || what is not (NativeMethods.DBT_DEVICEQUERYREMOVE or
                NativeMethods.DBT_DEVICEQUERYREMOVEFAILED or NativeMethods.DBT_DEVICEREMOVECOMPLETE)) return;
        if (Marshal.ReadInt32(data, sizeof(int)) != NativeMethods.DBT_DEVTYP_HANDLE) return; // the second field is the kind
        var message = Marshal.PtrToStructure<NativeMethods.DEV_BROADCAST_HANDLE>(data);
        if (_drives.Values.FirstOrDefault(d => d.Notification == message.dbch_hdevnotify) is not { } drive) return;

        switch (what)
        {
            case NativeMethods.DBT_DEVICEQUERYREMOVE:
                // The registration stays, to hear how it ends.
                drive.Handle?.Dispose();
                Leaving?.Invoke(drive.Root);
                break;
            case NativeMethods.DBT_DEVICEQUERYREMOVEFAILED:
                Forget(drive);
                Include(drive.Root);
                Stayed?.Invoke(drive.Root);
                break;
            default:
                Forget(drive);
                Leaving?.Invoke(drive.Root); // pulled out without asking
                break;
        }
    }

    private void Forget(Drive drive)
    {
        NativeMethods.UnregisterDeviceNotification(drive.Notification);
        drive.Handle?.Dispose();
        _drives.Remove(drive.Root);
    }

    public void Dispose()
    {
        foreach (var drive in _drives.Values.ToList()) Forget(drive);
    }
}
