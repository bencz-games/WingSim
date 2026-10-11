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

O terreno plano do R3 continua disponível com `--terrain flat`.

## 6. Relevo global (workstream W1)

O planeta inteiro com relevo real, renderizado e usado pela física. `--terrain real` é o padrão.

### 6.1 Fontes e conversão de altura

| Níveis | Espaçamento | Fonte | Observação |
|---|---|---|---|
| 0–5 | 2531″ … 79″ (≥ 2,4 km) | ETOPO 2022 60″ (NOAA, domínio público) | relevo + batimetria, um GeoTIFF global |
| 6–7 | 39,6″, 19,8″ | ETOPO 2022 15″ (tiles de 15°) | |
| 8–9 | 9,9″, 4,9″ (150 m) | Copernicus GLO-90 (overview 6″, depois 3″) | `copernicus-dem-90m` (AWS Open Data) |
| 10–11 | 2,5″, 1,24″ (38 m) | Copernicus GLO-30 (overview 2″, depois 1″) | `copernicus-dem-30m`; GLO-90 onde falta tile |

- Tudo é lido por **requisições HTTP de intervalo** em Cloud-Optimized GeoTIFFs (só o cabeçalho e os
  blocos necessários), com leitor próprio (`Terrain/Sources/TiffFile.cs`: TIFF e BigTIFF, tiles ou strips,
  deflate e LZW, preditores 2 e 3, inteiros de 8–32 bits e float32/64). Cada bloco baixado fica em
  `<data>/sources/` e nunca é baixado de novo.
- **Meio pixel:** o Copernicus é *PixelIsPoint* (o pixel (0, 0) está exatamente no canto noroeste do tile
  de 1°; a borda sul pertence ao tile seguinte); o ETOPO é *PixelIsArea* (o tiepoint é o canto do pixel, o
  centro fica meio pixel para dentro). Os overviews cobrem a mesma extensão com pixels maiores. A
  interpolação bilinear atravessa as bordas de arquivo linha a linha (as zonas de latitude do Copernicus
  mudam o espaçamento das colunas entre linhas).
- **Filtro:** cada amostra é a média de n × n leituras bilineares dentro da própria célula
  (n = espaçamento / espaçamento da fonte, até 4): um nível grosso é uma versão filtrada, não serrilhada.
- **Mar:** no Copernicus o mar é exatamente 0; no ETOPO, valores negativos. Onde a célula é mais mar que
  terra, a superfície é o nível do mar e a camada de água guarda a profundidade (batimetria do ETOPO 15″).
- **Geoide:** Copernicus e ETOPO dão altura ortométrica sobre o EGM2008; a física usa altura elipsoidal
  WGS-84. Cada amostra vira h = H + N, com N do grid EGM2008 de 60″ do ETOPO 2022 (derivado pela NOAA do
  grid de 2,5′ da NGA), bilinear. Validação (`GeoidTests`): contra o GeoidEval do GeographicLib
  (egm2008-1, cúbico) em 10 pontos de −107 m (Índico) a +75 m (Nova Guiné): erro < 3 cm. Em Guarulhos,
  N = −3,15 m: a pista a 745 m MSL fica a 741,9 m sobre o elipsoide.

### 6.2 Quadtree geográfico (por que não cube-sphere)

Nível 0 = dois tiles de 180° × 180°; cada nível divide por 2; um tile tem 256 × 256 células (257² amostras,
bordas compartilhadas com os vizinhos) mais uma amostra de borda em volta (normais e alvos de morph iguais
dos dois lados de uma costura). O nível 11 tem amostras de 1,24″ ≈ 38 m, a resolução do GLO-30.

- **Por quê:** todas as fontes (DEM, ETOPO, geoide e, na W2, imagem e uso do solo) são lat/lon, então o
  tile é reamostragem pura, sem reprojeção; a física acha a amostra com duas multiplicações; vizinho e pai
  são aritmética inteira. Um cube-sphere daria células mais uniformes, mas exigiria reprojetar (e
  reamostrar duas vezes) cada fonte, e o endereçamento de vizinhos atravessaria faces do cubo.
