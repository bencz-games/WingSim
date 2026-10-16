using WingSim.Core.Mathematics;
using WingSim.Tests.Performance;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320-214 in the FAR/CS 25 take-off harness (<see cref="TakeoffHarness"/>): CONF 1+F, 2 or 3 as
/// <see cref="TakeoffConditions.FlapsDeg"/> = 1, 2, 3; TOGA thrust; SRS-style rotation at 3°/s to 15° with all engines
/// and 12.5° with one engine out (FCTM); the THS from the package's CG-only take-off setting (performance.json
/// trimByCg, as the crew sets it from the load sheet); the engine fails by its ENG MASTER; the armed ground spoilers extend by
/// themselves on the rejected take-off (FCOM DSC-27-40), the crew brakes fully, no reverse credit.
/// </summary>
public static class A320Takeoff
{
    /// <summary>VMCG and VMCA, KCAS [est]: the A320 FCOM-derived 106–109 kt at sea level; checked by A320EngineOutTests.</summary>
    public const double Vmcg = 107, Vmca = 109;

    /// <summary>CG of the take-off runs, % MAC [est: a typical airline take-off CG].</summary>
    public const double CgPercentMac = 28;

    /// <summary>The CONF names of the take-off settings 1, 2, 3.</summary>
    public static string Conf(int setting) => setting switch
    {
        1 => "1+F",
        2 => "2",
        3 => "3",
        _ => throw new ArgumentOutOfRangeException(nameof(setting), setting, "A320 take-off CONF 1 (1+F), 2 or 3"),
    };

    /// <summary>
    /// V-speeds: VS1g of the CONF (A320FlightTests' reference table, ∝ √W), V2 = max(1.13 VS1g, 1.1 VMCA) (CS 25.107(b),
    /// the A320's 1g reference), VR = V2 − 7 kt at 50 t to 4 kt at 78 t [est: A320 take-off charts show V2 − VR ≈ 3–8 kt].
    /// </summary>
    public static TakeoffSpeeds Speeds(double massKg, int setting) => Speeds(massKg, setting, 1.13);

    /// <summary>The speeds with V2 at <paramref name="v2OverVs1g"/> (≥ 1.13): Airbus optimises V2/VS1g per take-off ("improved climb").</summary>
    public static TakeoffSpeeds Speeds(double massKg, int setting, double v2OverVs1g)
    {
        double vs1g = A320FlightTests.Vs1gAt60t[Conf(setting)] * Math.Sqrt(massKg / 60000);
        double v2 = Math.Max(v2OverVs1g * vs1g, 1.1 * Vmca);
        double spread = Math.Clamp(7 - 3 * (massKg - 50000) / 28000, 4, 7);
        return new TakeoffSpeeds(vs1g, Math.Max(v2 - spread, 1.05 * Vmca), v2);
    }

    public static readonly TakeoffProfile Profile = ProfileWithV2(1.13);

    /// <summary>The package's take-off performance model (its CG-only THS setting), loaded once.</summary>
    private static readonly Lazy<WingSim.FlightDynamics.Performance.TakeoffPerformanceModel> PerformanceModel = new(A320PerformanceTests.Model);

    /// <summary>The profile with V2 = <paramref name="v2OverVs1g"/> · VS1g.</summary>
    public static TakeoffProfile ProfileWithV2(double v2OverVs1g) => Create(v2OverVs1g, CgPercentMac);

    /// <summary>The profile at a CG (% MAC), V2 = <paramref name="v2OverVs1g"/> · VS1g.</summary>
    public static TakeoffProfile Create(double v2OverVs1g, double cgPercentMac) => new()
    {
        PackageId = A320Harness.Id,
        MainGearCentre = new Vec3d(-17.673, 0, 4.409),
        Speeds = (m, s) => Speeds(m, s, v2OverVs1g),
        Vmcg = Vmcg,
        Load = (sim, c) => A320Harness.Load(sim, c.MassKg, cgPercentMac),
        Configure = (sim, c) =>
        {
            sim["controls.flaps.lever"] = c.FlapsDeg;
            var model = PerformanceModel.Value;
            sim["controls.stab_trim"] = model.StabTrim(model.Definition.Flaps.Single(f => f.Name == Conf(c.FlapsDeg)), sim["mass.cg_x_m"]);
            sim["controls.speedbrake.lever"] = -1; // ground spoilers armed
        },
        FailEngine1 = sim => sim["controls.engine.1.master"] = 0,
        RejectSpoilers = _ => { },
        RotationTargetAeo = 15,
        RotationTargetOei = 12.5,
        RotationRate = 3,
        RotationStick = A320TakeoffRotationTests.FctmStick,
        MaxParallelism = 2,
    };
}
