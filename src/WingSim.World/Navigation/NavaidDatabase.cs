using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Navigation;
using WingSim.World.Airports;
using WingSim.World.Airports.Database;

namespace WingSim.World.Navigation;

/// <summary>
/// The radio navigation stations of the world (research 14 A4 §6.1, decision 7): VOR, DME, VORTAC/TACAN (their DME),
/// NDB from OurAirports' <c>navaids.csv</c> (public domain), and ILS localizers and glide slopes synthesized from the
/// runways (the free databases carry no ILS outside the FAA CIFP: their frequency is marked unpublished). Heights are
/// ellipsoidal (the MSL elevations go through the geoid of the ground provider). Built once, read without allocation.
/// </summary>
public sealed class NavaidDatabase
{
    private const double Nm = 1852;
    private const double AntennaHeight = 5; // m above the published station elevation [est]
    private readonly List<NavStation> _stations = [];
    private readonly Dictionary<(NavBand, long), List<int>> _byFrequency = [];

    /// <summary>Every station; the index is the station id of <see cref="IRadioEnvironment"/>.</summary>
    public IReadOnlyList<NavStation> Stations => _stations;

    /// <summary>The ids of the stations on a frequency in a band (empty list when none).</summary>
    /// <param name="band">Band.</param>
    /// <param name="frequencyHz">Frequency, Hz.</param>
    /// <returns>Station ids.</returns>
    public IReadOnlyList<int> OnFrequency(NavBand band, double frequencyHz) =>
        _byFrequency.TryGetValue((band, Key(frequencyHz)), out var list) ? list : [];

    private static long Key(double frequencyHz) => (long)Math.Round(frequencyHz / 1000.0);

    /// <summary>Adds a station and indexes it under its band's frequency.</summary>
    /// <param name="station">The station.</param>
    /// <param name="band">The band it is tuned in (a DME under its paired VHF frequency, a glide slope under its localizer's).</param>
    /// <returns>Its id.</returns>
    public int Add(NavStation station, NavBand band)
    {
        int id = _stations.Count;
        _stations.Add(station);
        var key = (band, Key(station.FrequencyHz));
        if (!_byFrequency.TryGetValue(key, out var list))
            _byFrequency[key] = list = [];
        list.Add(id);
        return id;
    }

    /// <summary>A copy holding the same stations (to add one session's synthesized ILS without touching the shared base).</summary>
    /// <returns>The copy.</returns>
    public NavaidDatabase Copy()
    {
        var copy = new NavaidDatabase();
        copy._stations.AddRange(_stations);
        foreach (var (key, list) in _byFrequency)
            copy._byFrequency[key] = [.. list];
        return copy;
    }

    /// <summary>Service range of a VOR by its class (FAA AIM 1-1-8: H 130 NM at altitude, L 40 NM, T 25 NM).</summary>
    private static double VorRange(string usage, string power) => (usage, power) switch
    {
        ("TERMINAL", _) => 25 * Nm,
        (_, "HIGH") => 130 * Nm,
        (_, "MEDIUM") => 70 * Nm,
        _ => 40 * Nm,
    };

    /// <summary>Service range of an NDB by its power class (AIM 1-1-2: HH 75 NM, H 50 NM, MH 25 NM, compass locator 15 NM).</summary>
    private static double NdbRange(string power) => power switch
    {
        "HIGH" => 75 * Nm,
        "MEDIUM" => 50 * Nm,
        _ => 25 * Nm,
    };

    /// <summary>
    /// Reads OurAirports' <c>navaids.csv</c>.
    /// </summary>
    /// <param name="csv">The file's text.</param>
    /// <param name="geoidUndulation">N(lat, lon) in m, to turn MSL elevations into ellipsoidal heights (0: none).</param>
    /// <returns>The database.</returns>
    public static NavaidDatabase FromOurAirports(TextReader csv, Func<double, double, double>? geoidUndulation = null)
    {
        ArgumentNullException.ThrowIfNull(csv);
        var db = new NavaidDatabase();
        var r = new CsvReader(csv);
        int cIdent = r.Column("ident"), cType = r.Column("type"), cFreq = r.Column("frequency_khz"), cLat = r.Column("latitude_deg");
        int cLon = r.Column("longitude_deg"), cElev = r.Column("elevation_ft"), cDmeFreq = r.Column("dme_frequency_khz");
        int cDmeLat = r.Column("dme_latitude_deg"), cDmeLon = r.Column("dme_longitude_deg"), cDmeElev = r.Column("dme_elevation_ft");
        int cSlaved = r.Column("slaved_variation_deg"), cVar = r.Column("magnetic_variation_deg"), cUsage = r.Column("usageType");
        int cPower = r.Column("power");
        while (r.Read())
        {
            double lat = r.GetDouble(cLat), lon = r.GetDouble(cLon), khz = r.GetDouble(cFreq);
            if (double.IsNaN(lat) || double.IsNaN(lon) || double.IsNaN(khz))
                continue;
            string type = r.Get(cType), ident = r.Get(cIdent), usage = r.Get(cUsage), power = r.Get(cPower);
            double elevFt = r.GetDouble(cElev);
            double slaved = r.GetDouble(cSlaved);
            double variation = double.IsNaN(slaved) ? r.GetDouble(cVar) : slaved;
            if (double.IsNaN(variation))
                variation = 0;
            GeodeticPosition At(double la, double lo, double ft)
            {
                double msl = (double.IsNaN(ft) ? 0 : ft * 0.3048) + AntennaHeight;
                double n = geoidUndulation?.Invoke(la * MathUtil.DegToRad, lo * MathUtil.DegToRad) ?? 0;
                return GeodeticPosition.FromDegrees(la, lo, msl + n);
            }
            var pos = At(lat, lon, elevFt);
            NavStation Make(NavaidKind kind, double hz, GeodeticPosition p, double range) =>
                new(kind, ident, hz, p, Wgs84.GeodeticToEcef(p), range, variation * MathUtil.DegToRad, 0, 0, true);
            bool vor = type is "VOR" or "VOR-DME" or "VORTAC";
            bool ndb = type is "NDB" or "NDB-DME";
            bool dme = type is "VOR-DME" or "VORTAC" or "DME" or "TACAN" or "NDB-DME";
            double vorRange = VorRange(usage, power);
            if (vor)
                db.Add(Make(NavaidKind.Vor, khz * 1e3, pos, vorRange), NavBand.VhfNav);
            if (ndb)
                db.Add(Make(NavaidKind.Ndb, khz * 1e3, pos, NdbRange(power)), NavBand.Lf);
            if (dme)
            {
                double dmeKhz = r.GetDouble(cDmeFreq);
                if (double.IsNaN(dmeKhz))
                    dmeKhz = khz;
                double dlat = r.GetDouble(cDmeLat), dlon = r.GetDouble(cDmeLon);
                var dpos = double.IsNaN(dlat) || double.IsNaN(dlon) ? pos : At(dlat, dlon, r.GetDouble(cDmeElev) is var e && !double.IsNaN(e) ? e : elevFt);
                // A DME's range follows its VOR's class (terminal DMEs are low power) [est: 130 NM for a stand-alone DME].
                db.Add(Make(NavaidKind.Dme, dmeKhz * 1e3, dpos, vor ? vorRange : 130 * Nm), NavBand.Dme);
            }
        }
        return db;
    }

