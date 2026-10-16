# Credits

3D model: "Boeing 737 MAX 8 Free 3D Model" by **SAIMON584Models**
(https://sketchfab.com/3d-models/boeing-737-max-8-free-3d-model-80c51245df4f4856a8deb21a45055617),
licensed under CC-BY-4.0 (http://creativecommons.org/licenses/by/4.0/).
Modified by WingSim: re-scaled, split into animated parts, rigged for wing flex, re-materialed by
physical role and textured (tools/blender/b737max). The embedded textures (ambient occlusion,
structure normal maps, weathering/roughness maps) are generated procedurally by the pipeline from
this model's geometry: they are derived work of the CC-BY-4.0 model and carry the same attribution.
No third-party textures or photographs are used.

Sound: the physical sources of `sounds/b737.json` (engines, airframe, ground, weather, warnings) are synthesised by
WingSim from published data (no recordings). Seven recordings come from the **FlightGear Boeing 737-800** (FGAddon,
`738-set.xml`; authors David Culp (FDM), Syd Adams (glass instruments), Innis Cunningham (3D and panel), Michael Soitanen
(current development)), licensed under the GNU GPL version 2 (its `LICENSE`): fire bell, flaps, gear, reverser, rumble,
stall and trim, converted to FLAC by `tools/fgimport convert` (`sounds/fg/CREDITS.md` lists the files and the SHA-256 of
each source). They keep the GPL: sharing a build that includes them would require offering them under GPL-2.0.
