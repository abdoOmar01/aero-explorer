using System.IO;

namespace AeroExplorer.Tests;

/// <summary>A folder of its own for one test, removed afterwards.</summary>
public sealed class TempFolder : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("AeroExplorerTests-").FullName;

    public string File(string name, string content = "x")
    {
        string path = System.IO.Path.Combine(Path, name);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    public string Folder(string name) => Directory.CreateDirectory(System.IO.Path.Combine(Path, name)).FullName;

    public void Dispose()
    {
        try { Directory.Delete(Path, recursive: true); } catch (IOException) { /* still in use; it's in %TEMP% */ }
        CleanRecycleBin();
    }

    /// <summary>
    /// Undoing a copy puts it in the real Recycle Bin. Removes exactly the entries whose recorded
    /// original location is inside this test's own folder.
    /// </summary>
    private void CleanRecycleBin()
    {
        string? user = System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value;
        string bin = System.IO.Path.Combine(System.IO.Path.GetPathRoot(Path)!, "$Recycle.Bin", user ?? "");
        if (user == null || !Directory.Exists(bin)) return;
        foreach (var record in Directory.GetFiles(bin, "$I*"))
        {
            try
            {
                if (!System.Text.Encoding.Unicode.GetString(System.IO.File.ReadAllBytes(record)).Contains(Path + "\\", StringComparison.OrdinalIgnoreCase)) continue;
                string item = System.IO.Path.Combine(bin, "$R" + System.IO.Path.GetFileName(record)[2..]);
                if (Directory.Exists(item)) Directory.Delete(item, recursive: true);
                else System.IO.File.Delete(item);
                System.IO.File.Delete(record);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}
