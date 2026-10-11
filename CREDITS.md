# Credits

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
- Lockheed P-3 Orion (VP-11) 3D model by **Muhamad Mirza Arrafi**, licensed under CC-BY-4.0 —
  https://sketchfab.com/3d-models/lockheed-p-3-orion-vp-11-66f5f500267e43cbaee979abe76b1407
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
