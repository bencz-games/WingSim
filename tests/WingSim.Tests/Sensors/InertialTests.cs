using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Sensors;
using WingSim.FlightDynamics.Sensors.Inertial;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests.Sensors;

/// <summary>
/// The strapdown inertial navigation of research 14 A4 §4: a perfect navigator reproduces the truth, and the errors of a
/// navigation-grade unit produce, without any tabulated drift, the Schuler oscillation (period 2π√(R/g) = 84.4 min) and
/// a position error growth within the ARINC 704 class (2 NM/h at 95 %).
/// </summary>
public sealed class InertialTests(ITestOutputHelper output)
{
    private const double Nm = 1852;
    private static readonly GeodeticPosition Here = GeodeticPosition.FromDegrees(45, 10, 300);

    /// <summary>A body at rest on the Earth, level, nose to the given true heading.</summary>
    private static RigidBodyState AtRest(GeodeticPosition p, double headingDeg) =>
        RigidBodyState.FromGeodetic(p, 0, 0, headingDeg * MathUtil.DegToRad, Vec3d.Zero);

    /// <summary>Level flight due east along a parallel at constant height and ground speed (exact kinematics).</summary>
    private static RigidBodyState EastAlongParallel(GeodeticPosition start, double speed, double t)
    {
        double a = Wgs84.SemiMajorAxis, e2 = Wgs84.EccentricitySquared;
        double s = Math.Sin(start.Latitude);
        double n = a / Math.Sqrt(1 - e2 * s * s);
        double radius = (n + start.Height) * Math.Cos(start.Latitude);
        var p = start with { Longitude = start.Longitude + speed * t / radius };
        return RigidBodyState.FromGeodetic(p, 0, 0, Math.PI / 2, new Vec3d(speed, 0, 0));
    }

    private static double Radial(Vec3d a, Vec3d b) => (a - b).Length;

    private static void Run(StrapdownNavigator nav, InertialSensorErrors? errors, Func<double, RigidBodyState> truth, double hours,
        double dt, Action<double, RigidBodyState>? sample = null)
    {
        int steps = (int)Math.Round(hours * 3600 / dt);
        var s0 = truth(0);
        for (int k = 0; k < steps; k++)
        {
            double t = k * dt;
            var s1 = truth(t + dt);
            InertialMath.TrueIncrements(s0, s1, t, dt, Vec3d.Zero, out var dth, out var dv);
            errors?.Apply(ref dth, ref dv, dt);
            nav.Update(dth, dv, dt, s1.Geodetic.Height, 60);
            sample?.Invoke(t + dt, s1);
            s0 = s1;
        }
    }

    [Fact]
    public void PerfectNavigatorReproducesTheTruth()
    {
        // At rest for an hour and cruising east at 250 m/s for an hour: an error-free unit must stay on the truth.
        foreach (bool flying in new[] { false, true })
        {
            Func<double, RigidBodyState> truth = flying ? t => EastAlongParallel(Here with { Height = 10_000 }, 250, t) : _ => AtRest(Here, 30);
            var nav = new StrapdownNavigator();
            var s0 = truth(0);
            nav.Initialise(0, s0.PositionEcef, s0.VelocityEcef, s0.BodyToEcef);
            double worst = 0;
            Run(nav, null, truth, 1, 0.1, (t, s) => worst = Math.Max(worst, Radial(nav.PositionEcef, s.PositionEcef)));
            output.WriteLine($"{(flying ? "cruise" : "rest")}: worst position error over 1 h {worst:0.000} m");
            Assert.True(worst < 1.0, $"perfect navigator drifted {worst:0.00} m");
        }
    }

    [Fact]
    public void AccelerometerBiasGivesTheSchulerOscillation()
    {
        // A 50 µg north accelerometer bias at rest, attitude initialised exactly: δx = b·R/g·(1 − cos ω_s·t),
        // ω_s = √(g/R). The period emerges from the mechanisation.
        var nav = new StrapdownNavigator();
        var truth = AtRest(Here, 0);
        nav.Initialise(0, truth.PositionEcef, truth.VelocityEcef, truth.BodyToEcef);
        var errors = new InertialSensorErrors(new InertialErrorDefinition
        {
            GyroBiasDegPerHour = 0, GyroRandomWalkDegPerRootHour = 0, AccelBiasMicroG = 0, AccelNoiseMicroGPerRootHz = 0,
            GyroScaleFactorPpm = 0, AccelScaleFactorPpm = 0, MisalignmentMicroRad = 0,
        }, 1) { AccelBias = new Vec3d(50e-6 * 9.80665, 0, 0) };
        var ned = Wgs84.NedToEcef(Here.Latitude, Here.Longitude);
        var north = new List<(double T, double V)>();
        Run(nav, errors, _ => truth, 5, 1.0, (t, s) => north.Add((t, ned.InverseRotate(nav.VelocityEcef).X)));
        // Period from the zero crossings of the north velocity error (down-crossings).
        var crossings = new List<double>();
        for (int i = 1; i < north.Count; i++)
        {
            if (north[i - 1].V > 0 && north[i].V <= 0)
                crossings.Add(north[i - 1].T + (north[i].T - north[i - 1].T) * north[i - 1].V / (north[i - 1].V - north[i].V));
        }
        Assert.True(crossings.Count >= 3, $"only {crossings.Count} Schuler cycles");
        double period = (crossings[^1] - crossings[0]) / (crossings.Count - 1) / 60;
        // Schuler period at this point: 2π·√(R/g) with the local radius and gravity (≈ 84.4 min).
        output.WriteLine($"Schuler period {period:0.00} min over {crossings.Count - 1} cycles");
        Assert.InRange(period, 84.4 - 0.5, 84.4 + 0.5);
        double peak = north.Max(p => Math.Abs(p.V));
        // Velocity amplitude b·√(R/g) = 50e-6·9.80665·√(6.37e6/9.81) = 0.395 m/s.
        output.WriteLine($"north velocity error amplitude {peak:0.000} m/s (b·√(R/g) = 0.395)");
        Assert.InRange(peak, 0.36, 0.43);
    }

