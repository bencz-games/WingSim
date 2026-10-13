using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.RigidBody;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.GroundReactions;

/// <summary>
/// Landing report (JSBSim's <c>FGLGear</c> "landing report", kept apart from contact physics): detects touchdowns from
/// the main-gear weight-on-wheels, reports sink rate, peak load factor, ground speed, touchdown point relative to the
/// selected runway threshold and the roll-out distance, and latches the 14 CFR 25.473 / 25.723 hard-landing flags.
/// Owned by <see cref="ContactPointsComponent"/> when its definition has a <c>touchdown</c> block; it observes the
/// state after each step and applies no load.
/// </summary>
internal sealed class TouchdownMonitor
{
    /// <summary>
    /// Time all main gear must have been unloaded before a contact counts as a new touchdown, s (filters
    /// momentary unloading on rough ground; a real bounce is a new touchdown).
    /// </summary>
    private const double AirborneBeforeTouchdown = 0.2;

    private readonly TouchdownDefinition _td;
    private readonly Vec3d _reference;
    private VariableBus _bus = null!;
    private VarHandle[] _mainWow = [];
    private VarHandle _nz, _thrLat, _thrLon, _thrHeading, _thrSelected;
    private VarHandle _outSinkMps, _outSinkFpm, _outTdNz, _outTdDistance, _outTdCross, _outTdGs, _outTdCount, _outTdLimit;
    private VarHandle _outRollout, _outHard, _outSevere;
    private double _airTime, _lastSink, _window, _peakNz, _rollout, _limitSink;
    private bool _rolling, _hard, _severe;
    private int _touchdowns;

    public TouchdownMonitor(TouchdownDefinition definition)
    {
        _td = definition;
        if (definition.ReferencePoint is { } rp)
            _reference = FlightComponent.Vec(rp);
    }

    /// <summary>Registers the touchdown outputs and resolves the gear and runway inputs.</summary>
    public void Bind(VariableBus bus, string owner)
    {
        _bus = bus;
        _mainWow = _td.MainGear.Select(g => bus.Register(g + ".wow", "bool")).ToArray();
        _nz = bus.Register("motion.load_factor", "g", 1);
        _thrLat = bus.Register("runway.threshold_lat_deg", "deg", 0, "", "Landing runway threshold (set by the host/UI)");
        _thrLon = bus.Register("runway.threshold_lon_deg", "deg", 0, "", "Landing runway threshold");
        _thrHeading = bus.Register("runway.heading_deg", "deg", 0, "", "Landing runway true heading");
        _thrSelected = bus.Register("runway.selected", "bool", 0, "", "A landing runway is set: touchdown distances are reported");
        _outSinkMps = bus.Register("touchdown.sink_rate_mps", "m/s", 0, owner, "CG sink rate at the last touchdown");
        _outSinkFpm = bus.Register("touchdown.sink_rate_fpm", "ft/min", 0, owner);
        _outTdNz = bus.Register("touchdown.nz", "g", 0, owner, "Peak CG load factor during the last touchdown");
        _outTdDistance = bus.Register("touchdown.distance_m", "m", 0, owner, "Touchdown point beyond the runway threshold");
        _outTdCross = bus.Register("touchdown.cross_track_m", "m", 0, owner, "Touchdown point right of the centre line");
        _outTdGs = bus.Register("touchdown.groundspeed_kt", "kt", 0, owner);
        _outTdCount = bus.Register("touchdown.count", "", 0, owner);
        _outTdLimit = bus.Register("touchdown.limit_sink_rate_mps", "m/s", 0, owner, "25.473 limit sink rate at the touchdown mass");
        _outRollout = bus.Register("landing.rollout_m", "m", 0, owner, "Ground distance from touchdown to stop");
        _outHard = bus.Register("damage.hard_landing", "bool", 0, owner, "Sink rate above the 25.473 limit or high touchdown load factor");
        _outSevere = bus.Register("damage.severe_hard_landing", "bool", 0, owner, "Sink rate above the 25.723 reserve (12 ft/s at MLW)");
    }

