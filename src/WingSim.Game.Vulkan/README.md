# WingSim.Game.Vulkan

The simulator executable on **Vulkan** (MonoGame Native, `docs/research/12-monogame-backend.md`). Like the DesktopGL
build, the executable is called `WingSim` and has the same command line, so `tools/parity/capture.sh` runs either build.

- **Code:** every source of `src/WingSim.Game`, linked under `Shared/`. Nothing is duplicated. The linking is
  transitional: at the switch-over `WingSim.Game` itself becomes the Vulkan project with the real files and this
  project is deleted (`docs/research/12-monogame-backend.md` §9.1).
- **Packages:**
  - `MonoGame.Framework.Native`;
  - the official native runtimes `MonoGame.Runtime.{Linux,Windows,Mac}.Vulkan`;
  - `MonoGame.Content.Builder.Task` with `MonoGamePlatform=DesktopVK`.
- **Runtime fork:** the build copies `native/mgruntime/bin/<rid>/` (committed; linux-x64 today) over the package's
  library (target `WingSimForkedRuntime`). It brings independentBlend, render targets kept across frames and GPU
  timestamps; see `native/mgruntime/README.md`. Where no fork library exists for the platform, the official runtime
  runs.
- **Content** (`Content/Content.mgcb`):
  - the shaders of `src/WingSim.Shaders`, compiled by DXC to SPIR-V (`vs_6_0`/`ps_6_0`, no Wine), under the names the
    engine loads (`Shaders/<Name>`). A shader not yet rewritten comes from `src/WingSim.Shaders/Placeholders` and
    draws nothing;
  - the HUD font and the ground textures of `src/WingSim.Game/Content`;
  - the UI fonts (Inter, Material Icons), copied as files.

```bash
native/mgruntime/build.sh                       # only to rebuild the committed runtime (after a runtime change)
dotnet build src/WingSim.Game.Vulkan -c Release -m:2 -nodeReuse:false -p:UseSharedCompilation=false
src/WingSim.Game.Vulkan/bin/Release/net10.0/WingSim --benchmark clear
VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation …   # validation layers in debug runs
```

Captures always go through an off-screen target on Vulkan (`WingSimGame.LoadContent`): MonoGame's Vulkan
`GetBackBufferData` submits the frame with the swapchain semaphores that Present then uses again (validation errors).

Dependencies: `WingSim.Engine.Vulkan` and, through it, every other project.
