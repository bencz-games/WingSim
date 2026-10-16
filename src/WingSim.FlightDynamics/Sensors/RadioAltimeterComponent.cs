using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.Executive;
using WingSim.Physics.Contact;
using WingSim.Sdk.Control;
using WingSim.Sdk.Variables;

namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// A radio altimeter (<c>"type": "sensor.radio_altimeter"</c>, research 14 A4 §5): an FMCW radar (4.3 GHz, ARINC 707)
/// whose tracker locks on the <b>leading edge</b> of the ground return, i.e. the shortest range inside the antenna beam
/// that returns enough power, not the height under the CG.
/// <para>
/// The beam is sampled by a polar grid of rays (centre + rings × azimuths, out to twice the half-power angle) from the
/// antenna on the belly. Each ray meets the ground of <see cref="IGroundProvider"/> (the Copernicus DSM in the game:
/// tree tops and buildings included, as the real radar sees them); its return strength relative to the detection
/// threshold is G²(off-axis)·σ⁰(incidence)/(R²·cos i) against a nadir land return at the detection range (the beam-filling
/// radar equation of an extended target), with a Gaussian antenna pattern of the package's half-power angle,
/// a diffuse cos² law for land and the specular Kirchhoff (geometric optics) law for water,
/// σ⁰ = |Γ|²·sec⁴i·exp(−tan²i/s²)/s² with the Cox–Munk mean-square slope s². Banking over calm water moves the specular
/// point out of the beam: the return can be lost; a ridge beside the track gives a shorter range than the vertical.
/// </para>
/// Outputs <c>ra.N.height_ft</c> (after the installation offset and the <see cref="Sensor"/> stage on
/// <c>failures.ra.N</c>) and <c>ra.N.valid</c> (0 normal, 1 no computed data: no lock or above the indicating range).
/// Runs at its rate group; between measurements the output is held.
/// </summary>
public sealed class RadioAltimeterComponent : SensorComponent
{
    private const double WaterReflectivity = 0.64; // |Γ|² of sea water at 4.3 GHz, normal incidence [est]
    private readonly RadioAltimeterDefinition _def;
    private readonly Vec3d _position;
    private readonly Vec3d[] _rays;
    private Sensor _output = null!;
    private VariableBus _bus = null!;
    private VarHandle _height, _valid;
    private double _sinceMeasure, _period;
    private double _range;
    private bool _locked, _initialised;

    /// <summary>Builds the altimeter.</summary>
    /// <param name="definition">The <c>sensor.radio_altimeter</c> entry.</param>
    public RadioAltimeterComponent(RadioAltimeterDefinition definition) : base(definition.Name)
    {
        _def = definition;
        _position = Vec(definition.Position);
        _period = 1.0 / Math.Max(definition.RateHz, 1);
        int rings = Math.Max(definition.Rings, 1), az = Math.Max(definition.Azimuths, 3);
        var rays = new List<Vec3d> { Vec3d.UnitZ };
        double maxOff = 2 * definition.HalfBeamDeg * MathUtil.DegToRad;
        for (int k = 1; k <= rings; k++)
        {
            double off = maxOff * k / rings;
            for (int j = 0; j < az; j++)
            {
                double phi = 2 * Math.PI * (j + 0.5 * (k % 2)) / az;
                rays.Add(new Vec3d(Math.Sin(off) * Math.Cos(phi), Math.Sin(off) * Math.Sin(phi), Math.Cos(off)));
            }
        }
        _rays = rays.ToArray();
    }

    /// <summary>Last measured range to the leading edge (before the installation offset), m; NaN without lock.</summary>
    public double Range => _locked ? _range : double.NaN;

    /// <inheritdoc />
    public override void Bind(VariableBus bus)
    {
        _bus = bus;
        int n = _def.Index;
        _height = bus.Register($"ra.{n}.height_ft", "ft", 0, Name, "Radio altitude");
        _valid = bus.Register($"ra.{n}.valid", "", 1, Name, "SensorValidity: 0 normal, 1 no computed data, 2 failure");
        _output = CreateSensorStage(bus, $"failures.ra.{n}", Seed(Name, (ulong)n), $"Radio altimeter {n} (SensorFailure)");
        _output.NoiseSigma = _def.NoiseFt;
        _output.Minimum = -20;
        _output.Maximum = 8000;
        _output.FailureBias = 500;
        // Stagger several altimeters over the rate group.
        _sinceMeasure = _period * ((n - 1) % 4) / 4.0;
    }

