using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

public partial class NavigationPane : UserControl
{
    public NavigationPane() => InitializeComponent();

    private MainViewModel? Vm => DataContext as MainViewModel;

    // Click (not selection change), so re-clicking an already selected folder still goes back to it.
    private void OnNodeClick(object sender, MouseButtonEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is TreeNodeViewModel node) Activate(node);
    }

    private void OnTreeKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && Tree.SelectedItem is TreeNodeViewModel node)
        {
            Activate(node);
            e.Handled = true;
        }
    }

    private void Activate(TreeNodeViewModel node)
    {
        if (node.IsGroup)
            node.IsExpanded = !node.IsExpanded;
        else if (node.IsNavigable && !node.IsPlaceholder && Vm != null)
            _ = Vm.NavigateAsync(node.Path!);
    }
}
