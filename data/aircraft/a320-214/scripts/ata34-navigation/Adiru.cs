using WingSim.Core.AirData;
using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Sdk.Avionics;
using WingSim.Sdk.Control;
using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// The A320's air data and inertial reference avionics (ADIRS, FCOM DSC-34-NAV; research 14 A4 §2.5, §4): three ADIRUs,
/// each an ADR (air data) and an IR (inertial), the standby instrument (ISIS) on its own probe, static ports and
/// attitude sensors, and the consolidation of the three ADIRUs' words the flight control and guidance computers make
/// (research 14 A3 §2.6). The physics of the probes, vanes and inertial units is the flight model's (<c>sensor.*</c>
/// components); which ADIRU runs, and in which IR mode, is the ADIRS panel and its supply
/// (<c>AirDataInertialReferences.cs</c>). This is the avionics, which differs from one manufacturer to another:
/// <list type="bullet">
/// <item>ADR N: pitot N, static source N (CAPT, F/O, STBY), AoA vane N, TAT probe 1 (ADR 1 and 3) or 2, through an
/// <see cref="AirDataComputer"/> with its static source error correction; outputs <c>adr.N.*</c> at ARINC 429 label rates
/// with their sign/status: normal, no computed data when the ADR does not operate (OFF, no supply), failure warning on
/// its own fault (<c>failures.adr.N</c>).</item>
/// <item>IR N: <c>iru.N.*</c> → <c>ir.N.*</c>: attitude, body rates and load factors at 50 Hz, navigation at 10 Hz, each word
/// with the unit's validity of that part (attitude, heading, position); magnetic heading through the stored variation
/// table of epoch <see cref="MagvarEpoch"/>; ground speed, track, inertial vertical speed, wind with the ADR's TAS. The IR
/// pushbutton OFF stops its words.</item>
/// <item>Consolidation (<see cref="TriplexMonitor"/>, on the words as received): CAS, Mach, pressure altitude and AoA of
/// the three ADRs, pitch, bank, body rates and load factors of the three IRs. A source farther than the threshold from
/// the median for the confirmation time is rejected for the rest of the flight; two that agree on a wrong value
/// out-vote the right one (XL888T: AoA 1 and 2 frozen, BEA 2010); the last two disagreeing latch a disagreement (ADR
/// DISAGREE). Thresholds and times are not public [est]: CAS 16 kt, Mach 0.05, pressure altitude 500 ft, AoA 5°, pitch
/// and bank 5°, body rates 5°/s, load factors 0.3 g, confirmed for 1 s. Outputs <c>adr.voted.*</c>, <c>ir.voted.*</c>,
/// <c>adr.N.rejected</c>, <c>ir.N.rejected</c>, <c>adr.disagree</c>, <c>ir.disagree</c>.</item>
/// <item>Altimeter settings <c>instruments.capt|fo|stby.baro_hpa</c> and <c>.baro_std</c> (QNH, QFE and STD are only
/// settings): at a new flight they are set as the crew would, STD above FL180, else the QNH a station below reports
/// (<c>weather.qnh_local_hpa</c>, the ATIS's number).</item>
/// <item>The ISIS: its own air data computer (coarser correction) on the standby pitot and static ports, attitude from
/// its AHRS (<c>iru.4</c>, in ATT); <c>failures.isis</c> flags it.</item>
/// </list>
/// </summary>
public sealed class Adiru : AircraftScript
{
    /// <summary>Epoch of the IRs' stored magnetic variation table (a revision of the ADIRU software) [est].</summary>
    private const double MagvarEpoch = 2025.0;

    // SSEC of the ADRs [est]: what flight test calibrated, close to (not equal to) the airframe's error
    // (flight_model.json staticSources.positionError).
    private const double SsecA0 = -0.0095, SsecAlpha = -0.075, SsecMach2 = 0.0055, SsecFlap = -0.00019, SsecSlat = -0.00010;

