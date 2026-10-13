// Declarations of the ground surfaces (Ground/GroundCommon.hlsli: terrain, flat-world ground, airport pavement):
// GROUND_CONSTANTS inside the pixel cbuffer, GROUND_NOISE_RESOURCES(slot) at file scope, then include GroundCommon.hlsli.
//
// Material textures (photoscans, detail maps) declare a sampler without states: GroundTextures.Begin sets anisotropic
// wrap sampling on every device slot before the draw, and a sampler_state with only a Texture leaves the device state
// in place (an effect sampler state would replace it and lose the anisotropy).
#ifndef WINGSIM_GROUND_DECL
#define WINGSIM_GROUND_DECL

#define GROUND_CONSTANTS \
    float PixelAngleGround;   /* rad per pixel at the screen centre: footprints for pattern anti-aliasing */

// Value-noise lattice (GroundTextures.CreateNoise): 256² RGBA8, four independent random lattices, wrapping.
#define GROUND_NOISE_RESOURCES(slot) \
    Texture2D<float4> NoiseTexture : register(t##slot); \
    SamplerState NoiseSampler : register(s##slot) = sampler_state { Texture = (NoiseTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Wrap; AddressV = Wrap; };

// A material texture sampled with the device's anisotropic wrap state.
#define GROUND_TEXTURE(name, slot) \
    Texture2D<float4> name##Texture : register(t##slot); \
    SamplerState name##Sampler : register(s##slot) = sampler_state { Texture = (name##Texture); };

// The airport map (AirportGroundMap.cs): signed distances, bilinear (exact for straight edges), clamped.
#define AIRPORT_MAP_RESOURCES(slot) \
    Texture2D<float4> AirportMapTexture : register(t##slot); \
    SamplerState AirportMapSampler : register(s##slot) = sampler_state { Texture = (AirportMapTexture); \
        MinFilter = Linear; MagFilter = Linear; MipFilter = None; AddressU = Clamp; AddressV = Clamp; };

// Placement of the airport map: xy camera-relative xz of the map centre, z 1 / map size (m), w unpaved runway surface
// (palette index: 6 grass, 8 dirt); axes: render xz of the map's +u (plan east) and +v (plan south) axes, rotated
// against the render frame by the curvature between them. RunwayAxis: camera-relative xz of a point on the main
// runway's centre line, and the axis (unit) xz.
#define AIRPORT_MAP_CONSTANTS \
    float4 AirportMapPlacement; \
    float4 AirportMapAxes; \
    float4 RunwayAxis;

#endif
