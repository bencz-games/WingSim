using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Propulsion;
using WingSim.Packages.Performance;

namespace WingSim.FlightDynamics.Performance;

/// <summary>What the crew enters in the take-off performance page (runway, weather, weight).</summary>
/// <param name="RunwayAvailable">Take-off distance available from the line-up point, m.</param>
/// <param name="PressureAltitudeFt">Field pressure altitude, ft.</param>
/// <param name="OatC">Outside air temperature, °C.</param>
/// <param name="HeadwindKt">Reported headwind component, kt (negative: tailwind).</param>
/// <param name="SlopePercent">Runway slope along the take-off direction, % (+ uphill).</param>
/// <param name="Rwycc">Runway condition code: 6 dry, 5 wet, ≤ 4 contaminated.</param>
/// <param name="Mass">Take-off mass, kg.</param>
/// <param name="CgX">Take-off CG, body x (m); NaN = unknown (the trim is given for the reference CG).</param>
public sealed record TakeoffInput(double RunwayAvailable, double PressureAltitudeFt, double OatC, double HeadwindKt, double SlopePercent,
    int Rwycc, double Mass, double CgX = double.NaN);

/// <summary>Performance of one flap setting for the input.</summary>
/// <param name="Flap">The flap setting.</param>
/// <param name="Required">FAR take-off field length at the take-off mass, corrected, m.</param>
/// <param name="ClimbGradient">One-engine second-segment gross gradient at the take-off mass.</param>
/// <param name="FieldLimitMass">Largest mass whose field length fits the runway, kg.</param>
/// <param name="ClimbLimitMass">Largest mass with the minimum second-segment gradient, kg.</param>
/// <param name="V1">Decision speed, KIAS.</param>
/// <param name="Vr">Rotation speed, KIAS.</param>
/// <param name="V2">Take-off safety speed, KIAS.</param>
/// <param name="StabTrim">Take-off stabilizer trim for the CG, cockpit units (NaN without trim data).</param>
public sealed record TakeoffFlapResult(TakeoffFlapDefinition Flap, double Required, double ClimbGradient, double FieldLimitMass,
    double ClimbLimitMass, double V1, double Vr, double V2, double StabTrim = double.NaN)
{
    /// <summary>Performance-limited mass: the lower of field and climb limits.</summary>
    public double LimitMass => Math.Min(FieldLimitMass, ClimbLimitMass);

    /// <summary>What limits the mass: "field" or "climb".</summary>
    public string Limit => FieldLimitMass <= ClimbLimitMass ? "field" : "climb";
}

/// <summary>The take-off performance for an input: every flap setting, the selected one and the advice.</summary>
public sealed class TakeoffResult
{
    public required TakeoffInput Input { get; init; }
    public required IReadOnlyList<TakeoffFlapResult> Flaps { get; init; }

    /// <summary>The flap setting the speeds and limits below are for (the requested one, else the recommendation).</summary>
    public required TakeoffFlapResult Selected { get; init; }

    /// <summary>The smallest flap setting that allows the mass (or the one with the highest limit if none does).</summary>
    public required TakeoffFlapResult Recommended { get; init; }

    /// <summary>The take-off mass is within the selected setting's performance limit and the structural maximum.</summary>
    public bool WithinLimits => Input.Mass <= Selected.LimitMass && Input.Mass <= MaximumMass && Contaminated is false;

    /// <summary>Structural maximum take-off mass, kg.</summary>
    public double MaximumMass { get; init; }

    /// <summary>The runway is contaminated (RWYCC ≤ 4): no AFM data, the result is that of a dry runway and not valid.</summary>
    public bool Contaminated { get; init; }

    /// <summary>Highest assumed temperature (whole °C, as entered in the FMC) that still meets every limit with the selected flaps; null when no reduction is possible.</summary>
    public double? AssumedTemperatureC { get; init; }

    /// <summary>The take-off CG in % of the mean aerodynamic chord (NaN when unknown).</summary>
    public double CgPercentMac { get; init; } = double.NaN;

    /// <summary>Full take-off thrust (all engines, static) at the field's pressure altitude and OAT, N.</summary>
    public double FullThrust { get; init; }

    /// <summary>
    /// The thrust the selected speeds are for, N: the full rating, or the reduced thrust the assumed temperature sets at the
    /// real OAT (AC 25-13) when <see cref="AssumedTemperatureC"/> is given.
    /// </summary>
    public double TakeoffThrust { get; init; }
}