- **Polos:** os tiles estreitam em longitude por cos(lat) (2× de amostras a 60°, 6× a 80°) e a primeira
  linha do tile polar converge num ponto (todas as amostras do polo têm a mesma altura; normal = vertical).
  A métrica de LOD usa o espaçamento norte–sul, o maior: os polos gastam vértices, nunca detalhe.
- **Precisão:** vértices em `float` relativos ao centro do próprio tile (≤ 10 km no nível 11: < 1 mm); a
  transformação tile → câmera é montada em `double` a cada quadro.

### 6.3 Formato `.wst` e cache em disco

`<data>/tiles/<nível>/<x>/<y>.wst`: cabeçalho de 64 bytes (magic, versão 1, nível, x, y, passo e base da
quantização, mín/máx, fontes) e um fluxo Brotli de amostras de 16 bits (delta com o vizinho, planos de byte
baixo/alto separados). A quantização é num reticulado **fixo por nível** (0,125 m a partir do nível 9,
0,25 m acima), não por tile: uma amostra de borda decodifica igual nos dois vizinhos. Camada de água
opcional (0,25 m). Medido: 55–85 KB por tile; São Paulo (2° × 2°, níveis 4–11, 769 tiles) = 41 MB de tiles
e ~230 MB de blocos de fonte baixados; Andes em volta do Aconcágua (1° × 1°, 238 tiles) = 17 MB.

Diretório padrão: `$XDG_DATA_HOME/WingSim/world` ou `~/.local/share/WingSim/world` (Linux),
`%LOCALAPPDATA%\WingSim\world` (Windows), `~/Library/Application Support/WingSim/world` (macOS);
`--world-data dir` ou `WINGSIM_WORLD_DATA` mudam. Nada disso vai para o repositório.

### 6.4 Ferramenta `tools/worldgen`

```bash
dotnet run --project tools/worldgen -- bake --region -24.5,-47.5,-22.5,-45.5 --levels 4-11 --threads 8
dotnet run --project tools/worldgen -- sample -23.4356 -46.4731     # altura por nível, fontes, geoide
dotnet run --project tools/worldgen -- geoid 16.7758 -3.0094
dotnet run --project tools/worldgen -- preview --region S,W,N,E --level 9 --out relevo.png
dotnet run --project tools/worldgen -- tile L11/1519/1290           # também: info, geoid-patch LAT LON
```

O jogo constrói sob demanda exatamente o mesmo tile quando ele falta (`--offline` desliga isso); `bake` só
adianta os downloads.

### 6.5 Streaming

- `TerrainTileCache` (WingSim.World): tiles decodificados em memória (orçamento de 384 MB, LRU) e três
  threads de carga em prioridade baixa. Quem quer um tile o pede a cada quadro com uma prioridade; pedido
  não renovado por 30 quadros caduca (um avião rápido não espera por tiles que já deixou para trás).
  Leituras sem lock e sem alocação; arrays de altura em pool com contagem de referência (um tile despejado
  só volta ao pool quando ninguém mais o lê). O nível mínimo (4, tiles de 11,25°) nunca é despejado; sem
  dado para ele, vira um tile plano no elipsoide: **nunca há buraco**.
- `TerrainMeshCache` (Engine): a malha de um tile é montada numa thread própria (o tile e o pai precisam
  estar no cache), enviada à GPU com orçamento de 1 MB por quadro (um tile tem ~3 MB) em vertex buffers
  reciclados, e despejada por LRU além de 160 malhas.

### 6.6 Renderização (CDLOD)

