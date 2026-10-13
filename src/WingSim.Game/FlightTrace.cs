using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Simulation;

namespace WingSim.Game;

/// <summary>
/// One-line flight state for <c>--trace</c>: where the aircraft is relative to its start (along and across the start
/// heading, m), its heading change and the main air data and controls. Automation only.
/// </summary>
internal sealed class FlightTrace
{
    private readonly AircraftEntity _aircraft;
    private readonly LocalTangentFrame _frame;
    private readonly double _heading;

    public FlightTrace(AircraftEntity aircraft)
    {
        _aircraft = aircraft;
        _frame = new LocalTangentFrame(Wgs84.EcefToGeodetic(aircraft.State.PositionEcef));
        _heading = Read("attitude.heading_deg") * Math.PI / 180;
    }

    public string Line(double time)
    {
        var p = _frame.EcefToLocal(_aircraft.State.PositionEcef);
        double along = p.X * Math.Sin(_heading) + p.Y * Math.Cos(_heading);
        double across = p.X * Math.Cos(_heading) - p.Y * Math.Sin(_heading);
        double dHeading = Read("attitude.heading_deg") - _heading * 180 / Math.PI;
        dHeading = (dHeading + 540) % 360 - 180;
        return string.Create(CultureInfo.InvariantCulture,
            $"trace t {time,6:0.0} s  along {along,7:0.0} m  across {across,7:0.00} m  dHdg {dHeading,6:0.00}°  IAS {Read("airdata.ias_kt"),5:0} kt  " +
            $"GS {Read("motion.groundspeed_kt"),5:0} kt  beta {Read("airdata.beta_deg"),6:0.0}°  roll {Read("attitude.roll_deg"),5:0.0}°  pitch {Read("attitude.pitch_deg"),5:0.0}°  " +
            $"wind {Read("weather.wind_from_deg"),3:0}/{Read("weather.wind_speed_kt"),4:0.0} kt  N1 {Read("engines.1.n1_pct"),5:0.0}/{Read("engines.2.n1_pct"),5:0.0}  " +
            $"yaw {Read("controls.yaw"),5:0.00} tiller {Read("controls.tiller"),5:0.00} steer {Read("gear.nose.steering_deg"),5:0.0}°  " +
            $"rudder {Read("surfaces.rudder.deg"),5:0.0}°  mass {Read("mass.total_kg"),6:0} kg  flap {Read("surfaces.flap.L.deg"),4:0.0}");
    }

    /// <summary>
    /// Pitch channel for keyboard/column checks: attitude, AoA, pitch rate, load factor, the pilot's column input, the
    /// column position after the feel system, elevator and stabilizer, and the stabilizer trim units.
    /// </summary>
    public string Pitch(double time) => string.Create(CultureInfo.InvariantCulture,
        $"  pitch t {time,6:0.00} theta {Read("attitude.pitch_deg"),6:0.00} alpha {Read("airdata.alpha_deg"),6:0.00} q {Read("motion.q_dps"),6:0.00} " +
        $"nz {Read("motion.load_factor"),5:0.000} colIn {Read("controls.pitch"),6:0.000} col {Read("controls.column.pos"),6:0.000} " +
        $"elev {Read("surfaces.elevator.L.deg"),6:0.00} stab {Read("surfaces.stabilizer.deg"),6:0.00} trim {Read("controls.stab_trim"),5:0.00} " +
        $"IAS {Read("airdata.ias_kt"),5:0.0} alt {Read("airdata.altitude_ft"),6:0}");

    /// <summary>
    /// Gear and ground: vertical load and strut stroke of every <c>gear.strut</c>, the ground elevation under each
    /// contact (relative to the one under the CG) and the pitch rate — for runway-profile and gear-dynamics checks.
    /// </summary>
    public string Gear()
    {
        var fm = _aircraft.FlightModel;
        var s = _aircraft.State;
        var bus = _aircraft.Instance.Variables;
        double groundAtCg = fm.Ground.Query(s.PositionEcef).GroundElevation;
        var sb = new System.Text.StringBuilder("   gear");
        sb.Append(CultureInfo.InvariantCulture, $"  q {Read("motion.q_dps"),6:0.00}°/s");
        foreach (var e in fm.Document.Components)
        {
            if (!e.TryGetProperty("type", out var t) || t.GetString() != "gear.strut" || !e.TryGetProperty("contact", out var c)
                || !e.TryGetProperty("variables", out var v))
                continue;
            var contact = new Core.Mathematics.Vec3d(c[0].GetDouble(), c[1].GetDouble(), c[2].GetDouble()) - fm.Mass.Cg;
            double ground = fm.Ground.Query(s.PositionEcef + s.BodyToEcef.Rotate(contact)).GroundElevation - groundAtCg;
            string prefix = v.GetString()!;
            double load = bus.TryResolve(prefix + ".load_n", out var h) ? bus[h] : double.NaN;
            double strut = bus.TryResolve(prefix + ".strut_m", out var hs) ? bus[hs] : double.NaN;
            sb.Append(CultureInfo.InvariantCulture, $"  {prefix} {load / 1000,6:0.0} kN s {strut,5:0.000} dz {ground * 100,6:0.0} cm");
        }
        return sb.ToString();
    }

    /// <summary>Side force (N) and yaw moment (N·m) of every component at the last step, body axes about the CG.</summary>
    public string Breakdown()
    {
        var fm = _aircraft.FlightModel;
        var s = _aircraft.State;
        var step = fm.CurrentStep;
        var windEcef = step.NedToEcef.Rotate(step.WindNed);
        var air = s.BodyToEcef.InverseRotate(s.VelocityEcef - windEcef);
        var ctx = new LoadContext(s, step, air, s.AngularVelocityRelativeToEarthBody);
        var sb = new System.Text.StringBuilder("   loads");
        foreach (var c in fm.Components)
        {
            var w = new Wrench();
            c.AddLoads(ctx, ref w, false);
            if (Math.Abs(w.Force.Y) > 20 || Math.Abs(w.Moment.Z) > 200)
                sb.Append(CultureInfo.InvariantCulture, $"  {c.Name} Fy {w.Force.Y:0} Mz {w.Moment.Z:0}");
        }
        sb.Append(CultureInfo.InvariantCulture, $"  | nose load {Read("gear.nose.load_n"):0}  L {Read("gear.main.L.load_n"):0}  R {Read("gear.main.R.load_n"):0}  " +
            $"r {Read("motion.r_dps"):0.000}°/s");
        return sb.ToString();
    }

    private double Read(string name) =>
        _aircraft.Instance.Variables.TryResolve(name, out var h) ? _aircraft.Instance.Variables[h] : double.NaN;
}
