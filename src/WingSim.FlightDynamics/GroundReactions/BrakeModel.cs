using WingSim.Core.Mathematics;
using WingSim.Packages;

namespace WingSim.FlightDynamics.GroundReactions;

/// <summary>
/// Multi-disc carbon brake of one wheel: hydraulic pressure → torque through a temperature-dependent
/// friction coefficient, and a lumped heat sink that stores the braking energy and cools by convection
/// and radiation. The wheel rim (with the tyre fuse plugs) follows the heat sink with a long lag.
/// <para>Defaults are 737-class estimates [est] from docs/research/04 §4.5: torque sized so that one brake
/// gives ≈ 55 kN·m at full pressure (≈ 0.5 g with four brakes at 70 t), heat sink 60–90 kg of carbon,
/// c_p rising from ≈ 0.7 to ≈ 1.7 kJ/kg·K, friction low when cold ("morning sickness"), flat between
/// ≈ 250 and 700 °C and fading above ≈ 900 °C; fuse plugs melt at 177–199 °C (350–390 °F) of wheel
/// temperature.</para>
/// </summary>
public sealed class BrakeDefinition
{
    /// <summary>Brake torque at full metered pressure with a friction factor of 1, N·m.</summary>
    public double MaxTorque { get; set; } = 55_000;

    /// <summary>Full metered brake pressure, psi (only for display: commands are fractions of it).</summary>
    public double MaxPressurePsi { get; set; } = 3000;

    /// <summary>Hydraulic time constants when applying and when releasing (anti-skid valves dump faster), s.</summary>
    public double ApplyTime { get; set; } = 0.06;
    public double ReleaseTime { get; set; } = 0.03;

    /// <summary>Heat-sink (stator + rotor stack) mass, kg.</summary>
    public double HeatSinkMass { get; set; } = 75;

    /// <summary>Specific heat of the stack, [°C, J/kg·K] pairs.</summary>
    public double[][] SpecificHeat { get; set; } = [[20, 700], [300, 1200], [600, 1500], [1000, 1750]];

    /// <summary>Friction factor (torque multiplier) against heat-sink temperature, [°C, factor] pairs.</summary>
    public double[][] FrictionVsTemperature { get; set; } =
        [[20, 0.75], [150, 0.95], [250, 1.0], [700, 1.0], [900, 0.9], [1100, 0.65], [1300, 0.45]];

    /// <summary>Convective conductance at rest (W/K) and its increase per m/s of airflow over the wheel.</summary>
    public double ConvectionStill { get; set; } = 17;
    public double ConvectionPerSpeed { get; set; } = 1.0;

    /// <summary>Radiating area (m²) and emissivity of the stack.</summary>
    public double RadiatingArea { get; set; } = 0.4;
    public double Emissivity { get; set; } = 0.8;

    /// <summary>Lag of the wheel rim (fuse plugs) behind the heat sink, s.</summary>
    public double WheelTimeConstant { get; set; } = 1800;

    /// <summary>Fuse plug melting temperature, °C: the tyre deflates (no explosion) above it.</summary>
    public double FuseTemperature { get; set; } = 177;

    /// <summary>Torque applied automatically when the gear retracts (stops the wheels before stowage), N·m.</summary>
    public double RetractionTorque { get; set; } = 2500;

    internal void Validate(string owner)
    {
        if (MaxTorque <= 0 || HeatSinkMass <= 0 || ApplyTime <= 0 || ReleaseTime <= 0 || WheelTimeConstant <= 0)
            throw new PackageException($"gear.strut '{owner}': brake torque, mass and time constants must be positive.");
    }
}

/// <summary>Per-wheel brake state (value type, lives in the leg's wheel array).</summary>
public struct BrakeState
{
    /// <summary>Applied pressure as a fraction of the full metered pressure.</summary>
    public double Pressure { get; set; }

    /// <summary>Heat-sink and wheel-rim temperatures, K.</summary>
    public double HeatSinkTemperature { get; set; }
    public double WheelTemperature { get; set; }

    /// <summary>Total energy absorbed since the start, J.</summary>
    public double Energy { get; set; }

    public bool FuseMelted { get; set; }
}

