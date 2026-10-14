using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Weather;
using WingSim.Physics.RigidBody;
using WingSim.Simulation.Weather;
using WingSim.World;
using WingSim.World.Terrain;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Bit-identical repetition (research 14, spec A0 §5): the same scenario with the same inputs gives the same state, bit
/// for bit, on the same binary and platform — the base of replay (A7) and of failure debugging. Between x64 and ARM64
/// it is not guaranteed (<c>Math.Sin/Exp/Pow</c> come from each platform's C library).
/// </summary>
public sealed class DeterminismTests(ITestOutputHelper output)
{
    private const double FlightSeconds = 180;

    /// <summary>
    /// Take-off, climb, a 25° bank turn, engine 1 cut at 120 s and relit at 140 s, in moderate Dryden turbulence under a
    /// cumulus layer (cloud turbulence) with a weather transition at 60 s through the <see cref="WeatherDirector"/> at
    /// simulation time; the flexible wing is part of the package. Every input is a function of the step index and the
    /// bus. Hash of the bus and the rigid-body state every second, and the final values bit for bit.
    /// </summary>
    [Fact]
    public void SameFlightTwiceIsBitIdentical()
    {
        using var a = new ScriptedFlight();
        using var b = new ScriptedFlight();
        var hashesA = a.Run(FlightSeconds);
        var hashesB = b.Run(FlightSeconds);
        output.WriteLine($"{hashesA.Count} hashes; final {hashesA[^1]:X16}; {a.Sim["airdata.altitude_msl_m"]:0} m, {a.Sim["airdata.ias_kt"]:0} kt, " +
                         $"heading {a.Sim["attitude.heading_deg"]:0}°, engine 1 N2 {a.Sim["engines.1.n2_pct"]:0.0} %, left wing tip {a.Sim["structure.wing.L.tip_deflection_m"]:0.000} m");
        Assert.True(a.Sim["airdata.altitude_msl_m"] > 300, "the flight must have left the ground");
        Assert.Equal(hashesA, hashesB);
        AssertBitIdentical(a, b);
    }

    /// <summary>
    /// Two aircraft flying the same scenario with their steps interleaved, against one flying alone: catches mutable
    /// static state shared through scripts, components or caches.
    /// </summary>
    [Fact]
    public void InterleavedAircraftDoNotShareState()
    {
        const double seconds = 60;
        using var alone = new ScriptedFlight();
        var reference = alone.Run(seconds);
        using var a = new ScriptedFlight();
        using var b = new ScriptedFlight();
        var hashesA = new List<ulong>();
        var hashesB = new List<ulong>();
        int steps = (int)Math.Round(seconds / SimHarness.Dt);
        for (int i = 0; i < steps; i++)
        {
            a.Step(hashesA);
            b.Step(hashesB);
        }
        Assert.Equal(reference, hashesA);
        Assert.Equal(reference, hashesB);
        AssertBitIdentical(alone, a);
    }

