using WingSim.Core.Geodesy;
using WingSim.Core.Mathematics;
using WingSim.Core.Units;
using WingSim.FlightDynamics.GroundReactions;
using WingSim.Physics.RigidBody;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>Landing gear, tyre, brake and ground-dynamics validation of the 737 MAX 8.</summary>
public sealed class B737GearTests(ITestOutputHelper output) : IDisposable
{
    private const double FtPerS = Units.FeetToMeters;
    private const double MlwPerLeg = 69308 / 2.0;   // 25.723 drop mass: half the design landing mass per main leg
    private readonly SimHarness _sim = new();

    public void Dispose() => _sim.Dispose();

    /// <summary>
    /// <c>gear.&lt;strut&gt;.touchdown_sink_mps</c> is a landing's closing speed, what the sound model plays a touchdown
    /// with (research 14 E2): a placement on the ground settles the wheels onto the runway and records nothing, a contact
    /// after flight records the vertical speed it hit with.
    /// </summary>
    [Fact]
    public void TouchdownSinkIsALandingNotAPlacement()
    {
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim.Run(2);
        foreach (string strut in new[] { "nose", "main.L", "main.R" })
            Assert.Equal(0, _sim[$"gear.{strut}.touchdown_sink_mps"]);
        double groundHeight = Wgs84.EcefToGeodetic(_sim.Aircraft.State.PositionEcef).Height;
        // Landing flaps, gear down, trimmed on a 3° path 15 m above the runway at 145 KCAS, flown into the ground without
        // a flare: the gear meets the runway at the path's sink rate, V·sin 3° ≈ 3.9 m/s at 145 kt.
        _sim["controls.flaps.lever"] = 7;
        var trim = _sim.Aircraft.PlaceInAir(SimHarness.Airport with { Height = groundHeight + 15 }, Math.PI / 2,
            WingSim.FlightDynamics.Initialization.TrimSpeed.Kcas(145), -3 * Math.PI / 180, gearDown: true);
        Assert.True(trim.Converged, trim.ToString());
        double sink = 0;
        for (int i = 0; i < 1000 && sink == 0; i++)
        {
            _sim.HoldWingsLevel();
            _sim.Run(0.01);
            sink = Math.Max(_sim["gear.main.L.touchdown_sink_mps"], _sim["gear.main.R.touchdown_sink_mps"]);
        }
        output.WriteLine($"touchdown from a 3° path without a flare: {sink:0.00} m/s");
        Assert.InRange(sink, 2.5, 4.5);
    }

    // ---------------------------------------------------------------------------------------------
    // Static friction

