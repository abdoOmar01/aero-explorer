using System.Globalization;
using System.IO;
using System.IO.Enumeration;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AeroExplorer.Interop;
using AeroExplorer.Services;
using IOPath = System.IO.Path;

namespace AeroExplorer.Views;

/// <summary>
/// The app's own Properties window for files, folders and drives: the everyday details, folder
/// sizes counted in the background, and the Read-only / Hidden attributes. "More properties…"
/// opens the full Windows dialog for everything else (security, details, previous versions).
/// </summary>
public partial class PropertiesWindow : Window
{
    private readonly IReadOnlyList<string> _paths;
    private readonly IntPtr _ownerHandle;
    private readonly Action<string> _showError;
    private readonly CancellationTokenSource _cts = new();
    private bool? _initialReadOnly;
    private bool? _initialHidden;

    // Rows updated while the background count runs.
    private TextBox? _sizeValue;
    private TextBox? _containsValue;

    private PropertiesWindow(IReadOnlyList<string> paths, IntPtr ownerHandle, Action<string> showError)
    {
        InitializeComponent();
        _paths = paths;
        _ownerHandle = ownerHandle;
        _showError = showError;
        NameText.Margin = new Thickness(-4, 0, 0, 0); // the text box's own padding
        Closed += (_, _) => _cts.Cancel();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }

    /// <summary>Shows properties for items, or returns false if they can't be found.</summary>
    public static bool Show(Window? owner, IntPtr ownerHandle, IReadOnlyList<string> paths, Action<string> showError)
    {
        var window = new PropertiesWindow(paths, ownerHandle, showError);
        if (!window.Fill()) return false;
        if (owner is { IsVisible: true }) window.Owner = owner;
        else window.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        // Each further Properties window steps down and right, so none hides another.
        int open = Application.Current.Windows.OfType<PropertiesWindow>().Count(w => w.IsVisible);
        window.Show();
        if (open > 0)
        {
            window.Left += 26 * open;
            window.Top += 26 * open;
        }
        window.OkButton.Focus();
        return true;
    }

    // ---- Filling in the details --------------------------------------------------------------

    private bool Fill()
    {
        if (_paths.Count == 1 && IsDriveRoot(_paths[0])) return FillDrive(_paths[0]);

        var items = new List<FileSystemInfo>();
        foreach (var path in _paths)
        {
            FileSystemInfo info = Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists) continue;
            items.Add(info);
        }
        if (items.Count == 0) return false;

