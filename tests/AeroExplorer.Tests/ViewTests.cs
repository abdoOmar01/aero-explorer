using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AeroExplorer.Controls;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Tests;

public class ViewModeTests
{
    [Fact]
    public void SavedNumbersKeepTheirMeaning()
    {
        // Settings files from before the other views existed.
        Assert.Equal(0, (int)ViewMode.Details);
        Assert.Equal(1, (int)ViewMode.LargeIcons);
        using var temp = new TempFolder();
        string file = temp.File("settings.json",
            """{ "ViewMode": 1, "FolderViews": [ { "Path": "C:\\a", "View": 1, "Sort": 0, "Ascending": true } ] }""");
        var settings = AppSettings.Load(file);
        Assert.Equal(ViewMode.LargeIcons, settings.ViewMode);
        Assert.Equal(ViewMode.LargeIcons, new FolderViewStore(settings.FolderViews).Get(@"C:\a")!.View);
    }

    [Fact]
    public void StepsThroughEverySizeAndStopsAtTheEnds()
    {
        Assert.Equal(Enum.GetValues<ViewMode>().Order(), ViewModes.All.Select(v => v.Mode).Order());
        Assert.Equal(ViewMode.List, ViewModes.Step(ViewMode.Details, 1));
        Assert.Equal(ViewMode.LargeIcons, ViewModes.Step(ViewMode.ExtraLargeIcons, -1));
        Assert.Equal(ViewMode.Details, ViewModes.Step(ViewMode.Details, -1));
        Assert.Equal(ViewMode.ExtraLargeIcons, ViewModes.Step(ViewMode.LargeIcons, 5));
    }

    [Theory]
    [InlineData("icons", ViewMode.LargeIcons)]
    [InlineData("large", ViewMode.LargeIcons)]
    [InlineData("Extra-Large", ViewMode.ExtraLargeIcons)]
    [InlineData("small", ViewMode.SmallIcons)]
    [InlineData("list", ViewMode.List)]
    [InlineData("details", ViewMode.Details)]
    [InlineData("nonsense", ViewMode.Details)]
    [InlineData("", ViewMode.Details)]
    public void ReadsTheCommandLine(string text, ViewMode expected) => Assert.Equal(expected, ViewModes.Parse(text));
}

public class WrapPanelTests
{
    /// <summary>1000 tiles of 100 x 20 in a view of 350 x 90: 3 to a row, or 4 to a column.</summary>
    private static void WithPanel(bool fillsColumns, Action<VirtualizingWrapPanel> test)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var factory = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
                factory.SetValue(VirtualizingWrapPanel.ItemWidthProperty, 100.0);
                factory.SetValue(VirtualizingWrapPanel.ItemHeightProperty, 20.0);
                factory.SetValue(VirtualizingWrapPanel.FillsColumnsProperty, fillsColumns);
                var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
                var list = new ListBox
                {
                    ItemsPanel = new ItemsPanelTemplate(factory),
                    Template = new ControlTemplate(typeof(ListBox)) { VisualTree = presenter },
                    ItemsSource = Enumerable.Range(0, 1000).ToList(),
                };
                list.Measure(new Size(350, 90));
                list.Arrange(new Rect(0, 0, 350, 90));
                DependencyObject node = list;
                while (node is not VirtualizingWrapPanel) node = VisualTreeHelper.GetChild(node, 0);
                test((VirtualizingWrapPanel)node);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) ExceptionDispatchInfo.Throw(failure);
    }

    [Fact]
    public void Rows() => WithPanel(fillsColumns: false, panel =>
    {
        Assert.Equal(334 * 20, panel.ExtentHeight);
        Assert.Equal(350, panel.ExtentWidth);
        Assert.InRange(panel.Children.Count, 15, 21); // only what's in view, and a bit more

        Assert.Equal(1, panel.IndexAfterKey(0, Key.Right));
        Assert.Equal(3, panel.IndexAfterKey(0, Key.Down));
        Assert.Equal(1, panel.IndexAfterKey(1, Key.Up)); // already in the first row
        Assert.Equal(999, panel.IndexAfterKey(998, Key.Down)); // the last row has one item
        Assert.Equal(12, panel.IndexAfterKey(0, Key.PageDown));
        Assert.Equal(999, panel.IndexAfterKey(5, Key.End));
        Assert.Equal(0, panel.IndexAfterKey(-1, Key.Down));
        Assert.Null(panel.IndexAfterKey(0, Key.A));

        Assert.Equal([0, 1, 3, 4], panel.GetIndicesInRect(new Rect(10, 5, 150, 30)));
        panel.SetVerticalOffset(105);
        panel.SetHorizontalOffset(50);
        Assert.Equal((105, 0), (panel.VerticalOffset, panel.HorizontalOffset));
        panel.UpdateLayout();
        Assert.Equal(18, panel.FirstVisibleIndex);
        panel.ScrollToTop(500);
        Assert.Equal(166 * 20, panel.VerticalOffset);
    });

    [Fact]
    public void Columns() => WithPanel(fillsColumns: true, panel =>
    {
        Assert.Equal(250 * 100, panel.ExtentWidth);
        Assert.Equal(90, panel.ExtentHeight);
        Assert.InRange(panel.Children.Count, 16, 24);

        Assert.Equal(1, panel.IndexAfterKey(0, Key.Down));
        Assert.Equal(4, panel.IndexAfterKey(0, Key.Right));
        Assert.Equal(2, panel.IndexAfterKey(2, Key.Left));
        Assert.Equal(12, panel.IndexAfterKey(0, Key.PageDown));
        Assert.Equal(999, panel.IndexAfterKey(998, Key.Down));

        Assert.Equal([0, 1, 4, 5], panel.GetIndicesInRect(new Rect(10, 5, 150, 30)));
        panel.SetVerticalOffset(50);
        Assert.Equal(0, panel.VerticalOffset);
        panel.MouseWheelDown();
        Assert.Equal(100, panel.HorizontalOffset);
        panel.ScrollToTop(500);
        Assert.Equal(125 * 100, panel.HorizontalOffset);
        panel.SetHorizontalOffset(1e9);
        Assert.Equal(25000 - 350, panel.HorizontalOffset);
    });
}
