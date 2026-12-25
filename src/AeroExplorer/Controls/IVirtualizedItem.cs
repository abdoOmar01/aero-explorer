namespace AeroExplorer.Controls;

/// <summary>An item that wants to know when its tile scrolls into or out of view.</summary>
public interface IVirtualizedItem
{
    void OnRealized();
    void OnVirtualized();
}