    // ADR words: index, label rate (Hz) and transport delay (s) [est: ARINC 429/706 orders of magnitude].
    private const int Cas = 0, Mach = 1, Alt = 2, Hp = 3, Vs = 4, Tas = 5, Sat = 6, Tat = 7, Alpha = 8, AdrWords = 9;
    private static readonly double[] AdrRate = [16, 16, 16, 16, 16, 8, 2, 2, 16];
    private static readonly double[] AdrDelay = [0.03, 0.03, 0.03, 0.03, 0.03, 0.03, 0.05, 0.05, 0.03];

    // IR words: attitude, rates and accelerations at 50 Hz (20 ms), navigation at 10 Hz (50 ms) [est].
    private const int Theta = 0, Phi = 1, HdgTrue = 2, HdgMag = 3, P = 4, Q = 5, R = 6, Nx = 7, Ny = 8, Nz = 9, FastWords = 10;
    private const int Lat = 0, Lon = 1, Gs = 2, Track = 3, IrVs = 4, WindFrom = 5, WindKt = 6, NavWords = 7;

    private sealed class Adr
    {
        public AirDataComputer Adc = null!;
        public VarRef Pt, Ps, Tat, Vane, Operating, Fail, Baro, BaroStd, Valid, AlphaValid, Rejected;
        public readonly VarRef[] Out = new VarRef[AdrWords];
        public readonly ArincLink[] Link = new ArincLink[AdrWords];
    }

    private sealed class Ir
    {
        public VarRef Mode, AlignRemaining, Valid, HdgValid, NavValid, Pb, Lat, Lon, Vn, Ve, Vd, Roll, Pitch, Heading, P, Q, R, Nx, Ny, Nz;
        public VarRef OMode, OAlign, OValid, OHdgValid, ONavValid, Rejected;
        public readonly VarRef[] Fast = new VarRef[FastWords], Nav = new VarRef[NavWords];
        public readonly ArincLink[] FastLink = new ArincLink[FastWords], NavLink = new ArincLink[NavWords];
    }

    private readonly Adr[] _adr = new Adr[3];
    private readonly Ir[] _ir = new Ir[3];
    private readonly TriplexMonitor _vCas = new(16, 1), _vMach = new(0.05, 1), _vHp = new(500, 1), _vAlpha = new(5, 1);
    private readonly TriplexMonitor _vTheta = new(5, 1), _vPhi = new(5, 1), _vP = new(5, 1), _vQ = new(5, 1), _vR = new(5, 1);
    private readonly TriplexMonitor _vNz = new(0.3, 1), _vNy = new(0.3, 1);
    private AirDataComputer _isisAdc = null!;
    private VarRef _isisPt, _isisPs, _isisTat, _isisFail, _isisPitch, _isisRoll, _isisAhrsValid;
    private VarRef _oIsisCas, _oIsisAlt, _oIsisMach, _oIsisPitch, _oIsisRoll, _oIsisValid;
    private VarRef _votedCas, _votedMach, _votedHp, _votedAlpha, _speedValid, _altValid, _alphaValid, _adrDisagree;
    private VarRef _votedTheta, _votedPhi, _votedP, _votedQ, _votedR, _votedNz, _votedNy, _irValid, _irDisagree;
    private VarRef _flap, _slat, _qnh;
    private bool _settingsPending = true;
    private MagneticVariationTable _magvar = null!;
    private readonly VarRef[] _baroSettings = new VarRef[3], _baroStd = new VarRef[3];

