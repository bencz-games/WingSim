using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using WingSim.Engine.Graphics.Models;

namespace WingSim.Engine.Graphics;

/// <summary>Which output the opaque draw calls of <see cref="ModelRenderer"/> produce.</summary>
public enum ModelPass
{
    /// <summary>Lit HDR colour + linear depth (the scene).</summary>
    Shaded,

    /// <summary>Half-resolution view depth + normal for GTAO (Lighting.fxh, MakePrepassOutput).</summary>
    DepthPrepass,
}

/// <summary>The kinds of model draw call <see cref="ModelRenderer.DrawCalls"/> counts (the draw-call budgets of research 14).</summary>
public enum ModelDrawKind
{
    /// <summary>Lit opaque and alpha-tested primitives.</summary>
    Opaque,

    /// <summary>The GTAO depth/normal pre-pass.</summary>
    Prepass,

    /// <summary>Premultiplied glass.</summary>
    Transparent,

    /// <summary>Sun shadow-map casters (every cascade).</summary>
    Shadow,

    /// <summary>TAA motion vectors.</summary>
    Motion,
}

/// <summary>
/// Draws posed models with <c>Model.fx</c> into the HDR scene: opaque primitives (colour + linear depth
/// targets bound), premultiplied glass (depth read, linear depth preserved), and for the lighting passes
/// the sun shadow casters and the AO depth pre-pass (<see cref="Pass"/>). Effect parameters are cached once; models draw from their material-sorted draw lists so consecutive
/// primitives share textures and states, and nothing is allocated per frame.
/// </summary>
public sealed class ModelRenderer : IDisposable
{
    private const int MaxBones = 32;

    /// <summary>Palette length of a batched part (Model.fx MaxBatchNodes); a part with more nodes is drawn per node.</summary>
    public const int MaxBatchNodes = 1024;

    /// <summary>Sampler registers of the material textures (Material.fxh: s0..s5).</summary>
    private const int MaterialSamplerSlots = 6;

    /// <summary>Premultiplied "over": the glass reflection is not attenuated by its own coverage.</summary>
    private static readonly BlendState GlassBlend = KeepLinearDepth(new BlendState
    {
        Name = "Glass",
        IndependentBlendEnable = true,
        ColorSourceBlend = Blend.One,
        ColorDestinationBlend = Blend.InverseSourceAlpha,
        AlphaSourceBlend = Blend.One,
        AlphaDestinationBlend = Blend.InverseSourceAlpha,
    });

    /// <summary>
    /// Glass is depth-tested, so it draws with the colour + linear-depth MRT and the scene's depth buffer still bound
    /// (one render pass, no target switch). Its pixel shader only writes COLOR0; target 1 blends Zero/One so the
    /// linear depth is left untouched (the same as a write mask of none, which the fork's independent blend also
    /// offers).
    /// </summary>
    private static BlendState KeepLinearDepth(BlendState state)
    {
        state[1].ColorSourceBlend = state[1].AlphaSourceBlend = Blend.Zero;
        state[1].ColorDestinationBlend = state[1].AlphaDestinationBlend = Blend.One;
        return state;
    }

    private readonly GraphicsDevice _device;
    private readonly Effect _effect;
    private readonly SceneUniforms _uniforms;
    private readonly EffectParameter? _iblMap, _iblParams;
    private Lighting.LightingState? _lighting;
    private readonly EffectTechnique _flat, _static, _skinned, _glassStatic, _glassSkinned;
    private readonly EffectTechnique _casterStatic, _casterSkinned, _prepassFlat, _prepassStatic, _prepassSkinned;
    private readonly EffectTechnique _motionStatic, _motionSkinned;
    private readonly EffectTechnique? _batched, _glassBatched, _prepassBatched, _casterBatched, _motionBatched;
    private readonly EffectParameter? _nodePalette;
    private readonly Vector4[] _paletteData = new Vector4[3 * MaxBatchNodes * 2];   // row 0 this frame, row 1 previous
    private readonly Dictionary<(ModelInstance Instance, int Part), (Texture2D Texture, int Version)> _palettes = [];
    private readonly Vector4[] _lampValues = new Vector4[Cockpit.CockpitLamps.MaxLamps];
    private readonly Texture2D _lampTexture;
    private bool _lampsDirty = true;
    private readonly EffectParameter? _prevWorld, _prevViewProj, _clipJitter, _auxMap, _interiorPart, _cabinSh, _cabinFrame;
    private readonly Vector4[] _cabinFrameValues = new Vector4[3];
    private readonly Vector4[] _cabinShValues = new Vector4[3];
    private Vector3 _sunDirection = Vector3.UnitY;   // render space, this frame (BeginFrame)
    private CabinVisibility? _uploadedCabin;   // the cabin map in the lamp texture's rows 1…
    private bool _cabinShown = true;           // CabinSh holds a cabin's values (else NoCabin)
    private static readonly Vector4[] NoCabin = new Vector4[3];
    private float _interior = -1f;   // InteriorPart as last set (−1 unknown), so a draw dirties the constants only on a change
    private readonly EffectParameter? _shadowViewProj;
    private readonly EffectParameter? _world, _viewProj, _bones;
    private readonly Matrix[] _palette = new Matrix[MaxBones];
    // The motion pass reads Bones and PreviousBones (two palettes); the UV transforms are two arrays.
    private readonly EffectParameter? _previousBones, _uvU, _uvV;
    private readonly Matrix[] _previousPalette = new Matrix[MaxBones];
    // Written whole after the six slots are bound: MonoGame uploads an array parameter only when the array itself is
    // set (EffectParameter.Elements[i].SetValue leaves the parent's state key untouched, so the cbuffer never sees it).
    private readonly Vector4[] _uvUValues = new Vector4[MaterialSamplerSlots], _uvVValues = new Vector4[MaterialSamplerSlots];

