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
| `Core/`, `Atmosphere/`, `Lighting/`, `Materials/`, `Passes/` | The library proper (added pass by pass: research 12 §10). |

## Conventions

- **Resources:**
  - typed: `Texture2D<float4>`, `Texture3D<float4>`, `Texture2DArray<float4>`, `SamplerState`, with
    `sampler_state { … }` blocks for MonoGame's sampler states;
  - **every resource has an explicit register**, `register(tN)`/`register(sN)`. Without one, MonoGame's effect pass
    indexes its slot table out of range;
  - at most 16 textures per stage (MonoGame's slot table).
- **Constants:** **one cbuffer per stage** (MonoGame's Vulkan effects, issue #9083), up to 64 KB, ordered by update
  frequency:
  - the frame block first, identical in every effect (`Core/Frame.hlsli`);
  - then the pass block;
  - then the per-draw block, kept short, because MonoGame uploads the whole buffer when any parameter changes.
  - No uniform initialisers: the compiler drops them (#9471).
- **Types and outputs:**
  - outputs `SV_Target0..n` and `SV_Position`;
  - `nointerpolation` for per-primitive IDs, `uint` arithmetic and bit operations where they belong;
  - literals at full precision;
  - `SV_VertexID` works, but MGCB declares it as a `TEXCOORD` attribute (harmless when the vertex buffer has one).
- **Validation of every rewritten effect:** `tools/parity` against the DesktopGL reference set. The rule is "the same or
  better", and "better" is measured: research 12 §9.3.
