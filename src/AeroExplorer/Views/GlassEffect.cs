using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using AeroExplorer.Interop;

namespace AeroExplorer.Views;

/// <summary>
/// The "Glass window" setting: the window becomes truly see-through, so the desktop and other
/// windows show through it, clear or softly blurred. A see-through window has to be created that
/// way (WPF's AllowsTransparency), so switching the setting reopens the window; the amount and
/// blur change live. The amount sets how far the sky backdrop and the glass panels fade away.
/// </summary>
public static class GlassEffect
{
    // Panel brushes that get more see-through, and how much of their opacity glass can take away.
    // The file list keeps a little more of its white so text stays readable.
    private static readonly (string Key, double MaxFade)[] PanelBrushes =
    [
        ("GlassPanelBrush", 0.9),
        ("GlossBarBrush", 0.85),
        ("TabInactiveBrush", 0.85),
        ("TabActiveBrush", 0.7),
        ("ContentPanelBrush", 0.8),
    ];

    // Fully transparent pixels let clicks fall through to the window behind; this is invisible
    // but keeps every part of the window clickable and draggable.
    private static readonly Brush HitTestableClear = Frozen(new SolidColorBrush(Color.FromArgb(1, 255, 255, 255)));

    /// <summary>Called before the window is shown: a see-through window can't be made later.</summary>
    public static void PrepareWindow(Window window, bool enabled)
    {
        if (!enabled) return;
        window.WindowStyle = WindowStyle.None;
        window.AllowsTransparency = true;
        window.Background = HitTestableClear;
    }

    /// <summary>Whether the window must be reopened for the setting to take effect.</summary>
    public static bool NeedsReopen(Window window, bool enabled) => window.AllowsTransparency != enabled;

    public static void Apply(Window window, UIElement skyBackdrop, double amount, bool blur)
    {
        bool on = window.AllowsTransparency;
        amount = Math.Clamp(amount, 0, 1);

        skyBackdrop.Opacity = on ? 1 - amount : 1;

        var resources = Application.Current.Resources;
        foreach (var (key, maxFade) in PanelBrushes)
        {
            resources.Remove(key); // back to the theme's own brush
            if (!on || resources[key] is not Brush original) continue;
            resources[key] = Faded(original, 1 - maxFade * amount);
        }

        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (on && hwnd != IntPtr.Zero)
            SetAccent(hwnd, blur ? NativeMethods.ACCENT_ENABLE_BLURBEHIND : NativeMethods.ACCENT_DISABLED);
    }

    /// <summary>
    /// Maximized windows fill exactly the work area: a framed window would otherwise hang over the
    /// screen edges, and one without a caption (glass) would cover the taskbar.
    /// </summary>
    public static void FitMaximizedToWorkArea(IntPtr hwnd, IntPtr lParam)
    {
        IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info)) return;

        var mmi = Marshal.PtrToStructure<NativeMethods.MINMAXINFO>(lParam);
        mmi.ptMaxPosition = new NativeMethods.POINT(info.rcWork.Left - info.rcMonitor.Left, info.rcWork.Top - info.rcMonitor.Top);
        mmi.ptMaxSize = new NativeMethods.POINT(info.rcWork.Right - info.rcWork.Left, info.rcWork.Bottom - info.rcWork.Top);
        Marshal.StructureToPtr(mmi, lParam, false);
    }

    /// <summary>
    /// How far (in device-independent units) a maximized window reaches past the edges of its
    /// monitor's work area. Windows lets framed windows hang over the edges when maximized.
    /// </summary>
    public static Thickness MaximizedOverhang(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero || !NativeMethods.GetWindowRect(hwnd, out var r)) return default;
        IntPtr monitor = NativeMethods.MonitorFromWindow(hwnd, NativeMethods.MONITOR_DEFAULTTONEAREST);
        var info = new NativeMethods.MONITORINFO { cbSize = Marshal.SizeOf<NativeMethods.MONITORINFO>() };
        if (monitor == IntPtr.Zero || !NativeMethods.GetMonitorInfo(monitor, ref info)) return default;

        var work = info.rcWork;
        var dpi = VisualTreeHelper.GetDpi(window);
        return new Thickness(
            Math.Max(0, work.Left - r.Left) / dpi.DpiScaleX,
            Math.Max(0, work.Top - r.Top) / dpi.DpiScaleY,
            Math.Max(0, r.Right - work.Right) / dpi.DpiScaleX,
            Math.Max(0, r.Bottom - work.Bottom) / dpi.DpiScaleY);
    }

    private static void SetAccent(IntPtr hwnd, int state)
    {
        var accent = new NativeMethods.AccentPolicy { AccentState = state };
        int size = Marshal.SizeOf<NativeMethods.AccentPolicy>();
        IntPtr ptr = Marshal.AllocHGlobal(size);
        try
        {
            Marshal.StructureToPtr(accent, ptr, false);
            var data = new NativeMethods.WindowCompositionAttributeData
            {
                Attribute = NativeMethods.WCA_ACCENT_POLICY,
                Data = ptr,
                SizeOfData = size,
            };
            NativeMethods.SetWindowCompositionAttribute(hwnd, ref data);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private static Brush Faded(Brush brush, double factor)
    {
        var copy = brush.CloneCurrentValue();
        switch (copy)
        {
            case GradientBrush gradient:
                foreach (var stop in gradient.GradientStops) stop.Color = Fade(stop.Color, factor);
                break;
            case SolidColorBrush solid:
                solid.Color = Fade(solid.Color, factor);
                break;
        }
        return Frozen(copy);
    }

    private static Brush Frozen(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    private static Color Fade(Color color, double factor) =>
        Color.FromArgb((byte)Math.Round(color.A * factor), color.R, color.G, color.B);
}