/// <summary>
/// AFM-style take-off performance calculator over a package's <see cref="TakeoffPerformanceDefinition"/> and its
/// engines (the static take-off thrust comes from the engine components themselves, so flat rating, temperature
/// lapse and altitude are those the simulation flies). Speeds: VSR ∝ √W, V2 = max(1.13 VSR, 1.1 VMCA),
/// VR = V2 − spread, balanced V1 = VR − offset (≥ VMCG). The spread is the speed gained between rotation and the screen
/// height, which grows with the excess thrust: the package's table (against mass, at the sea-level ISA thrust) is read
/// at the mass with the same thrust-to-weight ratio, so a hot, high or reduced-thrust take-off rotates closer to V2 (the
/// higher V1/VR of the hot and high columns of the Boeing speed tables). The selected setting's speeds are for the thrust
/// actually set: the assumed temperature's reduced thrust when there is one. Field length and climb gradient: the package's fitted
/// models, corrected for wind (50 % headwind / 150 % tailwind), slope and a wet runway. The limit masses are found
/// by bisection on the same models. Not used in the simulation step (allocates its results).
/// </summary>
public sealed class TakeoffPerformanceModel
{
    private const double G = 9.80665;
    private readonly TurbofanComponent[] _engines;
    private readonly LookupTable1D? _spread;
    private readonly LookupTable1D? _trimByCg;
    private readonly double _maxSpread = DefaultRotationSpread;

    /// <summary>V2 − VR without a package table, kt.</summary>
    private const double DefaultRotationSpread = 7;

    /// <summary>
    /// Smallest V2 − VR, kt [est]: some speed is always gained from rotation to the screen height (the lowest spreads of
    /// the Boeing speed tables, heavy and hot, are 1–2 kt).
    /// </summary>
    private const double MinimumRotationSpread = 1;

    private TakeoffPerformanceModel(TakeoffPerformanceDefinition definition, TurbofanComponent[] engines)
    {
        Definition = definition;
        _engines = engines;
        if (definition.RotationSpread is { Length: >= 2 } s)
        {
            // Extended linearly beyond the heaviest entry: a reduced-thrust or hot-day take-off has the thrust-to-weight
            // ratio of a heavier aircraft at the reference thrust (see Speeds).
            _spread = new LookupTable1D(s.Select(p => p[0]).ToArray(), s.Select(p => p[1]).ToArray(), extrapolateLinearly: true);
            _maxSpread = s.Max(p => p[1]);
        }
        if (definition.TrimByCg is { Count: >= 2 } t)
            _trimByCg = new LookupTable1D(t.Select(p => p[0]).ToArray(), t.Select(p => p[1]).ToArray());
        ReferenceThrust = StaticThrust(0, StandardAtmosphere.SeaLevelTemperature);
    }

    public TakeoffPerformanceDefinition Definition { get; }

    /// <summary>Total static take-off thrust at sea level ISA, N.</summary>
    public double ReferenceThrust { get; }

