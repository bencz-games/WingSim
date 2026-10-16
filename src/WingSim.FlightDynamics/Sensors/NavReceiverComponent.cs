using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Navigation;
using WingSim.Environment.Stochastic;
using WingSim.FlightDynamics.Executive;
using WingSim.Sdk.Control;
using WingSim.Sdk.Scripting;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// A radio navigation receiver (<c>"type": "sensor.nav_receiver"</c>, research 14 A4 §6.2) tuned into the
/// <see cref="IRadioEnvironment"/>:
/// <list type="bullet">
/// <item><b>VHF NAV</b> (<c>kind: vhf</c>): a VOR gives the magnetic radial from the station (the station's own slaved
/// variation), with the station's signal-in-space error, a cone of silence overhead and the CDI for the selected
/// course; a localizer gives the DDM of the lateral angle from the course (0.155 DDM at the sector edge, linear, then
/// ≥ 0.180 to ±10° and ≥ 0.155 to ±35°: ICAO Annex 10 Vol. I 3.1.3.7), with its glide slope (0.0875 DDM at 0.12·θ:
/// 3.1.5.6) on the paired frequency; the paired DME gives the <b>slant range</b> after its search and lock time.</item>
/// <item><b>ADF</b> (<c>kind: adf</c>): the bearing of an NDB measured in the airframe's plane by the loop antenna, so
/// the bank error emerges; LF ground waves need no line of sight.</item>
/// <item>Reception: a station is received when the free-space margin to its service range, less the terrain
/// diffraction loss of the path, is positive (VHF and UHF need the line of sight; ITU-R P.526 knife edges).</item>
/// </list>
/// Outputs <c>nav.N.*</c> or <c>adf.N.*</c> at the receiver's rate; failure <c>failures.nav.N</c> / <c>failures.adf.N</c>
/// (1 = receiver failed: every flag set).
/// </summary>
public sealed class NavReceiverComponent : SensorComponent
{
    private const double Nm = 1852.0;
    private readonly NavReceiverDefinition _def;
    private readonly Vec3d _antenna;
    private readonly bool _adf;
    private readonly ulong _seed;
    private VariableBus _bus = null!;
    private VarHandle _freq, _course;
    private VarRef _failure;
    private VarHandle _valid, _signal, _isLoc, _radial, _bearing, _cdi, _toFrom, _locDdm, _locDots, _locValid;
    private VarHandle _gsDdm, _gsDots, _gsValid, _dme, _dmeValid, _adfBearing;
    private RadioPathCache _navCache = RadioPathCache.Empty, _gsCache = RadioPathCache.Empty, _dmeCache = RadioPathCache.Empty;
    private double _sinceUpdate, _period, _dmeLock, _tunedFrequency = double.NaN;
    private int _dmeStation = -1;
    private ulong _counter;