        if (items.Count == 1) FillSingle(items[0]);
        else FillMany(items);
        FillAttributes(items);
        return true;
    }

    private void FillSingle(FileSystemInfo item)
    {
        bool isFolder = item is DirectoryInfo;
        string name = item.Name;
        SetTitle(name, isFolder ? FolderIcons.Get(item.FullName) : ShellIconService.GetIconForPath(item.FullName));
        BigIcon.Source = isFolder
            ? FolderIcons.Get(item.FullName, large: true)
            : ShellIconService.GetThumbnail(item.FullName, 48) ?? ShellIconService.GetIconForPath(item.FullName, small: false);
        NameText.Text = name;
        string type = ShellIconService.GetTypeName(name, isFolder);
        SubtitleText.Text = type;

        AddRow("Type", type);
        if (item is FileInfo file)
        {
            string? app = OpensWith(file.Extension);
            if (app != null) AddRow("Opens with", app);
        }
        AddRow("Location", IOPath.GetDirectoryName(item.FullName) ?? "");

        if (item is FileInfo f)
        {
            AddRow("Size", ExactSize(f.Length));
        }
        else
        {
            _sizeValue = AddRow("Size", "Counting…");
            _containsValue = AddRow("Contains", "Counting…");
            StartCounting([item]);
        }

        AddDivider();
        AddRow("Created", FormatDate(item.CreationTime));
        AddRow("Modified", FormatDate(item.LastWriteTime));
        AddRow("Accessed", FormatDate(item.LastAccessTime));
    }

    private void FillMany(List<FileSystemInfo> items)
    {
        int files = items.Count(i => i is FileInfo);
        int folders = items.Count - files;
        string summary = Count(files, "file") + (folders > 0 ? (files > 0 ? ", " : "") + Count(folders, "folder") : "");
        if (files == 0) summary = Count(folders, "folder");

        SetTitle($"{items.Count:N0} items", Application.Current.TryFindResource("IconProperties") as ImageSource);
        BigIcon.Source = folders > 0 ? FolderIcons.Plain(large: true) : ShellIconService.GetIconForPath(items[0].FullName, small: false);
        NameText.Text = $"{items.Count:N0} items";
        SubtitleText.Text = summary;

        var types = items.Select(i => ShellIconService.GetTypeName(i.Name, i is DirectoryInfo)).Distinct().ToList();
        AddRow("Type", types.Count == 1 ? "All of type " + types[0] : "Multiple types");

        var parents = items.Select(i => IOPath.GetDirectoryName(i.FullName) ?? "").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        AddRow("Location", parents.Count == 1 ? "All in " + parents[0] : "Various folders");

        _sizeValue = AddRow("Size", folders > 0 ? "Counting…" : ExactSize(items.Sum(i => ((FileInfo)i).Length)));
        if (folders > 0)
        {
            _containsValue = AddRow("Contains", "Counting…");
            StartCounting(items);
        }
    }

    private bool FillDrive(string root)
    {
        DriveInfo drive;
        try
        {
            drive = new DriveInfo(root);
        }
        catch (ArgumentException)
        {
            return false;
        }

        string display = ShellIconService.GetDisplayName(root) ?? root;
        SetTitle(display, ShellIconService.GetIconForPath(root));
        BigIcon.Source = ShellIconService.GetIconForPath(root, small: false);
        NameText.Text = display;
        SubtitleText.Text = DriveTypeName(drive.DriveType);
        AttributesPanel.Visibility = Visibility.Collapsed;

        AddRow("Type", DriveTypeName(drive.DriveType));
        if (!drive.IsReady)
        {
            AddRow("Status", "Not ready (no disc or medium)");
            return true;
        }

        try
        {
            AddRow("File system", drive.DriveFormat);
            long total = drive.TotalSize, free = drive.TotalFreeSpace, used = total - free;
            AddRow("Capacity", ExactSize(total));
            UsedText.Text = ExactSize(used);
            FreeText.Text = ExactSize(free);
            DrivePanel.Visibility = Visibility.Visible;
            double fraction = total > 0 ? (double)used / total : 0;
            if (fraction >= 0.9) UsedSwatch.Background = (Brush)FindResource("RingFullBrush");
            DrawRing(fraction);
        }
        catch (IOException ex)
        {
            AddRow("Status", ex.Message);
        }
        return true;
    }

    private void FillAttributes(List<FileSystemInfo> items)
    {
        // Read-only only means something for files (on folders Windows uses it for its own purposes).
        var files = items.OfType<FileInfo>().ToList();
        ReadOnlyBox.IsEnabled = files.Count > 0;
        _initialReadOnly = files.Count > 0 ? Combined(files, FileAttributes.ReadOnly) : false;
        _initialHidden = Combined(items, FileAttributes.Hidden);
        ReadOnlyBox.IsChecked = _initialReadOnly;
        HiddenBox.IsChecked = _initialHidden;
        if (files.Count == 0) ReadOnlyBox.ToolTip = "Only files can be read-only";
    }

    /// <summary>True if every item has the attribute, false if none, null if only some.</summary>
    private static bool? Combined(IEnumerable<FileSystemInfo> items, FileAttributes attribute)
    {
        var states = items.Select(i => (i.Attributes & attribute) != 0).Distinct().ToList();
        return states.Count == 1 ? states[0] : null;
    }

    // ---- Counting folders in the background --------------------------------------------------

    private void StartCounting(IReadOnlyList<FileSystemInfo> items)
    {
        var ct = _cts.Token;
        var progress = new Progress<(long Bytes, int Files, int Folders, bool Done)>(p =>
        {
            if (ct.IsCancellationRequested) return;
            string size = ExactSize(p.Bytes);
            if (_sizeValue != null) _sizeValue.Text = p.Done ? size : size + "…";
            if (_containsValue != null) _containsValue.Text = Count(p.Files, "file") + ", " + Count(p.Folders, "folder");
        });
        IProgress<(long, int, int, bool)> report = progress;

        _ = Task.Run(() =>
        {
            long bytes = 0;
            int files = 0, folders = 0;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var options = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                AttributesToSkip = 0,
                ReturnSpecialDirectories = false,
            };

            foreach (var item in items)
            {
                if (item is FileInfo file)
                {
                    bytes += file.Length;
                    files++;
                    continue;
                }
                folders += items.Count > 1 ? 1 : 0; // a selected folder counts, the inspected one doesn't

                var entries = new FileSystemEnumerable<(bool IsDir, long Length)>(item.FullName,
                    (ref FileSystemEntry e) => (e.IsDirectory, e.Length), options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry _) =>
                    {
                        ct.ThrowIfCancellationRequested();
                        return true;
                    },
                    // Don't follow junctions: they point at folders counted elsewhere (or loop).
                    ShouldRecursePredicate = (ref FileSystemEntry e) => (e.Attributes & FileAttributes.ReparsePoint) == 0,
                };
                try
                {
                    foreach (var (isDir, length) in entries)
                    {
                        if (isDir) folders++;
                        else
                        {
                            files++;
                            bytes += length;
                        }
                        if (clock.ElapsedMilliseconds >= 200)
                        {
                            report.Report((bytes, files, folders, false));
                            clock.Restart();
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (IOException)
                {
                    // Gone or unreadable: count what we could.
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
            if (!ct.IsCancellationRequested) report.Report((bytes, files, folders, true));
        }, ct);
    }

    // ---- Attributes ----------------------------------------------------------------------------

    private void OnAttributeChanged(object sender, RoutedEventArgs e)
    {
        // A mixed box goes on → off → on; it doesn't come back to "mixed" once clicked.
        if (sender is CheckBox box) box.IsThreeState = false;
        ApplyButton.IsEnabled = HasChanges;
    }

    private bool HasChanges =>
        (ReadOnlyBox.IsEnabled && ReadOnlyBox.IsChecked != _initialReadOnly) || HiddenBox.IsChecked != _initialHidden;

    private bool ApplyChanges()
    {
        if (!HasChanges) return true;
        bool? readOnly = ReadOnlyBox.IsEnabled && ReadOnlyBox.IsChecked != _initialReadOnly ? ReadOnlyBox.IsChecked : null;
        bool? hidden = HiddenBox.IsChecked != _initialHidden ? HiddenBox.IsChecked : null;

        var failures = new List<string>();
        foreach (var path in _paths)
        {
            try
            {
                var attributes = File.GetAttributes(path);
                bool isFolder = (attributes & FileAttributes.Directory) != 0;
                if (readOnly is bool r && !isFolder) attributes = Set(attributes, FileAttributes.ReadOnly, r);
                if (hidden is bool h) attributes = Set(attributes, FileAttributes.Hidden, h);
                File.SetAttributes(path, attributes);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failures.Add(IOPath.GetFileName(path) + ": " + ex.Message);
            }
        }

        if (failures.Count > 0)
        {
            _showError("Couldn't change attributes. " + string.Join(" ", failures.Take(3)));
            return false;
        }
        if (readOnly != null) _initialReadOnly = readOnly;
        if (hidden != null) _initialHidden = hidden;
        ApplyButton.IsEnabled = false;
        return true;
    }

    private static FileAttributes Set(FileAttributes attributes, FileAttributes flag, bool on) =>
        on ? attributes | flag : attributes & ~flag;

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (ApplyChanges()) Close();
    }

    private void OnApply(object sender, RoutedEventArgs e) => ApplyChanges();

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private void OnMoreProperties(object sender, RoutedEventArgs e)
    {
        try
        {
            ShellContextMenuService.InvokeVerb(_ownerHandle, _paths, "properties");
            Close();
        }
        catch (Exception ex)
        {
            _showError("Couldn't show properties: " + ex.Message);
        }
    }

    // ---- Ring chart ----------------------------------------------------------------------------

    private void DrawRing(double usedFraction)
    {
        const double size = 132, thickness = 26;
        var used = (Brush)FindResource(usedFraction >= 0.9 ? "RingFullBrush" : "RingUsedBrush");
        var free = (Brush)FindResource("RingFreeBrush");

        // Soft shadow under the ring.
        Ring.Children.Add(new System.Windows.Shapes.Ellipse
        {
            Stroke = new SolidColorBrush(Color.FromArgb(0x40, 0x12, 0x4E, 0x80)),
            StrokeThickness = thickness,
            Margin = new Thickness(thickness / 2, thickness / 2 + 2, thickness / 2, thickness / 2 - 2),
            Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 6 },
        });
        Ring.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = free, StrokeThickness = thickness, Margin = new Thickness(thickness / 2) });
        if (usedFraction > 0)
            Ring.Children.Add(Arc(size, thickness, Math.Min(usedFraction, 0.9999), used));

        // Rims and a glossy highlight over the top half.
        var rim = new SolidColorBrush(Color.FromArgb(0x90, 0x5E, 0x8F, 0xB5));
        Ring.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = rim, StrokeThickness = 1 });
        Ring.Children.Add(new System.Windows.Shapes.Ellipse { Stroke = rim, StrokeThickness = 1, Margin = new Thickness(thickness) });
        Ring.Children.Add(new System.Windows.Shapes.Ellipse
        {
            StrokeThickness = thickness / 2,
            Margin = new Thickness(thickness / 4 + 1),
            Stroke = new LinearGradientBrush(Color.FromArgb(0x90, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 90),
        });

        Ring.Children.Add(new TextBlock
        {
            Text = (usedFraction * 100).ToString("0", CultureInfo.CurrentCulture) + "%",
            FontSize = 18,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
    }

    /// <summary>A ring segment from the top, clockwise, covering <paramref name="fraction"/> of the circle.</summary>
    private static System.Windows.Shapes.Path Arc(double size, double thickness, double fraction, Brush fill)
    {
        double r = (size - thickness) / 2, c = size / 2;
        double angle = fraction * 2 * Math.PI;
        var start = new Point(c, c - r);
        var end = new Point(c + r * Math.Sin(angle), c - r * Math.Cos(angle));
        var figure = new PathFigure { StartPoint = start, IsClosed = false };
        figure.Segments.Add(new ArcSegment(end, new Size(r, r), 0, fraction > 0.5, SweepDirection.Clockwise, true));
        return new System.Windows.Shapes.Path
        {
            Data = new PathGeometry([figure]),
            Stroke = fill,
            StrokeThickness = thickness,
        };
    }

    // ---- Helpers -------------------------------------------------------------------------------

    private void SetTitle(string name, ImageSource? icon)
    {
        Title = name + " Properties";
        TitleText.Text = Title;
        TitleIcon.Source = icon;
    }

    private TextBox AddRow(string label, string value)
    {
        int row = Rows.RowDefinitions.Count;
        Rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var labelBlock = new TextBlock { Text = label + ":", Style = (Style)FindResource("Label") };
        // Selectable, like Explorer's read-only fields.
        var valueBox = new TextBox
        {
            Text = value,
            IsReadOnly = true,
            Style = (Style)FindResource("BareTextBox"),
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(-4, 4, 0, 4),
            TextWrapping = TextWrapping.Wrap,
        };
        Grid.SetRow(labelBlock, row);
        Grid.SetRow(valueBox, row);
        Grid.SetColumn(valueBox, 1);
        Rows.Children.Add(labelBlock);
        Rows.Children.Add(valueBox);
        return valueBox;
    }

    private void AddDivider()
    {
        int row = Rows.RowDefinitions.Count;
        Rows.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var line = new Border { Style = (Style)FindResource("Divider") };
        Grid.SetRow(line, row);
        Grid.SetColumnSpan(line, 2);
        Rows.Children.Add(line);
    }

    private static bool IsDriveRoot(string path)
    {
        try
        {
            string full = IOPath.GetFullPath(path);
            return string.Equals(IOPath.GetPathRoot(full), full, StringComparison.OrdinalIgnoreCase) && !full.StartsWith(@"\\");
        }
        catch
        {
            return false;
        }
    }

    private static string DriveTypeName(DriveType type) => type switch
    {
        DriveType.Fixed => "Local Disk",
        DriveType.Removable => "Removable Disk",
        DriveType.Network => "Network Drive",
        DriveType.CDRom => "CD/DVD Drive",
        DriveType.Ram => "RAM Disk",
        _ => "Drive",
    };

    private static string? OpensWith(string extension)
    {
        if (string.IsNullOrEmpty(extension)) return null;
        uint length = 0;
        if (NativeMethods.AssocQueryString(NativeMethods.ASSOCF_NOTRUNCATE, NativeMethods.ASSOCSTR_FRIENDLYAPPNAME,
                extension, null, null, ref length) != 1 || length == 0) // S_FALSE: here's the length
            return null;
        var buffer = new char[length];
        if (NativeMethods.AssocQueryString(NativeMethods.ASSOCF_NOTRUNCATE, NativeMethods.ASSOCSTR_FRIENDLYAPPNAME,
                extension, null, buffer, ref length) != 0)
            return null;
        string name = new string(buffer, 0, (int)Math.Max(0, length - 1));
        return name.Length > 0 ? name : null;
    }

    private static string ExactSize(long bytes) =>
        bytes < 1024
            ? Count(bytes, "byte")
            : $"{Formatting.HumanSize(bytes)} ({bytes.ToString("N0", CultureInfo.CurrentCulture)} bytes)";

    private static string Count(long n, string noun) =>
        n.ToString("N0", CultureInfo.CurrentCulture) + " " + noun + (n == 1 ? "" : "s");

    private static string FormatDate(DateTime time) =>
        time.ToString("dddd, MMMM d, yyyy, ", CultureInfo.CurrentCulture) + time.ToString("T", CultureInfo.CurrentCulture);
}