    public static TakeoffPerformanceModel Create(TakeoffPerformanceDefinition definition, IReadOnlyList<TurbofanComponent> engines)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(engines);
        if (engines.Count == 0)
            throw new ArgumentException("take-off performance needs the aircraft's turbofan engines", nameof(engines));
        if (definition.Flaps.Count == 0 || !(definition.ReferenceMass > 0))
            throw new ArgumentException("take-off performance needs a reference mass and at least one flap setting", nameof(definition));
        return new TakeoffPerformanceModel(definition, [.. engines]);
    }

    /// <summary>Total static take-off thrust, N, at a pressure altitude and OAT (optionally reduced to an assumed temperature).</summary>
    public double StaticThrust(double pressureAltitudeFt, double oatK, double assumedK = double.NaN)
    {
        double sum = 0;
        foreach (var e in _engines)
            sum += e.StaticTakeoffThrust(pressureAltitudeFt, oatK, assumedK);
        return sum;
    }

    /// <summary>Dry-air density ratio σ at a pressure altitude and temperature.</summary>
    public static double DensityRatio(double pressureAltitudeFt, double oatK) =>
        StandardAtmosphere.Pressure(pressureAltitudeFt * Units.FeetToMeters) / StandardAtmosphere.SeaLevelPressure
        * StandardAtmosphere.SeaLevelTemperature / oatK;

    /// <summary>Performance for <paramref name="input"/>; <paramref name="flapName"/> selects a flap setting (null: the recommended one).</summary>
    public TakeoffResult Compute(TakeoffInput input, string? flapName = null)
    {
        ArgumentNullException.ThrowIfNull(input);
        double oatK = input.OatC + Units.CelsiusToKelvinOffset;
        double thrust = StaticThrust(input.PressureAltitudeFt, oatK);
        double sigma = DensityRatio(input.PressureAltitudeFt, oatK);
        var results = new List<TakeoffFlapResult>(Definition.Flaps.Count);
        foreach (var flap in Definition.Flaps)
            results.Add(Evaluate(flap, input, thrust, sigma));

        TakeoffFlapResult? recommended = null;
        foreach (var r in results)
        {
            if (input.Mass <= r.LimitMass)
            {
                recommended = r;
                break;
            }
        }
        recommended ??= results.MaxBy(r => r.LimitMass)!;
        var selected = flapName is null ? recommended : results.Find(r => r.Flap.Name == flapName) ?? recommended;
        double? assumed = AssumedTemperature(selected.Flap, input);
        double takeoffThrust = thrust;
        if (assumed is { } a)
        {
            // Reduced thrust: the crew flies the speeds of the assumed-temperature take-off, whose rotation spread
            // follows the lower thrust-to-weight ratio.
            takeoffThrust = StaticThrust(input.PressureAltitudeFt, oatK, a + Units.CelsiusToKelvinOffset);
            var (v1, vr, v2) = Speeds(selected.Flap, input.Mass, takeoffThrust);
            var reduced = selected with { V1 = v1, Vr = vr, V2 = v2 };
            if (ReferenceEquals(recommended, selected))
                recommended = reduced;
            results[results.IndexOf(selected)] = reduced;
            selected = reduced;
        }
        return new TakeoffResult
        {
            Input = input,
            Flaps = results,
            Selected = selected,
            Recommended = recommended,
            MaximumMass = Definition.MaximumMass > 0 ? Definition.MaximumMass : double.PositiveInfinity,
            Contaminated = input.Rwycc <= 4,
            AssumedTemperatureC = assumed,
            CgPercentMac = Definition.Mac > 0 && !double.IsNaN(input.CgX) ? 100 * (Definition.Lemac - input.CgX) / Definition.Mac : double.NaN,
            FullThrust = thrust,
            TakeoffThrust = takeoffThrust,
        };
    }

    /// <summary>Corrected FAR field length, m, of a flap setting at a mass, thrust and density.</summary>
    public double FieldLength(TakeoffFlapDefinition flap, TakeoffInput input, double mass, double thrust, double sigma)
    {
        ArgumentNullException.ThrowIfNull(flap);
        ArgumentNullException.ThrowIfNull(input);
        double w = mass / Definition.ReferenceMass;
        double length = flap.FieldLengthC + flap.FieldLengthK * w * w / (sigma * thrust / ReferenceThrust);
        // Wind: the ground run scales with (V − Vw)²/V² at the lift-off TAS; 25.105(d) credits half a headwind
        // and charges one and a half times a tailwind.
        double wind = input.HeadwindKt >= 0 ? Definition.HeadwindFactor * input.HeadwindKt : Definition.TailwindFactor * input.HeadwindKt;
        double vlofTas = 1.08 * Speeds(flap, mass).V2 / Math.Sqrt(sigma);
        length *= Math.Pow(Math.Max(0.3, 1 - wind / vlofTas), 2);
        length *= 1 + (input.SlopePercent >= 0 ? Definition.UphillPerPercent : Definition.DownhillPerPercent) * input.SlopePercent;
        if (input.Rwycc == 5)
            length *= Definition.WetFactor;
        return length;
    }

    /// <summary>Second-segment gradient of a flap setting at a mass and total static thrust.</summary>
    public static double ClimbGradient(TakeoffFlapDefinition flap, double mass, double thrust)
    {
        ArgumentNullException.ThrowIfNull(flap);
        return flap.ClimbA * thrust / (mass * G) - flap.ClimbB;
    }

    /// <summary>V1, VR, V2 (KCAS ≈ KIAS) of a flap setting at a mass, with the sea-level ISA take-off thrust.</summary>
    public (double V1, double Vr, double V2) Speeds(TakeoffFlapDefinition flap, double mass) => Speeds(flap, mass, ReferenceThrust);

    /// <summary>
    /// V1, VR, V2 (KCAS ≈ KIAS) of a flap setting at a mass and a total static take-off thrust (N). V2 depends on the mass
    /// only (stall speed, VMCA); the rotation spread V2 − VR is the package's table read at the mass with the same
    /// thrust-to-weight ratio at the reference thrust.
    /// </summary>
    public (double V1, double Vr, double V2) Speeds(TakeoffFlapDefinition flap, double mass, double thrust)
    {
        ArgumentNullException.ThrowIfNull(flap);
        double vsr = flap.Vsr * Math.Sqrt(mass / Definition.ReferenceMass);
        double v2 = Math.Max(Definition.V2OverVsr * vsr, 1.1 * Definition.Vmca);
        double equivalentMass = thrust > 0 ? mass * ReferenceThrust / thrust : mass;
        double spread = _spread is null ? DefaultRotationSpread : Math.Clamp(_spread.Evaluate(equivalentMass), MinimumRotationSpread, _maxSpread);
        double vr = Math.Max(v2 - spread, 1.05 * Definition.Vmca);
        double v1 = Math.Clamp(vr - flap.V1BelowVr, Math.Min(Definition.Vmcg, vr), vr);
        return (v1, vr, v2);
    }

    /// <summary>
    /// Take-off stabilizer trim (cockpit units, clamped to the package's trim range) for a flap setting and a CG (body x,
    /// m; NaN = the reference CG): the package's CG-only table (<see cref="TakeoffPerformanceDefinition.TrimByCg"/>,
    /// a rotation setting) when it has one, otherwise the flap's trim that holds the initial climb at V2 + 15 kt with
    /// take-off thrust. NaN without data.
    /// </summary>
    public double StabTrim(TakeoffFlapDefinition flap, double cgX)
    {
        ArgumentNullException.ThrowIfNull(flap);
        var (lo, hi) = Definition.TrimRange is [var a, var b] ? (a, b) : (0.0, 17.0);
        double x = double.IsNaN(cgX) ? Definition.TrimReferenceCg : cgX;
        if (_trimByCg is not null)
            return Math.Clamp(_trimByCg.Evaluate((Definition.Lemac - x) / Definition.Mac * 100), lo, hi);
        if (flap.Trim is not { } trim)
            return double.NaN;
        return Math.Clamp(trim + flap.TrimPerMetre * (x - Definition.TrimReferenceCg), lo, hi);
    }

    private TakeoffFlapResult Evaluate(TakeoffFlapDefinition flap, TakeoffInput input, double thrust, double sigma)
    {
        double required = FieldLength(flap, input, input.Mass, thrust, sigma);
        double gradient = ClimbGradient(flap, input.Mass, thrust);
        double climbLimit = flap.ClimbA * thrust / ((Definition.MinimumSecondSegmentGradient + flap.ClimbB) * G);
        double fieldLimit = FieldLimit(flap, input, thrust, sigma);
        var (v1, vr, v2) = Speeds(flap, input.Mass, thrust);
        return new TakeoffFlapResult(flap, required, gradient, fieldLimit, climbLimit, v1, vr, v2, StabTrim(flap, input.CgX));
    }

    /// <summary>Largest mass whose field length fits the runway (bisection; the length grows with mass).</summary>
    private double FieldLimit(TakeoffFlapDefinition flap, TakeoffInput input, double thrust, double sigma)
    {
        double lo = 0.3 * Definition.ReferenceMass, hi = 1.3 * Definition.ReferenceMass;
        if (FieldLength(flap, input, lo, thrust, sigma) > input.RunwayAvailable)
            return lo;
        if (FieldLength(flap, input, hi, thrust, sigma) <= input.RunwayAvailable)
            return hi;
        for (int i = 0; i < 40; i++)
        {
            double mid = 0.5 * (lo + hi);
            if (FieldLength(flap, input, mid, thrust, sigma) <= input.RunwayAvailable)
                lo = mid;
            else
                hi = mid;
        }
        return lo;
    }

    /// <summary>
    /// Assumed-temperature method (AC 25-13): the hottest day, at most 70 K above the OAT, on which the take-off at
    /// full rated thrust still meets the field length and climb limits, provided the thrust set at the real OAT
    /// is reduced by no more than <see cref="TakeoffPerformanceDefinition.MaxThrustReduction"/>. Null when the
    /// rating gives no reduction (below the flat-rating corner) or the mass is already limiting.
    /// </summary>
    private double? AssumedTemperature(TakeoffFlapDefinition flap, TakeoffInput input)
    {
        if (input.Rwycc <= 5)
            return null; // no reduced thrust on wet or contaminated runways (operator policy, FCOM)
        double oatK = input.OatC + Units.CelsiusToKelvinOffset;
        double full = StaticThrust(input.PressureAltitudeFt, oatK);
        double? best = null;
        // Whole degrees above the OAT, as the FLEX/assumed temperature is entered (an integer °C).
        double first = Math.Floor(input.OatC) + 1;
        for (double t = first; t <= input.OatC + 70; t++)
        {
            double assumed = t + Units.CelsiusToKelvinOffset;
            double reduced = StaticThrust(input.PressureAltitudeFt, oatK, assumed);
            if (reduced < (1 - Definition.MaxThrustReduction) * full - 1)
                break;
            double thrustAssumedDay = StaticThrust(input.PressureAltitudeFt, assumed);
            double sigma = DensityRatio(input.PressureAltitudeFt, assumed);
            bool fits = FieldLength(flap, input, input.Mass, thrustAssumedDay, sigma) <= input.RunwayAvailable
                        && ClimbGradient(flap, input.Mass, thrustAssumedDay) >= Definition.MinimumSecondSegmentGradient;
            if (!fits)
                break;
            if (reduced < full - 1)
                best = assumed - Units.CelsiusToKelvinOffset;
        }
        return best;
    }
}
