// Declarations of the scene lighting (Lighting/Shading.hlsli), uploaded by Engine/Graphics/Lighting/LightingUniforms
// through SceneUniforms: LIGHTING_CONSTANTS (and LOCAL_SHADOW_CONSTANTS where LOCAL_LIGHT_SHADOWS is defined) inside the
// pixel cbuffer after FRAME_CONSTANTS and SKY_CONSTANTS; LIGHTING_RESOURCES(...) and LOCAL_SHADOW_RESOURCES(slot) at
// file scope; then include Shading.hlsli.
#ifndef WINGSIM_LIGHTING_DECL
#define WINGSIM_LIGHTING_DECL

// The frame's table of local lights (Graphics/Lights/LocalLightBudget.MaxLights; the masks of LightCull.fx hold 48 bits).
#define MAX_LOCAL_LIGHTS 40

#define LIGHTING_CONSTANTS \
    float4x4 ScreenViewProj;           /* camera-relative render space → clip (screen mapping of lit pixels) */ \
    float2 LightScreenSize;            /* scene target size, pixels */ \
    /* Cascaded sun shadows: each cascade maps a camera-relative p to (u, v, depth 0..1) = mul(float4(p, 1), T).xyz */ \
    float4x4 CsmFocusTransform; \
    float4 CsmFocusParams;             /* x texel (m), y depth range (m), z 1 / map size, w enabled */ \
    float4x4 CsmViewTransform[3]; \
    float4 CsmViewParams[3];           /* x texel (m), y depth range (m), z 1 / tile size, w far split (view depth, m) */ \
    float4 CsmSettings;                /* x tan(light angular radius), y view cascades enabled, z max filter (texels) */ \
    float3 ShadowLightDirection;       /* unit vector towards the light the maps were rendered for (sun, or Moon) */ \
    /* Ground seen from below */ \
    float4 GroundBounce;               /* x ground height (camera-relative y, m), y enabled */ \
    float3 GroundShadowFactor;         /* radiance left on shadowed ground relative to lit ground, per channel */ \
    /* Image-based lighting: L2 SH irradiance (cosine-convolved, pre-exposed; xyz) of the sky + haze and of the lit ground */ \
    float4 IblShSky[9]; \
    float4 IblShGround[9]; \
    float4 IblParams;                  /* x specular map scale (pre-exposure now / at build), y enabled */ \
    /* Ambient occlusion */ \
    float4 AoParams;                   /* xy AO map size, zw 1 / size */ \
    float AoEnabled;                   /* 1 GTAO in x and pre-pass depth in y; 0.25 depth only (AO off); 0 no map */ \
    /* Local lights: the frame's table (LocalLightBudget), and per tile a mask of the lights that reach it in LocalLightData */ \
    /* (Graphics/Lighting/LocalLightGrid). */ \
    float4 LocalLightPosition[MAX_LOCAL_LIGHTS];  /* xyz camera-relative (m), w source radius² (m²) */ \
    float4 LocalLightColor[MAX_LOCAL_LIGHTS];     /* rgb peak intensity × PreExposure (cd), w cos(cutoff) */ \
    float4 LocalLightAxis[MAX_LOCAL_LIGHTS];      /* xyz unit lobe axis, w core sharpness a1 */ \
    float4 LocalLightLobe[MAX_LOCAL_LIGHTS];      /* x core weight, y spill sharpness a2, z spill weight, w cutoff fade */ \
    float4 LocalLightClip[MAX_LOCAL_LIGHTS];      /* shadow plane: xyz normal to the lit side, w offset; (0,0,0,1) none */ \
    float4 LocalLightGrid;             /* x tiles across, y tile size (px), z tiles down, w mask texture rows */ \
    float LocalLightCount;             /* lights in the table */ \
    float LightingDebug;               /* 0 off, 1 AO, 2 direct-light visibility, 3 environment only, 4 aerial perspective */

// Local light shadow maps (Graphics/Lighting/LocalShadows): two slots in a 2 × 1 atlas of 1024² tiles.
#define LOCAL_SHADOW_CONSTANTS \
    float4 LocalShadowLights;          /* xy per slot, its light's index (−1 unused); z floodlight core sharpness; w 1 / tile size */ \
    float4 LocalShadowSlots[6];        /* per slot: (position, 1/tan(half angle)), (view axis, near), (right axis, 1/(far − near)) */ \
    float4 LocalShadowFlood;           /* xy per slot, floodlight peak intensity (cd, not pre-exposed; 0 none), z cos(cutoff), w fade */

#define LIGHTING_POINT_SAMPLER(name, texture, slot) \
    SamplerState name : register(s##slot) = sampler_state { Texture = (texture); \
        MinFilter = Point; MagFilter = Point; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };
#define LIGHTING_LINEAR_SAMPLER(name, texture, slot) \
    SamplerState name : register(s##slot) = sampler_state { Texture = (texture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

// Shadow maps store depth as R32F colour (light-space depth 0..1); the IBL specular atlas is octahedral, 5 roughness
// levels side by side (EnvironmentLighting); the DFG table is the split-sum (A, B); the AO map is RG32F (visibility,
// half-res view depth); the local light masks are RGBA32F, one texel per tile, 256 per row (LocalLightGrid).
#define LIGHTING_RESOURCES(focus, view, iblSpecular, dfg, ao, lights) \
    Texture2D<float4> CsmFocusMap : register(t##focus); \
    Texture2D<float4> CsmViewMap : register(t##view); \
    Texture2D<float4> IblSpecularMap : register(t##iblSpecular); \
    Texture2D<float4> IblDfgLut : register(t##dfg); \
    Texture2D<float4> AoMap : register(t##ao); \
    Texture2D<float4> LocalLightData : register(t##lights); \
    LIGHTING_POINT_SAMPLER(LocalLightSampler, LocalLightData, lights) \
    LIGHTING_POINT_SAMPLER(CsmFocusSampler, CsmFocusMap, focus) \
    LIGHTING_POINT_SAMPLER(CsmViewSampler, CsmViewMap, view) \
    LIGHTING_LINEAR_SAMPLER(IblSpecularSampler, IblSpecularMap, iblSpecular) \
    LIGHTING_LINEAR_SAMPLER(IblDfgSampler, IblDfgLut, dfg) \
    LIGHTING_POINT_SAMPLER(AoSampler, AoMap, ao)

#define LOCAL_SHADOW_RESOURCES(slot) \
    Texture2D<float4> LocalShadowMap : register(t##slot); \
    LIGHTING_POINT_SAMPLER(LocalShadowSampler, LocalShadowMap, slot)

#endif
