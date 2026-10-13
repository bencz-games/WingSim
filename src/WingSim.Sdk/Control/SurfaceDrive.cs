using WingSim.Core.Mathematics;
using WingSim.Sdk.Scripting;

namespace WingSim.Sdk.Control;

/// <summary>
/// Stateless rate limiting of a bus variable: the position lives on the bus, so whoever else writes it (the trim
/// solver setting a surface, a reset) is followed without a resynchronisation step. For a stateful servo with lag,
/// hysteresis or failures use <see cref="Actuator"/>.
/// </summary>
public static class SurfaceDrive
{
    /// <summary>
    /// Moves the variable towards <paramref name="target"/> by at most <paramref name="rate"/>·<paramref name="dt"/>
    /// (exactly <see cref="MathUtil.MoveTowards"/> on the bus value) and returns the new value.
    /// </summary>
    /// <param name="variable">The positioned variable (surface angle, lever, sleeve…).</param>
    /// <param name="target">Commanded position.</param>
    /// <param name="rate">Maximum rate, units/s.</param>
    /// <param name="dt">Step, s.</param>
    /// <returns>The new position.</returns>
    public static double DriveTowards(this VarRef variable, double target, double rate, double dt)
    {
        double value = MathUtil.MoveTowards(variable.Value, target, rate * dt);
        variable.Value = value;
        return value;
    }
}
