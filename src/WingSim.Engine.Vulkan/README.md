# WingSim.Engine.Vulkan

The engine on MonoGame's **Native platform with the Vulkan runtime** (decision and plan:
`docs/research/12-monogame-backend.md`).

It compiles every source of `src/WingSim.Engine`, linked under `Shared/` in the IDE, against
`MonoGame.Framework.Native`, plus the files of this directory. While the move is in progress:
- `WingSim.Engine` is the frozen DesktopGL build and the parity reference;
- this project carries what differs;
- when Vulkan passes every check, no linked-source project remains: `WingSim.Engine` itself becomes the Vulkan
  project (`MonoGame.Framework.Native`, the real files, the `*.Vulkan.cs` files folded in), and this project, the
  `*.OpenGL.cs` files, the DesktopGL packages and the old shaders are deleted. The frozen reference stays as the git
  tag and the captured binaries in `data/cache/parity` (research 12 §9.1).

## What differs from the DesktopGL build

| File here | Replaces | Why |
|---|---|---|
| `Graphics/GpuTimestamps.Vulkan.cs` | `Graphics/GpuTimestamps.OpenGL.cs` | GPU timestamps in MonoGame's frame command buffer through WingSim's runtime fork (`native/mgruntime`), instead of GL timer queries. Without the fork (official runtime package) the profiler is unavailable. |

**Rules:**
- A DesktopGL-only file is named `*.OpenGL.cs` and excluded here (`VulkanReplaces` in the csproj). Its replacement keeps
  the same type and members.
- A render pass rewritten for the SM 6.0 library (`src/WingSim.Shaders`) gets its own file here, listed in
  `VulkanReplaces`, when its C# side changes (constant layout, texture arrays). Shared code stays shared.
- No `#if` on the backend in shared files. `WINGSIM_VULKAN` is defined, but only for code that already lives in a
  Vulkan-only file.

## Dependencies

Same project references as `WingSim.Engine`; packages `MonoGame.Framework.Native`, SharpGLTF.Core, StbImageSharp,
StbTrueTypeSharp.
