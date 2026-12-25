using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AeroExplorer.Controls;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

public partial class NavigationPane : UserControl
{
    private readonly DispatcherTimer _expandTimer = new() { Interval = TimeSpan.FromMilliseconds(700) };
    private TreeNodeViewModel? _dropNode;

    public NavigationPane()
    {
        InitializeComponent();
        // Hovering a folder while dragging opens it up, so files can be dropped deeper down.
        _expandTimer.Tick += (_, _) =>
        {
            _expandTimer.Stop();
            if (_dropNode != null) _dropNode.IsExpanded = true;
        };
    }

    private void OnTreeScrollChanged(object sender, ScrollChangedEventArgs e) =>
        Fade.SetShown(Bubbles, HasRoom(e.ViewportHeight, e.ExtentHeight, Bubbles.Height + Bubbles.Margin.Bottom));

    /// <summary>Whether something of this height fits below the last folder, so it's never behind a name.</summary>
    internal static bool HasRoom(double viewport, double content, double needed) => viewport - content >= needed;

    private MainViewModel? Vm => DataContext as MainViewModel;

    // Click (not selection change), so re-clicking an already selected folder still goes back to it.
    private void OnNodeClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TreeNodeViewModel node) Activate(node);
    }

    // Middle-click opens the folder in a new background tab.
    private void OnNodeMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || Vm == null) return;
        if ((sender as FrameworkElement)?.DataContext is TreeNodeViewModel { IsNavigable: true, IsPlaceholder: false } node)
        {
            Vm.OpenTab(node.Path!, activate: false);
            e.Handled = true;
        }
    }

    private void OnNodeRightClick(object sender, MouseButtonEventArgs e)
    {
        if (Vm == null || (sender as FrameworkElement)?.DataContext is not TreeNodeViewModel node) return;
        Interop.NativeMethods.GetCursorPos(out var cursor);
        var menu = ContextMenuBuilder.ForTreeNode(Vm, node, new Point(cursor.X, cursor.Y));
        if (menu == null) return;
        ContextMenuBuilder.Open(menu, (UIElement)sender);
        e.Handled = true;
    }

    // ---- Type a name to jump to it ------------------------------------------------------------

    private readonly TypeAhead _typeAhead = new();

    private void OnTreeTextInput(object sender, TextCompositionEventArgs e)
    {
        if (Vm == null || (Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;
        var nodes = VisibleNodes(Vm.TreeRoots).ToList();
        int current = Tree.SelectedItem is TreeNodeViewModel selected ? nodes.IndexOf(selected) : -1;
        if (!_typeAhead.TryFind(e.Text, nodes.Count, i => nodes[i].Name, current, out int match)) return;
        e.Handled = true;
        if (match < 0) return;

        var node = nodes[match];
        node.IsSelected = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            var container = FindContainer(Tree, node);
            container?.BringIntoView();
            container?.Focus();
        });
    }

    /// <summary>The folders a person can see in the tree right now, top to bottom.</summary>
    private static IEnumerable<TreeNodeViewModel> VisibleNodes(IEnumerable<TreeNodeViewModel> nodes)
    {
        foreach (var node in nodes)
        {
            if ((node.IsNavigable || node.IsRecycleBin) && !node.IsPlaceholder) yield return node;
            if (node.IsExpanded)
                foreach (var child in VisibleNodes(node.Children)) yield return child;
        }
    }

    private static TreeViewItem? FindContainer(ItemsControl parent, TreeNodeViewModel node)
    {
        foreach (var item in parent.Items)
        {
            if (parent.ItemContainerGenerator.ContainerFromItem(item) is not TreeViewItem container) continue;
            if (ReferenceEquals(item, node)) return container;
            if (container.IsExpanded && FindContainer(container, node) is { } found) return found;
        }
        return null;
    }

    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        if (Tree.SelectedItem is not TreeNodeViewModel node) return;
        if (e.Key == Key.Enter)
        {
            Activate(node);
            e.Handled = true;
        }
        else if ((e.Key == Key.Apps || (e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift)) && Vm != null &&
                 e.OriginalSource is TreeViewItem container)
        {
            var at = new Point(30, Math.Min(container.ActualHeight, 22));
            var menu = ContextMenuBuilder.ForTreeNode(Vm, node, container.PointToScreen(at));
            if (menu != null) ContextMenuBuilder.Open(menu, container, at);
            e.Handled = true;
        }
    }

    // ---- Dropping files on folders in the tree -----------------------------------------------

    private static string? DropFolder(TreeNodeViewModel node) =>
        node.IsNavigable && !node.IsPlaceholder && node.Path != Locations.ThisPc ? node.Path : null;

    private void OnNodeDragOver(object sender, DragEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not TreeNodeViewModel node) return;
        if (node.IsGroup)
        {
            // Dropping folders on "Quick access" pins them; the folders themselves stay where they are.
            bool canPin = FoldersToPin(e).Count > 0;
            e.Effects = canPin ? DragDropEffects.Link & e.AllowedEffects : DragDropEffects.None;
            e.Handled = true;
            SetDropNode(node, highlight: e.Effects != DragDropEffects.None);
            return;
        }
        var effect = FileDrop.Preview(e, DropFolder(node));
        SetDropNode(node, highlight: effect != DragDropEffects.None);
    }

    private void OnNodeDragLeave(object sender, DragEventArgs e) => SetDropNode(null, false);

    private void OnNodeDrop(object sender, DragEventArgs e)
    {
        SetDropNode(null, false);
        if ((sender as FrameworkElement)?.DataContext is not TreeNodeViewModel node || Vm == null) return;
        if (node.IsGroup)
        {
            Vm.Pins.Pin(FoldersToPin(e));
            e.Effects = DragDropEffects.None;
            e.Handled = true;
        }
        else
            FileDrop.Drop(Vm, e, DropFolder(node));
    }

    private static List<string> FoldersToPin(DragEventArgs e) =>
        FileDrop.GetFiles(e.Data)?.Where(System.IO.Directory.Exists).ToList() ?? [];

    private void SetDropNode(TreeNodeViewModel? node, bool highlight)
    {
        if (_dropNode != node)
        {
            if (_dropNode != null) _dropNode.IsDropTarget = false;
            _dropNode = node;
            _expandTimer.Stop();
            if (node is { IsExpanded: false }) _expandTimer.Start();
        }
        if (node != null) node.IsDropTarget = highlight;
    }

    private void Activate(TreeNodeViewModel node)
    {
        if (node.IsRecycleBin)
        {
            if (Vm != null) ContextMenuBuilder.OpenRecycleBin(Vm);
        }
        else if (node.IsGroup)
            node.IsExpanded = !node.IsExpanded;
        else if (node.IsNavigable && !node.IsPlaceholder && Vm?.SelectedTab is { } tab)
            _ = tab.NavigateAsync(node.Path!);
    }
}
