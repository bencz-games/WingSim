using System.Text.Json;
using Microsoft.Xna.Framework;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Particles;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Sdk.Variables;
using WingSim.Simulation;

namespace WingSim.Game;

/// <summary>
/// Decides what the aircraft leaves in the air, from its own state and the shared weather: contrails behind
/// each running engine when the Schmidt–Appleman criterion holds at the aircraft (persistent in
/// ice-supersaturated air), tyre smoke while a main wheel spins up after touchdown (wheel speed below the
/// ground speed with weight on wheels), and the grey puff of an engine lighting up. Positions come from the
/// package (engine thrust points and gear contacts), nothing aircraft-specific is coded here.
/// </summary>
internal sealed class WeatherEffectsDriver
{
    private readonly record struct EngineSpot(int Index, Vec3d Exhaust, VarHandle Running, VarHandle N1, VarHandle N2, VarHandle Ignition);
    private readonly record struct WheelSpot(Vec3d Contact, VarHandle Wow, VarHandle WheelSpeed);

    private readonly EngineSpot[] _engines;
    private readonly WheelSpot[] _wheels;
    private readonly VarHandle _groundSpeed;
    private readonly VariableBus _bus;
    private readonly double[] _nextTrailPoint;
    private double _nextPuff;

    public WeatherEffectsDriver(AircraftEntity aircraft)
    {
        ArgumentNullException.ThrowIfNull(aircraft);
        _bus = aircraft.Instance.Variables;
        var engines = new List<EngineSpot>();
        var wheels = new List<WheelSpot>();
        foreach (var e in aircraft.FlightModel.Document.Components)
        {
            if (!e.TryGetProperty("type", out var type))
                continue;
            if (type.GetString() == "propulsion.turbofan" && e.TryGetProperty("position", out var pos))
            {
                int index = e.TryGetProperty("index", out var ix) ? ix.GetInt32() : engines.Count + 1;
                var p = Vec(pos);
                var dir = e.TryGetProperty("direction", out var d) ? Vec(d) : Vec3d.UnitX;
                string prefix = $"engines.{index}.";
                // The exhaust leaves the nozzle about 3 m behind the thrust point.
                engines.Add(new EngineSpot(index, p - dir.Normalized() * 3.0, Resolve(prefix + "running"), Resolve(prefix + "n1_pct"),
                    Resolve(prefix + "n2_pct"), Resolve(prefix + "ignition")));
            }
            else if (type.GetString() == "gear.strut" && e.TryGetProperty("contact", out var contact) && e.TryGetProperty("variables", out var vars))
            {
                string prefix = vars.GetString() + ".";
                if (prefix.Contains("nose", StringComparison.Ordinal))
                    continue; // the nose wheels touch down gently, after the mains
                wheels.Add(new WheelSpot(Vec(contact), Resolve(prefix + "wow"), Resolve(prefix + "wheel_speed_mps")));
            }
        }
        _engines = [.. engines];
        _wheels = [.. wheels];
        _groundSpeed = Resolve("gear.ground_speed_mps");
        _nextTrailPoint = new double[_engines.Length];
    }

    /// <summary>Contrail state at the aircraft in the last update (HUD, diagnostics).</summary>
    public ContrailState Contrail { get; private set; }

    /// <summary>Emits into <paramref name="trails"/> for this frame (render-space pose, simulation time).</summary>
    public void Update(TrailRenderer trails, in AircraftPose pose, WeatherSnapshot weather, double altitudeMsl, double time)
    {
        ArgumentNullException.ThrowIfNull(trails);
        ArgumentNullException.ThrowIfNull(weather);
        var air = weather.Atmosphere.Sample(altitudeMsl);
        double iceRh = Moisture.IceRelativeHumidity(air.Temperature, air.RelativeHumidity);
        Contrail = Contrails.Evaluate(air.Temperature, air.Pressure, iceRh);

        for (int i = 0; i < _engines.Length; i++)
        {
            var e = _engines[i];
            bool running = Value(e.Running) > 0.5 && Value(e.N1) > 30;
            if (running && Contrail.Kind != ContrailKind.None)
            {
                if (time >= _nextTrailPoint[i])
                {
                    _nextTrailPoint[i] = time + 0.2;
                    // Ice per metre of trail: τ·w ≈ 50 m (Schumann 2012, CoCiP: after the vortex phase a contrail is
                    // ~100 m wide with τ ≈ 0.3–1). The 4 m wide young plume is therefore optically thick (bright white),
                    // and the trail thins as it spreads.
                    float lifetime = Contrail.Kind == ContrailKind.Persistent ? float.PositiveInfinity : (float)Contrail.Lifetime;
                    trails.AddTrailPoint(i, ToRender(pose, e.Exhaust), 12f, 4f, lifetime);
                }
            }
            else
            {
                trails.BreakTrail(i);
            }

            // Start-up: unburnt fuel and oil smoke while the igniters light the engine.
            double n2 = Value(e.N2);
            if (Value(e.Ignition) > 0.5 && n2 is > 12 and < 55 && time >= _nextPuff)
            {
                trails.EmitPuff(ToRender(pose, e.Exhaust), TowardsRender(pose, new Vec3d(-6, 0, 0)), 0.8f, 1.2f, 6f, 1.5f,
                    new Vector3(0.55f, 0.53f, 0.5f), 0.4f);
            }
        }

        // Tyre smoke while a main wheel is dragged up to speed on the runway.
        double gs = Math.Abs(Value(_groundSpeed));
        foreach (var w in _wheels)
        {
            double slip = gs - Math.Abs(Value(w.WheelSpeed));
            if (Value(w.Wow) > 0.5 && gs > 25 && slip > 4 && time >= _nextPuff)
            {
                float strength = (float)Math.Clamp(slip / 30, 0.3, 1.0);
                trails.EmitPuff(ToRender(pose, w.Contact), TowardsRender(pose, new Vec3d(-gs * 0.15, 0, -1)), 0.7f, 2.5f, 3.5f,
                    2.0f * strength, new Vector3(0.9f, 0.9f, 0.88f), 0.3f);
            }
        }
        if (time >= _nextPuff)
            _nextPuff = time + 1.0 / 30;
    }

    private VarHandle Resolve(string name) => _bus.TryResolve(name, out var h) ? h : VarHandle.Invalid;

    private double Value(VarHandle h) => h.IsValid ? _bus[h] : 0;

    private static Vec3d Vec(JsonElement a) => new(a[0].GetDouble(), a[1].GetDouble(), a[2].GetDouble());

    private static Vec3d ToRender(in AircraftPose pose, Vec3d bodyDatum)
    {
        var offset = TowardsRender(pose, bodyDatum - pose.CgDatum);
        return pose.CgRender + new Vec3d(offset.X, offset.Y, offset.Z);
    }

    private static Vector3 TowardsRender(in AircraftPose pose, Vec3d body) =>
        Vector3.TransformNormal(new Vector3((float)body.X, (float)body.Y, (float)body.Z), pose.BodyToRender);
}