    // ---- Material inputs (Material.fxh) ----
    private readonly EffectParameter? _baseColor, _metallic, _roughness, _emissive, _normalScale, _occlusionStrength;
    private readonly EffectParameter? _alphaCutoff, _doubleSided, _occlusionInMr, _parallax, _clearCoat;
    private readonly EffectParameter? _baseColorMap, _metallicRoughnessMap, _normalMap, _occlusionMap, _emissiveMap, _heightMap;
    private readonly Texture2D _white, _flatNormal;
    private readonly SamplerState[] _samplers = new SamplerState[MaterialSamplerSlots];
    private ModelMaterial? _material;
    private bool _emissiveAdded; // the Emissive parameter holds a lens glow, not _material's own value
    private readonly int[] _drawCalls = new int[6]; // by ModelDrawKind; the last slot collects the loose primitives
    private ModelDrawKind _drawKind;
    private const ModelDrawKind LoosePrimitive = (ModelDrawKind)5; // DrawPrimitive*: furniture, charts, not a model instance

    public ModelRenderer(GraphicsDevice device, Effect modelEffect)
    {
        _device = device;
        _effect = modelEffect;
        _uniforms = new SceneUniforms(modelEffect);
        _iblMap = modelEffect.Parameters["IblSpecularMap"];
        _iblParams = modelEffect.Parameters["IblParams"];
        _flat = modelEffect.Techniques["Flat"];
        _static = modelEffect.Techniques["Static"];
        _skinned = modelEffect.Techniques["Skinned"];
        _glassStatic = modelEffect.Techniques["GlassStatic"];
        _glassSkinned = modelEffect.Techniques["GlassSkinned"];
        _casterStatic = modelEffect.Techniques["ShadowCasterStatic"];
        _casterSkinned = modelEffect.Techniques["ShadowCasterSkinned"];
        _prepassFlat = modelEffect.Techniques["PrepassFlat"];
        _prepassStatic = modelEffect.Techniques["PrepassStatic"];
        _prepassSkinned = modelEffect.Techniques["PrepassSkinned"];
        _motionStatic = modelEffect.Techniques["MotionStatic"];
        _motionSkinned = modelEffect.Techniques["MotionSkinned"];
        _batched = modelEffect.Techniques["Batched"];
        _glassBatched = modelEffect.Techniques["GlassBatched"];
        _prepassBatched = modelEffect.Techniques["PrepassBatched"];
        _casterBatched = modelEffect.Techniques["ShadowCasterBatched"];
        _motionBatched = modelEffect.Techniques["MotionBatched"];
        var p = modelEffect.Parameters;
        _shadowViewProj = p["ShadowViewProj"];
        _world = p["World"];
        _viewProj = p["ViewProj"];
        _bones = p["Bones"];
        _prevWorld = p["PrevWorld"];
        _prevViewProj = p["PrevViewProj"];
        _clipJitter = p["ClipJitter"];
        _interiorPart = p["InteriorPart"];
        _cabinSh = p["CabinSh"];
        _cabinFrame = p["CabinFrame"];
        _auxMap = p["AuxMap"];
        _baseColor = p["BaseColor"];
        _metallic = p["Metallic"];
        _roughness = p["Roughness"];
        _emissive = p["Emissive"];
        _normalScale = p["NormalScale"];
        _occlusionStrength = p["OcclusionStrength"];
        _alphaCutoff = p["AlphaCutoff"];
        _doubleSided = p["DoubleSided"];
        _occlusionInMr = p["OcclusionInMr"];
        _parallax = p["Parallax"];
        _clearCoat = p["ClearCoat"];
        _heightMap = p["HeightMap"];
        _previousBones = p["PreviousBones"];
        _uvU = p["UvU"];
        _uvV = p["UvV"];
        _nodePalette = p["NodePalette"];
        _baseColorMap = p["BaseColorMap"];
        _metallicRoughnessMap = p["MetallicRoughnessMap"];
        _normalMap = p["NormalMap"];
        _occlusionMap = p["OcclusionMap"];
        _emissiveMap = p["EmissiveMap"];

        // Neutral 1×1 textures for empty slots: white (factors pass through) and a flat normal whose
        // alpha (normal variance) is zero.
        _white = new Texture2D(device, 1, 1, false, SurfaceFormat.Color) { Name = "Material white" };
        _white.SetData([Color.White]);
        _flatNormal = new Texture2D(device, 1, 1, false, SurfaceFormat.Color) { Name = "Material flat normal" };
        _flatNormal.SetData([new Color(128, 128, 255, 0)]);
        // Row 0: the cockpit lamps; rows 1 to CabinVisibility.MapSize: the own aircraft's cabin map (Model.fx, AuxMap).
        _lampTexture = new Texture2D(device, Cockpit.CockpitLamps.MaxLamps, 1 + CabinVisibility.MapSize, false, SurfaceFormat.Vector4) { Name = "Cockpit lamps and cabin" };
        _lampTexture.SetData(0, new Rectangle(0, 0, Cockpit.CockpitLamps.MaxLamps, 1), _lampValues, 0, _lampValues.Length);
        // Depth-only passes can draw before any material was bound (shadow maps come first in the frame).
        Array.Fill(_samplers, MaterialSamplers.Default);
    }

