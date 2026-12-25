using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AeroExplorer.Controls;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

/// <summary>
/// The Details and Large icons lists. Both share the same items; only the one matching the
/// view mode is visible, and selection is carried over when switching.
/// </summary>
public partial class FileListView : UserControl
{
    private TabViewModel? _vm;
    private bool _restoringSelection;

    public FileListView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;

        foreach (var list in new[] { DetailsList, IconsList })
        {
            // handledEventsToo: the inner ScrollViewer swallows clicks on empty space.
            list.AddHandler(MouseLeftButtonDownEvent, new MouseButtonEventHandler(OnListMouseDown), true);
            list.AddHandler(MouseRightButtonUpEvent, new MouseButtonEventHandler(OnListRightClick), true);
            list.PreviewTextInput += OnListTextInput;
        }
        DetailsList.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(OnHeaderClick));
        InitializeMouse();
        UpdateHeaders();
    }

    private SelectableListView ActiveList => View.Mode == ViewMode.Details ? DetailsList : IconsList;

    private static readonly DependencyPropertyKey ViewPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(View), typeof(ViewInfo), typeof(FileListView), new PropertyMetadata(ViewModes.Info(ViewMode.Details)));

    public static readonly DependencyProperty ViewProperty = ViewPropertyKey.DependencyProperty;

    /// <summary>The view the lists are set up for (the tile panel takes its sizes from here).</summary>
    public ViewInfo View => (ViewInfo)GetValue(ViewProperty);

    /// <summary>
    /// Shows the list for the tab's view, with the tiles it calls for. Only that list is given
    /// items: a hidden one would cost time in every folder.
    /// </summary>
    private void ApplyView()
    {
        var mode = _vm?.ViewMode ?? ViewMode.Details;
        var view = _vm is { IsThisPc: true } ? ViewModes.ForDrives(mode) : ViewModes.Info(mode);
        if (view != View && view.Mode != ViewMode.Details)
        {
            Resources["TileImageWidth"] = view.ImageWidth;
            Resources["TileImageHeight"] = view.ImageHeight;
            IconsList.ItemTemplate = (DataTemplate)Resources[view.IsCompact ? "CompactTemplate" : view.IsDriveTile ? "DriveTemplate" : "TileTemplate"];
            IconsList.ItemContainerStyle = (Style)Resources[view.IsCompact ? "CompactItem" : "TileItem"];
            ScrollViewer.SetHorizontalScrollBarVisibility(IconsList, view.FillsColumns ? ScrollBarVisibility.Auto : ScrollBarVisibility.Disabled);
            ScrollViewer.SetVerticalScrollBarVisibility(IconsList, view.FillsColumns ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto);
        }
        SetValue(ViewPropertyKey, view);

        var active = ActiveList;
        var hidden = active == DetailsList ? IconsList : DetailsList;
        active.Visibility = Visibility.Visible;
        hidden.Visibility = Visibility.Collapsed;
        hidden.ItemsSource = null;
        if (BindingOperations.GetBindingBase(active, ItemsControl.ItemsSourceProperty) == null)
            active.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(nameof(TabViewModel.Items)));
    }

    /// <summary>What to keep in place when the view changes: the selected item if it's in view, or else the first one that is.</summary>
    private (FileItemViewModel? Item, bool AtTop) ItemInPlace()
    {
        var list = ActiveList;
        if (FindDescendant<Panel>(list, p => p.IsItemsHost) is not { } panel || list.Items.Count == 0) return (null, false);
        var bounds = new Rect(0, 0, panel.ActualWidth, panel.ActualHeight);
        var inView = panel.Children.OfType<ListViewItem>()
            .Where(c => c.TransformToAncestor(panel).TransformBounds(new Rect(c.RenderSize)) is var r && r.IntersectsWith(bounds) && r.Top >= -1 && r.Left >= -1)
            .ToList();
        var selected = inView.FirstOrDefault(c => c.IsSelected);
        if (selected != null) return (selected.DataContext as FileItemViewModel, false);
        var first = inView.MinBy(list.ItemContainerGenerator.IndexFromContainer);
        // At the very top there's nothing to keep: stay there.
        if (first == null || list.ItemContainerGenerator.IndexFromContainer(first) == 0) return (null, false);
        return (first.DataContext as FileItemViewModel, true);
    }

    private void ScrollTo(FileItemViewModel item, bool atTop)
    {
        var list = ActiveList;
        int index = list.Items.IndexOf(item);
        if (index < 0) return; // another folder by now
        if (atTop && FindDescendant<Panel>(list, p => p.IsItemsHost) is VirtualizingWrapPanel tiles)
        {
            tiles.ScrollToTop(index);
        }
        else
        {
            // Coming from below, scrolling a row into view leaves it at the top.
            if (atTop) FindDescendant<ScrollViewer>(list, _ => true)?.ScrollToBottom();
            list.UpdateLayout();
            list.ScrollIntoView(item);
        }
    }

    private int _wheelDelta;

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        base.OnPreviewMouseWheel(e);
        if (_vm == null || Keyboard.Modifiers != ModifierKeys.Control) return;
        e.Handled = true;
        // Touchpads send many small movements: a view for each notch's worth.
        if (Math.Sign(e.Delta) != Math.Sign(_wheelDelta)) _wheelDelta = 0;
        _wheelDelta += e.Delta;
        int steps = _wheelDelta / Mouse.MouseWheelDeltaForOneLine;
        _wheelDelta -= steps * Mouse.MouseWheelDeltaForOneLine;
        if (steps != 0) _vm.ViewMode = ViewModes.Step(_vm.ViewMode, steps);
    }

    private void OnTilesPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox || FindDescendant<Panel>(IconsList, p => p.IsItemsHost) is not VirtualizingWrapPanel tiles) return;
        e.Handled = IconsList.MoveWithKey(tiles, e.Key, Keyboard.Modifiers);
    }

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
        _vm = e.NewValue as TabViewModel;
        if (_vm == null) return;
        _vm.SelectRequested += OnSelectRequested;
        _vm.PropertyChanged += OnVmPropertyChanged;
        UpdateHeaders();
        UpdateFolderColumn();
        ApplyView();

        // Switched tabs: the lists get the new tab's items, then its selection is put back.
        var tab = _vm;
        var saved = tab.SelectedItems.ToList();
        bool hadFocus = IsKeyboardFocusWithin;
        _restoringSelection = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _restoringSelection = false;
            if (_vm != tab) return;
            SelectItems(saved, edit: false, focus: hadFocus);
            PushSelectionToViewModel();
            if (hadFocus && saved.Count == 0) ActiveList.Focus();
        });
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TabViewModel.ViewMode):
                // Carry the selection and the place over to the new view.
                var source = ActiveList;
                var selected = source.SelectedItems.Cast<FileItemViewModel>().ToList();
                var (place, atTop) = ItemInPlace();
                bool hadFocus = source.IsKeyboardFocusWithin;
                ApplyView();
                Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
                {
                    SelectItems(selected, edit: false, focus: hadFocus);
                    if (hadFocus && selected.Count == 0) ActiveList.Focus();
                    if (place != null) ScrollTo(place, atTop);
                    PushSelectionToViewModel();
                });
                break;
            case nameof(TabViewModel.IsThisPc):
                ApplyView();
                break;
            case nameof(TabViewModel.SortColumn):
            case nameof(TabViewModel.SortAscending):
                UpdateHeaders();
                break;
            case nameof(TabViewModel.IsDeepSearch):
                UpdateFolderColumn();
                break;
        }
    }

    private void OnSelectRequested(IReadOnlyList<FileItemViewModel> items, bool edit) =>
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            // Don't take the keyboard away from someone typing in the address or search box.
            bool typing = Keyboard.FocusedElement is TextBox box && !IsAncestorOf(box);
            SelectItems(items, edit, focus: edit || !typing);
        });

    private void SelectItems(IReadOnlyList<FileItemViewModel> items, bool edit, bool focus)
    {
        var list = ActiveList;
        var wanted = items.ToHashSet();
        wanted.IntersectWith(list.Items.Cast<FileItemViewModel>());
        ApplySelection(list, wanted);
        if (list.SelectedItems.Count == 0) return;

        var first = items.First(wanted.Contains);
        list.ScrollIntoView(first);
        list.UpdateLayout();
        if (focus && list.ItemContainerGenerator.ContainerFromItem(first) is ListViewItem container)
        {
            container.Focus();
            list.SetAnchor(first);
        }
        if (edit) first.IsEditing = true;
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender == ActiveList) PushSelectionToViewModel();
    }

    private void PushSelectionToViewModel()
    {
        // While tabs switch, the lists briefly show another tab's items: don't let that
        // overwrite (or clear) the selection the tab remembers.
        if (_vm == null || _restoringSelection || _batchSelecting || !ReferenceEquals(ActiveList.ItemsSource, _vm.Items)) return;
        _vm.SelectedItems = ActiveList.SelectedItems.Cast<FileItemViewModel>().ToList();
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
        var list = (ListView)sender;
        if (Keyboard.Modifiers == ModifierKeys.None) list.UnselectAll();
        list.Focus();
        if (e.ChangedButton == MouseButton.Left && e.ClickCount == 1) StartBand(list, e); // drag to select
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

        Interop.NativeMethods.GetCursorPos(out var cursor);
        ShowMenu(list, forSelection: container != null, new Point(cursor.X, cursor.Y), atTargetPoint: null);
    }

    /// <summary>Opens the Aero menu for the selection or the folder background.</summary>
    private void ShowMenu(ListView list, bool forSelection, Point nativeScreenPoint, Point? atTargetPoint)
    {
        if (_vm == null) return;
        var selected = list.SelectedItems.Cast<FileItemViewModel>().ToList();
        var menu = forSelection && selected.Count > 0
            ? ContextMenuBuilder.ForSelection(_vm, selected, nativeScreenPoint)
            : ContextMenuBuilder.ForBackground(_vm, nativeScreenPoint);
        ContextMenuBuilder.Open(menu, list, atTargetPoint);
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

    private GridViewColumn? _folderColumn;

    /// <summary>While searching subfolders, Details shows which folder each result is in.</summary>
    private void UpdateFolderColumn()
    {
        if (DetailsList.View is not GridView grid) return;
        _folderColumn ??= new GridViewColumn
        {
            Header = "Folder",
            Width = 220,
            DisplayMemberBinding = new Binding(nameof(FileItemViewModel.FolderText)),
        };
        bool show = _vm?.IsDeepSearch == true;
        bool shown = grid.Columns.Contains(_folderColumn);
        if (show && !shown) grid.Columns.Insert(1, _folderColumn);
        else if (!show && shown) grid.Columns.Remove(_folderColumn);
    }

    /// <summary>Column widths by name, to be saved and restored.</summary>
    public Dictionary<string, double>? ColumnWidths
    {
        get => NamedColumns.ToDictionary(c => c.Name, c => Math.Round(c.Column.ActualWidth > 0 ? c.Column.ActualWidth : c.Column.Width));
        set
        {
            foreach (var (name, column) in NamedColumns)
            {
                if (value != null && value.TryGetValue(name, out double width) && width is >= 30 and <= 3000) column.Width = width;
            }
        }
    }

    private (string Name, GridViewColumn Column)[] NamedColumns =>
        [("Name", NameColumn), ("Modified", ModifiedColumn), ("Type", TypeColumn), ("Size", SizeColumn)];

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

    private readonly TypeAhead _typeAhead = new();

    /// <summary>Typing a name jumps to it, like in Explorer.</summary>
    private void OnListTextInput(object sender, TextCompositionEventArgs e)
    {
        if (_vm == null || e.OriginalSource is TextBox) return;
        if ((Keyboard.Modifiers & (ModifierKeys.Control | ModifierKeys.Alt)) != 0) return;

        var items = _vm.Items;
        int current = ActiveList.SelectedItem is FileItemViewModel selected ? items.IndexOf(selected) : -1;
        if (!_typeAhead.TryFind(e.Text, items.Count, i => items[i].Name, current, out int match)) return;
        e.Handled = true;
        if (match >= 0) SelectItems([items[match]], edit: false, focus: true);
    }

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
            Point local = Keyboard.FocusedElement is ListViewItem focused && list.SelectedItems.Contains(focused.DataContext)
                ? focused.TranslatePoint(new Point(24, focused.ActualHeight), list)
                : new Point(24, 24);
            ShowMenu(list, forSelection: list.SelectedItems.Count > 0, list.PointToScreen(local), local);
            e.Handled = true;
        }
    }

    // ---- In-place rename ---------------------------------------------------------------------

    private void OnRenameBoxLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox box || box.DataContext is not FileItemViewModel item) return;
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
            FocusList(); // the box is gone now, and the keyboard focus with it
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
