using WingSim.Environment.Atmosphere;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Atmosphere;

/// <summary>
/// The refraction table at the camera (<see cref="RefractionTable"/>, traced through the weather's column), kept off the
/// render thread: only the first table is traced where it is asked for (nothing to show the sky with before it); after
/// that, a new column or a height change of more than 1 % (20 m at least) queues a re-trace on the thread pool and the
/// frame keeps the previous table until the new one is swapped in at the start of a later frame. A trace takes 1–2 ms
/// (more with a new column's profile), a stall the render thread used to pay every 20 m of a climb.
/// </summary>
/// <remarks>
/// One request is in flight at a time; a request made while one runs waits for the next frame after it lands, so a
/// climb re-traces as fast as the pool delivers, never queueing a backlog. The column is immutable
/// (<see cref="AtmosphereColumn"/>), so the worker reads it without a lock; the result is published as one reference.
/// </remarks>
public sealed class RefractionCache : IThreadPoolWorkItem
{
    private Entry? _current;          // render thread only
    private Entry? _ready;            // written by the worker, taken by the render thread
    private int _busy;                // 1 while a request is queued or running
    private AtmosphereColumn? _requestColumn;
    private double _requestHeight;
    // The worker's profile and its column: set once by the first trace, then touched only by the one request in flight
    // (each request is queued after the previous one cleared _busy, which orders their accesses).
    private AtmosphereColumn? _workerColumn;
    private AtmosphericRefraction? _workerAir;
    private int _synchronousBuilds, _backgroundBuilds;

    /// <summary>Tables traced on the calling (render) thread: 1 after the first request, and it stays 1.</summary>
    public int SynchronousBuilds => Volatile.Read(ref _synchronousBuilds);

    /// <summary>Tables traced on the thread pool.</summary>
    public int BackgroundBuilds => Volatile.Read(ref _backgroundBuilds);

    /// <summary>True while a re-trace is queued or running.</summary>
    public bool Pending => Volatile.Read(ref _busy) != 0;

    /// <summary>The table last handed out by <see cref="At"/>; null before the first request.</summary>
    public RefractionTable? Current => _current?.Table;

    /// <summary>
    /// The table for an observer at <paramref name="altitudeMsl"/> in <paramref name="column"/>: the newest one traced,
    /// which may still be for the previous column or height while its replacement is being traced. Call from the render
    /// thread only, once per frame.
    /// </summary>
    public RefractionTable At(AtmosphereColumn column, double altitudeMsl)
    {
        ArgumentNullException.ThrowIfNull(column);
        if (_current is null)
        {
            // Nothing to draw the sky with yet: the first table is traced here, once.
            var air = AtmosphericRefraction.FromColumn(column);
            _current = new Entry(column, new RefractionTable(air, altitudeMsl));
            Interlocked.Increment(ref _synchronousBuilds);
            _workerColumn = column;   // handed to the worker: queueing it publishes these
            _workerAir = air;
            return _current.Table;
        }

        // Read the flag before the result: the worker publishes the result first, so an idle worker's result is seen.
        bool idle = Volatile.Read(ref _busy) == 0;
        var ready = Interlocked.Exchange(ref _ready, null);
        if (ready is not null)
            _current = ready;
        if (idle && Stale(_current, column, altitudeMsl))
        {
            _requestColumn = column;
            _requestHeight = altitudeMsl;
            Volatile.Write(ref _busy, 1);
            ThreadPool.UnsafeQueueUserWorkItem(this, preferLocal: false);
        }
        return _current.Table;
    }

    /// <summary>Waits until no re-trace is queued or running (tests, shutdown); true when idle within the time.</summary>
    public bool WaitIdle(TimeSpan timeout)
    {
        var spin = new SpinWait();
        var deadline = DateTime.UtcNow + timeout;
        while (Pending)
        {
            if (DateTime.UtcNow > deadline)
                return false;
            spin.SpinOnce(sleep1Threshold: 10);
        }
        return true;
    }

    // Re-traced when the column changes or the height by more than 1 % (20 m at least).
    private static bool Stale(Entry entry, AtmosphereColumn column, double altitudeMsl) =>
        !ReferenceEquals(entry.Column, column)
        || Math.Abs(entry.Table.ObserverHeight - altitudeMsl) > Math.Max(20, 0.01 * Math.Abs(altitudeMsl));

    /// <summary>The worker: traces the requested table (and the column's profile when it is new) and publishes it.</summary>
    void IThreadPoolWorkItem.Execute()
    {
        var column = _requestColumn!;
        double height = _requestHeight;
        if (_workerAir is null || !ReferenceEquals(_workerColumn, column))
        {
            _workerAir = AtmosphericRefraction.FromColumn(column);
            _workerColumn = column;
        }
        var entry = new Entry(column, new RefractionTable(_workerAir, height));
        Interlocked.Increment(ref _backgroundBuilds);
        Volatile.Write(ref _ready, entry);
        Volatile.Write(ref _busy, 0);
    }

    private sealed record Entry(AtmosphereColumn Column, RefractionTable Table);
}
