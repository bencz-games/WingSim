using WingSim.Core.AirData;
using WingSim.Core.Geodesy;
using WingSim.Core.Units;
using WingSim.Sdk.Avionics;
using WingSim.Sdk.Control;
using WingSim.Sdk.Scripting;

namespace B737Max8;

/// <summary>
/// The 737 MAX air data and inertial system (FCOM 10.10/11.20/34; research 14 A4 §2.5, §4): two ADIRUs (left: the
/// captain's pitot and static ports, the left AoA vane; right: the first officer's) and the integrated standby flight
/// display (ISFD) on the auxiliary pitot and the alternate static ports with its own attitude sensors. The probes,
/// vanes and inertial units are the flight model's <c>sensor.*</c> components; this is the avionics:
/// <list type="bullet">
/// <item>ADR of ADIRU N through an <see cref="AirDataComputer"/> with the SSEC: <c>adr.N.*</c> at ARINC 429 label rates.</item>
/// <item>No voting with two sources: the comparators of the display system raise IAS DISAGREE (5 kt for 5 s), ALT
/// DISAGREE (200 ft for 5 s) and AOA DISAGREE (10° for 10 s) as <c>warnings.*_disagree</c> (FCOM 10.10 [verificar]).</item>
/// <item>IR N: <c>iru.N.*</c> → <c>ir.N.*</c>, each word with the unit's validity of that part (attitude, heading,
/// position), magnetic heading through the stored variation table of epoch <see cref="MagvarEpoch"/>, ground speed,
/// track, inertial vertical speed, wind.</item>
/// <item>Altimeter settings <c>instruments.capt|fo|stby.baro_hpa</c> / <c>.baro_std</c>, set at a new flight as the crew
/// would: STD above FL180, else the QNH a station below reports (<c>weather.qnh_local_hpa</c>).</item>
/// <item>Failures: <c>failures.adr.N</c> (ADIRU air data fault), <c>failures.isfd</c>.</item>
/// </list>
/// </summary>
public sealed class Adiru : AircraftScript
{
    /// <summary>Epoch of the IRs' stored magnetic variation table [est].</summary>
    private const double MagvarEpoch = 2025.0;

    // SSEC of the ADIRUs [est] (no public Boeing data): close to the airframe's error in flight_model.json.
    private const double SsecA0 = -0.0085, SsecAlpha = -0.080, SsecMach2 = 0.0065, SsecFlap = -0.00017, SsecSlat = -0.00004;

    private sealed class Adr
    {
        public AirDataComputer Adc = null!;
        public VarRef Pt, Ps, Tat, Vane, Fail, Baro, BaroStd;
        public VarRef Cas, Mach, Alt, Hp, Vs, Tas, Sat, TatOut, Alpha, AlphaValid, Valid;
        public ArincLink LCas = null!, LMach = null!, LAlt = null!, LHp = null!, LVs = null!, LTas = null!, LSat = null!, LTat = null!, LAlpha = null!;
    }

    private sealed class Ir
    {
        public VarRef Mode, AlignRemaining, Valid, HdgValid, NavValid, Lat, Lon, Vn, Ve, Vd, Roll, Pitch, Heading, P, Q, R, Nx, Ny, Nz;
        public VarRef OTheta, OPhi, OHdgTrue, OHdgMag, OP, OQ, OR, ONx, ONy, ONz, OLat, OLon, OGs, OTrack, OVs, OWindDir, OWindKt, OMode, OAlign, OValid;
        public VarRef OHdgValid, ONavValid;
        public ArincLink[] Fast = null!, Nav = null!;
    }

    private readonly Adr[] _adr = new Adr[2];
    private readonly Ir[] _ir = new Ir[2];
    private AirDataComputer _isfdAdc = null!;
    private VarRef _isfdPt, _isfdPs, _isfdTat, _isfdBaro, _isfdBaroStd, _isfdFail, _isfdPitch, _isfdRoll, _isfdAhrsValid;
    private VarRef _oIsfdCas, _oIsfdAlt, _oIsfdMach, _oIsfdPitch, _oIsfdRoll, _oIsfdValid;
    private VarRef _iasDisagree, _altDisagree, _aoaDisagree;
    private double _iasTime, _altTime, _aoaTime;
    private VarRef _flap, _slat, _qnh;
    private bool _settingsPending = true;
    private MagneticVariationTable _magvar = null!;
    private readonly VarRef[] _baroSettings = new VarRef[3], _baroStd = new VarRef[3];