    public void Dispose()
    {
        _white.Dispose();
        _flatNormal.Dispose();
        _lampTexture.Dispose();
        foreach (var (texture, _) in _palettes.Values)
            texture.Dispose();
        _palettes.Clear();
    }

    /// <summary>Releases the batch palettes of an instance that is no longer drawn (an aircraft unloaded).</summary>
    public void Forget(ModelInstance instance)
    {
        foreach (var key in _palettes.Keys.Where(k => ReferenceEquals(k.Instance, instance)).ToList())
        {
            _palettes[key].Texture.Dispose();
            _palettes.Remove(key);
        }
    }

    /// <summary>
    /// Output of <see cref="DrawOpaque"/> and <see cref="DrawPrimitive"/>: the lit scene, or the AO depth
    /// pre-pass (so a scene can run its ordinary opaque draw list for both).
    /// </summary>
    public ModelPass Pass { get; set; } = ModelPass.Shaded;

    /// <summary>
    /// Model-instance draw calls issued since <see cref="ResetDrawCalls"/>, by kind (loose primitives drawn through
    /// <see cref="DrawPrimitive"/> are not counted): the capture report divides them by the counted
    /// frames to check the draw-call budgets (research 14 E1: cockpit view, exterior at 50 m).
    /// </summary>
    public int DrawCalls(ModelDrawKind kind) => _drawCalls[(int)kind];

    /// <summary>Zeroes the <see cref="DrawCalls"/> counters.</summary>
    public void ResetDrawCalls() => Array.Clear(_drawCalls);

    /// <summary>Uploads per-frame constants (camera, lights, sky tables, exposure, shadows, IBL, AO).</summary>
    public void BeginFrame(RenderContext ctx)
    {
        _viewProj?.SetValue(ctx.ViewProjection);
        _sunDirection = ctx.SunDirection;
        _uniforms.Apply(ctx);
        _lighting = ctx.Lighting;
        _material = null; // other effects may have rebound textures and samplers since the last frame
        if (_lampsDirty)
        {
            _lampTexture.SetData(0, new Rectangle(0, 0, Cockpit.CockpitLamps.MaxLamps, 1), _lampValues, 0, _lampValues.Length);
            _lampsDirty = false;
        }
        // AuxMap is read by every lit pixel shader (lamps of light ID > 0); it holds the scene depth only inside the
        // motion pass, which restores it.
        _auxMap?.SetValue(_lampTexture);
    }

    /// <summary>
    /// Cockpit lamp states by light ID for this frame (<see cref="Cockpit.CockpitLamps"/>): rgb luminance at full white,
    /// cd/m²; a &gt; 0.5 while the lamp shows. Uploaded with the next <see cref="BeginFrame"/>.
    /// </summary>
    public void SetLamps(ReadOnlySpan<Vector4> lamps)
    {
        int n = Math.Min(lamps.Length, _lampValues.Length);
        if (lamps[..n].SequenceEqual(_lampValues.AsSpan(0, n)))
            return;
        lamps[..n].CopyTo(_lampValues);
        _lampsDirty = true;
    }

    /// <summary>
    /// The aircraft (a <see cref="ModelInstance"/>, whose bounding sphere the IBL probe is centred on) reflects the
    /// specular atlas with the night's local light layer (<see cref="Lighting.LightingState.IblSpecularLocal"/>); buildings and
    /// furniture keep the sky-only atlas, for the probe is not where they are.
    /// </summary>
    private void UseLocalEnvironment(bool local)
    {
        if (_lighting is not { IblSpecularLocal: { } localAtlas } state)
            return;
        _iblMap?.SetValue(local ? localAtlas : state.IblSpecular);
        _iblParams?.SetValue(local ? state.IblParamsLocal : state.IblParams);
    }

