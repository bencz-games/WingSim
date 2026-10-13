using WingSim.Packages;

namespace WingSim.FlightDynamics.GroundReactions;

/// <summary>
/// Aircraft tyre data (one tyre; a leg carries several). Forces are expressed per unit vertical load
/// (F/F_z), so the same tyre works at any weight. Defaults are a 737-size H44.5x16.5-21 main tyre; every
/// value is overridable from <c>flight_model.json</c>.
/// <para>Sources: NASA TP-1863 (Tanner, Stubbs &amp; McCarty: cornering, relaxation lengths of type VII/H
/// tyres), NASA TR R-64 (Smiley &amp; Horne: vertical stiffness, rolling resistance), NASA TN D-2056
/// (Horne &amp; Dreher: hydroplaning 9·√p), Pacejka, <i>Tire and Vehicle Dynamics</i> ch. 7–8 (transient
/// single-contact-point model). Numbers without a primary source are engineering estimates, marked [est]
/// in the package data.</para>
/// </summary>
public sealed class TyreDefinition
{
    /// <summary>Free (unloaded) radius, m. The leg <c>contact</c> datum is the bottom of the unloaded tyre.</summary>
    public double Radius { get; set; } = 0.565;

    /// <summary>Effective rolling radius under load, m (wheel speed ω·R_e equals ground speed when free rolling).</summary>
    public double RollingRadius { get; set; } = 0.54;

    /// <summary>Vertical secant stiffness of one tyre, N/m. Aircraft tyres are close to linear up to rated load.</summary>
    public double VerticalStiffness { get; set; } = 2.2e6;

    /// <summary>Vertical damping as a fraction of critical for the wheel-hop mode (tyres are lightly damped, 3–5 %).</summary>
    public double VerticalDampingRatio { get; set; } = 0.04;

    /// <summary>Deflection at which the rim bottoms on the tyre (≈60 % of section height), m.</summary>
    public double RimDeflection { get; set; } = 0.18;

    /// <summary>Stiffness multiplier once the rim bottoms (the tyre is no longer a pneumatic spring).</summary>
    public double RimStiffnessFactor { get; set; } = 20;

    /// <summary>Cornering stiffness, F_y/F_z per unit tan(slip angle) (0.12/deg ≈ 6.9/rad).</summary>
    public double CorneringStiffness { get; set; } = 6.9;

    /// <summary>Slip angle of peak side force on a dry surface, degrees.</summary>
    public double PeakSlipAngle { get; set; } = 9;

    /// <summary>Longitudinal slip stiffness, F_x/F_z per unit slip ratio.</summary>
    public double SlipStiffness { get; set; } = 15;

    /// <summary>Slip ratio of peak braking force on a dry surface.</summary>
    public double PeakSlipRatio { get; set; } = 0.12;

    /// <summary>Peak tyre–ground friction coefficient on dry pavement.</summary>
    public double PeakFriction { get; set; } = 0.8;

    /// <summary>Fully sliding (locked wheel / skidding) friction coefficient on dry pavement.</summary>
    public double SlidingFriction { get; set; } = 0.6;

    /// <summary>Normalised slip (multiples of the peak slip) at which the tyre is fully sliding.</summary>
    public double SlidingSlipFactor { get; set; } = 4;

    /// <summary>Relaxation lengths, m: the carcass lag σ/V that turns slip into force; a spring at rest.</summary>
    public double RelaxationLongitudinal { get; set; } = 0.4;
    public double RelaxationLateral { get; set; } = 0.7;

    /// <summary>Rolling resistance coefficient on pavement (F/F_z).</summary>
    public double RollingResistance { get; set; } = 0.015;

    /// <summary>Spin inertia of wheel + tyre + brake rotors, kg·m².</summary>
    public double Inertia { get; set; } = 35;

    /// <summary>Inflation pressure, psi (dynamic hydroplaning speed V_p ≈ 9·√p kt).</summary>
    public double PressurePsi { get; set; } = 207;

    /// <summary>
    /// Low-speed contact-patch damping, F/F_z per m/s of slip velocity (Pacejka §8.6). At rest the
    /// deflection model is an undamped spring; this term damps it and fades out by <see cref="LowSpeedLimit"/>.
    /// </summary>
    public double LowSpeedDampingLongitudinal { get; set; } = 2.0;
    public double LowSpeedDampingLateral { get; set; } = 1.0;

    /// <summary>Speed above which the low-speed damping is gone and sliding is allowed beyond the peak, m/s.</summary>
    public double LowSpeedLimit { get; set; } = 2.0;

    /// <summary>Bearing friction torque, N·m (spins a free wheel down in the air).</summary>
    public double BearingTorque { get; set; } = 150;

