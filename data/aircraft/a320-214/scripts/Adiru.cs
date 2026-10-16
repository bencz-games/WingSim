using WingSim.Core.AirData;
using WingSim.Core.Geodesy;
using WingSim.Sdk.Avionics;
using WingSim.Sdk.Control;
using WingSim.Sdk.Scripting;

namespace A320;

/// <summary>
/// The A320's air data and inertial reference system (ADIRS, FCOM DSC-34-NAV; research 14 A4 §2.5, §4): three ADIRUs,
/// each an ADR (air data) and an IR (inertial), and the ISIS (standby instrument) on its own probes and sensors. The
/// physics of the probes, vanes and inertial units is in the flight model (<c>sensor.*</c> components); this is the
/// avionics, which differs between manufacturers:
/// <list type="bullet">
/// <item>ADR N: pitot N, static source N, AoA vane N, TAT probe 1 (ADR 1, 3) or 2, through an
/// <see cref="AirDataComputer"/> with the SSEC; outputs <c>adr.N.*</c> on the bus at ARINC 429 label rates.</item>
/// <item>Monitoring and voting (structure of the A320: each ADR compared with the other two; one that departs from the
/// median beyond the threshold for the confirmation time is rejected for the rest of the flight; with no two in
/// agreement the voting is impossible — what the fly-by-wire laws (A3) revert on). Thresholds [est] (not public):
/// 16 kt, 0.05 Mach, 500 ft, 5° of AoA, 1 s; BEA final report AF447 (2012) and D-AXLA (2010) for the structure.
/// Two equal and wrong ADRs out-vote the right one (XL888T: AoA 1 and 2 frozen).</item>
/// <item>IR N: <c>iru.N.*</c> → <c>ir.N.*</c>: attitude, rates and accelerations at 50 Hz, navigation at 10 Hz; magnetic
/// heading through the stored variation table of epoch <see cref="MagvarEpoch"/>; ground speed, track, inertial
/// vertical speed, wind with the ADR's TAS.</item>
/// <item>Altimeter settings: <c>instruments.capt|fo|stby.baro_hpa</c> and <c>.baro_std</c> (QNH, QFE or STD are only
/// settings); at a new flight they are set as the crew would: STD above FL180, else the QNH of the field below
/// (<c>weather.qnh_local_hpa</c> when the weather publishes it, else reduced from the static pressure as the ATIS's
/// barometer would).</item>
/// <item>Failures: <c>failures.adr.N</c>, <c>failures.isis</c> (1 = fault: outputs flagged).</item>
/// </list>
/// </summary>
public sealed class Adiru : AircraftScript
{
    /// <summary>Epoch of the IRs' stored magnetic variation table (a revision of the ADIRU software) [est].</summary>
    private const double MagvarEpoch = 2025.0;

    // SSEC of the ADRs [est]: what flight test calibrated, close to (not equal to) the airframe's error
    // (flight_model.json staticSources.positionError).
    private const double SsecA0 = -0.0095, SsecAlpha = -0.075, SsecMach2 = 0.0055, SsecFlap = -0.00019, SsecSlat = -0.00010;
    private const double CasThresholdKt = 16, MachThreshold = 0.05, AltThresholdFt = 500, AlphaThresholdDeg = 5, ConfirmS = 1;

    private sealed class Adr
    {
        public AirDataComputer Adc = null!;
        public VarRef Pt, Ps, Tat, Vane, Fail, Baro, BaroStd;
        public VarRef Cas, Mach, Alt, Hp, Vs, Tas, Sat, TatOut, Alpha, AlphaValid, Valid, Rejected;
        public ArincLink LCas = null!, LMach = null!, LAlt = null!, LHp = null!, LVs = null!, LTas = null!, LSat = null!, LTat = null!, LAlpha = null!;
        public double Disagree;
        public bool IsRejected;
    }

    private sealed class Ir
    {
        public VarRef Mode, AlignRemaining, Valid, Lat, Lon, Vn, Ve, Vd, Roll, Pitch, Heading, P, Q, R, Nx, Ny, Nz;
        public VarRef OTheta, OPhi, OHdgTrue, OHdgMag, OP, OQ, OR, ONx, ONy, ONz, OLat, OLon, OGs, OTrack, OVs, OWindDir, OWindKt, OMode, OAlign, OValid;
        public ArincLink[] Fast = null!, Nav = null!;
    }

