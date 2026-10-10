# Ground and pavement textures

All source photoscans are from **ambientCG** (https://ambientcg.com) by Lennart Demes, released under
**CC0 1.0 Universal** (public domain dedication; https://docs.ambientcg.com/license/). Attribution is not
required; it is recorded here for provenance.

| File(s) | ambientCG asset | Source URL |
|---|---|---|
| `asphalt_albedo.jpg`, `asphalt_n.jpg` (RG), `asphalt_orh.jpg` | Asphalt 015 | https://ambientcg.com/view?id=Asphalt015 (download `https://ambientcg.com/get?file=Asphalt015_2K-JPG.zip`) |
| `asphalt_n.jpg` (B: sealed-crack mask) | Asphalt 026 A (displacement map) | https://ambientcg.com/view?id=Asphalt026A |
| `concrete_albedo.jpg`, `concrete_n.jpg`, `concrete_orh.jpg` | Concrete 047 A | https://ambientcg.com/view?id=Concrete047A |
| `grass_albedo.jpg`, `grass_n.jpg`, `grass_orh.jpg` | Grass 004 | https://ambientcg.com/view?id=Grass004 |
| `grassdirt_albedo.jpg`, `grassdirt_orh.jpg` | Ground 037 | https://ambientcg.com/view?id=Ground037 |

Modifications (reproducible with `tools/textures/prepare_ground_textures.py`): resized to power-of-two
(2048² colour, 1024² data), large-scale shading flattened, mean linear albedo calibrated to measured
broadband values, maps repacked (`_orh` = ambient occlusion, roughness, height; crack mask derived from a
band-passed displacement map).
