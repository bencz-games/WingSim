using Microsoft.Xna.Framework;
using SharpGLTF.Schema2;
using WingSim.Engine.Animation;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Models;
using WingSim.Packages;
using Xunit.Abstractions;

namespace WingSim.Tests;

/// <summary>
/// The animated pilot controls of the flight deck move the way the pilot moves them (research 14 P1 §5.2; owner's report:
/// rolling right moved the sidestick left). For each control the package's model part is posed by the runtime's own
/// <see cref="PackageAnimator"/> from the aircraft's bus after the input (the player's variable, through the package's
/// scripts and systems graph) has settled at its "−" and then its "+" value, and a reference point of the control (the
/// top of a stick or lever, the front of a wheel) is followed in body axes (X forward, Y right, Z down): its displacement
/// from "−" to "+" must point along the expected direction (at least 60 % of it) and be at least 3 mm long.
/// </summary>
public sealed class CockpitControlDirectionTests(ITestOutputHelper output)
{
    private const double MinimumTravel = 0.003;   // m
    private const double SettleSeconds = 3;

    /// <summary>
    /// Where a control is measured: its highest point (a stick, a lever's knob), its most forward point (a wheel, a
    /// pedal) or the point farthest from its pivot (a toggle switch's tip).
    /// </summary>
    private enum Reference { Top, Front, Tip }

    /// <param name="Name">What the pilot does, e.g. "roll right".</param>
    /// <param name="Node">The animated node whose subtree is the control.</param>
    /// <param name="Inputs">The input variables and their (−, +) values.</param>
    /// <param name="Expected">Expected direction of the reference point from − to +, body axes.</param>
    /// <param name="Taxiing">Measured while taxiing at about 8 kt (FlightGear's tiller handle follows the steering only above 1 kt).</param>
    private sealed record Control(string Name, string Node, (string Var, double Minus, double Plus)[] Inputs, Vector3 Expected, Reference Point,
        bool Taxiing = false);

    private static readonly Vector3 Forward = Vector3.UnitX, Aft = -Vector3.UnitX, Right = Vector3.UnitY, Left = -Vector3.UnitY;
    private static readonly Vector3 Down = Vector3.UnitZ;

    /// <summary>
    /// The A320's animated pilot controls (FCOM DSC-27, DSC-70, DSC-32): sidesticks, rudder pedals and toe brakes, thrust
    /// levers, speed brake and flaps levers, pitch trim wheel, tiller, landing gear lever. The first officer's sidestick is
    /// driven by its own FlightGear input (WingSim has one player's stick): FlightGear's aileron +1 is right, elevator +1
    /// is forward (push).
    /// </summary>
    private static readonly Control[] A320Controls =
    [
        new("roll right, captain's sidestick", "sidestick_1", [("controls.roll", -1, 1)], Right, Reference.Top),
        new("pitch up (stick back), captain's sidestick", "sidestick_1", [("controls.pitch", -1, 1)], Aft, Reference.Top),
        new("roll right, first officer's sidestick", "sidestick_2", [("controls.flight.aileron.2", -1, 1)], Right, Reference.Top),
        new("pitch up (stick back), first officer's sidestick", "sidestick_2", [("controls.flight.elevator.2", 1, -1)], Aft, Reference.Top),
        new("right rudder: captain's right pedal forward", "rrudder_pedal_l_translate", [("controls.yaw", -1, 1)], Forward, Reference.Front),
        new("right rudder: captain's left pedal aft", "lrudder_pedal_l_translate", [("controls.yaw", -1, 1)], Aft, Reference.Front),
        new("left toe brake: pedal top forward", "lrudder_pedal_l", [("controls.brakes.left", 0, 1)], Forward, Reference.Top),
        new("right toe brake: pedal top forward", "rrudder_pedal_l", [("controls.brakes.right", 0, 1)], Forward, Reference.Top),
        new("thrust up: thrust lever 1 forward", "thr_l_body_knob", [("controls.throttle.1", 0, 1)], Forward, Reference.Top),
        new("thrust up: thrust lever 2 forward", "thr_r_body_knob", [("controls.throttle.2", 0, 1)], Forward, Reference.Top),
        new("speed brake out: lever aft", "spd_brk", [("controls.speedbrake.lever", 0, 1)], Aft, Reference.Top),
        new("flaps out: FLAPS lever aft", "flaps_lever", [("controls.flaps.lever", 0, 4)], Aft, Reference.Top),
        // The wheel turns 74° per degree of THS: a small step, or the wheel's several turns hide the sense.
        new("nose-up pitch trim: wheel top aft", "trim_1_knob", [("controls.stab_trim", -0.05, 0.05)], Aft, Reference.Top),
        new("gear down: lever down", "gear_lever", [("controls.gear.lever", 0, 1)], Down, Reference.Top),
        // A sample of the switches the converter's axis rule turns (research 14 P1 §5.2): an overhead toggle is ON
        // towards the top of the panel as the pilot reads it, looking up, which is aft; the ENG MASTER levers ON forward.
        new("ENG MASTER 1 ON: lever forward", "lcutoff", [("controls.engine.1.master", 0, 1)], Forward, Reference.Tip),
        new("BEACON ON: toggle to the top of the overhead panel (aft)", "beacon_lt_swtch", [("controls.switches.beacon", 0, 1)], Aft, Reference.Tip),
        new("steer right: tiller front to the right", "tiller", [("controls.tiller", -1, 1)], Right, Reference.Front, Taxiing: true),
    ];

