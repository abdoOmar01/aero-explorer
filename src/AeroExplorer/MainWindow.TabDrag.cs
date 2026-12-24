using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AeroExplorer.ViewModels;
using AeroExplorer.Views;

namespace AeroExplorer;

/// <summary>Dragging tabs along the strip to reorder them, and their right-click menu.</summary>
public partial class MainWindow
{
    private TabViewModel? _movingTab;
    private Panel? _movingPanel;
    private int _movingFrom;
    private double _movingStartX;
    private double _movingGrab; // where in the tab it was grabbed
    private bool _movingStarted;

    private void InitializeTabDrag()
    {
        TabStrip.MouseMove += (_, e) =>
        {
            if (_movingPanel != null && e.LeftButton == MouseButtonState.Pressed) DragTabTo(e.GetPosition(_movingPanel).X);
        };
        TabStrip.MouseLeftButtonUp += (_, _) => EndTabDrag(cancel: false);
        TabStrip.LostMouseCapture += (_, _) => EndTabDrag(cancel: false);
        TabStrip.PreviewMouseRightButtonUp += OnTabRightClick;
    }

    private ListBoxItem? TabContainer(TabViewModel tab) => TabStrip.ItemContainerGenerator.ContainerFromItem(tab) as ListBoxItem;

    private void BeginTabDrag(TabViewModel tab, Func<Panel, double> mouseX)
    {
        if (_vm.Tabs.Count < 2 || TabContainer(tab) is not { } container || VisualTreeHelper.GetParent(container) is not Panel panel) return;
        _movingTab = tab;
        _movingPanel = panel;
        _movingFrom = _vm.Tabs.IndexOf(tab);
        _movingStartX = mouseX(panel);
        _movingGrab = _movingStartX - _movingFrom * container.ActualWidth;
        _movingStarted = false;
        // The panel rather than the list: a list holding the mouse selects whatever it passes over.
        if (!panel.CaptureMouse()) EndTabDrag(cancel: false);
    }

    private void DragTabTo(double x)
    {
        if (_movingTab == null || TabContainer(_movingTab) is not { ActualWidth: > 0 } container) return;
        if (!_movingStarted && Math.Abs(x - _movingStartX) < SystemParameters.MinimumHorizontalDragDistance) return;
        _movingStarted = true;

        // All tabs are equally wide. The tab takes a neighbour's place once it covers half of it.
        double width = container.ActualWidth;
        double left = Math.Clamp(x - _movingGrab, 0, width * (_vm.Tabs.Count - 1));
        int target = Math.Clamp((int)((left + width / 2) / width), 0, _vm.Tabs.Count - 1);
        int current = _vm.Tabs.IndexOf(_movingTab);
        if (current < 0)
        {
            EndTabDrag(cancel: false); // closed meanwhile
            return;
        }
        if (target != current)
        {
            _vm.Tabs.Move(current, target);
            container = TabContainer(_movingTab) ?? container;
        }
        container.RenderTransform = new TranslateTransform(left - target * width, 0);
        Panel.SetZIndex(container, 1);
    }

    private void EndTabDrag(bool cancel)
    {
        if (_movingTab == null) return;
        var (tab, panel) = (_movingTab, _movingPanel);
        _movingTab = null;
        _movingPanel = null;

        int current = _vm.Tabs.IndexOf(tab);
        if (cancel && _movingStarted && current >= 0) _vm.Tabs.Move(current, Math.Min(_movingFrom, _vm.Tabs.Count - 1));
        if (TabContainer(tab) is { } container)
        {
            container.ClearValue(RenderTransformProperty);
            container.ClearValue(Panel.ZIndexProperty);
        }
        if (panel is { IsMouseCaptured: true }) panel.ReleaseMouseCapture();
    }

    private void OnTabRightClick(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(TabStrip, (DependencyObject)e.OriginalSource) is not ListBoxItem { DataContext: TabViewModel tab }) return;
        ContextMenuBuilder.Open(ContextMenuBuilder.ForTab(tab), TabStrip);
        e.Handled = true;
    }
}
