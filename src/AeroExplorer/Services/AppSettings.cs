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
    public bool GlassEnabled { get; set; }
    public double GlassAmount { get; set; } = 0.5;
    public bool GlassBlur { get; set; }

    private static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AeroExplorer", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings();
        }
        catch
        {
            // Corrupt or unreadable settings: start fresh.
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // Not worth interrupting shutdown over.
        }
    }
}
