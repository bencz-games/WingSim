# Star catalogue

`convert_bsc5.py` converts the **Yale Bright Star Catalogue, 5th Revised Ed.** (Hoffleit, D. &
Warren Jr., W. H., 1991, NASA Astronomical Data Center; CDS catalogue V/50,
https://cdsarc.cds.unistra.fr/ftp/V/50/) into `src/WingSim.Environment/Celestial/BrightStarData.cs`.
Only J2000 position, V magnitude and B−V are kept. The catalogue is factual scientific data distributed
by NASA ADC/CDS without copyright restrictions; this file is the acknowledgement CDS asks for.

Regenerate:

```bash
curl -O https://cdsarc.cds.unistra.fr/ftp/V/50/catalog.gz
python3 -I tools/starcatalog/convert_bsc5.py catalog.gz > src/WingSim.Environment/Celestial/BrightStarData.cs
```
