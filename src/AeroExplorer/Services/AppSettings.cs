using System.IO;
using System.Text.Json;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Services;

/// <summary>Window placement and view preferences, kept in %AppData%\AeroExplorer\settings.json.</summary>
public sealed class AppSettings
{
    public double? Left { get; set; }
    public double? Top { get; set; }
    public double Width { get; set; } = 1120;
    public double Height { get; set; } = 720;
    public bool Maximized { get; set; }
    public double SidebarWidth { get; set; } = 230;
    public string? LastPath { get; set; }
    public List<string>? TabPaths { get; set; }
    public int SelectedTabIndex { get; set; }
    public ViewMode ViewMode { get; set; } = ViewMode.Details;
    public bool ShowHidden { get; set; }
    public bool NightTheme { get; set; }
    public bool GlassEnabled { get; set; }
    public double GlassAmount { get; set; } = 0.5;
    public bool GlassBlur { get; set; }

    /// <summary>Quick access folders, or null for the standard ones.</summary>
    public List<string>? PinnedFolders { get; set; }
    public List<FolderView>? FolderViews { get; set; }
    public Dictionary<string, double>? ColumnWidths { get; set; }

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Tests point this elsewhere, so they never touch the real settings.</summary>
    internal static string FilePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AeroExplorer", "settings.json");

    public static AppSettings Load() => Load(FilePath);

    internal static AppSettings Load(string file)
    {
        try
        {
            if (File.Exists(file))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file)) ?? new AppSettings();
        }
        catch
        {
            // Corrupt or unreadable settings: start fresh.
        }
        return new AppSettings();
    }

    public void Save() => Save(FilePath);

    internal void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            // Written next to the real file and swapped in, so a crash can't leave half a file.
            string temp = file + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(temp, file, overwrite: true);
        }
        catch
        {
            // Not worth interrupting shutdown over.
        }
    }
}
