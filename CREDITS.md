# Credits

WingSim's own code, tools, shaders and data are licensed under the **GNU General Public License, version 2 or
(at your option) any later version** (`GPL-2.0-or-later`, see `LICENSE`). Third-party assets and data keep
their own licences, listed below; they are distributed alongside WingSim, not relicensed.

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
  wing flex; `data/aircraft/kc135r`).
- Boeing E-3A Sentry AWACS 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/boeing-e-3a-sentry-awacs-ea83f2a9677d42dab9b3f53eddd3562e
  (modified: re-oriented, re-scaled, rotodome and gear legs re-proportioned, split into animated parts incl.
  the rotating rotodome, rigged for wing flex; `data/aircraft/e3a`).
- Grumman E-2D Advanced Hawkeye 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/grumman-e-2d-advanced-hawkeye-0082cf8f15044cfd80ebd4e11b96789d
  (modified: re-scaled, outer wing panels, propellers and rotodome corrected to the published dimensions, split
  into animated parts incl. the rotodome, Sto-Wing fold and arresting hook; `data/aircraft/e2d`).
- Lockheed P-3 Orion (VP-11) 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/lockheed-p-3-orion-vp-11-66f5f500267e43cbaee979abe76b1407
  (modified: re-scaled, wing span, fuselage section, fin, propellers and landing gear corrected to the published
  P-3C dimensions, split into animated parts; `data/aircraft/p3c`).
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
  `src/WingSim.Game/Content/Shaders/PostSmaa.fx`.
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
- Aircraft selection thumbnails (`data/aircraft/*/thumbnail.png`) are renders of each package's model in the
  simulator and carry that model's licence and attribution (see each package's `CREDITS.md`).

## World data (downloaded at run time, never committed; see docs/WORLD_DATA.md §6)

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
- **OurAirports** (public domain) and **OpenStreetMap** (ODbL) airports: see above.
  The offline/test stub `src/WingSim.World/Airports/SyntheticAirportCatalog.cs` uses SBGR runway
  10L's OurAirports threshold, heading and length.
- **OurAirports** (public domain) — SBGR runway 10L threshold, heading and length for the synthetic
  aerodrome's site (`src/WingSim.World/Airports/SyntheticAirportCatalog.cs`).
- Live weather (optional, "Real weather (METAR)"): METAR/TAF from the **NOAA Aviation Weather Center**
  (https://aviationweather.gov/data/api/, US Government work, public domain), fetched at run time and cached
  locally; recorded sample responses under `tests/WingSim.Tests/Fixtures/Weather` for tests.
- Winds and temperatures aloft for live weather: **Open-Meteo** pressure-level forecast (https://open-meteo.com,
  data under CC BY 4.0, attribution shown with the weather; the free API is for non-commercial use — a
  commercial distribution must use the self-hosted Open-Meteo server or another source). Fetched at run time
  only, nothing is redistributed; without it a climatological estimate is used.
