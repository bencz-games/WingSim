# Credits

WingSim is a private project: its own code, tools, shaders and data are all rights reserved (see `LICENSE`) and are
not distributed. Third-party assets, libraries and data keep their own licences, listed below. They are used
privately, and this list is what must be checked before any build is ever shared.

Third-party assets used by WingSim. Every asset folder keeps its own `CREDITS.md` next to the source files.

- Boeing 737 MAX 8 3D model by **SAIMON584Models**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/boeing-737-max-8-free-3d-model-80c51245df4f4856a8deb21a45055617
  (modified: re-scaled, split into animated parts, rigged for wing flex, PBR materials and
  procedurally baked textures — AO, panel/rivet normal maps, weathering — generated from the model).
- Boeing KC-46A Pegasus 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/boeing-kc-46a-pegasus-e6520680689c47f58e1c742b3bb11150
- Boeing KC-135R Stratotanker 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/boeing-kc-135r-stratotanker-86f1e11310e546db9bf323fa1a62f069
  (modified: re-scaled, wing span corrected, split into animated parts incl. the refuelling boom, rigged for
  wing flex; `data/aircraft/kc135r`, archived in the git tag `aircraft-archive-2026-10-15`).
- Boeing E-3A Sentry AWACS 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/boeing-e-3a-sentry-awacs-ea83f2a9677d42dab9b3f53eddd3562e
  (modified: re-oriented, re-scaled, rotodome and gear legs re-proportioned, split into animated parts incl.
  the rotating rotodome, rigged for wing flex; `data/aircraft/e3a`, archived in the git tag `aircraft-archive-2026-10-15`).
- Grumman E-2D Advanced Hawkeye 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/grumman-e-2d-advanced-hawkeye-0082cf8f15044cfd80ebd4e11b96789d
  (modified: re-scaled, outer wing panels, propellers and rotodome corrected to the published dimensions, split
  into animated parts incl. the rotodome, Sto-Wing fold and arresting hook; `data/aircraft/e2d`, archived in the git tag `aircraft-archive-2026-10-15`).
- Lockheed P-3 Orion (VP-11) 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/lockheed-p-3-orion-vp-11-66f5f500267e43cbaee979abe76b1407
  (modified: re-scaled, wing span, fuselage section, fin, propellers and landing gear corrected to the published
  P-3C dimensions, split into animated parts; `data/aircraft/p3c`, archived in the git tag `aircraft-archive-2026-10-15`).
