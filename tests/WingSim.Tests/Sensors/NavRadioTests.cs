using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Navigation;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Sensors;
using WingSim.Physics.RigidBody;
using WingSim.World.Airports;
using WingSim.World.Navigation;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The radio navigation receivers and the radio environment of research 14 A4 §6: DME slant range, a VOR shadowed by
/// terrain (line of sight and knife-edge diffraction over the DEM), the ILS deviations of ICAO Annex 10, and the
/// navaid database read from OurAirports.
/// </summary>
public sealed class NavRadioTests(ITestOutputHelper output)
{
    private const double Nm = 1852;
    private static readonly GeodeticPosition Origin = GeodeticPosition.FromDegrees(-23, -47, 0);

    // Receiver antenna at the rig's CG (x = −16) so the geometry is the CG's.
    private const string Receiver = """
        { "type": "sensor.nav_receiver", "name": "nav1", "index": 1, "kind": "vhf", "antenna": [-16, 0, 0],
          "frequencyVar": "controls.nav.1.freq_mhz", "courseVar": "controls.nav.1.course_deg", "dmeErrorNm": 0 }
        """;

    private static (SensorRig Rig, NavaidDatabase Db) Rig(Func<double, double, double>? terrain = null)
    {
        var ground = new FunctionGround(Origin, terrain ?? ((_, _) => 0));
        var db = new NavaidDatabase();
        var rig = new SensorRig(ground, null, Receiver);
        rig.Model.RadioEnvironment = new RadioEnvironment(db, ground);
        return (rig, db);
    }

    private static NavStation Station(NavaidKind kind, GeodeticPosition p, double mhz, double rangeNm = 130, double variationDeg = 0) =>
        new(kind, "TST", mhz * 1e6, p, Wgs84.GeodeticToEcef(p), rangeNm * Nm, variationDeg * MathUtil.DegToRad, 0, 0, true);

    private static RigidBodyState At(double east, double north, double height)
    {
        var p = Wgs84.EcefToGeodetic(new LocalTangentFrame(Origin).LocalToEcef(new Vec3d(east, north, height)));
        return RigidBodyState.FromGeodetic(p, 0, 0, 0, new Vec3d(120, 0, 0));
    }

    [Fact]
    public void DmeIsSlantRange()
    {
        var (rig, db) = Rig();
        db.Add(Station(NavaidKind.Dme, Origin with { Height = 5 }, 113.0), NavBand.Dme);
        rig["controls.nav.1.freq_mhz"] = 113.0;
        var s = At(0, 0, 6000 * Units.FeetToMeters);
        rig.Run(_ => s, 3);
        double expected = (6000 * Units.FeetToMeters - 5) / Nm;
        output.WriteLine($"6 000 ft over the DME: {rig["nav.1.dme_nm"]:0.000} NM (slant {expected:0.000} NM), valid {rig["nav.1.dme_valid"]}");
        Assert.Equal(1, rig["nav.1.dme_valid"]);
        Assert.Equal(0.99, rig["nav.1.dme_nm"], 0.02);
    }

    [Fact]
    public void VorShadowedByTerrain()
    {
        // A 600 m hill 20 km east of a VOR: a receiver 40 km east at 400 m is behind it; at 3 000 m it sees the VOR.
        static double Hill(double east, double north) => 600 * Math.Exp(-((east - 20_000) * (east - 20_000) + north * north) / (2 * 1500.0 * 1500.0));
        var (rig, db) = Rig(Hill);
        db.Add(Station(NavaidKind.Vor, Origin with { Height = 10 }, 114.5, variationDeg: -20), NavBand.VhfNav);
        rig["controls.nav.1.freq_mhz"] = 114.5;
        rig["controls.nav.1.course_deg"] = 110;
        rig.Run(_ => At(40_000, 0, 400), 0.5);
        output.WriteLine($"behind the hill: valid {rig["nav.1.valid"]}, margin {rig["nav.1.signal_db"]:0.0} dB");
        Assert.Equal(0, rig["nav.1.valid"]);

        rig.Run(_ => At(40_000, 0, 3000), 3); // past the cached profile distance
        double expectedRadial = 90 + 20; // true azimuth 090 from the station, variation 20° W
        double radial = rig["nav.1.radial_deg"];
        output.WriteLine($"above the hill: valid {rig["nav.1.valid"]}, margin {rig["nav.1.signal_db"]:0.0} dB, radial {radial:0.00}° (geometric {expectedRadial:0.00}°)");
        Assert.Equal(1, rig["nav.1.valid"]);
        Assert.Equal(expectedRadial, radial, 1.4);
        Assert.Equal(-1, rig["nav.1.to_from"]); // on the 110 radial with course 110: FROM
    }

