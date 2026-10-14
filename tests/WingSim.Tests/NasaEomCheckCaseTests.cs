using System.Globalization;
using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.Environment.Atmosphere;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The NASA TM-2015-218675 atmospheric check cases 1–3 (research 14, spec A0 §2): the equations-of-motion kernel
/// (<see cref="RigidBodyIntegrator"/>: J2 gravity, rotating Earth, Euler's equation, quaternion attitude) against the
/// envelope of the six NESC simulations (<c>Data/NasaEom2015</c>, made by <c>tools/validation/nasa_eom/make_envelope.py</c>).
/// Every variable of every 10 Hz sample must lie in [min − floor, max + floor] of the published simulations.
/// </summary>
public sealed class NasaEomCheckCaseTests(ITestOutputHelper output)
{
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void KernelStaysInsideThePublishedEnvelope(int checkCase)
    {
        var envelope = NasaEomEnvelope.Load(checkCase);
        var run = NasaEomCases.Run(checkCase, 240);
        // Per variable: largest excess beyond the envelope and largest distance from the median, both in floors.
        var worst = new Dictionary<string, (double Excess, double FromMedian, double Time, int Outside)>();
        int failures = 0;
        var firstFailures = new List<string>();
        foreach (var row in envelope.Rows)
        {
            var sample = run.SampleAt(row.Time);
            foreach (var variable in NasaEomEnvelope.Variables)
            {
                if (!row.TryGet(variable.Name, out double median, out double lo, out double hi))
                    continue;
                double value = sample[variable.Name];
                double floor = variable.Floor(median);
                double dev = variable.IsAngle ? Wrap180(value - median) : value - median;
                // Excess beyond the envelope in units of the floor (0 inside the envelope, ≤ 1 inside the floor band).
                double ratio = dev < lo ? (lo - dev) / floor : dev > hi ? (dev - hi) / floor : 0;
                var w = worst.GetValueOrDefault(variable.Name);
                worst[variable.Name] = (Math.Max(w.Excess, ratio), Math.Max(w.FromMedian, Math.Abs(dev) / floor),
                    ratio > w.Excess ? row.Time : w.Time, w.Outside + (ratio > 0 ? 1 : 0));
                if (ratio > 1)
                {
                    failures++;
                    if (firstFailures.Count < 10)
                        firstFailures.Add($"t={row.Time:0.0} {variable.Name} = {value:G12} outside [{median + lo:G12}, {median + hi:G12}] ± {floor:G3}");
                }
            }
        }
        output.WriteLine($"Case {checkCase}: {envelope.Rows.Count} samples × {NasaEomEnvelope.Variables.Length} variables, {failures} outside the envelope ± floor");
        foreach (var (name, w) in worst)
            output.WriteLine($"  {name,-16} max |x − median| {w.FromMedian,8:0.000} floors; outside the envelope at {w.Outside,3} samples, by at most {w.Excess:0.000} floors (t = {w.Time:0.0} s)");
        Assert.True(failures == 0, string.Join(System.Environment.NewLine, firstFailures));
    }

    [Fact]
    public void DroppedSphereHasNoInertialRotation()
    {
        // Case 1: the local frame's rate −Ω_E about north cancels the Earth's rotation, so the inertial rate is zero and
        // stays zero (no torque, Euler's equation keeps ω = 0 exactly).
        var run = NasaEomCases.Run(1, 240);
        double max = run.States.Max(s => s.AngularVelocityBody.Length);
        output.WriteLine($"Case 1: max |ω_inertial| over 30 s = {max:E3} rad/s");
        Assert.True(max < 1e-12, $"|ω| = {max:E3} rad/s");
    }