    /// <summary>
    /// Placing an aircraft that has already run (a minute parked at idle) on the ground again, the game's reset, and
    /// flying the scenario against a new aircraft (research 14 A0 §5.2, test 3). The spec's goal is the same trace bit
    /// for bit; today the placement resets the engines' spool and timers and the landing gear (strut, wheels, brakes,
    /// anti-skid, touchdown timers), but not the lag states of the aerodynamic surfaces (separation, α history, device
    /// and downwash lags), the flexible wing's modes, the wind coupling's filters and counters, the mass model's
    /// rebuild point nor the package scripts' actuators (no reset hook): backlog 08 §10. The test pins the gap that
    /// remains so it can only shrink: bit-identical outputs are not required yet, the trace must stay within 0.05 m and
    /// 0.01 kt of the new aircraft through the take-off roll, rotation and climb (measured 0.003 m and &lt; 0.001 kt;
    /// 6.3 m and 0.39 kt before the engines and the gear were reset). Calm air: the weather is a function of
    /// the session's simulation time, which a reset does not rewind (the world goes on).
    /// </summary>
    [Fact]
    public void ReplacingTheAircraftReproducesAFreshFlight()
    {
        const double seconds = 60;
        using var reused = new ScriptedFlight(turbulent: false);
        reused.Sim["controls.parking_brake"] = 1;
        reused.Sim["controls.flaps.lever"] = 0; // the scripts' flap actuator back where a new aircraft has it
        reused.Sim.Run(seconds);
        reused.Restart();
        using var fresh = new ScriptedFlight(turbulent: false);

        var afterPlacement = Differences(fresh, reused);
        output.WriteLine($"After the placement {afterPlacement.Count} of {fresh.Sim.Aircraft.Instance.Variables.Count} variables differ, e.g. " +
                         string.Join("; ", afterPlacement.Take(6)));
        var ignored = new List<ulong>();
        int steps = (int)Math.Round(seconds / SimHarness.Dt), firstDivergence = -1;
        double maxPosition = 0, maxIas = 0;
        for (int i = 0; i < steps; i++)
        {
            fresh.Step(ignored);
            reused.Step(ignored);
            if (firstDivergence < 0 && StateHash(fresh.Sim.Aircraft.State, 0) != StateHash(reused.Sim.Aircraft.State, 0))
                firstDivergence = i;
            maxPosition = Math.Max(maxPosition, (fresh.Sim.Aircraft.State.PositionEcef - reused.Sim.Aircraft.State.PositionEcef).Length);
            maxIas = Math.Max(maxIas, Math.Abs(fresh.Sim["airdata.ias_kt"] - reused.Sim["airdata.ias_kt"]));
        }
        output.WriteLine($"Over {seconds} s (roll, rotation, climb to {fresh.Sim["airdata.altitude_msl_m"]:0} m): the states part at step " +
                         $"{firstDivergence}; largest gap {maxPosition:0.000} m in position, {maxIas:0.000} kt in IAS");
        Assert.True(maxPosition < 0.05, $"position gap {maxPosition:0.000} m");
        Assert.True(maxIas < 0.01, $"airspeed gap {maxIas:0.000} kt");
    }

    private static List<string> Differences(ScriptedFlight a, ScriptedFlight b)
    {
        var bus = a.Sim.Aircraft.Instance.Variables;
        var x = bus.Values;
        var y = b.Sim.Aircraft.Instance.Variables.Values;
        var differing = new List<string>();
        for (int i = 0; i < x.Length; i++)
        {
            if (BitConverter.DoubleToInt64Bits(x[i]) != BitConverter.DoubleToInt64Bits(y[i]))
                differing.Add($"{bus.Variables[i].Name} {x[i]:G9} vs {y[i]:G9}");
        }
        return differing;
    }

    /// <summary>
    /// The deterministic ground mode of <see cref="GlobalWorld"/>: the same query gives the same <c>GroundSample</c>
    /// whether only the coarsest tile or every level is resident (by default the finest resident tile answers, so the
    /// ground depends on how far the background loading got).
    /// </summary>
    [Fact]
    public void GroundQueriesDoNotDependOnTileResidency()
    {
        const double lat = -23.2, lon = -46.7;
        double ground = TerrainFixtures.Hills(lat, lon);
        var low = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(lat, lon, ground + 100));
        var high = Wgs84.GeodeticToEcef(GeodeticPosition.FromDegrees(lat, lon, ground + 5000));
        var source = new TerrainFixtures.Source(TerrainFixtures.Hills);
        TerrainTileCache Cache() => new(source, new TerrainSettings { MinLevel = 4, MaxLevel = 11, WorkerThreads = 0 });

        using var coarseOnly = Cache();
        coarseOnly.LoadBlocking(TileId.FromDegrees(4, lat, lon));
        using var everything = Cache();
        everything.PreloadBlocking(lat, lon, 11);

        // Default mode: the answer depends on residency (the defect this mode removes).
        double defaultCoarse = new GlobalWorld(coarseOnly).Query(low).GroundElevation;
        double defaultFine = new GlobalWorld(everything).Query(low).GroundElevation;
        output.WriteLine($"Default mode: ground {defaultCoarse:0.000} m with the coarsest tile, {defaultFine:0.000} m with every level");
        Assert.NotEqual(defaultCoarse, defaultFine);

