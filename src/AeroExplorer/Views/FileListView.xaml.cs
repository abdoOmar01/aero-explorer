using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

/// <summary>
/// The Details and Large icons lists. Both share the same items; only the one matching the
/// view mode is visible, and selection is carried over when switching.
/// </summary>
public partial class FileListView : UserControl
{
    private MainViewModel? _vm;

    public FileListView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        foreach (var list in new[] { DetailsList, IconsList })
        {
            // handledEventsToo: the inner ScrollViewer swallows clicks on empty space.
            list.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnListMouseDown), true);
            list.AddHandler(MouseRightButtonUpEvent, new MouseButtonEventHandler(OnListRightClick), true);
        }
        DetailsList.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnHeaderClick));
        UpdateHeaders();
    }

    private ListView ActiveList => _vm?.ViewMode == ViewMode.LargeIcons ? IconsList : DetailsList;

    public void FocusList()
    {
        var list = ActiveList;
        if (list.SelectedItem != null && list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem) is ListViewItem container)
            container.Focus();
        else
            list.Focus();
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_vm != null)
        {
            _vm.SelectRequested -= OnSelectRequested;
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = e.NewValue as MainViewModel;
        if (_vm != null)
        {
            _vm.SelectRequested += OnSelectRequested;
            _vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(MainViewModel.ViewMode):
                // Carry the selection over to the list that just became visible.
                var source = ActiveList == DetailsList ? IconsList : DetailsList;
                var selected = source.SelectedItems.Cast<FileItemViewModel>().ToList();
                bool hadFocus = source.IsKeyboardFocusWithin;
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    SelectItems(selected, edit: false, focus: hadFocus);
                    PushSelectionToViewModel();
                });
                break;
            case nameof(MainViewModel.SortColumn):
            case nameof(MainViewModel.SortAscending):
                UpdateHeaders();
                break;
        }
    }

    private void OnSelectRequested(IReadOnlyList<FileItemViewModel> items, bool edit) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => SelectItems(items, edit, focus: true));

    private void SelectItems(IReadOnlyList<FileItemViewModel> items, bool edit, bool focus)
    {
        var list = ActiveList;
        list.SelectedItems.Clear();
        foreach (var item in items)
        {
            if (list.Items.Contains(item)) list.SelectedItems.Add(item);
        }
        if (list.SelectedItems.Count == 0) return;

        var first = (FileItemViewModel)list.SelectedItems[0]!;
        list.ScrollIntoView(first);
        list.UpdateLayout();
        if (focus && list.ItemContainerGenerator.ContainerFromItem(first) is ListViewItem container) container.Focus();
        if (edit) first.IsEditing = true;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender == ActiveList) PushSelectionToViewModel();
    }

    private void PushSelectionToViewModel()
    {
        if (_vm != null) _vm.SelectedItems = ActiveList.SelectedItems.Cast<FileItemViewModel>().ToList();
    }

    // ---- Mouse -------------------------------------------------------------------------------

    private void OnItemDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || _vm == null) return;
        if (sender is ListViewItem { DataContext: FileItemViewModel item } && !item.IsEditing)
        {
            _ = _vm.OpenAsync(item);
            e.Handled = true;
        }
    }

    private void OnListMouseDown(object sender, MouseButtonEventArgs e)
    {
        // Clicking empty space clears the selection, like Explorer.
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<ListViewItem>(source) != null || FindAncestor<ScrollBar>(source) != null ||
            FindAncestor<GridViewColumnHeader>(source) != null)
            return;
        if (Keyboard.Modifiers == ModifierKeys.None) ((ListView)sender).UnselectAll();
        ((ListView)sender).Focus();
    }

    private void OnListRightClick(object sender, MouseButtonEventArgs e)
    {
        if (_vm == null) return;
        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<ScrollBar>(source) != null || FindAncestor<GridViewColumnHeader>(source) != null) return;

        var list = (ListView)sender;
        var container = FindAncestor<ListViewItem>(source);
        if (container?.DataContext is FileItemViewModel item)
        {
            if (!list.SelectedItems.Contains(item))
            {
                list.SelectedItems.Clear();
                list.SelectedItem = item;
            }
        }
        else
        {
            list.UnselectAll();
        }
        PushSelectionToViewModel();
        e.Handled = true;

        Interop.NativeMethods.GetCursorPos(out var point);
        _vm.ShowContextMenu(forSelection: container != null, point.X, point.Y);
    }

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (_vm == null || e.OriginalSource is not GridViewColumnHeader { Column: { } column }) return;
        SortColumn? sort =
            column == NameColumn ? SortColumn.Name :
            column == ModifiedColumn ? SortColumn.Modified :
            column == TypeColumn ? SortColumn.Type :
            column == SizeColumn ? SortColumn.Size : null;
        if (sort != null) _vm.SortBy(sort.Value);
    }

    private void UpdateHeaders()
    {
        var sort = _vm?.SortColumn ?? SortColumn.Name;
        bool ascending = _vm?.SortAscending ?? true;
        string arrow = ascending ? "  ▴" : "  ▾";
        NameColumn.Header = "Name" + (sort == SortColumn.Name ? arrow : "");
        ModifiedColumn.Header = "Date modified" + (sort == SortColumn.Modified ? arrow : "");
        TypeColumn.Header = "Type" + (sort == SortColumn.Type ? arrow : "");
        SizeColumn.Header = "Size" + (sort == SortColumn.Size ? arrow : "");
    }

    // ---- Keyboard ----------------------------------------------------------------------------

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        if (_vm == null || e.OriginalSource is TextBox) return;

        if (e.Key == Key.Enter)
        {
            _vm.OpenSelected();
            e.Handled = true;
        }
        else if (e.Key == Key.Apps || (e.Key == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift) ||
                 (e.Key == Key.System && e.SystemKey == Key.F10 && Keyboard.Modifiers == ModifierKeys.Shift))
        {
            // Keyboard menu: open it under the focused item rather than at the mouse.
            var list = (ListView)sender;
            Point screen;
            if (Keyboard.FocusedElement is ListViewItem focused)
                screen = focused.PointToScreen(new Point(24, focused.ActualHeight));
            else
                screen = list.PointToScreen(new Point(24, 24));
            _vm.ShowContextMenu(forSelection: list.SelectedItems.Count > 0, (int)screen.X, (int)screen.Y);
            e.Handled = true;
        }
    }

    // ---- In-place rename ---------------------------------------------------------------------

    private void OnRenameBoxVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is not TextBox box || !box.IsVisible || box.DataContext is not FileItemViewModel item) return;
        box.Text = item.Name;
        Dispatcher.BeginInvoke(DispatcherPriority.Input, () =>
        {
            box.Focus();
            Keyboard.Focus(box);
            // Like Explorer: select the name but not the extension.
            int length = item.IsDirectory ? item.Name.Length : Path.GetFileNameWithoutExtension(item.Name).Length;
            box.Select(0, length > 0 ? length : item.Name.Length);
        });
    }

    private void OnRenameKeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not FileItemViewModel item || _vm == null) return;
        if (e.Key == Key.Enter)
        {
            _ = _vm.CommitRenameAsync(item, box.Text);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            item.IsEditing = false;
            FocusList();
            e.Handled = true;
        }
    }

    private void OnRenameLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is TextBox { DataContext: FileItemViewModel { IsEditing: true } item } box && _vm != null)
            _ = _vm.CommitRenameAsync(item, box.Text);
    }

    private static T? FindAncestor<T>(DependencyObject? node) where T : DependencyObject
    {
        while (node != null && node is not T)
        {
            node = node is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(node)
                : LogicalTreeHelper.GetParent(node);
        }
        return node as T;
    }
}
