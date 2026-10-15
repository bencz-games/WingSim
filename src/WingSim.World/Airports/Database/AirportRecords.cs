using WingSim.Core.Geodesy;
using WingSim.Core.Units;

namespace WingSim.World.Airports.Database;

/// <summary>OurAirports facility type.</summary>
public enum AirportType : byte
{
    SmallAirport,
    MediumAirport,
    LargeAirport,
    Heliport,
    SeaplaneBase,
    BalloonPort,
    Closed,
}

/// <summary>Runway surface, normalised from the free-form OurAirports codes (ASP, CONC, TURF-G, GRVL, PIÇARRA…).</summary>
public enum RunwaySurface : byte
{
    Unknown,
    Asphalt,
    Concrete,
    Grass,
    Gravel,
    Dirt,
    Sand,
    Water,
    Snow,
    /// <summary>Mats, steel planking, wood, roof tops: paved-like, rare.</summary>
    Other,
}

/// <summary>One end (landing direction) of a runway, as published: positions in degrees, heights and distances in feet (OurAirports units).</summary>
/// <param name="Ident">Designator ("10L", "08", "H1"; "" when unknown).</param>
/// <param name="LatitudeDeg">Latitude of the runway end, deg (NaN when unknown).</param>
/// <param name="LongitudeDeg">Longitude of the runway end, deg (NaN when unknown).</param>
/// <param name="ElevationFt">Elevation of the end, ft MSL (NaN when unknown).</param>
/// <param name="HeadingDegT">True heading of the landing direction, deg (NaN when unknown).</param>
/// <param name="DisplacedThresholdFt">Displaced threshold, ft (0 = at the runway end).</param>
/// <param name="Ils">An ILS is published for this end (from the airport frequency list).</param>
public sealed record RunwayEndEntry(string Ident, double LatitudeDeg, double LongitudeDeg, double ElevationFt, double HeadingDegT, double DisplacedThresholdFt, bool Ils)
{
    public bool HasPosition => !double.IsNaN(LatitudeDeg) && !double.IsNaN(LongitudeDeg);
}

/// <summary>A runway from the database (both ends, OurAirports units: feet, degrees).</summary>
public sealed record RunwayEntry(double LengthFt, double WidthFt, string SurfaceCode, RunwaySurface Surface, bool Lighted, bool Closed, RunwayEndEntry Le, RunwayEndEntry He)
{
    public double LengthM => LengthFt * Units.FeetToMeters;
    public double WidthM => WidthFt * Units.FeetToMeters;

    /// <summary>Paved (or paved-like) surface; unknown surfaces count as paved when the runway is lighted.</summary>
    public bool Paved => Surface is RunwaySurface.Asphalt or RunwaySurface.Concrete or RunwaySurface.Other
                         || (Surface == RunwaySurface.Unknown && Lighted);

    /// <summary>True for helipads ("H1", "H"): runway designators never start with a letter.</summary>
    public bool IsHelipad => Le.Ident.StartsWith('H');
}

/// <summary>A published frequency of an airport (OurAirports <c>airport-frequencies.csv</c>).</summary>
/// <param name="Type">Service as listed: ATIS, CLD/DEL, GND, TWR, APP, DEP, CTAF, UNIC, ILS…</param>
/// <param name="Description">The listing's description ("GUARULHOS TWR", "RWY 10L - IUC"), possibly empty.</param>
/// <param name="Mhz">Frequency, MHz.</param>
public sealed record FrequencyEntry(string Type, string Description, double Mhz);

/// <summary>An airport from the database (OurAirports units: feet, degrees).</summary>
public sealed record AirportEntry(
    int Index,
    string Ident,
    AirportType Type,
    string Name,
    double LatitudeDeg,
    double LongitudeDeg,
    double ElevationFt,
    string Country,
    string Region,
    string Municipality,
    bool ScheduledService,
    string IcaoCode,
    string IataCode,
    string GpsCode,
    string LocalCode,
    double MagneticVariationDeg)
{
    /// <summary>Aerodrome reference point, radians; height = elevation in metres MSL (0 when unknown).</summary>
    public GeodeticPosition Reference =>
        GeodeticPosition.FromDegrees(LatitudeDeg, LongitudeDeg, double.IsNaN(ElevationFt) ? 0 : ElevationFt * Units.FeetToMeters);

    /// <summary>The ICAO location indicator when published, else the OurAirports ident.</summary>
    public string Code => IcaoCode.Length == 4 ? IcaoCode : GpsCode.Length == 4 ? GpsCode : Ident;

    public override string ToString() => $"{Code} {Name}";
}