    [Fact]
    public void IlsDeviationsMatchAnnex10()
    {
        // Formulas: 0.155 DDM at the sector edge, linear inside; glide slope 0.0875 DDM at 0.12·θ.
        double half = 2 * MathUtil.DegToRad;
        Assert.Equal(0.155, NavReceiverComponent.LocalizerDdm(half, half), 1e-12);
        Assert.Equal(0.0775, NavReceiverComponent.LocalizerDdm(half / 2, half), 0.0775 * 0.02);
        Assert.Equal(-0.155, NavReceiverComponent.LocalizerDdm(-half, half), 1e-12);
        double theta = 3 * MathUtil.DegToRad;
        Assert.Equal(0.0875, NavReceiverComponent.GlideSlopeDdm(0.88 * theta, theta), 1e-12);

        // Through the receiver: a synthesized ILS on a 3 000 m runway heading north from the origin.
        var (rig, db) = Rig();
        var end = new RunwayEndInfo("36", Origin, 0, 3000, 45, "ASP", true, 3.0, "18");
        db.AddIls("TEST", end, 110.3e6);
        rig["controls.nav.1.freq_mhz"] = 110.30;
        // At the threshold, 105 m to the left of the centre line (west), 15 m up: the edge of the course sector.
        rig.Run(_ => At(-105, 0, 15), 0.5);
        output.WriteLine($"threshold, 105 m left: LOC DDM {rig["nav.1.loc_ddm"]:0.0000} (Annex 10: 0.155), valid {rig["nav.1.loc_valid"]}");
        Assert.Equal(1, rig["nav.1.loc_valid"]);
        Assert.Equal(0.155, rig["nav.1.loc_ddm"], 0.155 * 0.02);
        // 5 NM out on the centre line, 0.12·θ below the glide path seen from the glide slope antenna.
        var gs = db.Stations.First(s => s.Kind == NavaidKind.GlideSlope);
        var frame = new LocalTangentFrame(gs.Position);
        double d = 5 * Nm;
        var gsEnu = new LocalTangentFrame(Origin).EcefToLocal(gs.PositionEcef);
        double h = d * Math.Tan(0.88 * theta);
        var pos = Wgs84.EcefToGeodetic(frame.LocalToEcef(new Vec3d(0, -d, h)));
        var state = RigidBodyState.FromGeodetic(pos, 0, 0, 0, new Vec3d(70, 0, 0));
        rig.Run(_ => state, 0.5);
        output.WriteLine($"5 NM, 0.12θ below: G/S DDM {rig["nav.1.gs_ddm"]:0.0000} (Annex 10: 0.0875), valid {rig["nav.1.gs_valid"]}; " +
                         $"LOC DDM {rig["nav.1.loc_ddm"]:0.0000} (GS antenna {gsEnu.X:0} m east of the centre line)");
        Assert.Equal(1, rig["nav.1.gs_valid"]);
        Assert.Equal(0.0875, rig["nav.1.gs_ddm"], 0.0875 * 0.02);
    }

    [Fact]
    public void OurAirportsNavaidsLoad()
    {
        using var reader = new StreamReader(Path.Combine(AppContext.BaseDirectory, "Data", "OurAirports", "navaids.csv"));
        var db = NavaidDatabase.FromOurAirports(reader);
        var bco = db.Stations.Where(s => s.Ident == "BCO").ToList();
        output.WriteLine(string.Join("; ", bco.Select(s => $"{s.Kind} {NavaidDatabase.FormatFrequency(s)} var {s.Variation * MathUtil.RadToDeg:0.0}°")));
        Assert.Contains(bco, s => s.Kind == NavaidKind.Vor && Math.Abs(s.FrequencyHz - 116.0e6) < 1);
        Assert.Contains(bco, s => s.Kind == NavaidKind.Dme);
        Assert.Equal(-18.007, bco.First(s => s.Kind == NavaidKind.Vor).Variation * MathUtil.RadToDeg, 1e-6);
        Assert.Single(db.OnFrequency(NavBand.VhfNav, 116.0e6));
    }
}