    public override void OnLoad()
    {
        _magvar = MagneticVariationTable.FromWmm2025(MagvarEpoch);
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _slat = Context.GetVar("surfaces.slat.L.deg");
        _qnh = Context.GetVar("weather.qnh_local_hpa");

        string[] sides = ["capt", "fo", "stby"];
        for (int i = 0; i < 3; i++)
        {
            _baroSettings[i] = Context.DefineVar($"instruments.{sides[i]}.baro_hpa", "hPa", 1013.25, $"Altimeter setting ({sides[i]})");
            _baroStd[i] = Context.DefineVar($"instruments.{sides[i]}.baro_std", "bool", 0, $"Altimeter STD selected ({sides[i]})");
        }
        string[] baroSide = ["capt", "fo", "capt"];
        string[] source = ["capt", "fo", "stby"];
        string[] tatProbe = ["1", "2", "1"];
        for (int i = 0; i < 3; i++)
        {
            int n = i + 1;
            string o = $"adr.{n}.";
            var a = new Adr
            {
                Adc = new AirDataComputer(0xAD00UL + (ulong)n)
                {
                    SsecA0 = SsecA0, SsecAlpha = SsecAlpha, SsecMach2 = SsecMach2, VaneUpwash = 1.3, TatRecovery = 0.98,
                },
                Pt = Context.GetVar($"pitot.{source[i]}.pressure_pa"),
                Ps = Context.GetVar($"static.{source[i]}.pressure_pa"),
                Tat = Context.GetVar($"tat.{tatProbe[i]}.temperature_k"),
                Vane = Context.GetVar($"aoa.{n}.angle_deg"),
                Operating = Context.GetVar($"systems.navigation.adr.operating_{n}"),
                Fail = Context.GetVar($"failures.adr.{n}"),
                Baro = Context.GetVar($"instruments.{baroSide[i]}.baro_hpa"),
                BaroStd = Context.GetVar($"instruments.{baroSide[i]}.baro_std"),
                Valid = Context.DefineVar(o + "valid", "", 0, $"ADR {n} sign/status: 0 normal, 1 no computed data, 2 failure warning"),
                AlphaValid = Context.DefineVar(o + "alpha_valid", "bool", 0, $"ADR {n} AoA computed (CAS ≥ 60 kt) and the word valid"),
                Rejected = Context.DefineVar(o + "rejected", "bool", 0, $"ADR {n} rejected by the monitoring (any of CAS, Mach, altitude, AoA)"),
            };
            a.Out[Cas] = Context.DefineVar(o + "cas_kt", "kt", 0, $"ADR {n} calibrated airspeed");
            a.Out[Mach] = Context.DefineVar(o + "mach", "", 0, $"ADR {n} Mach");
            a.Out[Alt] = Context.DefineVar(o + "alt_ft", "ft", 0, $"ADR {n} baro-corrected altitude ({baroSide[i]} setting)");
            a.Out[Hp] = Context.DefineVar(o + "pressure_alt_ft", "ft", 0, $"ADR {n} pressure altitude");
            a.Out[Vs] = Context.DefineVar(o + "vs_fpm", "ft/min", 0, $"ADR {n} barometric vertical speed");
            a.Out[Tas] = Context.DefineVar(o + "tas_kt", "kt", 0, $"ADR {n} true airspeed");
            a.Out[Sat] = Context.DefineVar(o + "sat_c", "°C", 15, $"ADR {n} static air temperature");
            a.Out[Tat] = Context.DefineVar(o + "tat_c", "°C", 15, $"ADR {n} total air temperature");
            a.Out[Alpha] = Context.DefineVar(o + "alpha_deg", "deg", 0, $"ADR {n} angle of attack");
            for (int k = 0; k < AdrWords; k++)
                a.Link[k] = new ArincLink(AdrRate[k], AdrDelay[k]);
            _adr[i] = a;

            string r = $"iru.{n}.", w = $"ir.{n}.";
            var ir = new Ir
            {
                Mode = Context.GetVar(r + "mode"), AlignRemaining = Context.GetVar(r + "align_remaining_s"),
                Valid = Context.GetVar(r + "valid"), HdgValid = Context.GetVar(r + "hdg_valid"), NavValid = Context.GetVar(r + "nav_valid"),
                Pb = Context.GetVar($"controls.navigation.adirscp.switches.ir_{n}"),
                Lat = Context.GetVar(r + "lat_deg"), Lon = Context.GetVar(r + "lon_deg"),
                Vn = Context.GetVar(r + "vn_mps"), Ve = Context.GetVar(r + "ve_mps"), Vd = Context.GetVar(r + "vd_mps"),
                Roll = Context.GetVar(r + "roll_deg"), Pitch = Context.GetVar(r + "pitch_deg"), Heading = Context.GetVar(r + "heading_true_deg"),
                P = Context.GetVar(r + "p_dps"), Q = Context.GetVar(r + "q_dps"), R = Context.GetVar(r + "r_dps"),
                Nx = Context.GetVar(r + "nx"), Ny = Context.GetVar(r + "ny"), Nz = Context.GetVar(r + "nz"),
                OMode = Context.DefineVar(w + "mode", "", 2, $"IR {n} mode: 0 OFF, 1 ALIGN, 2 NAV, 3 ATT, 4 FAULT"),
                OAlign = Context.DefineVar(w + "align_remaining_s", "s", 0, $"IR {n} alignment time left"),
                OValid = Context.DefineVar(w + "valid", "", 0, $"IR {n} attitude, rates and load factors sign/status: 0 normal, 1 NCD, 2 failure warning"),
                OHdgValid = Context.DefineVar(w + "hdg_valid", "", 0, $"IR {n} heading sign/status"),
                ONavValid = Context.DefineVar(w + "nav_valid", "", 0, $"IR {n} position and velocity sign/status"),
                Rejected = Context.DefineVar(w + "rejected", "bool", 0, $"IR {n} rejected by the monitoring"),
            };
            ir.Fast[Theta] = Context.DefineVar(w + "theta_deg", "deg", 0, $"IR {n} pitch");
            ir.Fast[Phi] = Context.DefineVar(w + "phi_deg", "deg", 0, $"IR {n} bank");
            ir.Fast[HdgTrue] = Context.DefineVar(w + "hdg_true_deg", "deg", 0, $"IR {n} true heading");
            ir.Fast[HdgMag] = Context.DefineVar(w + "hdg_mag_deg", "deg", 0, $"IR {n} magnetic heading (stored variation table)");
            ir.Fast[P] = Context.DefineVar(w + "p_dps", "deg/s", 0, $"IR {n} roll rate");
            ir.Fast[Q] = Context.DefineVar(w + "q_dps", "deg/s", 0, $"IR {n} pitch rate");
            ir.Fast[R] = Context.DefineVar(w + "r_dps", "deg/s", 0, $"IR {n} yaw rate");
            ir.Fast[Nx] = Context.DefineVar(w + "n_x", "g", 0, $"IR {n} longitudinal load factor");
            ir.Fast[Ny] = Context.DefineVar(w + "n_y", "g", 0, $"IR {n} lateral load factor");
            ir.Fast[Nz] = Context.DefineVar(w + "n_z", "g", 1, $"IR {n} normal load factor");
            ir.Nav[Lat] = Context.DefineVar(w + "lat_deg", "deg", 0, $"IR {n} latitude");
            ir.Nav[Lon] = Context.DefineVar(w + "lon_deg", "deg", 0, $"IR {n} longitude");
            ir.Nav[Gs] = Context.DefineVar(w + "gs_kt", "kt", 0, $"IR {n} ground speed");
            ir.Nav[Track] = Context.DefineVar(w + "track_deg", "deg", 0, $"IR {n} true track");
            ir.Nav[IrVs] = Context.DefineVar(w + "vs_fpm", "ft/min", 0, $"IR {n} inertial vertical speed");
            ir.Nav[WindFrom] = Context.DefineVar(w + "wind_from_deg", "deg", 0, $"IR {n} wind direction (true, from)");
            ir.Nav[WindKt] = Context.DefineVar(w + "wind_kt", "kt", 0, $"IR {n} wind speed");
            for (int k = 0; k < FastWords; k++)
                ir.FastLink[k] = new ArincLink(50, 0.02);
            for (int k = 0; k < NavWords; k++)
                ir.NavLink[k] = new ArincLink(10, 0.05);
            _ir[i] = ir;
        }

        _isisAdc = new AirDataComputer(0x1515UL) { SsecA0 = -0.008, SsecAlpha = -0.05, SsecMach2 = 0.004, TatRecovery = 1 };
        _isisPt = Context.GetVar("pitot.stby.pressure_pa");
        _isisPs = Context.GetVar("static.stby.pressure_pa");
        _isisTat = Context.GetVar("tat.1.temperature_k");
        _isisFail = Context.DefineVar("failures.isis", "", 0, "ISIS fault (flags on the standby instrument)");
        _isisPitch = Context.GetVar("iru.4.pitch_deg");
        _isisRoll = Context.GetVar("iru.4.roll_deg");
        _isisAhrsValid = Context.GetVar("iru.4.valid");
        _oIsisCas = Context.DefineVar("isis.cas_kt", "kt", 0, "ISIS airspeed");
        _oIsisAlt = Context.DefineVar("isis.alt_ft", "ft", 0, "ISIS altitude (standby setting)");
        _oIsisMach = Context.DefineVar("isis.mach", "", 0, "ISIS Mach");
        _oIsisPitch = Context.DefineVar("isis.pitch_deg", "deg", 0, "ISIS pitch");
        _oIsisRoll = Context.DefineVar("isis.roll_deg", "deg", 0, "ISIS bank");
        _oIsisValid = Context.DefineVar("isis.valid", "", 0, "ISIS sign/status");

        _votedCas = Context.DefineVar("adr.voted.cas_kt", "kt", 0, "Consolidated CAS of the ADRs (median of three, mean of two)");
        _votedMach = Context.DefineVar("adr.voted.mach", "", 0, "Consolidated Mach");
        _votedHp = Context.DefineVar("adr.voted.pressure_alt_ft", "ft", 0, "Consolidated pressure altitude");
        _votedAlpha = Context.DefineVar("adr.voted.alpha_deg", "deg", 0, "Consolidated angle of attack");
        _speedValid = Context.DefineVar("adr.voted.speed_valid", "", 0, "CAS and Mach: 0 consolidated (≥ 2 agreeing ADRs), 1 one ADR left, 2 none or disagreeing");
        _altValid = Context.DefineVar("adr.voted.alt_valid", "", 0, "Pressure altitude: 0 consolidated, 1 one ADR left, 2 none or disagreeing");
        _alphaValid = Context.DefineVar("adr.voted.alpha_valid", "", 0, "AoA: 0 consolidated, 1 one ADR left, 2 none, disagreeing or not computed (CAS < 60 kt)");
        _adrDisagree = Context.DefineVar("adr.disagree", "bool", 0, "ADR DISAGREE: the two remaining ADRs disagree on speed or AoA (latched for the flight)");
        _votedTheta = Context.DefineVar("ir.voted.theta_deg", "deg", 0, "Consolidated pitch of the IRs");
        _votedPhi = Context.DefineVar("ir.voted.phi_deg", "deg", 0, "Consolidated bank");
        _votedP = Context.DefineVar("ir.voted.p_dps", "deg/s", 0, "Consolidated roll rate");
        _votedQ = Context.DefineVar("ir.voted.q_dps", "deg/s", 0, "Consolidated pitch rate");
        _votedR = Context.DefineVar("ir.voted.r_dps", "deg/s", 0, "Consolidated yaw rate");
        _votedNz = Context.DefineVar("ir.voted.n_z", "g", 1, "Consolidated normal load factor");
        _votedNy = Context.DefineVar("ir.voted.n_y", "g", 0, "Consolidated lateral load factor");
        _irValid = Context.DefineVar("ir.voted.valid", "", 0, "Attitude, rates and load factors: 0 consolidated, 1 one IR left, 2 none or disagreeing");
        _irDisagree = Context.DefineVar("ir.disagree", "bool", 0, "IR DISAGREE: the two remaining IRs disagree (latched for the flight)");
    }

