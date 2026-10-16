using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Propulsion;

namespace WingSim.Tests.Performance;

/// <summary>
/// Ambient and loading conditions of one take-off. The airport pressure altitude is set exactly (QNH 1013.25 at
/// a field of that elevation), as the Boeing airport-planning charts are drawn against pressure altitude.
/// </summary>
/// <param name="PressureAltitudeFt">Field pressure altitude (= elevation, QNH 1013.25), ft.</param>
/// <param name="OatC">Outside air temperature, °C.</param>
/// <param name="MassKg">Brake-release gross mass, kg.</param>
/// <param name="FlapsDeg">Take-off flap detent: 1, 5, 10, 15 or 25.</param>
/// <param name="DewPointC">Dew point, °C (NaN: dry air).</param>
/// <param name="HeadwindKt">Steady headwind component, kt (negative: tailwind).</param>
/// <param name="CrosswindKt">Steady crosswind from the right, kt.</param>
/// <param name="Slope">Runway gradient, rise over run along the take-off direction (+ uphill).</param>
/// <param name="Rwycc">Runway condition code (6 dry).</param>
/// <param name="ContaminantDepthMm">Standing water / slush depth, mm.</param>
public sealed record TakeoffConditions(
    double PressureAltitudeFt,
    double OatC,
    double MassKg,
    int FlapsDeg = 5,
    double DewPointC = double.NaN,
    double HeadwindKt = 0,
    double CrosswindKt = 0,
    double Slope = 0,
    int Rwycc = 6,
    double ContaminantDepthMm = 0)
{
    /// <summary>Conditions on an ISA + <paramref name="isaDeviation"/> day at <paramref name="pressureAltitudeFt"/>.</summary>
    public static TakeoffConditions Isa(double pressureAltitudeFt, double isaDeviation, double massKg, int flapsDeg = 5) =>
        new(pressureAltitudeFt, StandardAtmosphere.Temperature(pressureAltitudeFt * Units.FeetToMeters) - Units.CelsiusToKelvinOffset + isaDeviation,
            massKg, flapsDeg);

    public double FieldElevation => PressureAltitudeFt * Units.FeetToMeters;

    public double IsaDeviation => OatC + Units.CelsiusToKelvinOffset - StandardAtmosphere.Temperature(FieldElevation);

    public override string ToString() =>
        FormattableString.Invariant($"{PressureAltitudeFt:0} ft, {OatC:0.#} °C (ISA{IsaDeviation:+0;-0}), {MassKg / 1000:0.0} t, F{FlapsDeg}");
}

/// <summary>
/// AFM-style take-off speeds from the weight and flaps (KCAS). VSR from the 737 MAX 8 stall-speed table of
/// docs/research/02 §3.7 (Vref40 = 141 kt at MLW, scaled with √W; the WingSim stall itself is validated against it
/// in <c>B737FlightTests.StallSpeed</c>); V2 = 1.13·VSR (14 CFR 25.107(b)(1)); VR such that V2 is reached at the
/// screen (V2 − VR ≈ 6–8 kt, the 737-800 FCOM spread quoted in the same table); V1 ≥ VMCG.
/// </summary>
public readonly record struct TakeoffSpeeds(double Vsr, double Vr, double V2)
{
    /// <summary>VMCG, KCAS [est]: not published for the 737-8; 737-800/26K figures are 104–111 kt.</summary>
    public const double Vmcg = 107;

    /// <summary>VSR at MTOW (82 644 kg), KCAS, per take-off flap (docs/research/02 §3.7; F10 interpolated, F25 extrapolated).</summary>
    public static double VsrAtMtow(int flaps) => flaps switch
    {
        1 => 160,
        5 => 144,
        10 => 142.5,
        15 => 141,
        25 => 135,
        _ => throw new ArgumentOutOfRangeException(nameof(flaps), flaps, "take-off flaps are 1, 5, 10, 15 or 25"),
    };

    public static TakeoffSpeeds For(double massKg, int flaps)
    {
        double vsr = VsrAtMtow(flaps) * Math.Sqrt(massKg / 82644);
        double v2 = Math.Max(1.13 * vsr, 1.10 * 108); // 25.107(b): also ≥ 1.1 VMCA (VMCA ≈ 108 kt, doc 01 §4.3)
        double spread = Math.Clamp(8 - 2 * (massKg - 60000) / 20000, 5, 9);
        return new TakeoffSpeeds(vsr, Math.Max(v2 - spread, 1.05 * 108), v2);
    }
}

