# WingSim.Shaders

WingSim's **SM 6.0 shader library** (`docs/research/12-monogame-backend.md` §9.2).
- Compiled by MGCB for DesktopVK through DXC: HLSL → SPIR-V 1.0, `vs_6_0`/`ps_6_0`/`cs_6_0`, native on Linux, no Wine.
- The processor is the MonoGame fork's (`monogame/pipeline`, `SpirvEffectProcessor`): upstream's for vertex and pixel
  shaders (the same SPIR-V, byte for byte), plus compute passes, storage resources and the SM 6.5 profiles
  (`vs_6_5`/`ps_6_5`/`cs_6_5`, SPIR-V 1.5 for ray queries; refused at load until R2.4), written as MGFX 12.
- Content project: `src/WingSim.Game/Content/Content.mgcb`.
- The library was written for SM 6.0 from scratch when the renderer moved to Vulkan (the SM3 shaders of the OpenGL
  build were deleted at the switch-over): no `tex2D`/`sampler2D` shims, no shader-model switches, no register packing.
- The algorithms (photometry, sky, PCSS, GTAO, TAA, clouds…) are kept where they are validated; the structure is new.

## Layout

| Directory | Contents |
|---|---|
| `Core/` | `Common.hlsli` (π, luminance, `Finite`, the sky depth), `Fullscreen.hlsli` (the full-screen triangle's vertex shader), `Color.hlsli` (sRGB OETF, XYZ, Oklab), `Frame.hlsli` (`FRAME_CONSTANTS`: the frame block SceneUniforms uploads), `Depth.hlsli` (logarithmic depth), `Hash.hlsli` (Hoskins hashes). |
| `Atmosphere/` | `SkyDecl.hlsli` + `Sky.hlsli` (sky-view tables, Mie phase, night-sky gradient, `RelitInScatter`: the haze's in-scatter under the light at the camera, its diffuse part lit by the mean of the sky and the ground), `AerialPerspective.hlsli` (`ApplyAtmosphere`: the in-scatter from the aerial slices of the sky texture, `AerialInScatter`), `Transmittance.hlsli` (optical depth of the air along a path), `CloudShadowDecl.hlsli` + `CloudShadow.hlsli` (the sun's transmittance through the clouds, N1 §3.1: two cascades of per-layer Beer maps along the sun, each texel's line entering the stack at the top of the highest layer, `CloudShadow`, `CloudShadowOpticalDepth`), `BodyTransmittanceDecl.hlsli` + `BodyTransmittance.hlsli` (the clouds' exact transmittance towards the sun's and the Moon's discs, N1 decision 11: the optical-depth slices of `Clouds.fx` `PS_BodySlices` summed by the disc's pixels), `MediumDecl.hlsli` + `Medium.hlsli` (closed-form extinction of fog and precipitation), `WeatherFieldDecl.hlsli` + `WeatherField.hlsli` (the weather medium at a point, `MediumAt`: fog with its patches, rain below the base and the shafts under the cells, lit by the sun through the clouds' shadow, the fog's diffused sunlight and the diffuse field of sky and ground, `MediumAmbient`: the first-order (P1) field seen along the ray, brighter looking up; shared by the medium pass and the environment), `CloudTransmittanceDecl.hlsli` + `CloudTransmittance.hlsli` (clouds' transmittance to a point on screen at its own distance, `CloudRayAt`/`CloudRayTransmittance` for many distances along one ray: for light sources drawn after the TAA resolve and for the weather medium's samples), `CloudNodes.hlsli` (the clouds' transmittance along a view ray as the march stores it, four node distances, `CloudTauAt`), `CloudColumnDecl.hlsli` + `CloudColumn.hlsli` (the cloud column map of N1 §3.2: the δ-Eddington slab, the clouds' transmission tint per layer `ColumnLayerTint`, the light under and inside the layers per column cell, `ColumnDiffuse`, and `CloudColumnEnvironment`, the layers seen from the camera over the clear sky and ground for the image-based lighting, the haze in front of the first layer relit for the whole direction, gaps included). |
| `Passes/` | One effect per pass family, loaded by the engine as `Shaders/<Name>`: `Ui`, `UiBlur`, `Sky` (sky tables; and `SunDisc`, the solar disc flattened by refraction, `SunDiscAspect`, drawn after the cloud composite over the sky pixels only, times the clouds' exact transmittance), `Celestial` (stars lifted by the refraction table, `StarRefraction`; the Moon, at the far plane after the cloud composite, times the clouds' exact transmittance), `PostBloom`, `PostResample`, `PostFsr` (AMD FSR 1 EASU + RCAS, MIT, see `CREDITS.md`), `PostExposure`, `PostTemporal` (TAA resolve: colour history plus the history trust that gates the rest treatment; moving cloud pixels lean on the current frame), `PostLensFlare`, `PostSmaa`, `PostFinal`, `Model` (aircraft, buildings, furniture: lit, glass, pre-pass, shadow casters, motion vectors; `*Batched` techniques for batched parts, whose vertices carry a node index into the part's palette texture `NodePalette` and a cockpit light ID into the lamp buffer `AuxMap`: textures, since a stage has one cbuffer; `AuxMap` rows 1–64 hold the cabin map that `CABIN_VISIBILITY` reads for interior parts: environment light through the windows only), `Ibl` (environment map: the clear sky and ground with the cloud layers of the column map in front, `CloudColumnEnvironment`, seen through the weather medium, `ThroughMedium` over `WeatherField.hlsli`; GGX prefilter), `Ao` (GTAO + blur), `LightCull` (Forward+ tiled culling of the local lights: one pixel per 32-px tile, two 48-bit masks of the lights in the constants' table that reach the occupied depth slices of the pre-pass (opaque, 2.5D culling) and the camera-to-farthest range (glass); every lit effect reads them as `LocalLightData`), `Terrain` (globe terrain: procedural and layered materials), `Ground` (flat-world ground), `OceanWaves`, `Pavement`, `AirportLights`, `Lights` (lamp sprites), `City`, `Clouds` (`March` and `MarchExtra`: one ray per half-resolution texel through every layer, `Reconstruct`: one history, `Composite`/`CompositeMotion`: at each pixel's own depth with the clouds' TAA motion and depth, `DepthMerge`, `ShadowCascade`: the transmittance cascades' atlas, `BodySlices`: the optical depth towards the sun and the Moon in 64 slices, and `Column`: the column map of the light under and inside the layers, three targets), `Atmosphere` (weather medium up to the opaque depth, each sample seen through the clouds' transmittance function, the field of `WeatherField.hlsli`), `Precipitation`, `Trails`, `Globe` (the flight setup's globe: single-scattering atmosphere from orbit to the ground, the imagery-draped surface patches, the instanced airport markers with camera-relative float high + low positions; display-referred sRGB into the menu backdrop), `ComputeCheck` (the first compute effect, `--check-compute`: a raster copy of the linear depth, an 8 × 8 compute pass that reads it and a `StructuredBuffer<uint>` and writes an RGBA32F `RWTexture2D`, and a pass that samples that image; `Engine/Graphics/Compute/ComputeProbe`). |
| `Lighting/` | `Brdf.hlsli` (GGX, Smith, Schlick, specular anti-aliasing), `LightingDecl.hlsli` (`LIGHTING_CONSTANTS`, `LIGHTING_RESOURCES(focus, view, iblSpecular, dfg, ao, lights)`, the local-light shadow pair), `Shading.hlsli` (sun shadows: PCSS over bilinear gather taps, unrotated for penumbrae under 3 texels so the flight deck's sun patches carry no dither, FECHA 4.11; IBL, GTAO, local lights from the tile's mask in `LocalLightData`; a lit pass calls `ShadeSurface`), `Octahedral.hlsli` (the environment map's mapping), `Glare.hlsli` (the eye's point-spread function, CIE 146), `LampVisibilityDecl.hlsli` + `LampVisibility.hlsli` (the lamps' occlusion history: jitter-registered, slope-aware depth test, 8-frame ring per lamp). |
| `Ground/` | `GroundDecl.hlsli` (`GROUND_CONSTANTS`, noise, material textures without sampler states, the airport map), `GroundCommon.hlsli` (value noise, anti-aliased marking primitives, stochastic tiling, footprints, `ShadeGround`, the opaque output), `LandCover.hlsli` (farmland and airport grass), `GrassDetail.hlsli` (photoscan detail). |
| `Terrain/` | `TerrainShading.hlsli` (curved-Earth haze: aerosol and Rayleigh extinction along the true ray, the in-scatter relit like the rest of the scene by `RelitInScatter`; pre-pass rejection, full vs distant lighting), `TerrainMaterial.hlsli` (procedural material), `TerrainLayersDecl.hlsli` + `TerrainLayers.hlsli` (imagery, land class, water, night lights). |
| `Materials/` | `MaterialDecl.hlsli` (`MATERIAL_CONSTANTS`, `MATERIAL_RESOURCES` on t0–t5), `Material.hlsli` (glTF metallic-roughness → `Surface`), `Parallax.hlsli` (parallax occlusion mapping). |

## Conventions

- **Resources:**
  - typed: `Texture2D<float4>`, `Texture3D<float4>`, `Texture2DArray<float4>`, `SamplerState`, with
    `sampler_state { … }` blocks for MonoGame's sampler states;
  - **every resource has an explicit register**, `register(tN)`/`register(sN)`. Without one, MonoGame's effect pass
    indexes its slot table out of range;
  - **a sampler's register equals its texture's**, `tN` with `sN`. MonoGame's Vulkan path bound a texture at t0 with a
    sampler at s5 as nothing: SMAA's blend pass came out black. Two shaders of one effect may give the same texture
    different samplers on the same register (SMAA's point and linear reads of `Color`), but one shader samples a
    texture through one sampler, or the parameter is renamed `sampler+texture`;
  - at most 16 textures per stage (MonoGame's slot table);
  - a texture a shader only reads with `Load` is bound, at any register, with or without a `sampler_state` naming it
    (fork issue `monogame/issues/011`; before it, such a texture read zeros: the lamps' history until
    `Lighting/LampVisibility.hlsli` sampled it, the clouds' disc slices).
- **Constants:** **one cbuffer per stage** (MonoGame's Vulkan effects, issue #9083), up to 64 KB, ordered by update
  frequency. A name can be declared only once in an effect file: when both stages read the same parameter, they share one
  cbuffer (`Lights`, `AirportLights`); otherwise each stage has its own (`Model`, `Terrain`). Order:
  - the frame block first, identical in every effect (`Core/Frame.hlsli`);
  - then the pass block;
  - then the per-draw block, kept short, because MonoGame uploads the whole buffer when any parameter changes.
  - No uniform initialisers: the compiler drops them (#9471).
  - Data every pixel reads with the same index in a loop (the local light table) belongs in constants, not in a texture:
    the constant cache broadcasts it, while a texture read is one per pixel through the texture units (the light table
    as six RGBA32F texels per light cost +2.4 ms in the A320 cockpit at night on the GTX 1050 Ti, more than the
    shading). Mind the size: the whole buffer is copied per draw.
- **Shared declarations:** a header that needs constants or resources comes as a pair. `XDecl.hlsli` defines
  macros (`SKY_CONSTANTS`, `SKY_RESOURCES(t)`) that the effect expands inside its cbuffer and at file scope with its
  own registers. `X.hlsli`, included after them, holds the functions. `FRAME_CONSTANTS` comes first in every scene
  effect's cbuffer.
- **C# side:** parameters are set with a null-tolerant `?.SetValue`, so an effect that does not declare a parameter
  (the compiler strips what a technique does not read) is skipped; no C# `p["…"]` names a parameter that no shader
  declares (checked at the switch-over, research 12 "Troca para o Vulkan").
- **Array parameters are set whole** (`SetValue(Vector4[])` from a preallocated array). MonoGame uploads a constant
  only when its top-level parameter's state key moved, and `Elements[i].SetValue` moves only the element's: the
  material UV transforms written that way never reached the GPU (every texture sampled at UV 0).
- **Types and outputs:**
  - outputs `SV_Target0..n` and `SV_Position`;
  - `nointerpolation` for per-primitive IDs, `uint` arithmetic and bit operations where they belong;
  - literals at full precision;
  - `SV_VertexID` works, but MGCB declares it as a `TEXCOORD` attribute (harmless when the vertex buffer has one);
  - integer vertex formats (`Short2`, `Short4`, `Byte4`) reach a Vulkan shader as integers (`…_SINT`/`…_UINT`): the input
    is declared `int2`/`int4` and converted (`City`), or validation reports `VUID-VkGraphicsPipelineCreateInfo-Input-08733`;
  - per-draw values that the pixel shader needs travel from the vertex cbuffer as `nointerpolation` varyings (terrain
    tiles), so the large pixel cbuffer is uploaded once per frame instead of once per draw;
  - variants are one function with literal arguments, wrapped per technique (`PS_X(i) { return Body(i, 2, true); }`):
    DXC specialises each, instead of `#include`-with-`#define` repetitions;
  - **a vertex shader's input struct holds exactly the inputs it reads.** MonoGame's Vulkan runtime gave the i-th
    attribute it reflects location i. An unread input is not reflected, but DXC keeps the locations of the others, so
    every input after it landed on the wrong data (`VUID-VkGraphicsPipelineCreateInfo-Input-07904`). WingSim's runtime
    fork matches inputs by semantic (`monogame/runtime`, change 5); the official runtime, which still serves Windows
    and macOS, does not. The model shadow casters and motion vectors have their own position + UV structs.
- **Compute and storage resources** (the fork's processor, `monogame/issues/005`–`008`):
  - a compute pass holds only its compute shader: `pass P0 { ComputeShader = compile cs_6_0 CS_X(); }`, with
    `[numthreads(x, y, z)]`; the C# side reads the group size from `EffectPass.ThreadGroupSizeX/Y/Z` and dispatches
    ⌈size / group⌉;
  - read-only `StructuredBuffer<T>` and `ByteAddressBuffer` take t registers (not shared with a texture of the same
    effect); `RWTexture2D`, `RWStructuredBuffer`, `RWByteAddressBuffer` take u0–u7, **in compute shaders only**;
  - a `RWTexture2D` declares its format, `[[vk::image_format("rgba32f")]]` (also `rgba16f`, `rg32f`, `rg16f`, `r32f`,
    `rgba8`, `rgba16`, `rg16`, `r8`), and its texture is created with that `SurfaceFormat` and
    `TextureShaderAccess.ReadWrite`; a texture is not sampled and written by the same dispatch;
  - no UAV counters, no RW types other than those three: compile errors with the reason;
  - a compute shader reads textures through samplers like any other stage (`SampleLevel`).
- **Validation of every shader change:** against real reference photographs of the same condition on the owner's paths
  (`tools/parity/refphoto.py`, the scene matrix of `tools/parity/capture.sh`), and against the previous `main`'s
  captures as a no-regression check (`tools/parity/compare.py`), with the GPU time per section.
