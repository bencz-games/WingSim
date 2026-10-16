using System.Globalization;
using WingSim.Environment.Weather;
using WingSim.Environment.Weather.Field;
using WingSim.Environment.Weather.Metar;
using WingSim.Environment.Weather.RealWeather;
using WingSim.FlightDynamics.Executive;
using WingSim.FlightDynamics.MassBalance;
using WingSim.Packages;
using WingSim.Simulation.Scenarios;
using WingSim.World.Airports;

namespace WingSim.Simulation.Setup;

/// <summary>
/// A scenario's start, time, weather and load as a flight setup, and back (research 14 A1 §4.2, FECHA 3.2): what the
/// Scenarios menu sets before it flies a scenario, and the header "save as scenario" writes before the instructor's
/// events. The start states, the placement and the take-off plan then follow the setup exactly as for a flight set up by
/// hand, so a scenario flies the same aircraft at the same place as its author did.
/// </summary>
public static class ScenarioSetup
{
    /// <summary>
    /// Applies <paramref name="scenario"/> to <paramref name="setup"/>: the aircraft, the airport, runway and start, the
    /// time, the weather (frozen: a METAR, a preset or a stored scenario, never the live feed or a global field) and the
    /// load. Throws a <see cref="PackageException"/> naming what the scenario asks for and this installation lacks.
    /// </summary>
    /// <param name="scenario">The scenario.</param>
    /// <param name="setup">The flight setup to change.</param>
    /// <param name="airports">The airport catalogue.</param>
    /// <param name="mass">The scenario aircraft's mass definition (its load sheet), or null when it has none.</param>
    /// <param name="presets">The installed weather presets.</param>
    public static void Apply(ScenarioDocument scenario, FlightSetup setup, IAirportCatalog airports, MassDefinition? mass,
        IReadOnlyList<WeatherPreset> presets)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(airports);
        ArgumentNullException.ThrowIfNull(presets);
        string where = $"scenario '{scenario.Name}'";
        if (string.IsNullOrEmpty(scenario.Aircraft))
            throw new PackageException($"{where}: no aircraft.");
        setup.AircraftId = scenario.Aircraft;

        if (scenario.Start is { } start)
        {
            if (start.Airport is { } ident)
            {
                var airport = airports.GetAirport(ident) ?? throw new PackageException($"{where}: unknown airport '{ident}'.");
                setup.SetAirport(airports, airport);
            }
            if (start.Runway is { } runway)
            {
                var end = setup.Runways.FirstOrDefault(r => SameDesignator(r.Designator, runway))
                          ?? throw new PackageException($"{where}: {setup.Airport.Ident} has no runway {runway}.");
                setup.RunwayDesignator = end.Designator;
            }
            setup.Start = start.State switch
            {
                "approach" => StartKind.Approach,
                "cruise" => StartKind.Cruise,
                _ when start.Position is { } stand && stand != "lineup" => StartKind.Parking,
                _ => StartKind.Runway,
            };
            if (setup.Start == StartKind.Parking)
            {
                var spot = setup.ParkingSpots.FirstOrDefault(p => SameDesignator(p.Name, start.Position!))
                           ?? throw new PackageException($"{where}: {setup.Airport.Ident} has no stand {start.Position}.");
                setup.ParkingName = spot.Name;
            }
            if (start.Utc is { } utc)
            {
                if (!DateTime.TryParse(utc, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var t))
                    throw new PackageException($"{where}: start.utc '{utc}' is not an ISO 8601 time.");
                setup.Utc = DateTime.SpecifyKind(t, DateTimeKind.Utc);
            }
        }

        if (scenario.Weather is { } weather)
            ApplyWeather(weather, setup, presets, where);