/// <summary>Runtime helpers of <see cref="BrakeDefinition"/> with pre-built tables (no allocation per step).</summary>
public sealed class BrakeModel
{
    private const double StefanBoltzmann = 5.670374419e-8;
    private readonly BrakeDefinition _def;
    private readonly LookupTable1D _cp, _friction;

    public BrakeModel(BrakeDefinition def, string owner)
    {
        def.Validate(owner);
        _def = def;
        _cp = Table(def.SpecificHeat, owner, "specificHeat");
        _friction = Table(def.FrictionVsTemperature, owner, "frictionVsTemperature");
    }

    public BrakeDefinition Definition => _def;

    public static void Reset(ref BrakeState b, double ambientK)
    {
        b.Pressure = 0;
        b.HeatSinkTemperature = ambientK;
        b.WheelTemperature = ambientK;
        b.Energy = 0;
        b.FuseMelted = false;
    }

    /// <summary>Hydraulic actuator: first-order towards <paramref name="target"/> (faster when releasing).</summary>
    public void UpdatePressure(ref BrakeState b, double target, double dt)
    {
        double tau = target > b.Pressure ? _def.ApplyTime : _def.ReleaseTime;
        b.Pressure += (target - b.Pressure) * (1 - Math.Exp(-dt / tau));
    }

    /// <summary>Friction torque capacity at the current pressure and temperature, N·m.</summary>
    public double TorqueCapacity(in BrakeState b) =>
        _def.MaxTorque * Math.Max(0, b.Pressure) * _friction.Evaluate(b.HeatSinkTemperature - Core.Units.Units.CelsiusToKelvinOffset);

    /// <summary>
    /// Thermal step: absorbs <paramref name="energy"/> (J) dissipated by the stack during the step, then loses
    /// heat by convection (growing with airflow) and radiation. Explicit Euler is exact enough here: the
    /// cooling time constants are minutes against a 4 ms step.
    /// </summary>
    public void UpdateThermal(ref BrakeState b, double energy, double ambientK, double airflowSpeed, double dt)
    {
        double t = b.HeatSinkTemperature;
        double cp = _cp.Evaluate(t - Core.Units.Units.CelsiusToKelvinOffset);
        double conduct = _def.ConvectionStill + _def.ConvectionPerSpeed * Math.Abs(airflowSpeed);
        double radiation = _def.Emissivity * StefanBoltzmann * _def.RadiatingArea * (t * t * t * t - ambientK * ambientK * ambientK * ambientK);
        double loss = (conduct * (t - ambientK) + radiation) * dt;
        b.HeatSinkTemperature = t + (energy - loss) / (_def.HeatSinkMass * cp);
        b.Energy += energy;
        b.WheelTemperature += (b.HeatSinkTemperature - b.WheelTemperature) * (1 - Math.Exp(-dt / _def.WheelTimeConstant));
        if (b.WheelTemperature - Core.Units.Units.CelsiusToKelvinOffset >= _def.FuseTemperature)
            b.FuseMelted = true;
    }

    private static LookupTable1D Table(double[][] pairs, string owner, string name)
    {
        if (pairs.Length < 2)
            throw new PackageException($"gear.strut '{owner}': brake {name} needs at least two [x, y] pairs.");
        var x = new double[pairs.Length];
        var y = new double[pairs.Length];
        for (int i = 0; i < pairs.Length; i++)
        {
            if (pairs[i].Length != 2)
                throw new PackageException($"gear.strut '{owner}': brake {name} entries must be [x, y].");
            x[i] = pairs[i][0];
            y[i] = pairs[i][1];
        }
        try
        {
            return new LookupTable1D(x, y);
        }
        catch (ArgumentException ex)
        {
            throw new PackageException($"gear.strut '{owner}': brake {name}: {ex.Message}", ex);
        }
    }
}

/// <summary>
/// Per-wheel anti-skid (737-style, docs/research/04 §4.6 [verificar details]): slip-ratio modulation
/// against the inertial reference speed, locked-wheel protection, touchdown protection (no pressure until
/// spin-up or a few seconds after touchdown) and implicit hydroplaning protection (the reference is the
/// aircraft's ground speed, not a wheel speed).
/// </summary>
public sealed class AntiSkidDefinition
{
    /// <summary>Slip ratio the modulator aims for (peak of the μ–slip curve on dry pavement ≈ 0.08–0.15).</summary>
    public double TargetSlip { get; set; } = 0.10;

