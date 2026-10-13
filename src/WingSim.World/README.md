# WingSim.World

The ground the aircraft moves over: terrain, surface layers, cities and airports. No MonoGame; the renderer
(`WingSim.Engine`) draws what this project describes.

## Main types

- `GlobalWorld` — the `IGroundProvider` the physics queries (terrain tiles, airports, surface type).
- `Terrain/` — global terrain tiles (`TerrainTileCache`, `TerrainTile`), sources and streaming; `Layers/` — imagery,
  land cover, water and night-light layers.
- `City/` — OSM city buildings streamed from baked tiles.
- `Airports/` — see `docs/CODEMAP.md` (Airports):
  - `AirportFeatures` (what OSM says), `AirportLayout` (runways, elevation, `PavementGeometry`);
  - `StandEnvelope` (the parked aircraft and its Annex 14 clearance), `ApronInference` (the apron OSM leaves out
    around the stands);
  - `AirportLightingGenerator`, `ApronFloodlighting`, `AirportFurniture`, `RunwayLineUp`;
  - `Osm/` (Overpass client and extractor), `Database/` (OurAirports catalog), `Geometry/` (polygons, distance
    fields, stroke font).

## Dependencies

`WingSim.Core`, `WingSim.Physics` (the `IGroundProvider` contract).