    public override void OnReset() => Restart();

    /// <summary>
    /// The placement is complete: the words, the computers and the monitoring start again from the start state the
    /// flight model published (while the placement settled the systems, the sensors stood at their previous values: a
    /// word held from then would reach the flight controls as 0 kt for a label period), and the crew's altimeter
    /// settings are chosen for that state.
    /// </summary>
    public override void OnPlaced() => Restart();

    private void Restart()
    {
        foreach (var a in _adr)
        {
            a.Adc.Reset();
            foreach (var link in a.Link)
                link.Clear();
        }
        foreach (var ir in _ir)
        {
            foreach (var link in ir.FastLink)
                link.Clear();
            foreach (var link in ir.NavLink)
                link.Clear();
        }
        foreach (var m in (ReadOnlySpan<TriplexMonitor>)[_vCas, _vMach, _vHp, _vAlpha, _vTheta, _vPhi, _vP, _vQ, _vR, _vNz, _vNy])
            m.Reset();
        _isisAdc.Reset();
        _settingsPending = true;
    }

    private static double Setting(VarRef baro, VarRef std) => std.AsBool ? 1013.25 : baro.Value;

    public override void OnSimulate(double dt)
    {
        // The crew's settings first, so the first words of a flight already carry the altitude on them.
        if (_settingsPending)
        {
            SetAltimeters();
            _settingsPending = false;
        }
        double flapTerm = SsecFlap * _flap.Value + SsecSlat * _slat.Value;
        foreach (var a in _adr)
        {
            a.Adc.SsecConfiguration = flapTerm;
            a.Adc.Update(a.Pt.Value, a.Ps.Value, a.Tat.Value, a.Vane.Value, Setting(a.Baro, a.BaroStd), dt);
        }
        for (int i = 0; i < 3; i++)
            PublishAdr(_adr[i], dt);
        for (int i = 0; i < 3; i++)
            PublishIr(_ir[i], _adr[i], dt);
        VoteAirData(dt);
        VoteInertial(dt);
        PublishIsis(dt);
    }

