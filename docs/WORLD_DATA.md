# Mundo, terreno e aeroportos: estratégia com dados abertos

Objetivo: o planeta inteiro, gerado por **ferramentas offline** a partir de dados abertos e
transmitido em **tiles** durante o voo. Nada é feito à mão, salvo refinamentos opcionais por aeroporto.

## 1. Fontes de dados

| Camada | Fonte | Resolução | Licença | Observação |
|---|---|---|---|---|
| Relevo (global) | **Copernicus DEM GLO-30** | 30 m | uso livre, atribuição (ESA) | melhor DEM global aberto |
| Relevo (alternativa) | NASADEM / SRTM v3 | 30 m | domínio público (NASA) | buracos preenchidos no NASADEM |
| Batimetria e costa | GEBCO 2024 | ~450 m | domínio público | oceano e lagos grandes |
| Imagem de satélite | **Sentinel-2 cloudless 2016 (EOX)** | 10 m | CC-BY 4.0 | as versões mais novas são NC; usar a 2016 ou montar o mosaico do Sentinel-2 L2A |
| Imagem (EUA) | NAIP | 0,6–1 m | domínio público | alta resolução só nos EUA |
| Uso do solo | **ESA WorldCover** | 10 m | CC-BY 4.0 | floresta, grama, cultivo, urbano, água → materiais e vegetação |
| Vetores (estradas, rios, água, prédios) | **OpenStreetMap** | — | ODbL | inclui `aeroway=runway/taxiway/apron/gate`, altura de prédios |
| Polígonos de água/costa | osmdata.openstreetmap.de | — | ODbL | máscaras de água prontas |
| Prédios (complemento) | Microsoft Global ML Building Footprints / Google Open Buildings | — | ODbL / CC-BY 4.0 | áreas sem cobertura no OSM |
| Aeroportos (lista, pistas) | **OurAirports** | — | domínio público | ICAO, cabeceiras, dimensões, superfície, ILS |
| Layout de aeroporto (taxiways, pátios, sinalização) | OSM `aeroway=*` + **X-Plane Scenery Gateway** (`apt.dat`) | — | ODbL / GPL | o Gateway tem a sinalização mais detalhada; checar a compatibilidade da licença antes de distribuir |
| Navegação (VOR, NDB, ILS, fixos, aerovias) | FAA NASR/CIFP (EUA), OurAirports navaids | — | domínio público | o resto do mundo com cobertura parcial |
| Clima real | NOAA aviationweather.gov (METAR/TAF), GFS / ECMWF open data | — | domínio público / CC-BY | vento e temperatura em altitude |

## 2. Arquitetura

```
tools/worldgen/          (C#, linha de comando, roda offline)
  ├── dem/        recorta e reprojeta o Copernicus DEM → quadtree de heightmaps (tiles de 257×257)
  ├── imagery/    mosaico Sentinel-2 → tiles de textura (BC7/DXT), por nível de detalhe
  ├── landclass/  WorldCover → mapa de materiais + densidade de vegetação
  ├── vector/     OSM → estradas, rios, costas, prédios (extrusão), luzes urbanas noturnas
  └── airports/   OurAirports + OSM + apt.dat → aeroportos procedurais (ver item 3)

data/world/<nível>/<x>/<y>.tile   formato próprio: altura (16 bits) + materiais + vetores + objetos
```

- **Projeção:** tiles em quadtree sobre o elipsoide (estilo "cube-sphere" ou lat/lon com correção
  polar). No runtime, cada tile vira malha no espaço de render ancorado, já com a curvatura correta.
- **Streaming:** jobs em background (decodificar tile, gerar malha com SIMD) e upload na thread
  principal com orçamento por frame. LOD por distância e altitude, com morph entre níveis (CDLOD).
- **Física:** o `IGroundProvider` consulta os mesmos tiles (altura bilinear + tipo de superfície).
  As colisões usam a mesma geometria que é renderizada, então não há "afundar no chão".