- McDonnell Douglas KC-10A Extender 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/mcdonnell-douglas-kc-10a-extender-559b98176d224eada43136fee44ea07b
- Yale Bright Star Catalogue, 5th Revised Ed. (Hoffleit & Warren 1991; NASA ADC, distributed by CDS as
  catalogue V/50, https://cdsarc.cds.unistra.fr/viz-bin/cat/V/50) — positions, V magnitudes and B−V of
  the 9 096 naked-eye stars, embedded in `src/WingSim.Environment/Celestial/BrightStarData.cs` by
  `tools/starcatalog/convert_bsc5.py`. Factual astronomical data published by NASA's Astronomical Data
  Center without copyright restrictions; acknowledged here as requested by CDS.
- Ground and pavement photoscans (Asphalt 015, Asphalt 026 A, Concrete 047 A, Grass 004, Ground 037) from
  **ambientCG** (https://ambientcg.com) by Lennart Demes, CC0 1.0 — processed by
  `tools/textures/prepare_ground_textures.py`; see `src/WingSim.Game/Content/Textures/Ground/CREDITS.md`.
- SMAA area and search textures and shader (Jimenez, Echevarria, Sousa, Gutierrez, "SMAA: Enhanced
  Subpixel Morphological Antialiasing", 2012), MIT licence — https://github.com/iryoku/smaa; tables in
  `src/WingSim.Engine/Graphics/Post/Smaa/` (see its `CREDITS.md`), shader adapted in
  `src/WingSim.Shaders/Passes/PostSmaa.fx`.
- **AMD FidelityFX Super Resolution 1** (EASU and RCAS, Timothy Lottes, Advanced Micro Devices, 2021), MIT licence —
  https://github.com/GPUOpen-Effects/FidelityFX-FSR (`ffx-fsr/ffx_fsr1.h`); ported to SM 6.0 in
  `src/WingSim.Shaders/Passes/PostFsr.fx` (see `src/WingSim.Shaders/CREDITS.md`).
- Airports, runways, navaids and frequencies from **OurAirports** (https://ourairports.com,
  https://davidmegginson.github.io/ourairports-data/), released into the public domain. Downloaded at run
  time into the user data directory and compiled into `airports.wsad`; a small extract is the test fixture
  `tests/WingSim.Tests/Data/OurAirports` (see its `CREDITS.md`).
- Airport layouts (taxiways, aprons, stands, holding positions, buildings) from **OpenStreetMap**,
  © OpenStreetMap contributors, available under the Open Database License (ODbL 1.0,
  https://www.openstreetmap.org/copyright). Fetched per airport through the Overpass API at run time and
  cached in the user data directory (the cache is a derived database and stays under the ODbL); no OSM
  data is distributed in this repository.
- **Inter** typeface (Regular, SemiBold, Bold) by Rasmus Andersson and the Inter Project Authors, SIL Open
  Font License 1.1 — https://github.com/rsms/inter (v4.1); `src/WingSim.Game/Content/Fonts/Inter/` with its
  `LICENSE.txt` and `CREDITS.md`. Rasterised at run time into the UI's signed-distance-field atlas.
- **Material Icons** by Google, Apache License 2.0 — https://github.com/google/material-design-icons;
  `src/WingSim.Game/Content/Fonts/MaterialIcons/` with its `LICENSE` and `CREDITS.md`.
- **StbTrueTypeSharp** (Roman Shapiro, MIT; C# port of Sean Barrett's public-domain stb_truetype) — TrueType
  parsing, kerning and signed-distance-field glyphs for the UI text (NuGet package).
- **MonoGame** v3.8.6 (MonoGame Foundation, Microsoft Public License, `monogame/LICENSE-MonoGame.txt`) — WingSim's
  fork in `monogame/`, source vendored with WingSim's changes: the framework (`monogame/framework`, C#, with the
  StbImageSharp and StbImageWriteSharp ports of stb, public domain / MIT or Unlicense; `monogame/framework/CREDITS.md`)
  and the native runtime (`monogame/runtime`, with volk and VulkanMemoryAllocator (MIT), the Vulkan headers
  (Apache-2.0/MIT), stb (MIT/public domain), and SDL2 and FAudio (zlib) linked in; `monogame/runtime/CREDITS.md`),
  and the effect processor (`monogame/pipeline`, with CppNet, Apache-2.0; `monogame/pipeline/CREDITS.md`).
  The content builder task and the MGCB tool are MonoGame's NuGet packages; the tool carries the DirectX Shader
  Compiler with its LLVM, MIT and Microsoft licence texts.
- Aircraft selection thumbnails (`data/aircraft/*/thumbnail.png`) are renders of each package's model in the
  simulator and carry that model's licence and attribution (see each package's `CREDITS.md`).

- **FlightGear A320 family** (IDG / legoboyvdlp, https://github.com/legoboyvdlp/A320-family; © 2025 Josh Davidson,
  Jonathan Redpath, merspieler, Matthew Maring, Thorsten Herrmann, Semir Gebran), licensed under the **GNU GPL
  version 2 only** (no "or later"): its JSBSim system files and FlightGear property rules, translated by
  `tools/fgimport` into `data/aircraft/a320-214/systems/` and the validation data of
  `tests/WingSim.Tests/Data/A320Systems/` (research 14 A2), and its 3D model (airframe, four engine types, flight deck,
  textures with the SWISS HB-JLS livery, animations and cockpit) converted by `tools/blender/fgconvert` into
  `data/aircraft/a320-214/model/`, `animations.json` and `cockpit.json` (research 14 E1; modified: re-framed, merged by
  material, PBR, wing rig, light IDs, pick volumes), and its sound XML and 32 recordings imported by `tools/fgimport sounds`
into `data/aircraft/a320-214/sounds/fg/` (research 14 E2; FLAC, lossless). Airline marks in the liveries belong to their owners. The derived
  files keep GPL-2.0-only: sharing a build that includes them would require offering them (and their sources) under
  GPL-2.0. See
  `data/aircraft/a320-214/CREDITS.md`.
- **FlightGear Boeing 737-800** (FGAddon `Boeing-737-800`; David Culp, Syd Adams, Innis Cunningham, Michael Soitanen),
  GNU GPL version 2 (its `LICENSE`): seven sound recordings (fire bell, flaps, gear, reverser, rumble, stall, trim)
  converted to FLAC by `tools/fgimport convert` into `data/aircraft/b737-max8/sounds/fg/` (research 14 E2). They keep
  the GPL; see `data/aircraft/b737-max8/CREDITS.md`.
- **JSBSim** (JSBSim-Team, LGPL-2.1, https://github.com/JSBSim-Team/jsbsim): the reference for the flight model and
  the systems runtime. Its algorithms are re-implemented, never copied (`docs/research/06-jsbsim-referencia.md` §6);
  the PyPI package (1.3.2) is run offline by `tools/validation/jsbsim/` to record reference responses for tests
  (`B737EngineOutTests`, `tests/WingSim.Tests/Data/A320Systems/*.trace.gz`). JSBSim 1.3.2's `aircraft/737/737.xml` is
  copied verbatim into `tests/WingSim.Tests/Data/JsbsimScripts` (LGPL-2.1, its `CREDITS.md`): the aircraft the script
  converter's test script is written for (its gear contacts name `gear/unit[i]`).
- **FlightGear and SimGear** sources (GPL-2.0-or-later; `src/Autopilot`, `simgear/props/condition.cxx`,
  `simgear/structure/SGExpression.cxx`, `simgear/misc/inputvalue.cxx`): read for the semantics of the property rules
  that `WingSim.Systems` re-implements — algorithms only, no code. Since 2026-10-16 the owner keeps the full
  `flightgear`, `simgear` (LGPL-2.0) and `terragear` (GPL-2.0) trees in `references/FlightGear` (git-ignored) as a
  reference for rendering, world generation, environment, avionics, traffic and sound: studied and cited, never copied.

- **Clear-sky spectral data** in `src/WingSim.Environment/Celestial/SpectralSampling.cs`: the extraterrestrial solar
  spectral irradiance and the ozone absorption cross-sections (Serdyuchenko et al. 2014, 293 K) at 10 nm from 360 to
  830 nm, as tabulated in Eric Bruneton's "Precomputed Atmospheric Scattering" demo (BSD-3-Clause,
  https://github.com/ebruneton/precomputed_atmospheric_scattering); the CIE 1931 colour-matching functions by the
  analytic fit of Wyman, Sloan & Shirley 2013 (JCGT 2(2)). Measured data and published formulas; no code copied.

## World data (downloaded at run time, never committed; see docs/WORLD_DATA.md §6 and §8)

- **Copernicus DEM GLO-30 and GLO-90** — © DLR e.V. 2010–2014 and © Airbus Defence and Space GmbH
  2014–2018, provided under COPERNICUS by the European Union and ESA; all rights reserved. Free licence with
  attribution (https://spacedata.copernicus.eu/documents/20123/122407/GEO1988-CopernicusDEM-SPE-002_ProductHandbook_I5.0+%281%29.pdf),
  read from the AWS Open Data buckets `copernicus-dem-30m` / `copernicus-dem-90m`. Terrain heights from
  levels 8 upwards.
- **ETOPO 2022 Global Relief Model** (NOAA National Centers for Environmental Information, 2022,
  doi:10.25921/fd45-gt74), public domain — 60″ and 15″ surface elevation (coarse levels, bathymetry) and the
  60″ EGM2008 geoid grid.
- **EGM2008** geoid (U.S. National Geospatial-Intelligence Agency), public domain, through the ETOPO 2022
  geoid grid. Reference undulations of the geoid tests computed with GeographicLib's GeoidEval
  (C. F. F. Karney, MIT licence; values only, no code).
- **World Magnetic Model WMM2025** (NOAA NCEI and BGS, 2024), public domain (U.S. Government work):
  coefficients `src/WingSim.Core/Geodesy/WMM2025.COF` and the test values
  `tests/WingSim.Tests/Data/Wmm/WMM2025_TestValues.txt`, from https://www.ncei.noaa.gov/products/world-magnetic-model.
- **NASA TM-2015-218675 EOM check cases** (D. G. Murri, E. B. Jackson, R. O. Shelton, *Check-Cases for Verification
  of 6-Degree-of-Freedom Flight Vehicle Simulations*, NASA Engineering and Safety Center, 2015), public domain (U.S.
  Government work): envelopes of the published simulations of atmospheric cases 1–3 in
  `tests/WingSim.Tests/Data/NasaEom2015/`, reduced from https://nescacademy.nasa.gov/flightsim/2015 by
  `tools/validation/nasa_eom/make_envelope.py`.
- **OurAirports** (public domain) and **OpenStreetMap** (ODbL) airports: see above.
  The offline/test stub `src/WingSim.World/Airports/SyntheticAirportCatalog.cs` uses SBGR runway
  10L's OurAirports threshold, heading and length.
- **OurAirports** (public domain) — SBGR runway 10L threshold, heading and length for the synthetic
  aerodrome's site (`src/WingSim.World/Airports/SyntheticAirportCatalog.cs`).
- **Sentinel-2 L2A** imagery (workstream W2, §8) — "Contains modified Copernicus Sentinel data 2019–2024",
  processed by ESA; free and open under the Copernicus data licence (attribution). Read as Cloud-Optimized
  GeoTIFFs from the AWS Open Data bucket `sentinel-cogs` through the Earth Search STAC API (Element 84,
  https://earth-search.aws.element84.com/v1). Mosaic, haze removal and tiling are WingSim's own
  (`tools/worldgen imagery`). EOX's *Sentinel-2 cloudless 2016* (CC-BY 4.0) was considered and not used: its
  tile service is rate-limited and its terms cover neither bulk nor offline use (offline maps are a paid EOX
  product), and the later years are CC-BY-NC-SA, incompatible with WingSim's GPL.
- **ESA WorldCover 10 m 2021 v200** — © ESA WorldCover project 2021 / Contains modified Copernicus Sentinel
  data (2021) processed by the ESA WorldCover consortium, CC-BY 4.0 (https://esa-worldcover.org); AWS Open
  Data bucket `esa-worldcover`. Land classes and inland water of the surface layer.
- **OpenStreetMap water polygons** (osmdata.openstreetmap.de, "water-polygons-split-4326") — © OpenStreetMap
  contributors, Open Database Licence 1.0 (https://www.openstreetmap.org/copyright). The coastline of the
  surface layer; the tiles derived from it are built on the user's machine and not redistributed.
- **OpenStreetMap** buildings, building parts, roads, railways, bridges and landmark nodes for the 3D city
  layer (workstream CITY, docs/WORLD_DATA.md §9) — © OpenStreetMap contributors, Open Database Licence 1.0
  (https://www.openstreetmap.org/copyright). Read offline by `tools/worldgen city` from regional `.osm.pbf`
  extracts (Geofabrik, https://download.geofabrik.de, or OpenStreetMap France, https://download.openstreetmap.fr;
  same data, same licence) with WingSim's own PBF reader; the city tiles are a derived database, built on the
  user's machine, kept under the ODbL and never redistributed with WingSim. Procedural infill buildings are marked
  synthetic and are not OSM data.
- **NASA Black Marble 2016** night lights (NASA Earth Observatory, VIIRS day/night band; Román et al. 2018,
  Remote Sensing of Environment 210), public domain: the grey-scale 15″ global composite, inverted to radiance
  for the night-light layer.
- **NASA Blue Marble: Next Generation** (NASA Earth Observatory; Stöckli, Vermote, Saleous, Simmon & Herring
  2005, "The Blue Marble Next Generation — A true color earth dataset including seasonal dynamics from MODIS"),
  public domain: the July 2004 base map at 15″, colour-calibrated to the Sentinel-2 albedo, as the global
  imagery of levels 4–6 outside the baked regions.
- **OpenStreetMap** summit nodes (`natural=peak` with `ele`), © OpenStreetMap contributors, ODbL 1.0: surveyed
  summit heights that correct the DEM where the radar cuts a monolith short (Sugarloaf, Corcovado); read from
  `sources/summits/*.csv` on the user's machine, not redistributed.
- Water-surface statistics after Pierson & Moskowitz (1964), Cox & Munk (1954), Monahan & O'Muircheartaigh
  (1980) and Tessendorf (2001); Transverse Mercator after Karney (2011); distance transform after Felzenszwalb
  & Huttenlocher (2012); dark-object haze removal after Chavez (1988) — algorithms only, no code.
- **StbImageWriteSharp** (Roman Shapiro, MIT; C# port of Sean Barrett's public-domain stb_image_write) — JPEG
  encoding of the imagery tiles in `tools/worldgen` (NuGet package).
- Live weather (optional, "Real weather (METAR)"): METAR/TAF from the **NOAA Aviation Weather Center**
  (https://aviationweather.gov/data/api/, US Government work, public domain), fetched at run time and cached
  locally; recorded sample responses under `tests/WingSim.Tests/Fixtures/Weather` for tests.
- Winds and temperatures aloft for live weather: **Open-Meteo** pressure-level forecast (https://open-meteo.com,
  data under CC BY 4.0, attribution shown with the weather; the free API is for non-commercial use — a
  commercial distribution must use the self-hosted Open-Meteo server or another source). Fetched at run time
  only, nothing is redistributed; without it a climatological estimate is used.
- 4D weather field for real weather (research 14 B1): **NOAA/NCEP Global Forecast System (GFS) 0.25°**, from the
  NOMADS grib filter (https://nomads.ncep.noaa.gov) or NOAA's Open Data bucket on AWS (`noaa-gfs-bdp-pds`), US
  Government work, public domain (NOAA asks for attribution and that no endorsement be implied; the menus show
  "Weather field: NOAA/NCEP GFS"). Fetched at run time into `data/cache/weather/gfs`, never committed, except the small
  test subsets in `tests/WingSim.Tests/Fixtures/Weather/Gfs` and `Igra` (README there).
- Alternative weather field: **ECMWF Open Data**, IFS 0.25° (https://data.ecmwf.int, © ECMWF, licensed under
  CC BY 4.0, https://creativecommons.org/licenses/by/4.0/; the attribution "© ECMWF, CC BY 4.0" is shown with the
  weather whenever it is used; the data is cropped and cached, unchanged in content, in `data/cache/weather/ecmwf`,
  never committed or redistributed).
- Radiosonde validation data: **Integrated Global Radiosonde Archive (IGRA) v2** (Durre et al., NOAA NCEI;
  https://www.ncei.noaa.gov/products/weather-balloon/integrated-global-radiosonde-archive), public domain: six
  days of ascents at SBMT, SBGL and Pittsburgh in `tests/WingSim.Tests/Fixtures/Weather/Igra`.
- GRIB2 and CCSDS decoding are WingSim's own code, written from WMO-No. 306 (FM 92 GRIB edition 2) and CCSDS
  121.0-B-3; **ecCodes** (ECMWF, Apache-2.0) was used only as an external tool to produce the fixtures' reference
  values (`tools/validation/weather/make_fixtures.py`) and is not linked or distributed.

## Rotorcraft source art (not converted yet; research 14 R1)

- **Sikorsky CH-53E Sea Stallion** and **Bell Boeing V-22 Osprey**, both by Muhamad Mirza Arrafi on Sketchfab,
  CC-BY-4.0, attribution required. They live in `assets/aircraft/Sikorsky-CH53e/` and `assets/aircraft/v-22-osprey/`,
  which are not versioned; the sources and links are in each folder's `CREDITS.md`.
- **FlightGear V-22 Osprey** (`assets/aircraft/FlightGear/V22-Osprey`, FGAddon) by Emmanuel Baranger (3D/FDM/systems),
  Maik Justus (FDM), Oliver Thurau (3D and FDM upgrade) and Paolo Amoroso (3D details), GPL-2.0 (its `COPYING`).
  It has a 3D cockpit, about 600 animations, sounds and a YASim FDM (WingSim keeps its own rotor model, research 14 R1).
- **FlightGear Sikorsky S-92** (`assets/aircraft/FlightGear/Sikorsky-S92`, FGAddon) by Emmanuel Baranger (3D/FDM),
  GPL-2.0 (its `COPYING`). It has a 3D cockpit, about 350 animations, sounds and a YASim FDM.