    /// <summary>Below this reference speed anti-skid is inactive and wheels may lock (parking), m/s (10 kt).</summary>
    public double MinimumSpeed { get; set; } = 5.1;

    /// <summary>Locked-wheel protection: above this speed (m/s, 25 kt) a wheel slower than <see cref="LockedWheelRatio"/> of the reference is released.</summary>
    public double LockedWheelSpeed { get; set; } = 12.9;
    public double LockedWheelRatio { get; set; } = 0.3;

    /// <summary>Touchdown protection: brakes inhibited until the wheel spins above this speed (m/s, 60 kt)…</summary>
    public double TouchdownSpinUpSpeed { get; set; } = 30.9;

    /// <summary>…or this long after the leg touches down, s.</summary>
    public double TouchdownInhibitTime { get; set; } = 3.0;

    /// <summary>Pressure-limit integrator gains, (fraction of full pressure)/s per unit slip error, for re-applying and dumping.</summary>
    public double ReapplyGain { get; set; } = 40;
    public double DumpGain { get; set; } = 200;
}

/// <summary>Per-wheel anti-skid controller state.</summary>
public struct AntiSkidState
{
    /// <summary>Maximum pressure the valve lets through (fraction of full pressure).</summary>
    public double PressureLimit { get; set; }

    /// <summary>True while the controller is reducing pressure below the pilot/autobrake command.</summary>
    public bool Active { get; set; }
}

/// <summary>Anti-skid control law (stateless; the state is per wheel).</summary>
public static class AntiSkid
{
    /// <summary>
    /// Updates the pressure limit of one wheel and returns it.
    /// </summary>
    /// <param name="referenceSpeed">Inertial ground speed along the wheel, m/s.</param>
    /// <param name="wheelSpeed">ω·R_e, m/s.</param>
    /// <param name="command">Pilot/autobrake pressure command (fraction).</param>
    /// <param name="touchdownInhibit">True while touchdown protection holds the brakes off.</param>
    /// <param name="dt">Time step, s.</param>
    /// <param name="peakSlipScale">
    /// Where the peak of the μ–slip curve lies relative to dry pavement (the tyre's peak slip scales with the available
    /// μ). A fully modulating anti-skid tracks the peak from the wheel deceleration, whatever the surface; aiming at the
    /// dry-pavement slip on a wet or icy runway would keep the tyre sliding, below the wheel braking coefficients that
    /// 25.109(c) and AC 25-32 assume for such systems.
    /// </param>
    public static double Update(AntiSkidDefinition def, ref AntiSkidState s, double referenceSpeed, double wheelSpeed,
        double command, bool touchdownInhibit, double dt, double peakSlipScale = 1)
    {
        double v = Math.Abs(referenceSpeed);
        if (touchdownInhibit)
        {
            s.PressureLimit = 0;
            s.Active = command > 0.01;
            return 0;
        }
        if (v < def.MinimumSpeed)
        {
            s.PressureLimit = 1;
            s.Active = false;
            return 1;
        }

        double slip = (v - Math.Abs(wheelSpeed)) / v;
        if (v > def.LockedWheelSpeed && Math.Abs(wheelSpeed) < def.LockedWheelRatio * v)
        {
            s.PressureLimit = 0; // locked-wheel protection: full release until the wheel spins back up
        }
        else
        {
            // Error normalised to the scaled target, so the loop gain does not depend on the surface.
            double scale = Math.Clamp(peakSlipScale, 0.02, 1.5);
            double error = (def.TargetSlip * scale - slip) / scale;
            double gain = error >= 0 ? def.ReapplyGain : def.DumpGain;
            s.PressureLimit = Math.Clamp(s.PressureLimit + gain * error * dt, 0, 1);
        }
        // Anti-windup: never let the limit run far above what is being asked for, so a fresh application
        // starts from a sensible pressure instead of from "unlimited".
        s.PressureLimit = Math.Min(s.PressureLimit, command + 0.1);
        s.Active = s.PressureLimit < command - 0.01;
        return s.PressureLimit;
    }
}