    /// <inheritdoc />
    public override void Repair() => _initialised = false;

    /// <summary>
    /// Measures the leading-edge range over the ground provider: the shortest range among the beam samples whose return
    /// clears the detection threshold, or NaN.
    /// </summary>
    /// <param name="ground">The ground.</param>
    /// <param name="antennaEcef">Antenna position, ECEF, m.</param>
    /// <param name="bodyToEcef">Attitude (the antenna's boresight is body +Z).</param>
    /// <returns>Range, m, or NaN without a return.</returns>
    public double MeasureRange(IGroundProvider ground, Vec3d antennaEcef, Quatd bodyToEcef)
    {
        var nadir = ground.Query(antennaEcef);
        double h0 = nadir.HeightAboveGround;
        double detection = _def.DetectionRangeFt * Units.FeetToMeters;
        if (h0 > detection * 1.5 || h0 < -1)
            return double.NaN;
        var geo = Wgs84.EcefToGeodetic(antennaEcef);
        var up = Wgs84.UpEcef(geo.Latitude, geo.Longitude);
        var boresight = bodyToEcef.Rotate(Vec3d.UnitZ);
        double best = double.PositiveInfinity;
        var bestPoint = Vec3d.Zero;
        var bestSample = nadir;
        double hPlane = Math.Max(h0, 0.05);
        // The beam's rays, then the local vertical (the specular point over water, wherever the beam points).
        for (int i = 0; i <= _rays.Length; i++)
        {
            GroundSample g;
            Vec3d groundPoint;
            if (i == _rays.Length)
            {
                g = nadir;
                groundPoint = antennaEcef - up * h0;
            }
            else
            {
                var d = bodyToEcef.Rotate(_rays[i]);
                double down = -Vec3d.Dot(d, up);
                if (down < 0.1 || !CastRay(ground, antennaEcef, d, up, down, hPlane, detection * 1.5, out groundPoint, out g))
                    continue;
            }
            double r = Return(antennaEcef, boresight, groundPoint, g, detection, out bool detected);
            if (r < 1e-3)
                return 0;
            if (detected && r < best)
            {
                best = r;
                bestPoint = groundPoint;
                bestSample = g;
            }
        }
        if (double.IsPositiveInfinity(best))
            return double.NaN;
        // The leading edge between the samples: from the nearest detected return, walk to the point of the terrain nearest
        // the antenna (the foot of the perpendicular on the local tangent plane, put back on the terrain) — a narrow
        // ridge or a building the coarse grid straddles.
        for (int k = 0; k < 4; k++)
        {
            var n = bestSample.NormalEcef;
            var p = antennaEcef - n * Vec3d.Dot(antennaEcef - bestPoint, n);
            var g = ground.Query(p);
            var q = p - up * g.HeightAboveGround;
            double r = Return(antennaEcef, boresight, q, g, detection, out bool detected);
            if (!detected || r >= best - 0.01)
                break;
            best = r;
            bestPoint = q;
            bestSample = g;
        }
        return best;
    }