/// <summary>
/// What the take-off harness needs to know about an aircraft: its package, where its main wheels are (the 35 ft screen),
/// the AFM-style speeds and VMCG, how the load sheet, flaps and trim are set, how an engine fails and how the ground
/// spoilers are deployed on a rejected take-off, the rotation technique. <see cref="B737"/> is the default.
/// </summary>
public sealed class TakeoffProfile
{
    public required string PackageId { get; init; }

    /// <summary>Centre of the main-gear axle line at the tyre bottom (fully extended struts), body axes, m.</summary>
    public required Vec3d MainGearCentre { get; init; }

    /// <summary>V-speeds (KCAS) for a mass and a flap setting.</summary>
    public required Func<double, int, TakeoffSpeeds> Speeds { get; init; }

    /// <summary>VMCG, KCAS: the lowest V1.</summary>
    public required double Vmcg { get; init; }

    /// <summary>Load sheet (payload and fuel to the conditions' gross mass) on the parked aircraft's bus, before the placement.</summary>
    public required Action<SimHarness, TakeoffConditions> Load { get; init; }

    /// <summary>Flap lever and take-off trim for the conditions (the systems then run until the flaps have travelled).</summary>
    public required Action<SimHarness, TakeoffConditions> Configure { get; init; }

    /// <summary>Sudden failure of engine 1 (the left one).</summary>
    public required Action<SimHarness> FailEngine1 { get; init; }

    /// <summary>The crew's rejected take-off action on the spoilers (the 737's lever to UP; automatic on the A320).</summary>
    public required Action<SimHarness> RejectSpoilers { get; init; }

    /// <summary>Gear retraction after the screen.</summary>
    public Action<SimHarness> GearUp { get; init; } = sim => sim["controls.gear.lever"] = 0;

    /// <summary>Overall gear position (0 up).</summary>
    public string GearPositionVar { get; init; } = "gear.position";

    /// <summary>Pitch attitude targets of the rotation (deg) with all engines and one engine out, and the rotation rate (deg/s).</summary>
    public double RotationTargetAeo { get; init; } = 15.0;

    public double RotationTargetOei { get; init; } = 12.5;

    public double RotationRate { get; init; } = 2.5;

    /// <summary>
    /// The pilot's rotation input, the column or sidestick fraction the rotation starts from before the pilot corrects
    /// on the attitude (A320: the FCTM's 2/3 back stick).
    /// </summary>
    public double RotationStick { get; init; } = 0.35;

    /// <summary>Gross mass above which the aircraft is parked lighter and fuelled up gradually (the step load at placement), kg.</summary>
    public double ParkMass { get; init; } = 72000;

    /// <summary>Simultaneous take-offs a field-length computation flies (−1: unbounded).</summary>
    public int MaxParallelism { get; init; } = -1;

    private static readonly int[] B737FlapDetents = [0, 1, 2, 5, 10, 15, 25, 30, 40];

    /// <summary>The 737 MAX 8 (the harness's original aircraft).</summary>
    public static readonly TakeoffProfile B737 = new()
    {
        PackageId = SimHarness.DefaultPackage,
        MainGearCentre = new Vec3d(-19.745, 0, 3.98),
        Speeds = TakeoffSpeeds.For,
        Vmcg = TakeoffSpeeds.Vmcg,
        Load = (sim, c) =>
        {
            // Load sheet: fuel for the trip, the rest payload (cabin/cargo 85/15), gross mass exact.
            double fuel = Math.Clamp(c.MassKg - 45000 - 6000, 6000, 15000);
            double payload = Math.Max(0, c.MassKg - 45000 - fuel);
            sim["payload.cabin.kg"] = 0.85 * payload;
            sim["payload.cargo.kg"] = 0.15 * payload;
        },
        Configure = (sim, c) =>
        {
            sim["controls.flaps.lever"] = Array.IndexOf(B737FlapDetents, c.FlapsDeg);
            sim["controls.stab_trim"] = 5.0;
        },
        FailEngine1 = sim => sim["controls.engine.1.fuel_control"] = 0,
        RejectSpoilers = sim => sim["controls.speedbrake.lever"] = 1.2,
    };

}

