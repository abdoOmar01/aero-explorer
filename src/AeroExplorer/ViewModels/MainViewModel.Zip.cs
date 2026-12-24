using System.IO;
using AeroExplorer.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AeroExplorer.ViewModels;

/// <summary>Making and extracting ZIP files, one job at a time, with progress in a strip above the status bar.</summary>
public partial class MainViewModel
{
    private CancellationTokenSource? _zipCts;

    /// <summary>What the running job is doing, or null when there is none.</summary>
    [ObservableProperty] private string? zipText;
    [ObservableProperty] private double zipProgress;

    public bool IsZipping => _zipCts != null;

    [RelayCommand]
    private void CancelZip() => _zipCts?.Cancel();

    /// <summary>Compresses items into a new ZIP in a folder.</summary>
    public Task CompressAsync(TabViewModel tab, IReadOnlyList<string> paths, string folder) =>
        RunZipAsync(tab, [paths.Count == 1 ? $"Compressing {Path.GetFileName(paths[0])}" : $"Compressing {paths.Count:N0} items"],
            FileChangeKind.Compress, (_, progress, ct) => ZipService.CompressAsync(paths, folder, progress, ct));

    /// <summary>Extracts each ZIP into the folder it's in.</summary>
    public Task ExtractAsync(TabViewModel tab, IReadOnlyList<string> zips) =>
        RunZipAsync(tab, zips.Select(z => "Extracting " + Path.GetFileName(z)).ToList(),
            FileChangeKind.Extract, (i, progress, ct) => ZipService.ExtractAsync(zips[i], progress, ct));

    private async Task RunZipAsync(TabViewModel tab, IReadOnlyList<string> steps, FileChangeKind kind,
        Func<int, IProgress<double>, CancellationToken, Task<ZipResult>> run)
    {
        if (IsZipping)
        {
            ShowError("Another ZIP job is still running. Try again when it has finished.");
            return;
        }
        using var busy = FileOperationService.BeginWork(); // the window stays open for all of the steps
        var cts = _zipCts = new CancellationTokenSource();
        string shown = tab.CurrentPath;
        var selection = tab.SelectedItems;
        long started = Environment.TickCount64;
        var made = new List<string>();
        int skipped = 0;
        try
        {
            for (int i = 0; i < steps.Count; i++)
            {
                ZipProgress = 0;
                ZipText = steps.Count > 1 ? $"{steps[i]} ({i + 1} of {steps.Count})" : steps[i];
                var progress = new Progress<double>(value =>
                {
                    if (_zipCts == cts) ZipProgress = value;
                });
                var result = await run(i, progress, cts.Token);
                made.Add(result.Path);
                skipped += result.SkippedLinks;
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowError(ex is ZipException ? ex.Message : $"{(kind == FileChangeKind.Compress ? "Compressing" : "Extracting")} failed: {ex.Message}");
        }
        finally
        {
            _zipCts = null;
            ZipText = null;
            cts.Dispose();
        }
        if (made.Count == 0) return;

        RecordForUndo(kind, made.Select(p => new FileChange("", p)).ToList());
        if (skipped > 0)
            ShowError(skipped == 1 ? "1 link to another folder was left out of the ZIP." : $"{skipped:N0} links to other folders were left out of the ZIP.");
        await RefreshFoldersAsync(made.Select(p => Path.GetDirectoryName(p)!));

        // Select what was made, unless the user has moved on to something else.
        if (SelectedTab != tab || !Locations.Same(tab.CurrentPath, shown) ||
            (tab.SelectedItems.Count > 0 && !ReferenceEquals(tab.SelectedItems, selection))) return;
        // After a long wait the user is busy elsewhere: a name box opening then would catch their typing.
        bool rename = kind == FileChangeKind.Compress && Environment.TickCount64 - started < 5000;
        tab.SelectPaths(made, rename);
    }
}
