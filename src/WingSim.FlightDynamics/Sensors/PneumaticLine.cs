namespace WingSim.FlightDynamics.Sensors;

/// <summary>
/// Flow laws of the pitot-static plumbing (research 14 A4 §2.4): a tube as a laminar (Hagen–Poiseuille) resistance
/// feeding the volume of the line and the pressure transducer, and a sharp-edged orifice (probe inlet, drain hole).
/// <para>
/// Poiseuille: Q = π·d⁴·Δp/(128·μ·L). An isothermal volume V at pressure p fed through it relaxes with
/// τ = 128·μ·L·V/(π·d⁴·p): the lag grows with altitude as p falls (L = 5 m, d = 3 mm, V = 50 cm³: 0.02 s at sea level,
/// ≈ 0.1 s at FL390). Gracey, "Measurement of aircraft speed and altitude", NASA RP-1046 (1980), ch. 11, gives the same
/// form for the lag of pressure-measuring systems.
/// </para>
/// </summary>
public static class PneumaticLine
{
    /// <summary>Discharge coefficient of a sharp-edged orifice (≈ 0.61 for a thin plate; [est] for drain holes).</summary>
    public const double OrificeDischargeCoefficient = 0.61;

    /// <summary>Hagen–Poiseuille conductance of a tube, m³/(s·Pa).</summary>
    /// <param name="diameter">Inner diameter, m.</param>
    /// <param name="length">Length, m.</param>
    /// <param name="viscosity">Dynamic viscosity of the air, Pa·s.</param>
    /// <returns>Q/Δp, m³/(s·Pa).</returns>
    public static double Conductance(double diameter, double length, double viscosity)
    {
        double d2 = diameter * diameter;
        return Math.PI * d2 * d2 / (128.0 * viscosity * Math.Max(length, 1e-3));
    }

    /// <summary>Time constant of a volume fed through a tube, s: τ = V/(G·p).</summary>
    /// <param name="volume">Volume downstream of the tube, m³.</param>
    /// <param name="conductance">Tube conductance, m³/(s·Pa).</param>
    /// <param name="pressure">Mean pressure in the volume, Pa.</param>
    /// <returns>τ, s.</returns>
    public static double TimeConstant(double volume, double conductance, double pressure) =>
        volume / (conductance * Math.Max(pressure, 1.0));

    /// <summary>
    /// Volumetric flow through a sharp-edged orifice (incompressible form Q = C_d·A·√(2|Δp|/ρ), signed with Δp),
    /// m³/s. The pressure ratios across a pitot drain stay above the critical 0.528 up to Mach 1, so the flow never
    /// chokes in the subsonic envelope.
    /// </summary>
    /// <param name="area">Orifice area, m².</param>
    /// <param name="deltaP">Upstream minus downstream pressure, Pa.</param>
    /// <param name="density">Air density, kg/m³.</param>
    /// <returns>Flow from upstream to downstream, m³/s.</returns>
    public static double OrificeFlow(double area, double deltaP, double density)
    {
        double q = OrificeDischargeCoefficient * area * Math.Sqrt(2 * Math.Abs(deltaP) / Math.Max(density, 1e-3));
        return deltaP >= 0 ? q : -q;
    }

    /// <summary>
    /// Pressure of a probe head chamber in quasi-static balance (its volume is tiny next to the line's): what flows in
    /// through the inlet and from the line leaves through the drain. Solved by bisection (the balance is monotonic
    /// in the chamber pressure). A blocked inlet or drain has zero area.
    /// </summary>
    /// <param name="tipPressure">Total pressure at the probe tip, Pa.</param>
    /// <param name="inletArea">Inlet area, m² (0 = blocked).</param>
    /// <param name="drainPressure">Pressure outside the drain hole, Pa.</param>
    /// <param name="drainArea">Drain area, m² (0 = blocked).</param>
    /// <param name="linePressure">Pressure at the far end of the line (the transducer volume), Pa.</param>
    /// <param name="lineConductance">Line conductance, m³/(s·Pa).</param>
    /// <param name="density">Air density, kg/m³.</param>
    /// <returns>Chamber pressure, Pa.</returns>
    public static double ChamberPressure(double tipPressure, double inletArea, double drainPressure, double drainArea,
        double linePressure, double lineConductance, double density)
    {
        double lo = Math.Min(Math.Min(tipPressure, drainPressure), linePressure);
        double hi = Math.Max(Math.Max(tipPressure, drainPressure), linePressure);
        if (inletArea <= 0 && drainArea <= 0)
            return linePressure;
        for (int i = 0; i < 48 && hi - lo > 1e-6; i++)
        {
            double p = 0.5 * (lo + hi);
            double net = OrificeFlow(inletArea, tipPressure - p, density)
                         + lineConductance * (linePressure - p)
                         - OrificeFlow(drainArea, p - drainPressure, density);
            if (net > 0)
                lo = p;
            else
                hi = p;
        }
        return 0.5 * (lo + hi);
    }
}