/// <summary>Result of one simulated take-off segment.</summary>
public sealed class TakeoffRunResult
{
    /// <summary>Distance from brake release to the 35 ft screen (go) or to the stop (incl. the 2 s allowance), m.</summary>
    public double Distance { get; set; } = double.NaN;
    public double LiftoffDistance { get; set; } = double.NaN;
    public double VrDistance { get; set; } = double.NaN;
    public double V1Kcas { get; set; } = double.NaN;
    public double V1Distance { get; set; } = double.NaN;
    public double LiftoffKcas { get; set; } = double.NaN;
    public double LiftoffKtas { get; set; } = double.NaN;
    public double ScreenKcas { get; set; } = double.NaN;
    public double LiftoffTime { get; set; } = double.NaN;
    public double BrakeReleaseThrustN { get; set; }
    public double BrakeReleaseN1 { get; set; }
    public double BrakeReleaseN1Max { get; set; }
    public double DensityRatio { get; set; }
    public double MassKg { get; set; }

    /// <summary>Gross second-segment climb gradient (energy corrected, gear up, take-off flaps, V2, one engine out).</summary>
    public double SecondSegmentGradient { get; set; } = double.NaN;
    public double MaxPitchOnGround { get; set; }
    public bool TailStrike { get; set; }

    /// <summary>The continued take-off could not climb to the screen height (sank back onto the runway).</summary>
    public bool FailedToClimb { get; set; }
    public double MaxHeadingDeviation { get; set; }
}

/// <summary>A FAR 25 take-off field length with its parts (m).</summary>
public sealed record FieldLength(
    TakeoffConditions Conditions,
    TakeoffSpeeds Speeds,
    double V1,
    double AllEngineDistance,
    double OneEngineDistance,
    double AccelerateStopDistance,
    double SecondSegmentGradient,
    TakeoffRunResult AllEngines)
{
    /// <summary>14 CFR 25.121(b): a twin needs a 2.4 % gross second-segment gradient.</summary>
    public const double MinimumSecondSegment = 0.024;

    /// <summary>The take-off weight is limited by the second-segment climb at this flap setting.</summary>
    public bool ClimbLimited => !(SecondSegmentGradient >= MinimumSecondSegment);

    /// <summary>14 CFR 25.113 / 25.109: the longest of 115 % AEO distance, OEI distance and accelerate-stop (balanced).</summary>
    public double Required => Math.Max(1.15 * AllEngineDistance, Math.Max(OneEngineDistance, AccelerateStopDistance));

    public override string ToString() => FormattableString.Invariant(
        $"{Conditions}: FAR {Required:0} m (AEO×1.15 {1.15 * AllEngineDistance:0}, OEI {OneEngineDistance:0}, ASD {AccelerateStopDistance:0}); ") + FormattableString.Invariant(
        $"V1 {V1:0} VR {Speeds.Vr:0} V2 {Speeds.V2:0} KCAS, VLOF {AllEngines.LiftoffKcas:0} KCAS / {AllEngines.LiftoffKtas:0} KTAS, ") + FormattableString.Invariant(
        $"σ {AllEngines.DensityRatio:0.000}, N1 {AllEngines.BrakeReleaseN1:0.0} %, thrust {AllEngines.BrakeReleaseThrustN / 1000:0.0} kN/eng, 2nd seg {SecondSegmentGradient:P2}");
}