    /// <summary>The crew's settings at the start of a flight: STD above FL180, else the QNH of the station below.</summary>
    private void SetAltimeters()
    {
        bool std = StandardAirData.PressureAltitude(_adr[0].Ps.Value) * Units.MetersToFeet > 18000;
        double qnh = Math.Round(_qnh.Value);
        for (int i = 0; i < 3; i++)
        {
            _baroSettings[i].Value = std ? 1013.25 : qnh;
            _baroStd[i].AsBool = std;
        }
    }

    private static void PublishAdr(Adr a, double dt)
    {
        var adc = a.Adc;
        var v = a.Fail.AsBool ? SensorValidity.FailureWarning
            : a.Operating.AsBool ? SensorValidity.Normal : SensorValidity.NoComputedData;
        a.Valid.Value = (double)v;
        Send(a, Cas, adc.CasValid ? adc.CasKt : 0, v, dt);
        Send(a, Mach, adc.Mach, v, dt);
        Send(a, Alt, adc.BaroAltitudeFt, v, dt);
        Send(a, Hp, adc.PressureAltitudeFt, v, dt);
        Send(a, Vs, adc.VerticalSpeedFpm, v, dt);
        Send(a, Tas, adc.TasKt, v, dt);
        Send(a, Sat, adc.SatC, v, dt);
        Send(a, Tat, adc.TatC, v, dt);
        Send(a, Alpha, adc.AlphaDeg, adc.AlphaValid || v != SensorValidity.Normal ? v : SensorValidity.NoComputedData, dt);
        a.AlphaValid.AsBool = a.Link[Alpha].Validity == SensorValidity.Normal;
    }

