using System.Collections;
using System.Windows.Controls;
using System.Windows.Input;

namespace AeroExplorer.Controls;

/// <summary>
/// A list view whose whole selection can be replaced in one step instead of item by item, and
/// whose tiles can be moved through with the keyboard.
/// </summary>
public class SelectableListView : ListView
{
    public void ReplaceSelection(IEnumerable items) => SetSelectedItems(items);

    // WPF moves its own anchor whenever the selection is replaced, so the start of a range that is
    // being extended with the keyboard is remembered here, along with the item it reaches to.
    private object? _rangeStart;
    private object? _rangeEnd;

    /// <summary>Where a range starts when Shift is held next.</summary>
    public void SetAnchor(object item)
    {
        if (ItemContainerGenerator.ContainerFromItem(item) != null) AnchorItem = item;
    }

    /// <summary>
    /// Handles an arrow, paging, Home or End key by position. WPF's own way only finds tiles that
    /// exist, and a virtualized panel hasn't made the ones out of view.
    /// </summary>
    public bool MoveWithKey(VirtualizingWrapPanel panel, Key key, ModifierKeys modifiers)
    {
        if (Items.Count == 0 || modifiers.HasFlag(ModifierKeys.Alt)) return false;
        int current = Keyboard.FocusedElement is ListViewItem focused ? ItemContainerGenerator.IndexFromContainer(focused) : -1;
        if (current < 0) current = SelectedIndex;
        if (panel.IndexAfterKey(current, key) is not int target) return false;

        var item = Items[target];
        bool extend = modifiers.HasFlag(ModifierKeys.Shift), moveOnly = modifiers == ModifierKeys.Control;
        int anchor = -1;
        if (extend)
        {
            bool goingOn = _rangeEnd != null && current >= 0 && Equals(Items[current], _rangeEnd);
            if ((goingOn ? _rangeStart : AnchorItem) is { } from) anchor = Items.IndexOf(from);
            if (anchor < 0) anchor = Math.Max(current, 0);
        }

        ScrollIntoView(item);
        UpdateLayout();
        (ItemContainerGenerator.ContainerFromIndex(target) as ListViewItem)?.Focus();

        if (extend)
        {
            int first = Math.Min(anchor, target), last = Math.Max(anchor, target);
            var range = new List<object>(last - first + 1);
            for (int i = first; i <= last; i++) range.Add(Items[i]);
            SetSelectedItems(range);
            _rangeStart = Items[anchor];
            _rangeEnd = item;
            SetAnchor(_rangeStart); // for a Shift+click after this
            return true;
        }
        _rangeStart = _rangeEnd = null;
        if (!moveOnly)
        {
            SetSelectedItems(new[] { item });
            SetAnchor(item);
        }
        return true;
    }
}