    [Fact]
    public void ParkedWithBrakesOnOnePercentSlopeDoesNotCreep()
    {
        // 1 % slope rising towards the east; the aircraft faces west (downhill), so idle thrust and the
        // slope both push it forward: the worst case for the parking brake. Engines at idle.
        // Before the tyre-deflection model (tanh friction) this case crept 1.2 m in 120 s at ~10 mm/s.
        _sim.World.SetGradient(Math.PI / 2, 0.01);
        _sim["controls.parking_brake"] = 1;
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, 3 * Math.PI / 2);
        var start = _sim.Aircraft.State.PositionEcef;
        _sim.Run(60);
        var middle = _sim.Aircraft.State.PositionEcef;
        _sim.Run(60);
        double moved = Vec3d.Distance(_sim.Aircraft.State.PositionEcef, start);
        double creep = Vec3d.Distance(_sim.Aircraft.State.PositionEcef, middle);
        double speed = _sim.Aircraft.State.VelocityEcef.Length;
        output.WriteLine($"after 120 s: moved {moved * 1000:0.0} mm (last 60 s: {creep * 1000:0.00} mm), speed {speed * 1000:0.000} mm/s, " +
                         $"loads N/L/R {_sim["gear.nose.load_n"]:0}/{_sim["gear.main.L.load_n"]:0}/{_sim["gear.main.R.load_n"]:0}");
        Assert.InRange(speed, 0, 0.001);
        Assert.InRange(moved, 0, 0.05);
        Assert.InRange(creep, 0, 0.001); // no steady creep once the tyres have wound up
    }

    [Fact]
    public void BellyOnTheSlopeDoesNotCreep()
    {
        // Airframe contact points use the same elastic-stiction idea: an aircraft resting on its belly and
        // nacelles (gear retracted) on the 1 % slope, idle thrust, stays put. (tanh friction: ~8 mm/s.)
        _sim.World.SetGradient(Math.PI / 2, 0.01);
        _sim["controls.parking_brake"] = 1;
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, 3 * Math.PI / 2);
        _sim["controls.gear.lever"] = 0;
        _sim["gear.position"] = 0;
        _sim.Run(15);
        var settled = _sim.Aircraft.State.PositionEcef;
        _sim.Run(60);
        double creep = Vec3d.Distance(_sim.Aircraft.State.PositionEcef, settled);
        string[] points = ["nacelle_L", "nacelle_R", "fairing", "belly_mid", "belly_aft", "tail"];
        string resting = string.Join(", ", points.Where(p => _sim[$"contacts.{p}.touch"] > 0.5));
        output.WriteLine($"gear up, resting on {resting}: moved {creep * 1000:0.00} mm in 60 s");
        Assert.Equal(0.0, _sim["gear.main.L.load_n"] + _sim["gear.nose.load_n"]);
        Assert.True(resting.Length > 0, "should be resting on the airframe contact points");
        Assert.InRange(creep, 0, 0.005);
    }

    [Fact]
    public void UnbrakedOnTheSlopeRollsAway()
    {
        // Counter-check: the stiction is the brakes', not an artefact. Without brakes, slope + idle thrust
        // (0.01·W + 2 × 3.6 kN ≈ 0.021·W) beat the rolling-resistance breakaway (0.015·W) and the aircraft rolls.
        _sim.World.SetGradient(Math.PI / 2, 0.01);
        _sim["controls.parking_brake"] = 1;
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, 3 * Math.PI / 2);
        _sim["controls.parking_brake"] = 0;
        var start = _sim.Aircraft.State.PositionEcef;
        _sim.Run(30);
        double moved = Vec3d.Distance(_sim.Aircraft.State.PositionEcef, start);
        output.WriteLine($"downhill, idle, no brakes: {moved:0.0} m in 30 s, {_sim["motion.groundspeed_kt"]:0.0} kt");
        Assert.True(moved > 2, "an unbraked aircraft facing down a 1 % slope at idle should roll");
    }

    // ---------------------------------------------------------------------------------------------
    // Vertical: drop tests and touchdown

    [Theory]
    [InlineData(10.0)]
    [InlineData(12.0)]
    [InlineData(16.0)]
    public void MainGearDropTest(double sinkFtPerS)
    {
        // 14 CFR 25.473/25.723: half the design landing mass on one main leg, lift = weight.
        var rig = new GearRig("main_L", MlwPerLeg, sinkFtPerS * FtPerS);
        double maxStroke = 0, maxStrutForce = 0, maxLoad = 0, maxNz = 0, work = 0, previousStroke = 0;
        for (int i = 0; i < 240 && !rig.Leg.Collapsed; i++)
        {
            rig.Step();
            double s = rig.Leg.StrutCompression;
            if (s > previousStroke)
                work += rig.Leg.StrutForce * (s - previousStroke);
            previousStroke = s;
            maxStroke = Math.Max(maxStroke, s);
            maxStrutForce = Math.Max(maxStrutForce, rig.Leg.StrutForce);
            maxLoad = Math.Max(maxLoad, rig.Leg.Load);
            maxNz = Math.Max(maxNz, rig.Bus["motion.load_factor"]);
        }
        double efficiency = work / (maxStrutForce * maxStroke);
        output.WriteLine($"{sinkFtPerS} ft/s: stroke {maxStroke:0.000} m, strut {maxStrutForce / 1e3:0} kN, ground load {maxLoad / 1e3:0} kN, " +
                         $"nz {maxNz:0.00} g, efficiency {efficiency:0.00}, collapsed {rig.Leg.Collapsed}");
        if (sinkFtPerS <= 10)
        {
            Assert.False(rig.Leg.Collapsed);
            Assert.True(maxStroke < 0.36, "no bottoming at the limit sink rate");
            Assert.InRange(maxNz, 2.0, 2.6);
            Assert.InRange(efficiency, 0.75, 0.9);
        }
        else if (sinkFtPerS <= 12)
        {
            Assert.False(rig.Leg.Collapsed, "25.723(b): 12 ft/s reserve energy without failure");
        }
        else
        {
            Assert.True(rig.Leg.Collapsed, "well beyond the reserve energy the leg must fail");
        }
    }

    /// <summary>
    /// Nose gear energy absorption, 14 CFR 25.479(c)/25.723: in the level landing with nose and main wheels touching
    /// together at the 10 ft/s limit sink rate, the nose gear takes the nose's share of the design landing mass. That
    /// share is the static nose reaction at the most forward CG: 7 209 kg at 82 871 kg (D6-38A004 Rev K §7.3, 8.7 %),
    /// i.e. ≈ 6.0 t at the 69.3 t MLW, with lift = weight. Limit load: the 25.493(e) sudden-braking nose reaction
    /// (dynamic response factor 2.0), 258 kN.
    /// </summary>
    [Theory]
    [InlineData(10.0)]
    [InlineData(12.0)]
    [InlineData(20.0)]
    public void NoseGearDropTest(double sinkFtPerS)
    {
        var rig = new GearRig("nose", 69308 * 7209 / 82871.0, sinkFtPerS * FtPerS);
        double limit = rig.Leg.Definition.LimitLoad;
        double maxStroke = 0, maxLoad = 0;
        for (int i = 0; i < 240 && !rig.Leg.Collapsed; i++)
        {
            rig.Step();
            maxStroke = Math.Max(maxStroke, rig.Leg.StrutCompression);
            maxLoad = Math.Max(maxLoad, rig.Leg.Load);
        }
        output.WriteLine($"nose {sinkFtPerS} ft/s: stroke {maxStroke:0.000} m, ground load {maxLoad / 1e3:0} kN (limit {limit / 1e3:0} kN), collapsed {rig.Leg.Collapsed}");
        if (sinkFtPerS <= 10)
        {
            Assert.False(rig.Leg.Collapsed);
            Assert.True(maxStroke < rig.Leg.Definition.Stroke, "no bottoming at the limit sink rate");
            Assert.True(maxLoad < limit, "the limit landing stays within the limit load");
        }
        else if (sinkFtPerS <= 12)
        {
            Assert.False(rig.Leg.Collapsed, "25.723(b): 12 ft/s reserve energy without failure");
        }
        else
        {
            Assert.True(rig.Leg.Collapsed, "well beyond the reserve energy the leg must fail");
        }
    }

    /// <summary>
    /// The nose gear limit load is the 14 CFR 25.493(e) nose reaction to sudden maximum braking:
    /// V_N = W_T/(A+B) · [B + f·μ·A·E/(A+B+μE)], μ 0.8, dynamic response factor f 2.0, design take-off weight 82 191 kg.
    /// The geometry ratios come from D6-38A004 Rev K §7.3 (737-8 at 82 871 kg): static nose reaction at the most forward
    /// CG 7 209 kg, so B/(A+B) = 0.0870; 11 921 kg with 10 ft/s² braking, so E/(A+B) = 4 712 / (82 871 × 0.3108) = 0.183.
    /// </summary>
    [Fact]
    public void NoseGearLimitIsTheSuddenBrakingReactionOf25493()
    {
        double b = 7209 / 82871.0, a = 1 - b;
        double e = (11921 - 7209) / (82871 * 10 * Units.FeetToMeters / Units.StandardGravity);
        const double mu = 0.8, f = 2.0;
        double vn = 82191 * Units.StandardGravity * (b + f * mu * a * e / (1 + mu * e));
        double limit = _sim.Aircraft.FlightModel.Component<LandingGearComponent>("nose").Definition.LimitLoad;
        output.WriteLine($"25.493(e): V_N = {vn / 1e3:0.0} kN; package limit {limit / 1e3:0} kN");
        Assert.Equal(vn, limit, vn * 0.02);
    }

    /// <summary>
    /// 25.493(d): sudden maximum braking at the design take-off weight, all wheels on the ground. The pitching it
    /// induces loads the nose gear, but within the limit load (the leg must not even yield, let alone fail).
    /// </summary>
    [Theory]
    [InlineData(82191, 100)]
    [InlineData(82191, 140)]
    [InlineData(59000, 130)]
    public void SuddenMaximumBrakingStaysWithinTheNoseGearLimit(double mass, double kt)
    {
        _sim["payload.cabin.kg"] = Math.Max(0, mass - 52500);
        _sim.Aircraft.FlightModel.Mass.SyncFromBus();
        _sim.Aircraft.FlightModel.Mass.SetGrossMass(mass);
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.parking_brake"] = 0;
        _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = 0;
        var s = _sim.Aircraft.State;
        _sim.Aircraft.SetState(s with { VelocityEcef = s.BodyToEcef.Rotate(new Vec3d(kt * Units.KnotsToMps, 0, 0)) });
        _sim["controls.speedbrake.lever"] = 1.2;
        _sim.Run(1.0);
        var nose = _sim.Aircraft.FlightModel.Component<LandingGearComponent>("nose");
        double peak = 0;
        _sim["controls.brakes.left"] = _sim["controls.brakes.right"] = 1;
        for (int i = 0; i < 300; i++)
        {
            _sim.Run(SimHarness.Dt);
            peak = Math.Max(peak, nose.Load);
        }
        output.WriteLine($"{mass / 1000:0.0} t, {kt} kt: nose gear peak {peak / 1e3:0} kN (limit {nose.Definition.LimitLoad / 1e3:0} kN)");
        Assert.False(nose.Collapsed);
        Assert.True(peak < nose.Definition.LimitLoad);
    }

    [Fact]
    public void TouchdownSpikeIsSmoothedByTheTyre()
    {
        // The tyre in series takes the first contact: the load rises over several steps instead of the strut
        // damper seeing the whole sink rate at once (old model: c·v² ≈ 1 MN in a single step).
        var rig = new GearRig("main_L", MlwPerLeg, 10 * FtPerS);
        double previous = 0, maxJump = 0, peak = 0;
        for (int i = 0; i < 120; i++)
        {
            rig.Step();
            maxJump = Math.Max(maxJump, rig.Leg.Load - previous);
            previous = rig.Leg.Load;
            peak = Math.Max(peak, rig.Leg.Load);
        }
        output.WriteLine($"peak {peak / 1e3:0} kN, largest rise in one step {maxJump / 1e3:0} kN");
        Assert.True(maxJump < 0.25 * peak, "the load must build up over several steps");
    }

    [Fact]
    public void WheelSpinsUpAtTouchdown()
    {
        // Touchdown at 140 kt, 3 ft/s: peak drag/load 0.3–0.8 (docs/research/04 §4.4). The spin-up time is I·ω/(μ·F_z·R):
        // 0.05–0.2 s at the static μ of 0.8, ×1.5 at 140 kt where the dry braking μ has fallen to ≈ 0.52 (SurfaceFriction).
        double speed = 140 * Units.KnotsToMps;
        var rig = new GearRig("main_L", MlwPerLeg, 3 * FtPerS, speed);
        double contactTime = -1, syncTime = -1, peakRatio = 0, t = 0;
        for (int i = 0; i < 240 && syncTime < 0; i++)
        {
            rig.Step();
            t += GearRig.Dt;
            double load = rig.Leg.WheelLoad(0);
            if (load > 1 && contactTime < 0)
                contactTime = t;
            if (load > 0.05 * MlwPerLeg * 9.81 / 2)
                peakRatio = Math.Max(peakRatio, -rig.Leg.WheelLongitudinalForce(0) / load);
            if (contactTime >= 0 && rig.Leg.WheelSpeed(0) >= 0.95 * rig.Leg.WheelGroundSpeed(0))
                syncTime = t - contactTime;
        }
        output.WriteLine($"spin-up in {syncTime:0.000} s, peak drag/load {peakRatio:0.00}, wheel {rig.Leg.WheelSpeed(0):0.0} m/s vs ground {rig.Leg.WheelGroundSpeed(0):0.0} m/s");
        Assert.InRange(syncTime, 0.05, 0.3);
        Assert.InRange(peakRatio, 0.3, 0.8 + 1e-6); // bounded by the dry peak μ (0.8)
    }

    // ---------------------------------------------------------------------------------------------
    // Brakes, anti-skid, autobrake

    [Fact]
    public void RejectedTakeoffWithRtoAutobrakeStops()
    {
        var (accelerate, stop, peakBrakeC, energyShare, maxSlip) = RejectedTakeoff(rwycc: 6);
        // 737-8 balanced field length ≈ 1.6–1.8 km at 67–78 t (APD 3.3); stopping from ~140 kt at
        // 0.4–0.5 g plus the 1–2 s transition gives ≈ 600–800 m.
        Assert.InRange(stop, 450, 1000);
        Assert.InRange(accelerate + stop, 1300, 2200);
        Assert.True(peakBrakeC > 150, "an RTO heats the carbon brakes by hundreds of degrees");
        Assert.InRange(energyShare, 0.5, 0.95);
        Assert.InRange(maxSlip, 0, 0.5); // anti-skid: no wheel locks (transient slip peaks only)
    }

    [Fact]
    public void AntiSkidPreventsLockingOnAWetRunway()
    {
        var (_, stopDry, _, _, _) = RejectedTakeoff(rwycc: 6);
        using var wet = new SimHarness();
        var (_, stopWet, _, _, maxSlip) = RejectedTakeoff(rwycc: 5, wet);
        output.WriteLine($"stop dry {stopDry:0} m, wet {stopWet:0} m");
        Assert.True(stopWet > stopDry * 1.1, "a wet runway lengthens the stop");
        Assert.InRange(maxSlip, 0, 0.5);
    }

    private (double Accelerate, double Stop, double PeakBrakeC, double EnergyShare, double MaxSlip) RejectedTakeoff(int rwycc, SimHarness? harness = null)
    {
        var sim = harness ?? _sim;
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["runway.rwycc"] = rwycc;
        sim["controls.flaps.lever"] = 3;
        sim["surfaces.flap.L.deg"] = sim["surfaces.flap.R.deg"] = 5;
        sim["controls.autobrake"] = -1; // RTO
        sim["controls.parking_brake"] = 1;
        sim.Run(2);
        Assert.Equal(1.0, sim["brakes.autobrake.armed"]);
        sim["controls.parking_brake"] = 0;
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.97;
        var start = sim.Aircraft.State.PositionEcef;
        while (sim["airdata.ias_kt"] < 135)
            sim.Run(0.1);
        double v1 = sim["motion.groundspeed_kt"] * Units.KnotsToMps;
        double kinetic = 0.5 * sim["mass.total_kg"] * v1 * v1;
        var cut = sim.Aircraft.State.PositionEcef;
        double accelerate = Vec3d.Distance(cut, start);

        // Reject: thrust levers to idle, speedbrake lever UP (737 RTO: ground spoilers deploy), no reverse credit.
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
        sim["controls.speedbrake.lever"] = 1.2;
        var legL = sim.Aircraft.FlightModel.Component<LandingGearComponent>("main_L");
        var legR = sim.Aircraft.FlightModel.Component<LandingGearComponent>("main_R");
        double peakBrake = 0, maxSlip = 0, t = 0, thrustWork = 0;
        while (sim["motion.groundspeed_kt"] > 0.5 && t < 90)
        {
            sim.Run(0.05);
            t += 0.05;
            // The engines take seconds to spool down from take-off thrust: their work must be dissipated too.
            thrustWork += (sim["engines.1.thrust_n"] + sim["engines.2.thrust_n"]) * sim["motion.groundspeed_kt"] * Units.KnotsToMps * 0.05;
            peakBrake = Math.Max(peakBrake, Math.Max(sim["gear.main.L.brake_temp_c"], sim["gear.main.R.brake_temp_c"]));
            foreach (var leg in new[] { legL, legR })
            {
                for (int i = 0; i < leg.WheelCount; i++)
                {
                    double v = leg.WheelGroundSpeed(i);
                    if (v > 15) // anti-skid releases below ~10 kt by design
                        maxSlip = Math.Max(maxSlip, 1 - leg.WheelSpeed(i) / v);
                }
            }
        }
        double stop = Vec3d.Distance(sim.Aircraft.State.PositionEcef, cut);
        double energy = 0;
        foreach (var leg in new[] { legL, legR })
            for (int i = 0; i < leg.WheelCount; i++)
                energy += leg.WheelBrake(i).Energy;
        output.WriteLine($"RWYCC {rwycc}: V1 {v1 * Units.MpsToKnots:0} kt after {accelerate:0} m; stopped in {stop:0} m / {t:0.0} s " +
                         $"(accelerate-stop {accelerate + stop:0} m); brakes {energy / 1e6:0.0} MJ = {energy / (kinetic + thrustWork):P0} of KE + spool-down thrust work ({thrustWork / 1e6:0.0} MJ), peak {peakBrake:0} °C; " +
                         $"max slip {maxSlip:0.00}; autobrake active {sim["brakes.autobrake.active"]}; heading {sim["attitude.heading_deg"]:0.0}°");
        // Nobody steers: the heading holds within 2.5°. Both fans turn the same way, so their spool-up and spool-down
        // torque (−dh/dt, doc 10 §2.4, applied since research 14 A1) rolls the airframe on its gear and the braked
        // wheels take a slightly different load: 92.2° at the stop with it, 89.9° without (dry runway).
        Assert.InRange(sim["attitude.heading_deg"], 87.5, 92.5);
        Assert.Equal(0.0, sim["damage.gear.main.L"] + sim["damage.gear.main.R"] + sim["damage.gear.nose"]);
        return (accelerate, stop, peakBrake, energy / (kinetic + thrustWork), maxSlip);
    }

    [Fact]
    public void LandingRollWithAutobrake3()
    {
        var report = Land(sinkFtPerS: 2.0, autobrake: 3);
        // Target 7.2 ft/s² (2.19 m/s²): the deceleration loop holds it once ramped in.
        Assert.InRange(report.MeanDecel / FtPerS, 6.4, 8.0);
        // 737-8 QRH-style landing distance with autobrake 3 at ~67 t, dry: ≈ 1.1–1.4 km of ground roll.
        Assert.InRange(report.Rollout, 900, 1600);
        Assert.InRange(_sim["touchdown.sink_rate_fpm"], 60, 300);   // a normal 1–5 ft/s arrival
        Assert.InRange(_sim["touchdown.nz"], 1.0, 1.8);
        Assert.InRange(_sim["touchdown.distance_m"], 250, 450);
        Assert.Equal(0.0, _sim["damage.hard_landing"]);
        Assert.Equal(0.0, _sim["damage.tail"]);
    }

    [Theory]
    // Initial sink rates are set higher than the arrival: the flare attitude lifts slightly during the fall.
    [InlineData(12.0, 10.1, 11.9, true, false, false)] // above the 10 ft/s limit: hard landing, no failure
    [InlineData(20.0, 13.0, 22.0, true, true, true)]   // beyond the 12 ft/s reserve: severe, gear collapses
    public void HardLandingDamage(double initialSinkFtPerS, double minArrival, double maxArrival, bool hard, bool severe, bool collapse)
    {
        Land(initialSinkFtPerS, autobrake: 0, rollSeconds: 5, gap: 1.2);
        double reported = _sim["touchdown.sink_rate_mps"] / FtPerS;
        Assert.InRange(reported, minArrival, maxArrival);
        double collapsed = _sim["damage.gear.main.L"] + _sim["damage.gear.main.R"];
        output.WriteLine($"damage: hard {_sim["damage.hard_landing"]}, severe {_sim["damage.severe_hard_landing"]}, gear collapsed {collapsed}");
        Assert.Equal(hard ? 1.0 : 0.0, _sim["damage.hard_landing"]);
        Assert.Equal(severe ? 1.0 : 0.0, _sim["damage.severe_hard_landing"]);
        Assert.Equal(collapse, collapsed > 0);
    }

    private (double MeanDecel, double Rollout) Land(double sinkFtPerS, int autobrake, double rollSeconds = 90, double gap = 0.6)
    {
        // Short final over the threshold of runway 09: 140 kt, flaps 30, gear down, idle, 4.5° nose up,
        // main gear "gap" metres above the runway 300 m past the threshold.
        const double pitchDeg = 4.5;
        double speed = 140 * Units.KnotsToMps, sink = sinkFtPerS * FtPerS, pitch = pitchDeg * MathUtil.DegToRad;
        _sim["controls.flaps.lever"] = 7;
        foreach (var side in new[] { "L", "R" })
        {
            _sim[$"surfaces.flap.{side}.deg"] = 30;
            _sim[$"surfaces.slat.{side}.pct"] = 100;
            _sim[$"surfaces.krueger.{side}.pct"] = 100;
        }
        _sim["controls.autobrake"] = autobrake;
        _sim["controls.stab_trim"] = 6;
        _sim["runway.threshold_lat_deg"] = SimHarness.Airport.LatitudeDegrees;
        _sim["runway.threshold_lon_deg"] = SimHarness.Airport.LongitudeDegrees;
        _sim["runway.heading_deg"] = 90;
        _sim["runway.selected"] = 1;

        var cg = _sim.Aircraft.FlightModel.Mass.Cg;
        var main = new Vec3d(-19.745, 0, 3.98) - cg;
        double mainBelowCg = -main.X * Math.Sin(pitch) + main.Z * Math.Cos(pitch);
        var threshold = new LocalTangentFrame(SimHarness.Airport);
        var overRunway = Wgs84.EcefToGeodetic(threshold.LocalToEcef(new Vec3d(300 - main.X * Math.Cos(pitch), 0, 0)));
        var start = overRunway with { Height = mainBelowCg + gap };
        var velocityBody = new Vec3d(speed * Math.Cos(pitch) - sink * Math.Sin(pitch), 0, speed * Math.Sin(pitch) + sink * Math.Cos(pitch));
        _sim.Aircraft.SetState(RigidBodyState.FromGeodetic(start, 0, pitch, Math.PI / 2, velocityBody));

        // Flare-hold until the mains touch, then lower the nose, speedbrake UP, and let the autobrake work.
        bool onGround = false;
        double t = 0, decelSum = 0;
        int decelSamples = 0;
        double previousGs = speed;
        while (t < rollSeconds)
        {
            _sim.Run(0.05, () =>
            {
                if (!onGround)
                    _sim.HoldPitch(pitchDeg);
                else
                    _sim["controls.pitch"] = _sim["gear.nose.wow"] > 0.5 ? 0 : -0.1;
            });
            t += 0.05;
            if (!onGround && _sim["gear.main.L.wow"] + _sim["gear.main.R.wow"] > 0)
            {
                onGround = true;
                _sim["controls.speedbrake.lever"] = 1.2;
                _sim["controls.roll"] = 0;
            }
            double gs = _sim["motion.groundspeed_kt"] * Units.KnotsToMps;
            if (onGround && gs < 100 * Units.KnotsToMps && gs > 40 * Units.KnotsToMps)
            {
                decelSum += (previousGs - gs) / 0.05;
                decelSamples++;
            }
            previousGs = gs;
            if (onGround && gs < 0.3)
                break;
        }
        double meanDecel = decelSamples > 0 ? decelSum / decelSamples : 0;
        output.WriteLine($"touchdown: {_sim["touchdown.sink_rate_fpm"]:0} fpm ({_sim["touchdown.sink_rate_mps"] / FtPerS:0.0} ft/s), " +
                         $"nz {_sim["touchdown.nz"]:0.00} g, {_sim["touchdown.distance_m"]:0} m past the threshold, {_sim["touchdown.groundspeed_kt"]:0} kt; " +
                         $"rollout {_sim["landing.rollout_m"]:0} m; decel 100→40 kt {meanDecel / FtPerS:0.0} ft/s² (autobrake {autobrake}, active {_sim["brakes.autobrake.active"]}); " +
                         $"peak brake {Math.Max(_sim["gear.main.L.brake_temp_c"], _sim["gear.main.R.brake_temp_c"]):0} °C");
        return (meanDecel, _sim["landing.rollout_m"]);
    }

    // ---------------------------------------------------------------------------------------------
    // Numerics

    [Fact]
    public void TaxiIsStableAndWheelsRollWithoutSlip()
    {
        _sim["controls.parking_brake"] = 1;
        _sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        _sim["controls.parking_brake"] = 0;
        var nose = _sim.Aircraft.FlightModel.Component<LandingGearComponent>("nose");
        double slipSq = 0;
        int samples = 0;
        double t = 0;
        while (t < 90)
        {
            // Hold ~8 kt with S-turns on the tiller.
            double gsKt = _sim["motion.groundspeed_kt"];
            _sim["controls.throttle.1"] = _sim["controls.throttle.2"] = Math.Clamp(0.12 + 0.05 * (8 - gsKt), 0, 0.4);
            _sim["controls.brakes.left"] = _sim["controls.brakes.right"] = gsKt > 10 ? 0.2 : 0;
            _sim["controls.tiller"] = 0.15 * Math.Sin(2 * Math.PI * t / 20);
            _sim.Run(0.1);
            t += 0.1;
            if (t > 20)
            {
                double slip = nose.WheelSpeed(0) - nose.WheelGroundSpeed(0);
                slipSq += slip * slip;
                samples++;
            }
            Assert.True(_sim.Aircraft.State.PositionEcef.IsFinite && _sim.Aircraft.State.VelocityEcef.IsFinite);
        }
        double rms = Math.Sqrt(slipSq / samples);
        output.WriteLine($"taxi: {_sim["motion.groundspeed_kt"]:0.0} kt, heading {_sim["attitude.heading_deg"]:0.0}°, nose wheel slip RMS {rms * 1000:0.0} mm/s");
        Assert.InRange(_sim["motion.groundspeed_kt"], 4, 12);
        Assert.InRange(rms, 0, 0.05);
    }

    [Fact]
    public void GroundRunIsDeterministic()
    {
        static Vec3d Run()
        {
            using var sim = new SimHarness();
            sim["controls.parking_brake"] = 1;
            sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
            sim["controls.parking_brake"] = 0;
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.4;
            sim["controls.tiller"] = 0.3;
            sim.Run(8);
            sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0;
            sim["controls.brakes.left"] = 1;
            sim.Run(4);
            return sim.Aircraft.State.PositionEcef;
        }
        var a = Run();
        var b = Run();
        Assert.Equal(a, b);
    }

    [Fact]
    public void GearStepDoesNotAllocate()
    {
        var rig = new GearRig("main_L", MlwPerLeg, 1.0, 70);
        for (int i = 0; i < 100; i++)
            rig.Step(); // warm up (JIT, first contact)
        long allocated = AllocationAssert.SteadyState(() =>
        {
            for (int i = 0; i < 1000; i++)
                rig.Step();
        });
        output.WriteLine($"allocated {allocated} bytes in 1000 steps");
        Assert.Equal(0, allocated);
    }

    // ---------------------------------------------------------------------------------------------
    // Model pieces

    [Fact]
    public void TyreCharacteristicIsLinearThenPeaksThenSlides()
    {
        const double a = 2.4, slide = 0.75, factor = 4;
        double f0 = TyreModel.Characteristic(1e-4, a, slide, factor, out double slope0);
        Assert.Equal(1e-4, f0, 6);
        Assert.Equal(1.0, slope0, 3);
        Assert.Equal(1.0, TyreModel.Characteristic(a, a, slide, factor, out double slopePeak), 9);
        Assert.Equal(0.0, slopePeak, 9);
        Assert.Equal(slide, TyreModel.Characteristic(10 * a, a, slide, factor, out _), 9);
        // Friction circle: the combined force never exceeds μ, and braking slip takes away cornering force.
        TyreModel.CombinedForce(0, 0.5, 2.4, 1.4, slide, factor, out _, out double pureLateral, out _);
        TyreModel.CombinedForce(2.4, 0.5, 2.4, 1.4, slide, factor, out double fx, out double fy, out _);
        Assert.True(fx * fx + fy * fy <= 1 + 1e-12);
        Assert.True(fy < 0.5 * pureLateral);
    }

    [Fact]
    public void HeavyStopHeatsBrakesAndMeltsFusesMinutesLater()
    {
        // MTOW RTO from ~150 kt: ~50 MJ into one carbon brake (docs/research/04 §4.5) → ΔT ≈ 450–550 K, and the
        // wheel fuse plugs melt 10–40 min later while the aircraft sits on the ground.
        var model = new BrakeModel(new BrakeDefinition(), "test");
        var b = new BrakeState();
        BrakeModel.Reset(ref b, 288.15);
        for (int i = 0; i < 30 * 240; i++)
            model.UpdateThermal(ref b, 50e6 / (30 * 240), 288.15, 30, 1.0 / 240);
        double rise = b.HeatSinkTemperature - 288.15;
        double minutes = 0;
        while (!b.FuseMelted && minutes < 120)
        {
            for (int i = 0; i < 60; i++)
                model.UpdateThermal(ref b, 0, 288.15, 0, 1.0);
            minutes++;
        }
        output.WriteLine($"heat sink +{rise:0} K; fuse melted after {minutes} min (sink {b.HeatSinkTemperature - 273.15:0} °C)");
        Assert.InRange(rise, 400, 600);
        Assert.InRange(minutes, 10, 40);
    }

    [Fact]
    public void ContaminatedRunwayReducesGripAndHydroplanes()
    {
        double vp = TyreModel.HydroplaningSpeed(207);
        Assert.InRange(vp * Units.MpsToKnots, 125, 135); // 9·√207 ≈ 129 kt
        var dryStatic = SurfaceFriction.Evaluate(Physics.Contact.SurfaceType.Asphalt, 6, 0, 0, vp);
        var dry = SurfaceFriction.Evaluate(Physics.Contact.SurfaceType.Asphalt, 6, 0, 60, vp);
        var wet = SurfaceFriction.Evaluate(Physics.Contact.SurfaceType.Asphalt, 5, 0, 60, vp);
        var flooded = SurfaceFriction.Evaluate(Physics.Contact.SurfaceType.Asphalt, 2, 10, vp * 1.05, vp);
        var deepWater = SurfaceFriction.Evaluate(Physics.Contact.SurfaceType.Asphalt, 5, 10, vp * 1.05, vp);
        var ice = SurfaceFriction.Evaluate(Physics.Contact.SurfaceType.Asphalt, 1, 0, 30, vp);
        Assert.Equal(1.0, dryStatic.PeakFactor);
        Assert.InRange(dry.PeakFactor, 0.65, 0.75);   // dry braking μ falls with speed (≈ 0.56 at 117 kt)
        // 14 CFR 25.109(c), 200 psi, 100 kt: μ_t/max = −0.0331 + 0.252 − 0.658 + 0.692 = 0.2529, × 0.8 anti-skid.
        Assert.Equal(0.8 * 0.2529, SurfaceFriction.WetBraking(100 * Units.KnotsToMps, TyreModel.HydroplaningSpeed(200)), 4);
        Assert.InRange(wet.PeakFactor * SurfaceFriction.DryTyreFriction, 0.16, 0.18);   // 207 psi, 117 kt
        // FAA AC 25-32 table 2: standing water above 0.85 V_p 0.053 (deeper than 3 mm is code 2 whatever the report), ice 0.083.
        Assert.Equal(0.053, flooded.PeakFactor * SurfaceFriction.DryTyreFriction, 6);
        Assert.Equal(0.053, deepWater.PeakFactor * SurfaceFriction.DryTyreFriction, 6);
        Assert.Equal(0.083, ice.PeakFactor * SurfaceFriction.DryTyreFriction, 6);
    }
}