/// <summary>
/// Flies AFM-style take-offs of the 737 MAX 8 in the full simulation: standing start with take-off thrust set on
/// the brakes (N1 from the EEC rating, as the autothrottle sets it), rotation at VR at ≈2.5°/s, 35 ft screen
/// height of the main wheels (14 CFR 25.113); engine failure at V_EF for the continued and rejected cases
/// (25.109: 1 s recognition to V1, then idle, maximum manual braking and spoilers, plus 2 s at V1; no reverse
/// credit). The balanced V1 is found where the continued and rejected distances meet.
/// </summary>
public static class TakeoffHarness
{
    private const double Dt = SimHarness.Dt;
    private const double ScreenHeight = 35 * Units.FeetToMeters;

    /// <summary>Builds a harness at the field with the given weather and loading, parked with flaps set.</summary>
    public static SimHarness Prepare(TakeoffConditions c, Action<SimHarness>? setup = null, TakeoffProfile? profile = null)
    {
        profile ??= TakeoffProfile.B737;
        var atmosphere = new AtmosphereModel();
        double oat = c.OatC + Units.CelsiusToKelvinOffset;
        double dew = double.IsNaN(c.DewPointC) ? double.NaN : c.DewPointC + Units.CelsiusToKelvinOffset;
        atmosphere.SetColumn(AtmosphereColumn.FromQnh([new AtmosphereLevel(c.FieldElevation, oat, dew)], StandardAtmosphere.SeaLevelPressure, c.FieldElevation));
        var wind = new WindModel();
        if (c.HeadwindKt != 0 || c.CrosswindKt != 0)
        {
            // Runway 09: a headwind blows from the east (090°), a crosswind from the right from the south (180°).
            double north = c.CrosswindKt, east = -c.HeadwindKt; // wind velocity (towards), kt
            double speed = Math.Sqrt(north * north + east * east) * Units.KnotsToMps;
            double from = Math.Atan2(-east, -north);
            wind.BoundaryLayer = BoundaryLayer.Default with { Height = 0 };
            wind.SetLayers([new WindLayer(0, MathUtil.Wrap2Pi(from), speed)]);
        }
        var sim = new SimHarness(SimHarness.Airport, Math.PI / 2, c.FieldElevation, atmosphere, wind, 6000, 240, profile.PackageId);
        setup?.Invoke(sim);
        if (c.Slope != 0)
            sim.World.SetGradient(Math.PI / 2, c.Slope);

        profile.Load(sim, c);
        var mass = sim.Aircraft.FlightModel.Mass;
        mass.SyncFromBus();

        sim["runway.rwycc"] = c.Rwycc;
        sim["runway.contaminant_depth_mm"] = c.ContaminantDepthMm;
        // PlaceOnGround drops the aircraft onto extended struts: above ~75 t the step load overshoots the main-gear
        // ultimate load and collapses a leg. Park lighter and fuel up gradually, as a real load-up happens.
        double ParkMass = profile.ParkMass;
        mass.SetGrossMass(Math.Min(c.MassKg, ParkMass));
        sim.Aircraft.PlaceOnGround(SimHarness.Airport with { Height = c.FieldElevation }, Math.PI / 2);
        if (c.MassKg > ParkMass)
        {
            sim["controls.parking_brake"] = 1;
            for (int k = 1; k <= 40; k++)
            {
                mass.SetGrossMass(ParkMass + (c.MassKg - ParkMass) * k / 40);
                sim.Run(0.1);
            }
        }
        profile.Configure(sim, c);
        sim["controls.parking_brake"] = 1;
        // Flap travel (≤ 22 s to F25) through the package systems alone, then a short settle of the whole aircraft.
        for (int i = 0; i < 25 * 240; i++)
            sim.Aircraft.Instance.Simulate(Dt);
        sim.Run(1);
        return sim;
    }

    /// <summary>Kind of take-off run.</summary>
    public enum RunKind
    {
        AllEngines,
        Continued,
        Rejected,
    }

