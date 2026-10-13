# WingSim.Shaders

The **SM 6.0 shader library** of the Vulkan build (`docs/research/12-monogame-backend.md` §9.2).
- Compiled by MGCB for DesktopVK through DXC: HLSL → SPIR-V 1.0, `vs_6_0`/`ps_6_0`, native on Linux, no Wine.
- Content project: `src/WingSim.Game.Vulkan/Content/Content.mgcb`.
- The library is written for SM 6.0 from scratch. There is no compatibility layer with the DesktopGL shaders
  (`src/WingSim.Game/Content/Shaders`, frozen): no `tex2D`/`sampler2D` shims, no shader-model switches, no packing for
  ps_3_0's 224 registers.
- The algorithms (photometry, sky, PCSS, GTAO, TAA, clouds…) are kept where they are validated; the structure is new.

## Layout

| Directory | Contents |
|---|---|
| `Placeholders/` | Generated stand-ins (`tools/shaders/make_placeholders.py`) for the effects not rewritten yet: same parameters, textures and techniques as the DesktopGL effect; every vertex lands on one point, so nothing is drawn. Each one is deleted when its rewrite lands. |
| `Core/` | `Common.hlsli` (π, luminance, `Finite`, the sky depth), `Fullscreen.hlsli` (the full-screen triangle's vertex shader), `Color.hlsli` (sRGB OETF, XYZ, Oklab), `Frame.hlsli` (`FRAME_CONSTANTS`: the frame block SceneUniforms uploads), `Depth.hlsli` (logarithmic depth). |
| `Atmosphere/` | `SkyDecl.hlsli` + `Sky.hlsli` (sky-view tables, Mie phase, night-sky gradient), `AerialPerspective.hlsli` (`ApplyAtmosphere`), `CloudShadowDecl.hlsli` + `CloudShadow.hlsli` (Beer shadow map lookup). |
| `Passes/` | One effect per pass family, loaded by the engine as `Shaders/<Name>`. Rewritten so far: `Ui`, `UiBlur`, `Sky`, `Celestial`, `PostBloom`, `PostResample`, `PostExposure`, `PostTemporal`, `PostLensFlare`, `PostSmaa`, `PostFinal`, `Model` (aircraft, buildings, furniture: lit, glass, pre-pass, shadow casters, motion vectors), `Ibl` (environment map + GGX prefilter), `Ao` (GTAO + blur). |
| `Lighting/` | `Brdf.hlsli` (GGX, Smith, Schlick, specular anti-aliasing), `LightingDecl.hlsli` (`LIGHTING_CONSTANTS`, `LIGHTING_RESOURCES`, the local-light shadow pair), `Shading.hlsli` (sun shadows, IBL, GTAO, local lights; a lit pass calls `ShadeSurface`), `Octahedral.hlsli` (the environment map's mapping). |
| `Materials/` | `MaterialDecl.hlsli` (`MATERIAL_CONSTANTS`, `MATERIAL_RESOURCES` on t0–t5), `Material.hlsli` (glTF metallic-roughness → `Surface`), `Parallax.hlsli` (parallax occlusion mapping). |

`tools/shaders/use_rewritten.py NAME…` switches an effect of the Vulkan content project from its placeholder to
`Passes/NAME.fx` and deletes the placeholder.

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
  - at most 16 textures per stage (MonoGame's slot table).
- **Constants:** **one cbuffer per stage** (MonoGame's Vulkan effects, issue #9083), up to 64 KB, ordered by update
  frequency:
  - the frame block first, identical in every effect (`Core/Frame.hlsli`);
  - then the pass block;
  - then the per-draw block, kept short, because MonoGame uploads the whole buffer when any parameter changes.
  - No uniform initialisers: the compiler drops them (#9471).
- **Shared declarations:** a header that needs constants or resources comes as a pair. `XDecl.hlsli` defines
  macros (`SKY_CONSTANTS`, `SKY_RESOURCES(t, t)`) that the effect expands inside its cbuffer and at file scope with its
  own registers. `X.hlsli`, included after them, holds the functions. `FRAME_CONSTANTS` comes first in every scene
  effect's cbuffer.
- **C# side:** while the DesktopGL build lives, the engine's C# is shared. A parameter whose form changes in the
  rewrite (one `float3x3 WhiteBalance` for three vectors, `CurrentToPreviousClip` for three columns, the unpacked haze)
  is set with a null-tolerant `?.SetValue` next to the old one, so each build sets what its shader has. The old forms
  go with DesktopGL.
- **Array parameters are set whole** (`SetValue(Vector4[])` from a preallocated array). MonoGame uploads a constant
  only when its top-level parameter's state key moved, and `Elements[i].SetValue` moves only the element's: the
  material UV transforms written that way never reached the GPU (every texture sampled at UV 0).
- **Types and outputs:**
  - outputs `SV_Target0..n` and `SV_Position`;
  - `nointerpolation` for per-primitive IDs, `uint` arithmetic and bit operations where they belong;
  - literals at full precision;
  - `SV_VertexID` works, but MGCB declares it as a `TEXCOORD` attribute (harmless when the vertex buffer has one);
  - **a vertex shader's input struct holds exactly the inputs it reads.** MonoGame's Vulkan runtime gave the i-th
    attribute it reflects location i. An unread input is not reflected, but DXC keeps the locations of the others, so
    every input after it landed on the wrong data (`VUID-VkGraphicsPipelineCreateInfo-Input-07904`). WingSim's runtime
    fork matches inputs by semantic (`native/mgruntime`, change 5); the official runtime, which still serves Windows
    and macOS, does not. The model shadow casters and motion vectors have their own position + UV structs.
- **Validation of every rewritten effect:** `tools/parity` against the DesktopGL reference set. The rule is "the same or
  better", and "better" is measured: research 12 §9.3.
