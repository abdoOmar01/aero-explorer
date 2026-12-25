using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using AeroExplorer.Services;

namespace AeroExplorer.Tests;

public class ThemeTests
{
    private static string Source([CallerFilePath] string here = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(here)!, "..", "..", "src", "AeroExplorer"));

    private static ResourceDictionary Read(string name)
    {
        using var file = File.OpenRead(Path.Combine(Source(), "Themes", name));
        return (ResourceDictionary)XamlReader.Load(file);
    }

    [Fact]
    public void NightOnlyReplacesColoursThatExist()
    {
        var day = Read("Colors.xaml");
        foreach (System.Collections.DictionaryEntry entry in Read("Night.xaml"))
        {
            Assert.True(day.Contains(entry.Key), $"{entry.Key} isn't in Colors.xaml");
            Assert.True(entry.Value is Brush == day[entry.Key] is Brush, $"{entry.Key} is another kind of resource");
        }
    }

    /// <summary>A StaticResource is read once, so it would keep the old theme's colour after a switch.</summary>
    [Fact]
    public void NightColoursAreNeverBoundOnce()
    {
        var keys = Read("Night.xaml").Keys.Cast<string>().ToHashSet();
        var wrong = Directory.EnumerateFiles(Source(), "*.xaml", SearchOption.AllDirectories)
            .Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\"))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\{StaticResource (\w+)\}").Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value)))
            .Where(m => keys.Contains(m.Key));
        Assert.Empty(wrong);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TextIsReadable(bool night)
    {
        var colours = Read("Colors.xaml");
        var over = night ? Read("Night.xaml") : null;
        Brush Get(string key) => (Brush)(over?[key] ?? colours[key]);

        string[] surfaces =
        [
            "ContentPanelBrush", "GlossBarBrush", "GlassPanelBrush", "MenuBrush", "MenuHighlightBrush", "TabActiveBrush", "InfoBarBrush",
            "ButtonNormalBrush", "ButtonHoverBrush", "HoverItemBrush", "SelectionBrush", "SelectionHoverBrush", "InactiveSelectionBrush",
        ];
        string[] withSubtleText =
            ["ContentPanelBrush", "GlossBarBrush", "MenuBrush", "HoverItemBrush", "SelectionBrush", "SelectionHoverBrush", "InactiveSelectionBrush"];

        // Panels are see-through: look at them over both ends of the sky.
        var problems = new List<string>();
        foreach (var (textKey, surface) in surfaces.Select(s => ("TextBrush", s)).Concat(withSubtleText.Select(s => ("SubtleTextBrush", s))))
        {
            var text = Stops(Get(textKey)).Single();
            double worst = (from sky in Stops(Get("SkyBrush")).Skip(1) from stop in Stops(Get(surface)) select Contrast(text, Blend(stop, sky))).Min();
            if (worst < 4.5) problems.Add($"{textKey} on {surface}: {worst:0.0}");
        }
        Assert.Empty(problems);
    }

    [Fact]
    public void NightIsOffUntilChosenAndThenRemembered()
    {
        using var temp = new TempFolder();
        string file = temp.File("settings.json", """{ "ShowHidden": true }""");
        var settings = AppSettings.Load(file);
        Assert.False(settings.NightTheme);
        settings.NightTheme = true;
        settings.Save(file);
        Assert.True(AppSettings.Load(file).NightTheme);
    }

    private static IEnumerable<Color> Stops(Brush brush) =>
        brush is SolidColorBrush solid ? [solid.Color] : ((GradientBrush)brush).GradientStops.Select(s => s.Color);

    private static Color Blend(Color top, Color under)
    {
        byte Mix(byte a, byte b) => (byte)((a * top.A + b * (255 - top.A)) / 255);
        return Color.FromRgb(Mix(top.R, under.R), Mix(top.G, under.G), Mix(top.B, under.B));
    }

    /// <summary>The WCAG contrast ratio, 1 to 21.</summary>
    private static double Contrast(Color a, Color b)
    {
        static double Channel(byte c)
        {
            double v = c / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }
        static double Luminance(Color c) => 0.2126 * Channel(c.R) + 0.7152 * Channel(c.G) + 0.0722 * Channel(c.B);
        double x = Luminance(a), y = Luminance(b);
        return (Math.Max(x, y) + 0.05) / (Math.Min(x, y) + 0.05);
    }
}