    /// <summary>
    /// One take-off: all engines, continued after an engine failure at <paramref name="vEfKcas"/>, or rejected at
    /// the V1 that follows it. <paramref name="secondSegment"/> keeps flying a continued take-off to measure the
    /// second-segment gradient. <paramref name="trace"/> is called every <paramref name="traceSteps"/> steps.
    /// </summary>
    public static TakeoffRunResult Run(TakeoffConditions c, RunKind kind, double vEfKcas = double.NaN, bool secondSegment = false,
        TakeoffSpeeds? speedsOverride = null, Action<SimHarness, double>? trace = null, Action<SimHarness>? setup = null,
        TakeoffProfile? profile = null, int traceSteps = 120)
    {
        profile ??= TakeoffProfile.B737;
        using var sim = Prepare(c, setup, profile);
        var speeds = speedsOverride ?? profile.Speeds(c.MassKg, c.FlapsDeg);
        var r = new TakeoffRunResult();
        var engines = sim.Aircraft.FlightModel.Components.OfType<TurbofanComponent>().ToArray();

        // Take-off thrust on the brakes (FCTM: stabilise, then TO/GA; here the full N1 limit is set and stabilised).
        SetTakeoffThrust(sim, engines, 1.0);
        for (int i = 0; i < 9 * 240; i++)
        {
            SetTakeoffThrust(sim, engines, 1.0);
            sim.Aircraft.Step(Dt);
        }
        r.BrakeReleaseThrustN = sim["engines.1.thrust_n"];
        r.BrakeReleaseN1 = sim["engines.1.n1_pct"];
        r.BrakeReleaseN1Max = sim["engines.1.n1_max_pct"];
        r.DensityRatio = sim.Aircraft.FlightModel.CurrentStep.Air.DensityRatio;
        r.MassKg = sim["mass.total_kg"];
        sim["controls.parking_brake"] = 0;

        double start = AlongTrack(sim);
        double heading0 = sim["attitude.heading_deg"];
        double t = 0, vrTime = double.NaN, failTime = double.NaN, v1Time = double.NaN, liftoffTime = double.NaN, gearUpTime = double.NaN;
        bool failed = false, rejected = false, gearUp = false;
        double rudderIntegral = 0, segStartH = double.NaN, segStartE = double.NaN, segStartS = double.NaN, pitchHold = double.NaN;
        while (t < 200)
        {
            double ias = sim["airdata.ias_kt"];
            double dist = AlongTrack(sim) - start;

            if (kind != RunKind.AllEngines && !failed && ias >= vEfKcas)
            {
                failed = true;
                failTime = t;
                profile.FailEngine1(sim); // sudden failure of the left engine
            }
            if (failed && double.IsNaN(v1Time) && t >= failTime + 1.0)
            {
                v1Time = t;
                r.V1Kcas = ias;
                r.V1Distance = dist;
                if (kind == RunKind.Rejected)
                {
                    rejected = true;
                    sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
                    sim["controls.brakes.left"] = sim["controls.brakes.right"] = 1;
                    profile.RejectSpoilers(sim);
                    r.Distance = 2.0 * sim["motion.groundspeed_kt"] * Units.KnotsToMps; // 25.109(a): 2 s at V1
                }
            }

            if (rejected)
            {
                if (sim["motion.groundspeed_kt"] < 0.5)
                {
                    r.Distance += dist;
                    return r;
                }
            }
            else
            {
                SetTakeoffThrust(sim, engines, 1.0, failed ? 1 : 0);
            }

            // Directional control: rudder (and nosewheel through the pedals) tracks the centre line — the runway
            // heading, corrected by up to 3° towards the centre line while on the ground.
            double steer = 0;
            if (sim["gear.main.L.wow"] > 0.5 && sim.World.TryLocate(sim.Aircraft.State.PositionEcef, out var loc))
                steer = Math.Clamp(-0.6 * loc.CrossTrack, -3, 3);
            double headingError = MathUtil.WrapPi((heading0 + steer - sim["attitude.heading_deg"]) * MathUtil.DegToRad) * MathUtil.RadToDeg;
            r.MaxHeadingDeviation = Math.Max(r.MaxHeadingDeviation,
                Math.Abs(MathUtil.WrapPi((heading0 - sim["attitude.heading_deg"]) * MathUtil.DegToRad) * MathUtil.RadToDeg));
            bool airborneOei = failed && !double.IsNaN(liftoffTime) && t > liftoffTime + 1;
            if (airborneOei)
            {
                // One engine out in the air (FCTM / AC 25-7D): rudder centres the slip (β → 0) and the wings bank
                // ≈ 2.5° towards the live engine, the minimum-drag technique the AFM climb data assume.
                double beta = sim["airdata.beta_deg"];
                rudderIntegral = Math.Clamp(rudderIntegral + beta * 0.08 * Dt, -1, 1);
                sim["controls.yaw"] = Math.Clamp(0.25 * beta - 0.4 * sim["motion.r_dps"] + rudderIntegral, -1, 1);
            }
            else
            {
                rudderIntegral = Math.Clamp(rudderIntegral + headingError * 0.05 * Dt, -0.6, 0.6);
                sim["controls.yaw"] = Math.Clamp(0.5 * headingError - 0.6 * sim["motion.r_dps"] + rudderIntegral, -1, 1);
            }

            bool onGround = sim["gear.main.L.wow"] > 0.5 || sim["gear.main.R.wow"] > 0.5;
            if (!rejected && double.IsNaN(vrTime) && ias >= speeds.Vr)
            {
                vrTime = t;
                r.VrDistance = dist;
            }
            if (!double.IsNaN(vrTime))
            {
                double target = failed ? profile.RotationTargetOei : profile.RotationTargetAeo;
                // Rotation, then the attitude is held until the 35 ft screen (FCTM: one engine out ≈ 12.5°); only
                // then does the pitch fly the climb speed.
                if (double.IsNaN(liftoffTime) || t < liftoffTime + 3 || double.IsNaN(r.Distance))
                {
                    sim.Rotate(Math.Min(target, profile.RotationRate * (t - vrTime)), profile.RotationStick);
                }
                else
                {
                    // Airborne: pitch flies the speed (V2 + 10 all engines, V2 one engine out), wings level.
                    double targetIas = !failed ? speeds.V2 + 10 : double.IsNaN(r.ScreenKcas) ? speeds.V2 : Math.Max(speeds.V2, r.ScreenKcas);
                    if (double.IsNaN(pitchHold))
                        pitchHold = sim["attitude.pitch_deg"];
                    // PI on the speed error (a pure integrator lets the phugoid trade height for speed).
                    double speedError = Math.Clamp(ias - targetIas, -10, 10);
                    pitchHold = Math.Clamp(pitchHold + 0.15 * speedError * Dt, 2, 18);
                    sim.HoldPitch(Math.Clamp(pitchHold + 0.6 * speedError, 2, 18));
                    if (airborneOei)
                    {
                        double bankError = 2.5 - sim["attitude.roll_deg"]; // live engine 2 is on the right
                        sim["controls.roll"] = Math.Clamp(0.12 * bankError - 0.1 * sim["motion.p_dps"], -1, 1);
                    }
                }
            }
            else if (!rejected)
            {
                sim["controls.pitch"] = 0;
                sim["controls.roll"] = Math.Clamp(-0.05 * sim["attitude.roll_deg"], -1, 1);
            }
            if (onGround)
            {
                r.MaxPitchOnGround = Math.Max(r.MaxPitchOnGround, sim["attitude.pitch_deg"]);
                r.TailStrike |= sim["damage.tail"] > 0;
            }

            if (!rejected && onGround && !double.IsNaN(liftoffTime) && t > liftoffTime + 1.5 && double.IsNaN(r.Distance))
            {
                // Back on the runway before the screen: no one-engine climb at this weight/flap/ambient.
                r.FailedToClimb = true;
                r.Distance = double.PositiveInfinity;
                r.SecondSegmentGradient = -0.01;
                return r;
            }
            if (!rejected && !onGround && double.IsNaN(liftoffTime))
            {
                liftoffTime = t;
                r.LiftoffTime = t;
                r.LiftoffDistance = dist;
                r.LiftoffKcas = ias;
                r.LiftoffKtas = sim["airdata.tas_mps"] * Units.MpsToKnots;
            }
            if (!rejected && double.IsNaN(r.Distance) && !double.IsNaN(liftoffTime) && MainGearHeight(sim, profile) >= ScreenHeight)
            {
                r.Distance = dist;
                r.ScreenKcas = ias;
                if (!secondSegment)
                    return r;
            }
            if (secondSegment && !double.IsNaN(r.Distance))
            {
                // Gear up at the screen (positive rate); the second segment is flown gear up at V2, take-off flaps.
                if (!gearUp)
                {
                    gearUp = true;
                    profile.GearUp(sim);
                }
                if (double.IsNaN(gearUpTime) && sim[profile.GearPositionVar] < 0.01)
                    gearUpTime = t;
                if (!double.IsNaN(gearUpTime) && double.IsNaN(segStartH) && t >= gearUpTime + 8)
                {
                    segStartH = sim["airdata.altitude_msl_m"];
                    double tas = sim["airdata.tas_mps"];
                    segStartE = tas * tas / (2 * Units.StandardGravity);
                    segStartS = dist;
                }
                // Gradient over 30 s (about a phugoid period), from 8 s after the gear is up (or until a climb-limited aircraft sinks back to 5 m), energy corrected.
                if (!double.IsNaN(segStartH) && (t >= gearUpTime + 38 || MainGearHeight(sim, profile) < 5))
                {
                    double tas = sim["airdata.tas_mps"];
                    double energy = sim["airdata.altitude_msl_m"] - segStartH + tas * tas / (2 * Units.StandardGravity) - segStartE;
                    r.SecondSegmentGradient = energy / Math.Max(1, dist - segStartS);
                    return r;
                }
                if (double.IsNaN(segStartH) && MainGearHeight(sim, profile) < 2)
                {
                    r.SecondSegmentGradient = -0.01; // sank back to the runway before the gear was up
                    return r;
                }
            }

            if (trace is not null && (int)Math.Round(t / Dt) % traceSteps == 0)
                trace(sim, t);
            sim.Aircraft.Step(Dt);
            t += Dt;
        }
        throw new InvalidOperationException(FormattableString.Invariant(
            $"take-off did not complete: {c} {kind} V_EF {vEfKcas:0}: IAS {sim["airdata.ias_kt"]:0} kt, gear height {MainGearHeight(sim, profile):0.0} m, ") +
            FormattableString.Invariant($"pitch {sim["attitude.pitch_deg"]:0.0}°, liftoff t {liftoffTime:0.0} s, VR t {vrTime:0.0} s, VS {sim["airdata.vs_fpm"]:0} fpm, along {AlongTrack(sim) - start:0} m"));
    }