    public override void OnLoad()
    {
        _magvar = MagneticVariationTable.FromWmm2025(MagvarEpoch);
        _flap = Context.GetVar("surfaces.flap.L.deg");
        _slat = Context.GetVar("surfaces.slat.L.pct");
        _qnh = Context.GetVar("weather.qnh_local_hpa");

        string[] sides = ["capt", "fo", "stby"];
        for (int i = 0; i < 3; i++)
        {
            _baroSettings[i] = Context.DefineVar($"instruments.{sides[i]}.baro_hpa", "hPa", 1013.25, $"Altimeter setting ({sides[i]})");
            _baroStd[i] = Context.DefineVar($"instruments.{sides[i]}.baro_std", "bool", 0, $"Altimeter STD selected ({sides[i]})");
        }
        for (int i = 0; i < 2; i++)
        {
            int n = i + 1;
            string o = $"adr.{n}.", src = sides[i];
            _adr[i] = new Adr
            {
                Adc = new AirDataComputer(0x7300UL + (ulong)n)
                {
                    SsecA0 = SsecA0, SsecAlpha = SsecAlpha, SsecMach2 = SsecMach2, VaneUpwash = 1.3, TatRecovery = 0.98,
                },
                Pt = Context.GetVar($"pitot.{src}.pressure_pa"),
                Ps = Context.GetVar($"static.{src}.pressure_pa"),
                Tat = Context.GetVar("tat.1.temperature_k"),
                Vane = Context.GetVar($"aoa.{n}.angle_deg"),
                Fail = Context.DefineVar($"failures.adr.{n}", "", 0, $"ADIRU {n} air data fault (outputs flagged)"),
                Baro = _baroSettings[i],
                BaroStd = _baroStd[i],
                Cas = Context.DefineVar(o + "cas_kt", "kt", 0, $"ADIRU {n} calibrated airspeed"),
                Mach = Context.DefineVar(o + "mach", "", 0, $"ADIRU {n} Mach"),
                Alt = Context.DefineVar(o + "alt_ft", "ft", 0, $"ADIRU {n} baro-corrected altitude ({src} setting)"),
                Hp = Context.DefineVar(o + "pressure_alt_ft", "ft", 0, $"ADIRU {n} pressure altitude"),
                Vs = Context.DefineVar(o + "vs_fpm", "ft/min", 0, $"ADIRU {n} barometric vertical speed"),
                Tas = Context.DefineVar(o + "tas_kt", "kt", 0, $"ADIRU {n} true airspeed"),
                Sat = Context.DefineVar(o + "sat_c", "°C", 15, $"ADIRU {n} static air temperature"),
                TatOut = Context.DefineVar(o + "tat_c", "°C", 15, $"ADIRU {n} total air temperature"),
                Alpha = Context.DefineVar(o + "alpha_deg", "deg", 0, $"ADIRU {n} angle of attack"),
                AlphaValid = Context.DefineVar(o + "alpha_valid", "bool", 0, $"ADIRU {n} AoA computed"),
                Valid = Context.DefineVar(o + "valid", "", 0, $"ADIRU {n} air data SSM: 0 normal, 1 NCD, 2 failure warning"),
                LCas = new ArincLink(16, 0.03), LMach = new ArincLink(16, 0.03), LAlt = new ArincLink(16, 0.03),
                LHp = new ArincLink(16, 0.03), LVs = new ArincLink(16, 0.03), LTas = new ArincLink(8, 0.03),
                LSat = new ArincLink(2, 0.05), LTat = new ArincLink(2, 0.05), LAlpha = new ArincLink(16, 0.03),
            };

            string r = $"iru.{n}.", w = $"ir.{n}.";
            var ir = new Ir
            {
                Mode = Context.GetVar(r + "mode"), AlignRemaining = Context.GetVar(r + "align_remaining_s"), Valid = Context.GetVar(r + "valid"),
                HdgValid = Context.GetVar(r + "hdg_valid"), NavValid = Context.GetVar(r + "nav_valid"),
                Lat = Context.GetVar(r + "lat_deg"), Lon = Context.GetVar(r + "lon_deg"),
                Vn = Context.GetVar(r + "vn_mps"), Ve = Context.GetVar(r + "ve_mps"), Vd = Context.GetVar(r + "vd_mps"),
                Roll = Context.GetVar(r + "roll_deg"), Pitch = Context.GetVar(r + "pitch_deg"), Heading = Context.GetVar(r + "heading_true_deg"),
                P = Context.GetVar(r + "p_dps"), Q = Context.GetVar(r + "q_dps"), R = Context.GetVar(r + "r_dps"),
                Nx = Context.GetVar(r + "nx"), Ny = Context.GetVar(r + "ny"), Nz = Context.GetVar(r + "nz"),
                OTheta = Context.DefineVar(w + "theta_deg", "deg", 0, $"IRS {n} pitch"),
                OPhi = Context.DefineVar(w + "phi_deg", "deg", 0, $"IRS {n} bank"),
                OHdgTrue = Context.DefineVar(w + "hdg_true_deg", "deg", 0, $"IRS {n} true heading"),
                OHdgMag = Context.DefineVar(w + "hdg_mag_deg", "deg", 0, $"IRS {n} magnetic heading (stored variation table)"),
                OP = Context.DefineVar(w + "p_dps", "deg/s", 0, $"IRS {n} roll rate"),
                OQ = Context.DefineVar(w + "q_dps", "deg/s", 0, $"IRS {n} pitch rate"),
                OR = Context.DefineVar(w + "r_dps", "deg/s", 0, $"IRS {n} yaw rate"),
                ONx = Context.DefineVar(w + "n_x", "g", 0, $"IRS {n} longitudinal load factor"),
                ONy = Context.DefineVar(w + "n_y", "g", 0, $"IRS {n} lateral load factor"),
                ONz = Context.DefineVar(w + "n_z", "g", 1, $"IRS {n} normal load factor"),
                OLat = Context.DefineVar(w + "lat_deg", "deg", 0, $"IRS {n} latitude"),
                OLon = Context.DefineVar(w + "lon_deg", "deg", 0, $"IRS {n} longitude"),
                OGs = Context.DefineVar(w + "gs_kt", "kt", 0, $"IRS {n} ground speed"),
                OTrack = Context.DefineVar(w + "track_deg", "deg", 0, $"IRS {n} true track"),
                OVs = Context.DefineVar(w + "vs_fpm", "ft/min", 0, $"IRS {n} inertial vertical speed"),
                OWindDir = Context.DefineVar(w + "wind_from_deg", "deg", 0, $"IRS {n} wind direction (true, from)"),
                OWindKt = Context.DefineVar(w + "wind_kt", "kt", 0, $"IRS {n} wind speed"),
                OMode = Context.DefineVar(w + "mode", "", 0, $"IRS {n} mode: 0 OFF, 1 ALIGN, 2 NAV, 3 ATT, 4 FAULT"),
                OAlign = Context.DefineVar(w + "align_remaining_s", "s", 0, $"IRS {n} alignment time left"),
                OValid = Context.DefineVar(w + "valid", "", 0, $"IRS {n} attitude, rates and load factors sign/status: 0 normal, 1 NCD, 2 failure warning"),
                OHdgValid = Context.DefineVar(w + "hdg_valid", "", 0, $"IRS {n} heading sign/status"),
                ONavValid = Context.DefineVar(w + "nav_valid", "", 0, $"IRS {n} position and velocity sign/status"),
                Fast = new ArincLink[10], Nav = new ArincLink[7],
            };
            for (int k = 0; k < ir.Fast.Length; k++)
                ir.Fast[k] = new ArincLink(50, 0.02);
            for (int k = 0; k < ir.Nav.Length; k++)
                ir.Nav[k] = new ArincLink(10, 0.05);
            _ir[i] = ir;
        }

        _isfdAdc = new AirDataComputer(0x15FDUL) { SsecA0 = -0.008, SsecAlpha = -0.05, SsecMach2 = 0.005, TatRecovery = 1 };
        _isfdPt = Context.GetVar("pitot.aux.pressure_pa");
        _isfdPs = Context.GetVar("static.alt.pressure_pa");
        _isfdTat = Context.GetVar("tat.1.temperature_k");
        _isfdBaro = _baroSettings[2];
        _isfdBaroStd = _baroStd[2];
        _isfdFail = Context.DefineVar("failures.isfd", "", 0, "ISFD fault (flags on the standby display)");
        _isfdPitch = Context.GetVar("iru.3.pitch_deg");
        _isfdRoll = Context.GetVar("iru.3.roll_deg");
        _isfdAhrsValid = Context.GetVar("iru.3.valid");
        _oIsfdCas = Context.DefineVar("isfd.cas_kt", "kt", 0, "ISFD airspeed");
        _oIsfdAlt = Context.DefineVar("isfd.alt_ft", "ft", 0, "ISFD altitude (standby setting)");
        _oIsfdMach = Context.DefineVar("isfd.mach", "", 0, "ISFD Mach");
        _oIsfdPitch = Context.DefineVar("isfd.pitch_deg", "deg", 0, "ISFD pitch");
        _oIsfdRoll = Context.DefineVar("isfd.roll_deg", "deg", 0, "ISFD bank");
        _oIsfdValid = Context.DefineVar("isfd.valid", "", 0, "ISFD SSM");

        _iasDisagree = Context.DefineVar("warnings.ias_disagree", "bool", 0, "IAS DISAGREE: captain and F/O airspeeds differ by 5 kt for 5 s");
        _altDisagree = Context.DefineVar("warnings.alt_disagree", "bool", 0, "ALT DISAGREE: altitudes differ by 200 ft for 5 s");
        _aoaDisagree = Context.DefineVar("warnings.aoa_disagree", "bool", 0, "AOA DISAGREE: AoA vanes differ by 10° for 10 s");
    }