`GlobeTerrainRenderer` + `Terrain.fx`. Cada tile tem 8 × 8 nós de 32 × 32 células, cada nó em 4 quadrantes.
A seleção (Strugar 2010) desce dos tiles do nível 4 (culling por horizonte, com o ponto de culling do
Cesium contra o elipsoide reduzido em 1 km, e por frustum) até os nós cuja célula projeta ~6 px no centro
da tela: `range = espaçamento / (6 px · ângulo do pixel)`. A mesma regra dá 38 m ao lado da pista e
células de 5 km no horizonte de 400 km do FL400, e se adapta à resolução e ao FOV. Cada vértice guarda
também sua posição sobre a **superfície do tile pai** (vértices pares nas amostras do pai, ímpares no meio
da aresta ou da diagonal NO–SE do pai): com morph 1 o nó é idêntico ao pai, então a troca de nível não
"pula" e a aresta encontra exatamente o vizinho grosso. Condição sem trincas (testada):
`range[D] + diagonal do nó ≤ 0,7 · range[D−1]`, válida até 7,7 px por célula; saias de um espaçamento
(≥ 20 m) cobrem o caso de níveis que diferem por dois enquanto tiles chegam. Os quadrantes selecionados de
um tile, em ordem de Morton, viram corridas contíguas: um nó, ou um tile inteiro, é uma chamada de desenho.

- Sombreamento pelo `ShadeSurface` (sombras, IBL, GTAO, luzes locais) com o material do R3 (agora em
  `GroundCover.fxh`), mais rocha em encostas íngremes e acima de ~2,5 km, neve acima de ~4,8 km e um
  oceano básico (reflexo de Fresnel do céu, cor pela profundidade da batimetria, ondulação). Normais por
  vértice, com morph.
- Perspectiva aérea pela altura verdadeira do ponto (y de render + queda d²/2R), não pela Terra plana.
- Plano distante dinâmico: √(2Rh) + √(2R·9 km), 730 km no FL400.
- Pré-passe de profundidade/normal para o GTAO; o passe sombreado descarta fragmentos que o pré-passe
  mostra escondidos (relevo atrás de relevo: a escrita de profundidade por pixel desliga o early-z do
  hardware) e, além de 2,5 km, usa um sombreamento distante mais barato (sem sombra do avião nem AO de
  tela, especular ambiente pelo SH). As luzes do avião só entram nos pixels que alcançam de modo perceptível.
- Sob o pavimento o terreno é descartado pelo mapa do aeroporto, não mais pelo stencil: um morro na
  frente da pista continua na frente.
- **Gancho para a W2:** `TerrainMaterial.fxh` (`EvaluateTerrainMaterial`, que recebe `TileUv` 0..1 do tile
  de dados) e `ITerrainMaterialLayers` no C# (`BindTile` por tile). Atenção: o pixel shader está no limite
  de registradores de constante do ps_3_0 (c223 de 224); cores novas vão para a textura de paleta (slots
  9–14 já usados), e camadas por tile devem substituir as texturas de detalhe, não se somar a elas.

### 6.7 Física

`GlobalWorld : IGroundProvider`: superfícies de aeroporto (`IAirportSurfaces`) têm precedência; fora delas,
vale o tile mais fino residente. A altura é a interseção da vertical com o **triângulo plano** da malha
(mesma diagonal NO–SE, curvatura incluída), igual ao que é desenhado (teste: < 1 cm em 400 pontos); a
normal é a do triângulo; profundidade de água > 0,25 m vira `SurfaceType.Water`. Perto do chão (< 3 km) a
consulta pede o próximo nível; até ele chegar, o nível mais grosso responde; sem tile nenhum, o elipsoide.

### 6.8 Aeroportos (contrato com a W3)

`Terrain/TerrainContracts.cs` define `ITerrainFlattening` e `IAirportSurfaces` (idêntico ao da W3). O
aplainamento é aplicado ao carregar cada tile, então malha e física coincidem. Até a W3, o aeródromo
sintético fica no sítio real de Guarulhos (cabeceira 10L do OurAirports, 074° verdadeiro, 3 700 m), na
altura média do terreno ao longo da pista, com o terreno aplainado nos *grounds* do aeroporto e uma rampa
de 450 m até o relevo natural (`LayoutAirportSurfaces`).

### 6.9 Re-ancoragem do referencial de render

