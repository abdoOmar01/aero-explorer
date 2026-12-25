using System.Collections.Specialized;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AeroExplorer.Controls;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

/// <summary>Rubber-band selection, dragging files out, and dropping files in.</summary>
public partial class FileListView
{
    // Rubber band. The start point is kept in content coordinates (scroll offset included),
    // so the band stays anchored while the list scrolls under it.
    private ListView? _bandList;
    private Panel? _bandPanel;
    private ScrollViewer? _bandScroller;
    private Point _bandStart;
    private Point _bandMouse;
    private bool _bandActive;
    private HashSet<FileItemViewModel> _bandBase = [];
    private bool _bandToggles;
    private FileItemViewModel? _bandClickItem;
    private readonly DispatcherTimer _bandScrollTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(30) };
    private bool _batchSelecting;

    // Drag source
    private ListView? _dragList;
    private Point _dragStart;
    private FileItemViewModel? _dragItem;
    private bool _collapseOnUp;

    // Drop target
    private FileItemViewModel? _dropItem;

    private void InitializeMouse()
    {
        _bandScrollTimer.Tick += (_, _) => AutoScrollBand();
        foreach (var list in new[] { DetailsList, IconsList })
        {
            list.PreviewMouseLeftButtonDown += OnListPreviewMouseDown;
            list.PreviewMouseMove += OnListPreviewMouseMove;
            list.PreviewMouseLeftButtonUp += OnListPreviewMouseUp;
            list.MouseMove += OnBandMouseMove;
            list.LostMouseCapture += (_, _) => EndBand();
            list.MouseUp += OnListMiddleClick;

            list.AllowDrop = true;
            list.DragEnter += OnListDragOver;
            list.DragOver += OnListDragOver;
            list.DragLeave += (_, _) => SetDropHighlight(null);
            list.Drop += OnListDrop;
        }
    }

    // ---- Rubber-band selection ---------------------------------------------------------------

    /// <param name="clickItem">The row pressed (Details, outside the Name cell): a click without a drag selects it.</param>
    private void StartBand(ListView list, MouseButtonEventArgs e, FileItemViewModel? clickItem = null)
    {
        var panel = FindDescendant<Panel>(list, p => p.IsItemsHost);
        var scroller = FindDescendant<ScrollViewer>(list, _ => true);
        if (panel == null || scroller == null) return;

        _bandList = list;
        _bandPanel = panel;
        _bandScroller = scroller;
        _bandMouse = e.GetPosition(panel);
        _bandStart = new Point(_bandMouse.X + scroller.HorizontalOffset, _bandMouse.Y + scroller.VerticalOffset);
        _bandActive = false;
        _bandToggles = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        _bandBase = _bandToggles ? list.SelectedItems.Cast<FileItemViewModel>().ToHashSet() : [];
        _bandClickItem = clickItem;
        list.CaptureMouse();
    }

    private void OnBandMouseMove(object sender, MouseEventArgs e)
    {
        if (_bandList == null || sender != _bandList || _bandPanel == null) return;
        _bandMouse = e.GetPosition(_bandPanel);
        UpdateBand();

        bool outside = Overshoot() != 0;
        if (outside && _bandActive) _bandScrollTimer.Start();
        else _bandScrollTimer.Stop();
    }

    /// <summary>How far the mouse is past the edge, in the direction the list scrolls.</summary>
    private double Overshoot()
    {
        if (_bandPanel == null) return 0;
        bool sideways = ScrollsSideways;
        double at = sideways ? _bandMouse.X : _bandMouse.Y, length = sideways ? _bandPanel.ActualWidth : _bandPanel.ActualHeight;
        return at < 0 ? at : at > length ? at - length : 0;
    }

    private bool ScrollsSideways => _bandPanel is VirtualizingWrapPanel { FillsColumns: true };

    private void AutoScrollBand()
    {
        if (_bandPanel == null || _bandScroller == null) return;
        double overshoot = Overshoot();
        if (overshoot == 0)
        {
            _bandScrollTimer.Stop();
            return;
        }
        double step = Math.Clamp(overshoot, -60, 60) / 2;
        if (ScrollsSideways) _bandScroller.ScrollToHorizontalOffset(_bandScroller.HorizontalOffset + step);
        else _bandScroller.ScrollToVerticalOffset(_bandScroller.VerticalOffset + step);
        _bandScroller.UpdateLayout();
        UpdateBand();
    }

    private void UpdateBand()
    {
        if (_bandList == null || _bandPanel == null || _bandScroller == null || _vm == null) return;
        var scroller = _bandScroller;
        var current = new Point(_bandMouse.X + scroller.HorizontalOffset, _bandMouse.Y + scroller.VerticalOffset);

        if (!_bandActive)
        {
            if (Math.Abs(current.X - _bandStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
                Math.Abs(current.Y - _bandStart.Y) < SystemParameters.MinimumVerticalDragDistance)
                return;
            _bandActive = true;
            Marquee.Visibility = Visibility.Visible;
        }

        // Draw the part of the band that is inside the visible area.
        var band = new Rect(_bandStart, current);
        var visible = band;
        visible.Offset(-scroller.HorizontalOffset, -scroller.VerticalOffset);
        visible.Intersect(new Rect(0, 0, _bandPanel.ActualWidth, _bandPanel.ActualHeight));
        if (visible.IsEmpty)
        {
            Marquee.Width = Marquee.Height = 0;
        }
        else
        {
            var topLeft = _bandPanel.TranslatePoint(visible.TopLeft, MarqueeLayer);
            Canvas.SetLeft(Marquee, topLeft.X);
            Canvas.SetTop(Marquee, topLeft.Y);
            Marquee.Width = visible.Width;
            Marquee.Height = visible.Height;
        }

        // Select by geometry, so rows scrolled out of view (never created) are included too.
        var items = _bandList.Items;
        var desired = new HashSet<FileItemViewModel>(_bandBase);
        foreach (int index in IndicesInBand(band))
        {
            if (index < 0 || index >= items.Count || items[index] is not FileItemViewModel item) continue;
            if (_bandToggles && _bandBase.Contains(item)) desired.Remove(item);
            else desired.Add(item);
        }
        ApplySelection(_bandList, desired);
    }

    private IEnumerable<int> IndicesInBand(Rect band)
    {
        if (_bandPanel is VirtualizingWrapPanel tiles) return tiles.GetIndicesInRect(band);
        if (_bandList == null || _bandPanel == null || _bandScroller == null) return [];

        // Details rows all have the same height: measure one row that exists right now.
        var container = _bandPanel.Children.OfType<ListViewItem>().FirstOrDefault();
        if (container == null) return [];
        int index = _bandList.ItemContainerGenerator.IndexFromContainer(container);
        double rowHeight = container.ActualHeight + container.Margin.Top + container.Margin.Bottom;
        if (index < 0 || rowHeight <= 0) return [];
        double rowTop = container.TranslatePoint(new Point(), _bandPanel).Y + _bandScroller.VerticalOffset - container.Margin.Top;
        double origin = rowTop - index * rowHeight;

        double rowsWidth = DetailsList.View is GridView grid ? grid.Columns.Sum(c => c.ActualWidth) : _bandPanel.ActualWidth;
        if (band.Left > rowsWidth || band.Right < 0) return [];

        int first = (int)Math.Floor((band.Top - origin) / rowHeight);
        int last = (int)Math.Floor((band.Bottom - origin) / rowHeight);
        first = Math.Max(first, 0);
        last = Math.Min(last, _bandList.Items.Count - 1);
        return first > last ? [] : Enumerable.Range(first, last - first + 1);
    }

    private void EndBand()
    {
        _bandScrollTimer.Stop();
        Marquee.Visibility = Visibility.Collapsed;
        _bandList = null;
        _bandClickItem = null;
        _bandPanel = null;
        _bandScroller = null;
        _bandActive = false;
    }

    /// <summary>Changes the selection in one go, telling the tab only once.</summary>
    private void ApplySelection(ListView list, HashSet<FileItemViewModel> desired)
    {
        _batchSelecting = true;
        try
        {
            var selected = list.SelectedItems.Cast<FileItemViewModel>().ToHashSet();
            int changes = selected.Count(i => !desired.Contains(i)) + desired.Count(i => !selected.Contains(i));
            if (desired.Count == list.Items.Count && changes > 0)
            {
                list.SelectAll();
                return;
            }
            if (changes > 100 && list is SelectableListView all)
            {
                all.ReplaceSelection(desired);
                return;
            }
            foreach (var item in list.SelectedItems.Cast<FileItemViewModel>().Where(i => !desired.Contains(i)).ToList())
                list.SelectedItems.Remove(item);
            var already = list.SelectedItems.Cast<FileItemViewModel>().ToHashSet();
            foreach (var item in desired)
            {
                if (!already.Contains(item)) list.SelectedItems.Add(item);
            }
        }
        finally
        {
            _batchSelecting = false;
            PushSelectionToViewModel();
        }
    }

    // ---- Drag source -------------------------------------------------------------------------

    private void OnListPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragItem = null;
        _collapseOnUp = false;
        if (e.ClickCount != 1) return;

        var source = e.OriginalSource as DependencyObject;
        if (FindAncestor<TextBox>(source) != null || FindAncestor<ScrollBar>(source) != null) return;
        if (FindAncestor<ListViewItem>(source) is not { DataContext: FileItemViewModel item } container) return;

        var list = (ListView)sender;
        var modifiers = Keyboard.Modifiers;
        if (list == DetailsList && e.GetPosition(container).X > NameColumn.ActualWidth &&
            modifiers is ModifierKeys.None or ModifierKeys.Control)
        {
            // Like Explorer: dragging from a row's other columns draws a selection band instead of moving the file.
            container.Focus();
            if (modifiers == ModifierKeys.None) list.UnselectAll();
            StartBand(list, e, item);
            e.Handled = true;
            return;
        }

        _dragList = list;
        _dragStart = e.GetPosition(list);
        _dragItem = item;

        if (container.IsSelected && Keyboard.Modifiers == ModifierKeys.None && list.SelectedItems.Count > 1)
        {
            // Keep the whole selection so it can be dragged; a click without a drag narrows it on release.
            _collapseOnUp = true;
            container.Focus();
            e.Handled = true;
        }
    }

    private void OnListPreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragItem == null || sender != _dragList || e.LeftButton != MouseButtonState.Pressed) return;
        var position = e.GetPosition(_dragList);
        if (Math.Abs(position.X - _dragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(position.Y - _dragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;

        var list = _dragList;
        _dragItem = null;
        _collapseOnUp = false;
        StartDrag(list);
    }

    private void OnListPreviewMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (_collapseOnUp && _dragItem != null && sender is ListView list)
            ApplySelection(list, [_dragItem]);
        _dragItem = null;
        _collapseOnUp = false;

        if (_bandList != null && sender == _bandList)
        {
            if (!_bandActive && _bandClickItem != null)
            {
                // A plain click on the row: select it (Ctrl toggles it).
                var desired = new HashSet<FileItemViewModel>(_bandBase);
                if (!_bandToggles || !desired.Remove(_bandClickItem)) desired.Add(_bandClickItem);
                ApplySelection(_bandList, desired);
            }
            _bandList.ReleaseMouseCapture();
        }
    }

    private void StartDrag(ListView list)
    {
        var items = list.SelectedItems.Cast<FileItemViewModel>().ToList();
        if (items.Count == 0 || items.Any(i => i.IsDrive || i.IsEditing)) return;

        var files = new StringCollection();
        files.AddRange(items.Select(i => i.FullPath).ToArray());
        var data = new DataObject();
        data.SetFileDropList(files);

        try
        {
            // Link lets Explorer make shortcuts (Alt+drag) when the files are dropped there.
            DragDrop.DoDragDrop(list, data, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link);
        }
        catch (COMException)
        {
            // A misbehaving drop target; nothing to clean up.
        }
        finally
        {
            SetDropHighlight(null);
        }
    }

    // ---- Drop target -------------------------------------------------------------------------

    /// <summary>A folder under the pointer, or else the folder being shown.</summary>
    private (string? Folder, FileItemViewModel? Item) DropTargetAt(DragEventArgs e)
    {
        if (_vm == null) return (null, null);
        if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is FileItemViewModel { IsDirectory: true } folder)
            return (folder.FullPath, folder);
        return (_vm.CanCreateHere() ? _vm.CurrentPath : null, null);
    }

    private void OnListDragOver(object sender, DragEventArgs e)
    {
        var (folder, item) = DropTargetAt(e);
        var effect = FileDrop.Preview(e, folder);
        SetDropHighlight(effect != DragDropEffects.None ? item : null);

        // Scroll when dragging near the top or bottom edge.
        if (FindDescendant<ScrollViewer>((ListView)sender, _ => true) is { } scroller)
        {
            double y = e.GetPosition(scroller).Y;
            if (y < 28) scroller.LineUp();
            else if (y > scroller.ActualHeight - 28) scroller.LineDown();
        }
    }

    private void OnListDrop(object sender, DragEventArgs e)
    {
        var (folder, _) = DropTargetAt(e);
        SetDropHighlight(null);
        if (_vm != null) FileDrop.Drop(_vm.Main, e, folder);
    }

    private void SetDropHighlight(FileItemViewModel? item)
    {
        if (_dropItem == item) return;
        if (_dropItem != null) _dropItem.IsDropTarget = false;
        _dropItem = item;
        if (item != null) item.IsDropTarget = true;
    }

    // ---- Middle click: open a folder in a new tab --------------------------------------------

    private void OnListMiddleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || _vm == null) return;
        if (FindAncestor<ListViewItem>(e.OriginalSource as DependencyObject)?.DataContext is FileItemViewModel { IsDirectory: true } folder)
        {
            _vm.Main.OpenTab(folder.FullPath, activate: false);
            e.Handled = true;
        }
    }

    private static T? FindDescendant<T>(DependencyObject root, Func<T, bool> match) where T : DependencyObject
    {
        int count = VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T found && match(found)) return found;
            if (FindDescendant(child, match) is { } deeper) return deeper;
        }
        return null;
    }
}
