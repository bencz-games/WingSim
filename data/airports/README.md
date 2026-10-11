# Airport packages

One folder per airport (`<ICAO>/airport.json`) refines what the open data (OurAirports, OpenStreetMap)
cannot say. Everything is optional: a field left out keeps the value derived from the open data. See
docs/WORLD_DATA.md §7 for the pipeline.

```jsonc
{
  "icao": "VNLK",
  "name": "…", "notes": "…", "sources": [ "…" ],   // mark estimates with [est]
  "useOsm": true,                // false: ignore the OSM extract (synthesised taxiways)
  "fieldElevationFt": 9334,      // plan height (MSL; converted with the EGM2008 geoid)
  "terrainFlatMarginM": 30,      // terrain kept at airport height beyond the pavement and strips
  "terrainBlendRingM": 300,      // blend back to the natural relief (small at cliffs)
  "runways": [
    {
      "ends": [ "06", "24" ],    // matched to OurAirports; the profile starts at the first end
      "lengthM": 527, "widthM": 30, "surface": "asphalt", "lighted": false,
      "profile": [ { "distanceM": 0, "elevationFt": 9134 }, … ],   // ≥ 2 points, monotone cubic between them
      "crownSlopePct": 1.0,      // either side of the centre line
      "crossSlopePct": 0,        // one-way, + = right side (seen from the first end) lower
      "roughnessIri": 3.5,       // International Roughness Index, m/km (felt by the gear)
      "endSettings": {
        "06": { "markings": "visual|nonPrecision|precision|none", "approach": "none|malsr|alsf2",
                "papiUnits": 4, "glidePathDeg": 3.0, "displacedThresholdM": 0, "touchdownZoneLights": false,
                "takeoff": true, "landing": true }   // one-way runways: Lukla 06 "takeoff": false, 24 "landing": false
      }
    }
  ]
}
```

Packages are data, never code, and stay within the licences of their sources (record them in `sources`).