    [Fact]
    public void CockpitControlsMoveWithTheInput()
    {
        var failures = new List<string>();
        Check("a320-214", "flightdeck", A320Controls, failures);
        // The 737 MAX 8's model is exterior only (no flight deck): none of its animations may read a pilot control
        // until it has one, and then its controls belong in a table here.
        using (var b737 = new PackageHarness("b737-max8"))
        {
            var pilotBindings = b737.Package.Animations.Bindings
                .Select(b => b.Rotate?.Var ?? b.Translate?.Var ?? b.Keyframes?.Var ?? b.Spin?.Var ?? "")
                .Where(v => v.StartsWith("controls.", StringComparison.Ordinal)).ToList();
            Assert.True(pilotBindings.Count == 0, "the 737 animates pilot controls now: add them to this test: " + string.Join(", ", pilotBindings));
        }
        Assert.True(failures.Count == 0, "Controls moving the wrong way or not at all:\n" + string.Join("\n", failures));
    }

    /// <summary>
    /// Where a lamp riding an animated node must point when it is on (and extended), body axes: a description and a
    /// test of the unit optical axis.
    /// </summary>
    private sealed record LightAim(string Light, string Description, Func<Vector3, bool> Ok, (string Var, double Value)[] State);

    /// <summary>
    /// The A320's lamps, aimed as FlightGear's light models place them (Models/A320-common.xml, Models/Lights/*.xml) and as
    /// the FCOM describes them (DSC-33-20, exterior lighting): the landing lights swing 90° out of the wing-root fairing
    /// (FlightGear's "Landing Light" rotation) and shine forward, level in its model; the nose-gear turnoff lights forward
    /// and toed out, the taxi light forward and slightly down (with the gear down); the wing scan lights from the fuselage
    /// out and aft onto the wing leading edge and the nacelle; the logo lights from the horizontal stabiliser up and in
    /// onto the fin.
    /// </summary>
    private static readonly LightAim[] A320Lights =
    [
        new("landing.L", "forward, level to 20° down", d => d.X > 0.94f && d.Z is > -0.05f and < 0.35f, [("lights.landing.L", 1)]),
        new("landing.R", "forward, level to 20° down", d => d.X > 0.94f && d.Z is > -0.05f and < 0.35f, [("lights.landing.R", 1)]),
        new("turnoff.L", "forward, toed out to the left", d => d.X > 0.7f && d.Y < -0.2f, [("lights.turnoff.L", 1)]),
        new("turnoff.R", "forward, toed out to the right", d => d.X > 0.7f && d.Y > 0.2f, [("lights.turnoff.R", 1)]),
        new("taxi", "forward, slightly down", d => d.X > 0.95f && d.Z is >= 0 and < 0.3f, [("lights.taxi", 1)]),
        new("wing.L", "out to the left wing, aft", d => d.Y < -0.5f && d.X < 0, [("lights.wing", 1)]),
        new("wing.R", "out to the right wing, aft", d => d.Y > 0.5f && d.X < 0, [("lights.wing", 1)]),
        new("logo.L", "up and in onto the fin (from the left stabiliser)", d => d.Y > 0.5f && d.Z < 0, [("lights.logo", 1)]),
        new("logo.R", "up and in onto the fin (from the right stabiliser)", d => d.Y < -0.5f && d.Z < 0, [("lights.logo", 1)]),
    ];

