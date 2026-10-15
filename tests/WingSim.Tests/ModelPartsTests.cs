using Microsoft.Xna.Framework;
using WingSim.Engine.Animation;
using WingSim.Engine.Graphics;
using WingSim.Engine.Graphics.Models;
using WingSim.Packages;
using WingSim.Sdk.Variables;

namespace WingSim.Tests;

/// <summary>
/// The runtime side of research 14 E1 that needs no GPU: the animator's <c>visible</c> and <c>lookAt</c> behaviours
/// (FlightGear's select and locked-track, the gear linkages of converted models) on synthetic node trees, and the
/// load-time block compressor.
/// </summary>
public sealed class ModelPartsTests
{
    /// <summary>A node tree without meshes (the animator and the instance only need nodes).</summary>
    private static ModelData Nodes(params (string Name, int Parent, Matrix RestLocal)[] nodes)
    {
        var list = nodes.Select(n => new ModelNode { Name = n.Name, Parent = n.Parent, RestLocal = n.RestLocal }).ToList();
        return new ModelData
        {
            Nodes = list, Meshes = [], Materials = [], Skins = [],
            TraversalOrder = Enumerable.Range(0, list.Count).ToArray(),
            Bounds = new BoundingBox(Vector3.Zero, Vector3.One), OpaqueDraws = [], TransparentDraws = [],
        };
    }

