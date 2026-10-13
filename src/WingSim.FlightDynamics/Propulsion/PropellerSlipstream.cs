using WingSim.Core.Mathematics;

namespace WingSim.FlightDynamics.Propulsion;

/// <summary>
/// A wake that changes the airflow over lifting surfaces behind it (propeller slipstream). This is the only
/// hook between propulsion and the strip aerodynamics: <see cref="Aerodynamics.AeroSurfaceComponent"/> asks
/// every source for the extra velocity at each strip, so the wing and tail behind a disc see the higher
/// dynamic pressure (and lower local angle of attack) of the slipstream, the swirl and its asymmetry,
/// without either side knowing the other's internals.
/// </summary>
/// <remarks>
/// Implementations evaluate the wake they prepared in <see cref="Executive.FlightComponent.PreStep"/>
/// (constant over the four integrator stages), must be allocation-free and must return
/// <see cref="Vec3d.Zero"/> for points outside the wake.
/// </remarks>
public interface ISlipstreamSource
{
    /// <summary>
    /// Change of the velocity of a point fixed to the airframe relative to the local air (body axes, m/s)
    /// caused by the wake: the air in a tractor slipstream moves aft faster than the free stream, so the
    /// point's relative velocity grows along the thrust axis.
    /// </summary>
    /// <param name="datumPoint">Point in datum coordinates (strip quarter-chord point).</param>
    /// <param name="halfWidth">Half the spanwise width of the strip, m: strips straddling the wake edge are
    /// immersed in proportion to their overlap.</param>
    Vec3d SlipstreamVelocity(Vec3d datumPoint, double halfWidth);
}

/// <summary>
/// Actuator-disc slipstream of one propeller (momentum theory, McCormick, <i>Aerodynamics, Aeronautics and
/// Flight Mechanics</i> §6.2; the axial distribution v(x) = vᵢ(1 + x/√(x² + R²)) of the classical actuator disc,
/// Glauert). The wake leaves the disc along the local flow, contracts by continuity, carries the swirl that
/// balances the shaft torque (solid-body rotation with the angular momentum flux of the torque) and mixes
/// out after a potential-core length, beyond which the velocity excess falls as core/distance (round turbulent
/// jet, Rajaratnam, <i>Turbulent Jets</i>, 1976) while the jet spreads so its momentum excess is kept.
/// </summary>
public struct ActuatorDiscWake
{
    private Vec3d _centre, _axisDirection, _wakeDirection, _spin;
    private double _radius, _vi, _axialSpeed, _swirlRate, _coreLength;
    private bool _active;

    /// <summary>Induced axial velocity at the disc, m/s (negative when the disc extracts energy).</summary>
    public readonly double InducedVelocity => _vi;

    /// <summary>Far-wake axial velocity increment (2·vᵢ), m/s.</summary>
    public readonly double FarWakeIncrement => 2 * _vi;