    /// <summary>A placement is not a landing: clears the latched flags and the touchdown state.</summary>
    public void Repair()
    {
        _hard = _severe = false;
        _airTime = _lastSink = _window = _peakNz = _rollout = _limitSink = 0;
        _rolling = false;
        _bus[_outHard] = 0;
        _bus[_outSevere] = 0;
    }

    /// <summary>Updates the report from the state at the end of a step.</summary>
    public void Update(StepContext env, in RigidBodyState state)
    {
        double dt = env.Dt;
        bool onGround = false;
        for (int i = 0; i < _mainWow.Length; i++)
            onGround |= _bus[_mainWow[i]] >= 0.5;

        var vNed = env.NedToEcef.InverseRotate(state.VelocityEcef);
        double sink = vNed.Z;
        double groundSpeed = Math.Sqrt(vNed.X * vNed.X + vNed.Y * vNed.Y);
        double nz = _bus[_nz];

        if (onGround)
        {
            if (_airTime > AirborneBeforeTouchdown)
            {
                // New touchdown. The sink rate is that of the CG just before contact (the gear has already
                // begun to slow it in the first contact step).
                double sinkRate = Math.Max(_lastSink, sink);
                double mass = env.Mass;
                _limitSink = _td.LimitSinkRate(mass);
                _touchdowns++;
                _window = _td.LoadFactorWindow;
                _peakNz = nz;
                _rollout = 0;
                _rolling = true;
                if (sinkRate > _limitSink)
                    _hard = true;
                if (sinkRate > _td.ReserveSinkRateFor(mass))
                    _severe = true;
                _bus[_outSinkMps] = sinkRate;
                _bus[_outSinkFpm] = sinkRate * Units.MpsToFeetPerMinute;
                _bus[_outTdGs] = groundSpeed * Units.MpsToKnots;
                _bus[_outTdLimit] = _limitSink;
                _bus[_outTdCount] = _touchdowns;
                ReportTouchdownPoint(env, state);
            }
            _airTime = 0;
        }
        else
        {
            _airTime += dt;
            if (_airTime > AirborneBeforeTouchdown)
                _rolling = false; // lifted off again (bounce long enough, go-around or take-off)
        }

        if (_window > 0)
        {
            _window -= dt;
            _peakNz = Math.Max(_peakNz, nz);
            _bus[_outTdNz] = _peakNz;
            if (_td.HardLandingLoadFactor > 0 && _peakNz > _td.HardLandingLoadFactor)
                _hard = true;
        }
        if (_rolling)
        {
            _rollout += groundSpeed * dt;
            if (groundSpeed < 0.5)
                _rolling = false;
            _bus[_outRollout] = _rollout;
        }
        _lastSink = sink;
        _bus[_outHard] = _hard ? 1 : 0;
        _bus[_outSevere] = _severe ? 1 : 0;
    }

    /// <summary>Along-track / cross-track position of the touchdown point relative to the selected runway threshold.</summary>
    private void ReportTouchdownPoint(StepContext env, in RigidBodyState state)
    {
        if (_bus[_thrSelected] < 0.5)
        {
            _bus[_outTdDistance] = 0;
            _bus[_outTdCross] = 0;
            return;
        }
        var reference = _td.ReferencePoint is null ? Vec3d.Zero : _reference - env.Cg;
        var point = state.PointPositionEcef(reference);
        double lat = _bus[_thrLat] * MathUtil.DegToRad, lon = _bus[_thrLon] * MathUtil.DegToRad;
        var threshold = Wgs84.GeodeticToEcef(new GeodeticPosition(lat, lon, 0));
        var d = point - threshold;
        var east = new Vec3d(-Math.Sin(lon), Math.Cos(lon), 0);
        var north = new Vec3d(-Math.Sin(lat) * Math.Cos(lon), -Math.Sin(lat) * Math.Sin(lon), Math.Cos(lat));
        double e = Vec3d.Dot(d, east), nn = Vec3d.Dot(d, north);
        double heading = _bus[_thrHeading] * MathUtil.DegToRad;
        _bus[_outTdDistance] = nn * Math.Cos(heading) + e * Math.Sin(heading);
        _bus[_outTdCross] = -nn * Math.Sin(heading) + e * Math.Cos(heading);
    }
}
