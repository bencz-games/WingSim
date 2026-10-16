using WingSim.Audio.Codecs;

namespace WingSim.Audio.Mixing;

/// <summary>
/// The decoded sounds of a session, by file. Files are registered at load; each is decoded once, on a background
/// thread (one at a time, so a package load never competes with the frame for more than one core), either up front
/// (<see cref="Preload"/>) or on first use (a cabin sound when the listener first walks into the cabin). Until a sound
/// is ready its voices stay silent.
/// </summary>
public sealed class SampleBank : IDisposable
{
    private readonly List<string> _paths = [];
    private readonly Dictionary<string, int> _index = new(StringComparer.Ordinal);
    private Sample?[] _samples = [];
    private int[] _state = []; // 0 unloaded, 1 queued, 2 ready, 3 failed
    private readonly SemaphoreSlim _decoder = new(1, 1);
    private readonly Action<string>? _log;
    private long _bytes;

    /// <summary>Creates an empty bank.</summary>
    /// <param name="log">Where load failures are reported.</param>
    public SampleBank(Action<string>? log = null) => _log = log;

    /// <summary>Registered files.</summary>
    public int Count => _paths.Count;

    /// <summary>Bytes of decoded audio held.</summary>
    public long ResidentBytes => Interlocked.Read(ref _bytes);

    /// <summary>Registers a file (FLAC or WAV); the same path returns the same slot.</summary>
    /// <param name="path">Full path.</param>
    /// <returns>The slot.</returns>
    public int Register(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (_index.TryGetValue(path, out int slot))
            return slot;
        slot = _paths.Count;
        _paths.Add(path);
        _index.Add(path, slot);
        Array.Resize(ref _samples, _paths.Count);
        Array.Resize(ref _state, _paths.Count);
        return slot;
    }

    /// <summary>Path of a slot.</summary>
    /// <param name="slot">Slot.</param>
    /// <returns>The path.</returns>
    public string PathOf(int slot) => _paths[slot];

    /// <summary>The sound if decoded, else null (and its decoding is queued). Allocation-free once queued.</summary>
    /// <param name="slot">Slot.</param>
    /// <returns>The sample or null.</returns>
    public Sample? Get(int slot)
    {
        var s = Volatile.Read(ref _samples[slot]);
        if (s is null && Volatile.Read(ref _state[slot]) == 0)
            Preload(slot);
        return s;
    }

    /// <summary>Queues the decoding of a slot (no effect when queued or done).</summary>
    /// <param name="slot">Slot.</param>
    public void Preload(int slot)
    {
        if (Interlocked.CompareExchange(ref _state[slot], 1, 0) != 0)
            return;
        _ = Task.Run(async () =>
        {
            await _decoder.WaitAsync().ConfigureAwait(false);
            try
            {
                Publish(slot, Decode(_paths[slot]));
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
            {
                Volatile.Write(ref _state[slot], 3);
                _log?.Invoke($"AUDIO cannot load {_paths[slot]}: {ex.Message}");
            }
            finally
            {
                _decoder.Release();
            }
        });
    }

    /// <summary>Decodes a slot on the calling thread (offline renders and tests: deterministic, no waiting).</summary>
    /// <param name="slot">Slot.</param>
    public void LoadNow(int slot)
    {
        if (Volatile.Read(ref _samples[slot]) is not null)
            return;
        Publish(slot, Decode(_paths[slot]));
    }

    /// <summary>
    /// Makes a decoded sound the slot's, unless another decode got there first: a slot's sample never changes once
    /// published (a voice restarts when its sample object changes, so a second, equal decode replacing the first —
    /// a queued background decode finishing after <see cref="LoadNow"/> — would restart it at a time that depends on
    /// thread scheduling).
    /// </summary>
    private void Publish(int slot, Sample sample)
    {
        if (Interlocked.CompareExchange(ref _samples[slot], sample, null) is null)
            Interlocked.Add(ref _bytes, sample.Bytes);
        Volatile.Write(ref _state[slot], 2);
    }

    /// <summary>Puts an in-memory sound in a new slot (tests, generated sounds).</summary>
    /// <param name="name">Unique name.</param>
    /// <param name="sample">The sound.</param>
    /// <returns>The slot.</returns>
    public int Add(string name, Sample sample) => Add(name, () => sample);

    /// <summary>
    /// Puts a generated sound in a slot, producing it only when the name is new (several emitters of one package share
    /// their generated signals).
    /// </summary>
    /// <param name="name">Unique name.</param>
    /// <param name="produce">Makes the sound.</param>
    /// <returns>The slot.</returns>
    public int Add(string name, Func<Sample> produce)
    {
        ArgumentNullException.ThrowIfNull(produce);
        int slot = Register(name);
        if (_samples[slot] is not null)
            return slot; // the same signal of another emitter of the package: shared
        var sample = produce();
        _samples[slot] = sample;
        _state[slot] = 2;
        _bytes += sample.Bytes;
        return slot;
    }

    /// <summary>Waits until every queued decode has finished (offline renders).</summary>
    /// <param name="timeout">Longest wait.</param>
    /// <returns>Whether all queued slots are done.</returns>
    public bool WaitForQueued(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            bool busy = false;
            for (int i = 0; i < _state.Length; i++)
                busy |= Volatile.Read(ref _state[i]) == 1;
            if (!busy)
                return true;
            Thread.Sleep(5);
        }
        return false;
    }

    /// <summary>Releases the decoder's semaphore (queued decodes finish first).</summary>
    public void Dispose()
    {
        WaitForQueued(TimeSpan.FromSeconds(30));
        _decoder.Dispose();
    }

    /// <summary>Decodes a file by its extension.</summary>
    /// <param name="path">FLAC or WAV file.</param>
    /// <returns>The sample.</returns>
    public static Sample Decode(string path)
    {
        var pcm = path.EndsWith(".flac", StringComparison.OrdinalIgnoreCase) ? FlacDecoder.Read(path) : WavFile.Read(path);
        return new Sample(Path.GetFileName(path), pcm);
    }
}
