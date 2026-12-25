using System.Collections;
using System.Windows.Controls;

namespace AeroExplorer.Controls;

/// <summary>A list view whose whole selection can be replaced in one step instead of item by item.</summary>
public class SelectableListView : ListView
{
    public void ReplaceSelection(IEnumerable items) => SetSelectedItems(items);
}