    /// <summary>
    /// Sets the thrust levers so each running engine flies <paramref name="fraction"/> of its EEC take-off N1
    /// (what the autothrottle does in TO/GA); <paramref name="failedEngine"/> (1-based, 0 none) is left alone.
    /// </summary>
    private static void SetTakeoffThrust(SimHarness sim, TurbofanComponent[] engines, double fraction, int failedEngine = 0)
    {
        for (int i = 0; i < engines.Length; i++)
        {
            if (i + 1 == failedEngine)
                continue;
            sim[$"controls.throttle.{i + 1}"] = fraction >= 1 ? 1 : engines[i].ThrottleForN1(fraction * engines[i].N1Limit);
        }
    }

    private static double AlongTrack(SimHarness sim) =>
        sim.World.TryLocate(sim.Aircraft.State.PositionEcef, out var loc) ? loc.AlongTrack : double.NaN;

    /// <summary>Height of the main-gear wheels (centre of the axle line, tyre bottom) above the runway, m.</summary>
    private static double MainGearHeight(SimHarness sim, TakeoffProfile profile)
    {
        var s = sim.Aircraft.State;
        var offset = profile.MainGearCentre - sim.Aircraft.FlightModel.Mass.Cg;
        var point = s.PositionEcef + s.BodyToEcef.Rotate(offset);
        return sim.World.Query(point).HeightAboveGround;
    }

