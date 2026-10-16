# monogame/: WingSim's fork of MonoGame v3.8.6

WingSim renders with MonoGame's Native platform on Vulkan (`docs/research/12-monogame-backend.md`). Both halves of
MonoGame that WingSim runs are forked here, as **source versioned in WingSim's repository** (owner's rule: no git
submodule, no NuGet package for the framework, third-party code pinned by commit). Nothing machine-built is committed:
the native library is built by `runtime/build.sh` (Linux, macOS) or by CI (Windows, releases), and the C# projects by
`dotnet build`.

| Folder | What | Built by |
|---|---|---|
| `runtime/` | The native runtime (C++: Vulkan, SDL2, FAudio): MonoGame's `native/monogame` with WingSim's changes, the record of them as `monogame-v3.8.6.patch`, `externals.txt` (pinned dependencies), `build.sh`, `repro/` (verification programs). | `runtime/build.sh` → `runtime/bin/<rid>/` (git-ignored); `.github/workflows/mgruntime.yml` |
| `framework/` | `MonoGame.Framework` (C#), Native platform only, from source; a project reference of `src/WingSim.Engine` and `src/WingSim.Game`. | `dotnet build` (in `WingSim.sln`) |
| `pipeline/` | The effect processor MGCB runs for the game's shaders (`SpirvEffectProcessor`) and the Vulkan effect compiler under it, from MonoGame's source: compute passes, storage resources, SM 6.5 profiles, MGFX 12. | `dotnet build` (in `WingSim.sln`; the Game builds it before its content) → `pipeline/bin/` (git-ignored) |
| `issues/` | One document per change of the fork: the symptom or need, the cause, the change, the test. | — |
| `upstream/` | Notes for the owner, one per runtime fix, as material for an issue he may file himself (MonoGame accepts no AI-written contributions, so nothing is sent upstream as a pull request). | — |
| `LICENSE-MonoGame.txt` | MonoGame's licence, the Microsoft Public License, for everything under `monogame/` except the third-party code credited in each part's `CREDITS.md`. | — |

## Version and provenance

- Upstream: https://github.com/MonoGame/MonoGame, tag **v3.8.6** (commit `c610a529667336f63da323c6057274258727664b`),
  for both halves. How each was taken from the tag: `runtime/README.md` and `framework/README.md`.
- Third-party code is pinned by commit: `runtime/externals.txt` (volk, VMA, Vulkan headers, stb vendored; SDL2 and FAudio
  fetched by `build.sh`), `framework/CREDITS.md` (StbImageSharp, StbImageWriteSharp vendored), `pipeline/CREDITS.md`
  (CppNet vendored).
- Updating MonoGame is a deliberate change: the new tag's files in every part, WingSim's changes reapplied (the patch,
  the `WingSim fork` markers in the C#, `issues/`), every platform rebuilt, the effects compared
  (`tools/parity/mgfx_compare.py`) and the parity captures (`tools/parity`) compared before and after.

## Rules

- **Generic GPU facilities are the fork's public API** (frame capture, timestamps, compute, storage resources); what is
  WingSim's own (the glitch check, the per-section profiler, the ray-tracing effects) stays in `src/`.
- **The framework and the runtime are one version**: the framework checks the runtime's version when it creates the
  graphics system and stops with instructions on a mismatch (`issues/002-runtime-version.md`).
- Every warning is an error here too: the C# builds with MonoGame's compiler settings and `TreatWarningsAsErrors`
  (`framework/Directory.Build.props`, `pipeline/Directory.Build.props`); the C++ with the warning settings of
  `runtime/src/premake5.lua`.
- The fork's GPU API beyond XNA: `GraphicsDevice.BeginFrameCapture`/`TryPopFrame` (issue 003), `GpuTimestampPool`
  (004), `GraphicsDevice.Dispatch`/`DispatchIndirect`, `EffectPass.IsCompute`, `Texture2D` with
  `TextureShaderAccess.ReadWrite` (005), `StructuredBuffer` (006), MGFX 12 and the `cs_6_0`/`*_6_5` profiles (007, 008).
