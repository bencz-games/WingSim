using System.Globalization;
using WingSim.Core.Geodesy;

namespace WingSim.Tests;

/// <summary>WMM2025 against NOAA's published test values (WMM2025_TestValues.txt, NCEI, 2024).</summary>
public sealed class WorldMagneticModelTests
{
    public static TheoryData<double, double, double, double, double, double, double, double> TestValues()
    {
        var data = new TheoryData<double, double, double, double, double, double, double, double>();
        foreach (var line in File.ReadLines(Path.Combine(AppContext.BaseDirectory, "Data", "Wmm", "WMM2025_TestValues.txt")))
        {
            if (line.StartsWith('#') || line.Trim().Length == 0)
                continue;
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(v => double.Parse(v, CultureInfo.InvariantCulture)).ToArray();
            // year, altitude km, lat, lon, D, I, H, X, Y, Z → year, alt, lat, lon, D, X, Y, Z
            data.Add(f[0], f[1], f[2], f[3], f[4], f[7], f[8], f[9]);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(TestValues))]
    public void MatchesTheReportTestValues(double year, double altitudeKm, double lat, double lon, double declination, double x, double y, double z)
    {
        // The test values give the height above the WGS-84 ellipsoid.
        var field = WorldMagneticModel.Current.Field(GeodeticPosition.FromDegrees(lat, lon, altitudeKm * 1000), year);
        Assert.Equal(x, field.North, 0.5);
        Assert.Equal(y, field.East, 0.5);
        Assert.Equal(z, field.Down, 0.5);
        Assert.Equal(declination, field.DeclinationDeg, 0.01);
    }

    [Fact]
    public void GuarulhosRunway10LIsAbout096Magnetic()
    {
        // SBGR 10L: 074° true; declination ≈ −22° (west) in 2026 → ≈ 096° magnetic (charts: 10L, 095°–096°).
        double d = WorldMagneticModel.Current.DeclinationDeg(GeodeticPosition.FromDegrees(-23.434, -46.483, 750), new DateTime(2026, 10, 11, 0, 0, 0, DateTimeKind.Utc));
        Assert.InRange(d, -23.5, -21.0);
        Assert.InRange(74 - d, 095, 097.5);
    }
}
