using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace WingSim.Game;

/// <summary>
/// GPU work posted by loader threads and run on the main (GL) thread between frames under a time budget, so
/// a background load uploads many textures and buffers per frame while the window keeps rendering. MonoGame
/// would otherwise marshal each GL call separately, one per frame.
/// </summary>
internal sealed class MainThreadWork
{
    private sealed class Item(Action work)
    {
        public Action Work { get; } = work;
        public ManualResetEventSlim Done { get; } = new(false);
        public ExceptionDispatchInfo? Error { get; set; }
    }

    private readonly ConcurrentQueue<Item> _queue = new();
    private readonly int _mainThread = System.Environment.CurrentManagedThreadId;
    private readonly Stopwatch _watch = new();

    /// <summary>Runs <paramref name="work"/> on the main thread and waits for it (inline when already there).</summary>
    public void Run(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        if (System.Environment.CurrentManagedThreadId == _mainThread)
        {
            work();
            return;
        }
        var item = new Item(work);
        _queue.Enqueue(item);
        item.Done.Wait();
        item.Done.Dispose();
        item.Error?.Throw();
    }

    /// <summary>Runs queued work for up to <paramref name="budgetMs"/> (at least one item). Main thread only.</summary>
    public void Process(double budgetMs)
    {
        if (_queue.IsEmpty)
            return;
        _watch.Restart();
        while (_queue.TryDequeue(out var item))
        {
            try
            {
                item.Work();
            }
            // The exception belongs to the loader that posted the work: it is rethrown there.
            catch (Exception ex)
            {
                item.Error = ExceptionDispatchInfo.Capture(ex);
            }
            item.Done.Set();
            if (_watch.Elapsed.TotalMilliseconds >= budgetMs)
                break;
        }
    }
}
