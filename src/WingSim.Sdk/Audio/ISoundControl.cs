using WingSim.Sdk.Scripting;

namespace WingSim.Sdk.Audio;

/// <summary>
/// A script's hold on a sound whose logic is procedural (research 14 E2 §4.1): an aural warning queue, a callout
/// sequence, a sound started by an event the package computes. Like everything else it goes through the bus, so the
/// sound stays a function of simulation state, deterministic and replayable: the package's <c>sounds.json</c> plays the
/// sound on every change of <see cref="PlayVariable"/> (<c>"property": "sound.&lt;name&gt;.play", "onChange": true</c>),
/// stops it on every change of <see cref="StopVariable"/> (<c>"stopProperty"</c>) and may read the parameters in its
/// volume and pitch terms (<c>sound.&lt;name&gt;.param1</c> … <c>param4</c>). Allocation-free.
/// </summary>
public interface ISoundControl
{
    /// <summary>The play counter's name, <c>sound.&lt;name&gt;.play</c>.</summary>
    string PlayVariable { get; }

    /// <summary>The stop counter's name, <c>sound.&lt;name&gt;.stop</c>.</summary>
    string StopVariable { get; }

    /// <summary>Starts the sound (again, from its beginning, if it is a one-shot already playing).</summary>
    void Play();

    /// <summary>Stops the sound.</summary>
    [System.Diagnostics.CodeAnalysis.SuppressMessage("Naming", "CA1716:Identifiers should not match keywords",
        Justification = "Play/Stop/SetParam is the hook named by research 14 E2 §4.1; packages' scripts are C#, where 'Stop' is no keyword (VB's 'Stop' statement is the only clash).")]
    void Stop();

    /// <summary>Sets parameter <paramref name="index"/> (1–4), read by the sound's terms.</summary>
    /// <param name="index">1 to 4.</param>
    /// <param name="value">The value.</param>
    void SetParam(int index, double value);
}

/// <summary>
/// The bus variables of one scripted sound (<see cref="ISoundControl"/>), declared by
/// <see cref="IAircraftContext.DefineSound"/> in <c>OnLoad</c> and owned by the calling script.
/// </summary>
public readonly struct SoundControl : ISoundControl
{
    /// <summary>Number of parameters.</summary>
    public const int Parameters = 4;

    private readonly VarRef _play, _stop, _p1, _p2, _p3, _p4;

    /// <summary>Declares the variables of sound <paramref name="name"/> on the context's bus.</summary>
    /// <param name="context">The script's context.</param>
    /// <param name="name">The sound's name (letters, digits, '_' and '.').</param>
    public SoundControl(IAircraftContext context, string name)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        string prefix = "sound." + name + ".";
        PlayVariable = prefix + "play";
        StopVariable = prefix + "stop";
        _play = context.DefineVar(PlayVariable, "count", 0, "Play requests of a scripted sound (every change starts it)");
        _stop = context.DefineVar(StopVariable, "count", 0, "Stop requests of a scripted sound (every change stops it)");
        _p1 = context.DefineVar(prefix + "param1", "", 0, "Scripted sound parameter 1");
        _p2 = context.DefineVar(prefix + "param2", "", 0, "Scripted sound parameter 2");
        _p3 = context.DefineVar(prefix + "param3", "", 0, "Scripted sound parameter 3");
        _p4 = context.DefineVar(prefix + "param4", "", 0, "Scripted sound parameter 4");
    }

    /// <inheritdoc/>
    public string PlayVariable { get; }

    /// <inheritdoc/>
    public string StopVariable { get; }

    /// <inheritdoc/>
    public void Play() => _play.Value += 1;

    /// <inheritdoc/>
    public void Stop() => _stop.Value += 1;

    /// <inheritdoc/>
    public void SetParam(int index, double value)
    {
        var p = index switch
        {
            1 => _p1,
            2 => _p2,
            3 => _p3,
            4 => _p4,
            _ => throw new ArgumentOutOfRangeException(nameof(index), index, "Parameters are 1 to 4."),
        };
        p.Value = value;
    }
}