A âncora (ENU) fica no aeroporto até 25 km dele; fora disso segue o avião, mudando a cada 20 km, para que o
"para cima" de render nunca se afaste mais de ~0,2° da vertical local que o céu, a névoa e as nuvens
assumem. Pavimento e luzes de pista recebem a nova origem; o campo de nuvens recebe o deslocamento
(`CloudRenderer.WeatherOrigin`) e não pula; o histórico do TAA é descartado nesse quadro.

### 6.10 Opções do jogo

`--terrain real|flat`, `--world-data dir`, `--offline`, `--position lat,lon[,pés[,proa]]` (começa no ar em
qualquer lugar do planeta), `--terrain-wait s` (capturas esperam o streaming terminar antes de contar
quadros, com a simulação parada).

### 6.11 Desempenho medido (GTX 1050 Ti, 1600 × 900, TAA, `--gpu-timing`)

| Cena | Terreno: sombreado + pré-passe | Triângulos | CPU, thread principal |
|---|---|---|---|
| Pista de SBGR, chase | 6,3 + 0,8 ms | 370 k | 0,3–0,8 ms |
| Aproximação a 10 NM | 4,5 + 0,8 ms | 380 k | 0,9–1,2 ms |
| FL350 sobre a Serra do Mar | 3,7 + 0,3 ms | 283 k | ~1 ms |
| Andes no FL240 | 4,1 + 0,8 ms | 355 k | 0,7–1,7 ms |

Medido com a máquina compartilhada por outras frentes (carga ~80 em 16 núcleos, outra instância do
simulador na mesma GPU), então os números de CPU (e os picos de intervalo de quadro) estão inflados. A
thread principal não aloca nada no terreno (0 B por quadro, `GC.GetAllocatedBytesForCurrentThread`). O
orçamento de 3 ms de GPU **não** foi atingido: ~2,6 ms são do `ShadeSurface` compartilhado (o mesmo custo
do chão plano do R3, que já passava de 3 ms) e ~1 ms do material procedural.

### 6.12 Lacunas conhecidas

- GPU do terreno acima de 3 ms perto do chão (6.11). Próximos passos: um caminho de sombreamento mais barato
  do R2 para superfícies foscas; o material da W2 (imagem) no lugar do procedural.
- O terreno não projeta sombra (as cascatas de vista seguem desligadas): sem sombra de montanha ao pôr do sol.
- Depressões abaixo do nível do mar (Mar Morto, Cáspio) aparecem como mar nos níveis ≤ 7 (só ETOPO). Lagos e rios são água onde a camada de superfície da W2 foi gerada (§8);
  fora dela, só o oceano da batimetria.
- Aeroportos: só o aeródromo sintético; a W3 troca por OurAirports + OSM. Longe do aeroporto o pavimento
  fica levemente girado em relação à âncora (sub-pixel).
- Polos: excesso de vértices em longitude (custo, não erro).

## 8. Imagem de satélite, uso do solo, água e luzes noturnas (workstream W2)

O relevo da W1 ganha a cor e o material reais do chão: imagem Sentinel-2, classes de uso do solo, água (mar,
lagos, rios) com ondas e reflexo, e luzes das cidades à noite. Tudo por tile do mesmo quadtree (§6.2), gerado
offline pelo `tools/worldgen` e transmitido em streaming.

### 8.1 Fontes e licenças

| Camada | Fonte | Resolução | Licença |
|---|---|---|---|
| Imagem | **Sentinel-2 L2A** (refletância de superfície, BOA), COGs do AWS Open Data `sentinel-cogs` via STAC Earth Search | 10 m (overviews de 20–160 m) | Copernicus: livre, atribuição |
| Uso do solo, água interior | **ESA WorldCover 2021 v200** (AWS `esa-worldcover`) | 10 m | CC-BY 4.0 |
| Linha de costa, mar | **OSM water polygons** (osmdata.openstreetmap.de, split, WGS84) | vetorial | ODbL |
| Luzes noturnas | **NASA Black Marble 2016** (VIIRS DNB), composição em cinza | 15″ (~460 m) | domínio público |

