using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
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

    /// <summary>
    /// The weather at the aircraft (research 14 B1 in-game check): position, the air the physics used this step (OAT,
    /// mean wind from the bus) and, with a weather field, the field's own column at the same point and time computed
    /// from scratch (<see cref="FieldColumnBuilder"/>, no per-aircraft cache), the field's source, age and staleness and
    /// the local QNH.
    /// </summary>
    public string Weather(double time, WeatherSnapshot snapshot)
    {
        var geo = Wgs84.EcefToGeodetic(_aircraft.State.PositionEcef);
        double msl = Read("airdata.altitude_msl_m"), agl = Read("airdata.height_agl_m");
        string column = "";
        if (snapshot.Field is { } f)
        {
            var field = f.Field;
            double lat = Math.Clamp(geo.LatitudeDegrees, field.SouthDeg, field.NorthDeg);
            double lon = Math.Clamp(geo.LongitudeDegrees, field.WestDeg, field.EastDeg);
            var c = FieldColumnBuilder.Build(field, lat, lon, f.UtcAt(time), f.Analysis);
            double h = Geopotential.ToStandardGeometric(msl, geo.Latitude);
            var a = c.Atmosphere.Sample(h);
            var w = c.Wind.VelocityNed(h, agl);
            double speed = Math.Sqrt(w.X * w.X + w.Y * w.Y);
            double from = (Math.Atan2(-w.Y, -w.X) * 180 / Math.PI + 360) % 360;
            column = string.Create(CultureInfo.InvariantCulture,
                $"  | field column: T {a.Temperature - 273.15,6:0.00} °C  p {a.Pressure / 100,7:0.00} hPa  wind {from,3:0}/{speed * 1.943844,5:0.0} kt  " +
                $"w {-c.WindNed(h, agl).Z,5:0.00} m/s  {field.Source} {field.Cycle:yyyyMMddHH}+{f.AgeHours(time):0.00} h");
        }
        return string.Create(CultureInfo.InvariantCulture,
            $"wx t {time,6:0.0} s  {geo.LatitudeDegrees,8:0.0000} {geo.LongitudeDegrees,9:0.0000}  MSL {msl,6:0} m  AGL {agl,6:0} m  " +
            $"OAT {Read("airdata.oat_c"),6:0.00} °C  wind {Read("weather.wind_from_deg"),3:0}/{Read("weather.wind_speed_kt"),5:0.0} kt  " +
            $"ISA {Read("weather.isa_deviation_c"),5:+0.0;-0.0}  QNH {Read("weather.qnh_local_hpa"),6:0.0}  src {Read("weather.source"):0} stale {Read("weather.field_stale"):0}{column}");
    }

    private double Read(string name) =>
        _aircraft.Instance.Variables.TryResolve(name, out var h) ? _aircraft.Instance.Variables[h] : double.NaN;
}
