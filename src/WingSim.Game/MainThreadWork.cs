using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace WingSim.Game;

/// <summary>
/// GPU work posted by loader threads and run on the main (render) thread between frames under a time budget, so
/// a background load uploads many textures and buffers per frame while the window keeps rendering. The runtime records
/// every GPU call into the frame's command buffer, which only the render thread touches (the fork's off-thread storage
/// uploads excepted); MonoGame would otherwise marshal each call onto it separately.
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

    /// <summary>Queues <paramref name="work"/> for the main thread without waiting (disposals from worker threads).</summary>
    public void Post(Action work)
    {
        ArgumentNullException.ThrowIfNull(work);
        _queue.Enqueue(new Item(work));
    }

    /// <summary>Runs queued work for up to <paramref name="budgetMs"/> (at least one item); returns the items run. Main thread only.</summary>
    public int Process(double budgetMs)
    {
        if (_queue.IsEmpty)
            return 0;
        int count = 0;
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
            count++;
            if (_watch.Elapsed.TotalMilliseconds >= budgetMs)
                break;
        }
        return count;
    }
}