- **Por que não o Sentinel-2 cloudless 2016 da EOX** (CC-BY 4.0): o serviço de tiles tem limite de taxa e os
  termos não cobrem uso em massa nem offline (mapas offline são produto pago da EOX); os anos seguintes são
  CC-BY-NC-SA, incompatíveis com a GPL do WingSim. Além disso, o cloudless é feito de L1C (topo da atmosfera) com
  realce visual; o mosaico próprio parte do L2A, que já é refletância de superfície, isto é, albedo.
- **NAIP** (EUA, 0,6 m): não implementado (lacuna; precisa de níveis de imagem mais finos que o nível 11 do
  relevo).
- **Luzes:** o produto de radiância VNP46A4 (nW cm⁻² sr⁻¹) exige login Earthdata e HDF5; usei a composição
  Black Marble 2016 em cinza (sem login) invertida para radiância (§8.6). Lacuna: trocar pelo VNP46A4.

### 8.2 Endereçamento e formatos

Cada camada usa o `TileId` da W1 e cobre exatamente a área do tile, com centros de texel em (i + ½)/N:

| Arquivo | Conteúdo | Tamanho medido |
|---|---|---|
| `imagery/L/X/Y.jpg` | 1024² RGB, albedo linear codificado em sRGB, JPEG q90 (9,5 m no nível 11) | 150–260 KB/tile |
| `surface/L/X/Y.wsl` | 512² RGBA8 (19 m no nível 11), planos com delta + Brotli (`SurfaceTileCodec`) | 60–110 KB/tile |

Canais da camada de superfície (`SurfaceTile`): **R** distância com sinal até a margem (16 unidades por
texel em torno de 128; ≥ 128 = água) — uma distância, não uma cobertura, para a margem ficar entre texels com
precisão sub-texel e a espuma acompanhar a costa; **G** classe × 20 (as 11 classes do WorldCover,
`LandClass`); **B** mar (255) × água interior/terra (0); **A** luz noturna, 24·log2(1 + radiância).

Um tile sem camada própria usa a do ancestral mais fino disponível, com a transformação de uv no vertex
shader (`TerrainLayers.UvToAncestor`): um tile nunca fica sem imagem se algum ancestral tem.

### 8.3 Mosaico Sentinel-2 (`worldgen imagery`)

1. **Catálogo:** busca STAC de todas as aquisições L2A com ≤ 20 % de nuvem no período (padrão 2019–2024)
   sobre os tiles mais grossos pedidos; as respostas ficam em cache em disco. Duplicatas reprocessadas (mesmo
   granulo e dia) são descartadas.
2. **Escolha por passagem:** cobertura gulosa por data — o dia cuja passagem está limpa (≤ 3 %) sobre mais
   granulos é escolhido para todos eles, depois o próximo para os que restam. Granulos vizinhos da mesma
   passagem têm o mesmo sol, estação e atmosfera e se encontram sem costura; escolher a cena mais limpa de cada
   granulo separadamente mistura estações numa colcha. Depois vêm até 3 alternativas por granulo
   (nuvem + 0,25 × fora da faixa + 0,3 × (45° − elevação do sol)).
3. **Por texel:** a primeira cena (na ordem) cuja classificação SCL diz chão limpo (vegetação, solo, água,
   neve, sem classe, área escura), com uma borda de guarda de um pixel SCL em volta de nuvens e sombras; se
   nenhuma estiver limpa, a observação menos ruim; se nenhum granulo tiver dado, buraco preenchido pelo tile
   pai (bilinear) e, por fim, por dilatação.
4. **Overview:** a mais fina cujo pixel não é muito menor que o texel (10 m no nível 11, 160 m do nível 7 para
   cima), então um tile grosso custa poucos blocos por granulo.
