# tools/fgaddon

FlightGear's official aircraft repository (FGAddon, SVN on SourceForge) as a source of aircraft art, animations,
cockpits, sounds and systems for WingSim packages (research 13 §31, research 15).

- `inventory.py OUT.csv`: reads only each aircraft's top-level `*-set.xml` (and its top-level includes) over HTTPS and
  writes the FlightGear ratings (FDM, systems, cockpit, model, 0–5), FDM type, status, authors and description, ranked.
  The result is kept in `docs/research/data/fgaddon-inventory.csv`. It takes a few minutes and a few MB.
- `selection.txt`: the curated list (about 40 aircraft, each with the reason it was chosen).
- `fetch.sh [LIST]`: exports the aircraft of LIST (or every one without it) into `assets/aircraft/FlightGear/<name>` (git-ignored). It is resumable, never
  overwrites a folder it did not create (the owner's git checkouts, such as `A320-family`, `MD-11` and `MD-80`), and
  runs at low priority. Progress is logged in `assets/aircraft/FlightGear/_fgaddon_fetch.log`.

Nothing downloaded here is versioned. Licences are per aircraft (mostly GPL-2.0, its `COPYING`/`LICENSE`); WingSim is
private (CLAUDE.md "Assets and licences"), but a package made from an aircraft lists it in `CREDITS.md`.