    /// <summary>
    /// Prepares the wake for the step.
    /// </summary>
    /// <param name="centre">Disc centre (datum).</param>
    /// <param name="thrustDirection">Unit thrust axis (forward for a tractor).</param>
    /// <param name="spinDirection">Unit rotation vector of the propeller (right-hand rule).</param>
    /// <param name="radius">Disc radius, m.</param>
    /// <param name="hubAirVelocity">Velocity of the hub relative to the air (body axes).</param>
    /// <param name="thrust">Propeller thrust, N.</param>
    /// <param name="torque">Aerodynamic shaft torque absorbed by the propeller, N·m.</param>
    /// <param name="density">Air density.</param>
    /// <param name="coreLength">Potential-core length, m.</param>
    public void Update(Vec3d centre, Vec3d thrustDirection, Vec3d spinDirection, double radius, Vec3d hubAirVelocity,
        double thrust, double torque, double density, double coreLength)
    {
        _centre = centre;
        _axisDirection = thrustDirection;
        _spin = spinDirection;
        _radius = radius;
        _coreLength = Math.Max(coreLength, radius);
        double area = Math.PI * radius * radius;
        double v = Vec3d.Dot(hubAirVelocity, thrustDirection);
        _axialSpeed = v;

        // Momentum theory with sign: T = 2ρA(V + vᵢ)|V + vᵢ|-style relation as written by JSBSim's FGPropeller
        // (V·|V| + 2T/ρA), valid for thrust, windmilling and reverse; vᵢ is limited to the turbulent-wake
        // boundary (vᵢ ≥ −V/2) where momentum theory stops describing a real wake.
        double sum = v * Math.Abs(v) + 2 * thrust / (density * area);
        double vi = sum >= 0 ? 0.5 * (-v + Math.Sqrt(sum)) : 0.5 * (-v - Math.Sqrt(-sum));
        if (v > 0)
            vi = Math.Max(vi, -0.5 * v);
        _vi = double.IsFinite(vi) ? vi : 0;

        // The wake is convected by the air relative to the airframe (free stream plus the far-wake jet).
        var airFlow = -hubAirVelocity - thrustDirection * (2 * _vi);
        double len = airFlow.Length;
        _wakeDirection = len > 0.5 ? airFlow / len : -thrustDirection;

        // Swirl: angular momentum flux ρ(V+vᵢ)·2π∫Ωₛr³dr = Q → far-wake rotation rate Ωₛ = 2Q / (πρ(V+vᵢ)R⁴).
        double through = Math.Max(Math.Abs(v + _vi), 1.0);
        _swirlRate = 2 * torque / (Math.PI * density * through * radius * radius * radius * radius);
        if (!double.IsFinite(_swirlRate))
            _swirlRate = 0;
        _active = Math.Abs(_vi) > 1e-3 || Math.Abs(_swirlRate) > 1e-4;
    }

    /// <summary>Clears the wake (stopped, feathered propeller in still air).</summary>
    public void Clear() => _active = false;

    /// <inheritdoc cref="ISlipstreamSource.SlipstreamVelocity"/>
    public readonly Vec3d VelocityAt(Vec3d datumPoint, double halfWidth)
    {
        if (!_active)
            return Vec3d.Zero;
        var d = datumPoint - _centre;
        double s = Vec3d.Dot(d, _wakeDirection);          // distance downstream of the disc
        if (s < -2 * _radius)
            return Vec3d.Zero;
        var radial = d - _wakeDirection * s;
        double rho = radial.Length;

        // Developing axial increment (actuator disc) and the contraction that keeps the mass flow.
        double develop = 1 + s / Math.Sqrt(s * s + _radius * _radius); // 0 far ahead, 1 at the disc, 2 far behind
        double increment = _vi * develop;
        double v = Math.Max(Math.Abs(_axialSpeed), 1.0);
        double contraction = Math.Sqrt(Math.Clamp((v + _vi) / Math.Max(v + increment, 0.25 * v), 0.5, 2.0));
        double radius = _radius * contraction;

        // Mixing beyond the potential core: excess ∝ core/s, radius grows so excess·area stays constant.
        if (s > _coreLength)
        {
            double decay = _coreLength / s;
            increment *= decay;
            radius /= Math.Sqrt(decay);
        }

        // Partial immersion of a strip straddling the wake edge.
        double h = Math.Max(halfWidth, 0.05);
        double immersed = Math.Clamp((radius - rho + h) / (2 * h), 0, 1);
        if (immersed <= 0)
            return Vec3d.Zero;

        var result = _axisDirection * (increment * immersed);
        if (_swirlRate != 0 && rho > 1e-6 && s > 0)
        {
            // Swirl develops behind the disc like the axial increment (half at the disc, full far behind) and
            // mixes out with it. The air turns with the propeller, so a point fixed to the airframe moves
            // against the swirl relative to the local air.
            double swirl = 0.5 * _swirlRate * (develop) * (s > _coreLength ? _coreLength / s : 1);
            var tangential = Vec3d.Cross(_spin, radial);  // |tangential| = rho
            result -= tangential * (swirl * immersed);
        }
        return result;
    }
}