    private static void Send(Adr a, int word, double value, SensorValidity validity, double dt) =>
        a.Out[word].Value = a.Link[word].Update(value, validity, dt);

    private void PublishIr(Ir ir, Adr adr, double dt)
    {
        bool sending = ir.Pb.AsBool;
        var attitude = sending ? (SensorValidity)(int)ir.Valid.Value : SensorValidity.NoComputedData;
        var heading = sending ? (SensorValidity)(int)ir.HdgValid.Value : SensorValidity.NoComputedData;
        var nav = sending ? (SensorValidity)(int)ir.NavValid.Value : SensorValidity.NoComputedData;
        double hdg = ir.Heading.Value;
        double mag = (hdg - _magvar.VariationDeg(ir.Lat.Value, ir.Lon.Value) + 360) % 360;
        Fast(ir, Theta, ir.Pitch.Value, attitude, dt);
        Fast(ir, Phi, ir.Roll.Value, attitude, dt);
        Fast(ir, HdgTrue, hdg, heading, dt);
        Fast(ir, HdgMag, mag, heading, dt);
        Fast(ir, P, ir.P.Value, attitude, dt);
        Fast(ir, Q, ir.Q.Value, attitude, dt);
        Fast(ir, R, ir.R.Value, attitude, dt);
        Fast(ir, Nx, ir.Nx.Value, attitude, dt);
        Fast(ir, Ny, ir.Ny.Value, attitude, dt);
        Fast(ir, Nz, ir.Nz.Value, attitude, dt);
        double vn = ir.Vn.Value, ve = ir.Ve.Value;
        double gs = Math.Sqrt(vn * vn + ve * ve);
        double track = gs > 0.5 ? (Math.Atan2(ve, vn) * 180 / Math.PI + 360) % 360 : hdg;
        // Wind = ground velocity − air velocity (TAS along the heading, horizontal).
        double tas = adr.Adc.TasKt / Units.MpsToKnots;
        double h = hdg * Math.PI / 180;
        double wn = vn - tas * Math.Cos(h), we = ve - tas * Math.Sin(h);
        var wind = nav == SensorValidity.Normal && adr.Valid.Value == 0 ? nav : SensorValidity.NoComputedData;
        Navigation(ir, Lat, ir.Lat.Value, nav, dt);
        Navigation(ir, Lon, ir.Lon.Value, nav, dt);
        Navigation(ir, Gs, gs * Units.MpsToKnots, nav, dt);
        Navigation(ir, Track, track, nav, dt);
        Navigation(ir, IrVs, -ir.Vd.Value * Units.MpsToFeetPerMinute, nav, dt);
        Navigation(ir, WindFrom, (Math.Atan2(-we, -wn) * 180 / Math.PI + 360) % 360, wind, dt);
        Navigation(ir, WindKt, Math.Sqrt(wn * wn + we * we) * Units.MpsToKnots, wind, dt);
        ir.OMode.Value = ir.Mode.Value;
        ir.OAlign.Value = ir.AlignRemaining.Value;
        ir.OValid.Value = (double)ir.FastLink[Theta].Validity;
        ir.OHdgValid.Value = (double)ir.FastLink[HdgTrue].Validity;
        ir.ONavValid.Value = (double)ir.NavLink[Lat].Validity;
    }