    [Fact]
    public void TumblingBrickConservesRotationalEnergyAndMomentum()
    {
        // Case 2: torque-free, so ½ωᵀIω and |Iω| are invariants of the exact motion; RK4 at 240 Hz drifts ~(ω·Δt)⁴/step.
        var run = NasaEomCases.Run(2, 240);
        var inertia = NasaEomCases.BrickInertia;
        double e0 = RotationalEnergy(run.States[0], inertia), h0 = (inertia * run.States[0].AngularVelocityBody).Length;
        double maxE = 0, maxH = 0;
        foreach (var s in run.States)
        {
            maxE = Math.Max(maxE, Math.Abs(RotationalEnergy(s, inertia) / e0 - 1));
            maxH = Math.Max(maxH, Math.Abs((inertia * s.AngularVelocityBody).Length / h0 - 1));
        }
        output.WriteLine($"Case 2: max relative drift over 30 s: energy {maxE:E3}, |H| {maxH:E3}");
        Assert.True(maxE < 1e-9, $"rotational energy drift {maxE:E3}");
        Assert.True(maxH < 1e-9, $"angular momentum drift {maxH:E3}");
    }

    [Fact]
    public void DampedBrickLosesRotationalEnergyMonotonically()
    {
        var run = NasaEomCases.Run(3, 240);
        var inertia = NasaEomCases.BrickInertia;
        double previous = double.PositiveInfinity;
        int increases = 0;
        foreach (var s in run.States)
        {
            double e = RotationalEnergy(s, inertia);
            if (e > previous)
                increases++;
            previous = e;
        }
        double ratio = RotationalEnergy(run.States[^1], inertia) / RotationalEnergy(run.States[0], inertia);
        output.WriteLine($"Case 3: rotational energy after 30 s = {ratio:E3} of the initial; {increases} steps where it rose");
        Assert.Equal(0, increases);
    }

    internal static double RotationalEnergy(in RigidBodyState s, in Mat3d inertia) =>
        0.5 * Vec3d.Dot(s.AngularVelocityBody, inertia * s.AngularVelocityBody);

    internal static double Wrap180(double deg) => deg - 360.0 * Math.Floor((deg + 180.0) / 360.0);
}

/// <summary>Set-up of the NASA atmospheric check cases 1–3 on the WingSim kernel (spec A0 §2.2–2.4).</summary>
internal static class NasaEomCases
{
    /// <summary>Brick of cases 2 and 3: 5 lbm, 8″ × 4″ × 2.25″ (brick_inertia.dml).</summary>
    public const double BrickMass = 0.155404754 * 14.59390294;

    /// <summary>Brick inertia, kg·m² (0.001894220 / 0.006211019 / 0.007194665 slug·ft²).</summary>
    public static readonly Mat3d BrickInertia = Mat3d.Diagonal(
        0.001894220 * Units.SlugFt2ToKgM2, 0.006211019 * Units.SlugFt2ToKgM2, 0.007194665 * Units.SlugFt2ToKgM2);

    /// <summary>Start: 30 000 ft above the ellipsoid at 0°N 0°E, at rest relative to the Earth, body X north, Z down.</summary>
    public static readonly GeodeticPosition Start = GeodeticPosition.FromDegrees(0, 0, 30000 * Units.FeetToMeters);

    /// <summary>
    /// The initial state. The NASA rates are relative to the local frame (the errata); at rest that frame does not
    /// rotate relative to the Earth, so they are the Earth-relative rates that <see cref="RigidBodyState.FromGeodetic"/>
    /// takes. NASA tabulates them with its ω_E = 7.2921130e-5 rad/s (−0.004178073°/s; 9.995821927°/s); here the
    /// inertial rates they stand for (0, and 10/20/30°/s) are rebuilt with WingSim's ω_E, so case 1 starts with an
    /// exactly zero inertial rate whatever the last digit of ω_E.
    /// </summary>
    public static RigidBodyState InitialState(int checkCase)
    {
        var inertialDegPerS = checkCase == 1 ? Vec3d.Zero : new Vec3d(10, 20, 30);
        // Body X points north at the equator: the Earth's rotation is +Ω_E about body X.
        var earthRelative = inertialDegPerS * MathUtil.DegToRad - new Vec3d(Wgs84.RotationRate, 0, 0);
        return RigidBodyState.FromGeodetic(Start, 0, 0, 0, Vec3d.Zero, earthRelative);
    }