5. **Download:** os blocos de COG que o tile vai ler são baixados em paralelo (24 conexões) antes do laço; uma
   conexão S3 da América do Sul dá ~0,2 MB/s, 16 dão ~1,8 MB/s. UTM por Transverse Mercator de Krüger de 6ª
   ordem (Karney 2011; teste contra o PROJ: < 1 mm).

**Armadilha medida:** o Earth Search reescreve os granulos de baseline ≥ 04.00 já sem o deslocamento de −1000
(`earthsearch:boa_offset_applied: true`), mas continua anunciando `offset: −0.1` em `raster:bands`. Aplicá-lo
de novo deixa a vegetação e a água negativas (Lago Burley Griffin: DN 3/103/63 em vermelho/verde/azul, isto é,
ρ = DN·10⁻⁴). O catálogo zera o offset quando a flag está presente.

### 8.4 Cor: refletância → albedo linear (`ImageryColour`)

- L2A é refletância de superfície (Sen2Cor remove Rayleigh, aerossol e vapor): para o chão quase lambertiano
  visto de cima, é o albedo. **Nenhum ganho é aplicado**: clarear a imagem "para ficar bonita" quebraria a
  exposição calibrada (a imagem é iluminada pelo sol e céu reais do renderer).
- **Névoa residual e azulado** (o "blue cast" dos mosaicos brutos): subtração do objeto escuro por cena
  (Chavez 1988) — o percentil 0,5 % dos pixels de terra limpos menos o piso das superfícies mais escuras
  (L2A de floresta densa: 0,010 / 0,018 / 0,008 em azul / verde / vermelho); a névoa de verde e vermelho é
  limitada pela do azul vezes (λ_azul/λ)⁴ (Rayleigh, um limite superior para aerossol), então uma cena
  clara de verdade (neve, deserto) não perde refletância. Teste com névoa sintética conhecida.
- Armazenado como sRGB 8 bits (precisão onde os albedos de chão vivem, 0,02–0,3); o shader decodifica.
  Exemplos medidos (sem névoa a remover): floresta de eucalipto em Canberra (0,043, 0,035, 0,025), água do lago
  (0,000, 0,010, 0,006).

### 8.5 Camada de superfície (`worldgen surface`)

- **Classe:** WorldCover, maioria de quatro amostras por texel (overview conforme o nível).
- **Água:** água permanente do WorldCover (lagos, rios, mar perto da costa) ∪ polígonos de mar do OSM,
  rasterizados (scanline par-ímpar sobre todos os anéis: ilhas são buracos) em 2× a resolução do texel com
  margem de 20 amostras, depois a transformada de distância euclidiana exata (Felzenszwalb & Huttenlocher, teste
  contra força bruta). Sem dados do OSM (offline), a batimetria do tile de relevo marca o mar.
- **Mar:** dentro do polígono do OSM (ondas de mar aberto, cor pela profundidade); o resto da água é interior
  (lagos calmos, pista de vento curta).
- **Luzes:** radiância Black Marble no centro do texel, **redistribuída** dentro de cada pixel de 15″ pelos
  pesos de classe (construído = 1, lavoura/grama 0,06–0,1, floresta 0,03, água 0) normalizados pela média
  local na área do pixel: a média de radiância se conserva, mas a luz sai das ruas e prédios, não de lagos e
  campos. A inversão do cinza: log entre 0,5 e 250 nW cm⁻² sr⁻¹ (escuro → saturação de centros urbanos no
  VNP46A4); cinza médio ≈ 11, um subúrbio iluminado. Incerteza ~1,5× nos níveis médios.

### 8.6 Renderização (`TerrainLayerTextures`, `TerrainLayers.fxh`, técnica `GlobeTerrainLayered`)

- **Shader próprio:** os tiles com camadas são desenhados por um pixel shader separado do procedural (o mesmo
  vertex shader mais as uvs das camadas): o ps_3_0 tem 224 constantes e 16 samplers por shader, e o
  procedural já usava todos. O layered tem imagem, superfície, dois detalhes empacotados e as ondas; nenhuma
  constante nova no pixel shader — por tile vem do vertex shader, por quadro da textura de paleta (64 texels:
  16 cores + parâmetros, `TerrainParam`).