    /// <summary>
    /// Where a ray from the antenna first meets the terrain (a heightfield ray cast over <see cref="IGroundProvider"/>):
    /// steps of the point's height above the ground divided by the ray's descent rate (exact over level ground, so one
    /// query there), and once a step lands below the ground, regula falsi (Illinois) on that height between the last point
    /// above and the first below: terrain rising into the beam — a ridge, a hangar, a tree line — is met where the ray
    /// meets it, not where it would meet the ground plane below the antenna.
    /// </summary>
    /// <param name="ground">The ground.</param>
    /// <param name="antennaEcef">Antenna position, ECEF, m.</param>
    /// <param name="direction">Unit ray direction, ECEF.</param>
    /// <param name="up">Local vertical, ECEF.</param>
    /// <param name="down">Descent rate of the ray (−direction·up, &gt; 0).</param>
    /// <param name="height">Height of the antenna above the ground below it, m (&gt; 0).</param>
    /// <param name="maxRange">Range beyond which the ray is abandoned, m.</param>
    /// <param name="point">The terrain point met, ECEF.</param>
    /// <param name="sample">The ground sample there.</param>
    /// <returns>True when the ray meets the terrain within the range.</returns>
    private static bool CastRay(IGroundProvider ground, Vec3d antennaEcef, Vec3d direction, Vec3d up, double down, double height,
        double maxRange, out Vec3d point, out GroundSample sample)
    {
        const int MaxSteps = 6, Refinements = 5;
        const double Tolerance = 0.05; // m of height above the ground counted as on it
        double s0 = 0, f0 = height;
        double s1 = height / down;
        for (int k = 0; k < MaxSteps && s1 <= maxRange; k++)
        {
            var g1 = ground.Query(antennaEcef + direction * s1);
            double f1 = g1.HeightAboveGround;
            if (f1 <= Tolerance)
            {
                // Bracketed: f0 > 0 (above the ground) at s0, f1 ≤ 0 at s1.
                int side = 0;
                for (int j = 0; j < Refinements && f1 < -Tolerance; j++)
                {
                    double s = s1 - f1 * (s1 - s0) / (f1 - f0);
                    var g = ground.Query(antennaEcef + direction * s);
                    double f = g.HeightAboveGround;
                    if (f > Tolerance)
                    {
                        s0 = s;
                        f0 = f;
                        if (side == -1)
                            f1 *= 0.5; // Illinois: the retained end's value halves when the same end is kept twice
                        side = -1;
                    }
                    else
                    {
                        s1 = s;
                        f1 = f;
                        g1 = g;
                        if (side == 1)
                            f0 *= 0.5;
                        side = 1;
                    }
                }
                point = antennaEcef + direction * s1 - up * g1.HeightAboveGround;
                sample = g1;
                return true;
            }
            s0 = s1;
            f0 = f1;
            s1 += f1 / down;
        }
        point = Vec3d.Zero;
        sample = default;
        return false;
    }

    /// <summary>
    /// Range to a ground point and whether its return clears the detection threshold: G²(off-axis)·σ⁰(incidence)
    /// /(R²·cos i) against a nadir land return at the detection range.
    /// </summary>
    private double Return(Vec3d antennaEcef, Vec3d boresight, Vec3d groundPoint, in GroundSample g, double detection, out bool detected)
    {
        var los = groundPoint - antennaEcef;
        double r = los.Length;
        if (r < 1e-3)
        {
            detected = true;
            return r;
        }
        var dir = los / r;
        double halfBeam = _def.HalfBeamDeg * MathUtil.DegToRad;
        double off = Math.Acos(Math.Clamp(Vec3d.Dot(dir, boresight), -1, 1));
        double gain = Math.Exp(-Math.Log(2) * (off / halfBeam) * (off / halfBeam));
        double cosInc = Math.Clamp(-Vec3d.Dot(dir, g.NormalEcef), 0.02, 1);
        double sigma;
        if (g.Surface == SurfaceType.Water)
        {
            double s2 = _def.WaterMeanSquareSlope;
            double tan2 = (1 - cosInc * cosInc) / (cosInc * cosInc);
            sigma = WaterReflectivity * Math.Exp(-tan2 / s2) / (s2 * cosInc * cosInc * cosInc * cosInc);
        }
        else
        {
            sigma = _def.LandSigma0 * cosInc * cosInc;
        }
        double snr = gain * gain * sigma / _def.LandSigma0 * (detection * detection) / (r * r * cosInc);
        detected = snr >= 1;
        return r;
    }

    /// <inheritdoc />
    protected override void Measure(StepContext env, SensorFrame frame)
    {
        double dt = frame.Dt;
        _sinceMeasure += dt;
        if (!_initialised || _sinceMeasure >= _period - 1e-9)
        {
            _sinceMeasure = _initialised ? _sinceMeasure - _period : 0;
            var s = frame.State;
            double range = MeasureRange(env.Ground, s.PointPositionEcef(_position - frame.Cg), s.BodyToEcef);
            _locked = !double.IsNaN(range);
            if (_locked)
                _range = range;
            double ft = (_range - _def.ZeroOffsetM) * Units.MetersToFeet;
            if (!_initialised)
                _output.Reset(ft);
            _initialised = true;
            double reading = _output.Update(ft, _period);
            _bus[_height] = reading;
            var validity = _output.Validity;
            if (validity == SensorValidity.Normal && (!_locked || reading > _def.MaxIndicatedFt))
                validity = SensorValidity.NoComputedData;
            _bus[_valid] = (double)validity;
        }
    }
}