    public static MassProperties Mass(int checkCase) => checkCase == 1
        ? new MassProperties(14.59390294, Mat3d.Diagonal(1, 1, 1)) // 1 slug sphere: no load acts on it
        : new MassProperties(BrickMass, BrickInertia);

    public static IForceModel Loads(int checkCase) => checkCase == 3 ? new BrickDamping() : new NoLoads();

    /// <summary>Integrates 30 s at <paramref name="stepHz"/>; the states include t = 0.</summary>
    public static CheckCaseRun Run(int checkCase, int stepHz, IIntegrationObserver? observer = null)
    {
        double dt = 1.0 / stepHz;
        int steps = 30 * stepHz;
        var states = new RigidBodyState[steps + 1];
        var s = states[0] = InitialState(checkCase);
        var mass = Mass(checkCase);
        var loads = Loads(checkCase);
        for (int i = 0; i < steps; i++)
            states[i + 1] = s = RigidBodyIntegrator.Step(s, mass, loads, i * dt, dt, observer);
        return new CheckCaseRun(states, stepHz);
    }

    private sealed class NoLoads : IForceModel
    {
        public Wrench ComputeLoads(in RigidBodyState state, double time, bool isFirstStage) => default;
        public Vec3d InternalAngularMomentumBody => Vec3d.Zero;
    }

    /// <summary>
    /// Case 3's brick aerodynamics (brick_aero.dml, Mod C): rate damping only, Clp = Cmq = Cnr = −1, no force (the
    /// published aero forces are zero). L = q̄·S·b·Clp·pb/2V, M = q̄·S·c̄·Cmq·qc̄/2V, N = q̄·S·b·Cnr·rb/2V with the true
    /// airspeed clamped at the model's <c>minValue</c> of 0.5 ft/s; rates relative to the air (the Earth: no wind);
    /// ρ of US-1976 at the geometric altitude.
    /// </summary>
    internal sealed class BrickDamping : IForceModel
    {
        private const double S = 0.22222 * Units.FeetToMeters * Units.FeetToMeters;
        private const double B = 0.33333 * Units.FeetToMeters;
        private const double C = 0.66667 * Units.FeetToMeters;
        private const double MinSpeed = 0.5 * Units.FeetToMeters;

        public Wrench ComputeLoads(in RigidBodyState state, double time, bool isFirstStage)
        {
            double rho = StandardAtmosphere.Sample(state.Geodetic.Height).Density;
            double v = state.VelocityEcef.Length;
            double qbar = 0.5 * rho * v * v;
            double vm = Math.Max(v, MinSpeed);
            var w = state.AngularVelocityRelativeToEarthBody;
            return new Wrench(Vec3d.Zero, new Vec3d(
                -qbar * S * B * (w.X * B / (2 * vm)),
                -qbar * S * C * (w.Y * C / (2 * vm)),
                -qbar * S * B * (w.Z * B / (2 * vm))));
        }

        public Vec3d InternalAngularMomentumBody => Vec3d.Zero;
    }
}

/// <summary>States of a check-case run and the NESC output variables computed from them.</summary>
internal sealed class CheckCaseRun(RigidBodyState[] states, int stepHz)
{
    public RigidBodyState[] States { get; } = states;