    private readonly Adr[] _adr = new Adr[3];
    private readonly Ir[] _ir = new Ir[3];
    private AirDataComputer _isisAdc = null!;
    private VarRef _isisPt, _isisPs, _isisTat, _isisBaro, _isisBaroStd, _isisFail, _isisPitch, _isisRoll, _isisAhrsValid;
    private VarRef _oIsisCas, _oIsisAlt, _oIsisMach, _oIsisPitch, _oIsisRoll, _oIsisValid;
    private VarRef _votedCas, _votedMach, _votedAlt, _votedAlpha, _votedValid, _disagree;
    private VarRef _flap, _slat, _altMsl, _agl;
    private bool _haveQnh;
    private VarRef _qnh;
    private bool _settingsPending = true;
    private MagneticVariationTable _magvar = null!;
    private readonly VarRef[] _baroSettings = new VarRef[3], _baroStd = new VarRef[3];

    public override void OnLoad()
    {
        _magvar = MagneticVariationTable.FromWmm2025(MagvarEpoch);
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _slat = Context.GetVar("surfaces.slat.L.deg");
        _altMsl = Context.GetVar("airdata.altitude_msl_m");
        _agl = Context.GetVar("airdata.height_agl_m");
        _haveQnh = Context.Variables.TryResolve("weather.qnh_local_hpa", out _);
        if (_haveQnh)
            _qnh = Context.GetVar("weather.qnh_local_hpa");

        string[] side = ["capt", "fo", "capt"];
        string[] pitot = ["capt", "fo", "stby"];
        string[] tat = ["1", "2", "1"];
        string[] sides = ["capt", "fo", "stby"];
        for (int i = 0; i < 3; i++)
        {
            _baroSettings[i] = Context.DefineVar($"instruments.{sides[i]}.baro_hpa", "hPa", 1013.25, $"Altimeter setting ({sides[i]})");
            _baroStd[i] = Context.DefineVar($"instruments.{sides[i]}.baro_std", "bool", 0, $"Altimeter STD selected ({sides[i]})");
        }
        for (int i = 0; i < 3; i++)
        {
            int n = i + 1;
            string o = $"adr.{n}.";
            var a = new Adr
            {
                Adc = new AirDataComputer(0xAD00UL + (ulong)n)
                {
                    SsecA0 = SsecA0, SsecAlpha = SsecAlpha, SsecMach2 = SsecMach2,
                    VaneUpwash = 1.3, TatRecovery = 0.98,
                },
                Pt = Context.GetVar($"pitot.{pitot[i]}.pressure_pa"),
                Ps = Context.GetVar($"static.{pitot[i]}.pressure_pa"),
                Tat = Context.GetVar($"tat.{tat[i]}.temperature_k"),
                Vane = Context.GetVar($"aoa.{n}.angle_deg"),
                Fail = Context.DefineVar($"failures.adr.{n}", "", 0, $"ADR {n} fault (outputs flagged)"),
                Baro = Context.GetVar($"instruments.{side[i]}.baro_hpa"),
                BaroStd = Context.GetVar($"instruments.{side[i]}.baro_std"),
                Cas = Context.DefineVar(o + "cas_kt", "kt", 0, $"ADR {n} calibrated airspeed"),
                Mach = Context.DefineVar(o + "mach", "", 0, $"ADR {n} Mach"),
                Alt = Context.DefineVar(o + "alt_ft", "ft", 0, $"ADR {n} baro-corrected altitude ({side[i]} setting)"),
                Hp = Context.DefineVar(o + "pressure_alt_ft", "ft", 0, $"ADR {n} pressure altitude"),
                Vs = Context.DefineVar(o + "vs_fpm", "ft/min", 0, $"ADR {n} barometric vertical speed"),
                Tas = Context.DefineVar(o + "tas_kt", "kt", 0, $"ADR {n} true airspeed"),
                Sat = Context.DefineVar(o + "sat_c", "°C", 15, $"ADR {n} static air temperature"),
                TatOut = Context.DefineVar(o + "tat_c", "°C", 15, $"ADR {n} total air temperature"),
                Alpha = Context.DefineVar(o + "alpha_deg", "deg", 0, $"ADR {n} angle of attack"),
                AlphaValid = Context.DefineVar(o + "alpha_valid", "bool", 0, $"ADR {n} AoA computed (CAS ≥ 60 kt)"),
                Valid = Context.DefineVar(o + "valid", "", 0, $"ADR {n} SSM: 0 normal, 1 NCD, 2 failure warning"),
                Rejected = Context.DefineVar(o + "rejected", "bool", 0, $"ADR {n} rejected by the monitoring"),
                LCas = new ArincLink(16, 0.03), LMach = new ArincLink(16, 0.03), LAlt = new ArincLink(16, 0.03),
                LHp = new ArincLink(16, 0.03), LVs = new ArincLink(16, 0.03), LTas = new ArincLink(8, 0.03),
                LSat = new ArincLink(2, 0.05), LTat = new ArincLink(2, 0.05), LAlpha = new ArincLink(16, 0.03),
            };
            _adr[i] = a;

            string r = $"iru.{n}.", w = $"ir.{n}.";
            var ir = new Ir
            {
                Mode = Context.GetVar(r + "mode"), AlignRemaining = Context.GetVar(r + "align_remaining_s"), Valid = Context.GetVar(r + "valid"),
                Lat = Context.GetVar(r + "lat_deg"), Lon = Context.GetVar(r + "lon_deg"),
                Vn = Context.GetVar(r + "vn_mps"), Ve = Context.GetVar(r + "ve_mps"), Vd = Context.GetVar(r + "vd_mps"),
                Roll = Context.GetVar(r + "roll_deg"), Pitch = Context.GetVar(r + "pitch_deg"), Heading = Context.GetVar(r + "heading_true_deg"),
                P = Context.GetVar(r + "p_dps"), Q = Context.GetVar(r + "q_dps"), R = Context.GetVar(r + "r_dps"),
                Nx = Context.GetVar(r + "nx"), Ny = Context.GetVar(r + "ny"), Nz = Context.GetVar(r + "nz"),
                OTheta = Context.DefineVar(w + "theta_deg", "deg", 0, $"IR {n} pitch"),
                OPhi = Context.DefineVar(w + "phi_deg", "deg", 0, $"IR {n} bank"),
                OHdgTrue = Context.DefineVar(w + "hdg_true_deg", "deg", 0, $"IR {n} true heading"),
                OHdgMag = Context.DefineVar(w + "hdg_mag_deg", "deg", 0, $"IR {n} magnetic heading (stored variation table)"),
                OP = Context.DefineVar(w + "p_dps", "deg/s", 0, $"IR {n} roll rate"),
                OQ = Context.DefineVar(w + "q_dps", "deg/s", 0, $"IR {n} pitch rate"),
                OR = Context.DefineVar(w + "r_dps", "deg/s", 0, $"IR {n} yaw rate"),
                ONx = Context.DefineVar(w + "n_x", "g", 0, $"IR {n} longitudinal load factor"),
                ONy = Context.DefineVar(w + "n_y", "g", 0, $"IR {n} lateral load factor"),
                ONz = Context.DefineVar(w + "n_z", "g", 1, $"IR {n} normal load factor"),
                OLat = Context.DefineVar(w + "lat_deg", "deg", 0, $"IR {n} latitude"),
                OLon = Context.DefineVar(w + "lon_deg", "deg", 0, $"IR {n} longitude"),
                OGs = Context.DefineVar(w + "gs_kt", "kt", 0, $"IR {n} ground speed"),
                OTrack = Context.DefineVar(w + "track_deg", "deg", 0, $"IR {n} true track"),
                OVs = Context.DefineVar(w + "vs_fpm", "ft/min", 0, $"IR {n} inertial vertical speed"),
                OWindDir = Context.DefineVar(w + "wind_from_deg", "deg", 0, $"IR {n} wind direction (true, from)"),
                OWindKt = Context.DefineVar(w + "wind_kt", "kt", 0, $"IR {n} wind speed"),
                OMode = Context.DefineVar(w + "mode", "", 0, $"IR {n} mode: 0 OFF, 1 ALIGN, 2 NAV, 3 ATT, 4 FAULT"),
                OAlign = Context.DefineVar(w + "align_remaining_s", "s", 0, $"IR {n} alignment time left"),
                OValid = Context.DefineVar(w + "valid", "", 1, $"IR {n} SSM: 0 normal, 1 NCD, 2 failure warning"),
                Fast = new ArincLink[9], Nav = new ArincLink[9],
            };
            for (int k = 0; k < 9; k++)
            {
                ir.Fast[k] = new ArincLink(50, 0.02);
                ir.Nav[k] = new ArincLink(10, 0.05);
            }
            _ir[i] = ir;
        }

        _isisAdc = new AirDataComputer(0x1515UL) { SsecA0 = -0.008, SsecAlpha = -0.05, SsecMach2 = 0.004, TatRecovery = 1 };
        _isisPt = Context.GetVar("pitot.stby.pressure_pa");
        _isisPs = Context.GetVar("static.stby.pressure_pa");
        _isisTat = Context.GetVar("tat.1.temperature_k");
        _isisBaro = Context.GetVar("instruments.stby.baro_hpa");
        _isisBaroStd = Context.GetVar("instruments.stby.baro_std");
        _isisFail = Context.DefineVar("failures.isis", "", 0, "ISIS fault (flags on the standby instrument)");
        _isisPitch = Context.GetVar("iru.4.pitch_deg");
        _isisRoll = Context.GetVar("iru.4.roll_deg");
        _isisAhrsValid = Context.GetVar("iru.4.valid");
        _oIsisCas = Context.DefineVar("isis.cas_kt", "kt", 0, "ISIS airspeed");
        _oIsisAlt = Context.DefineVar("isis.alt_ft", "ft", 0, "ISIS altitude (standby setting)");
        _oIsisMach = Context.DefineVar("isis.mach", "", 0, "ISIS Mach");
        _oIsisPitch = Context.DefineVar("isis.pitch_deg", "deg", 0, "ISIS pitch");
        _oIsisRoll = Context.DefineVar("isis.roll_deg", "deg", 0, "ISIS bank");
        _oIsisValid = Context.DefineVar("isis.valid", "", 0, "ISIS SSM");

        _votedCas = Context.DefineVar("adr.voted.cas_kt", "kt", 0, "Median of the ADRs not rejected");
        _votedMach = Context.DefineVar("adr.voted.mach", "", 0, "Median Mach of the ADRs not rejected");
        _votedAlt = Context.DefineVar("adr.voted.alt_ft", "ft", 0, "Median altitude of the ADRs not rejected (captain setting)");
        _votedAlpha = Context.DefineVar("adr.voted.alpha_deg", "deg", 0, "Median AoA of the ADRs not rejected");
        _votedValid = Context.DefineVar("adr.voted.valid", "", 0, "SSM of the voted air data");
        _disagree = Context.DefineVar("adr.disagree", "bool", 0, "No two ADRs agree: voting impossible");
    }

