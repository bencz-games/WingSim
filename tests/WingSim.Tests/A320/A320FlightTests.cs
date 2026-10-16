using WingSim.Core.Units;
using WingSim.FlightDynamics.Initialization;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// Flight-test style validation of the A320-214 flight model: stall speeds per configuration against VS1g, attitudes,
/// cruise. VS1g is the A320's reference stall speed (the maximum-lift speed at 1 g; VLS = 1.23 VS1g in the landing
/// configuration, V2 ≥ 1.13 VS1g, CS 25.103). Reference VS1g: the A320 FMGC tables of the FlightGear A320 family
/// (systems/a320-fmgc.json "/FMGC/internal/vs1g-conf-*", FCOM-derived), checked at CONF FULL against Airbus's own
/// final approach speed: 136 kt at 66 t [AC §3-5-0] = 1.23 × 110.6 kt; the table gives 111.1 kt there.
/// </summary>
public sealed class A320FlightTests(ITestOutputHelper output) : IDisposable
{
    private readonly SimHarness _sim = A320Harness.Create();

    public void Dispose() => _sim.Dispose();

    /// <summary>VS1g at 60 t per configuration from the FMGC table, kt.</summary>
    public static readonly Dictionary<string, double> Vs1gAt60t = new()
    {
        ["0"] = 150.81, ["1"] = 124.84, ["1+F"] = 117.97, ["2"] = 110.94, ["3"] = 109.10, ["FULL"] = 106.01,
    };

