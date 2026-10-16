# Credits — Airbus A320-214 (package in progress)

## 3D model (`model/*.glb`, `model/model.json`, `animations.json`, `model/*.animations.json`, `cockpit.json`, `lights.json`)

Converted from the **FlightGear A320 family** (IDG / legoboyvdlp, https://github.com/legoboyvdlp/A320-family), revision
2509, by `tools/blender/fgconvert` (research 14 E1): the airframe (`Models/Fuselage/res/A320-216.ac` and its parts), the
engines of the four variants (`Models/Fuselage/res/CFM56.ac`, `IAEV2500.ac`, `CFMLEAP1A.ac`, `PW1100G.ac`), the flight deck
(`Models/FlightDeck/res/fd_complete.ac` and `Models/Instruments/*`), their textures, and the animations, pick
animations, lamp selects and lights of the model XML (`Models/*.xml`, `Models/FlightDeck/a320.flightdeck.xml`). Copyright
(c) 2020–2026 Josh Davidson (Octal450), Jonathan Redpath, merspieler, Matthew Maring, Thorsten Herrmann, Semir Gebran,
Nia and the A320-family contributors.

Modified: re-framed to WingSim's model space (nose datum from the fuselage section), static geometry merged by material,
hinge frames on every movable node, PBR materials, textures re-encoded (JPEG colour maps), the main gear track corrected
to the Airbus document, wings skinned on a flexible-wing rig, lamp objects tagged with light IDs, pick volumes measured
from the control geometry; Nasal actions kept as text (`cockpit.json` `fgScript`) for the C# rewrite.

Liveries: the default **SWISS (SWR) HB-JLS** fuselage and engine textures (`Models/Liveries/CFM/`), and the engine
textures of the SAS (IAE, CFM-NEO) and Lufthansa (PW-NEO) liveries, are part of the same GPL-2.0-only source. Airline
names, logos and colours are trademarks of their owners, shown here only to depict the aircraft; the GPL covers the
files, not the marks.

Not used yet: the cockpit display fonts of the source (`Fonts/`: Airbus7Seg, AirbusRMP, ECAMFont, HoneywellMCDU,
LiberationMonoCustom) are for the display workstream (E3), which must check each font's own licence before it ships.

## Systems (`systems/*.json`, `import/fg-property-map.json`)

Derived from the **FlightGear A320 family** (IDG / legoboyvdlp, https://github.com/legoboyvdlp/A320-family), revision
2509 of `assets/aircraft/FlightGear/A320-family`: its JSBSim system files (`Systems/a320-*.xml`, `glass-effect.xml`) and
property rules (`Systems/fmgc-*.xml`, `core-rules.xml`, `upper-ecam.xml`, `lower-ecam.xml`, `pfd.xml`,
`a320-fbw-rules.xml`, `cfm56-sound.xml`, `sound-common.xml`, `ecam-proprules.xml`), translated by `tools/fgimport`
(research 14 A2). Copyright (c) 2025 Josh Davidson, Jonathan Redpath, merspieler, Matthew Maring, Thorsten Herrmann,
Semir Gebran.

Licence: **GNU General Public License, version 2 only** ("version 2 of the GNU General Public License", without the
"or later" clause; `README.copyright.md` of the source). These derived files are under the same licence. WingSim itself
is GPL-2.0-or-later; a distribution that includes this package is, in practice, under GPL-2.0, which the
"or later" clause of WingSim's licence allows.

The property map (`import/fg-property-map.json`) and the systems interface (`systems/interface.json`) name FlightGear
properties and are distributed under the same terms.

## Scripts (`scripts/**/*.cs`)

WingSim's own C#. The systems scripts that feed the imported graph (`scripts/import/`, `scripts/ata24-electrical/`,
`ata29-hydraulic/`, `ata34-navigation/`, `FuelSystem.cs`) rewrite the behaviour of the FlightGear A320 family's Nasal
(`Nasal/Systems/electrical.nas`, `hydraulics.nas`, `ADIRS/ADR.nas`, `fuel.nas`, `AircraftConfig/acconfig.nas`; same
source and licence as above) against the public FCOM descriptions; no Nasal is copied.

## Sound (`sounds/a320.json`, `sounds/fg/`)

`sounds/fg/*.json` and its FLAC files are imported from the **FlightGear A320 family** (revision 2509) by
`tools/fgimport sounds` (research 14 E2): the sound XML (`Sounds/A320-common-sound.xml`, `Sounds/cfm56-sound.xml`) as
`wingsim.sounds/1` files and 32 WAV recordings converted losslessly to FLAC; `sounds/fg/CREDITS.md` lists every file
with the SHA-256 of its source and `sounds/fg/SOUNDS-IMPORT.md` what was imported, disabled or superseded. Copyright as
above (Josh Davidson, Jonathan Redpath and the A320-family contributors); **GPL-2.0-only**, like the source.
`sounds/a320.json` is WingSim's: the physical sources (CFM56-5B fan, buzzsaw, jet, core; airframe; ground; weather) are
synthesised from published data, and its patches calibrate the kept FlightGear recordings to sound pressure levels.