/// <summary>Parsing of the OurAirports type and surface vocabularies.</summary>
public static class OurAirportsVocabulary
{
    public static AirportType ParseType(string s) => s switch
    {
        "large_airport" => AirportType.LargeAirport,
        "medium_airport" => AirportType.MediumAirport,
        "small_airport" => AirportType.SmallAirport,
        "heliport" => AirportType.Heliport,
        "seaplane_base" => AirportType.SeaplaneBase,
        "balloonport" => AirportType.BalloonPort,
        _ => AirportType.Closed,
    };

    /// <summary>
    /// Surface from a free-form code: the first recognised token wins ("TURF-DIRT" is turf), condition
    /// suffixes (-G good, -F fair, -P poor, -E excellent) are ignored. Covers the FAA codes (ASPH, CONC, TURF,
    /// GRVL, DIRT, WATER, PEM), the ICAO-style short ones (ASP, CON, GRS, GRE, GVL) and spelled-out words in
    /// several languages (PIÇARRA, TERRE, CÉSPED…).
    /// </summary>
    public static RunwaySurface ParseSurface(string code)
    {
        var s = code.Trim().ToUpperInvariant();
        if (s.Length == 0)
            return RunwaySurface.Unknown;
        int i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && !char.IsLetter(s[i]))
                i++;
            int start = i;
            while (i < s.Length && char.IsLetter(s[i]))
                i++;
            if (i > start)
            {
                var surface = Token(s.AsSpan(start, i - start));
                if (surface != RunwaySurface.Unknown)
                    return surface;
            }
        }
        return RunwaySurface.Unknown;
    }

    private static RunwaySurface Token(ReadOnlySpan<char> t)
    {
        if (t.StartsWith("ASP") || t.SequenceEqual("BIT") || t.StartsWith("BITUM") || t.SequenceEqual("PEM") || t.SequenceEqual("PAVED")
            || t.SequenceEqual("TARMAC") || t.SequenceEqual("MACADAM") || t.SequenceEqual("BLACKTOP") || t.SequenceEqual("A"))
            return RunwaySurface.Asphalt;
        if (t.StartsWith("CON") || t.SequenceEqual("COP") || t.SequenceEqual("PER") || t.SequenceEqual("C") || t.StartsWith("BETON") || t.StartsWith("CEMENT"))
            return RunwaySurface.Concrete;
        if (t.StartsWith("TURF") || t.StartsWith("GRASS") || t.SequenceEqual("GRS") || t.SequenceEqual("SOD") || t.StartsWith("CESPED")
            || t.StartsWith("CÉSPED") || t.StartsWith("GRAMA") || t.StartsWith("GAZON") || t.StartsWith("HERBE") || t.SequenceEqual("G"))
            return RunwaySurface.Grass;
        if (t.StartsWith("GRAV") || t.SequenceEqual("GVL") || t.SequenceEqual("GRVL") || t.SequenceEqual("GRV") || t.StartsWith("PIÇARRA")
            || t.StartsWith("PICARRA") || t.StartsWith("CASCALHO") || t.StartsWith("CRUSHED") || t.StartsWith("ROCK") || t.StartsWith("CORAL")
            || t.StartsWith("SHALE") || t.StartsWith("LATERIT") || t.StartsWith("CALICHE") || t.StartsWith("CINDER"))
            return RunwaySurface.Gravel;
        if (t.StartsWith("DIRT") || t.StartsWith("EARTH") || t.SequenceEqual("GRE") || t.StartsWith("CLAY") || t.SequenceEqual("TER")
            || t.StartsWith("TERR") || t.StartsWith("GROUND") || t.StartsWith("SOIL") || t.StartsWith("LOAM") || t.StartsWith("SILT")
            || t.StartsWith("MUD") || t.StartsWith("TIERRA") || t.StartsWith("UNPAVED") || t.SequenceEqual("NATURAL"))
            return RunwaySurface.Dirt;
        if (t.StartsWith("SAN") || t.StartsWith("BEACH") || t.StartsWith("AREIA"))
            return RunwaySurface.Sand;
        if (t.StartsWith("WAT") || t.StartsWith("WATER"))
            return RunwaySurface.Water;
        if (t.StartsWith("SNOW") || t.StartsWith("ICE"))
            return RunwaySurface.Snow;
        if (t.StartsWith("MAT") || t.SequenceEqual("PSP") || t.StartsWith("PIERCED") || t.StartsWith("STEEL") || t.StartsWith("ALUM")
            || t.StartsWith("WOOD") || t.SequenceEqual("MET") || t.StartsWith("METAL") || t.StartsWith("ROOF") || t.StartsWith("DECK")
            || t.StartsWith("BRICK") || t.StartsWith("PAD"))
            return RunwaySurface.Other;
        return RunwaySurface.Unknown;
    }
}
