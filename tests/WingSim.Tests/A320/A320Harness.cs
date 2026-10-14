using WingSim.Core.Geodesy;
using WingSim.Environment.Atmosphere;
using WingSim.Environment.Weather;
using WingSim.FlightDynamics.Initialization;

namespace WingSim.Tests.A320;

/// <summary>
/// The A320-214 package in the test harness (<see cref="SimHarness"/> with the package id), with the load-sheet helpers
/// the A320 validation needs: a gross mass at a CG in % MAC (Airbus reference MAC 4.1935 m, LEMAC from the AC's main
/// gear position, flight_model.json "mass.mac"), configurations by FLAPS lever, the thrust levers' detents.
/// </summary>
public static class A320Harness
{
    public const string Id = "a320-214";

    /// <summary>Reference MAC and its leading edge (body x), m: flight_model.json "mass.mac".</summary>
    public const double Lemac = -15.224, Mac = 4.1935;

    /// <summary>Operating empty mass of the package, kg (flight_model.json).</summary>
    public const double Oew = 42400;

    /// <summary>Thrust lever detents (package.json cockpit.thrustLevers): CL, FLX/MCT, TOGA.</summary>
    public const double LeverClimb = 0.5, LeverFlexMct = 0.778, LeverToga = 1.0;

    /// <summary>FLAPS lever positions and the surface angles of each CONF (slats, flaps), FCOM DSC-27-50.</summary>
    public static readonly (string Name, int Lever, double Slat, double Flap)[] Confs =
    [
        ("0", 0, 0, 0), ("1", 1, 18, 0), ("1+F", 1, 18, 10), ("2", 2, 22, 15), ("3", 3, 22, 20), ("FULL", 4, 27, 35),
    ];

    public static double CgX(double percentMac) => Lemac - percentMac / 100 * Mac;

    public static SimHarness Create(double fieldElevation = 0, AtmosphereModel? atmosphere = null, WindModel? wind = null, double runwayLength = 6000) =>
        new(SimHarness.Airport, Math.PI / 2, fieldElevation, atmosphere ?? new AtmosphereModel(), wind ?? new WindModel(), runwayLength, 240, Id);

    /// <summary>
    /// Loads the aircraft to <paramref name="grossKg"/> with the CG at <paramref name="cgPercentMac"/>: <paramref name="fuelKg"/>
    /// of fuel (default: what the gross mass leaves above the MZFW, at least 4 t), the rest payload split between the
    /// forward and aft cabin (the cargo holds too if the cabin alone cannot reach the CG). Returns the CG it reached.
    /// </summary>
    public static double Load(SimHarness sim, double grossKg, double cgPercentMac, double? fuelKg = null)
    {
        var mass = sim.Aircraft.FlightModel.Mass;
        double fuel = fuelKg ?? Math.Clamp(grossKg - 61000, 4000, 18900);
        double payload = Math.Max(0, grossKg - Oew - fuel);
        string[] stations = ["cabin_fwd", "cabin_mid", "cabin_aft", "cargo_fwd", "cargo_aft", "cargo_bulk"];
        double Apply(double forwardShare, string fwd, string aft)
        {
            foreach (string s in stations)
                sim[$"payload.{s}.kg"] = 0;
            sim[$"payload.{fwd}.kg"] = payload * forwardShare;
            sim[$"payload.{aft}.kg"] = payload * (1 - forwardShare);
            mass.SyncFromBus();
            mass.SetGrossMass(grossKg);
            return mass.CgPercentMac;
        }
        foreach (var (fwd, aft) in new[] { ("cabin_fwd", "cabin_aft"), ("cargo_fwd", "cargo_bulk") })
        {
            double c0 = Apply(0, fwd, aft), c1 = Apply(1, fwd, aft);
            if (Math.Abs(c1 - c0) < 1e-9)
                continue;
            double share = (cgPercentMac - c0) / (c1 - c0);
            if (share >= 0 && share <= 1)
                return Apply(share, fwd, aft);
        }
        return Apply(cgPercentMac < 30 ? 1 : 0, "cargo_fwd", "cargo_bulk");
    }

    /// <summary>Sets the FLAPS lever and the slat/flap surfaces of a configuration at once (as the start states do).</summary>
    public static void SetConf(SimHarness sim, string conf)
    {
        var c = Array.Find(Confs, k => k.Name == conf);
        sim["controls.flaps.lever"] = c.Lever;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = c.Flap;
        sim["surfaces.slat.L.deg"] = sim["surfaces.slat.R.deg"] = c.Slat;
    }

    public static void SetLevers(SimHarness sim, double lever) => sim["controls.throttle.1"] = sim["controls.throttle.2"] = lever;

    /// <summary>Trimmed steady flight at a height above the field (gear as given), flaps already set.</summary>
    public static TrimResult Trim(SimHarness sim, double heightM, TrimSpeed speed, double gammaRad = 0, bool gearDown = false,
        double alphaGuessRad = 0.06, double throttleGuess = 0.4, Action<string>? log = null) =>
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = heightM }, Math.PI / 2, speed, gammaRad, gearDown, null, alphaGuessRad, throttleGuess,
            log is null ? null : new TrimOptions { Log = log });

    public static double TotalFuelFlow(SimHarness sim) => sim["engines.1.ff_kgph"] + sim["engines.2.ff_kgph"];

    public static GeodeticPosition At(double heightM) => SimHarness.Airport with { Height = heightM };
}
