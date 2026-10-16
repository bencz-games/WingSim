using WingSim.Audio.Document;
using WingSim.Audio.Mixing;
using WingSim.Audio.Model;
using WingSim.Packages;
using WingSim.Sdk.Variables;

namespace WingSim.Engine.Audio;

/// <summary>
/// The sounds of one loaded aircraft (research 14 E2): its package's sound files merged (<see cref="SoundSet"/>),
/// compiled on its frozen bus (<see cref="SoundEmitter"/>) with its own decoded samples (<see cref="SampleBank"/>,
/// decoding on a background thread). Built on the loader thread with the rest of the aircraft, swapped and disposed
/// with it; nothing here knows any aircraft.
/// </summary>
public sealed class AircraftSounds : IDisposable
{
    private AircraftSounds(SampleBank bank, SoundEmitter emitter)
    {
        Bank = bank;
        Emitter = emitter;
    }

    /// <summary>The decoded samples.</summary>
    public SampleBank Bank { get; }

    /// <summary>The compiled sounds.</summary>
    public SoundEmitter Emitter { get; }

    /// <summary>Loads a package's sounds; null when it declares none.</summary>
    /// <param name="package">The package.</param>
    /// <param name="bus">Its frozen bus.</param>
    /// <param name="log">Where the sounds left out (and why) are reported.</param>
    /// <returns>The sounds, or null.</returns>
    public static AircraftSounds? Load(AircraftPackage package, VariableBus bus, Action<string> log)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentNullException.ThrowIfNull(log);
        if (package.SoundFiles.Count == 0)
            return null;
        var set = SoundSet.Load(package.Directory, package.SoundFiles);
        var bank = new SampleBank(log);
        var emitter = new SoundEmitter(set, bus, bank, package.FlightDeck);
        log($"AUDIO {package.Id}: {emitter.Count} sounds compiled from {package.SoundFiles.Count} file(s), {bank.Count} signals"
            + (emitter.Diagnostics.Count > 0 ? $", {emitter.Diagnostics.Count} left out" : ""));
        foreach (string d in emitter.Diagnostics)
            log("AUDIO   " + d);
        return new AircraftSounds(bank, emitter);
    }

    /// <summary>Waits for the decodes in flight and releases the bank.</summary>
    public void Dispose() => Bank.Dispose();
}