## 3. Aeroportos procedurais

1. **Geometria de pista** a partir das cabeceiras do OurAirports (posição exata, elevação, largura e superfície).
2. **Taxiways e pátios** a partir dos polígonos e linhas `aeroway` do OSM (ou `apt.dat`): triangulação
   com bordas suavizadas.
3. **Sinalização** gerada segundo o ICAO Annex 14, a partir do comprimento e largura da pista:
   cabeceira, designador, zona de toque, ponto de visada, eixo. Iluminação: ALS, PAPI, eixo, borda,
   TDZ e taxiway.
4. **Terreno aplainado** sob a área do aeroporto: a malha do DEM é "costurada" à elevação das pistas.
5. **Objetos:** terminais e hangares extrudados dos prédios do OSM. Fingers, torres e biruta vêm de
   uma biblioteca genérica.
6. **Override por aeroporto:** um pacote `data/airports/SBGR/` pode substituir qualquer parte por
   modelos dedicados, no mesmo esquema de pacotes das aeronaves.

## 4. Ordem de implementação sugerida

1. Terreno DEM (Copernicus) com LOD e física unificada, numa região de teste (ex.: SBGR/SBSP, 200×200 km).
2. Imagem de satélite e materiais pelo WorldCover.
3. Aeroportos procedurais (OurAirports + OSM) com iluminação noturna.
4. Água (oceano/lagos com ondas e reflexo), vegetação instanciada e cidades extrudadas.
5. Pipeline mundial e distribuição dos tiles (download sob demanda).

## 5. Estado atual (workstream R3: solo, pista e luzes)

Enquanto o DEM e o import do OSM não existem, o aeroporto é **dados** (`WingSim.World/Airports`), não
código de render:

- `AirportLayout`: pistas (`RunwayLayout` + `RunwayEnd` com designador, ALS, PAPI, TDZ), taxiways
  (`TaxiwaySegment`: paralela, conectores com posição de espera, ligações de pátio) e pátios. Daí saem os
  `PavementElement` (pista, acostamentos, blast pads, taxiways, pátio) usados pelo render e pelo
  `FlatAirportWorld` (tipo de superfície na física). `AirportLayout.Synthesize` monta um aeródromo código
  4E plausível em volta da pista; o import do OSM/OurAirports só precisa preencher as mesmas classes.
- `RunwayMarkings`: geometria ICAO Annex 14 (cabeceira, designador, ponto de visada, TDZ padrão A, eixo,
  faixas laterais), rasterizada num atlas de distância com sinal (`RunwayMarkingAtlas`).
- `AirportLightingGenerator`: luzes com posição, cor, intensidade (cd) e feixe pela Annex 14 Vol I cap. 5
  e AC 150/5340-30 (borda com zona de cautela amarela, cabeceira/fim, eixo com código vermelho/branco,
  TDZ, taxiway azul/verde, guard lights, PAPI de 4 unidades, ALSF-2 com flashers sequenciais).
  `AirportLightingControl`: painel automático (anoitecer → amanhecer, passo noturno) ou forçado
  (`--airport-lights on|off`, tecla L).
- `GroundCurvature`: a mesma queda d²/2R para terreno, pavimento e luzes, coerente com o elipsoide da física.

Render (`Engine/Graphics/Terrain`, `Engine/Graphics/Airport`, `Ground.fx`, `Pavement.fx`, `AirportLights.fx`):
terreno polar centrado na câmera até 190 km com curvatura, cobertura procedural (lavoura, pasto, cana,
solo vermelho, eucalipto; grama aparada com faixas de corte dentro do aeródromo) e texturas CC0 de perto;
pavimentos com fotos CC0 de asfalto e concreto (tiling estocástico, POM, rachaduras seladas, remendos,
juntas, depósitos de borracha nas TDZ, pista molhada); luzes como sprites fotométricos (I·T/d², feixe,
extinção atmosférica) avaliados na GPU a partir de um buffer estático.