    /// <summary>
    /// Exterior lamps that ride animated nodes point where they should once on (research 14 P1 §5.2, the owner's night
    /// captures: the landing lights lit the fuselage and the wing root). Each lamp's optical axis is turned by its node,
    /// posed by the runtime's animator from the bus, exactly as the renderer turns it.
    /// </summary>
    [Fact]
    public void ExteriorLightsAimWhereTheyShould()
    {
        using var sim = SimHarness.ForPackage("a320-214");
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        var posed = PosedPart.Create(sim, "airframe");
        var lights = sim.Aircraft.Package.Lights.Lights;
        var failures = new List<string>();
        foreach (var aim in A320Lights)
        {
            var light = lights.Single(l => l.Name == aim.Light);
            foreach (var (name, value) in aim.State)
                sim[name] = value;
            sim.Run(SettleSeconds);
            var d = posed.BodyDirection(light.Node, new Vector3((float)light.Axis.X, (float)light.Axis.Y, (float)light.Axis.Z));
            output.WriteLine($"{aim.Light} on {light.Node ?? "the airframe"}: axis ({d.X:0.00}, {d.Y:0.00}, {d.Z:0.00}), expected {aim.Description}");
            if (!aim.Ok(d))
                failures.Add($"{aim.Light}: axis ({d.X:0.00}, {d.Y:0.00}, {d.Z:0.00}) body (X fwd, Y right, Z down), expected {aim.Description}");
            foreach (var (name, _) in aim.State)
                sim[name] = 0;
        }
        Assert.True(failures.Count == 0, "Lamps aimed wrong:\n" + string.Join("\n", failures));
    }

    private void Check(string packageId, string partId, Control[] controls, List<string> failures)
    {
        using var sim = SimHarness.ForPackage(packageId);
        sim.Aircraft.PlaceOnGround(SimHarness.Airport, Math.PI / 2);
        sim["controls.parking_brake"] = 1;
        var posed = PosedPart.Create(sim, partId);
        foreach (var control in controls)
        {
            int node = posed.Find(control.Node);
            Assert.True(node >= 0, $"{packageId}: no node {control.Node} in part {partId}");
            var (refNode, local) = posed.ReferencePoint(node, control.Point);
            if (control.Taxiing)
                Taxi(sim);
            var minus = Settle(sim, control, posed, minusSide: true, refNode, local);
            var plus = Settle(sim, control, posed, minusSide: false, refNode, local);
            foreach (var (name, _, _) in control.Inputs)
                sim[name] = Neutral(name);
            var d = plus - minus;
            float along = Vector3.Dot(d, control.Expected);
            output.WriteLine($"{packageId} {control.Name}: {control.Node} moves ({d.X * 1000:0.0}, {d.Y * 1000:0.0}, {d.Z * 1000:0.0}) mm, {along * 1000:0.0} mm along the expected direction");
            if (d.Length() < MinimumTravel)
                failures.Add($"{packageId} {control.Name}: {control.Node} moves {d.Length() * 1000:0.0} mm (< {MinimumTravel * 1000} mm): not animated by its input");
            else if (along < 0.6f * d.Length())
                failures.Add($"{packageId} {control.Name}: {control.Node} moves ({d.X * 1000:0.0}, {d.Y * 1000:0.0}, {d.Z * 1000:0.0}) mm (body X fwd, Y right, Z down), " +
                             $"expected along ({control.Expected.X}, {control.Expected.Y}, {control.Expected.Z})");
        }
    }

    private static Vector3 Settle(SimHarness sim, Control control, PosedPart posed, bool minusSide, int refNode, Vector3 local)
    {
        foreach (var (name, minus, plus) in control.Inputs)
            sim[name] = minusSide ? minus : plus;
        // Hold the inputs every step: the input layer would, and some scripts write their own lever back.
        sim.Run(SettleSeconds, () =>
        {
            foreach (var (name, minus, plus) in control.Inputs)
                sim[name] = minusSide ? minus : plus;
            if (control.Taxiing)
                HoldTaxiSpeed(sim);
        });
        return posed.BodyPoint(refNode, local);
    }

    /// <summary>Parking brake off, thrust until the aircraft rolls at taxi speed.</summary>
    private static void Taxi(SimHarness sim)
    {
        sim["controls.parking_brake"] = 0;
        for (int i = 0; i < 60 && sim["motion.groundspeed_kt"] < TaxiKnots; i++)
            sim.Run(0.5, () => sim["controls.throttle.1"] = sim["controls.throttle.2"] = 0.3);
        Assert.True(sim["motion.groundspeed_kt"] >= TaxiKnots, $"the aircraft does not taxi: {sim["motion.groundspeed_kt"]:0.0} kt");
    }

    private const double TaxiKnots = 6;

    private static void HoldTaxiSpeed(SimHarness sim) =>
        sim["controls.throttle.1"] = sim["controls.throttle.2"] = sim["motion.groundspeed_kt"] < TaxiKnots + 2 ? 0.25 : 0;

    /// <summary>The value an input returns to after its control was checked (the gear stays down on the ground).</summary>
    private static double Neutral(string name) => name is "controls.gear.lever" or "controls.engine.1.master" ? 1 : 0;