    public override void OnReset()
    {
        foreach (var a in _adr)
        {
            a.Adc.Reset();
            a.Disagree = 0;
            a.IsRejected = false;
            a.Rejected.Value = 0;
        }
        _isisAdc.Reset();
        _settingsPending = true;
    }

    private static double Setting(VarRef baro, VarRef std) => std.AsBool ? 1013.25 : baro.Value;

    public override void OnSimulate(double dt)
    {
        double flapTerm = SsecFlap * _flap.Value + SsecSlat * _slat.Value;
        for (int i = 0; i < 3; i++)
        {
            var a = _adr[i];
            a.Adc.SsecConfiguration = flapTerm;
            a.Adc.Update(a.Pt.Value, a.Ps.Value, a.Tat.Value, a.Vane.Value, Setting(a.Baro, a.BaroStd), dt);
        }
        if (_settingsPending)
        {
            SetAltimeters();
            _settingsPending = false;
        }
        Vote(dt);
        for (int i = 0; i < 3; i++)
            PublishAdr(_adr[i], dt);
        for (int i = 0; i < 3; i++)
            PublishIr(_ir[i], _adr[i], dt);
        PublishIsis(dt);
    }

    /// <summary>The crew's settings at the start of a flight: STD above FL180, else the field's QNH.</summary>
    private void SetAltimeters()
    {
        var adc = _adr[0].Adc;
        double hp = adc.PressureAltitudeFt;
        bool std = hp > 18000;
        double qnh = 1013.25;
        if (!std)
        {
            if (_haveQnh && _qnh.Value > 800)
                qnh = _qnh.Value;
            else
            {
                // The field barometer below: the static pressure carried down to the ground hypsometrically with the
                // measured SAT and a standard lapse, reduced to sea level through the standard atmosphere (ICAO QNH).
                double dz = Math.Max(_agl.Value, 0);
                double elevation = _altMsl.Value - dz;
                double tMean = adc.SatC + 273.15 + 0.0065 * dz / 2;
                double pField = adc.StaticPressure * Math.Exp(9.80665 * dz / (287.05287 * tMean));
                double geopotential = 6356766.0 * elevation / (6356766.0 + elevation);
                qnh = Math.Round(StandardAirData.PressureAt(StandardAirData.PressureAltitude(pField) - geopotential) / 100);
            }
        }
        for (int i = 0; i < 3; i++)
        {
            _baroSettings[i].Value = qnh;
            _baroStd[i].AsBool = std;
        }
    }

