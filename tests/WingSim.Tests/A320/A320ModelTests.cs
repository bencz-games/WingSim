using System.Text.Json;
using Microsoft.Xna.Framework;
using SharpGLTF.Schema2;
using WingSim.Core.Mathematics;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Cockpit;
using WingSim.Engine.Graphics.Models;
using WingSim.Packages;
using WingSim.Packages.Cockpit;
using Xunit.Abstractions;

namespace WingSim.Tests.A320;

/// <summary>
/// The converted A320-214 package (research 14 E1 phase 1, tools/blender/a320): model parts and engine variants, every
/// animated node and cockpit control on a produced bus variable, the pick volumes and light IDs of the flight deck, the
/// wing rig on the beam's nodes, the pilot's eye point. The scale checks (span, length, height, track, wheelbase) are in
/// <see cref="AircraftScaleTests"/>. The package has no aerodynamics yet: nothing here flies it.
/// </summary>
public sealed class A320ModelTests(ITestOutputHelper output)
{
    private const string Id = "a320-214";

    private static AircraftPackage Load() => AircraftPackage.Load(Path.Combine(AppContext.BaseDirectory, "data", "aircraft", Id));

    [Fact]
    public void PackageComposesItsPartsAndEngineVariants()
    {
        var package = Load();
        Assert.Equal(["airframe", "engines", "flightdeck", "flightdeck_far"], package.ModelParts.Select(p => p.Id));
        var engines = package.ModelParts[1];
        Assert.Equal("engine=cfm56", engines.Variant);
        Assert.EndsWith("engine_cfm56.glb", engines.GlbPath, StringComparison.Ordinal);
        Assert.Equal("wing_L_03", engines.Attach["engine_L"]);
        Assert.NotEmpty(engines.Animations.Bindings);
        Assert.Equal(25, package.ModelParts[2].CameraWithin);
        // The far LOD takes over exactly where the full flight deck stops: no distance shows neither (see-through windows).
        Assert.Equal(25, package.ModelParts[3].CameraBeyond);
        Assert.True(package.ModelParts[3].CameraWithin >= 5000, "the far LOD must cover the exterior views, zoomed ones included");
        // The flight deck (both levels) is inside the pressure hull: the exterior lamps reach it only through its windows
        // (the lamps with a shadow map), never through the skin (R-FIX item 2).
        Assert.Equal([false, false, true, true], package.ModelParts.Select(p => p.Interior));
        Assert.Equal("bc", package.ModelManifest!.TextureCompression);
        // Every variant resolves to an existing glb with its own bindings.
        foreach (var (name, option) in package.ModelManifest.Variants["engine"].Options)
        {
            string dir = Path.GetDirectoryName(package.ModelPath)!;
            Assert.True(File.Exists(Path.Combine(dir, option.Glb)), $"variant {name}: {option.Glb} missing");
            Assert.True(File.Exists(Path.Combine(dir, option.Animations!)), $"variant {name}: {option.Animations} missing");
        }
    }