    /// <summary>
    /// One model part posed exactly as the renderer poses it: a geometry-free <see cref="ModelData"/> of the part's glTF
    /// node tree, a <see cref="ModelInstance"/> and the runtime's <see cref="PackageAnimator"/> over the package's bindings
    /// of that part, reading the aircraft's bus.
    /// </summary>
    private sealed class PosedPart
    {
        private readonly ModelRoot _gltf;
        private readonly ModelInstance _instance;
        private readonly PackageAnimator _animator;
        private readonly GltfRestPose _rest;

        private PosedPart(ModelRoot gltf, GltfRestPose rest, ModelInstance instance, PackageAnimator animator)
        {
            _gltf = gltf;
            _rest = rest;
            _instance = instance;
            _animator = animator;
        }

        public static PosedPart Create(SimHarness sim, string partId)
        {
            var package = sim.Aircraft.Package;
            var part = package.ModelParts.Single(p => p.Id == partId || package.ModelParts.Count == 1);
            var gltf = ModelRoot.Load(part.GlbPath);
            var rest = GltfRestPose.From(gltf);
            var data = new ModelData
            {
                Nodes = rest.Nodes, Meshes = [], Materials = [], Skins = rest.Skins, TraversalOrder = rest.TraversalOrder,
                Bounds = default, OpaqueDraws = [], TransparentDraws = [],
                Parts = [new ModelPart { Id = part.Id, FirstNode = 0, NodeCount = rest.Nodes.Count }],
            };
            var instance = new ModelInstance(data);
            var bindings = new AnimationDocument { Bindings = package.Animations.Bindings.Where(b => (b.Part ?? part.Id) == part.Id).ToList() };
            var animator = new PackageAnimator(instance, [(bindings, part.Id), (part.Animations, part.Id)], sim.Aircraft.Instance.Variables);
            return new PosedPart(gltf, rest, instance, animator);
        }

        public int Find(string name)
        {
            for (int i = 0; i < _rest.Nodes.Count; i++)
            {
                if (_rest.Nodes[i].Name == name)
                    return i;
            }
            return -1;
        }

        /// <summary>The control's reference vertex at rest (its node and node-local position): over the node's subtree.</summary>
        public (int Node, Vector3 Local) ReferencePoint(int root, Reference reference)
        {
            float best = float.NegativeInfinity;
            var pivot = Vector3.Transform(Vector3.Transform(Vector3.Zero, _rest.RestWorld[root]), Frames.ModelToBody);
            (int, Vector3) chosen = (root, Vector3.Zero);
            foreach (int n in Subtree(root))
            {
                var mesh = _gltf.LogicalNodes[n].Mesh;
                if (mesh is null)
                    continue;
                foreach (var primitive in mesh.Primitives)
                {
                    foreach (var p in primitive.GetVertexAccessor("POSITION").AsVector3Array())
                    {
                        var local = new Vector3(p.X, p.Y, p.Z);
                        var body = Vector3.Transform(Vector3.Transform(local, _rest.RestWorld[n]), Frames.ModelToBody);
                        float score = reference switch
                        {
                            Reference.Top => -body.Z,
                            Reference.Front => body.X,
                            _ => Vector3.Distance(body, pivot),
                        };
                        if (score > best)
                        {
                            best = score;
                            chosen = (n, local);
                        }
                    }
                }
            }
            return chosen;
        }

        /// <summary>
        /// A light's optical axis (body axes at rest) as the renderer aims it on its node
        /// (<c>ExteriorLights</c>: rest-inverse × posed world of the node), back in body axes.
        /// </summary>
        public Vector3 BodyDirection(string? node, Vector3 bodyAtRest)
        {
            _instance.ResetPose();
            _animator.Apply(0);
            _instance.UpdateTransforms();
            int n = node is null ? -1 : Find(node);
            var m = n >= 0 ? Matrix.Invert(_rest.RestWorld[n]) * _instance.World[n] : Matrix.Identity;
            var model = Vector3.TransformNormal(Frames.BodyToModel(bodyAtRest.X, bodyAtRest.Y, bodyAtRest.Z), m);
            return Vector3.Normalize(Vector3.TransformNormal(model, Frames.ModelToBody));
        }

        public Vector3 BodyPoint(int node, Vector3 local)
        {
            _instance.ResetPose();
            _animator.Apply(0);
            _instance.UpdateTransforms();
            return Vector3.Transform(Vector3.Transform(local, _instance.World[node]), Frames.ModelToBody);
        }

        private IEnumerable<int> Subtree(int root)
        {
            yield return root;
            for (int i = 0; i < _rest.Nodes.Count; i++)
            {
                for (int p = _rest.Nodes[i].Parent; p >= 0; p = _rest.Nodes[p].Parent)
                {
                    if (p == root)
                    {
                        yield return i;
                        break;
                    }
                }
            }
        }
    }
}
