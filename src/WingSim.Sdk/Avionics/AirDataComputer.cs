using WingSim.Core.AirData;
using WingSim.Core.Units;
using WingSim.Sdk.Control;

namespace WingSim.Sdk.Avionics;

/// <summary>
/// The computation of one air data computer (an Airbus ADR, a Boeing ADIRU's air data part, a standby instrument),
/// as a building block for package scripts (research 14 A4 §2.5): from the pressures its transducers read (the
/// <c>pitot.*</c>/<c>static.*</c> outputs of the flight model's <c>sensor.pitot_static</c>), the TAT probe and the AoA
/// vane, it derives what the crew and the systems use:
/// <list type="bullet">
/// <item>the transducers through <see cref="Sensor"/> stages (resolution, noise, a step of conversion delay);</item>
/// <item>the static source error correction (SSEC) the manufacturer calibrated in flight test,
/// Δp/q_c = a₀ + a_α·α + a_M2·M² + configuration, applied with the computer's own α and Mach (iterated once): what
/// is left is the residual position error the crew sees;</item>
/// <item>CAS, Mach, pressure altitude (geopotential), baro-corrected altitude for the side's setting, the vertical speed
/// from the pressure altitude rate through the instrument lag, SAT from the TAT and the Mach, TAS;</item>
/// <item>α from the vane through its calibration (offset and upwash), invalid below the computers' CAS threshold.</item>
/// </list>
/// Everything is in <see cref="StandardAirData"/> (ICAO standard atmosphere); allocation-free after construction.
/// </summary>
public sealed class AirDataComputer
{
    private readonly Sensor _total, _static;
    private double _vs, _previousHp, _hpFiltered;
    private bool _primed;

    /// <summary>Creates a computer.</summary>
    /// <param name="seed">Noise seed of its transducers.</param>
    public AirDataComputer(ulong seed)
    {
        // Digital pressure transducers (silicon resonant, the ADMs of an ADIRS): 0.1 Pa resolution, a few hundredths of
        // a pascal of noise, one step of conversion delay [est].
        _total = new Sensor(1, seed) { Quantum = 0.1, NoiseSigma = 0.03 };
        _static = new Sensor(1, seed ^ 0x5A5A_5A5A_5A5AUL) { Quantum = 0.1, NoiseSigma = 0.03 };
    }

    /// <summary>SSEC constant term (Δp/q_c).</summary>
    public double SsecA0 { get; set; }

    /// <summary>SSEC per radian of α.</summary>
    public double SsecAlpha { get; set; }

    /// <summary>SSEC per M².</summary>
    public double SsecMach2 { get; set; }

    /// <summary>SSEC increment of the current configuration (flaps, gear), set by the script each step.</summary>
    public double SsecConfiguration { get; set; }

    /// <summary>Vane calibration: aircraft α = (vane − offset)/upwash.</summary>
    public double VaneUpwash { get; set; } = 1;

    /// <summary>Vane calibration offset, deg.</summary>
    public double VaneOffsetDeg { get; set; }

    /// <summary>Recovery factor the computer assumes for its TAT probe.</summary>
    public double TatRecovery { get; set; } = 1;

    /// <summary>CAS below which α is not computed, kt (Airbus: 60 kt, BEA AF447 report).</summary>
    public double AlphaMinimumCasKt { get; set; } = 60;

    /// <summary>CAS below which the airspeed is not computed, kt (the bottom of the speed scale: 30 kt).</summary>
    public double CasMinimumKt { get; set; } = 30;

    /// <summary>Time constant of the vertical speed filter, s (the lag of a baro VSI) [est].</summary>
    public double VerticalSpeedTimeConstant { get; set; } = 1.0;

    /// <summary>Calibrated airspeed, kt.</summary>
    public double CasKt { get; private set; }

    /// <summary>The airspeed is above the scale's bottom.</summary>
    public bool CasValid { get; private set; }

    /// <summary>Mach number.</summary>
    public double Mach { get; private set; }

    /// <summary>Pressure altitude (geopotential, standard setting), ft.</summary>
    public double PressureAltitudeFt { get; private set; }

    /// <summary>Baro-corrected altitude for the setting of the last update, ft.</summary>
    public double BaroAltitudeFt { get; private set; }

    /// <summary>Barometric vertical speed, ft/min.</summary>
    public double VerticalSpeedFpm { get; private set; }