    [Fact]
    public void InsDriftIsNavigationGrade()
    {
        // Monte Carlo over seeds: the unit is aligned by gyrocompassing (its own biased sensors at rest), then sits for
        // 5 h or flies east at 250 m/s for 5 h. ARINC 704: radial error ≤ 2 NM/h at 95 %.
        var def = new InertialErrorDefinition();
        var start = GeodeticPosition.FromDegrees(45, 10, 300);
        var rates = new List<(double AtRest, double Cruise)>();
        for (ulong seed = 1; seed <= 40; seed++)
        {
            double Drift(Func<double, RigidBodyState> truth, double dt)
            {
                var errors = new InertialSensorErrors(def, seed);
                var s0 = truth(0);
                // Alignment at rest at the start point, with this unit's sensors.
                var rest = AtRest(start, s0.BodyToNed(s0.Geodetic).ToEuler().Yaw * MathUtil.RadToDeg);
                var g = Wgs84.GravitationEcef(rest.PositionEcef)
                        - Vec3d.Cross(Wgs84.EarthRotationEcef, Vec3d.Cross(Wgs84.EarthRotationEcef, rest.PositionEcef));
                var dv = rest.BodyToEcef.InverseRotate(-g);
                var dth = rest.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef);
                errors.NoiseOff = true;
                errors.Apply(ref dth, ref dv, 1.0);
                errors.NoiseOff = false;
                var bodyToNed = InertialMath.Gyrocompass(dv, dth);
                var geo = s0.Geodetic;
                var nav = new StrapdownNavigator();
                nav.Initialise(0, s0.PositionEcef, s0.VelocityEcef, (Wgs84.NedToEcef(geo.Latitude, geo.Longitude) * bodyToNed).Normalized());
                double worstRate = 0;
                Run(nav, errors, truth, 5, dt, (t, s) =>
                {
                    if (t >= 1800)
                        worstRate = Math.Max(worstRate, Radial(nav.PositionEcef, s.PositionEcef) / Nm / (t / 3600));
                });
                return worstRate;
            }
            rates.Add((Drift(_ => AtRest(start, 0), 2.0), Drift(t => EastAlongParallel(start with { Height = 11_000 }, 250, t), 0.5)));
        }
        var rest95 = rates.Select(r => r.AtRest).OrderBy(x => x).ElementAt((int)(0.95 * rates.Count) - 1);
        var cruise95 = rates.Select(r => r.Cruise).OrderBy(x => x).ElementAt((int)(0.95 * rates.Count) - 1);
        output.WriteLine($"95th percentile drift rate: rest {rest95:0.00} NM/h, cruise {cruise95:0.00} NM/h; " +
                         $"median rest {rates.Select(r => r.AtRest).Order().ElementAt(rates.Count / 2):0.00}, cruise {rates.Select(r => r.Cruise).Order().ElementAt(rates.Count / 2):0.00}");
        Assert.True(rest95 <= 2.0, $"rest drift {rest95:0.00} NM/h");
        Assert.True(cruise95 <= 2.0, $"cruise drift {cruise95:0.00} NM/h");
        // A navigation-grade unit does drift: an error-free result would mean the errors are not reaching the solution.
        Assert.True(cruise95 > 0.1);
    }

    [Fact]
    public void GyrocompassHeadingErrorIsEastGyroBiasOverEarthRate()
    {
        // δψ = ε_E/(Ω·cos φ) rad: a 0.01°/h east gyro bias at 45° gives 0.054°.
        foreach (double lat in new[] { 0.0, 45.0, 70.0 })
        {
            var p = GeodeticPosition.FromDegrees(lat, 0, 0);
            var rest = AtRest(p, 0);
            var g = Wgs84.GravitationEcef(rest.PositionEcef)
                    - Vec3d.Cross(Wgs84.EarthRotationEcef, Vec3d.Cross(Wgs84.EarthRotationEcef, rest.PositionEcef));
            var f = rest.BodyToEcef.InverseRotate(-g);
            var w = rest.BodyToEcef.InverseRotate(Wgs84.EarthRotationEcef) + new Vec3d(0, 0.01 * Math.PI / 180 / 3600, 0);
            var (_, _, yaw) = InertialMath.Gyrocompass(f, w).ToEuler();
            double expected = 0.01 / (15.041 * Math.Cos(lat * MathUtil.DegToRad)) * MathUtil.RadToDeg; // the ratio is in radians
            output.WriteLine($"lat {lat}: heading error {Math.Abs(MathUtil.WrapPi(yaw)) * MathUtil.RadToDeg:0.0000}°, ε/(Ω cos φ) = {expected:0.0000}°");
            Assert.Equal(expected, Math.Abs(MathUtil.WrapPi(yaw)) * MathUtil.RadToDeg, expected * 0.02 + 1e-5);
        }
    }
}