- **Streaming:** `BindTile` pede a camada do tile e liga o ancestral residente mais fino enquanto isso. Um
  worker decodifica o JPEG (StbImageSharp) e comprime BC1 com mips (o DesktopGL do MonoGame aceita DXT1 na GTX
  1050 Ti; sem S3TC cai para RGBA8); upload com orçamento de 3 MB/quadro; LRU de 192 imagens + 160
  superfícies (~0,7 + 1,4 MB cada) com texturas recicladas. Arquivos inexistentes ficam marcados.
- **Material de terra:** albedo = imagem; classe dos quatro texels vizinhos com o material (rugosidade, tipo de
  detalhe, força) misturado bilinearmente — a classe lida num texel só fazia degraus de 19 m na rugosidade e
  no detalhe. Detalhe das fotos CC0 do R3 empacotadas (normal xy, AO, razão de luminância ÷ média): duas
  oitavas, 3,2 m (relevo e AO até ~450 m) e ~41 m (só brilho, de ~100 m a ~3 km), mais variação macro de
  ±10–20 % em 24 m; a cor é sempre a do satélite, a foto só dá textura. Rugosidade por classe; áreas úmidas
  brilham.
- **Armadilhas do MonoGame/MojoShader encontradas (medidas, cada uma com correção):**
  1. Um slot de sampler guarda o estado do último passe que declarou estado nele: o `PaletteSampler`
     (ponto, clamp) do shader procedural ficava no slot das ondas no shader layered e prendia toda leitura num
     texel. Os samplers da W2 declaram estado anisotrópico com wrap (`LAYER_SAMPLER`).
  2. `tex2Dlod` vira `texture2D` (derivadas implícitas) no GLSL; dentro de branches as derivadas são lixo e a
     leitura cai no mip mais grosso. Leituras de texturas com mips usam `tex2Dgrad` com gradientes analíticos
     da pegada do pixel (`GroundFootprint`), não `ddx`/`ddy` (que o compilador rematerializa dentro dos
     branches).
  3. `Texture.SetData` liga a textura na unidade ativa sem avisar o cache de slots do MonoGame: depois dos
     uploads por quadro (paleta), os slots do device são esquecidos para o próximo passe religar.
  4. Literais com mais de seis casas decimais são truncados pelo MojoShader (ver W1: `TerrainCurvature`).

### 8.7 Água

- **Estatística:** Pierson–Moskowitz (H_s = 0,21 U²/g, ω_p = 0,877 g/U, testados) com espalhamento cos²;
  inclinação quadrática média total de **Cox & Munk** (σ² = 0,003 + 5,12·10⁻³ U₁₂,₅, testado contra os
  valores do artigo); a parte que as ondas resolvidas mostram tem forma fechada (α/4 · E₁(β (ω₀/ω_c)⁴),
  testada contra integração numérica), e o resto vira rugosidade (Beckmann m² = σ²). Largura do brilho do sol
  (meia largura a meia altura, sol e observador no nadir) testada contra a densidade de Beckmann: ~14° a
  3,5 m/s, ~27° a 13 m/s.
- **Ondas (Tessendorf 2001):** `OceanWaveField`, duas cascatas FFT de 128² (512 m e 64 m em metros de
  Mercator, isto é, 512·cos(lat) m no chão, para emendar com o wrap do padrão de 16 384 m), só inclinações (x e
  z de uma cascata são a parte real e imaginária de uma única FFT complexa). FFT numa thread de trabalho, um
  quadro adiantada; upload de 170 KB em RGBA16 unorm (texturas float não amostram no DesktopGL dessa GPU).
  Variância medida do campo = do espectro (± 15 %, teste).
- **Sombreamento único** (perto e longe; dois caminhos deixavam uma costura): brilho do sol GGX com α da
  variância não resolvida (o lobo se alarga com o vento e com a distância), reflexo de Fresnel do céu
  pré-filtrado (IBL), sombra do avião pelas cascatas até 600 m, sombra de nuvem.
