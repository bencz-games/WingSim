# WingSim

A realistic flight simulator: flight physics on par with JSBSim, rendering on Vulkan.
Source: https://github.com/bencz-games/WingSim (GPL-2.0-or-later, see LICENSE; third-party credits in CREDITS.md).

## Running

- **Windows:** run `WingSim.exe`.
- **Linux:** run `./WingSim`.

The package is self-contained, so no .NET install is needed. It needs a GPU with Vulkan 1.2 or later and an up-to-date
driver.

Settings are saved in your user folder. Caches go to `data/cache` next to the executable.

## Scenery

The generated scenery is several gigabytes: high-resolution terrain, satellite imagery, land cover, 3D cities and
baked airport data. It is not in this package.

Without it the simulator still runs, with simpler terrain and no satellite imagery or 3D cities. Airport layouts are
downloaded from OpenStreetMap on the first visit, which needs internet.

To get the full scenery, build it with `tools/worldgen` from the source repository (see `docs/WORLD_DATA.md`). Put the
result in `data/world` next to the executable, or point the `WINGSIM_DATA_ROOT` environment variable at a `data` folder
that has it.
