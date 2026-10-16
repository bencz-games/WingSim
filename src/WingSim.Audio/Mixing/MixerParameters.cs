using WingSim.Audio.Dsp;

namespace WingSim.Audio.Mixing;

/// <summary>What the sound model asks of one voice for the coming blocks (written on the main thread).</summary>
public struct VoiceParameters
{
    /// <summary>The sound to play; null = the voice is free.</summary>
    public Sample? Sample { readonly get; set; }

    /// <summary>Changes every time the voice is (re)started: the mixer then restarts it at <see cref="StartPhase"/>.</summary>
    public int Generation { readonly get; set; }

    /// <summary>Whether the voice should sound; false fades it out over one block and frees it.</summary>
    public bool Playing { readonly get; set; }

    /// <summary>Loop the sample (else it ends at its last frame).</summary>
    public bool Loop { readonly get; set; }

    /// <summary>Output bus: 0 = direct (interior sounds), 1 + n = emitter n's path filter.</summary>
    public byte Bus { readonly get; set; }

    /// <summary>Target gain of the left output (everything included: level, distance, pan, directivity).</summary>
    public float GainLeft { readonly get; set; }

    /// <summary>Target gain of the right output.</summary>
    public float GainRight { readonly get; set; }

    /// <summary>Playback rate, source frames per output frame (pitch × Doppler × source rate / output rate).</summary>
    public double Rate { readonly get; set; }

    /// <summary>
    /// Source frame to start from at <see cref="MixerParameters.Time"/> (negative: that many frames of silence first).
    /// The mixer advances it by the rate for the time between that instant and the block where the start happens, so a
    /// start lands on its exact sample whatever the block grid.
    /// </summary>
    public double StartPhase { readonly get; set; }

    /// <summary>Attack ramp of a start, s (0 = one block).</summary>
    public float AttackSeconds { readonly get; set; }
}

/// <summary>Path of an emitter's bus.</summary>
public struct BusParameters
{
    /// <summary>Whether any voice uses the bus (an unused bus is not processed).</summary>
    public bool Active { readonly get; set; }

    /// <summary>Emitter–listener distance, m.</summary>
    public double Distance { readonly get; set; }

    /// <summary>The wall between them when the listener is inside the emitter, else null.</summary>
    public FuselageTransmission? Wall { readonly get; set; }
}

/// <summary>
/// One complete set of mixer parameters, exchanged between the main thread and the audio thread through a lock-free
/// triple buffer (<see cref="Mixer.Publish"/>): the main thread fills every field it uses each frame.
/// </summary>
public sealed class MixerParameters
{
    /// <summary>Voice slots.</summary>
    public VoiceParameters[] Voices { get; } = new VoiceParameters[Mixer.MaxVoices];

    /// <summary>Bus 1 + n per emitter (index 0 unused: the direct bus has no path).</summary>
    public BusParameters[] Buses { get; } = new BusParameters[Mixer.MaxEmitters + 1];

    /// <summary>Simulation time these parameters describe, s.</summary>
    public double Time { get; set; }

    /// <summary>Master gain (settings, pause).</summary>
    public float MasterGain { get; set; } = 1;

    /// <summary>The listener's air (absorption).</summary>
    public AtmosphericAbsorption.Air Air { get; set; } = AtmosphericAbsorption.Air.Reference;
}
