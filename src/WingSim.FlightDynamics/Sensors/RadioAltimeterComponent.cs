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
                if (down < 0.1)
                    continue;
                // The ray meets the plane of the ground below the antenna; the ground there may be higher or lower.
                var p = antennaEcef + d * (hPlane / down);
                g = ground.Query(p);
                groundPoint = p - up * g.HeightAboveGround;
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