    internal void Validate(string owner)
    {
        if (Radius <= 0 || RollingRadius <= 0 || RollingRadius > Radius)
            throw new PackageException($"gear.strut '{owner}': tyre radius/rollingRadius invalid.");
        if (VerticalStiffness <= 0 || Inertia <= 0 || RelaxationLateral <= 0 || RelaxationLongitudinal <= 0)
            throw new PackageException($"gear.strut '{owner}': tyre stiffness, inertia and relaxation lengths must be positive.");
        if (PeakFriction <= 0 || SlidingFriction <= 0 || SlidingFriction > PeakFriction || SlidingSlipFactor <= 1)
            throw new PackageException($"gear.strut '{owner}': tyre friction data invalid (0 < sliding ≤ peak, slidingSlipFactor > 1).");
        // The linear (initial-slope) force must reach the peak no later than the peak slip, otherwise no concave
        // force curve can pass through both: C·s_peak ≥ μ_peak in both directions.
        if (SlipStiffness * PeakSlipRatio < PeakFriction || CorneringStiffness * Math.Tan(PeakSlipAngle * Math.PI / 180) < PeakFriction)
            throw new PackageException($"gear.strut '{owner}': tyre stiffness × peak slip must be ≥ peak friction.");
    }
}

/// <summary>
/// Real-time tyre force model: single contact point, transient (relaxation-length) slips and a combined
/// slip characteristic. Pure functions on value types, allocation-free.
/// <para>
/// Slips are carried as contact-patch deflections u (Pacejka ch. 7): u̇ = −v_slip − |V|·u/σ. At speed this
/// is a first-order lag (τ = σ/V) towards the steady slip; at rest it is a spring of stiffness C·F_z/σ.
/// That spring is what makes a braked, parked aircraft hold exactly still under any tangential load below
/// the friction limit (no creep), unlike a regularised Coulomb law μ·N·tanh(v/v₀), which is a viscous
/// damper at low speed and lets the aircraft slide at v ≈ v₀·F/(μN).
/// </para>
/// <para>
/// The force characteristic works in "linear force units" q = (C_κ·κ', C_α·tan α')/μ: |q| is the force
/// (in units of μ·F_z) a linear tyre would give. The real force F(|q|) follows the line for small slip,
/// peaks at μ when |q| reaches a = C·s_peak/μ, then falls to the sliding value; its direction is the slip
/// direction, which reproduces the loss of cornering under braking (friction circle). Lower-μ surfaces
/// scale the peak slip with μ (brush model), so the shape is surface-independent.
/// </para>
/// </summary>
public static class TyreModel
{
    /// <summary>Normalised force magnitude F(Q) (units of μ·F_z) and its slope dF/dQ.</summary>
    /// <param name="q">Linear force magnitude |q|.</param>
    /// <param name="peakQ">a: value of |q| at the peak (≥ 1).</param>
    /// <param name="slideRatio">μ_sliding / μ_peak.</param>
    /// <param name="slideFactor">|q|/a at which the tyre is fully sliding.</param>
    public static double Characteristic(double q, double peakQ, double slideRatio, double slideFactor, out double slope)
    {
        double r = q / peakQ;
        if (r <= 1)
        {
            // 1 − (1 − r)^a: initial slope 1 in q (the linear tyre), zero slope at the peak, concave for a ≥ 1.
            double oneMinus = 1 - r;
            double pow = Math.Pow(oneMinus, peakQ - 1);
            slope = pow;
            return 1 - pow * oneMinus;
        }
        if (r < slideFactor)
        {
            // Smooth (zero-slope at both ends) fall from the peak to the sliding value.
            double t = (r - 1) / (slideFactor - 1);
            double drop = 1 - slideRatio;
            slope = -drop * 6 * t * (1 - t) / ((slideFactor - 1) * peakQ);
            return 1 - drop * t * t * (3 - 2 * t);
        }
        slope = 0;
        return slideRatio;
    }

    /// <summary>
    /// Combined-slip force for linear-force components (qx, qy): returns (fx, fy) in units of μ·F_z and the
    /// partial derivative ∂fx/∂qx (≥ 0, used by the implicit wheel solver).
    /// </summary>
    public static void CombinedForce(double qx, double qy, double peakQx, double peakQy, double slideRatio, double slideFactor,
        out double fx, out double fy, out double dfxDqx)
    {
        double q = Math.Sqrt(qx * qx + qy * qy);
        if (q < 1e-9)
        {
            fx = qx;
            fy = qy;
            dfxDqx = 1;
            return;
        }
        double c = qx / q, s = qy / q;
        double a = PeakQ(c, s, peakQx, peakQy);
        double f = Characteristic(q, a, slideRatio, slideFactor, out double slope);
        fx = f * c;
        fy = f * s;
        dfxDqx = Math.Max(0, slope * c * c + f / q * (1 - c * c));
    }

    /// <summary>Peak position a(φ) for slip direction (c, s) = (cos φ, sin φ): elliptical blend of the two axes.</summary>
    public static double PeakQ(double c, double s, double peakQx, double peakQy) =>
        Math.Max(1.0, Math.Sqrt(peakQx * c * peakQx * c + peakQy * s * peakQy * s));

    /// <summary>Dynamic hydroplaning speed of a rolling tyre, m/s (Horne: V_p ≈ 9·√p[psi] kt).</summary>
    public static double HydroplaningSpeed(double pressurePsi) => 9.0 * Math.Sqrt(Math.Max(pressurePsi, 1)) * Core.Units.Units.KnotsToMps;
}
