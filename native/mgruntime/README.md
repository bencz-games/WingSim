# native/mgruntime: WingSim's MonoGame native runtime fork

The Vulkan build (`src/WingSim.Game.Vulkan`) runs on MonoGame's Native platform: `MonoGame.Framework.Native` plus a
native runtime library, `libmgruntime.so` / `mgruntime.dll` / `libmgruntime.dylib`. MonoGame publishes it as
`MonoGame.Runtime.{Linux,Windows,Mac}.Vulkan`. WingSim needs three changes to it. This directory carries those changes
as a patch on MonoGame's source at a pinned tag, plus the build script. Background and measurements:
`docs/research/12-monogame-backend.md` §8.

| File | Purpose |
|---|---|
| `monogame-v3.8.6.patch` | The changes, on `native/monogame/vulkan/MGG_Vulkan.cpp` of MonoGame `v3.8.6` |
| `build.sh` | Builds the runtime for this machine (Linux x64/arm64, macOS): clone at the tag, submodules, SDL2 and FAudio (static), stock effects for Vulkan (`dotnet-mgfxc`), premake + make; output in `artifacts/<rid>/` |
| `upstream/*.md` | One note per change describing the problem and the fix, as material for an issue the owner files himself: MonoGame accepts no contributions written with generative AI (its CONTRIBUTING.md), so these patches are not sent as pull requests |
| `../../.github/workflows/mgruntime.yml` | The same build for Windows (x64) and macOS (universal) in CI, with the libraries as artifacts |

`work/` (clone and build tree) and `artifacts/` are git-ignored.

## The changes

1. **`independentBlend`.** The runtime creates the Vulkan device without this feature, which a per-target blend state
   on MRT needs (`BlendState.IndependentBlendEnable`). WingSim's glass pass blends colour premultiplied and leaves the
   linear-depth target alone (`ModelRenderer.GlassBlend`).
2. **Render targets keep their content across frames.** The runtime starts every render target with
   `VK_ATTACHMENT_LOAD_OP_DONT_CARE` the first time it is bound in a frame, whatever its `RenderTargetUsage`.
   - NVIDIA happens to keep the pixels. Tiled GPUs (Apple, MoltenVK) do not: MonoGame issue #9459.
   - WingSim draws over its targets across frames: the TAA, cloud and IBL histories and the banded shadow and
     environment maps.
   - With the patch, a target loads its previous content unless it has never been written, which is the OpenGL
     behaviour of the DesktopGL reference.
3. **GPU timestamps.** `MGG_TimestampPool_{Create,Destroy,Reset,Write,Read,GetPeriod}` record `vkCmdWriteTimestamp`
   into the frame's own command buffer.
   - The engine's profiler (`GpuTimestamps.Vulkan.cs`) times every frame section with them (`--gpu-timing`, the
     benchmark).
   - Measured against frame intervals in the prototype: they agree to 0.1 %.

## Building

```bash
native/mgruntime/build.sh          # ≈ 2 min the first time at JOBS=2, seconds afterwards; holds the build lock
dotnet build src/WingSim.Game.Vulkan -c Release   # copies artifacts/<rid>/ over the package's library
```

Linux needs:
- cmake, make, a C++17 compiler, premake5, the .NET SDK;
- the Vulkan loader headers (`vulkan-headers`; the runtime loads Vulkan through volk, so no SDK at run time).

macOS needs Xcode and the Vulkan SDK (MoltenVK), with `VULKAN_SDK` set. Windows builds in CI (premake `vs2022`).

Without `artifacts/<rid>/`, the official runtime package runs. Rendering is identical except for changes 1 and 2, and
the profiler reports that GPU timing is unavailable.

## Updating MonoGame

1. Bump the tag in `build.sh` and the packages in `Directory.Packages.props`.
2. Rebuild.
3. If `git apply` fails, refresh the patch against the new tag.
4. Drop each change that has been merged upstream.

## Licence

The runtime is MonoGame's code, under the Microsoft Public License (MS-PL, `work/MonoGame-v3.8.6/LICENSE.txt`):
- the patch modifies MS-PL files and is distributed under the MS-PL;
- the built library is MonoGame's runtime with these modifications;
- the libraries it links statically keep their own licences (SDL2 zlib, FAudio zlib, volk MIT, VMA MIT).

WingSim's own code stays GPL-2.0-or-later and uses the runtime as a separate library, as it uses the official package.
Entry in the root `CREDITS.md`.