    /// <summary>
    /// The cabin map and frame of <paramref name="instance"/> for its interior parts (Model.fx, CABIN_VISIBILITY): the map
    /// goes into the lamp texture's rows once per cabin, the render → model rotation every draw of the instance.
    /// </summary>
    private void ApplyCabin(ModelInstance instance, Matrix modelToRender)
    {
        if (instance.Cabin is not { } cabin)
        {
            // No cabin map: the mean visibility 0 tells the glass seen from behind to keep the outdoors' light.
            if (_cabinShown)
            {
                _cabinSh?.SetValue(NoCabin);
                _cabinShown = false;
            }
            return;
        }
        _cabinShown = true;
        if (!ReferenceEquals(cabin, _uploadedCabin))
        {
            _lampTexture.SetData(0, new Rectangle(0, 1, CabinVisibility.MapSize, CabinVisibility.MapSize), cabin.Map, 0, cabin.Map.Length);
            _uploadedCabin = cabin;
        }
        // Rows of the model → render rotation: a render-space direction's model components are its dot products with them.
        var x = Vector3.Normalize(new Vector3(modelToRender.M11, modelToRender.M12, modelToRender.M13));
        var y = Vector3.Normalize(new Vector3(modelToRender.M21, modelToRender.M22, modelToRender.M23));
        var z = Vector3.Normalize(new Vector3(modelToRender.M31, modelToRender.M32, modelToRender.M33));
        // The cabin's SH, and how much of the sun's direction is windows (the sunlight that enters, Shading.hlsli).
        cabin.Sh.CopyTo(_cabinShValues, 0);
        var sunModel = new Vector3(Vector3.Dot(x, _sunDirection), Vector3.Dot(y, _sunDirection), Vector3.Dot(z, _sunDirection));
        _cabinShValues[2].Z = cabin.Lookup(Vector3.Normalize(sunModel), 2);
        _cabinSh?.SetValue(_cabinShValues);
        _cabinFrameValues[0] = new Vector4(x, 0f);
        _cabinFrameValues[1] = new Vector4(y, 0f);
        _cabinFrameValues[2] = new Vector4(z, 0f);
        _cabinFrame?.SetValue(_cabinFrameValues);
    }

    /// <summary>Opaque and alpha-tested primitives of <paramref name="instance"/> (model → camera-relative render space).</summary>
    public void DrawOpaque(ModelInstance instance, Matrix modelToRender)
    {
        ApplyCabin(instance, modelToRender);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _drawKind = Pass == ModelPass.Shaded ? ModelDrawKind.Opaque : ModelDrawKind.Prepass;
        UseLocalEnvironment(true);
        DrawList(instance, instance.Data.OpaqueDraws, modelToRender, transparent: false);
        DrawBatches(instance, instance.Data.OpaqueBatches, modelToRender, transparent: false);
        UseLocalEnvironment(false);
    }

