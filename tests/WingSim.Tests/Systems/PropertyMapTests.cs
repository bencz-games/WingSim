using WingSim.Systems.Naming;

namespace WingSim.Tests.Systems;

/// <summary>FlightGear/JSBSim property paths → bus names (research 14 A2 §3.4, <c>PropertyNamesMapDeterministically</c>).</summary>
public sealed class PropertyMapTests
{
    private static string Name(FgPropertyNamer namer, string path, bool jsbsim = false) => namer.Name(FgPropertyPath.Parse(path, jsbsim));

    [Fact]
    public void MechanicalRuleSlashesDashesCaseAndOneBasedIndices()
    {
        var namer = new FgPropertyNamer();
        string[] paths = ["/engines/engine[0]/n2", "/engines/engine[1]/n2", "/systems/pitot[2]/total-pressure-inhg", "/ECAM/warnings/master-caution-light", "/gear/unit[1]/WOW"];
        foreach (string p in paths)
            namer.Observe(FgPropertyPath.Parse(p, false));
        Assert.Equal("engines.1.n2", Name(namer, "/engines/engine[0]/n2"));
        Assert.Equal("engines.2.n2", Name(namer, "/engines/engine[1]/n2"));
        Assert.Equal("systems.pitot.3.total_pressure_inhg", Name(namer, "/systems/pitot[2]/total-pressure-inhg"));
        Assert.Equal("ecam.warnings.master_caution_light", Name(namer, "/ECAM/warnings/master-caution-light"));
        Assert.Equal("gear.unit.2.wow", Name(namer, "/gear/unit[1]/WOW"));
        // FlightGear's engine and engine[0] are one node: same name once the node is known to be indexed.
        Assert.Equal("engines.1.n2", Name(namer, "/engines/engine/n2"));
        Assert.Equal("gear.unit.1.wow", Name(namer, "gear/unit/WOW"));
    }

    [Fact]
    public void JsbsimRelativePropertiesLiveUnderFdm()
    {
        var namer = new FgPropertyNamer();
        namer.Observe(FgPropertyPath.Parse("propulsion/engine[1]/n2", true));
        Assert.Equal("fdm.propulsion.engine.2.n2", Name(namer, "propulsion/engine[1]/n2", true));
        Assert.Equal("fdm.propulsion.engine.1.n2", Name(namer, "propulsion/engine/n2", true));
        // The same property written absolutely by FlightGear's rules.
        Assert.Equal("fdm.propulsion.engine.2.n2", Name(namer, "/fdm/jsbsim/propulsion/engine[1]/n2"));
        Assert.Equal("fdm.fcs.flap_cmd_norm", Name(namer, "fcs/flap-cmd-norm", true));
        // An absolute path in a JSBSim file is FlightGear's.
        Assert.Equal("systems.hydraulic.green_psi", Name(namer, "/systems/hydraulic/green-psi", true));
    }

    [Fact]
    public void NamingIsDeterministicAndCollisionsAreReported()
    {
        var a = new FgPropertyNamer();
        var b = new FgPropertyNamer();
        string[] paths = ["/a/b-c", "/x/y[3]/z", "/x/y/w", "/A/B_C"];
        foreach (string p in paths)
        {
            a.Observe(FgPropertyPath.Parse(p, false));
            b.Observe(FgPropertyPath.Parse(p, false));
        }
        foreach (string p in paths)
            Assert.Equal(Name(a, p), Name(b, p));
        Assert.Equal("x.y.4.z", Name(a, "/x/y[3]/z"));
        Assert.Equal("x.y.1.w", Name(a, "/x/y/w"));
        // ECAM-style case differences fold together: the namer reports them.
        Assert.Single(a.Collisions);
        Assert.Contains("a.b_c", a.Collisions.Single(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("systems.hydraulic.green_psi", "psi")]
    [InlineData("fdm.velocities.vc_kts", "kt")]
    [InlineData("fdm.velocities.p_rad_sec", "rad/s")]
    [InlineData("fdm.fcs.flap_pos_norm", "norm")]
    [InlineData("fdm.aero.qbar_psf", "psf")]
    [InlineData("fdm.propulsion.tank.1.external_flow_rate_pps", "lb/s")]
    [InlineData("engines.1.n2", "")]
    [InlineData("systems.electrical.bus.ac_1", "")]
    public void UnitsComeFromTheNameSuffix(string name, string unit) => Assert.Equal(unit, FgPropertyPath.UnitOf(name));
}