        var a = new GlobalWorld(coarseOnly) { DeterministicPhysics = true };
        var b = new GlobalWorld(everything) { DeterministicPhysics = true };
        foreach (var point in new[] { low, high })
        {
            var sa = a.Query(point);
            var sb = b.Query(point);
            output.WriteLine($"Deterministic: {sa.GroundElevation:0.000} / {sb.GroundElevation:0.000} m, {sa.HeightAboveGround:0.000} / {sb.HeightAboveGround:0.000} m above");
            Assert.Equal(sb, sa);
        }
        // Near the ground the physics reads the finest level with data (loaded for it), far above the coarsest.
        Assert.Equal(TerrainFixtures.Hills(lat, lon), a.Query(low).GroundElevation, 0);
        Assert.Equal(coarseOnly.LoadBlocking(TileId.FromDegrees(4, lat, lon))!.SampleSurface(lat, lon, out _, out _), a.Query(high).GroundElevation, 9);
    }

    private static void AssertBitIdentical(ScriptedFlight a, ScriptedFlight b)
    {
        var x = a.Sim.Aircraft.Instance.Variables.Values;
        var y = b.Sim.Aircraft.Instance.Variables.Values;
        Assert.Equal(x.Length, y.Length);
        for (int i = 0; i < x.Length; i++)
            Assert.True(BitConverter.DoubleToInt64Bits(x[i]) == BitConverter.DoubleToInt64Bits(y[i]),
                $"{a.Sim.Aircraft.Instance.Variables.Variables[i].Name}: {x[i]:R} vs {y[i]:R}");
        Assert.Equal(StateHash(a.Sim.Aircraft.State, 0), StateHash(b.Sim.Aircraft.State, 0));
    }

    /// <summary>FNV-1a over the bit patterns, finished with the splitmix64 mixer (no allocation, stable across runs).</summary>
    private static ulong Mix(ulong h, double value)
    {
        h ^= (ulong)BitConverter.DoubleToInt64Bits(value);
        return h * 0x100000001B3UL;
    }

    private static ulong Finish(ulong h)
    {
        h ^= h >> 30;
        h *= 0xBF58476D1CE4E5B9UL;
        h ^= h >> 27;
        h *= 0x94D049BB133111EBUL;
        return h ^ (h >> 31);
    }

    private static ulong StateHash(in RigidBodyState s, ulong h)
    {
        h = Mix(Mix(Mix(h, s.PositionEcef.X), s.PositionEcef.Y), s.PositionEcef.Z);
        h = Mix(Mix(Mix(h, s.VelocityEcef.X), s.VelocityEcef.Y), s.VelocityEcef.Z);
        h = Mix(Mix(Mix(Mix(h, s.BodyToEcef.W), s.BodyToEcef.X), s.BodyToEcef.Y), s.BodyToEcef.Z);
        return Mix(Mix(Mix(h, s.AngularVelocityBody.X), s.AngularVelocityBody.Y), s.AngularVelocityBody.Z);
    }

    /// <summary>A scripted 737 flight in turbulent, changing weather; every input from the step index and the bus.</summary>
    private sealed class ScriptedFlight : IDisposable
    {
        private int _step;
        private double _tVr;
        private WeatherDirector _weather = null!;

        // What the game's reset writes before placing the aircraft (ApplyStartState + ApplyLoad): cockpit controls and the load.
        private readonly List<(int Index, string Name, double Value)> _startInputs = [];

        private readonly bool _turbulent;

        public ScriptedFlight(bool turbulent = true)
        {
            _turbulent = turbulent;
            Sim = new SimHarness();
            var bus = Sim.Aircraft.Instance.Variables;
            var values = bus.Values;
            for (int i = 0; i < values.Length; i++)
            {
                string name = bus.Variables[i].Name;
                if (name.StartsWith("controls.", StringComparison.Ordinal) || name.StartsWith("fuel.", StringComparison.Ordinal)
                    || name.StartsWith("payload.", StringComparison.Ordinal))
                    _startInputs.Add((i, name, values[i]));
            }
            Restart();
        }

        public SimHarness Sim { get; }

        private static WeatherScenario Turbulent() => WeatherScenario.Standard with
        {
            SurfaceTemperatureC = 28,
            DewPointC = 16,
            SurfaceWind = new SurfaceWindSpec(250, 12),
            Turbulence = TurbulenceLevel.Moderate,
            Clouds = [CloudLayerSpec.AtCondensationLevel(CloudType.Cumulus, 4, 5_000)],
        };

        /// <summary>Parks the aircraft on the runway (the game's placement) with a new weather state, and restarts the script.</summary>
        public void Restart()
        {
            _weather = new WeatherDirector(0, Sim.World.Frame, _turbulent ? Turbulent() : WeatherScenario.Standard);
            Sim.Aircraft.FlightModel.Weather = _weather.System;
            foreach (var (_, name, value) in _startInputs)
                Sim[name] = value;
            Sim.Aircraft.PlaceOnGround(Sim.Origin, Math.PI / 2);
            Sim["controls.parking_brake"] = 0;
            Sim["controls.gear.lever"] = 1;
            Sim["controls.flaps.lever"] = 3; // flaps 5, extending during the roll
            Sim["controls.engine.1.fuel_control"] = 1;
            Sim["controls.engine.1.start_switch"] = 1;
            Sim["controls.pitch"] = Sim["controls.roll"] = 0;
            Sim.ResetAutopilot();
            _step = 0;
            _tVr = double.NaN;
        }

        public List<ulong> Run(double seconds)
        {
            var hashes = new List<ulong>();
            int steps = (int)Math.Round(seconds / SimHarness.Dt);
            for (int i = 0; i < steps; i++)
                Step(hashes);
            return hashes;
        }

        /// <summary>One step of the script and the simulation; a hash every 240 steps.</summary>
        public void Step(List<ulong> hashes)
        {
            double t = _step * SimHarness.Dt;
            if (_turbulent && _step == 60 * 240)
                _weather.SetScenario(Turbulent() with { SurfaceWind = new SurfaceWindSpec(310, 20), Turbulence = TurbulenceLevel.Severe }, 30);
            _weather.Update(t);
            Script(t);
            Sim.Aircraft.Step(SimHarness.Dt);
            _step++;
            if (_step % 240 == 0)
            {
                ulong h = 0xCBF29CE484222325UL;
                foreach (double v in Sim.Aircraft.Instance.Variables.Values)
                    h = Mix(h, v);
                hashes.Add(Finish(StateHash(Sim.Aircraft.State, h)));
            }
        }

        private void Script(double t)
        {
            if (double.IsNaN(_tVr))
            {
                Sim["controls.throttle.1"] = Sim["controls.throttle.2"] = 0.97;
                Sim["controls.roll"] = Math.Clamp(-0.05 * Sim["attitude.roll_deg"], -1, 1);
                if (Sim["airdata.ias_kt"] >= 145)
                    _tVr = t;
                return;
            }
            if (t - _tVr < 8)
            {
                Sim.Rotate(Math.Min(15.0, 2.5 * (t - _tVr)));
                return;
            }
            Sim["controls.gear.lever"] = 0;
            Sim.HoldAltitudeAndSpeed(900, 210, maxPitchDeg: 12);
            if (t is >= 90 and < 120)
                Sim["controls.roll"] = Math.Clamp(0.05 * (25 - Sim["attitude.roll_deg"]) - 0.08 * Sim["motion.p_dps"], -1, 1);
            if (t >= 120)
                Sim["controls.engine.1.fuel_control"] = 0;
            if (t >= 140)
            {
                Sim["controls.engine.1.start_switch"] = 3; // FLT: in-flight relight
                Sim["controls.engine.1.fuel_control"] = 1;
            }
        }

        public void Dispose() => Sim.Dispose();
    }
}