    /// <summary>
    /// VS1g from the trimmed maximum lift (CS 25.103(b): the 1 g speed of CLmax): at 60 t, CG 25 % MAC, the angle of attack
    /// swept with the THS re-trimming the pitching moment to zero at each step, the elevator neutral, as the A320's
    /// pitch trim does (normal law auto-trim; manual trim in direct law), the elevator taking over only beyond the
    /// THS's travel (quasi-steady aerodynamics), until the lift peaks. VS1g = √(2W/(ρ₀·S·CLmax)). Criterion ±3 % of the
    /// reference.
    /// </summary>
    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("1+F")]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("FULL")]
    public void Vs1gFromTrimmedMaximumLift(string conf)
    {
        A320Harness.Load(_sim, 60000, 25);
        A320Harness.SetConf(_sim, conf);
        double reference = Vs1gAt60t[conf];
        var trim = A320Harness.Trim(_sim, 1500, TrimSpeed.Kcas(1.3 * reference), gearDown: conf != "0");
        Assert.True(trim.Converged, trim.ToString());
        var (clMax, alphaAtMax, elevator) = TrimmedMaximumLift(_sim, trim);
        double weight = _sim["mass.total_kg"] * Units.StandardGravity;
        double vs1g = Math.Sqrt(2 * weight / (1.225 * 122.6 * clMax)) * Units.MpsToKnots;
        output.WriteLine($"CONF {conf,-4}: trimmed CLmax {clMax:0.000} at α {alphaAtMax:0.0}° (elevator {elevator:0.0}°, THS {_sim["surfaces.stabilizer.deg"]:0.0}°) → VS1g {vs1g:0.0} kt " +
                         $"(reference {reference:0.0}, {100 * (vs1g / reference - 1):+0.0;-0.0} %)");
        Assert.InRange(vs1g, 0.97 * reference, 1.03 * reference);
    }

    /// <summary>
    /// Maximum lift coefficient (reference area) trimmed in pitch by the THS with the elevator neutral (beyond the THS's
    /// 13.5° nose-up travel, by the elevator), at the trimmed condition's speed: returns CLmax, the α it occurs at (deg)
    /// and the pitch effector there (the elevator, deg; 0 while the THS trims).
    /// </summary>
    public static (double ClMax, double Alpha, double Elevator) TrimmedMaximumLift(SimHarness sim, TrimResult trim)
    {
        var probe = new WingSim.FlightDynamics.Analysis.AeroProbe(sim.Aircraft.FlightModel, sim.Aircraft.Instance.Variables, trim.State);
        double best = 0, bestAlpha = 0, bestElevator = 0;
        const double ThsNoseUp = -13.5, ThsNoseDown = 4; // bus: trailing edge down positive
        for (double alphaDeg = 4; alphaDeg <= 26; alphaDeg += 0.25)
        {
            double dAlpha = alphaDeg * Math.PI / 180 - probe.Alpha;
            WingSim.FlightDynamics.Analysis.AeroCoefficients At(double ths, double elevator) =>
                probe.WithSurfacesAt(dAlpha, ("surfaces.stabilizer.deg", ths), ("surfaces.elevator.L.deg", elevator), ("surfaces.elevator.R.deg", elevator));
            double ths = ThsNoseUp, elevator = 0;
            if (At(ThsNoseUp, 0).Pitch >= 0)
            {
                double lo = ThsNoseUp, hi = ThsNoseDown;
                for (int k = 0; k < 30; k++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (At(mid, 0).Pitch > 0) lo = mid; else hi = mid;
                }
                ths = lo;
            }
            else
            {
                double lo = -30, hi = 0;
                if (At(ThsNoseUp, lo).Pitch < 0)
                    break; // the full nose-up pitch control no longer holds this α
                for (int k = 0; k < 30; k++)
                {
                    double mid = 0.5 * (lo + hi);
                    if (At(ThsNoseUp, mid).Pitch > 0) lo = mid; else hi = mid;
                }
                elevator = lo;
            }
            double cl = At(ths, elevator).Lift;
            if (cl > best)
                (best, bestAlpha, bestElevator) = (cl, alphaDeg, elevator);
            else if (cl < best - 0.05)
                break; // past the stall
        }
        return (best, bestAlpha, bestElevator);
    }

    /// <summary>
    /// Flown like a stall-speed certification run (CS 25.103): trimmed level flight at 60 t, CG 25 % MAC, the speed
    /// bled off at 1 kt/s (thrust levers on a falling target speed) with the flight path held level, the pilot trimming the
    /// THS as the speed falls (the A320 trims its THS in every law; direct law: manual trim), until the wing can
    /// no longer hold it; the flown VS1g = the minimum of CAS/√n_z. Criteria: within ±5 % of the reference (a flown
    /// stall includes the dynamic lift overshoot of the entry; the trimmed CLmax above is the calibration), and the
    /// stall warning 5–15 % above the stall (CS 25.207).
    /// </summary>
    [Theory]
    [InlineData("0")]
    [InlineData("1")]
    [InlineData("1+F")]
    [InlineData("2")]
    [InlineData("3")]
    [InlineData("FULL")]
    public void StallSpeedsPerConf(string conf)
    {
        const double height = 1500;
        A320Harness.Load(_sim, 60000, 25);
        A320Harness.SetConf(_sim, conf);
        double reference = Vs1gAt60t[conf];
        var trim = A320Harness.Trim(_sim, height, TrimSpeed.Kcas(1.35 * reference), gearDown: conf != "0");
        Assert.True(trim.Converged, trim.ToString());
        double minIas = double.MaxValue, maxAlpha = 0, warningIas = double.NaN, nAtMin = 0;
        string atMin = "";
        // Entry rate 1 kt/s (CS 25.103(c)): the thrust levers fly a target CAS falling at 1 kt/s (down to idle).
        double v0 = _sim["airdata.ias_kt"], time = 0, thrustIntegral = A320Harness.LeverClimb * 0.4;
        for (int i = 0; i < 1500; i++)
        {
            _sim.Run(0.1, () =>
            {
                HoldLevel(height);
                double error = v0 - time - _sim["airdata.ias_kt"];
                thrustIntegral = Math.Clamp(thrustIntegral + 0.004 * error * _sim.StepSeconds, 0, A320Harness.LeverClimb);
                A320Harness.SetLevers(_sim, Math.Clamp(thrustIntegral + 0.03 * error, 0, A320Harness.LeverClimb));
                time += _sim.StepSeconds;
            });
            if (_sim["airdata.altitude_msl_m"] < height - 40)
                break;
            // CS 25.103(b): VS1g = VCLmax / √n_zw, the speed of maximum lift corrected to 1 g.
            double ias = _sim["airdata.ias_kt"];
            double v1g = ias / Math.Sqrt(Math.Max(_sim["motion.load_factor"], 0.3));
            if (_sim["motion.load_factor"] > 0.5 && v1g < minIas)
            {
                minIas = v1g;
                nAtMin = _sim["motion.load_factor"];
                atMin = FormattableString.Invariant(
                    $"alpha {_sim["airdata.alpha_deg"]:0.0}° pitch {_sim["attitude.pitch_deg"]:0.0}° stick {_sim["controls.pitch"]:0.00} elev {_sim["surfaces.elevator.L.deg"]:0.0}° THS {_sim["surfaces.stabilizer.deg"]:0.0}° wing CL {_sim["aero.wing.cl"]:0.00} sep {_sim["aero.wing.separation"]:0.00} stab sep {_sim["aero.stabilizer.separation"]:0.00}");
            }
            maxAlpha = Math.Max(maxAlpha, _sim["airdata.alpha_deg"]);
            if (double.IsNaN(warningIas) && _sim["warnings.stall"] >= 0.5)
                warningIas = v1g;
        }
        output.WriteLine($"CONF {conf}: VS1g {minIas:0.0} kt (reference {reference:0.0}, {100 * (minIas / reference - 1):+0.0;-0.0} %), n {nAtMin:0.00}, " +
                         $"max alpha {maxAlpha:0.0}°, warning at {warningIas:0.0} kt, mass {_sim["mass.total_kg"]:0}, CG {_sim["mass.cg_pct_mac"]:0.0} %; at the minimum: {atMin}");
        Assert.InRange(minIas, 0.95 * reference, 1.05 * reference);
        Assert.InRange(warningIas - minIas, Math.Max(5, 0.05 * minIas), 0.15 * minIas);
    }

    /// <summary>
    /// Cruise at FL350, M0.78, 64 t, CG 30 % MAC, ISA: trimmed, then held 2 minutes with the harness autopilot. The pitch
    /// attitude of a cruising A320 is ≈ 2–3° (FCOM/FCTM flight-path figures); the fuel flow is checked against the
    /// specific range in A320ClimbCruiseDescentTests.
    /// </summary>
    [Fact]
    public void CruiseAttitudeAtFl350Mach078()
    {
        A320Harness.Load(_sim, 64000, 30);
        A320Harness.SetConf(_sim, "0");
        var trim = A320Harness.Trim(_sim, 35000 * Units.FeetToMeters, TrimSpeed.FromMach(0.78), alphaGuessRad: 0.03, throttleGuess: 0.45, log: output.WriteLine);
        Assert.True(trim.Converged, trim.ToString());
        double pitch = trim.PitchRad * 180 / Math.PI;
        output.WriteLine($"FL350 M0.78 64 t: {trim}; THS {_sim["surfaces.stabilizer.deg"]:0.00}° (trim wheel {_sim["controls.stab_trim"]:0.00}° UP), " +
                         $"N1 {_sim["engines.1.n1_pct"]:0.0} %, FF {A320Harness.TotalFuelFlow(_sim):0} kg/h, wing CL {_sim["aero.wing.cl"]:0.000}");
        Assert.InRange(pitch, 1.5, 3.0);
    }

    /// <summary>
    /// Stabilised approach, CONF FULL, gear down, VLS + 5 kt on a 3° path at 60 t, CG 28 %: the A320 approach attitude is
    /// ≈ 2.5–3.5° nose up (FCTM; the flare needs only ≈ 2–3° more and the tail strikes at 11.7°).
    /// </summary>
    [Fact]
    public void ApproachAttitudeConfFull()
    {
        A320Harness.Load(_sim, 60000, 28);
        A320Harness.SetConf(_sim, "FULL");
        double vapp = 1.23 * Vs1gAt60t["FULL"] + 5;
        var trim = A320Harness.Trim(_sim, 300, TrimSpeed.Kcas(vapp), -3 * Math.PI / 180, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        double pitch = trim.PitchRad * 180 / Math.PI;
        output.WriteLine($"CONF FULL {vapp:0} KCAS, 3° path, 60 t: {trim}; THS {_sim["surfaces.stabilizer.deg"]:0.00}°, N1 {_sim["engines.1.n1_pct"]:0.0} %");
        Assert.InRange(pitch, 2.0, 4.0);
    }

    private double _pathIntegral;

    /// <summary>
    /// A test pilot holding level flight while the speed decays: the sidestick (direct law: elevator) flies the
    /// flight-path angle to zero with a small altitude correction (PI + pitch-rate damping), wings level, the trim wheel
    /// left alone so the stick shows the pull the stall needs.
    /// </summary>
    private void HoldLevel(double height)
    {
        double gamma = _sim["motion.flight_path_deg"] + 0.01 * (_sim["airdata.altitude_msl_m"] - height);
        _pathIntegral = Math.Clamp(_pathIntegral - gamma * 0.08 * _sim.StepSeconds, -1, 1);
        double stick = Math.Clamp(-0.12 * gamma + _pathIntegral - 0.05 * _sim["motion.q_dps"], -1, 1);
        _sim["controls.pitch"] = stick;
        // The pilot trims the stick force away as the speed bleeds off (direct law: USE MAN PITCH TRIM; the normal law's
        // auto-trim does the same up to α prot), at the THS's manual rate scale.
        _sim["controls.stab_trim"] = Math.Clamp(_sim["controls.stab_trim"] + stick * 0.25 * _sim.StepSeconds, -4, 13.5);
        _sim.HoldWingsLevel();
    }
}