    /// <summary>The 40 ILS localizer channels (108.10–111.95 MHz, odd tenths and the 50 kHz splits), Hz.</summary>
    public static IReadOnlyList<double> LocalizerChannels { get; } = BuildLocalizerChannels();

    private static double[] BuildLocalizerChannels()
    {
        var list = new List<double>();
        for (int tenth = 1081; tenth <= 1119; tenth += 2)
        {
            list.Add(tenth * 1e5);
            list.Add(tenth * 1e5 + 5e4);
        }
        return [.. list];
    }

    /// <summary>
    /// A synthesized ILS for a runway end (no free source publishes it): the localizer 300 m beyond the stop end on the
    /// centre line (where <c>AirportFurniture</c> draws the array), a course sector 210 m wide at the threshold (ICAO
    /// Annex 10 3.1.3.7.1; at most 6° wide), the glide slope 300 m past the threshold, 150 m to the right of the centre
    /// line (the furniture's mast), at the published angle or 3°. Its frequency is a deterministic choice among the
    /// localizer channels unless one is given; <see cref="NavStation.Published"/> is false for a synthesized one.
    /// </summary>
    /// <param name="airportIdent">Airport (for the frequency choice and the I-identifier).</param>
    /// <param name="end">Runway end (threshold, heading, length, glide angle).</param>
    /// <param name="frequencyHz">A published frequency, or null to synthesize one.</param>
    /// <param name="geoidUndulation">N at the threshold, m (threshold heights are MSL).</param>
    /// <returns>The localizer's station id.</returns>
    public int AddIls(string airportIdent, RunwayEndInfo end, double? frequencyHz = null, double geoidUndulation = 0)
    {
        ArgumentNullException.ThrowIfNull(end);
        double freq = frequencyHz ?? LocalizerChannels[(int)(StableHash(airportIdent + end.Designator) % (ulong)LocalizerChannels.Count)];
        var thr = end.Threshold with { Height = end.Threshold.Height + geoidUndulation };
        var frame = new LocalTangentFrame(thr);
        double c = end.Heading;
        var along = new Vec3d(Math.Sin(c), Math.Cos(c), 0); // ENU
        var right = new Vec3d(Math.Cos(c), -Math.Sin(c), 0);
        double toLoc = end.Length + 300;
        var loc = Wgs84.EcefToGeodetic(frame.LocalToEcef(along * toLoc + new Vec3d(0, 0, 3)));
        var gs = Wgs84.EcefToGeodetic(frame.LocalToEcef(along * 300 + right * 150));
        double halfSector = Math.Min(Math.Atan(105 / toLoc), 3 * MathUtil.DegToRad);
        double theta = (end.GlideSlopeDeg ?? 3.0) * MathUtil.DegToRad;
        string ident = "I-" + airportIdent[^Math.Min(3, airportIdent.Length)..];
        bool published = frequencyHz is not null;
        int id = Add(new NavStation(NavaidKind.Localizer, ident, freq, loc, Wgs84.GeodeticToEcef(loc), 18 * Nm, 0, c, halfSector, published),
            NavBand.VhfNav);
        Add(new NavStation(NavaidKind.GlideSlope, ident, freq, gs, Wgs84.GeodeticToEcef(gs), 10 * Nm, 0, c, theta, published),
            NavBand.GlideSlope);
        return id;
    }

    private static ulong StableHash(string s)
    {
        ulong h = 0xCBF2_9CE4_8422_2325UL;
        foreach (char ch in s.ToUpperInvariant())
            h = (h ^ ch) * 0x0000_0100_0000_01B3UL;
        return h;
    }

    /// <summary>A frequency as the cockpit shows it (MHz with two decimals, or kHz for an NDB).</summary>
    /// <param name="station">The station.</param>
    /// <returns>Text.</returns>
    public static string FormatFrequency(in NavStation station) => station.Kind == NavaidKind.Ndb
        ? (station.FrequencyHz / 1e3).ToString("0.#", CultureInfo.InvariantCulture) + " kHz"
        : (station.FrequencyHz / 1e6).ToString("0.00", CultureInfo.InvariantCulture) + " MHz";
}