    private static void Fast(Ir ir, int word, double value, SensorValidity validity, double dt) =>
        ir.Fast[word].Value = ir.FastLink[word].Update(value, validity, dt);

    private static void Navigation(Ir ir, int word, double value, SensorValidity validity, double dt) =>
        ir.Nav[word].Value = ir.NavLink[word].Update(value, validity, dt);

    private static SensorValidity Consolidation(TriplexMonitor m) =>
        m.Consolidated ? SensorValidity.Normal : m.Sources == 1 && !m.Disagree ? SensorValidity.NoComputedData : SensorValidity.FailureWarning;

    private static SensorValidity Worst(SensorValidity a, SensorValidity b) => a > b ? a : b;

    /// <summary>The ADR monitoring of the flight control and guidance computers, on the words they receive.</summary>
    private void VoteAirData(double dt)
    {
        var (a, b, c) = (_adr[0], _adr[1], _adr[2]);
        bool va = a.Link[Cas].Validity == SensorValidity.Normal, vb = b.Link[Cas].Validity == SensorValidity.Normal;
        bool vc = c.Link[Cas].Validity == SensorValidity.Normal;
        _votedCas.Value = _vCas.Update(a.Out[Cas].Value, va, b.Out[Cas].Value, vb, c.Out[Cas].Value, vc, dt);
        _votedMach.Value = _vMach.Update(a.Out[Mach].Value, va, b.Out[Mach].Value, vb, c.Out[Mach].Value, vc, dt);
        _votedHp.Value = _vHp.Update(a.Out[Hp].Value, va, b.Out[Hp].Value, vb, c.Out[Hp].Value, vc, dt);
        _votedAlpha.Value = _vAlpha.Update(a.Out[Alpha].Value, a.AlphaValid.AsBool, b.Out[Alpha].Value, b.AlphaValid.AsBool,
            c.Out[Alpha].Value, c.AlphaValid.AsBool, dt);
        _speedValid.Value = (double)Worst(Consolidation(_vCas), Consolidation(_vMach));
        _altValid.Value = (double)Consolidation(_vHp);
        _alphaValid.Value = (double)Consolidation(_vAlpha);
        _adrDisagree.AsBool = _vCas.Disagree || _vMach.Disagree || _vAlpha.Disagree;
        for (int i = 0; i < 3; i++)
            _adr[i].Rejected.AsBool = _vCas.IsRejected(i) || _vMach.IsRejected(i) || _vHp.IsRejected(i) || _vAlpha.IsRejected(i);
    }