    /// <summary>The NESC variables (SI, degrees) at a multiple of 0.1 s (an exact step).</summary>
    public Dictionary<string, double> SampleAt(double time)
    {
        int index = (int)Math.Round(time * stepHz);
        Assert.True(Math.Abs(index - time * stepHz) < 1e-6, "sample instants must fall on steps");
        var s = States[index];
        var geo = s.Geodetic;
        var nedToEcef = Wgs84.NedToEcef(geo.Latitude, geo.Longitude);
        var vNed = nedToEcef.InverseRotate(s.VelocityEcef);
        var (roll, pitch, yaw) = (nedToEcef.Conjugate() * s.BodyToEcef).ToEuler();
        var w = s.AngularVelocityBody * MathUtil.RadToDeg;
        return new Dictionary<string, double>
        {
            ["ecef_x_m"] = s.PositionEcef.X,
            ["ecef_y_m"] = s.PositionEcef.Y,
            ["ecef_z_m"] = s.PositionEcef.Z,
            ["altitude_m"] = geo.Height,
            ["latitude_deg"] = geo.LatitudeDegrees,
            ["longitude_deg"] = geo.LongitudeDegrees,
            ["v_north_mps"] = vNed.X,
            ["v_east_mps"] = vNed.Y,
            ["v_down_mps"] = vNed.Z,
            ["yaw_deg"] = yaw * MathUtil.RadToDeg,
            ["pitch_deg"] = pitch * MathUtil.RadToDeg,
            ["roll_deg"] = roll * MathUtil.RadToDeg,
            ["p_inertial_dps"] = w.X,
            ["q_inertial_dps"] = w.Y,
            ["r_inertial_dps"] = w.Z,
            ["gravity_mps2"] = Wgs84.GravitationEcef(s.PositionEcef).Length,
            ["density_kgm3"] = StandardAtmosphere.Sample(geo.Height).Density,
        };
    }
}

/// <summary>The reduced reference of one check case: per 10 Hz sample and variable, median and the envelope.</summary>
internal sealed class NasaEomEnvelope
{
    /// <summary>A compared variable and its absolute tolerance floor (spec A0 §2.5).</summary>
    public sealed record Variable(string Name, double AbsoluteFloor, double RelativeFloor = 0, bool IsAngle = false)
    {
        public double Floor(double median) => AbsoluteFloor + RelativeFloor * Math.Abs(median);
    }

    public static readonly Variable[] Variables =
    [
        new("ecef_x_m", 0.03), new("ecef_y_m", 0.03), new("ecef_z_m", 0.03), new("altitude_m", 0.03),
        new("latitude_deg", 1e-7), new("longitude_deg", 1e-7),
        new("v_north_mps", 1e-3), new("v_east_mps", 1e-3), new("v_down_mps", 1e-3),
        new("yaw_deg", 0.01, IsAngle: true), new("pitch_deg", 0.01, IsAngle: true), new("roll_deg", 0.01, IsAngle: true),
        new("p_inertial_dps", 1e-3), new("q_inertial_dps", 1e-3), new("r_inertial_dps", 1e-3),
        new("gravity_mps2", 1e-5),
        new("density_kgm3", 0, RelativeFloor: 1e-5),
    ];

    public sealed class Row(double time, Dictionary<string, (double Median, double Lo, double Hi)> values)
    {
        public double Time { get; } = time;

        public bool TryGet(string name, out double median, out double lo, out double hi)
        {
            if (values.TryGetValue(name, out var v))
            {
                (median, lo, hi) = v;
                return true;
            }
            median = lo = hi = 0;
            return false;
        }
    }

    public List<Row> Rows { get; } = [];

    public static NasaEomEnvelope Load(int checkCase)
    {
        string path = Path.Combine(AppContext.BaseDirectory, "Data", "NasaEom2015", $"Atmos_0{checkCase}_envelope.csv");
        var envelope = new NasaEomEnvelope();
        string[]? header = null;
        foreach (string line in File.ReadLines(path))
        {
            if (line.StartsWith('#') || line.Length == 0)
                continue;
            var fields = line.Split(',');
            if (header is null)
            {
                header = fields;
                continue;
            }
            var values = new Dictionary<string, (double, double, double)>();
            for (int i = 1; i + 2 < fields.Length; i += 3)
            {
                if (fields[i].Length == 0)
                    continue;
                values[header[i]] = (Parse(fields[i]), Parse(fields[i + 1]), Parse(fields[i + 2]));
            }
            envelope.Rows.Add(new Row(Parse(fields[0]), values));
        }
        return envelope;
    }

    private static double Parse(string s) => double.Parse(s, CultureInfo.InvariantCulture);
}