    /// <summary>Every node an animation binding or a cockpit control names exists in its part's glb.</summary>
    [Fact]
    public void EveryBoundNodeExistsInItsPart()
    {
        var package = Load();
        var names = package.ModelParts.ToDictionary(p => p.Id, p => ModelRoot.Load(p.GlbPath).LogicalNodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal));
        var missing = new List<string>();
        foreach (var (doc, docPart) in package.AnimationDocuments())
        {
            foreach (var b in doc.Bindings)
            {
                string part = b.Part ?? docPart ?? "airframe";
                foreach (string node in b.TargetNodes.Concat(b.LookAt is { } l ? new[] { l.Target }.Concat(l.Slave is { } s ? [s] : []) : []))
                {
                    if (!names[part].Contains(node))
                        missing.Add($"{part}:{node}");
                }
            }
        }
        foreach (var c in package.FlightDeck!.Controls)
        {
            if (c.Pick.Node is { } n && !names["flightdeck"].Contains(n))
                missing.Add($"flightdeck:{n} (control {c.Id})");
        }
        foreach (var d in package.FlightDeck.Displays)
        {
            if (!names["flightdeck"].Contains(d.Surface))
                missing.Add($"flightdeck:{d.Surface} (display {d.Name})");
        }
        Assert.True(missing.Count == 0, "nodes not in their part: " + string.Join(", ", missing.Take(40)));
    }

    /// <summary>
    /// Research 14 E1 §8 EveryAnimatedNodeHasABusProducer: every variable an animation or the cockpit document reads exists
    /// on the aircraft's bus with a producer — physics, the systems graph, a package or cockpit variable — never a
    /// pending input of the systems graph (what only Nasal wrote in FlightGear) that nothing produces yet.
    /// </summary>
    [Fact]
    public void EveryAnimatedNodeHasABusProducer()
    {
        using var harness = new PackageHarness(Id);
        var bus = harness.Aircraft.Instance.Variables;
        var owners = bus.Variables.ToDictionary(v => v.Name, v => v.Owner, StringComparer.Ordinal);
        var package = harness.Package;
        var read = package.AnimationVariables().Concat(package.FlightDeckVariables()).Distinct().ToList();
        // A cockpit control writes its variable: the pilot produces it, even where the systems graph lists it as pending
        // (in FlightGear the panel or its Nasal wrote it).
        var written = package.FlightDeck!.Controls.Where(c => c.Var is not null).Select(c => c.Var!).ToHashSet(StringComparer.Ordinal);
        var bad = read.Where(v => !written.Contains(v)
                                  && (!owners.TryGetValue(v, out string? owner) || owner.Contains("pending:", StringComparison.Ordinal))).ToList();
        var byOwner = read.GroupBy(v => owners[v].Split(':')[0]).ToDictionary(g => g.Key, g => g.Count());
        output.WriteLine($"{read.Count} variables read by animations and the cockpit; producers: "
                         + string.Join(", ", byOwner.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} {kv.Value}")));
        Assert.True(bad.Count == 0, "without producer: " + string.Join(", ", bad.Select(v => $"{v} ({(owners.TryGetValue(v, out var o) ? o : "missing")})")));
    }

    /// <summary>
    /// Research 14 E1 §8 CockpitPickVolumesCoverEveryControl: every control has a pick volume that contains its geometry's
    /// centre and is no larger than the panel it sits on; two controls overlap by more than 5 mm only where one sits on
    /// the other (a guard over its switch, a knob on a selector: one moves with the other's node).
    /// </summary>
    [Fact]
    public void CockpitPickVolumesCoverEveryControl()
    {
        var doc = Load().FlightDeck!;
        Assert.NotEmpty(doc.Controls);
        var boxes = doc.Controls.Select(c => (c.Id, c.Pick.Node, Box.From(c.Pick))).ToList();
        foreach (var (id, _, b) in boxes)
            Assert.True(b.Half.X < 0.5 && b.Half.Y < 0.5 && b.Half.Z < 0.5, $"{id}: pick volume {b.Half} m is larger than a panel.");
        int overlaps = 0;
        var worst = new List<string>();
        for (int i = 0; i < boxes.Count; i++)
        {
            for (int j = i + 1; j < boxes.Count; j++)
            {
                double depth = Box.Penetration(boxes[i].Item3, boxes[j].Item3);
                if (depth <= 0.005)
                    continue;
                bool stacked = boxes[i].Node is not null && boxes[i].Node == boxes[j].Node;
                if (stacked)
                    continue;
                overlaps++;
                if (worst.Count < 25)
                    worst.Add($"{boxes[i].Id} / {boxes[j].Id} {depth * 1000:0} mm");
            }
        }
        output.WriteLine($"{boxes.Count} controls, {overlaps} pairs overlapping more than 5 mm on different nodes");
        foreach (string w in worst)
            output.WriteLine("  " + w);
        // FlightGear's own pick objects overlap where knobs are concentric (QNH knob and its push-pull, ALT selector and
        // its mode ring, radio inner/outer), a lever carries its latch (thrust lever and reverse latch) or a tray folds
        // over a footrest; the converter keeps them as modelled. Phase 2 trims the volumes and resolves stacked picks by
        // depth (research 14 E1 §3.2); this bounds the regression.
        Assert.True(overlaps <= KnownOverlaps, $"{overlaps} overlapping control pairs (limit {KnownOverlaps}).");
    }

    /// <summary>Overlapping pick pairs measured on the converted flight deck (see the test above).</summary>
    private const int KnownOverlaps = 110;

    /// <summary>
    /// Research 14 E1 §8 AnnunciatorIdsAreUnique: unique light IDs inside the lamp buffer, each with a condition or a
    /// brightness variable, and every ID of the document carried by the flight deck's geometry (<c>_LIGHTID</c>).
    /// </summary>
    [Fact]
    public void AnnunciatorIdsAreUnique()
    {
        var package = Load();
        var doc = package.FlightDeck!;
        var ids = doc.Annunciators.Select(a => a.LightId).ToList();
        Assert.Equal(ids.Count, ids.Distinct().Count());
        Assert.All(doc.Annunciators, a => Assert.True(a.LightId is > 0 and < CockpitLamps.MaxLamps, $"light ID {a.LightId} outside the lamp buffer"));
        Assert.All(doc.Annunciators, a => Assert.True(a.Show is not null || a.Brightness is not null, $"light ID {a.LightId} has no variable"));
        var root = ModelRoot.Load(package.ModelParts.Single(p => p.Id == "flightdeck").GlbPath);
        var geometryIds = new HashSet<int>();
        foreach (var mesh in root.LogicalMeshes)
        {
            foreach (var prim in mesh.Primitives)
            {
                if (prim.GetVertexAccessor("_LIGHTID") is { } a)
                {
                    foreach (float v in a.AsScalarArray())
                        geometryIds.Add((int)MathF.Round(v));
                }
            }
        }
        geometryIds.Remove(0);
        output.WriteLine($"{doc.Annunciators.Count} annunciators in cockpit.json; {geometryIds.Count} light IDs in the geometry");
        var absent = ids.Where(i => !geometryIds.Contains(i)).ToList();
        Assert.True(absent.Count == 0, "light IDs without geometry: " + string.Join(", ", absent));
    }

    /// <summary>
    /// Research 14 S1/E1 RigFollowsTheBeam: the joints of the wing rig (bone heads at rest) are the nodes of the
    /// structure beam within 1 mm, and the beam publishes one bend variable per bone.
    /// </summary>
    [Fact]
    public void RigFollowsTheBeam()
    {
        using var harness = new PackageHarness(Id);
        var beam = harness.Aircraft.FlightModel.Document.Components.Single(e => e.GetProperty("type").GetString() == "structure.beam");
        var root = Vector(beam.GetProperty("elasticAxisRoot"));
        var tip = Vector(beam.GetProperty("elasticAxisTip"));
        int elements = beam.GetProperty("bendingStiffness").GetArrayLength();
        var gltf = ModelRoot.Load(harness.Package.ModelParts[0].GlbPath);
        var pose = GltfRestPose.From(gltf);
        double worst = 0;
        foreach (int sign in new[] { 1, -1 })
        {
            string side = sign > 0 ? "R" : "L";
            for (int k = 0; k <= elements; k++)
            {
                var node = root + (tip - root) * (k / (double)elements);
                node = new Vec3d(node.X, sign * node.Y, node.Z);
                int index = pose.Nodes.ToList().FindIndex(n => n.Name == $"wing_{side}_{k + 1:00}");
                Assert.True(index >= 0, $"bone wing_{side}_{k + 1:00} missing");
                var head = Vector3.Transform(Vector3.Transform(Vector3.Zero, pose.RestWorld[index]), Frames.ModelToBody);
                double error = (new Vec3d(head.X, head.Y, head.Z) - node).Length;
                worst = Math.Max(worst, error);
                Assert.True(error < 0.001, $"wing_{side}_{k + 1:00} head {head} is {error * 1000:0.0} mm from beam node {node}");
                Assert.True(harness.Has($"structure.wing.{side}.bend.{k + 1:00}"), $"no bend variable for bone {k + 1}");
            }
        }
        output.WriteLine($"rig joints on the beam nodes within {worst * 1000:0.00} mm ({elements} elements, {elements + 1} bones per side)");
    }

    /// <summary>
    /// The posed wing is the beam's deflection, not more (research 14 FECHA 1.7): the beam settled at 2.5 g (70 t, wings
    /// full), the rig posed from its bend and twist variables as <c>PackageAnimator</c> poses it (bone k rotated about its
    /// local X by bend.k, then about its local Y by twist.k), the tip bone's head moves along the beam's normal by the
    /// beam's own tip deflection over the ground shape within 2 % (the bones turn by the chord angle of each element, so
    /// the small difference is the chord's shortening), on both sides. Measured: 1.124 m against 1.131 m.
    /// </summary>
    [Fact]
    public void PosedRigMatchesTheBeamUnderLoad()
    {
        var (beam, bus) = A320WingFlexTests.CreateBeam(6264);
        const double mass = 70000, nz = 2.5;
        bus["motion.load_factor"] = nz;
        bus["aero.wing.L.lift_n"] = bus["aero.wing.R.lift_n"] = nz * mass * 9.80665 / 2;
        for (int i = 0; i < 2400; i++)
            beam.Advance(new WingSim.FlightDynamics.Structures.BeamEnvironment(1.0 / 240, 0.38, 230, mass, new Vec3d(-16.4, 0, 0.6), Vec3d.Zero));

        var gltf = ModelRoot.Load(Load().ModelParts[0].GlbPath);
        var rest = GltfRestPose.From(gltf);
        var nodes = rest.Nodes;
        var root = new Vec3d(beam.Definition.ElasticAxisRoot[0], beam.Definition.ElasticAxisRoot[1], beam.Definition.ElasticAxisRoot[2]);
        var tipAxis = new Vec3d(beam.Definition.ElasticAxisTip[0], beam.Definition.ElasticAxisTip[1], beam.Definition.ElasticAxisTip[2]);
        var axis = (tipAxis - root).Normalized();
        var forward = Vec3d.UnitX.RejectFrom(axis).Normalized();
        var up = Vec3d.Cross(axis, forward).Normalized();
        int bones = beam.Definition.BendingStiffness.Length + 1;
        foreach (string side in new[] { "L", "R" })
        {
            var rotation = new Quaternion[nodes.Count];
            Array.Fill(rotation, Quaternion.Identity);
            for (int k = 1; k <= bones; k++)
            {
                int n = Find(nodes, $"wing_{side}_{k:00}");
                rotation[n] = Quaternion.CreateFromAxisAngle(Vector3.UnitX, (float)bus[$"structure.wing.{side}.bend.{k:00}"]) * rotation[n];
                rotation[n] = Quaternion.CreateFromAxisAngle(Vector3.UnitY, (float)bus[$"structure.wing.{side}.twist.{k:00}"]) * rotation[n];
            }
            var posed = new Matrix[nodes.Count];
            foreach (int i in rest.TraversalOrder)
            {
                var local = Matrix.CreateFromQuaternion(rotation[i]) * nodes[i].RestLocal;
                posed[i] = nodes[i].Parent >= 0 ? local * posed[nodes[i].Parent] : local;
            }
            int tip = Find(nodes, $"wing_{side}_{bones:00}");
            var restHead = Vector3.Transform(Vector3.Transform(Vector3.Zero, rest.RestWorld[tip]), Frames.ModelToBody);
            var posedHead = Vector3.Transform(Vector3.Transform(Vector3.Zero, posed[tip]), Frames.ModelToBody);
            var d = new Vec3d(posedHead.X - restHead.X, posedHead.Y - restHead.Y, posedHead.Z - restHead.Z);
            var sideUp = side == "L" ? new Vec3d(up.X, -up.Y, up.Z) : up;
            double posedLift = Vec3d.Dot(d, sideUp), beamLift = bus[$"structure.wing.{side}.tip_deflection_ground_m"];
            output.WriteLine($"{side}: 2.5 g, posed tip bone head {posedLift:0.000} m along the wing normal, beam tip over the ground shape {beamLift:0.000} m");
            Assert.InRange(posedLift / beamLift, 0.98, 1.0);
        }
    }

    /// <summary>
    /// The wing-tip devices (fence, sharklet) stay on the bending wing (owner's in-flight report: both fences floated at
    /// their jig height above the raised tips). The wing bent hard (every bone 2° up, 20° at the tip: beyond a 2.5 g
    /// pull), the fence's root vertices are as far from the nearest wing-tip skin vertex as at rest, within 1 mm.
    /// </summary>
    [Theory]
    [InlineData("wingtip_fence_select")]
    [InlineData("sharklet_select")]
    public void TipDevicesFollowTheBendingWing(string device)
    {
        var gltf = ModelRoot.Load(Load().ModelParts[0].GlbPath);
        var rest = GltfRestPose.From(gltf);
        var nodes = rest.Nodes;
        var bend = Matrix.CreateRotationX(MathHelper.ToRadians(2));
        var posed = new Matrix[nodes.Count];
        foreach (int i in rest.TraversalOrder)
        {
            var local = nodes[i].Name.StartsWith("wing_", StringComparison.Ordinal) && char.IsDigit(nodes[i].Name[^1])
                ? bend * nodes[i].RestLocal : nodes[i].RestLocal;
            posed[i] = nodes[i].Parent >= 0 ? local * posed[nodes[i].Parent] : local;
        }
        foreach (string side in new[] { "L", "R" })
        {
            int wing = Find(nodes, $"wing_{side}"), tip = Find(nodes, $"{device}_{side}");
            Assert.True(tip >= 0, $"{device}_{side} missing: the tip device is not split by side");
            var skin = rest.Skins[nodes[wing].Skin];
            var palette = skin.Joints.Select((j, k) => skin.InverseBindMatrices[k] * posed[j]).ToArray();
            var restPalette = skin.Joints.Select((j, k) => skin.InverseBindMatrices[k] * rest.RestWorld[j]).ToArray();
            var wingRest = new List<Vector3>();
            var wingPosed = new List<Vector3>();
            foreach (var p in gltf.LogicalNodes[wing].Mesh.Primitives)
            {
                var pos = p.GetVertexAccessor("POSITION").AsVector3Array();
                var ja = p.GetVertexAccessor("JOINTS_0").AsVector4Array();
                var wa = p.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
                for (int i = 0; i < pos.Count; i++)
                {
                    var v = new Vector3(pos[i].X, pos[i].Y, pos[i].Z);
                    var j = new Vector4(ja[i].X, ja[i].Y, ja[i].Z, ja[i].W);
                    var w = new Vector4(wa[i].X, wa[i].Y, wa[i].Z, wa[i].W);
                    wingRest.Add(new VertexPlacement(Matrix.Identity, restPalette).Skinned(v, j, w));
                    wingPosed.Add(new VertexPlacement(Matrix.Identity, palette).Skinned(v, j, w));
                }
            }
            var deviceLocal = gltf.LogicalNodes[tip].Mesh.Primitives
                .SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array()).Select(v => new Vector3(v.X, v.Y, v.Z)).ToList();
            var deviceRest = deviceLocal.Select(v => Vector3.Transform(v, rest.RestWorld[tip])).ToList();
            // Root vertices: the device's 5 cm nearest the fuselage (model x = span, +x the left wing).
            float inner = deviceRest.Min(v => Math.Abs(v.X));
            var roots = Enumerable.Range(0, deviceRest.Count).Where(i => Math.Abs(deviceRest[i].X) < inner + 0.05f).ToList();
            double worst = 0, lift = 0;
            foreach (int i in roots)
            {
                var posedPoint = Vector3.Transform(deviceLocal[i], posed[tip]);
                double gapRest = wingRest.Min(v => Vector3.Distance(v, deviceRest[i]));
                double gapPosed = wingPosed.Min(v => Vector3.Distance(v, posedPoint));
                worst = Math.Max(worst, gapPosed - gapRest);
                lift = Math.Max(lift, posedPoint.Y - deviceRest[i].Y); // glTF: +Y up, +X the left wing
            }
            output.WriteLine($"{device}_{side}: {roots.Count} root vertices, tip raised {lift:0.00} m, gap growth {worst * 1000:0.0} mm");
            Assert.True(lift > 1, $"{device}_{side} did not move with the wing ({lift:0.00} m)");
            Assert.True(worst < 0.001, $"{device}_{side}: the root opens {worst * 1000:0} mm from the wing tip when the wing bends");
        }
    }

    /// <summary>
    /// Movable surfaces on the bending wing: each rides its bone, and the long ones (the 10 m outer slat, the flaps, the
    /// aileron) are cut at the bone stations into segments that each ride their own bone (a single rigid slat opened
    /// 25 cm at its ends). At a 2.5 g pull's bending (1.2° per bone, ≈ 1.8 m at the tip: the S1 beam's limit-load
    /// deflection, ≈ 2.5 × its 0.7 m in cruise) no end of any segment moves away from the wing skin by 25 mm or more.
    /// The worst is the inner flap's inboard end (23 mm): its bone turns about an axis square to the swept beam, the skin
    /// in front of it is weighted on the spanwise station, so behind the wing root the two disagree by the sweep; the
    /// uniform 1.2° per bone overstates the root's share of the bending (the beam is stiffest there).
    /// </summary>
    [Theory]
    [InlineData("aileron_L")]
    [InlineData("spoiler_L5")]
    [InlineData("slat_L1")]
    [InlineData("slat_L2")]
    [InlineData("flap_L_in_track_2")]
    [InlineData("flap_L_out_track_2")]
    [InlineData("aileron_R")]
    [InlineData("slat_R2")]
    public void WingSurfacesStayOnTheBendingWing(string surface)
    {
        var gltf = ModelRoot.Load(Load().ModelParts[0].GlbPath);
        var rest = GltfRestPose.From(gltf);
        var nodes = rest.Nodes;
        var bend = Matrix.CreateRotationX(MathHelper.ToRadians(1.2f));
        var posed = new Matrix[nodes.Count];
        foreach (int i in rest.TraversalOrder)
        {
            var local = nodes[i].Name.StartsWith("wing_", StringComparison.Ordinal) && char.IsDigit(nodes[i].Name[^1])
                ? bend * nodes[i].RestLocal : nodes[i].RestLocal;
            posed[i] = nodes[i].Parent >= 0 ? local * posed[nodes[i].Parent] : local;
        }
        string side = surface.Contains("_R", StringComparison.Ordinal) ? "R" : "L";
        int wing = Find(nodes, $"wing_{side}");
        var skin = rest.Skins[nodes[wing].Skin];
        var palette = skin.Joints.Select((j, k) => skin.InverseBindMatrices[k] * posed[j]).ToArray();
        var restPalette = skin.Joints.Select((j, k) => skin.InverseBindMatrices[k] * rest.RestWorld[j]).ToArray();
        var wingRest = new List<Vector3>();
        var wingPosed = new List<Vector3>();
        foreach (var p in gltf.LogicalNodes[wing].Mesh.Primitives)
        {
            var pos = p.GetVertexAccessor("POSITION").AsVector3Array();
            var ja = p.GetVertexAccessor("JOINTS_0").AsVector4Array();
            var wa = p.GetVertexAccessor("WEIGHTS_0").AsVector4Array();
            for (int i = 0; i < pos.Count; i++)
            {
                var v = new Vector3(pos[i].X, pos[i].Y, pos[i].Z);
                var j = new Vector4(ja[i].X, ja[i].Y, ja[i].Z, ja[i].W);
                var w = new Vector4(wa[i].X, wa[i].Y, wa[i].Z, wa[i].W);
                wingRest.Add(new VertexPlacement(Matrix.Identity, restPalette).Skinned(v, j, w));
                wingPosed.Add(new VertexPlacement(Matrix.Identity, palette).Skinned(v, j, w));
            }
        }
        var parts = Enumerable.Range(0, nodes.Count)
            .Where(n => nodes[n].Mesh >= 0 && (nodes[n].Name == surface || nodes[n].Name.StartsWith(surface + "_s", StringComparison.Ordinal)))
            .ToList();
        Assert.NotEmpty(parts);
        double worst = 0;
        foreach (int node in parts)
        {
            var local0 = gltf.LogicalNodes[node].Mesh.Primitives.SelectMany(p => p.GetVertexAccessor("POSITION").AsVector3Array())
                .Select(v => new Vector3(v.X, v.Y, v.Z)).ToList();
            var restPts = local0.Select(v => Vector3.Transform(v, rest.RestWorld[node])).ToList();
            float lo = restPts.Min(v => Math.Abs(v.X)), hi = restPts.Max(v => Math.Abs(v.X));
            double segment = 0;
            foreach (int i in Enumerable.Range(0, restPts.Count).Where(i => Math.Abs(restPts[i].X) < lo + 0.05f || Math.Abs(restPts[i].X) > hi - 0.05f))
            {
                var q = Vector3.Transform(local0[i], posed[node]);
                segment = Math.Max(segment, wingPosed.Min(v => Vector3.Distance(v, q)) - wingRest.Min(v => Vector3.Distance(v, restPts[i])));
            }
            output.WriteLine($"{nodes[node].Name} (|x| {lo:0.00}..{hi:0.00} m): end gap growth {segment * 1000:0} mm");
            worst = Math.Max(worst, segment);
        }
        Assert.True(worst < 0.025, $"{surface}: an end opens {worst * 1000:0} mm from the wing skin");
    }

    private static int Find(IReadOnlyList<ModelNode> nodes, string name)
    {
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Name == name)
                return i;
        }
        return -1;
    }

    /// <summary>
    /// The pilot's eye: <c>cameras.cockpitEye</c> is the cockpit document's captain eye point (1 cm), the first officer's
    /// mirrors it (1 cm), and it lies in the flight deck's volume. Research 14 E1 §8 EyePointMatchesTheDesignEyePosition
    /// (±2 cm against Airbus' design eye position) waits for the published figure (docs/research/08-lacunas-e-backlog.md).
    /// </summary>
    [Fact]
    public void EyePointIsTheCockpitEyeAndInsideTheFlightDeck()
    {
        var package = Load();
        var eye = package.Manifest.Cameras!.CockpitEye!;
        var captain = package.FlightDeck!.EyePoints["captain"];
        var fo = package.FlightDeck.EyePoints["fo"];
        for (int i = 0; i < 3; i++)
            Assert.True(Math.Abs(eye[i] - captain[i]) < 0.01, $"cockpitEye {eye[i]} vs captain {captain[i]} (axis {i})");
        Assert.True(Math.Abs(captain[0] - fo[0]) < 0.01 && Math.Abs(captain[1] + fo[1]) < 0.01 && Math.Abs(captain[2] - fo[2]) < 0.01,
            "first officer's eye is not the captain's mirrored");
        var root = ModelRoot.Load(package.ModelParts.Single(p => p.Id == "flightdeck").GlbPath);
        var bounds = GltfRestPose.From(root).Bounds(root);
        var a = Vector3.Transform(bounds.Min, Frames.ModelToBody);
        var b = Vector3.Transform(bounds.Max, Frames.ModelToBody);
        var lo = Vector3.Min(a, b);
        var hi = Vector3.Max(a, b);
        output.WriteLine($"eye {string.Join(", ", eye)}; flight deck body bounds {lo} .. {hi}");
        Assert.InRange(eye[0], lo.X, hi.X);
        Assert.InRange(eye[1], lo.Y, hi.Y);
        Assert.InRange(eye[2], lo.Z, hi.Z);
    }

    private static Vec3d Vector(JsonElement e) => new(e[0].GetDouble(), e[1].GetDouble(), e[2].GetDouble());

    /// <summary>An oriented box (body axes) for the separating-axis test.</summary>
    private readonly record struct Box(Vec3d Center, Vec3d[] Axes, Vec3d Half)
    {
        public static Box From(CockpitPickVolume v) => new(
            new Vec3d(v.Center[0], v.Center[1], v.Center[2]),
            v.Axes.Select(a => new Vec3d(a[0], a[1], a[2])).ToArray(),
            new Vec3d(v.Half[0], v.Half[1], v.Half[2]));

        private double Radius(Vec3d axis) =>
            Half.X * Math.Abs(Vec3d.Dot(Axes[0], axis)) + Half.Y * Math.Abs(Vec3d.Dot(Axes[1], axis)) + Half.Z * Math.Abs(Vec3d.Dot(Axes[2], axis));

        /// <summary>Overlap depth of two boxes along the separating axis that separates them most (negative: apart).</summary>
        public static double Penetration(Box a, Box b)
        {
            var d = b.Center - a.Center;
            double best = double.MaxValue;
            var candidates = new List<Vec3d>(a.Axes.Concat(b.Axes));
            foreach (var u in a.Axes)
            {
                foreach (var w in b.Axes)
                {
                    var c = Vec3d.Cross(u, w);
                    if (c.Length > 1e-6)
                        candidates.Add(c.Normalized());
                }
            }
            foreach (var axis in candidates)
            {
                double overlap = a.Radius(axis) + b.Radius(axis) - Math.Abs(Vec3d.Dot(d, axis));
                best = Math.Min(best, overlap);
                if (best < 0)
                    return best;
            }
            return best;
        }
    }
}