    private static double Median(double a, double b, double c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

    /// <summary>The ADR monitoring: each ADR against the median of the three; a lasting outlier is rejected.</summary>
    private void Vote(double dt)
    {
        var x = _adr;
        double mCas = Median(x[0].Adc.CasKt, x[1].Adc.CasKt, x[2].Adc.CasKt);
        double mMach = Median(x[0].Adc.Mach, x[1].Adc.Mach, x[2].Adc.Mach);
        double mAlt = Median(x[0].Adc.PressureAltitudeFt, x[1].Adc.PressureAltitudeFt, x[2].Adc.PressureAltitudeFt);
        double mAlpha = Median(x[0].Adc.AlphaDeg, x[1].Adc.AlphaDeg, x[2].Adc.AlphaDeg);
        foreach (var a in x)
        {
            bool failed = a.Fail.AsBool;
            bool off = failed
                       || Math.Abs(a.Adc.CasKt - mCas) > CasThresholdKt
                       || Math.Abs(a.Adc.Mach - mMach) > MachThreshold
                       || Math.Abs(a.Adc.PressureAltitudeFt - mAlt) > AltThresholdFt
                       || (a.Adc.AlphaValid && Math.Abs(a.Adc.AlphaDeg - mAlpha) > AlphaThresholdDeg);
            a.Disagree = off ? a.Disagree + dt : 0;
            if (a.Disagree >= ConfirmS)
                a.IsRejected = true;
            a.Rejected.AsBool = a.IsRejected;
        }
        // Voted values: the median of the healthy ones (the mean of two, or the one left).
        Span<double> cas = stackalloc double[3], mach = stackalloc double[3], alt = stackalloc double[3], alpha = stackalloc double[3];
        int n = 0;
        foreach (var a in x)
        {
            if (a.IsRejected)
                continue;
            cas[n] = a.Adc.CasKt;
            mach[n] = a.Adc.Mach;
            alt[n] = a.Adc.BaroAltitudeFt;
            alpha[n] = a.Adc.AlphaDeg;
            n++;
        }
        _votedValid.Value = n >= 2 ? 0 : n == 1 ? 1 : 2;
        _disagree.AsBool = n < 2;
        if (n == 0)
            return;
        _votedCas.Value = Mid(cas, n);
        _votedMach.Value = Mid(mach, n);
        _votedAlt.Value = Mid(alt, n);
        _votedAlpha.Value = Mid(alpha, n);
    }

    private static double Mid(Span<double> v, int n) => n switch
    {
        1 => v[0],
        2 => 0.5 * (v[0] + v[1]),
        _ => Median(v[0], v[1], v[2]),
    };

    private static void Send(VarRef output, ArincLink link, double value, SensorValidity validity, double dt) =>
        output.Value = link.Update(value, validity, dt);

    private static void PublishAdr(Adr a, double dt)
    {
        var adc = a.Adc;
        var v = a.Fail.AsBool ? SensorValidity.FailureWarning : SensorValidity.Normal;
        a.Valid.Value = (double)v;
        Send(a.Cas, a.LCas, adc.CasValid ? adc.CasKt : 0, v, dt);
        Send(a.Mach, a.LMach, adc.Mach, v, dt);
        Send(a.Alt, a.LAlt, adc.BaroAltitudeFt, v, dt);
        Send(a.Hp, a.LHp, adc.PressureAltitudeFt, v, dt);
        Send(a.Vs, a.LVs, adc.VerticalSpeedFpm, v, dt);
        Send(a.Tas, a.LTas, adc.TasKt, v, dt);
        Send(a.Sat, a.LSat, adc.SatC, v, dt);
        Send(a.TatOut, a.LTat, adc.TatC, v, dt);
        Send(a.Alpha, a.LAlpha, adc.AlphaDeg, v, dt);
        a.AlphaValid.AsBool = adc.AlphaValid && v == SensorValidity.Normal;
    }

    private void PublishIr(Ir ir, Adr adr, double dt)
    {
        var v = (SensorValidity)(int)ir.Valid.Value;
        int mode = (int)ir.Mode.Value;
        bool nav = mode == 2;
        var navValidity = nav ? v : SensorValidity.NoComputedData;
        double hdg = ir.Heading.Value;
        double mag = (hdg - _magvar.VariationDeg(ir.Lat.Value, ir.Lon.Value) + 360) % 360;
        Send(ir.OTheta, ir.Fast[0], ir.Pitch.Value, v, dt);
        Send(ir.OPhi, ir.Fast[1], ir.Roll.Value, v, dt);
        Send(ir.OHdgTrue, ir.Fast[2], hdg, v, dt);
        Send(ir.OHdgMag, ir.Fast[3], mag, v, dt);
        Send(ir.OP, ir.Fast[4], ir.P.Value, v, dt);
        Send(ir.OQ, ir.Fast[5], ir.Q.Value, v, dt);
        Send(ir.OR, ir.Fast[6], ir.R.Value, v, dt);
        Send(ir.ONx, ir.Fast[7], ir.Nx.Value, v, dt);
        Send(ir.ONz, ir.Fast[8], ir.Nz.Value, v, dt);
        ir.ONy.Value = ir.Ny.Value;
        double vn = ir.Vn.Value, ve = ir.Ve.Value;
        double gs = Math.Sqrt(vn * vn + ve * ve);
        double track = gs > 0.5 ? (Math.Atan2(ve, vn) * 180 / Math.PI + 360) % 360 : hdg;
        // Wind = ground velocity − air velocity (TAS along the heading, horizontal).
        double tas = adr.Adc.TasKt / 1.943844;
        double h = hdg * Math.PI / 180;
        double wn = vn - tas * Math.Cos(h), we = ve - tas * Math.Sin(h);
        double windKt = Math.Sqrt(wn * wn + we * we) * 1.943844;
        double windFrom = (Math.Atan2(-we, -wn) * 180 / Math.PI + 360) % 360;
        Send(ir.OLat, ir.Nav[0], ir.Lat.Value, navValidity, dt);
        Send(ir.OLon, ir.Nav[1], ir.Lon.Value, navValidity, dt);
        Send(ir.OGs, ir.Nav[2], gs * 1.943844, navValidity, dt);
        Send(ir.OTrack, ir.Nav[3], track, navValidity, dt);
        Send(ir.OVs, ir.Nav[4], -ir.Vd.Value * 196.850394, navValidity, dt);
        Send(ir.OWindDir, ir.Nav[5], windFrom, navValidity, dt);
        Send(ir.OWindKt, ir.Nav[6], windKt, navValidity, dt);
        ir.OMode.Value = mode;
        ir.OAlign.Value = ir.AlignRemaining.Value;
        ir.OValid.Value = (double)v;
    }

    private void PublishIsis(double dt)
    {
        _isisAdc.Update(_isisPt.Value, _isisPs.Value, _isisTat.Value, double.NaN, Setting(_isisBaro, _isisBaroStd), dt);
        bool failed = _isisFail.AsBool;
        _oIsisCas.Value = _isisAdc.CasValid ? _isisAdc.CasKt : 0;
        _oIsisAlt.Value = _isisAdc.BaroAltitudeFt;
        _oIsisMach.Value = _isisAdc.Mach;
        _oIsisPitch.Value = _isisPitch.Value;
        _oIsisRoll.Value = _isisRoll.Value;
        _oIsisValid.Value = failed ? (double)SensorValidity.FailureWarning : _isisAhrsValid.Value;
    }
}