    /// <summary>Frame at a body-axis point with local X along a body-axis direction (the converter's hinge frame).</summary>
    private static Matrix Hinge(Vector3 bodyOrigin, Vector3 bodyAxis)
    {
        var x = Vector3.Normalize(Frames.BodyToModel(bodyAxis.X, bodyAxis.Y, bodyAxis.Z));
        var up = Math.Abs(x.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitZ;
        var z = Vector3.Normalize(Vector3.Cross(x, up));
        var y = Vector3.Cross(z, x);
        var m = new Matrix(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1);
        m.Translation = Frames.BodyToModel(bodyOrigin.X, bodyOrigin.Y, bodyOrigin.Z);
        return m;
    }

    private static Vector3 Body(Vector3 model) => Vector3.Transform(model, Frames.ModelToBody);

    private static VariableBus Bus(params string[] names)
    {
        var bus = new VariableBus();
        foreach (string n in names)
            bus.Register(n, "");
        return bus;
    }

    [Fact]
    public void LookAtKeepsTheTrackAxisOnTheTarget()
    {
        // A link hinged on the body Y axis at the origin, tracking a point 1 m ahead on a node that moves down.
        var data = Nodes(("target", -1, Matrix.Identity), ("link", -1, Hinge(Vector3.Zero, Vector3.UnitY)));
        var instance = new ModelInstance(data);
        var bus = Bus("drop");
        var doc = new AnimationDocument
        {
            Bindings =
            [
                new AnimationBinding { Node = "target", Translate = new TranslateBehaviour { Var = "drop", Axis = [0, 0, 1] } },
                new AnimationBinding { Node = "link", LookAt = new LookAtBehaviour { Target = "target", TargetPoint = [1, 0, 0], TrackAxis = [1, 0, 0] } },
            ],
        };
        var animator = new PackageAnimator(instance, doc, bus);
        // The track axis in the link's own frame (as modelled at rest).
        var trackLocal = Vector3.TransformNormal(Frames.BodyToModel(1, 0, 0), Matrix.Invert(data.Nodes[1].RestLocal));
        foreach (double drop in new[] { 0.0, 0.3, -0.5, 1.2 })
        {
            bus["drop"] = drop;
            animator.Apply(0);
            instance.UpdateTransforms();
            var track = Vector3.Normalize(Body(Vector3.TransformNormal(trackLocal, instance.World[1])));
            var want = Vector3.Normalize(new Vector3(1, 0, (float)drop));
            Assert.True(Vector3.Distance(track, want) < 1e-5f, $"drop {drop}: track {track}, want {want}");
        }
    }

    [Fact]
    public void TwoLinkChainReachesTheMovingTarget()
    {
        // Upper link hinged at the origin about body Y, elbow at (1, 0, −0.3), lower link (slave) from the elbow to the
        // target point (2, 0, 0) on a node that slides aft and down: the chain's end must stay on the point.
        var elbow = new Vector3(1, 0, -0.3f);
        var data = Nodes(("target", -1, Matrix.Identity), ("upper", -1, Hinge(Vector3.Zero, Vector3.UnitY)),
                         ("lower", 1, Hinge(elbow, Vector3.UnitY) * Matrix.Invert(Hinge(Vector3.Zero, Vector3.UnitY))));
        var instance = new ModelInstance(data);
        var bus = Bus("slide");
        var doc = new AnimationDocument
        {
            Bindings =
            [
                new AnimationBinding { Node = "target", Translate = new TranslateBehaviour { Var = "slide", Axis = [-0.6, 0, 0.8] } },
                new AnimationBinding
                {
                    Node = "upper",
                    LookAt = new LookAtBehaviour { Target = "target", TargetPoint = [2, 0, 0], TrackAxis = [1, 0, 0], Elbow = [1, 0, -0.3], Slave = "lower" },
                },
            ],
        };
        var animator = new PackageAnimator(instance, doc, bus);
        instance.ResetPose();
        instance.UpdateTransforms();
        var restLower = instance.World[2];
        var tipRest = Frames.BodyToModel(2, 0, 0);
        foreach (double slide in new[] { 0.0, 0.2, 0.5 })
        {
            bus["slide"] = slide;
            animator.Apply(0);
            instance.UpdateTransforms();
            var tip = Body(Vector3.Transform(tipRest, Matrix.Invert(restLower) * instance.World[2]));
            var want = new Vector3(2, 0, 0) + (float)slide * new Vector3(-0.6f, 0, 0.8f);
            Assert.True(Vector3.Distance(tip, want) < 1e-3f, $"slide {slide}: chain end {tip}, target {want}");
            // The links keep their lengths (rigid nodes) and the elbow stays above the target line, as modelled.
            var elbowNow = Body(Vector3.Transform(Frames.BodyToModel(elbow.X, elbow.Y, elbow.Z), Matrix.Invert(Hinge(elbow, Vector3.UnitY)) * instance.World[2]));
            Assert.True(elbowNow.Z < want.Z * elbowNow.X / want.X, $"slide {slide}: elbow {elbowNow} flipped below the target line");
        }
    }

    [Fact]
    public void VisibleBindingHidesTheSubtree()
    {
        var data = Nodes(("sharklet", -1, Matrix.Identity), ("lens", 0, Matrix.Identity), ("fence", -1, Matrix.Identity));
        var instance = new ModelInstance(data);
        var bus = Bus("options.sharklet");
        var doc = new AnimationDocument
        {
            Bindings =
            [
                new AnimationBinding { Node = "sharklet", Visible = new VisibleBehaviour { Var = "options.sharklet", Min = 0.5 } },
                new AnimationBinding { Node = "fence", Visible = new VisibleBehaviour { Var = "options.sharklet", Max = 0.5 } },
            ],
        };
        var animator = new PackageAnimator(instance, doc, bus);
        animator.Apply(0);
        instance.UpdateTransforms();
        Assert.False(instance.IsDrawn(0));
        Assert.False(instance.IsDrawn(1));   // the child follows its parent
        Assert.True(instance.IsDrawn(2));
        bus["options.sharklet"] = 1;
        animator.Apply(0);
        instance.UpdateTransforms();
        Assert.True(instance.IsDrawn(0) && instance.IsDrawn(1));
        Assert.False(instance.IsDrawn(2));
    }

    /// <summary>
    /// The flight deck and its far LOD hand over at one distance (E1 phase 2: hiding the deck beyond 25 m left the
    /// windows see-through from every exterior view): at any camera distance exactly one of them is drawn, out to the far
    /// LOD's own limit.
    /// </summary>
    [Fact]
    public void FarLodTakesOverWhereTheDetailedPartStops()
    {
        var box = new BoundingBox(new Vector3(-1, 0, 0), new Vector3(1, 2, 3));
        var data = Nodes(("deck", -1, Matrix.Identity), ("deck_far", -1, Matrix.Identity));
        data = new ModelData
        {
            Nodes = data.Nodes, Meshes = [], Materials = [], Skins = [], TraversalOrder = data.TraversalOrder,
            Bounds = box, OpaqueDraws = [], TransparentDraws = [],
            Parts =
            [
                new ModelPart { Id = "deck", FirstNode = 0, NodeCount = 1, CameraWithin = 25, RestBounds = box },
                new ModelPart { Id = "deck_far", FirstNode = 1, NodeCount = 1, CameraWithin = 400, CameraBeyond = 25, RestBounds = box },
            ],
        };
        var instance = new ModelInstance(data);
        foreach (float d in new[] { 0f, 10f, 24.9f, 25f, 25.1f, 60f, 150f, 399f, 401f })
        {
            instance.UpdatePartVisibility(new Vector3(1 + d, 1, 1));
            bool near = instance.IsPartVisible(0), far = instance.IsPartVisible(1);
            if (d <= 400)
                Assert.True(near ^ far, $"{d} m: deck {near}, far LOD {far}");
            else
                Assert.False(near || far);
            Assert.Equal(d <= 25, near);
        }
    }

    [Fact]
    public void BlockCompressionKeepsDarkGreysGrey()
    {
        // Flat and nearly flat dark greys (the A320 flight-deck floor, R-FIX item 8): plain 5:6:5 rounding tints them (R and
        // B step by 8 levels, G by 4); the encoder must keep every grey within a level and without a hue.
        for (int v = 0; v < 256; v++)
        {
            var rgba = new byte[16 * 4];
            for (int i = 0; i < 16; i++)
            {
                byte g = (byte)Math.Clamp(v + (i % 3) - 1, 0, 255);   // a little noise around v
                rgba[4 * i] = rgba[4 * i + 1] = rgba[4 * i + 2] = g;
                rgba[4 * i + 3] = 255;
            }
            var back = BlockCompressor.Decode(BlockCompressor.Encode(new MipLevel(4, 4, rgba), false), 4, 4, false);
            for (int i = 0; i < 16; i++)
            {
                int r = back[4 * i], g = back[4 * i + 1], b = back[4 * i + 2];
                Assert.True(Math.Abs(r - rgba[4 * i]) <= 3 && Math.Abs(g - rgba[4 * i + 1]) <= 3 && Math.Abs(b - rgba[4 * i + 2]) <= 3,
                    $"grey {v}: texel {i} decodes to ({r}, {g}, {b})");
                Assert.True(Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= 3, $"grey {v}: hue ({r}, {g}, {b})");
            }
        }
    }

    [Fact]
    public void BlockCompressionKeepsColourAndAlpha()
    {
        // A smooth colour gradient with a soft alpha ramp and a hard edge: BC1/BC3 must stay within a few levels.
        const int size = 64;
        var rgba = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                int o = (y * size + x) * 4;
                rgba[o] = (byte)(x * 4);
                rgba[o + 1] = (byte)(y * 4);
                rgba[o + 2] = (byte)(x < 32 ? 40 : 200);
                rgba[o + 3] = (byte)((x + y) * 2);
            }
        }
        var level = new MipLevel(size, size, rgba);
        foreach (bool alpha in new[] { false, true })
        {
            var blocks = BlockCompressor.Encode(level, alpha);
            Assert.Equal((size / 4) * (size / 4) * (alpha ? 16 : 8), blocks.Length);
            var back = BlockCompressor.Decode(blocks, size, size, alpha);
            double colourError = 0, alphaError = 0;
            for (int i = 0; i < size * size; i++)
            {
                for (int c = 0; c < 3; c++)
                    colourError += Math.Pow(back[4 * i + c] - rgba[4 * i + c], 2);
                if (alpha)
                    alphaError += Math.Pow(back[4 * i + 3] - rgba[4 * i + 3], 2);
            }
            double colourRmse = Math.Sqrt(colourError / (3.0 * size * size));
            double alphaRmse = Math.Sqrt(alphaError / (size * size));
            Assert.True(colourRmse < 4.0, $"BC{(alpha ? 3 : 1)} colour RMSE {colourRmse:0.00} levels");
            Assert.True(alphaRmse < 2.0, $"BC3 alpha RMSE {alphaRmse:0.00} levels");
        }
    }
}
