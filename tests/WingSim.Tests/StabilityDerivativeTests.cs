using WingSim.Core.Mathematics;
using WingSim.FlightDynamics.Aerodynamics;
using WingSim.FlightDynamics.Analysis;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// Static and dynamic stability derivatives of the 737 MAX 8 extracted with <see cref="AeroProbe"/> at
/// trimmed flight conditions (doc 01 §2.2 conditions A/B/C, targets §3.13/§4).
/// </summary>
public sealed class StabilityDerivativeTests(ITestOutputHelper output)
{
    /// <summary>Flies the harness autopilot to a steady condition; returns the harness frozen there.</summary>
    internal static SimHarness Trim(double altM, double iasKt, double tasMps, int flapLever, bool gearDown, double seconds = 120)
    {
        var sim = new SimHarness();
        sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = altM }, Math.PI / 2, tasMps, 3 * Math.PI / 180, 70);
        sim["controls.stab_trim"] = 5;
        sim["controls.flaps.lever"] = flapLever;
        sim["controls.gear.lever"] = gearDown ? 1 : 0;
        sim.Run(seconds, () => sim.HoldAltitudeAndSpeed(altM, iasKt));
        return sim;
    }

    private string Report(string name, AeroProbe probe)
    {
        var c = probe.Evaluate();
        string s = $"{name}: α {probe.Alpha * MathUtil.RadToDeg:0.00}° CL {c.Lift:0.000} CD {c.Drag:0.0000} | " +
                   $"CLα {probe.CLalpha():0.00} Cmα {probe.CmAlpha():0.00} Cmq {probe.CmQ():0.0} | " +
                   $"CYβ {probe.CYbeta():0.00} Clβ {probe.ClBeta():0.000} Cnβ {probe.CnBeta():0.000} | " +
                   $"Clp {probe.ClP():0.00} Cnp {probe.CnP():0.000} Clr {probe.ClR():0.00} Cnr {probe.CnR():0.00}";
        output.WriteLine(s);
        foreach (var part in new[] { "wing", "stabilizer", "fin", "fuselage", "nacelles" })
        {
            probe.Include = comp => comp.Name == part;
            output.WriteLine($"   {part,-10} CL {probe.Evaluate().Lift:0.000} CLα {probe.CLalpha():0.00} Cmα {probe.CmAlpha():0.00} Clβ {probe.ClBeta():0.000} Cnβ {probe.CnBeta():0.000} Clp {probe.ClP():0.00}");
        }
        probe.Include = null;
        return s;
    }

    [Fact]
    public void LowSpeedClean()
    {
        using var sim = Trim(1500, 210, 113, 0, false);
        var probe = sim.Probe();
        Report("210 KIAS 1500 m clean", probe);
    }

    [Fact]
    public void ConditionA250Kias10000Ft()
    {
        using var sim = Trim(3048, 250, 148, 0, false);
        var probe = sim.Probe();
        Report("A 250 KIAS 10000 ft", probe);
    }

    internal static (string, double)[] SpeedbrakeFlightDetent()
    {
        var list = new List<(string, double)>();
        double[] detent = [0, 24.5, 24.5, 19.5, 19.5, 0]; // FCOM flight detent per panel (doc 02 §3.2)
        for (int i = 0; i < 6; i++)
        {
            list.Add(($"surfaces.spoiler.L{i + 1}.deg", detent[i]));
            list.Add(($"surfaces.spoiler.R{i + 1}.deg", detent[i]));
        }
        return [.. list];
    }

    private void ControlPower(string name, AeroProbe probe)
    {
        var c0 = probe.Evaluate();
        var ail = probe.WithSurfaces(("surfaces.aileron.L.deg", 15), ("surfaces.aileron.R.deg", -20));
        var spl = probe.WithSurfaces(("surfaces.spoiler.R2.deg", 38), ("surfaces.spoiler.R3.deg", 38), ("surfaces.spoiler.R4.deg", 33), ("surfaces.spoiler.R5.deg", 33));
        var sb = probe.WithSurfaces(SpeedbrakeFlightDetent());
        var rud = probe.WithSurfaces(("surfaces.rudder.deg", 26));
        var rud15 = probe.WithSurfaces(("surfaces.rudder.deg", 15));
        // Speedbrake at constant lift: re-solve α so CL matches the clean value.
        double dAlpha = -(sb.Lift - c0.Lift) / probe.CLalpha();
        var sbTrim = probe.WithSurfacesAt(dAlpha, SpeedbrakeFlightDetent());
        var elev = probe.WithSurfaces(("surfaces.elevator.L.deg", -5), ("surfaces.elevator.R.deg", -5));
        output.WriteLine($"{name}: α {probe.Alpha * MathUtil.RadToDeg:0.0} CL {c0.Lift:0.00} V {probe.Speed:0}; full-wheel Cl aileron {ail.Roll - c0.Roll:0.0000} spoilers {spl.Roll - c0.Roll:0.0000} (Cn ail {ail.Yaw - c0.Yaw:0.0000} spl {spl.Yaw - c0.Yaw:0.0000}) | " +
                         $"speedbrake ΔCL {sb.Lift - c0.Lift:0.000} ΔCD {sb.Drag - c0.Drag:0.0000} (const CL {sbTrim.Drag - c0.Drag:0.0000}) ΔCm {sb.Pitch - c0.Pitch:0.000} | rudder 15° Cn {rud15.Yaw - c0.Yaw:0.0000} 26° Cn {rud.Yaw - c0.Yaw:0.0000} | " +
                         $"Cmδe {(elev.Pitch - c0.Pitch) / (-5 * MathUtil.DegToRad):0.00}");
    }

    [Fact]
    public void ControlPowerCondA()
    {
        using var sim = Trim(3048, 250, 148, 0, false);
        ControlPower("A 250 KIAS", sim.Probe());
    }

    [Fact]
    public void ControlPowerFlaps30()
    {
        using var sim = Trim(600, 150, 79, 7, true);
        ControlPower("C 150 KIAS F30", sim.Probe());
    }

    [Fact]
    public void ControlPowerFlaps5Low()
    {
        using var sim = Trim(600, 160, 84, 3, true);
        ControlPower("160 KIAS F5", sim.Probe());
    }
}
