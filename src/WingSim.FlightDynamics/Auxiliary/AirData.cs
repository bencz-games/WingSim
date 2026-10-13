using WingSim.Core.Mathematics;
using WingSim.Environment.Atmosphere;
using WingSim.FlightDynamics.Executive;

namespace WingSim.FlightDynamics.Auxiliary;

/// <summary>
/// Flight conditions at the CG derived from the air-relative velocity and the atmosphere: the WingSim counterpart of
/// JSBSim's <c>FGAuxiliary</c>. Computed once at the start of a step (<see cref="StepContext.AirData"/>, what the slow
/// component dynamics such as engines use) and once after it (<see cref="FlightDynamicsModel"/> publishes it as
/// <c>airdata.*</c>). The lifting surfaces still compute their own local flow per strip and per RK stage.
/// </summary>
/// <param name="TrueAirspeed">Speed relative to the air mass, m/s.</param>
/// <param name="Mach">Mach number.</param>
/// <param name="DynamicPressure">q̄ = ½ρV², Pa.</param>
/// <param name="CalibratedAirspeed">CAS (no instrument or position error), m/s.</param>
/// <param name="EquivalentAirspeed">EAS, m/s.</param>
/// <param name="Alpha">Angle of attack, rad (0 below 1 m/s).</param>
/// <param name="Beta">Sideslip angle, rad (0 below 1 m/s).</param>
/// <param name="TotalAirTemperature">TAT (recovery factor 1), K.</param>
public readonly record struct AirData(
    double TrueAirspeed,
    double Mach,
    double DynamicPressure,
    double CalibratedAirspeed,
    double EquivalentAirspeed,
    double Alpha,
    double Beta,
    double TotalAirTemperature)
{
    /// <summary>
    /// Flight conditions for an air-relative velocity in body axes. <paramref name="trueAirspeed"/> is passed in
    /// rather than recomputed so callers keep the exact value they already use (bit-identical results).
    /// </summary>
    /// <param name="air">Atmosphere at the CG.</param>
    /// <param name="airVelocityBody">Velocity of the CG relative to the air, body axes, m/s.</param>
    /// <param name="trueAirspeed">|<paramref name="airVelocityBody"/>| as the caller computed it, m/s.</param>
    /// <returns>The air data.</returns>
    public static AirData Compute(in AtmosphereSample air, Vec3d airVelocityBody, double trueAirspeed)
    {
        double tas = trueAirspeed;
        double mach = tas / air.SpeedOfSound;
        double alpha = tas > 1 ? Math.Atan2(airVelocityBody.Z, airVelocityBody.X) : 0;
        double beta = tas > 1 ? Math.Asin(Math.Clamp(airVelocityBody.Y / tas, -1, 1)) : 0;
        return new AirData(
            tas,
            mach,
            0.5 * air.Density * tas * tas,
            AirDataRelations.CalibratedAirspeed(air.Pressure, mach),
            AirDataRelations.EquivalentAirspeed(tas, air.Density),
            alpha,
            beta,
            AirDataRelations.TotalAirTemperature(air.Temperature, mach));
    }
}
