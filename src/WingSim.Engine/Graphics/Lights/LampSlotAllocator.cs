namespace WingSim.Engine.Graphics.Lights;

/// <summary>
/// Ranges of slots in the lamps' occlusion history (<see cref="LampVisibility"/>): first fit over a sorted free list, freed
/// ranges merged with their neighbours. An airport claims one range for its lights when it is first drawn and returns it
/// when it is unloaded, so each light keeps its slot (and its history) for as long as its airport stays loaded.
/// Not per frame; allocates only when the free list changes shape.
/// </summary>
public sealed class LampSlotAllocator
{
    private readonly List<(int Start, int Count)> _free = [];

    /// <summary>A pool whose slots start at <paramref name="first"/> (the ones below are reserved).</summary>
    public LampSlotAllocator(int first)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(first);
        _free.Add((first, int.MaxValue - first));
    }

    /// <summary>One past the highest slot claimed so far (the atlas must hold this many).</summary>
    public int End { get; private set; }

    /// <summary>Free ranges, sorted by start (for the tests).</summary>
    public IReadOnlyList<(int Start, int Count)> Free => _free;

    /// <summary>Claims <paramref name="count"/> consecutive slots and returns the first.</summary>
    public int Allocate(int count)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        for (int i = 0; i < _free.Count; i++)
        {
            var (start, length) = _free[i];
            if (length < count)
                continue;
            if (length == count)
                _free.RemoveAt(i);
            else
                _free[i] = (start + count, length - count);
            End = Math.Max(End, start + count);
            return start;
        }
        throw new InvalidOperationException($"No {count} free lamp slots.");
    }

    /// <summary>Returns a range claimed by <see cref="Allocate"/>.</summary>
    public void Release(int start, int count)
    {
        if (count <= 0)
            return;
        int i = 0;
        while (i < _free.Count && _free[i].Start < start)
            i++;
        if ((i < _free.Count && start + count > _free[i].Start) || (i > 0 && _free[i - 1].Start + _free[i - 1].Count > start))
            throw new InvalidOperationException($"Lamp slots {start}–{start + count - 1} are not claimed.");
        _free.Insert(i, (start, count));
        if (i + 1 < _free.Count && start + count == _free[i + 1].Start)
        {
            _free[i] = (start, count + _free[i + 1].Count);
            _free.RemoveAt(i + 1);
        }
        if (i > 0 && _free[i - 1].Start + _free[i - 1].Count == start)
        {
            _free[i - 1] = (_free[i - 1].Start, _free[i - 1].Count + _free[i].Count);
            _free.RemoveAt(i);
        }
    }
}