        if (scenario.Loadsheet is { } load && mass is not null)
            ApplyLoad(load, setup, mass);
    }

    private static void ApplyWeather(ScenarioWeather weather, FlightSetup setup, IReadOnlyList<WeatherPreset> presets, string where)
    {
        int shapes = (weather.Metar is null ? 0 : 1) + (weather.Preset is null ? 0 : 1) + (weather.Custom is null ? 0 : 1);
        if (shapes != 1)
            throw new PackageException($"{where}: weather is exactly one of metar, preset, custom.");
        // A scenario's weather is frozen: no live reports, no global field.
        setup.WeatherModel = WeatherFieldSource.Scenario;
        setup.WeatherWindFollowsRunway = false;
        if (weather.Preset is { } id)
        {
            var preset = presets.FirstOrDefault(p => p.Id == id) ?? throw new PackageException($"{where}: unknown weather preset '{id}'.");
            setup.WeatherPresetId = preset.Id;
            setup.Weather = preset.ScenarioFor(setup.RunwayHeadingDeg) with { RealWeather = false };
            setup.WeatherWindFollowsRunway = preset.RunwayRelativeWind;
            setup.WeatherCustomised = false;
            return;
        }
        setup.WeatherPresetId = null;
        setup.WeatherCustomised = true;
        if (weather.Metar is { } metar)
        {
            var scenario = MetarScenarioBuilder.Build(MetarParser.Parse(metar));
            setup.Weather = scenario with
            {
                RealWeather = false,
                WindsAloft = WindsAloftClimatology.Estimate(setup.Airport.Reference.LatitudeDegrees, setup.Utc.Month, scenario.SurfaceWind),
            };
            return;
        }
        try
        {
            setup.Weather = WeatherPresets.Deserialize(weather.Custom!) with { RealWeather = false };
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException or InvalidDataException)
        {
            throw new PackageException($"{where}: weather.custom: {ex.Message}", ex);
        }
    }

    private static void ApplyLoad(ScenarioLoadsheet load, FlightSetup setup, MassDefinition mass)
    {
        var sheet = new LoadSheet(mass);
        setup.ResetLoad();
        Span<double> fuel = stackalloc double[mass.Tanks.Count];
        if (load.FuelTanks is { } tanks)
        {
            for (int i = 0; i < mass.Tanks.Count; i++)
                fuel[i] = tanks.TryGetValue(mass.Tanks[i].Name, out double kg) ? kg : 0;
        }
        else if (load.FuelKg is { } fuelKg)
        {
            sheet.StandardFill(fuelKg, fuel);
        }
        else
        {
            for (int i = 0; i < mass.Tanks.Count; i++)
                fuel[i] = Math.Clamp(mass.Tanks[i].Initial, 0, mass.Tanks[i].Capacity);
        }
        for (int i = 0; i < mass.Tanks.Count; i++)
            setup.FuelTanks[mass.Tanks[i].Name] = fuel[i];

        Span<double> payload = stackalloc double[mass.Payload.Count];
        if (load.Payload is { } stations)
        {
            for (int i = 0; i < mass.Payload.Count; i++)
                payload[i] = stations.TryGetValue(mass.Payload[i].Name, out double kg) ? kg : 0;
        }
        else if (load.GrossMassKg is { } gross)
        {
            double fuelTotal = 0;
            foreach (double f in fuel)
                fuelTotal += f;
            double payloadKg = Math.Max(0, gross - mass.EmptyMass - fuelTotal);
            if (load.CgPctMac is { } cg)
            {
                sheet.DistributePayload(payloadKg, cg, fuel, payload);
            }
            else
            {
                // No CG: the package's stations scaled to the payload.
                double nominal = mass.Payload.Sum(p => p.Mass);
                for (int i = 0; i < mass.Payload.Count; i++)
                    payload[i] = nominal > 0 ? mass.Payload[i].Mass * payloadKg / nominal : payloadKg / mass.Payload.Count;
            }
        }
        else
        {
            return; // the package's payload
        }
        for (int i = 0; i < mass.Payload.Count; i++)
            setup.Payload[mass.Payload[i].Name] = payload[i];
    }

    /// <summary>
    /// The scenario header of <paramref name="setup"/> (what "save as scenario" writes before the instructor's events):
    /// aircraft, start, time, the exact load per station and tank, and the weather — the preset, else the METAR in force
    /// for a real-weather flight (<paramref name="metarInForce"/>, which the scenario keeps), else the edited weather.
    /// </summary>
    /// <param name="setup">The flight's setup.</param>
    /// <param name="name">Title.</param>
    /// <param name="metarInForce">The METAR the weather was decoded from on a real-weather flight, or null.</param>
    /// <param name="payload">Payload per station at the start, kg (station name → kg).</param>
    /// <param name="fuel">Fuel per tank at the start, kg (tank name → kg).</param>
    /// <param name="seed">The flight's seed (the failure scheduler's).</param>
    /// <returns>A document without events.</returns>
    public static ScenarioDocument Header(FlightSetup setup, string name, string? metarInForce, IReadOnlyDictionary<string, double> payload,
        IReadOnlyDictionary<string, double> fuel, ulong seed)
    {
        ArgumentNullException.ThrowIfNull(setup);
        ArgumentNullException.ThrowIfNull(payload);
        ArgumentNullException.ThrowIfNull(fuel);
        ScenarioWeather weather = setup.WeatherPresetId is { } preset && !setup.WeatherCustomised && !setup.Weather.RealWeather
            ? new ScenarioWeather { Preset = preset }
            : setup.Weather.RealWeather && metarInForce is not null
                ? new ScenarioWeather { Metar = metarInForce }
                : new ScenarioWeather { Custom = WeatherPresets.Serialize(setup.Weather with { RealWeather = false }) };
        return new ScenarioDocument
        {
            Schema = "wingsim.scenario/1",
            Name = name,
            Aircraft = setup.AircraftId,
            Start = new ScenarioStart
            {
                Airport = setup.Airport.Ident,
                Runway = setup.Runway?.Designator,
                Position = setup.Start == StartKind.Parking ? setup.Parking?.Name : "lineup",
                Utc = setup.Utc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
                State = setup.Start switch
                {
                    StartKind.Approach => "approach",
                    StartKind.Cruise => "cruise",
                    StartKind.Parking => "parking",
                    _ => "runway",
                },
            },
            Weather = weather,
            Loadsheet = new ScenarioLoadsheet
            {
                Payload = new Dictionary<string, double>(payload),
                FuelTanks = new Dictionary<string, double>(fuel),
            },
            Seed = seed,
        };
    }

    /// <summary>Runway designators and stand names compared as pilots say them: case and leading zeros ignored ("9" = "09").</summary>
    private static bool SameDesignator(string a, string b) =>
        string.Equals(a.Trim().TrimStart('0'), b.Trim().TrimStart('0'), StringComparison.OrdinalIgnoreCase);
}