    public override void OnReset() => Restart();

    /// <summary>
    /// The placement is complete: the words and the computers start again from the start state the flight model
    /// published, and the crew's altimeter settings are chosen for that state.
    /// </summary>
    public override void OnPlaced() => Restart();

    private void Restart()
    {
        foreach (var a in _adr)
        {
            a.Adc.Reset();
            foreach (var link in (ReadOnlySpan<ArincLink>)[a.LCas, a.LMach, a.LAlt, a.LHp, a.LVs, a.LTas, a.LSat, a.LTat, a.LAlpha])
                link.Clear();
        }
        foreach (var ir in _ir)
        {
            foreach (var link in ir.Fast)
                link.Clear();
            foreach (var link in ir.Nav)
                link.Clear();
        }
        _isfdAdc.Reset();
        _iasTime = _altTime = _aoaTime = 0;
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
        Compare(dt);
        for (int i = 0; i < 2; i++)
        {
            PublishAdr(_adr[i], dt);
            PublishIr(_ir[i], _adr[i], dt);
        }
        PublishIsfd(dt);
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

    /// <summary>The display system's comparators between the left and right air data.</summary>
    private void Compare(double dt)
    {
        var l = _adr[0].Adc;
        var r = _adr[1].Adc;
        bool airborne = l.CasKt > 50 || r.CasKt > 50;
        _iasTime = airborne && Math.Abs(l.CasKt - r.CasKt) > 5 ? _iasTime + dt : 0;
        _altTime = Math.Abs(l.PressureAltitudeFt - r.PressureAltitudeFt) > 200 ? _altTime + dt : 0;
        _aoaTime = l.AlphaValid && r.AlphaValid && Math.Abs(l.AlphaDeg - r.AlphaDeg) > 10 ? _aoaTime + dt : 0;
        _iasDisagree.AsBool = _iasTime >= 5;
        _altDisagree.AsBool = _altTime >= 5;
        _aoaDisagree.AsBool = _aoaTime >= 10;
    }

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
        var headingValidity = (SensorValidity)(int)ir.HdgValid.Value;
        var navValidity = (SensorValidity)(int)ir.NavValid.Value;
        int mode = (int)ir.Mode.Value;
        double hdg = ir.Heading.Value;
        double mag = (hdg - _magvar.VariationDeg(ir.Lat.Value, ir.Lon.Value) + 360) % 360;
        Send(ir.OTheta, ir.Fast[0], ir.Pitch.Value, v, dt);
        Send(ir.OPhi, ir.Fast[1], ir.Roll.Value, v, dt);
        Send(ir.OHdgTrue, ir.Fast[2], hdg, headingValidity, dt);
        Send(ir.OHdgMag, ir.Fast[3], mag, headingValidity, dt);
        Send(ir.OP, ir.Fast[4], ir.P.Value, v, dt);
        Send(ir.OQ, ir.Fast[5], ir.Q.Value, v, dt);
        Send(ir.OR, ir.Fast[6], ir.R.Value, v, dt);
        Send(ir.ONx, ir.Fast[7], ir.Nx.Value, v, dt);
        Send(ir.ONz, ir.Fast[8], ir.Nz.Value, v, dt);
        Send(ir.ONy, ir.Fast[9], ir.Ny.Value, v, dt);
        double vn = ir.Vn.Value, ve = ir.Ve.Value;
        double gs = Math.Sqrt(vn * vn + ve * ve);
        double track = gs > 0.5 ? (Math.Atan2(ve, vn) * 180 / Math.PI + 360) % 360 : hdg;
        double tas = adr.Adc.TasKt / Units.MpsToKnots;
        double h = hdg * Math.PI / 180;
        double wn = vn - tas * Math.Cos(h), we = ve - tas * Math.Sin(h);
        Send(ir.OLat, ir.Nav[0], ir.Lat.Value, navValidity, dt);
        Send(ir.OLon, ir.Nav[1], ir.Lon.Value, navValidity, dt);
        Send(ir.OGs, ir.Nav[2], gs * Units.MpsToKnots, navValidity, dt);
        Send(ir.OTrack, ir.Nav[3], track, navValidity, dt);
        Send(ir.OVs, ir.Nav[4], -ir.Vd.Value * Units.MpsToFeetPerMinute, navValidity, dt);
        Send(ir.OWindDir, ir.Nav[5], (Math.Atan2(-we, -wn) * 180 / Math.PI + 360) % 360, navValidity, dt);
        Send(ir.OWindKt, ir.Nav[6], Math.Sqrt(wn * wn + we * we) * Units.MpsToKnots, navValidity, dt);
        ir.OMode.Value = mode;
        ir.OAlign.Value = ir.AlignRemaining.Value;
        ir.OValid.Value = (double)ir.Fast[0].Validity;
        ir.OHdgValid.Value = (double)ir.Fast[2].Validity;
        ir.ONavValid.Value = (double)ir.Nav[0].Validity;
    }

    private void PublishIsfd(double dt)
    {
        _isfdAdc.Update(_isfdPt.Value, _isfdPs.Value, _isfdTat.Value, double.NaN, Setting(_isfdBaro, _isfdBaroStd), dt);
        _oIsfdCas.Value = _isfdAdc.CasValid ? _isfdAdc.CasKt : 0;
        _oIsfdAlt.Value = _isfdAdc.BaroAltitudeFt;
        _oIsfdMach.Value = _isfdAdc.Mach;
        _oIsfdPitch.Value = _isfdPitch.Value;
        _oIsfdRoll.Value = _isfdRoll.Value;
        _oIsfdValid.Value = _isfdFail.AsBool ? (double)SensorValidity.FailureWarning : _isfdAhrsValid.Value;
    }
}
