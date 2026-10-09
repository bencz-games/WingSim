using WingSim.Aircraft.FlightModel;
using WingSim.Aircraft.Packages;
using WingSim.Aircraft.Propulsion;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Physics.Contact;
using WingSim.Physics.RigidBody;

namespace WingSim.Simulation;

/// <summary>
/// A flying (or rolling) aircraft: package runtime (variables + scripts), flight model and rigid-body
/// state. One fixed step = scripts → flight model environment → RK4 integration → outputs.
/// </summary>
public sealed class AircraftEntity : IDisposable
{
    private double _time;

    private AircraftEntity(AircraftInstance instance, AircraftFlightModel flightModel)
    {
        Instance = instance;
        FlightModel = flightModel;
    }

    public AircraftInstance Instance { get; }
    public AircraftFlightModel FlightModel { get; }
    public AircraftPackage Package => Instance.Package;

    public RigidBodyState State { get; private set; }
    public RigidBodyState PreviousState { get; private set; }

    public static AircraftEntity Create(AircraftPackage package, IGroundProvider ground, AtmosphereModel atmosphere,
        WindModel wind, Action<string>? log = null)
    {
        if (package.Manifest.FlightModel is not { } fmFile)
            throw new PackageException($"{package.Id}: package.json has no flightModel.");
        var fm = AircraftFlightModel.Load(Path.Combine(package.Directory, fmFile));
        fm.Ground = ground;
        fm.Atmosphere = atmosphere;
        fm.Wind = wind;
        var instance = AircraftInstance.Create(package, log, fm.Bind);
        return new AircraftEntity(instance, fm);
    }

    /// <summary>One fixed simulation step.</summary>
    public void Step(double dt)
    {
        Instance.Simulate(dt);
        var s = State;
        FlightModel.BeginStep(s, _time, dt);
        PreviousState = s;
        State = RigidBodyIntegrator.Step(s, FlightModel.Mass.Properties, FlightModel, _time, dt);
        _time += dt;
        FlightModel.EndStep(State, dt);
    }

    public void Frame(double dt) => Instance.Frame(dt);

    /// <summary>Teleports the aircraft. Velocity is given in body axes relative to the ground.</summary>
    public void SetState(RigidBodyState state)
    {
        State = state;
        PreviousState = state;
    }

    /// <summary>
    /// Parks the aircraft on the ground at <paramref name="position"/> (height ignored) and lets the
    /// struts settle so the first rendered frame is already in static equilibrium.
    /// </summary>
    public void PlaceOnGround(GeodeticPosition position, double headingRad, double settleSeconds = 6.0)
    {
        var v = Instance.Variables;
        v["controls.gear.lever"] = 1;
        double parking = v.TryResolve("controls.parking_brake", out var pb) ? v[pb] : 0;
        if (pb.IsValid) v[pb] = 1;

        // Start with the CG at the height that puts the extended gear just on the ground.
        double gearDepth = FlightModel.Document.Components.Count > 0 ? LowestGearBelowCg() : 3.0;
        var ground = FlightModel.Ground.Query(Wgs84.GeodeticToEcef(position with { Height = 0 }));
        var start = position with { Height = ground.GroundElevation + gearDepth + 0.05 };
        SetState(RigidBodyState.FromGeodetic(start, 0, 0, headingRad, Vec3d.Zero));

        const double dt = 1.0 / 240.0;
        for (int i = 0; i < (int)(settleSeconds / dt); i++)
            Step(dt);
        var settled = State;
        SetState(settled with { VelocityEcef = Vec3d.Zero, AngularVelocityBody = settled.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef) });
        if (pb.IsValid) v[pb] = parking;
    }

    /// <summary>Starts in flight, wings level, engines at <paramref name="n1"/> % N1.</summary>
    public void PlaceInAir(GeodeticPosition position, double headingRad, double trueAirspeed, double pitchRad, double n1)
    {
        var v = Instance.Variables;
        v["controls.gear.lever"] = 0;
        if (v.TryResolve("gear.position", out var gp)) v[gp] = 0;
        foreach (var engine in FlightModel.Components.OfType<TurbofanComponent>())
            engine.SetN1(n1);
        double alpha = pitchRad;
        var velocityBody = new Vec3d(trueAirspeed * Math.Cos(alpha), 0, trueAirspeed * Math.Sin(alpha));
        SetState(RigidBodyState.FromGeodetic(position, 0, pitchRad, headingRad, velocityBody));
    }

    private double LowestGearBelowCg()
    {
        double cgZ = FlightModel.Mass.Cg.Z;
        double deepest = 0;
        foreach (var e in FlightModel.Document.Components)
        {
            if (e.TryGetProperty("type", out var t) && t.GetString() == "gear.strut" && e.TryGetProperty("contact", out var c))
                deepest = Math.Max(deepest, c[2].GetDouble() - cgZ);
        }
        return deepest;
    }

    public void Dispose() => Instance.Dispose();
}