    /// <summary>Glass and other blended primitives, premultiplied, depth-tested without writes.</summary>
    public void DrawTransparent(ModelInstance instance, Matrix modelToRender)
    {
        ApplyCabin(instance, modelToRender);
        _device.BlendState = GlassBlend;
        _device.DepthStencilState = DepthStencilState.DepthRead;
        _drawKind = ModelDrawKind.Transparent;
        UseLocalEnvironment(true);
        DrawList(instance, instance.Data.TransparentDraws, modelToRender, transparent: true);
        DrawBatches(instance, instance.Data.TransparentBatches, modelToRender, transparent: true);
        UseLocalEnvironment(false);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    /// <summary>
    /// Opaque primitives into a sun shadow map: light-space depth through <paramref name="lightViewProjection"/>
    /// (camera-relative render space → light clip). Both faces are rasterised: thin parts (winglets,
    /// flaps, gear doors) are often single sheets, and the normal-offset bias handles the acne. Blended
    /// primitives cast no shadow; alpha-tested ones cast their cut-out. Without <paramref name="interior"/> the parts
    /// inside the pressure hull (<see cref="ModelPart.Interior"/>) are left out: a local light's map sees the hull from
    /// outside, and the flight deck's thousands of parts would double the cost of a lamp's map for nothing.
    /// </summary>
    public void DrawShadowCaster(ModelInstance instance, Matrix modelToRender, Matrix lightViewProjection, bool interior = true)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        _shadowViewProj?.SetValue(lightViewProjection);
        _drawKind = ModelDrawKind.Shadow;
        BeginDepthOnly();
        var data = instance.Data;
        var world = instance.World;
        var draws = data.OpaqueDraws;
        int uploadedSkin = -1;
        for (int k = 0; k < draws.Length; k++)
        {
            var (n, prim) = draws[k];
            if (!instance.IsDrawn(n) || (!interior && IsInteriorNode(data, n)))
                continue;
            var node = data.Nodes[n];
            bool skinned = node.Skin >= 0;
            if (skinned)
            {
                if (node.Skin != uploadedSkin)
                {
                    UploadPalette(instance, node.Skin);
                    uploadedSkin = node.Skin;
                }
                _world?.SetValue(modelToRender);
            }
            else
            {
                _world?.SetValue(world[n] * modelToRender);
            }
            SetDepthOnlyMaterial(data.Materials[prim.Material]);
            _effect.CurrentTechnique = prim.Skinned && skinned ? _casterSkinned : _casterStatic;
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
        if (_casterBatched is null)
            return;
        _world?.SetValue(modelToRender);
        foreach (var b in data.OpaqueBatches)
        {
            if ((!interior && data.Parts[b.Part].Interior) || !PrepareBatch(instance, b))
                continue;
            SetDepthOnlyMaterial(data.Materials[b.Material]);
            _effect.CurrentTechnique = _casterBatched;
            Draw(b.Vertices, b.Indices, b.PrimitiveCount);
        }
    }

    /// <summary>
    /// Screen motion of <paramref name="instance"/> for TAA (opaque primitives only), with the motion
    /// target bound (<see cref="Post.HdrTargets.BeginMotionVectors"/>); fragments behind
    /// <paramref name="sceneDepth"/> (the scene's linear depth) are rejected. <paramref name="previousModelToRender"/>
    /// is last frame's model → camera-relative transform, relative to last frame's camera; together with
    /// <see cref="ModelInstance.PreviousWorld"/>, the previous skin palettes and
    /// <see cref="RenderContext.PreviousViewProjection"/> it gives each vertex's previous clip position.
    /// </summary>
    public void DrawMotionVectors(ModelInstance instance, Matrix modelToRender, Matrix previousModelToRender, RenderContext ctx, Texture2D sceneDepth)
    {
        ArgumentNullException.ThrowIfNull(instance);
        ArgumentNullException.ThrowIfNull(ctx);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _prevViewProj?.SetValue(ctx.PreviousViewProjection);
        _clipJitter?.SetValue(ctx.Jitter);
        _auxMap?.SetValue(sceneDepth);
        _drawKind = ModelDrawKind.Motion;
        BeginDepthOnly();
        // Glass writes no motion: what a pixel of a window shows is mostly the scene behind it, and the window's own motion
        // (none, seen from the flight deck) made TAA hold the landscape still and smear it through the windscreen as the
        // aircraft moved (owner's report, 2026-10-15).
        DrawMotionList(instance, instance.Data.OpaqueDraws, modelToRender, previousModelToRender);
        DrawMotionBatches(instance, modelToRender, previousModelToRender);
        _auxMap?.SetValue(_lampTexture);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
    }

    private void DrawMotionList(ModelInstance instance, ModelDrawItem[] draws, Matrix modelToRender, Matrix previousModelToRender)
    {
        var data = instance.Data;
        var world = instance.World;
        var previousWorld = instance.PreviousWorld;
        int uploadedSkin = -1;
        int cullNone = -1;
        for (int k = 0; k < draws.Length; k++)
        {
            var (n, prim) = draws[k];
            if (!instance.IsDrawn(n))
                continue;
            var node = data.Nodes[n];
            bool skinned = node.Skin >= 0;
            if (skinned)
            {
                if (node.Skin != uploadedSkin)
                {
                    UploadMotionPalettes(instance, node.Skin);
                    uploadedSkin = node.Skin;
                }
                _world?.SetValue(modelToRender);
                _prevWorld?.SetValue(previousModelToRender);
            }
            else
            {
                _world?.SetValue(world[n] * modelToRender);
                _prevWorld?.SetValue(previousWorld[n] * previousModelToRender);
            }
            var material = data.Materials[prim.Material];
            SetDepthOnlyMaterial(material);
            int wantCullNone = material.DoubleSided ? 1 : 0;
            if (cullNone != wantCullNone)
            {
                _device.RasterizerState = wantCullNone == 1 ? RasterizerState.CullNone : RasterizerState.CullClockwise;
                cullNone = wantCullNone;
            }
            _effect.CurrentTechnique = prim.Skinned && skinned ? _motionSkinned : _motionStatic;
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
    }

    /// <summary>This frame's and the previous frame's skin palettes (Model.fx, Bones and PreviousBones).</summary>
    private void UploadMotionPalettes(ModelInstance instance, int skin)
    {
        if (_previousBones is not null)
        {
            UploadPalette(instance, skin);
            var previous = instance.PreviousSkinPalette(skin);
            previous[..Math.Min(previous.Length, MaxBones)].CopyTo(_previousPalette);
            _previousBones.SetValue(_previousPalette);
        }
    }

    /// <summary>
    /// Draws a single opaque, untextured primitive set (ground, debug meshes: <see cref="VertexPositionNormalPacked"/>)
    /// with an explicit material.
    /// </summary>
    public void DrawPrimitive(VertexBuffer vertices, IndexBuffer indices, int primitiveCount, Matrix world, ModelMaterial material)
    {
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = RasterizerState.CullNone;
        _drawKind = LoosePrimitive;
        _effect.CurrentTechnique = Pass == ModelPass.DepthPrepass ? _prepassFlat : _flat;
        _world?.SetValue(world);
        if (!ReferenceEquals(material, _material))
            SetMaterial(material);
        Draw(vertices, indices, primitiveCount);
    }

    /// <summary>
    /// Draws an opaque, textured primitive set built at run time (<see cref="VertexModel"/>: airport buildings) with
    /// an explicit material, through the Static technique (or its depth pre-pass).
    /// </summary>
    public void DrawPrimitiveTextured(VertexBuffer vertices, IndexBuffer indices, int primitiveCount, Matrix world, ModelMaterial material) =>
        DrawPrimitiveTextured(vertices, indices, 0, primitiveCount, world, material);

    /// <summary>
    /// <see cref="DrawPrimitiveTextured(VertexBuffer, IndexBuffer, int, Matrix, ModelMaterial)"/> of a range of the
    /// index buffer (batched airport furniture draws only the cells in view).
    /// </summary>
    public void DrawPrimitiveTextured(VertexBuffer vertices, IndexBuffer indices, int startIndex, int primitiveCount, Matrix world, ModelMaterial material)
    {
        ArgumentNullException.ThrowIfNull(material);
        _device.BlendState = BlendState.Opaque;
        _device.DepthStencilState = DepthStencilState.Default;
        _device.RasterizerState = material.DoubleSided ? RasterizerState.CullNone : RasterizerState.CullClockwise;
        _drawKind = LoosePrimitive;
        _world?.SetValue(world);
        if (Pass == ModelPass.DepthPrepass)
        {
            _effect.CurrentTechnique = _prepassStatic;
            SetDepthOnlyMaterial(material);
        }
        else
        {
            _effect.CurrentTechnique = _static;
            if (!ReferenceEquals(material, _material))
                SetMaterial(material);
        }
        Draw(vertices, indices, primitiveCount, startIndex);
    }

    private void DrawList(ModelInstance instance, ModelDrawItem[] draws, Matrix modelToRender, bool transparent)
    {
        var data = instance.Data;
        var world = instance.World;
        int uploadedSkin = -1;
        int cullNone = -1; // unknown
        bool depthOnly = !transparent && Pass == ModelPass.DepthPrepass;
        if (depthOnly)
            BeginDepthOnly();
        EmissiveAddition[] additions = depthOnly ? [] : instance.EmissiveAdditions;
        for (int k = 0; k < draws.Length; k++)
        {
            var (n, prim) = draws[k];
            if (!instance.IsDrawn(n))
                continue;
            var node = data.Nodes[n];
            bool skinned = node.Skin >= 0;
            if (skinned)
            {
                if (node.Skin != uploadedSkin)
                {
                    UploadPalette(instance, node.Skin);
                    uploadedSkin = node.Skin;
                }
                _world?.SetValue(modelToRender);       // skinned vertices are already in model space
            }
            else
            {
                _world?.SetValue(world[n] * modelToRender);
            }

            var material = data.Materials[prim.Material];
            if (depthOnly)
                SetDepthOnlyMaterial(material);
            else if (!ReferenceEquals(material, _material))
                SetMaterial(material);
            if (additions.Length > 0)
                ApplyEmissiveAddition(additions, n, prim.Material, material);
            if (!depthOnly)
                SetInterior(IsInteriorNode(data, n), instance.Cabin is not null);
            // glTF front faces are counter-clockwise; MonoGame/XNA treats clockwise as front, so cull
            // clockwise. Double-sided materials and glass (single-sided sheets seen from both sides) draw both.
            int wantCullNone = transparent || material.DoubleSided ? 1 : 0;
            if (cullNone != wantCullNone)
            {
                _device.RasterizerState = wantCullNone == 1 ? RasterizerState.CullNone : RasterizerState.CullClockwise;
                cullNone = wantCullNone;
            }
            bool skin = prim.Skinned && skinned;
            _effect.CurrentTechnique = transparent ? (skin ? _glassSkinned : _glassStatic)
                : Pass == ModelPass.DepthPrepass ? (skin ? _prepassSkinned : _prepassStatic)
                : (skin ? _skinned : _static);
            Draw(prim.Vertices, prim.Indices, prim.PrimitiveCount);
        }
    }

    // Whether node n belongs to an interior part (a model has a handful of parts).
    private static bool IsInteriorNode(ModelData data, int n)
    {
        foreach (var part in data.Parts)
        {
            if (n >= part.FirstNode && n < part.FirstNode + part.NodeCount)
                return part.Interior;
        }
        return false;
    }

    // InteriorPart for the next draws (Model.fx: 0 outside the hull; 1 inside, only the local lights with a shadow map;
    // 2 inside with the instance's cabin map for the environment light), set only on a change.
    private void SetInterior(bool interior, bool cabin)
    {
        float value = !interior ? 0f : cabin ? 2f : 1f;
        if (value == _interior)
            return;
        _interiorPart?.SetValue(value);
        _interior = value;
    }

    /// <summary>
    /// Lens glow: adds the luminance of a lit lamp to this primitive's emissive (or replaces the authored
    /// glow of a light-keyed lens), and restores the material's own value on the next primitive that
    /// shares the (cached) material.
    /// </summary>
    private void ApplyEmissiveAddition(EmissiveAddition[] additions, int node, int materialIndex, ModelMaterial material)
    {
        var extra = Vector3.Zero;
        bool match = false, replace = false;
        for (int i = 0; i < additions.Length; i++)
        {
            ref readonly var a = ref additions[i];
            if ((a.Node == node || a.Node < 0) && a.Material == materialIndex)
            {
                extra += a.Luminance;
                match = true;
                replace |= a.Replace;
            }
        }
        if (match && (replace || extra != Vector3.Zero))
        {
            _emissive?.SetValue(replace ? extra : material.Emissive + extra);
            _emissiveAdded = true;
        }
        else if (_emissiveAdded)
        {
            _emissive?.SetValue(material.Emissive);
            _emissiveAdded = false;
        }
    }

    /// <summary>
    /// Depth-only passes (shadow casters, AO pre-pass) need a material only for alpha-tested cut-outs:
    /// every other primitive draws with the alpha test off and no texture rebinding, which keeps their
    /// CPU cost per draw call low. <see cref="_material"/> = null forces a full bind on the next lit draw.
    /// </summary>
    private void BeginDepthOnly()
    {
        _alphaCutoff?.SetValue(-1f);
        _material = null;
    }

    private void SetDepthOnlyMaterial(ModelMaterial m)
    {
        if (m.AlphaMode == MaterialAlphaMode.Mask)
        {
            if (!ReferenceEquals(m, _material))
                SetMaterial(m);
        }
        else if (_material is not null)
        {
            BeginDepthOnly();
        }
    }

    /// <summary>Motion vectors of the batched primitives (this frame's and the previous frame's palettes).</summary>
    private void DrawMotionBatches(ModelInstance instance, Matrix modelToRender, Matrix previousModelToRender)
    {
        if (_motionBatched is null)
            return;
        _world?.SetValue(modelToRender);
        _prevWorld?.SetValue(previousModelToRender);
        var data = instance.Data;
        foreach (var b in data.OpaqueBatches)
        {
            if (!PrepareBatch(instance, b))
                continue;
            var material = data.Materials[b.Material];
            SetDepthOnlyMaterial(material);
            _device.RasterizerState = material.AlphaBlend || material.DoubleSided ? RasterizerState.CullNone : RasterizerState.CullClockwise;
            _effect.CurrentTechnique = _motionBatched;
            Draw(b.Vertices, b.Indices, b.PrimitiveCount);
        }
    }

    /// <summary>
    /// Batched rigid primitives (<see cref="ModelBatch"/>): one draw per material and part, the part's node transforms
    /// in the palette (uploaded once per part). A hidden part is skipped; a hidden node has a zero transform.
    /// </summary>
    private void DrawBatches(ModelInstance instance, ModelBatch[] batches, Matrix modelToRender, bool transparent)
    {
        if (batches.Length == 0 || _batched is null || _glassBatched is null || _prepassBatched is null)
            return;
        var data = instance.Data;
        bool depthOnly = !transparent && Pass == ModelPass.DepthPrepass;
        if (depthOnly)
            BeginDepthOnly();
        _world?.SetValue(modelToRender);
        int cullNone = -1;
        foreach (var b in batches)
        {
            if (!PrepareBatch(instance, b))
                continue;
            var material = data.Materials[b.Material];
            if (depthOnly)
                SetDepthOnlyMaterial(material);
            else
            {
                if (!ReferenceEquals(material, _material))
                    SetMaterial(material);
                SetInterior(data.Parts[b.Part].Interior, instance.Cabin is not null);
            }
            int wantCullNone = transparent || material.DoubleSided ? 1 : 0;
            if (cullNone != wantCullNone)
            {
                _device.RasterizerState = wantCullNone == 1 ? RasterizerState.CullNone : RasterizerState.CullClockwise;
                cullNone = wantCullNone;
            }
            _effect.CurrentTechnique = transparent ? _glassBatched : depthOnly ? _prepassBatched : _batched;
            Draw(b.Vertices, b.Indices, b.PrimitiveCount);
        }
    }

    /// <summary>
    /// Binds the palette texture of the batch's part, rewriting it when the instance's pose changed since (once per part and
    /// frame: every pass of the frame shares it). False when the part is hidden or has more nodes than the palette holds.
    /// </summary>
    private bool PrepareBatch(ModelInstance instance, ModelBatch b)
    {
        if (!instance.IsPartVisible(b.Part) || b.NodeCount > MaxBatchNodes)
            return false;
        var key = (instance, b.Part);
        if (!_palettes.TryGetValue(key, out var entry))
        {
            entry = (new Texture2D(_device, 3 * MaxBatchNodes, 2, false, SurfaceFormat.Vector4) { Name = $"Batch palette {b.Part}" }, -1);
        }
        if (entry.Version != instance.PoseVersion)
        {
            var world = instance.World;
            var prevWorld = instance.PreviousWorld;
            int row = 3 * MaxBatchNodes;
            for (int i = 0; i < b.NodeCount; i++)
            {
                int n = b.FirstNode + i;
                bool drawn = instance.IsDrawn(n);
                WriteColumns(_paletteData, i, drawn ? world[n] : default);
                WriteColumns(_paletteData, row / 3 + i, drawn ? prevWorld[n] : default);
            }
            entry.Texture.SetData(_paletteData);
            entry.Version = instance.PoseVersion;
            _palettes[key] = entry;
        }
        _nodePalette?.SetValue(entry.Texture);
        return true;
    }

    /// <summary>The three affine columns of a row-vector matrix (x' = dot((x, y, z, 1), column 0)…).</summary>
    private static void WriteColumns(Vector4[] palette, int i, in Matrix m)
    {
        palette[3 * i] = new Vector4(m.M11, m.M21, m.M31, m.M41);
        palette[3 * i + 1] = new Vector4(m.M12, m.M22, m.M32, m.M42);
        palette[3 * i + 2] = new Vector4(m.M13, m.M23, m.M33, m.M43);
    }

    private void UploadPalette(ModelInstance instance, int skin)
    {
        var palette = instance.SkinPalette(skin);
        palette[..Math.Min(palette.Length, MaxBones)].CopyTo(_palette);
        _bones?.SetValue(_palette);
    }

    /// <summary>
    /// Applies the current technique and draws. The material samplers are set after <c>Apply</c>, which
    /// would otherwise restore the effect's own sampler states for those registers.
    /// </summary>
    private void Draw(VertexBuffer vertices, IndexBuffer indices, int primitiveCount, int startIndex = 0)
    {
        _device.SetVertexBuffer(vertices);
        _device.Indices = indices;
        var passes = _effect.CurrentTechnique.Passes;
        for (int p = 0; p < passes.Count; p++)
        {
            passes[p].Apply();
            for (int slot = 0; slot < MaterialSamplerSlots; slot++)
                _device.SamplerStates[slot] = _samplers[slot];
            _device.DrawIndexedPrimitives(PrimitiveType.TriangleList, 0, startIndex, primitiveCount);
            _drawCalls[(int)_drawKind]++;
        }
    }

    private void SetMaterial(ModelMaterial m)
    {
        _material = m;
        _emissiveAdded = false;
        _baseColor?.SetValue(m.BaseColor);
        _metallic?.SetValue(m.Metallic);
        _roughness?.SetValue(m.Roughness);
        _emissive?.SetValue(m.Emissive);
        _normalScale?.SetValue(m.NormalTexture is null ? 0f : m.NormalScale);
        _occlusionStrength?.SetValue(m.OcclusionTexture is null ? 0f : m.OcclusionStrength);
        _occlusionInMr?.SetValue(m.OcclusionInMetallicRoughness ? 1f : 0f);
        _alphaCutoff?.SetValue(m.AlphaMode == MaterialAlphaMode.Mask ? m.AlphaCutoff : -1f);
        _doubleSided?.SetValue(m.DoubleSided ? 1f : 0f);
        _clearCoat?.SetValue(new Vector2(m.ClearCoat, m.ClearCoatRoughness));
        var height = m.HeightTexture?.Texture;
        _parallax?.SetValue(height is null || m.ParallaxScale <= 0
            ? Vector4.Zero
            : new Vector4(m.ParallaxScale, m.ParallaxSteps, height.Width, height.Height));
        Bind(_baseColorMap, 0, m.BaseColorTexture, _white);
        Bind(_metallicRoughnessMap, 1, m.MetallicRoughnessTexture, _white);
        Bind(_normalMap, 2, m.NormalTexture, _flatNormal);
        Bind(_occlusionMap, 3, m.OcclusionTexture, _white);
        Bind(_emissiveMap, 4, m.EmissiveTexture, _white);
        Bind(_heightMap, 5, m.HeightTexture, _white);
        _uvU?.SetValue(_uvUValues);
        _uvV?.SetValue(_uvVValues);
    }

    /// <summary>Binds a slot's texture, its sampler (applied after the pass) and its UV set and transform.</summary>
    private void Bind(EffectParameter? parameter, int slot, MaterialTexture? texture, Texture2D fallback)
    {
        parameter?.SetValue(texture?.Texture ?? fallback);
        _samplers[slot] = texture?.Sampler ?? MaterialSamplers.Default;
        var u = texture?.TransformU ?? Vector3.UnitX;
        var v = texture?.TransformV ?? Vector3.UnitY;
        _uvUValues[slot] = new Vector4(u, texture?.TexCoord ?? 0);
        _uvVValues[slot] = new Vector4(v, 0f);
    }
}
