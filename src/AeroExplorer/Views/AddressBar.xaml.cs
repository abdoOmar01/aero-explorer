using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

/// <summary>
/// Breadcrumbs (click a segment to go there, its chevron to jump into a subfolder);
/// click the empty part, or press Ctrl+L / Alt+D, to type a path.
/// </summary>
public partial class AddressBar : UserControl
{
    private readonly System.Windows.Media.Brush _normalBorder;

    public AddressBar()
    {
        InitializeComponent();
        _normalBorder = Frame.BorderBrush;
    }

    private TabViewModel? Vm => DataContext as TabViewModel;

    /// <summary>Raised after a path was submitted, so the window can hand focus back to the file list.</summary>
    public event EventHandler? Submitted;

    public void BeginEdit()
    {
        if (Vm == null) return;
        PathBox.Text = Vm.IsThisPc ? Locations.ThisPcName : Vm.CurrentPath;
        CrumbPanel.Visibility = Visibility.Hidden;
        PathBox.Visibility = Visibility.Visible;
        Glow.Opacity = 1;
        Frame.BorderBrush = (System.Windows.Media.Brush)FindResource("ButtonHoverBorderBrush");
        PathBox.Focus();
        PathBox.SelectAll();
    }

    private void EndEdit()
    {
        PathBox.Visibility = Visibility.Collapsed;
        CrumbPanel.Visibility = Visibility.Visible;
        Glow.Opacity = 0;
        Frame.BorderBrush = _normalBorder;
    }

    private void OnBarMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (PathBox.IsVisible) return;
        BeginEdit();
        e.Handled = true;
    }

    private void OnPathKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            string text = PathBox.Text;
            EndEdit();
            Submitted?.Invoke(this, EventArgs.Empty);
            if (Vm != null) _ = Vm.NavigateFromAddressBarAsync(text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            EndEdit();
            Submitted?.Invoke(this, EventArgs.Empty);
            e.Handled = true;
        }
    }

    private void OnPathLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (PathBox.IsVisible) EndEdit();
    }

    private void OnCrumbScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        // Keep the deepest folder visible when the path is longer than the bar.
        if (e.ExtentWidthChange != 0 || e.ViewportWidthChange != 0) CrumbScroller.ScrollToRightEnd();
    }

    private void OnCrumbClick(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BreadcrumbSegment segment && Vm != null)
            _ = Vm.NavigateAsync(segment.Path);
    }

    // Files can be dropped on any folder of the path.
    private void OnCrumbDragOver(object sender, DragEventArgs e) =>
        FileDrop.Preview(e, ((sender as FrameworkElement)?.DataContext as BreadcrumbSegment)?.Path);

    private void OnCrumbDrop(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is BreadcrumbSegment segment && Vm != null)
            FileDrop.Drop(Vm.Main, e, segment.Path);
    }

    private async void OnChevronClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.DataContext is not BreadcrumbSegment segment || Vm is not { } tab) return;

        var menu = new ContextMenu
        {
            PlacementTarget = button,
            Placement = PlacementMode.Bottom,
            MaxHeight = 480,
        };

        // Normally there at once; a slow drive shows "Loading…" instead of freezing the window.
        var loading = tab.GetSubfolderMenuItemsAsync(segment.Path);
        if (await Task.WhenAny(loading, Task.Delay(150)) != loading)
        {
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = "Loading…" }, IsEnabled = false });
            menu.IsOpen = true;
        }
        var folders = await loading;
        if (menu.Items.Count > 0 && !menu.IsOpen) return; // closed while it was loading
        menu.Items.Clear();

        foreach (var (name, path, icon) in folders)
        {
            var item = new MenuItem
            {
                // A TextBlock header, so underscores in folder names aren't eaten as access keys.
                Header = new TextBlock { Text = name },
                Icon = new Image { Source = icon, Width = 16, Height = 16 },
            };
            item.Click += (_, _) => _ = tab.NavigateAsync(path);
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
            menu.Items.Add(new MenuItem { Header = new TextBlock { Text = "(no subfolders)" }, IsEnabled = false });

        menu.IsOpen = true;
    }
}
