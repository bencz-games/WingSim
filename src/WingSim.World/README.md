# WingSim.World

The ground: global terrain tiles and their streaming, satellite imagery and land-cover layers, airports (database,
layouts, pavement geometry, lights, furniture), city buildings, and the `IGroundProvider` implementations the physics
queries. **Physics = render**: the wheels roll on the same tiles, flattening and triangles the renderer draws.
No MonoGame here: GPU upload of these data is in `WingSim.Engine/Graphics/{Terrain,Airport,City}`.

## Main types

**Ground providers (what the physics asks)**

| Type | File | Role |
|---|---|---|
| `GlobalWorld` | `GlobalWorld.cs` | The planet: airport surfaces where they exist, otherwise streamed terrain; water and land class decide `SurfaceType`. Always answers (finest resident tile, else the ellipsoid). `DeterministicPhysics`: the physics reads a ground chosen from the state alone (coarsest level above 3 km, else the finest level with data, loaded synchronously with `TerrainTileCache.FinestBlocking`/`SurfaceTileCache.FinestBlocking`), never what has streamed in. `Geoid` answers `IGroundProvider.GeoidUndulation` (MSL for the physics' air). |
| `FlatAirportWorld`, `Runway` | `FlatAirportWorld.cs` | Flat plane with runways (optional gradient): the test world of `SimHarness`. |
| `AirportWorld` | `AirportWorld.cs` | Streamed airports on a smooth base terrain (pre-DEM provider, still used without terrain tiles). |

**Terrain** (`Terrain/`)

| Type | Role |
|---|---|
| `TileId`, `TerrainGrid` | Tile addressing (levels, lat/lon bounds). |
| `TerrainTile`, `TerrainTileCodec`, `TerrainTileStore`, `TerrainTileCache` | Height tiles on disk (`data/world/tiles`), decoding, lock-free in-memory cache with background loading. |
| `IGeoid` (`Egm2008Geoid`, `ZeroGeoid`) | Geoid undulation: MSL ↔ ellipsoid heights. Reaches the flight model through `IGroundProvider.GeoidUndulation` (`GlobalWorld`/`AirportWorld.Geoid`, `FlatAirportWorld.Undulation`). |
| `ITerrainFlattening`, `IAirportSurfaces` | Contracts by which airports flatten terrain and supply pavement surfaces. |
| `Sources/*` (`CopernicusDem`, `EtopoGrid`, `GeoRaster`, `TiffFile`, `HttpRangeReader`, `TerrainTileBuilder`, `SummitCorrections`) | Building tiles from Copernicus/ETOPO GeoTIFFs (used by `tools/worldgen` and on demand). |
| `Layers/*` (`SurfaceTile`, `SurfaceTileCache`, `TerrainLayers`, `LandClass`, `NightLightField`, `ImageryAlbedoReader`) | Imagery albedo, land cover, water, night lights per tile (workstream W2). |
| `Layers/Sources/*` (`Sentinel2Mosaic`, `Sentinel2Catalog`, `WorldCoverDataset`, `OsmWaterPolygons`, `RoadNetwork`, `SurfaceTileBuilder`) | Offline sources of the layers. |

**Airports** (`Airports/`)

| Type | Role |
|---|---|
| `IAirportCatalog`, `AirportInfo`, `SyntheticAirportCatalog` | What the menus list (search, runways, stands, diagram, frequencies, and the map markers `Markers`/`MarkerInfo`/`MarkerOf`: a marker picked on the globe is the same record the search returns); `Database/AirportCatalog` is the OurAirports implementation. |
| `AirportMarkerSet`, `AirportMarkerClass` | Every airport for a map as structure-of-arrays (position, class: large, medium, airfield, unpaved strip, seaplane base, heliport; label priority; code, name) with a 1° grid per class; allocation-free box queries. |
| `RunwayInUse` | The departure runway end for a surface wind: the largest headwind (a longer runway breaks near ties), the preferential runway below 5 kt, never a landing-only end. |
| `Database/AirportDatabase`, `AirportDatabaseBuilder`, `AirportDataStore`, `CsvReader`, `FrequencyEntry` | OurAirports CSV → compact database (format 2, `airports-v2.wsad`: with every airport's frequencies). |
| `Osm/OsmAirportExtractor`, `OsmData`, `OverpassClient` | OSM aeroway features (runways, taxiways, aprons, stands). |
| `Packages/AirportPackage`, `AirportPackageLibrary` | Curated airport packages (`data/airports`) overriding data. |
| `AirportLayout`, `RunwayLayout`, `AirportLayoutFactory`, `AirportElevationModel` | One airport's runways/taxiways/aprons and profiles. |
| `PavementGeometry`, `PavementElement`, `RunwayMarkings`, `SurfaceRoughness` | Pavement polygons, fillets, markings by ICAO Annex 14, runway roughness. |
| `AirportLightingGenerator`, `AirportLight`, `Papi`, `ApronFloodlighting`, `AirportLightingControl` | Aeronautical ground lights (edge, centreline, ALS, PAPI) and apron floodlights. |
| `AirportFurniture` (`SignArray`, `LocalizerArray`, `GlideSlopeMast`, …) | Signs, ILS antennas, ALS structures, fences. |
| `LoadedAirport`, `AirportSet`, `AirportStreamer`, `AirportWorldFactory` | Airports in memory around the viewer, swapped atomically; surface queries and flattening. |
| `RunwayLineUp`, `PlanPoint`, `GroundCurvature` | Line-up positions and planar helpers. |
| `StandEnvelope`, `ApronInference` | The parked aircraft and its Annex 14 clearance; the apron OSM leaves out around the stands (morphological closing). |

**City** (`City/`)

| Type | Role |
|---|---|
| `CityTileStore`, `CityTileCodec`, `CityTileCache` | Baked building tiles (`data/world/city`), shared by renderer and physics obstacles. |
| `CityBaker`, `CityInfill`, `BuildingHeights`, `BuildingTags`, `StoreyStatistics`, `FootprintGeometry` | OSM buildings → baked tiles with estimated heights. |
| `Osm/OsmPbfReader`, `Osm/CityExtractor` | OSM PBF reading and feature extraction. |
| `CityObstacles`, `CityAirportExclusion`, `CityAirportCheck`, `LandmarkModels` | Obstacles for physics, airport keep-out, landmark replacements. |

**Radio navigation** (`Navigation/`, research 14 A4 §6.1)

| Type | Role |
|---|---|
| `NavaidDatabase` | The stations: VOR, DME (VOR-DME, VORTAC, TACAN, stand-alone), NDB from OurAirports' `navaids.csv` (public domain; service ranges by class, FAA AIM 1-1-8 / 1-1-2), and ILS localizer and glide slope synthesized from a runway end (no free ILS database outside the FAA CIFP: frequency marked unpublished). Indexed by band and frequency, allocation-free reads. |
| `RadioEnvironment` | `Core/Navigation/IRadioEnvironment` over a `NavaidDatabase` and an `IGroundProvider`: tuning, and the path from a station to a receiver: line of sight sampled every ≈ 1 km over the DSM with the 4/3 Earth radius, knife-edge diffraction loss (ITU-R P.526, Deygout, up to three edges), cached per receiver until it moves 500 m. |

## Dependencies

`WingSim.Core`, `WingSim.Physics` (for `IGroundProvider`, `GroundSample`, `SurfaceType`), StbImageSharp. Network
access (Overpass, HTTP range reads, Sentinel-2 catalogue, OurAirports) lives here and in `tools/worldgen`.

## Where to start reading

`GlobalWorld.cs` (the ground query), then `Terrain/TerrainTileCache.cs` and `Airports/AirportStreamer.cs`. Data
strategy: `docs/WORLD_DATA.md`. Tests: `TerrainTests`, `WorldLayerTests`, `AirportDataTests`, `AirportLayoutTests`,
`AirportFurnitureTests`, `AirportPackageTests`, `AirportCatalogTests`, `AirportScaleTests`, `CityTests`,
`CityAirportTests`, `RunwayLineUpTests`, `Sensors/NavRadioTests` (navaids and the radio environment).