    /// <summary>Builds the receiver.</summary>
    /// <param name="definition">The <c>sensor.nav_receiver</c> entry.</param>
    public NavReceiverComponent(NavReceiverDefinition definition) : base(definition.Name)
    {
        _def = definition;
        _antenna = Vec(definition.Antenna);
        _adf = string.Equals(definition.Kind, "adf", StringComparison.OrdinalIgnoreCase);
        _period = 1.0 / Math.Max(definition.RateHz, 1);
        _seed = Seed(definition.Name, (ulong)definition.Index);
    }

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        string o = Name;
        string p = _adf ? $"adf.{n}." : $"nav.{n}.";
        string unit = _adf ? "kHz" : "MHz";
        _freq = bus.Register(_def.FrequencyVar.Length > 0 ? _def.FrequencyVar : p + "freq_" + (_adf ? "khz" : "mhz"), unit,
            _def.FrequencyInitial, "package", "Tuned frequency");
        _course = _def.CourseVar.Length > 0 ? bus.Register(_def.CourseVar, "deg", 0, "package", "Selected course (magnetic)") : VarHandle.Invalid;
        _failure = RegisterFailure(bus, (_adf ? "failures.adf." : "failures.nav.") + n, (_adf ? "ADF " : "NAV ") + n + " receiver failed");
        _valid = bus.Register(p + "valid", "bool", 0, o, "A station is received on the tuned frequency");
        _signal = bus.Register(p + "signal_db", "dB", -99, o, "Signal margin over the receiver threshold");
        if (_adf)
        {
            _adfBearing = bus.Register(p + "bearing_deg", "deg", 0, o, "Relative bearing of the NDB (loop antenna, airframe plane)");
            return;
        }
        _isLoc = bus.Register(p + "is_loc", "bool", 0, o, "Tuned to a localizer");
        _radial = bus.Register(p + "radial_deg", "deg", 0, o, "VOR radial (magnetic, from the station)");
        _bearing = bus.Register(p + "bearing_deg", "deg", 0, o, "Magnetic bearing to the VOR");
        _cdi = bus.Register(p + "cdi_dots", "dots", 0, o, "VOR deviation from the selected course, + fly right (5 dots = 10°)");
        _toFrom = bus.Register(p + "to_from", "", 0, o, "+1 TO, −1 FROM, 0 flag");
        _locDdm = bus.Register(p + "loc_ddm", "", 0, o, "Localizer DDM, + aircraft left of the course (fly right)");
        _locDots = bus.Register(p + "loc_dots", "dots", 0, o, "Localizer deviation, 1 dot = 0.0775 DDM");
        _locValid = bus.Register(p + "loc_valid", "bool", 0, o);
        _gsDdm = bus.Register(p + "gs_ddm", "", 0, o, "Glide slope DDM, + aircraft below the path (fly up)");
        _gsDots = bus.Register(p + "gs_dots", "dots", 0, o, "Glide slope deviation, 1 dot = 0.0875 DDM");
        _gsValid = bus.Register(p + "gs_valid", "bool", 0, o);
        _dme = bus.Register(p + "dme_nm", "NM", 0, o, "DME slant range");
        _dmeValid = bus.Register(p + "dme_valid", "bool", 0, o);
    }

    /// <inheritdoc />
    public override void Repair()
    {
        _navCache = _gsCache = _dmeCache = RadioPathCache.Empty;
        _tunedFrequency = double.NaN;
        _dmeLock = 0;
        _dmeStation = -1;
        _counter = 0;
    }

    /// <summary>Received margin of a path, dB: 20·log10(service range / range) − diffraction loss.</summary>
    /// <param name="station">The station.</param>
    /// <param name="path">The propagation path.</param>
    /// <returns>Margin, dB (≥ 0: received).</returns>
    public static double Margin(in NavStation station, in RadioPath path) =>
        20 * Math.Log10(station.ServiceRange / Math.Max(path.SlantRange, 1)) - path.DiffractionLoss;

    /// <summary>Localizer DDM for the angle off course, the sector half-angle and the course-sector limits of Annex 10.</summary>
    /// <param name="angle">Angle off the course seen from the localizer, rad (+ left of course, from the approach).</param>
    /// <param name="halfSector">Half-angle of the course sector, rad.</param>
    /// <returns>DDM (+ fly right).</returns>
    public static double LocalizerDdm(double angle, double halfSector)
    {
        double a = Math.Abs(angle);
        double ddm = 0.155 * a / halfSector;
        if (ddm > 0.180)
            ddm = a <= 10 * MathUtil.DegToRad ? 0.180 : Math.Max(0.155, 0.180 - (a - 10 * MathUtil.DegToRad) * 0.05);
        return Math.CopySign(ddm, angle);
    }

    /// <summary>Glide slope DDM for an elevation angle: 0.0875 at 0.12·θ off the path, linear (+ below: fly up).</summary>
    /// <param name="elevation">Elevation of the receiver seen from the glide slope antenna, rad.</param>
    /// <param name="glidePath">Glide path angle θ, rad.</param>
    /// <returns>DDM, clamped to ±0.22.</returns>
    public static double GlideSlopeDdm(double elevation, double glidePath) =>
        Math.Clamp(0.0875 * (glidePath - elevation) / (0.12 * glidePath), -0.22, 0.22);

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        _sinceUpdate += frame.Dt;
        if (_sinceUpdate < _period - 1e-9 && frame.Dt > 0)
            return;
        double dt = _sinceUpdate;
        _sinceUpdate = 0;
        var s = frame.State;
        var antenna = s.PointPositionEcef(_antenna - frame.Cg);
        var radio = env.Radio;
        bool failed = _failure.Value >= 0.5;
        double freq = _bus[_freq] * (_adf ? 1e3 : 1e6);
        if (freq != _tunedFrequency)
        {
            _tunedFrequency = freq;
            _dmeLock = 0;
            _dmeStation = -1;
        }
        if (radio is null || failed)
        {
            Flag();
            return;
        }
        if (_adf)
            MeasureAdf(radio, antenna, s.BodyToEcef, freq);
        else
            MeasureVhf(radio, antenna, freq, dt);
    }

    private void Flag()
    {
        _bus[_valid] = 0;
        _bus[_signal] = -99;
        if (_adf)
            return;
        _bus[_locValid] = _bus[_gsValid] = _bus[_dmeValid] = 0;
        _bus[_toFrom] = 0;
    }

    private int Best(IRadioEnvironment radio, NavBand band, double freq, Vec3d antenna, ref RadioPathCache cache, out double margin)
    {
        Span<int> ids = stackalloc int[4];
        int count = radio.Tune(band, freq, antenna, ids);
        margin = -99;
        int best = -1;
        for (int i = 0; i < count; i++)
        {
            var st = radio.Station(ids[i]);
            bool lf = st.Kind == NavaidKind.Ndb;
            var path = lf
                ? new RadioPath((st.PositionEcef - antenna).Length, true, 0)
                : radio.Path(ids[i], antenna, ref cache);
            double m = Margin(st, path);
            if (m > margin)
            {
                margin = m;
                best = ids[i];
            }
        }
        return margin >= 0 ? best : -1;
    }

    private void MeasureAdf(IRadioEnvironment radio, Vec3d antenna, Quatd bodyToEcef, double freq)
    {
        int id = Best(radio, NavBand.Lf, freq, antenna, ref _navCache, out double margin);
        _bus[_signal] = margin;
        if (id < 0)
        {
            Flag();
            return;
        }
        var st = radio.Station(id);
        var b = bodyToEcef.InverseRotate(st.PositionEcef - antenna);
        _bus[_adfBearing] = MathUtil.Wrap2Pi(Math.Atan2(b.Y, b.X)) * MathUtil.RadToDeg;
        _bus[_valid] = 1;
    }

    private void MeasureVhf(IRadioEnvironment radio, Vec3d antenna, double freq, double dt)
    {
        ulong n = ++_counter;
        int id = Best(radio, NavBand.VhfNav, freq, antenna, ref _navCache, out double margin);
        _bus[_signal] = margin;
        _bus[_valid] = id >= 0 ? 1 : 0;
        bool isLoc = false;
        if (id >= 0)
        {
            var st = radio.Station(id);
            var local = Wgs84.NedToEcef(st.Position.Latitude, st.Position.Longitude).InverseRotate(antenna - st.PositionEcef);
            double horizontal = Math.Sqrt(local.X * local.X + local.Y * local.Y);
            double azimuth = Math.Atan2(local.Y, local.X);
            if (st.Kind == NavaidKind.Vor)
            {
                double elevation = Math.Atan2(-local.Z, horizontal);
                // Station error: a fixed signal-in-space error per station, plus a little receiver noise.
                double siteError = _def.VorErrorDeg * MathUtil.DegToRad * CounterRng.Normal(StationSeed(st), 0x56, 0, 0);
                double radial = MathUtil.Wrap2Pi(azimuth - st.Variation + siteError + 0.05 * MathUtil.DegToRad * CounterRng.Normal(_seed, 0x56, n, 0));
                bool cone = elevation > 50 * MathUtil.DegToRad;
                _bus[_radial] = radial * MathUtil.RadToDeg;
                _bus[_bearing] = MathUtil.Wrap2Pi(radial + Math.PI) * MathUtil.RadToDeg;
                if (cone)
                {
                    _bus[_toFrom] = 0;
                    _bus[_valid] = 0;
                }
                else if (_course.IsValid)
                {
                    double course = _bus[_course] * MathUtil.DegToRad;
                    double delta = MathUtil.WrapPi(radial - course);
                    bool from = Math.Abs(delta) <= 0.5 * Math.PI;
                    double dev = from ? -delta : MathUtil.WrapPi(radial + Math.PI - course);
                    _bus[_toFrom] = from ? -1 : 1;
                    _bus[_cdi] = Math.Clamp(dev * MathUtil.RadToDeg / 2, -5, 5);
                }
            }
            else if (st.Kind == NavaidKind.Localizer)
            {
                isLoc = true;
                double off = MathUtil.WrapPi(azimuth - (st.Course + Math.PI));
                double range = (antenna - st.PositionEcef).Length;
                bool covered = (Math.Abs(off) <= 10 * MathUtil.DegToRad && range <= 25 * Nm)
                               || (Math.Abs(off) <= 35 * MathUtil.DegToRad && range <= 17 * Nm);
                double ddm = LocalizerDdm(off, st.CourseHalfWidth);
                _bus[_locDdm] = ddm;
                _bus[_locDots] = Math.Clamp(ddm / 0.0775, -2.5, 2.5);
                _bus[_locValid] = covered ? 1 : 0;
            }
        }
        _bus[_isLoc] = isLoc ? 1 : 0;
        if (!isLoc)
            _bus[_locValid] = 0;
        if (id < 0)
            _bus[_toFrom] = 0;

        // Glide slope on the paired frequency.
        int gs = isLoc ? Best(radio, NavBand.GlideSlope, freq, antenna, ref _gsCache, out _) : -1;
        if (gs >= 0)
        {
            var st = radio.Station(gs);
            var local = Wgs84.NedToEcef(st.Position.Latitude, st.Position.Longitude).InverseRotate(antenna - st.PositionEcef);
            double horizontal = Math.Sqrt(local.X * local.X + local.Y * local.Y);
            double elevation = Math.Atan2(-local.Z, horizontal);
            double azimuthOff = MathUtil.WrapPi(Math.Atan2(local.Y, local.X) - (st.Course + Math.PI));
            double theta = st.CourseHalfWidth;
            bool covered = Math.Abs(azimuthOff) <= 8 * MathUtil.DegToRad && horizontal <= 10 * Nm
                           && elevation >= 0.3 * theta && elevation <= 1.75 * theta;
            double ddm = GlideSlopeDdm(elevation, theta);
            _bus[_gsDdm] = ddm;
            _bus[_gsDots] = Math.Clamp(ddm / 0.0875, -2.5, 2.5);
            _bus[_gsValid] = covered ? 1 : 0;
        }
        else
        {
            _bus[_gsValid] = 0;
        }

        // DME on the paired channel: slant range after search and lock.
        int dme = Best(radio, NavBand.Dme, freq, antenna, ref _dmeCache, out _);
        if (dme != _dmeStation)
        {
            _dmeStation = dme;
            _dmeLock = 0;
        }
        if (dme >= 0)
        {
            _dmeLock += dt;
            var st = radio.Station(dme);
            double slant = (antenna - st.PositionEcef).Length / Nm
                           + _def.DmeErrorNm * CounterRng.Normal(StationSeed(st), 0x44, 0, 0)
                           + 0.2 * _def.DmeErrorNm * CounterRng.Normal(_seed, 0x44, n, 0);
            _bus[_dme] = Math.Max(0, slant);
            _bus[_dmeValid] = _dmeLock >= _def.DmeLockTimeS ? 1 : 0;
        }
        else
        {
            _bus[_dmeValid] = 0;
        }
    }

    private static ulong StationSeed(in NavStation st) =>
        (ulong)BitConverter.DoubleToInt64Bits(st.FrequencyHz) ^ (ulong)BitConverter.DoubleToInt64Bits(st.Position.Latitude * 1e7);
}
