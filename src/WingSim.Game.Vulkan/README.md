# WingSim.Game.Vulkan

The simulator executable on **Vulkan** (MonoGame Native, `docs/research/12-monogame-backend.md`). Like the DesktopGL
build, the executable is called `WingSim` and has the same command line, so `tools/parity/capture.sh` runs either build.

- **Code:** every source of `src/WingSim.Game`, linked under `Shared/`. Nothing is duplicated.
- **Packages:**
  - `MonoGame.Framework.Native`;
  - the official native runtimes `MonoGame.Runtime.{Linux,Windows,Mac}.Vulkan`;
  - `MonoGame.Content.Builder.Task` with `MonoGamePlatform=DesktopVK`.
- **Runtime fork:** when `native/mgruntime/build.sh` has built `native/mgruntime/artifacts/<rid>/`, the build copies
  that library over the package's (target `WingSimForkedRuntime`). It brings independentBlend, render targets kept
  across frames and GPU timestamps; see `native/mgruntime/README.md`.
- **Content** (`Content/Content.mgcb`):
  - the shaders of `src/WingSim.Shaders`, compiled by DXC to SPIR-V (`vs_6_0`/`ps_6_0`, no Wine), under the names the
    engine loads (`Shaders/<Name>`). A shader not yet rewritten comes from `src/WingSim.Shaders/Placeholders` and
    draws nothing;
  - the HUD font and the ground textures of `src/WingSim.Game/Content`;
  - the UI fonts (Inter, Material Icons), copied as files.

```bash
native/mgruntime/build.sh                       # once (and after a MonoGame bump)
dotnet build src/WingSim.Game.Vulkan -c Release -m:2 -nodeReuse:false -p:UseSharedCompilation=false
src/WingSim.Game.Vulkan/bin/Release/net10.0/WingSim --benchmark clear
VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation …   # validation layers in debug runs
```

Captures always go through an off-screen target on Vulkan (`WingSimGame.LoadContent`): MonoGame's Vulkan
`GetBackBufferData` submits the frame with the swapchain semaphores that Present then uses again (validation errors).

Dependencies: `WingSim.Engine.Vulkan` and, through it, every other project.