    /// <summary>True airspeed, kt.</summary>
    public double TasKt { get; private set; }

    /// <summary>Static air temperature, °C.</summary>
    public double SatC { get; private set; }

    /// <summary>Total air temperature, °C.</summary>
    public double TatC { get; private set; }

    /// <summary>Angle of attack of the aircraft, deg.</summary>
    public double AlphaDeg { get; private set; }

    /// <summary>The angle of attack is computed (CAS above the threshold).</summary>
    public bool AlphaValid { get; private set; }

    /// <summary>Corrected static pressure, Pa.</summary>
    public double StaticPressure { get; private set; }

    /// <summary>Clears the filters and the transducers' state (a new flight).</summary>
    public void Reset()
    {
        _primed = false;
        _vs = 0;
    }

    /// <summary>Computes one step.</summary>
    /// <param name="totalPressure">Pressure at the pitot transducer, Pa.</param>
    /// <param name="staticPressure">Pressure at the static transducer, Pa.</param>
    /// <param name="totalTemperatureK">Measured TAT, K.</param>
    /// <param name="vaneDeg">AoA vane angle, deg (NaN without a vane).</param>
    /// <param name="settingHpa">Altimeter setting, hPa (QNH, QFE or 1013.25 for STD).</param>
    /// <param name="dt">Step, s.</param>
    public void Update(double totalPressure, double staticPressure, double totalTemperatureK, double vaneDeg, double settingHpa, double dt)
    {
        if (!_primed)
        {
            _total.Reset(totalPressure);
            _static.Reset(staticPressure);
        }
        double pt = _total.Update(totalPressure, dt);
        double ps = _static.Update(staticPressure, dt);
        double alpha = double.IsNaN(vaneDeg) ? 0 : (vaneDeg - VaneOffsetDeg) / VaneUpwash;

        // SSEC with the computer's own Mach and α, iterated once on the corrected Mach.
        double qc = Math.Max(pt - ps, 0);
        double mach = StandardAirData.Mach(qc, ps);
        double alphaRad = alpha * Math.PI / 180;
        double psCorr = ps;
        for (int k = 0; k < 2; k++)
        {
            double ssec = SsecA0 + SsecAlpha * alphaRad + SsecMach2 * mach * mach + SsecConfiguration;
            psCorr = ps - qc * ssec;
            double qcCorr = Math.Max(pt - psCorr, 0);
            mach = StandardAirData.Mach(qcCorr, psCorr);
        }
        StaticPressure = psCorr;
        double qcFinal = Math.Max(pt - psCorr, 0);
        double cas = StandardAirData.CalibratedAirspeed(qcFinal) * Units.MpsToKnots;
        Mach = mach;
        CasKt = cas;
        CasValid = cas >= CasMinimumKt;
        double hp = StandardAirData.PressureAltitude(psCorr);
        PressureAltitudeFt = hp * Units.MetersToFeet;
        BaroAltitudeFt = StandardAirData.BaroCorrectedAltitude(psCorr, settingHpa * 100) * Units.MetersToFeet;

        // Vertical speed: the rate of the pressure altitude smoothed over a fifth of the instrument lag, then through the
        // instrument's first-order lag (two poles: the transducer's resolution does not reach the needle).
        if (!_primed || dt <= 0)
        {
            _previousHp = _hpFiltered = hp;
            _vs = 0;
        }
        else
        {
            double tauH = 0.2 * VerticalSpeedTimeConstant;
            _hpFiltered += (hp - _hpFiltered) * (1 - Math.Exp(-dt / tauH));
            double rate = (_hpFiltered - _previousHp) / dt;
            _previousHp = _hpFiltered;
            _vs += (rate - _vs) * (1 - Math.Exp(-dt / VerticalSpeedTimeConstant));
        }
        VerticalSpeedFpm = _vs * Units.MpsToFeetPerMinute;

        double tat = totalTemperatureK;
        double sat = StandardAirData.StaticTemperature(tat, mach, TatRecovery);
        SatC = sat - Units.CelsiusToKelvinOffset;
        TatC = tat - Units.CelsiusToKelvinOffset;
        TasKt = StandardAirData.TrueAirspeed(mach, sat) * Units.MpsToKnots;
        AlphaDeg = alpha;
        AlphaValid = !double.IsNaN(vaneDeg) && cas >= AlphaMinimumCasKt;
        _primed = true;
    }
}