    /// <summary>
    /// The FAR take-off field length: AEO distance, then the balanced V1 by a secant search on V_EF of
    /// (continued − rejected) distance, with V1 limited to [VMCG, VR].
    /// </summary>
    public static FieldLength FieldLength(TakeoffConditions c, TakeoffProfile? profile = null)
    {
        profile ??= TakeoffProfile.B737;
        var p = profile;
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = p.MaxParallelism };
        var speeds = p.Speeds(c.MassKg, c.FlapsDeg);
        TakeoffRunResult aeo = null!, goLow = null!, goHigh = null!, stopLow = null!, stopHigh = null!;
        double vLow = 0, vHigh = 0;
        for (int pass = 0; pass < 3; pass++)
        {
            var s = speeds;
            vLow = Math.Max(p.Vmcg - 3, s.Vr - 22);
            vHigh = s.Vr - 6;
            double lo = vLow, hi = vHigh;
            Parallel.Invoke(parallel,
                () => aeo = Run(c, RunKind.AllEngines, speedsOverride: s, profile: p),
                () => goLow = Run(c, RunKind.Continued, lo, speedsOverride: s, profile: p),
                () => goHigh = Run(c, RunKind.Continued, hi, speedsOverride: s, profile: p),
                () => stopLow = Run(c, RunKind.Rejected, lo, speedsOverride: s, profile: p),
                () => stopHigh = Run(c, RunKind.Rejected, hi, speedsOverride: s, profile: p));
            // 25.107(e): VR must give V2 by the screen with an engine out; raise it when the continued take-off
            // reaches 35 ft slower (hot and high, where the one-engine acceleration is low).
            double deficit = s.V2 - Math.Min(goLow.FailedToClimb ? double.PositiveInfinity : goLow.ScreenKcas,
                goHigh.FailedToClimb ? double.PositiveInfinity : goHigh.ScreenKcas);
            if (double.IsInfinity(deficit) || double.IsNaN(deficit))
                break;
            if (deficit <= 0.5)
                break;
            speeds = s with { Vr = Math.Min(s.Vr + deficit + 0.5, s.V2) };
        }

