using System.Windows;
using AeroExplorer.Services;
using AeroExplorer.ViewModels;

namespace AeroExplorer.Views;

/// <summary>Shared handling for files dropped on the list, the tree, breadcrumbs and tabs.</summary>
public static class FileDrop
{
    public static IReadOnlyList<string>? GetFiles(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.FileDrop) && data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files
                ? files
                : null;
        }
        catch
        {
            return null; // Some sources hand out data objects that throw when read.
        }
    }

    /// <summary>Sets the drag cursor for a drop on <paramref name="targetFolder"/>; returns the effect.</summary>
    public static DragDropEffects Preview(DragEventArgs e, string? targetFolder)
    {
        var files = GetFiles(e.Data);
        var effect = files == null ? DragDropEffects.None : DropRules.Decide(files, targetFolder, e.KeyStates, e.AllowedEffects);
        e.Effects = effect;
        e.Handled = true;
        return effect;
    }

    /// <summary>Copies or moves the dropped files into <paramref name="targetFolder"/>.</summary>
    public static void Drop(MainViewModel main, DragEventArgs e, string? targetFolder)
    {
        var files = GetFiles(e.Data);
        var effect = files == null ? DragDropEffects.None : DropRules.Decide(files, targetFolder, e.KeyStates, e.AllowedEffects);
        e.Handled = true;
        if (effect == DragDropEffects.None || files == null || targetFolder == null)
        {
            e.Effects = DragDropEffects.None;
            return;
        }

        // We move the files ourselves (an "optimized move"), so a move is reported back to the
        // source as None: otherwise a source like Explorer would also delete the originals.
        e.Effects = effect == DragDropEffects.Move ? DragDropEffects.None : effect;

        // The file operation runs on its own thread, so the source isn't kept waiting.
        var list = files.ToList();
        bool move = effect == DragDropEffects.Move;
        Application.Current.Dispatcher.BeginInvoke(() => _ = main.TransferAsync(list, targetFolder, move));
    }
}