    /// <summary>The IR monitoring: attitude, body rates and load factors of the three IRs.</summary>
    private void VoteInertial(double dt)
    {
        var (a, b, c) = (_ir[0], _ir[1], _ir[2]);
        bool va = a.FastLink[Theta].Validity == SensorValidity.Normal, vb = b.FastLink[Theta].Validity == SensorValidity.Normal;
        bool vc = c.FastLink[Theta].Validity == SensorValidity.Normal;
        _votedTheta.Value = Vote(_vTheta, Theta, va, vb, vc, dt);
        _votedPhi.Value = Vote(_vPhi, Phi, va, vb, vc, dt);
        _votedP.Value = Vote(_vP, P, va, vb, vc, dt);
        _votedQ.Value = Vote(_vQ, Q, va, vb, vc, dt);
        _votedR.Value = Vote(_vR, R, va, vb, vc, dt);
        _votedNz.Value = Vote(_vNz, Nz, va, vb, vc, dt);
        _votedNy.Value = Vote(_vNy, Ny, va, vb, vc, dt);
        var validity = Consolidation(_vTheta);
        foreach (var m in (ReadOnlySpan<TriplexMonitor>)[_vPhi, _vP, _vQ, _vR, _vNz, _vNy])
            validity = Worst(validity, Consolidation(m));
        _irValid.Value = (double)validity;
        bool disagree = false;
        foreach (var m in (ReadOnlySpan<TriplexMonitor>)[_vTheta, _vPhi, _vP, _vQ, _vR, _vNz, _vNy])
            disagree |= m.Disagree;
        _irDisagree.AsBool = disagree;
        for (int i = 0; i < 3; i++)
        {
            bool rejected = false;
            foreach (var m in (ReadOnlySpan<TriplexMonitor>)[_vTheta, _vPhi, _vP, _vQ, _vR, _vNz, _vNy])
                rejected |= m.IsRejected(i);
            _ir[i].Rejected.AsBool = rejected;
        }
    }

    private double Vote(TriplexMonitor m, int word, bool va, bool vb, bool vc, double dt) =>
        m.Update(_ir[0].Fast[word].Value, va, _ir[1].Fast[word].Value, vb, _ir[2].Fast[word].Value, vc, dt);

    private void PublishIsis(double dt)
    {
        _isisAdc.Update(_isisPt.Value, _isisPs.Value, _isisTat.Value, double.NaN, Setting(_baroSettings[2], _baroStd[2]), dt);
        _oIsisCas.Value = _isisAdc.CasValid ? _isisAdc.CasKt : 0;
        _oIsisAlt.Value = _isisAdc.BaroAltitudeFt;
        _oIsisMach.Value = _isisAdc.Mach;
        _oIsisPitch.Value = _isisPitch.Value;
        _oIsisRoll.Value = _isisRoll.Value;
        _oIsisValid.Value = _isisFail.AsBool ? (double)SensorValidity.FailureWarning : _isisAhrsValid.Value;
    }
}