        if (goHigh.FailedToClimb)
        {
            // Climb limited even with the latest engine failure: no field length exists at this flap setting.
            return new FieldLength(c, speeds, double.NaN, aeo.Distance, double.PositiveInfinity, stopHigh.Distance, -0.01, aeo);
        }
        double fLow = goLow.Distance - stopLow.Distance, fHigh = goHigh.Distance - stopHigh.Distance;
        double vEf = goLow.FailedToClimb || fLow == fHigh ? vHigh : vLow - fLow * (vHigh - vLow) / (fHigh - fLow);
        vEf = Math.Clamp(vEf, p.Vmcg - 3, speeds.Vr - 4);
        TakeoffRunResult go = null!, stop = null!;
        var sp = speeds;
        Parallel.Invoke(parallel,
            () => go = Run(c, RunKind.Continued, vEf, secondSegment: true, speedsOverride: sp, profile: p),
            () => stop = Run(c, RunKind.Rejected, vEf, speedsOverride: sp, profile: p));
        return new FieldLength(c, speeds, stop.V1Kcas, aeo.Distance, go.Distance, stop.Distance, go.SecondSegmentGradient, aeo);
    }

    /// <summary>
    /// The shortest field length over the given take-off flaps whose second-segment gradient meets 25.121(b), as
    /// the airport-planning charts use the optimum flap setting; if every setting is climb limited, the one with
    /// the best gradient (flagged by <see cref="FieldLength.ClimbLimited"/>).
    /// </summary>
    public static FieldLength OptimumFieldLength(TakeoffConditions c, IReadOnlyList<int> flaps, TakeoffProfile? profile = null)
    {
        var results = new FieldLength[flaps.Count];
        var parallel = new ParallelOptions { MaxDegreeOfParallelism = (profile ?? TakeoffProfile.B737).MaxParallelism };
        Parallel.For(0, flaps.Count, parallel, i => results[i] = FieldLength(c with { FlapsDeg = flaps[i] }, profile));
        FieldLength? best = null;
        foreach (var r in results)
        {
            if (!r.ClimbLimited && (best is null || r.Required < best.Required))
                best = r;
        }
        if (best is not null)
            return best;
        best = results[0];
        foreach (var r in results)
        {
            if (r.SecondSegmentGradient > best.SecondSegmentGradient)
                best = r;
        }
        return best;
    }
}