- **Corpo d'água:** modelo de dois fluxos sobre fundo de areia pela profundidade da batimetria
  (R = R∞(1 − e^{−2K_dH}) + ρ_b e^{−2K_dH}; R∞ do oceano claro e K_d de Jerlov I–II); lagos e costas rasas
  (< 15 m) pela cor do próprio Sentinel-2 menos o reflexo de céu (~0,004).
- **Espuma:** faixa de arrebentação ao longo da costa (pela distância com sinal, animada, cresce com o vento) e
  carneiros pela cobertura de Monahan & O'Muircheartaigh (W = 3,84·10⁻⁶ U^3,41: 0,3 % a 7 m/s, 1 % a 10 m/s,
  4 % a 15 m/s, testada); de longe a espuma vira a cobertura média (o mar visto do alto clareia com o vento).
- **Lagos:** variância de água abrigada — sem ondas capilares abaixo de ~1 m/s (espelho), 70 % de Cox–Munk
  acima de ~4 m/s.
- **Vento:** o vento de superfície do `WeatherScenario` (menu/predefinições; `--wind DIR/KT` sobrepõe).

### 8.8 Física

`GlobalWorld.Surface` (`SurfaceTileCache`, poucos tiles em volta do avião, leitura sem lock e sem alocação):
distância à margem > 0 → `SurfaceType.Water` (lagos e rios, não só o oceano da batimetria); em terra, a classe
decide (`LandClasses.ToSurfaceType`: construído → concreto, solo exposto/neve/musgo → terra, o resto → grama).
Hidroaviões ficam para depois; o tipo de superfície já chega ao trem.

### 8.9 Noite

Luminância = radiância × 10⁻⁵ W m⁻² sr⁻¹ × 300 lm/W (eficácia luminosa da luz urbana vista pela banda DNB:
683 ∫V·S / ∫R_DNB·S dá 270–330 lm/W para sódio e LED 4000 K), acesa ao longo do crepúsculo civil (sol de +3° a
−4°), cor entre sódio e LED por texel, cintilação de postes perto da câmera (média conservada). Um centro
urbano a 100 nW cm⁻² sr⁻¹ vira ~0,3 cd/m² de média, concentrados nos texels construídos.

### 8.10 Comandos

```bash
dotnet run --project tools/worldgen -- imagery --region S,W,N,E [--levels 6-11] [--dates 2019-01-01/2024-12-31] [--max-cloud 20] [--scenes 3]
dotnet run --project tools/worldgen -- surface --region S,W,N,E [--levels 6-11]
dotnet run --project tools/worldgen -- layers-preview --region S,W,N,E --level 11 --layer imagery|class|water|lights --out x.png
dotnet run --project tools/worldgen -- imagery-probe LAT LON      # cenas, SCL, refletância e névoa num ponto
dotnet run --project src/WingSim.Game -- --layers on|off --wind 090/12
WINGSIM_LAYER_DEBUG=1..5   # água/mar/superfície, classe, distância à margem, albedo da imagem, inclinação das ondas
```

Regiões de referência assadas: Canberra (−35,45 … −35,15; 148,95 … 149,30), SBGR/São Paulo, Serra do Mar e
Santos (−24,05 … −23,30; −46,75 … −46,25) e Andes em volta do Aconcágua (−32,85 … −32,45; −70,15 … −69,80),
níveis 7–11 (imagem) e 6–11 (superfície), mais o nível 6 de imagem em volta. Medido: 43 MB de imagem e 15 MB
de superfície para as três regiões (~180 tiles de cada); downloads em `sources/`: 2,6 GB de blocos Sentinel-2,
20 MB de WorldCover, 8,5 MB de Black Marble, 2,1 GB do OSM (zip de 0,9 GB + shapefile de 1,2 GB, uma vez).
São Paulo inteira (1° × 0,75°) leva ~19 min de imagem a 1,8 MB/s.
