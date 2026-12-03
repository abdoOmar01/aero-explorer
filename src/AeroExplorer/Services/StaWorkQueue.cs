using System.Collections.Concurrent;

namespace AeroExplorer.Services;

/// <summary>
/// Background STA threads for shell work (icons, thumbnails). Newest requests run first,
/// so whatever the user scrolled to most recently loads before older, off-screen work.
/// </summary>
public sealed class StaWorkQueue
{
    private readonly ConcurrentStack<Action> _work = new();
    private readonly SemaphoreSlim _signal = new(0);

    public StaWorkQueue(string name, int threadCount)
    {
        for (int i = 0; i < threadCount; i++)
        {
            var thread = new Thread(Run)
            {
                IsBackground = true,
                Name = $"{name} #{i + 1}",
                Priority = ThreadPriority.BelowNormal,
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    public void Enqueue(Action work)
    {
        _work.Push(work);
        _signal.Release();
    }

    /// <summary>Drops pending work (e.g. after leaving a folder).</summary>
    public void Clear() => _work.Clear();

    private void Run()
    {
        while (true)
        {
            _signal.Wait();
            if (!_work.TryPop(out var work)) continue;
            try
            {
                work();
            }
            catch
            {
                // A broken shell extension must not take the loader thread down.
            }
        }
    }
}
