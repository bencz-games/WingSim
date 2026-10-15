using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace WingSim.Core.Diagnostics;

/// <summary>
/// Where the time of one load goes (research 14 P1 §4): the phases of an aircraft load and of a session start (package
/// files, systems graph, script compilation, model and textures, GPU upload, world, placement, the first frames), each
/// timed where it runs. The profile is ambient: the host sets <see cref="Current"/> before a load and every layer below
/// times its own phase with <see cref="Measure"/>, without the profile travelling through their signatures; the value
/// flows with the execution context into tasks and parallel loops, so phases that run on worker threads are counted.
/// Work handed to another thread through a queue (the GPU uploads on the main thread) is timed by whoever queues it, with
/// <see cref="In"/>. Loads are rare and short: the profile is thread-safe with a lock, never on a per-frame path.
/// </summary>
public sealed class LoadProfile
{
    private static readonly AsyncLocal<LoadProfile?> CurrentProfile = new();

    private readonly long _start = Stopwatch.GetTimestamp();
    private readonly object _lock = new();
    private readonly List<string> _order = [];
    private readonly Dictionary<string, Totals> _phases = new(StringComparer.Ordinal);
    private readonly List<(string Name, TimeSpan At)> _marks = [];

    private sealed class Totals
    {
        public int Count;
        public TimeSpan Sum;
        public TimeSpan First = TimeSpan.MaxValue;
        public TimeSpan Last;
    }

    /// <summary>A profile titled <paramref name="title"/> (what is loading); its clock starts now.</summary>
    public LoadProfile(string title) => Title = title;

    /// <summary>What this profile times, e.g. "a320-214, runway start".</summary>
    public string Title { get; }

    /// <summary>Time since the profile started.</summary>
    public TimeSpan Elapsed => Stopwatch.GetElapsedTime(_start);

    /// <summary>The profile of the load running on this execution context, or null (no load is being profiled).</summary>
    public static LoadProfile? Current
    {
        get => CurrentProfile.Value;
        set => CurrentProfile.Value = value;
    }

    /// <summary>Times <paramref name="phase"/> on <see cref="Current"/> until the scope is disposed (nothing without one).</summary>
    public static Scope Measure(string phase) => Current is { } p ? p.In(phase) : default;

    /// <summary>Times <paramref name="phase"/> on this profile until the scope is disposed.</summary>
    public Scope In(string phase) => new(this, phase, Stopwatch.GetTimestamp());

    /// <summary>A point in time of the load (e.g. "first interactive frame"), shown under the table.</summary>
    public void Mark(string name)
    {
        var at = Elapsed;
        lock (_lock)
            _marks.Add((name, at));
    }

    /// <summary>Adds one occurrence of a phase that started at <paramref name="start"/> (profile time) and lasted <paramref name="duration"/>.</summary>
    public void Record(string phase, TimeSpan start, TimeSpan duration)
    {
        lock (_lock)
        {
            if (!_phases.TryGetValue(phase, out var t))
            {
                _phases[phase] = t = new Totals();
                _order.Add(phase);
            }
            t.Count++;
            t.Sum += duration;
            if (start < t.First)
                t.First = start;
            if (start + duration > t.Last)
                t.Last = start + duration;
        }
    }

    /// <summary>One phase's totals: occurrences, summed time (over every thread) and its wall window from the first start to the last end.</summary>
    /// <param name="Name">The phase.</param>
    /// <param name="Count">How many times it ran.</param>
    /// <param name="Total">Summed duration over its occurrences (parallel work counts each thread).</param>
    /// <param name="From">Profile time of its first start.</param>
    /// <param name="To">Profile time of its last end.</param>
    public readonly record struct Phase(string Name, int Count, TimeSpan Total, TimeSpan From, TimeSpan To);

    /// <summary>The phases in the order they first started.</summary>
    public IReadOnlyList<Phase> Phases
    {
        get
        {
            lock (_lock)
                return _order.Select(n => (Name: n, T: _phases[n])).Select(x => new Phase(x.Name, x.T.Count, x.T.Sum, x.T.First, x.T.Last)).ToList();
        }
    }

    /// <summary>The marks in the order they were set.</summary>
    public IReadOnlyList<(string Name, TimeSpan At)> Marks
    {
        get
        {
            lock (_lock)
                return [.. _marks];
        }
    }

    /// <summary>The profile as one console table: phase, count, summed time, wall window, then the marks.</summary>
    public string FormatTable()
    {
        var phases = Phases;
        int width = Math.Max(24, phases.Count == 0 ? 0 : phases.Max(p => p.Name.Length));
        var sb = new StringBuilder();
        var ci = CultureInfo.InvariantCulture;
        sb.Append(ci, $"LOAD PROFILE {Title}").AppendLine();
        sb.Append(ci, $"  {"phase".PadRight(width)}  {"n",4}  {"time s",8}  {"from s",7}  {"to s",7}").AppendLine();
        foreach (var p in phases)
            sb.Append(ci, $"  {p.Name.PadRight(width)}  {p.Count,4}  {p.Total.TotalSeconds,8:0.000}  {p.From.TotalSeconds,7:0.000}  {p.To.TotalSeconds,7:0.000}").AppendLine();
        foreach (var (name, at) in Marks)
            sb.Append(ci, $"  {("@ " + name).PadRight(width)}  {"",4}  {"",8}  {at.TotalSeconds,7:0.000}").AppendLine();
        sb.Append("  (time: summed over threads; from/to: wall window since the load started)");
        return sb.ToString();
    }

    /// <summary>A running phase: records its duration on the profile when disposed (a default scope records nothing).</summary>
    public readonly struct Scope : IDisposable
    {
        private readonly LoadProfile? _profile;
        private readonly string? _phase;
        private readonly long _start;

        internal Scope(LoadProfile profile, string phase, long start)
        {
            _profile = profile;
            _phase = phase;
            _start = start;
        }

        /// <summary>Ends the phase.</summary>
        public void Dispose()
        {
            if (_profile is null || _phase is null)
                return;
            var duration = Stopwatch.GetElapsedTime(_start);
            _profile.Record(_phase, Stopwatch.GetElapsedTime(_profile._start, _start), duration);
        }
    }
}
