# WingSim.Audio

**WingSim's audio engine without MonoGame** (research 14 E2): the package sound format (`sounds/*.json`), the sound
model that turns the variable bus into sources, the propagation from each source to the listener (retarded time,
Doppler, spreading, ISO 9613-1 air absorption, ground reflection, the airframe wall), the allocation-free software mixer,
the WAV/FLAC codecs, the synthesised signals and the acoustic analysis the tests use (third-octave bands, EPNL). The
device output lives in the Engine (`Engine/Audio`), so everything here runs in the tests and offline.

## Main types

| Type | File | Role |
|---|---|---|
| `SoundDocument`, `SoundDefinition`, `SoundTerm`, `SoundCone`, `SoundPatch`, `FuselageSpec`, `OpeningSpec`, `ListenerVolume`, `GeneratorSpec`, `SoundJson` | `Document/SoundDocument.cs` | One sounds file (`wingsim.sounds/1`): sounds with FlightGear's semantics (`when`, modes `once`/`loop`/`inTransit`/`repeat`, `delaySeconds`, volume and pitch products of terms, `db` terms, position, axis, cone or a named directivity, reference and maximum distance, space, category, priority), WingSim's additions (a `stopProperty`, events at a `rate`, Poisson or even, levels `levelDb` in dB re 20 µPa at the reference distance), the airframe wall (`fuselage`: surface mass, lining, cavity, openings, leakage), the listener volumes (cockpit, cabin), the synthesised signals (`generators`), patches and disables. |
| `SoundSet` | `Document/SoundSet.cs` | A package's files merged in order (later names replace earlier, `disable`, `patches`); which space a listener point is in. |
| `SoundEmitter` | `Model/SoundEmitter.cs` | The sounds of one aircraft, evaluated where they are made: SimGear `SGXmlSound::update` on the bus plus WingSim's additions; the bus-driven `sound.<name>.play/stop/param1–4` of `Sdk/Audio/ISoundControl`; a ~20 s history of the exterior sounds with the pose, for the retarded time. Compilation allocates, `Update` does not. |
| `SoundScene`, `ListenerState`, `EmitterPose`, `PropagationAir` | `Model/SoundScene.cs`, `Model/SceneState.cs` | What the listener hears: retarded time, spreading, directivity, exact Doppler with its rate, pan, space rules (interior sounds only inside; exterior sounds through the wall), ground reflection outside, categories, the voice pool by priority × level. Writes the mixer's parameters once per frame. |
| `Mixer`, `MixerParameters`, `VoiceParameters`, `BusParameters`, `MasterDynamics` | `Mixing/` | The software mixer: Hermite resampling at any rate, rate slope, linear gain ramps, one bus per emitter with its path filter, the master compressor and soft limiter for playback (off for measurement). |
| `BusFilter` (internal) | `Dsp/BusFilter.cs` | An emitter bus's path filter: the absorption FIR (overlap-save FFT, both channels in one transform), the wall's IIR part and the ground term. |
| `AtmosphericAbsorption` | `Dsp/AtmosphericAbsorption.cs` | ISO 9613-1 pure-tone absorption (verified against its table). |
| `GroundReflection` | `Dsp/GroundReflection.cs` | Image source over an impedance plane (Delany–Bazley, ISO 9613-2 flow resistivities): the reflected path's delay and reflection coefficient per band. |
| `FuselageTransmission` | `Dsp/FuselageTransmission.cs` | Transmission loss of the airframe wall: mass law with Sharp's split, double wall (skin + lining) with its mass–air–mass resonance, openings and leakage in energy. |
| `SignalGenerator` | `Dsp/SignalGenerator.cs` | Synthesised signals the package declares: coloured noise with a band shape, tones and harmonics, shaft orders (buzzsaw), impulses, bursts; looped seamlessly, with the pitch correction the sound's pitch curve expects. |
| `ThirdOctave` | `Dsp/ThirdOctave.cs` | IEC 61260 third-octave band levels of a signal (analysis). |
| `Loudness` | `Analysis/Loudness.cs` | ITU-R BS.1770-4 loudness (K-weighting, 400 ms blocks, gates): the playback calibration's measure, verified against EBU Tech 3341. |
| `WindowMeter` | `Analysis/WindowMeter.cs` | 100 ms windows of a block stream: A-weighted level, spectral centroid, the strongest tone in a band, the largest 10 ms level step (the camera sweeps of `--audio-capture`). |
| `Epnl` | `Analysis/Epnl.cs` | Effective perceived noise level (ICAO Annex 16 Vol. I App. 2, 14 CFR 36 App. A): noy tables, PNL, tone correction, duration. |
| `Sample`, `SampleBank` | `Mixing/Sample.cs`, `Mixing/SampleBank.cs` | Decoded 16-bit sounds; decoded once on a background thread, shared by name (a generator's signal is built once for both engines). |
| `OfflineRecorder` | `Mixing/OfflineRecorder.cs` | Renders the mixer on the simulation clock into a 32-bit float WAV (the game's `--audio-capture`, the tests). |
| `WavFile`, `FlacDecoder`, `FlacEncoder`, `AudioFormat`, `PcmData` | `Codecs/`, `AudioFormat.cs` | 48 kHz stereo output format, WAV read/write, FLAC (the imported FlightGear sounds are stored as FLAC). |

## Data flow of a frame

`SoundEmitter.Update` (bus → per-sound gain, pitch, play state; history) → `SoundScene.Update(listener)` (propagation,
voices; in playback the presentation gain `PlaybackGainDb`) → `MixerParameters` → `Mixer.Render` on the audio thread (`Engine/Audio/AudioOutput`) or on the simulation clock
(`OfflineRecorder`).

## Dependencies

`WingSim.Core`, `WingSim.Sdk` (the bus, `ISoundControl`), `WingSim.Systems` (the expression bytecode of the volume and
pitch terms), `WingSim.Packages` (the package's `sounds` list). No MonoGame. Referenced by `WingSim.Engine`,
`tools/fgimport` (the sound importer writes this format) and the tests.

## Where to start reading

`Model/SoundEmitter.cs`, then `Model/SoundScene.cs` and `Mixing/Mixer.cs`. Format: `docs/AIRCRAFT_PACKAGES.md` "Sound".
Tests: `tests/WingSim.Tests/Audio/`. Specification: `docs/research/14-specs/E2-audio.md`.
