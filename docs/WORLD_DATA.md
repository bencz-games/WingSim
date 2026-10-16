# Mundo, terreno e aeroportos: estratégia com dados abertos

Objetivo: o planeta inteiro, gerado por **ferramentas offline** a partir de dados abertos e
transmitido em **tiles** durante o voo. Nada é feito à mão, salvo refinamentos opcionais por aeroporto.

> Revisão de 2026-10-16: as menções a ps_3_0, MojoShader e DesktopGL descrevem a implementação de antes da troca para
> o Vulkan (2026-10-14). Os limites de constantes, de *samplers* e de leitura de textura no *vertex shader* não valem
> mais (shaders SM 6.0, [pesquisa 12](research/12-monogame-backend.md)); o comportamento descrito ficou como era até
> alguém mudá-lo. O orçamento de 12 luzes locais foi trocado pelo *culling* por *tile* da R-FIX item 2.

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
| Layout de aeroporto (taxiways, pátios, posições, prédios) | **OSM `aeroway=*`, `building=*`** (Overpass API, por aeroporto) | — | ODbL | **em uso** (W3). O `apt.dat` do X-Plane Scenery Gateway (GPL) **não** é usado: a GPL não combina com a distribuição de dados derivados num simulador de licença própria sem uma análise que ainda não foi feita |
| Navegação (VOR, NDB, ILS, fixos, aerovias) | FAA NASR/CIFP (EUA), OurAirports navaids | — | domínio público | o resto do mundo com cobertura parcial |
| Clima real | NOAA aviationweather.gov (METAR/TAF), GFS / ECMWF open data | — | domínio público / CC-BY | vento e temperatura em altitude |

## 2. Arquitetura

```
tools/worldgen/          (C#, linha de comando, roda offline)
  ├── dem/        recorta e reprojeta o Copernicus DEM → quadtree de heightmaps (tiles de 257×257)
  ├── imagery/    mosaico Sentinel-2 → tiles de textura (BC7/DXT), por nível de detalhe
  ├── landclass/  WorldCover → mapa de materiais + densidade de vegetação
  ├── vector/     OSM → estradas, rios, costas, prédios (extrusão), luzes urbanas noturnas
  └── airports/   OurAirports + OSM → índice de aeroportos e inspeção de layouts (ver item 6)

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
2. **Taxiways e pátios** a partir dos polígonos e linhas `aeroway` do OSM: triangulação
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

Diretório padrão: `data/world/` do próprio checkout ou da instalação (`WingSim.Core.IO.DataPaths.Scenery`; numa
worktree do git, o `data/world` do checkout principal). `--world-data dir` ou `WINGSIM_WORLD_DATA` mudam.
As pastas geradas (`tiles/`, `imagery/`, `surface/`, `city/`, `sources/`, `airports/`, `osm/`) estão no
`.gitignore` (tamanho, licenças ODbL/Copernicus) e são lidas no lugar, sem cópia para `bin/`; arquivos curados
como `data/world/landmarks.json` são versionados.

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
aplainamento é aplicado ao carregar cada tile, então malha e física coincidem. Os aeroportos reais da W3
(`AirportSet`) fazem o aplainamento e fornecem as superfícies (§7); o aeródromo sintético saiu do jogo
(`LayoutAirportSurfaces` continua para os testes de terreno).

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

## 7. Aeroportos do mundo inteiro (workstream W3)

Todo aeroporto do OurAirports (72 594 sem os fechados, 44 034 pistas) é voável; o layout vem do OSM
quando há dados, senão é sintetizado. Nada disso é commitado: tudo é baixado e guardado no diretório
de cenário gerado, `data/world/airports/` e `data/world/osm/` (`$WINGSIM_DATA` muda), ignorado pelo git.

### Dados e licenças

| Dado | Origem | Licença | Onde fica |
|---|---|---|---|
| Aeroportos, pistas, navaids, frequências | OurAirports (CSV, ~19 MB, uma vez) | domínio público | `airports/*.csv` → índice `airports/airports-v<versão>.wsad` (**4 MB**, carrega em 90 ms; a v2 guarda as frequências de cada aeroporto) |
| Taxiways, pátios, posições, prédios | OSM via Overpass API, sob demanda | ODbL, "© OpenStreetMap contributors"; o cache é base derivada e segue a ODbL | `osm/<ICAO>.json` (0,5–6 MB por aeroporto: SBGR 0,55, KJFK 1,3, EGLL 1,9, SBSP 5,9) |
| Fixture de teste | extrato de 7 aeroportos do OurAirports | domínio público | `tests/WingSim.Tests/Data/OurAirports` |

Os testes de OSM usam uma resposta Overpass **sintética** (nenhum dado do OSM no repositório).

### Código (`src/WingSim.World/Airports`)

- `Database/`: `CsvReader` (RFC 4180), `AirportDatabaseBuilder` (CSV → índice; ILS a partir das
  frequências "ILS RWY 10L"; variação magnética dos navaids), `AirportDatabase` (binário GZip: grade
  espacial 1°×1°, tabelas ICAO/ident/GPS e IATA), `AirportDataStore` (download + cache),
  `AirportCatalog` (`Search(text)`, `GetRunways(icao)`, `GetParking(icao)`: o formato do
  `IAirportCatalog` do menu de voo; o adaptador do UI é direto).
- `Osm/`: `OverpassClient` (consulta por aeroporto: todo `aeroway=*` na caixa + prédios dentro do
  perímetro do aeródromo ou a até 800 m de uma pista; vários espelhos com repetição, porque os
  servidores públicos vivem ocupados), `OsmData` (JSON, multipolígonos), `OsmAirportExtractor`.
- `AirportLayoutFactory`: OurAirports + OSM → `AirportLayout`.
  - **Pistas**: cabeceiras, rumo verdadeiro, largura, superfície, iluminação, cabeceiras deslocadas
    (OurAirports, senão os trechos `runway=displaced_threshold` do OSM). As coordenadas do OurAirports
    às vezes são as cabeceiras e não as extremidades (SBGR 10L: 3 547 m entre elas para 3 700 m
    publicados); as extremidades vêm da fonte (coordenadas ou eixo do OSM) cujo comprimento bate com
    o publicado. Resultado: SBGR 10L/28R 3 700 × 45 m, 074°V; EGLL 09L 3 905 m; KJFK 13R 4 423 m.
  - **Sinalização e luzes** (o OurAirports não tem dados de aproximação): cabeceira com ILS publicado,
    ou pista iluminada pavimentada ≥ 1 800 × 30 m de aeroporto com voos regulares → precisão (ALSF-2
    em aeroporto grande ≥ 2 400 m, senão MALSR; TDZ e eixo em aeroporto grande); demais pavimentadas
    de aeroportos médios/grandes → não-precisão; o resto → visual (Anexo 14, 5.2); PAPI (APAPI abaixo
    de 1 200 m) nas iluminadas ≥ 800 m; sem luzes nas não iluminadas; sem pintura nas de grama/terra.
  - **Taxiways do OSM**: faixas ao longo do eixo com curvas arredondadas (raio ≥ 2,5 semi-larguras),
    filetes em todas as junções (arco tangente às duas bordas entre ramos vizinhos, pista incluída),
    camadas de profundidade por coloração do grafo de sobreposição (sem z-fighting). Taxiways sobre
    pátios e `taxilane` viram linhas pintadas; posições de espera do OSM ganham a marcação padrão A e
    luzes de guarda; luzes de eixo (verde, código verde/amarelo na faixa da pista) e de borda (azul)
    ficam fora de qualquer pavimento. Sem taxiways no OSM: paralela + conectores + pátio pelo código
    da pista (separações da Tabela 3-1).
  - **Pistas que se cruzam**: a mais importante (precisão, depois a mais longa) fica por cima, então
    a sinalização dela prevalece na interseção (5.2.1.6); luzes elevadas de uma pista sobre outro
    pavimento viram embutidas.
  - **Prédios**: `building=*` extrudados (altura de `height`, `building:levels`, ou padrão por tipo:
    terminal, hangar, torre, residencial…), pontes de embarque; materiais PBR simples por tipo.
- `PavementGeometry`: a malha triangulada de todas as superfícies (o que é desenhado e o que o trem
  de pouso toca), com grade espacial para a física.
- `AirportElevationModel`: perfil longitudinal de cada pista entre as elevações das cabeceiras, abaulamento
  de 1 %, plano ajustado pelas cabeceiras para o resto, mistura suave (sem degraus).
- `LoadedAirport`, `AirportSet`, `AirportStreamer`: carregamento por distância em tarefas de fundo
  (luzes das pistas até 90 km para a visão noturna; layout completo com OSM até 20 km, OSM pré-buscado
  a 40 km), aplicado na thread principal sem travar o quadro.

### Integração com o relevo global do W1

- `TerrainContracts.cs` (idêntico ao do W1): `ITerrainFlattening.TryFlatten` e
  `IAirportSurfaces.TryGetSurface`, implementados por `AirportSet` para os aeroportos carregados em
  detalhe completo (thread-safe: array imutável trocado atomicamente; sem alocação por consulta). Os
  aeroportos só com luzes (longe) não aplainam nem sustentam o trem.
- **No globo** (`--terrain real`, padrão; `GameWorld`): o `TerrainTileCache` usa o `AirportSet` como
  aplainamento ao carregar cada tile; quando um aeroporto completo entra ou sai (`AirportSet.Changed`),
  `TerrainTileCache.InvalidateRegion` recarrega só os tiles sob a caixa dele (os mais grossos na hora,
  os finos voltam por streaming; as malhas são refeitas em segundo plano). A física é o `GlobalWorld`
  do W1 com as superfícies dos aeroportos com precedência. O aeródromo sintético do W1 saiu: o início
  padrão é a SBGR 10L do banco, no relevo real.
- **Aplainamento**: a área pavimentada + a faixa preparada das pistas (75 m para cada lado em código
  3/4, 40 m nas menores, 60 m além das extremidades) toma a altura do aeroporto; depois de uma margem
  (30 m) um anel (300 m) mistura (smoothstep) com o terreno natural. Margem e anel são por aeroporto
  (pacotes: Lukla usa 8 m e 60 m para não transformar o penhasco num aterro).
- **Ids de superfície**: `(int)WingSim.Physics.Contact.SurfaceType` (Asphalt 0, Concrete 1, Grass 2,
  Dirt 3, Water 4, Gravel 5 — Gravel é novo, com atrito próprio em `SurfaceFriction`).
- **Geoide**: as elevações do OurAirports (pés MSL) viram elipsoidais pelo EGM2008 do W1
  (`Egm2008Geoid`, adaptador do `GridGeoid`), o mesmo dos tiles do DEM; `ZeroGeoid` no modo plano.
- **Mapa do aeroporto no terreno**: o `GlobeTerrainRenderer` (e o terreno plano) recebem o mapa do
  aeroporto completo mais próximo (`SetAirport`): grama aparada, bordas gastas, faixas, pistas sem
  pavimento e a máscara que descarta o terreno sob o pavimento, amostrados nos eixos do plano do
  aeroporto (girados em relação ao referencial de render pela curvatura).
- **Re-ancoragem do W1** (a cada 20 km): cada aeroporto desenha pela própria matriz plano → render,
  recalculada no quadro em que a âncora muda (`AirportScenery.Replace`).
- `--terrain flat` continua: `AirportWorld` (terreno plano na elevação do aeroporto mais próximo,
  aplainado), com as alturas do aeroporto escritas por vértice na malha polar (sem leitura de textura no
  vertex shader no MojoShader).

### Perfis de pista e rugosidade

- **Perfil longitudinal**: reta entre as elevações publicadas das cabeceiras, ou um perfil levantado
  (`RunwayLayout.Profile`, de um pacote) interpolado por cúbica monótona (Fritsch–Carlson: passa pelos
  pontos, não oscila entre eles, inclinação contínua). Mais abaulamento (1 % padrão) e declividade
  transversal única por pista. O plano dos pátios/taxiways pode inclinar como as pistas (não fica preso
  a 2 % em aeródromos íngremes).
- **Rugosidade** (só a física sente: milímetros a centímetros): perfil aleatório determinístico com o
  espectro ISO 8608, G(n) = G(n₀)(n/n₀)⁻², n₀ = 0,1 ciclo/m, 24 senoides de 0,4 a 100 m de comprimento de
  onda, fases fixas por superfície; o nível vem do IRI (International Roughness Index): G(n₀) ≈
  (IRI/0,78)² × 10⁻⁶ m³ [est]. Típico: pavimento bom 1,5 m/km (RMS ~2 mm), grama 6 (~8 mm), cascalho 8,
  terra 10; taxiways e pátios 2. Os dois trens principais veem perfis correlacionados, não iguais.

### Pacotes de aeroporto (`data/airports/<ICAO>/airport.json`)

Opcionais: todo aeroporto é lido e desenhado só com os dados abertos; um pacote apenas corrige o que eles
não dizem, escrito uma vez, como dado (formato em `data/airports/README.md`):
comprimento, largura, superfície e iluminação de cada pista; perfil levantado; abaulamento, declividade
transversal e rugosidade; por cabeceira, sinalização, ALS, PAPI, rampa e cabeceira deslocada; elevação
do aeródromo; uso do OSM; margens do aplainamento. Primeiro pacote: **Lukla (VNLK)**, 527 × 30 m,
11,7 % em média (9 134 → 9 334 ft), mais suave embaixo e mais íngreme na metade de cima [est], pista
única de pouso pela 06 e decolagem pela 24, sem luzes. Os pacotes também valem no menu (o catálogo monta o
layout com eles). `AircraftEntity.PlaceOnGround` inclina a aeronave conforme o declive do chão sob ela
(arfagem e rolagem medidas ±10 m em volta do CG): nivelada sobre os 12 % de Lukla o trem do nariz batia na
rampa e quebrava. Capturas `w3-vnlk-runway-06.jpg` (de baixo da cabeceira 06, olhando a rampa até o pátio) e
`w3-vnlk-runway-side.jpg`.

### Render (`src/WingSim.Engine/Graphics/Airport`)

`AirportScenery` prepara os dados de GPU de cada aeroporto numa tarefa (`AirportCpuData`) e sobe no
máximo um por quadro; cada aeroporto desenha pela própria matriz plano → render (o plano do aeroporto
gira em relação à âncora do render pela curvatura: 0,2° a 20 km). `Pavement.fx` e `AirportLights.fx`
recebem `PlanToRender`; `Ground.fx` amostra o mapa do aeroporto nos eixos do plano e pinta pistas de
grama/terra (canal A).

### Menus (workstream UI): catálogo e reposicionamento

`AirportCatalog` (`Airports/Database`) implementa o `IAirportCatalog` da UI sobre o banco OurAirports: a busca
da página Location acha qualquer aeroporto do mundo por ICAO, IATA, nome ou cidade (sem acento: "sao paulo";
a tabela de dobra é própria porque o runtime usa globalização invariante, em que `string.Normalize` não
decompõe). Pistas, posições de estacionamento e o diagrama (taxiways e pátios, `GetDiagram`) vêm do **mesmo
`AirportLayout`** que é desenhado e rodado (OurAirports + OSM em cache, alturas MSL), então a cabeceira ou o
stand escolhido no menu é onde a aeronave aparece; o jogo ainda resolve a escolha no layout carregado
(`AirportSession.SelectRunway`/`FindStand`, por designador/nome e, na falta, pelo rumo/posição mais
próximos). O catálogo nunca acessa a rede: aeroporto sem OSM em cache mostra as taxiways e stands
sintetizados até o primeiro voo lá baixar o OSM. Pistas: a principal primeiro (pavimentada, precisão, mais
longa), o que dá a 10L como padrão em SBGR.

O mundo (`GameWorld`) é construído para o aeroporto do setup: ao trocar de aeroporto no menu de setup ele é
montado numa thread de fundo (layout, OSM, relevo, malhas do aeroporto inicial) e instalado quando pronto; no
menu de pausa, "Reposition aircraft" para outro aeroporto monta o mundo novo atrás da tela de carregamento
(LOWI a partir de SBGR: 5,2 s, quadro mais longo 362 ms). Os renderizadores de pavimento e luzes são
compartilhados entre mundos; cada mundo tem seu `AirportScenery`. Sem o banco (primeira execução offline) o
catálogo sintético XWSF continua como reserva, e os testes usam-no. Capturas: `w3-ui-*.jpg`
(`--ui-screenshot setup-location-search --ui-search LOWI`, `setup-location`, `pause-reposition`,
`reposition-airport --ui-search LOWI`).

### Jogo

`--airport <ICAO|IATA> [--runway 10L] [--gate 301]` (padrão **SBGR 10L**, no relevo real; `--gate` implica `--start parking`; `--terrain flat` para o modo plano); `--start approach` usa a
final da pista escolhida; `--runway-condition wet|water:5|slush|ice` define a condição do aeroporto
de partida (vai para `runway.rwycc` e a lâmina d'água do trem); `--osm off` não usa a rede;
`--view-airport` orbita o ponto de referência (capturas). Ferramenta offline:
`dotnet run --project tools/worldgen/airports/WingSim.AirportTool -- info|osm|near|build|download`.

### Capturas (docs/screenshots/w3-*.jpg)

No relevo real (W1), `docs/screenshots/w3-globe-*.jpg`: SBGR de dia e na aproximação da 10L com a Serra da
Cantareira à esquerda, SBGR à noite, LOWI no vale do Inn, SBRJ na Baía de Guanabara e KJFK na Jamaica Bay;
`w3-flat-sbgr.jpg` mostra o modo `--terrain flat`. As anteriores (`w3-<icao>-day/night.jpg`, terreno plano
genérico) conferem layout e luzes de SBGR, SBSP, KJFK, EGLL, SBRJ, LOWI e da pista de grama SDRA com cartas e
imagens: orientação e comprimento das pistas, rede de taxiways, posição dos terminais (SBGR: terminais ao
norte da 10L/28R; EGLL: T5 no extremo oeste; SBSP: as duas pistas entre os quarteirões).

### Chão do aeroporto: correções de outubro de 2026 (`w3-ground-before/after-*.jpg`)

- **Estilhaços cinza nas bordas** tinham duas causas. (1) Faixas de taxiway com extensão quadrada (meia
  largura) nas pontas de junção e esquadria até 2× nas curvas fechadas saíam pela borda da outra taxiway
  quando o ângulo era oblíquo: agora as pontas de junção têm calota redonda e as curvas > 30° junta redonda,
  então cada faixa é exatamente o buffer da sua linha central (teste: todo triângulo de faixa dentro do
  buffer e todo triângulo de pátio dentro do polígono; o SBGR real com o OSM em cache dá 0 triângulos fora).
  (2) O relevo furava o pavimento: a malha do terreno (mais grossa) liga o pavimento aplainado ao anel de
  transição e passa por cima dos acostamentos, e o Terrain.fx só descartava o terreno 3 m para dentro da
  borda. Também as costuras internas entre peças (pista/acostamento, faixa sobre pátio) contavam como borda
  no mapa de distância, deixando o terreno vivo (cor de "verge" cinza) ao longo delas. Agora o contorno usa só
  arestas sem pavimento do lado de fora (`AirportGroundMap.OutlineEdges`), e dentro do contorno o terreno é
  empurrado até 1 % da distância para trás na profundidade, de modo que o pavimento ganha o teste. Os 3 m de
  tolerância do descarte continuam porque ilhas de grama mais finas que o texel (5 m) abriam buracos.
- **Listras de corte**: eram ±5 % de albedo em faixas de 6 m, iguais de qualquer ângulo. Agora são passadas
  de 5 m de cortador, ±3 % no máximo, com o sinal trocando com a direção de visada ao longo da pista, sumindo
  olhando de través e mais fortes olhando a favor do sol (o efeito real de brilho das folhas deitadas).
- **Retângulos escuros na pista**: eram intencionais (remendos de asfalto novo em 8 % das células de
  40 × 9 m, 28 % mais escuros, e tons de faixa de pavimentação de ±5 %). Ficaram 4 % das células, 14 % mais
  escuros, e ±2,5 % nas faixas, que também apareciam como retângulos onde uma peça (marca de espera,
  conector) tem coordenadas (s, t) próprias.
- **Prédios**: fachadas com textura procedural e PBR por classe (`BuildingMaterials`): terminais com
  faixas de vidro escuro e liso entre painéis claros, montantes a cada 1,5 m e janelas acesas à noite
  (≈ 40 cd/m²); hangares com chapa trapezoidal (mapa de normais a cada 0,25 m); galpões com faixa de
  janelas altas; residências com janelas por pavimento; concreto com juntas. Os telhados usam o
  `roof:colour` do OSM (paleta mais próxima) ou o telhado típico da classe (membrana branca nos terminais,
  metal nos hangares, cerâmica nas casas). A malha leva coordenadas em metros (u ao longo do perímetro,
  v = −altura), então os pavimentos ficam nivelados em volta do prédio.

### Aproximação, concordâncias e pátio à noite

- **Largada em aproximação**: usa a rampa publicada da cabeceira (pacote, senão a do layout: ILS/PAPI,
  3° por padrão) e a altura de cruzamento da cabeceira (pacote `thresholdCrossingHeightFt`, senão 50 ft).
  A distância pedida é reduzida se o relevo subir na rampa: livre de 10 m + 5 % da distância (150 m além de
  2,8 km) até a cabeceira, começando 1 km antes do primeiro conflito, nunca a menos de 1 NM. Em Lukla
  (4°, vale do Dudh Koshi) a largada fica a 2,2 NM (`w3-vnlk-approach-4deg.jpg`).
- **Concordâncias**: os ramos de cada junção agora são medidos nas linhas centrais já arredondadas, e o
  comprimento de tangência fica limitado ao trecho reto (até 0,25 m do primeiro segmento). Concordâncias com
  taxiways de grama ou cascalho não são mais asfaltadas. Lados de concordância sobre grama: SBGR 1 655 → 0,
  KJFK 1 021 → 0, SBSP 688 → 0, LOWI 106 → 0, EGLL 6 561 → 10 amostras (a 0,3 m do lado).
- **Luz de pátio em tudo**: os mastros a até 3 km da câmera entram nas luzes locais do quadro
  (`AirportScenery.AddFloodlights`, lobo exponencial ajustado ao "batwing", mesmo fluxo), então iluminam
  aeronaves, prédios e a grama; o orçamento de 12 luzes põe os mastros por último e o pavimento só avalia as
  anteriores (o seu termo por vértice já tem todos os mastros). A medição de exposição dá um décimo do peso
  aos texels mais escuros que um céu sem lua (≈ 10⁻³ cd/m²): o céu negro segurava a média do pátio
  iluminado quatro stops abaixo. O pátio sai com EV 2,9 sem `--exposure` (`w3-sbgr-night-apron-auto.jpg`).

### Pátio à noite, segunda rodada (`w3-sbgr-night-apron-projectors.jpg`, `w3-sbgr-night-terminal.jpg`)

- **Cabeça do mastro**: plataforma e um anel de 8 projetores retangulares (0,6 × 0,55 m) em geometria, e
  8 luzes por mastro, cada uma com 1/8 do fluxo num feixe gaussiano de 30° × 14° (meia intensidade) apontado
  para fora e 45° para baixo (≈ 43 kcd) mais 1 % de espalhamento do vidro: de longe são pontos pequenos, não
  uma bola de brilho. Resolvido na tela, o sprite de um projetor é um retângulo (AirportLights.fx).
- **Janelas e fachadas**: janela acesa vista de fora a 25 cd/m² (interiores de 50–100 cd/m² atrás de vidro
  low-e que passa metade; 2 700 K), galpões ≈ 30, casas ≈ 35; cada vão de 6 m das fachadas de vidro dos
  terminais é um emissor lambertiano que ilumina o pátio à frente (E = π·L·F: ≈ 10 lux a 10 m de um terminal
  de 15 m), somado à iluminância por vértice; os pátios são refinados a 25 m para carregar essas manchas. Com
  a exposição medida (EV ≈ 2,7, cena-chave ≈ 0,8 cd/m²) qualquer janela na faixa física 20–100 cd/m² fica
  4,6–7 stops acima do cinza médio, no ombro do tonemapper: sai creme quente (sRGB ≈ 254, 241, 221), não
  saturada; mais tom exigiria preservação de matiz no tonemapper (cor).
- **Borda do feixe**: a distribuição "batwing" apaga linearmente em cos γ entre 60° e o corte em 75°, no
  modelo por vértice (`ApronFloodlighting.EdgeFade`) e no lobo das luzes locais (`FloodlightLobe`): a mancha
  no telhado do terminal não tem mais borda dura. No terreno, um mastro só é descartado de um nó quando a
  esfera do nó está toda fora do cone de corte, onde o lobo é exatamente zero (`FloodlightLobe.MayReach`);
  os testes conferem a continuidade da iluminância (≤ 1 lux/m em todo o raio) e que nenhum ponto descartado
  receberia luz.
- **Rebatimento do pátio**: cada mancha devolve ρ·Φ (ρ = 0,25) para cima como uma luz local (lobo
  quase lambertiano, fonte de 25 m de raio, ponto representativo 20 m na direção da câmera), no máximo 2 no
  orçamento: ilumina mastros, paredes e a aeronave com queda pelo inverso do quadrado; o terreno e o
  pavimento não a avaliam. Isso substitui o `RenderContext.LocalGroundRadiance`, que vazava para todo o
  terreno distante pela luz de ambiente.
- **Balanço de branco**: a iluminância dos mastros sob a câmera entra no iluminante da cena (soma em XYZ)
  e, acima de ≈ 3 lux, a câmera "daylight" (e o modo adaptativo) se reequilibra para as lâmpadas em
  0,8 × `RenderContext.LampAdaptation`: o concreto sai cinza (sRGB ≈ 117, 108, 98) e não areia.
- **Custo**: no máximo 4 mastros e 2 rebatimentos no orçamento de luzes locais. GTX 1050 Ti, 1600 × 900, pátio
  de SBGR à noite: 16,9 ms por quadro com tudo ligado (antes: 15,9–17,0 ms ligados/desligados; o ruído de
  clock da GPU é maior que a diferença).
- **Céu noturno**: o céu perto do horizonte sai preto (sRGB 0–3 com EV 2,7–3,2), só o brilho natural
  (21,6 mag/arcsec², ≈ 0,2 mcd/m²). Sobre São Paulo o atlas de Falchi et al. (2016) dá 3–10 mcd/m² de brilho
  artificial no zênite e 5–10 × isso perto do horizonte na direção da cidade, laranja-acinzentado (2 700–3 500 K):
  isso fica com o céu (RQ) usando a radiância VIIRS do W2.

### Portões: pátio pavimentado, mastros fora dos stands, posição de parada (`w3-gates-*.jpg`)

- **Stands**: além de `aeroway=parking_position`, uma `taxilane` com o `ref` de um `aeroway=gate` é a linha de
  entrada do stand (SBGR mapeia assim). `StandEnvelope`: a aeronave estacionada mais a folga do Anexo 14 3.13.6
  (4,5 m código C; 7,5 m D–F), envergadura estimada pelo comprimento da linha de entrada menos 10 m (36–80 m; o OSM
  não diz o tamanho do stand).
- **Pátio inferido** (`ApronInference`): os pátios do OSM muitas vezes só abraçam os píers, e havia grama sob a
  aeronave. Por grupo de stands, pátios, prédios, envelopes e taxilanes (23 m) são rasterizados a 2 m (preenchimento
  par-ímpar) e fechados morfologicamente com raio de 20 m (transformadas de distância exatas): toda fresta com menos de
  40 m vira pátio, nada mais largo. O resultado, menos o interior dos prédios, é contornado, simplificado a uma célula e
  pavimentado em concreto na camada mais baixa (`LayerApronFill`), sob tudo o que é mapeado (o estêncil das duas
  passadas não sombreia o que fica escondido). Testes: nenhuma grama nos stands nem entre a parada e o píer em SBGR
  (387 stands) e EGLL (374), quando os extratos estão em `data/world/osm`.
- **Mastros** (`ApronFloodlighting`): os mapeados no OSM (`man_made=mast` de iluminação, `highway=street_lamp` no
  pátio; consulta v3), senão entre stands vizinhos, nas bordas dos pátios e dos pátios sintetizados — nunca dentro de um
  envelope de stand (+2 m) nem a menos da distância a objeto do Anexo 14 Tabela 3-1 de uma taxilane ou taxiway (pelo
  maior código de stand do aeroporto).
- **Parada**: a aeronave para com o trem do nariz sobre o ponto de parada (`AircraftEntity.CgForNoseGearAt`, geometria
  do trem do pacote), alinhada ao último trecho da linha de entrada; antes o nariz ficava 2 m antes (o trem, ~6 m).

### Mobiliário 3D do aeródromo (`AirportFurniture`, `FurnitureMesh`, `FurnitureRenderer`)

Capturas: `docs/screenshots/w3-furniture-*.jpg` (SBGR, EGLL, VNLK). O que o OSM mapeia vale; onde não mapeia,
as regras do Anexo 14 (sinalização, biruta, estruturas de ALS) e do Anexo 10 (ILS) põem o objeto.

- **Dados**: a consulta Overpass passou à versão 2 (`OverpassClient.QueryVersion`): além de `aeroway=*` e
  prédios, nós `aeroway=sign|windsock` e, dentro da área do aeródromo, `highway=service` e `barrier=fence`. O
  arquivo `<código>.json.v` guarda a versão; extratos antigos contam como vencidos e são baixados de novo em
  segundo plano (a primeira carga ainda usa o antigo). `aeroway=jet_bridge` deixou de ser prédio extrudado:
  vira eixo (contorno fechado → linha pelos pontos médios das duas arestas curtas), com a ponta do terminal
  primeiro.
- **Placas** (Anexo 14 Vol I 5.4, Apêndice 4, código 3/4): face de 0,8 m a 0,35 m do chão, células de 0,4 m
  com inscrição de 0,4 m, caixa de 0,3 m, pernas frangíveis. Mandatória (branco no vermelho), posição (amarelo
  no preto com borda amarela), direção (preto no amarelo com seta). Em cada posição de espera: à esquerda da
  taxiway, 12 m além da borda (Tabela 5-5: 11–21 m), voltada para quem chega; a placa de posição fica por fora
  da mandatória, e as cabeceiras são lidas da esquerda para a direita de quem lê (SBGR, taxiway G: "G | 10L-28R").
  Em cada junção de taxiways com designadores diferentes: 45 m antes (60 % do trecho em conectores curtos, no
  mínimo 12 m), à esquerda, a placa de posição e as de direção, com as que viram à esquerda (ou seguem em frente)
  à esquerda dela, em ordem de giro. Só designadores ICAO recebem placa (`A`, `BB`, `Y2E`; não `113L`, linhas de
  stand). Trechos do mesmo nome são encadeados (o OSM divide uma taxiway em cada junção), e uma ponta que termina
  sobre o eixo de outra taxiway (até 3 m) também conta como junção. Placas geradas ficam a ≥ 20 m umas das outras,
  a ≥ 30 m das mapeadas e fora de qualquer pavimento. À noite (balizamento ligado) a face emite pelo Anexo 14
  5.4.1.7 b), operação noturna: branco 100 cd/m², amarelo ≈ 57, vermelho ≈ 11.
- **Birutas** (Anexo 14 5.1.1): as do OSM ou, em cada cabeceira de pouso, 300 m para dentro da pista
  (30 % em pistas curtas) e 75 m além da borda, à esquerda de quem pousa (à direita se houver pavimento; nenhuma
  se ambos os lados forem pavimento). Mastro de 6,2 m; cone de 3,6 m com boca de 0,9 m e cinco faixas
  laranja/branco (a primeira e a última laranja). Desenhado por quadro: aponta a favor do vento da
  `WeatherSnapshot` e sobe com a raiz quadrada da velocidade, de 82° abaixo do horizonte (calmo) a 2° em 15 kt
  (estendido por completo, FAA AC 150/5345-27), com leve tremulação.
- **ILS** (Anexo 10; cabeceiras com marcação de precisão): localizador no prolongamento do eixo, 300 m além do
  fim da pista, 16 elementos log-periódicos numa viga a 1,8 m ao longo de 30 m, com abrigo; mastro do glide
  path treliçado de 15 m, 300 m pista adentro e 150 m ao lado (Anexo 10: 250–450 m e 120–180 m), no lado sem
  pavimento, com três antenas voltadas para a aproximação.
- **Estruturas de ALS**: lâmpadas de aproximação a ≤ 4 m umas das outras formam uma barra (barreta ou
  barra transversal) apoiada em postes a cada ≤ 8 m até o terreno; lâmpadas isoladas ganham um poste; lâmpadas
  embutidas (altura < 0,25 m) ficam sem estrutura.
- **Cercas e vias de serviço**: as cercas do OSM mais o limite do aeródromo como cerca perimetral, a menos que
  as mapeadas somem metade do perímetro. Tela de 2,4 m em postes a cada 3 m com travessa superior; a tela é
  alfa-testada (losangos de 60 mm, arame de 3 mm) com mipmaps que preservam a cobertura (Castaño 2010), então
  ela rareia com a distância em vez de sumir. `highway=service` vira asfalto na camada de pátio (largura do
  OSM ou 6 m), menos os trechos sobre pátios e pistas.
- **Pontes de embarque**: rotunda de raio 2 m sobre coluna, piso a 4,6 m; três túneis telescópicos (2,6 m,
  crescendo 0,12 m por seção em direção à cabine) descendo até a soleira de 3,3 m; cabine de 3,4 × 3,5 × 3 m
  com sanfona; truque de acionamento a 72 % do comprimento, com duas colunas de elevação e uma roda de cada
  lado. Painéis com nervuras e faixa de janelas de 1,0–1,8 m acima do piso.
- **Render**: malhas estáticas por material e célula (400 m para itens pequenos, 1,5 km para os grandes);
  cada parte tem sua distância de desenho (`FurnitureRange`: detalhes 600 m / 1,5 km, pequenos 2 km, grandes
  6 km), o que funciona como LOD discreto (pernas, postes, dipolos e rodas somem primeiro). Cada célula é
  descartada por distância e pelos quatro planos laterais do frustum, e células visíveis consecutivas no buffer
  viram uma só chamada de desenho. O mobiliário é montado num worker depois do aeroporto, com a altura do
  terreno natural (`AirportScenery.TerrainHeight`) misturada pelo aplainamento. Entra no passe opaco e no
  pré-passe de GTAO; não projeta sombra do sol.
- **Custo medido** (GTX 1050 Ti, preset High, 1920 × 1080, `--gpu-timing`, mesma vista com e sem mobiliário,
  500 quadros): SBGR na cabeceira 10L: seção Furniture 0,13 ms, quadro +0,3 ms (21,8 → 22,1 ms); pátio de SBGR
  com 52 pontes no quadro: 0,27 ms, quadro +0,3–0,4 ms. SBGR tem 288 mil triângulos de mobiliário, quase todos
  das cercas, mas só as células próximas são desenhadas.
- **Contagens** (extratos de outubro de 2026): SBGR 38 placas, 2 birutas (OSM), 4 localizadores, 4 glide
  paths, 168 barras de ALS, 52 pontes; EGLL 71 placas, 1 biruta (OSM), 4 + 4 antenas ILS, 16 pontes; VNLK
  biruta e cerca perimetral.

### Limitações conhecidas

- O uso do solo do terreno ainda é procedural (a água e a imagem de satélite chegam com o W2): o relevo,
  o aplainamento e a física já são reais.
- Ao carregar um aeroporto completo só as malhas de terreno dos tiles que tocam a caixa do aeroporto são
  refeitas (`TerrainTileCache.IsCurrent`: a geração do cache vem com a caixa invalidada; as últimas 64
  caixas são lembradas, malhas mais antigas são refeitas por segurança). Os tiles grossos (nível mínimo)
  da região ainda são recarregados de forma síncrona na thread principal.
- No globo, as pistas sem pavimento recebem um só tom (grama seca): a causa era o limite de constantes do
  ps_3_0, que acabou com o Vulkan; o terreno plano distingue grama de cascalho/terra.
- ILS só é conhecido onde o OurAirports lista frequências; nos demais a regra de plausibilidade pode
  errar (ex.: SBSP 35L recebe MALSR).
- Pátio: além de taxilanes e lead-ins do OSM, cada `parking_position` com `ref` num pátio mapeado recebe
  linha de parada (6 m) e o número do stand pintado (fonte de traço, caracteres de 2,4 m, traço 0,3 m, 9 m
  antes da parada); stands mapeados só como nó ganham um lead-in de 50 m. Iluminação de pátio
  (`ApronFloodlighting`): mastros de 25 m a ≈ 75 m, 200 klm cada, distribuição "batwing" com corte total
  a 70°: 20–35 lux nos stands (Anexo 14: 20 lux médios, uniformidade ≤ 4), iluminância por vértice no
  Pavement.fx, mastros como geometria e anéis de lâmpadas como luzes. Na primeira versão só o pavimento recebia essa luz; desde
  "Luz de pátio em tudo" (acima) e o *culling* por *tile* da R-FIX item 2 ela ilumina aeronaves, prédios e grama.
  A captura `w3-sbgr-night-apron.jpg` é dessa primeira versão (`--exposure 3.6`, a de um fotômetro de incidência
  no pátio).
- Mobiliário: as placas só existem onde o OSM dá nome às taxiways que se cruzam (SBGR tem 200 taxiways sem
  nome, então a maioria das junções fica sem placa de direção); placas de pista vazia, de saída de pista
  (Anexo 14 5.4.3.x) e de distância remanescente ainda não são geradas. À noite a placa mandatória (100 cd/m²
  no branco) satura em rosa-esbranquiçado: a exposição noturna e o caminho para o branco do tonemapper
  fotográfico não têm adaptação local (o olho do piloto lê a placa); fica com a V1 (a especificar). O mobiliário não projeta
  sombra do sol, e a biruta segue o vento médio, sem rajadas.
- Cache do OSM: extratos com mais de 30 dias são usados na hora e baixados de novo em segundo plano
  (`OverpassClient.RefreshIfStale`); a próxima carga do aeroporto usa o novo.
- Rumos de pista no menu: magnéticos pelo WMM2025 (`WorldMagneticModel`, testado contra os valores de
  teste da NOAA) na data da sessão; o rumo verdadeiro aparece como texto secundário. Pistas de mão única
  (pacote: `"takeoff": false`/`"landing": false`): Lukla decola pela 24 por padrão, e a largada em
  aproximação vai para a 06.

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
  VNP46A4); cinza médio ≈ 11, um subúrbio iluminado. Incerteza ~1,5× nos níveis médios. A caixa de
  redistribuição tem três pixels de luz (~1,4 km): o composto VIIRS "vaza" ~1 km além da borda da cidade, e uma
  caixa de um pixel deixava esse brilho nos morros florestados vizinhos (Tijuca e Urca tão claros quanto a
  planície); a caixa larga devolve essa luz aos texels construídos de onde ela veio.
- **Ruas (formato v2, níveis 10–11, `--pbf EXTRATO.osm.pbf`):** as vias `highway=*` do OSM (motorway … service,
  largura de `width`/`lanes` ou da classe, `lit=no` excluídas; leitor PBF da frente CITY) viram, no canal B, a
  distância com sinal do centro de cada texel à superfície de rua iluminada mais próxima (16 por texel em volta de
  128; ≤ 128 na rua; 255 a mais de 7,5 texels de qualquer rua ou sem dados). A luz do pixel VIIRS é
  redistribuída com peso = classe × cobertura de rua do texel, e o canal A guarda a radiância da **superfície da
  rua** (média ÷ cobertura, dilatada um texel para o filtro bilinear não escurecer ruas perto das bordas dos
  texels); o primeiro mip volta a ser a média de área. A cobertura sai da própria distância (rampa de um texel:
  `SurfaceTile.RoadCoverage`). Leitores de média de área: `SurfaceTile.MeanRadiance` / `TexelMeanRadiance`
  (a `NightLightField` já aplica a cobertura). Rio: 110 128 vias do extrato estadual, 53 tiles em 22 s.
- **Formato v2:** o sinalizador de mar foi para o G (classe × 20, + 10 no mar; a classe é G / 20 arredondado para
  baixo) para liberar o B para as ruas; arquivos v1 são convertidos na leitura.
- **Formato v3:** os tiles do nível 11 têm **1024²** texels (9,5 m, a resolução da imagem) em vez de 512², para
  que ruas de 7–10 m saiam como linhas perto da câmera e não como manchas; o tamanho vai no cabeçalho, arquivos
  v2 (512²) continuam legíveis em qualquer nível, e o shader recebe o número de texels por tile
  (`SurfaceTransform.w`). Não cabia uma textura só de ruas: o pixel shader do terreno já usa os 16 samplers do
  ps_3_0, e a imagem BC1 não tem alfa. Custo medido sob o lock de GPU (200 quadros, duas execuções), terreno
  antes → depois: SBGR 10L baixo de dia 5,77 → 5,75 ms, São Paulo à noite a 5000 ft 6,91 → 6,89 ms (sem
  mudança); memória ~4 MB a mais por tile de nível 11 residente (5,6 contra 1,4 MB com mips); disco do nível
  11 de 31 para 70 MB (Rio 35 tiles a 304 KB, SBGR/São Paulo 140 a 400 KB). Captura:
  `docs/screenshots/w2-sp-night-fine-streets.jpg` (1200 ft: ruas em linhas perto, postes em pontos além).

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
  5. `Texture2D.SetData` do DesktopGL termina com `glFinish`: cada chamada esvazia a fila da GPU (medido:
     +4,4 ms por quadro com um upload por quadro, a GPU ociosa enquanto a CPU espera). Nada da W2 sobe textura
     por quadro: os valores que mudam todo quadro (tempo da animação) vão por constante do vertex shader
     (`LayerFrame`) e a exposição pelo `PreExposure` que o shader já tem; a paleta só sobe quando o conteúdo
     muda (vento, latitude, noite em degraus de 1/64); as ondas são sintetizadas na GPU (§8.7). Uploads de
     tiles de imagem/superfície ainda passam por `SetData` (um por nível de mip) enquanto o streaming chega.

### 8.7 Água

- **Estatística:** Pierson–Moskowitz (H_s = 0,21 U²/g, ω_p = 0,877 g/U, testados) com espalhamento cos²;
  inclinação quadrática média total de **Cox & Munk** (σ² = 0,003 + 5,12·10⁻³ U₁₂,₅, testado contra os
  valores do artigo); a parte que as ondas resolvidas mostram tem forma fechada (α/4 · E₁(β (ω₀/ω_c)⁴),
  testada contra integração numérica), e o resto vira rugosidade (Beckmann m² = σ²). Largura do brilho do sol
  (meia largura a meia altura, sol e observador no nadir) testada contra a densidade de Beckmann: ~14° a
  3,5 m/s, ~27° a 13 m/s.
- **Ondas, sintetizadas na GPU** (`OceanWaves.fx`, `OceanWaveComponents`): por cascata, 64 componentes de seno
  do espectro (bandas logarítmicas; a amplitude de inclinação de cada uma carrega exatamente a variância da
  banda pela forma fechada; direções pelo espalhamento cos²; vetores de onda inteiros, então o alvo de 128²
  repete sem costura; frequências da dispersão de água profunda arredondadas a ciclos inteiros de 120 s), num
  render target de meia precisão com mips gerados pelo driver — uma chamada de desenho por quadro e nenhum
  upload. `OceanWaveField` (FFT de Tessendorf 2001, duas cascatas de 128², só inclinações) fica como referência
  do mesmo espectro (teste). **Sem grade:** as cascatas são amostradas
  em reticulados girados por rotações racionais, (4, 3)/5 e (12, 5)/13 — nem alinhados aos eixos nem um ao
  outro, períodos de 409,6 m e 78,8 m (razão 5,2, não potência de 2), e ainda exatamente periódicos no wrap
  de 16 384 m do padrão; o espectro de cada cascata é gerado com o vento no referencial dela e as inclinações
  voltam para leste/sul no shader. Metros de Mercator × cos(lat) = metros no chão (tamanho real em qualquer
  latitude). Variância da soma e do campo FFT = a do espectro (testes). O brilho do sol é filtrado pela variância (mips das
  inclinações + a variância não resolvida na rugosidade), nunca por realces amostrados num ponto.
- **Oceano procedural (W1, tiles sem camadas):** o mesmo princípio — dois reticulados de ruído girados
  (atan 3/4 e atan 4/3) no lugar do reticulado alinhado aos eixos que deixava o brilho "quadriculado", e
  rugosidade de Cox–Munk a uma brisa moderada (0,42 perceptual) no lugar de 0,06.
- **Sombreamento único** (perto e longe; dois caminhos deixavam uma costura): brilho do sol GGX com α da
  variância não resolvida (o lobo se alarga com o vento e com a distância), reflexo de Fresnel do céu
  pré-filtrado (IBL), sombra do avião pelas cascatas até 600 m, sombra de nuvem.
- **Corpo d'água:** modelo de dois fluxos sobre fundo de areia pela profundidade da batimetria
  (R = R∞(1 − e^{−2K_dH}) + ρ_b e^{−2K_dH}; R∞ do oceano claro e K_d de Jerlov I–II) **só onde não há imagem
  Sentinel-2** (base Blue Marble: oceano azul-marinho chapado, não é cor d'água). Onde há Sentinel-2 (texels
  ≤ 40 m, transição até 160 m), lagos, costas e mar inteiro tomam a cor da própria imagem — a média de 8 texels
  (navios, esteiras e brilho somem), limitada a 0,04, menos o reflexo de céu (~0,004). O satélite vê a
  turbidez: a Baía de Guanabara mede (0,009, 0,013, 0,008), verde-acinzentada, que o modelo de água clara sobre
  areia rasa (ETOPO 5–15 m) pintava de turquesa; o mar ao largo de Copacabana mede (0,014, 0,020, 0,016).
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
−4°). Um centro urbano a 100 nW cm⁻² sr⁻¹ vira ~0,3 cd/m² de média (coerente com ruas iluminadas a
0,5–2 cd/m², EN 13201, em ~20 % da área). Essa média sai das **ruas reais do OSM** (§8.5): o shader acende a
superfície da rua com anti-aliasing sobre o pixel (pixels < ~3 m), em poças de luz sob postes. Mais longe a luz
se **concentra em postes**: um poste por célula de 25 m num ponto aleatório, carregando a luz da célula (a média
de área no ponto, lida no nível 0 — zero fora das ruas, então os postes acompanham as ruas — vezes a área da
célula), mostrado como a sua poça (~6 m de raio) ou no pixel que o contém; a célula cresce com o pixel em oitavas
(um poste a cada ~2,5 pixels, as duas oitavas mais próximas misturadas), então os pontos ficam esparsos e claros
até o horizonte e só além de pixels de 150–300 m vale a média. A energia se conserva na média; os pontos ficam
acima do limiar em que o olho perde a cor (~0,1 cd/m², `Mesopic` do PostFinal), e o chão entre as ruas fica
quase preto. O reticulado sintético de 90 m saiu.
**Cor:** sódio de alta pressão ~2000 K (xy 0,52, 0,42; Rec.709 linear (2,40, 0,68, 0,02) a luminância 1) e LED de
4000 K (xy 0,380, 0,377; (1,414, 0,924, 0,533)), ambos sobre o lócus de Planck, sorteados por poste com a fração de
LED por bairro (~1/3: São Paulo trocou boa parte da iluminação por LED 4000 K em 2019–2022). Medido com
`--check-night-colour 4000` (RQ) sobre São Paulo a 5000 ft às 21 h: o chão aceso pelo terreno lê **3692 K** (xy
0,407, 0,422; mediana do chão no código 5) com `--city off`; com a cidade 3D ligada, 4479 K — as janelas dos
prédios (frente CITY) são mais brancas. Antes: 4994 K (xy 0,348, 0,381), um lavado cinza-esverdeado.
Captura: `docs/screenshots/w2-sp-night-lamps.jpg`.
**Exposição:** a medição noturna atual para em EV −3 sobre a cidade (meio peso ao que passa 4 EV acima da
adaptação), o que deixa uma cidade inteira ~20× acima do cinza médio; as capturas noturnas usam
`--exposure -1` (olho adaptado à cidade) — ajuste da medição repassado à frente de look. Depois da medição
noturna da W3 (ba27b33) a mesma vista mede EV −0,97 em automático; a frente de look vai unificar cidade, mar
e pátio num esquema só.

**Fontes do brilho do céu (`NightLightField`, World).** O céu sobre a cidade (lei de Walker, brilho ∝ fluxo ·
d^−2,5; modelo de Garstang) precisa da distribuição das fontes em escala de quilômetros, não das ruas. A
`NightLightField` mantém uma grade de 16 × 16 células de 4 km (64 km) centrada na câmera, presa a células
inteiras, com a luminância média do chão em cd/m² **com as luzes acesas** (sem o fade do crepúsculo: quem
usa aplica `NightLightField.LightsOn(elevação do sol)`, a mesma curva do terreno). A média é linear em
radiância, sobre 8 × 8 amostras por célula nos tiles de superfície do nível 6 (~600 m), então o total bate com
o que o terreno emite. Reconstruída só quando o centro muda de célula ou chegam tiles novos (`Version`);
`ValidCells` separa "sem dados" de "escuro". Exposta como `GameWorld.NightLights`, atualizada em
`BeginFrame` antes do `Prepare`; a frente de look envia a grade como constantes de shader quando `Version`
muda. Medido: centro de São Paulo 0,74 cd/m² num raio de 4 km, 0,48 cd/m² em 30 km.

### 8.10 Comandos

```bash
dotnet run --project tools/worldgen -- imagery --region S,W,N,E [--levels 6-11] [--dates 2019-01-01/2024-12-31] [--max-cloud 20] [--scenes 3]
dotnet run --project tools/worldgen -- surface --region S,W,N,E [--levels 6-11]
dotnet run --project tools/worldgen -- layers-preview --region S,W,N,E --level 11 --layer imagery|class|water|lights|streets --out x.png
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

### 8.10a Base global dos níveis 4–6 (`worldgen basemap`, Blue Marble NG)

Fora das regiões assadas com Sentinel-2, os níveis 4–6 (~1,2 km a ~300 m por texel) vêm do **NASA Blue
Marble: Next Generation**, julho de 2004, mapa base sem sombreamento de relevo nem batimetria (8 JPEGs de
21 600², 15″ ≈ 460 m, domínio público; 335 MB baixados uma vez para `sources/bluemarble/`). Julho porque o
verão do hemisfério norte tem o mínimo de neve sazonal sobre terra; a neve do tempo vem por cima. As
variantes `world.topo.*` não servem: o relevo já é iluminado pelo renderizador.

- **Cor:** o BMNG é refletância MODIS esticada para 8 bits, não albedo. `BlueMarbleColour` leva a
  **luminância** por Y_albedo = 0,646 · Y^0,710 e mantém a cromaticidade do próprio BMNG (curvas por canal,
  ajustadas em vegetação, extrapolavam para neve lilás e deserto rosado). O ajuste vem de
  `worldgen basemap-calibrate`, por **casamento de quantis** contra o albedo Sentinel-2 dos tiles de nível 7
  (média sobre cada pixel de 15″, só terra) em quatro regiões: São Paulo 0,522·Y^0,687, Canberra 0,478·Y^0,563,
  Rio 0,920·Y^0,801, Andes 0,761·Y^0,789; diferem por estação e névoa (o BMNG é de julho), e a média log–log fica
  a ±20 % de cada uma em Y = 0,04. Quantis e não regressão: com cenas de anos diferentes, o espalhamento
  achataria uma regressão (erro nas variáveis). Pixels brancos saturados vão para o albedo de neve fresca
  (0,85). `basemap --force` reescreve só os tiles listados em `imagery/basemap.list` (nunca um Sentinel-2).
- **Amostragem:** cada texel é a média de até 4 × 4 leituras bilineares sobre a sua área (filtro de caixa).
  Cada tile de saída cabe dentro de um único tile BMNG de 90°, que é decodificado uma vez (1,4 GB) por vez.
- **Oceano:** o nível 4 é escrito em todo lugar (é o que o oceano aberto usa como ancestral, e um tile só de
  mar vira um JPEG pequeno); os níveis 5–6 só onde a camada de superfície tem terra.
- **Idempotente e retomável:** tiles existentes (Sentinel-2 ou de uma rodada anterior) nunca são
  sobrescritos sem `--force`; o download vai para `.part` e é renomeado ao terminar.
- **Superfície global:** `worldgen surface --region -90,-180,90,180 --levels 4-6`. Nesses níveis o padrão 3 × 3
  de água lê o mesmo overview do WorldCover que a amostra (o 80 m custaria ~4 GB no mundo todo para um
  detalhe que um texel de 600 m não mostra; medido no cabeçalho do tile S24W048: overviews de 3,1 / 0,9 /
  0,25 / 0,07 MB em 80 / 160 / 320 / 640 m), e as luzes noturnas são a média dos pixels Black Marble sob o
  texel (até 8 × 8), para que um tile grosso carregue a mesma luz total que os finos.

**Gerado (12/10/2026):** superfície 477 / 1 879 / 7 432 tiles nos níveis 4 / 5 / 6 (54 min, 200 MB; buracos só
na Antártida, onde não há WorldCover nem polígono de mar: lá a imagem vale sozinha), imagem 512 / 1 886 / 7 597
tiles (634 MB, 65 KB/tile, 7,7 min; os tiles 5–6 só de mar aberto ficam de fora e usam o nível 4). Disco total
em `imagery/` 820 MB e `surface/` 356 MB, mais as fontes: Blue Marble 335 MB, overviews do WorldCover 353 MB,
Black Marble 671 MB (os 8 tiles inteiros). Capturas a FL350 (Alpes, Saara, Amazônia, Himalaia, Rochosas,
Austrália, Atlântico) em `docs/screenshots/w2-global-fl350.jpg`; EGLL e SBGR baixos em `w2-global-airports.jpg`.
GPU do terreno (GTX 1050 Ti, 1600 × 900, máquina compartilhada, `--gpu-timing`), com / sem camadas: Alpes 3,2 /
3,6 ms, Saara 4,5 / 4,6, Amazônia 2,6 / 3,3, Rochosas 2,3 / 3,0, Austrália 1,9 / 2,7, Atlântico 4,6 / 4,5, SBGR
4,5 / 4,6: a base global custa o mesmo ou menos que o material procedural. A primeira calibração por canal
deixava a neve lilás e o Saara rosado; a atual (luminância, cromaticidade do próprio BMNG) não.

```bash
dotnet run -c Release --project tools/worldgen -- surface --region -90,-180,90,180 --levels 4-6
dotnet run -c Release --project tools/worldgen -- basemap                 # global, níveis 4–6
dotnet run -c Release --project tools/worldgen -- basemap-calibrate --region S,W,N,E
```

### 8.10b Primeiro plano e grama de aeródromo

Um texel de imagem ampliado na tela é borrão, nunca primeiro plano:

- **Perto da câmera** (6–20 texels da imagem: 60–190 m com 10 m) a imagem dá lugar à sua média de 8 texels
  (mip 3), que tinge os materiais de detalhe da classe (fotos de 3,2 m e 41 m).
- **Grama de aeródromo** (mapa do aeroporto da W3, canal de grama) onde um texel cobre mais que ~1–3 pixels: a
  cor base é o material de grama aparada (`AirportGrass`, paleta 5/6), e a imagem só entra como tinta de
  baixa frequência — secura (R/G, no máximo metade do caminho até a grama seca) e brilho (±10 %), nenhum dos
  dois a menos de ~30 m do pavimento, cujo cinza vazaria. Detalhe e rugosidade de grama forçados ali.
  Medido em SBGR 10L (`--orbit 160,3,45`, `--tonemap measurement`, faixa de grama a ~20 m):
  antes Y 0,148, G/R 0,94, G/B 1,15 (marrom-acinzentado); depois Y 0,126, G/R 1,41, G/B 2,73; a grama
  calibrada da W1 na mesma vista dá Y 0,117, G/R 1,50, G/B 3,23. (O "0,15–0,2" citado para grama é o albedo de
  onda curta, puxado pelo infravermelho; no visível a folhagem tem Y ≈ 0,11–0,13, ColorChecker "foliage".)
  Capturas: `docs/screenshots/w2-sbgr-grass-before.png`, `w2-sbgr-grass-after.png`.
- **De longe o aeródromo é o próprio satélite** (outubro de 2026, depois do "adesivo colado": de longe a grama
  aparada saía um tapete verde liso e saturado, cortado seco na borda): o material de grama aparada só vale para
  pixels < 1 m (some até 2 m); além disso fica a imagem Sentinel-2, com os padrões de corte, manchas secas e
  verdes e drenagens reais. A menos de ~30 m do pavimento, onde os pixels de 10 m misturam concreto, a imagem
  mantém só o brilho (0,7–1,4 × o da grama aparada) sobre a cromaticidade da grama. A borda do terreno do
  aeródromo é esfumada em ~80 m. Medido em SBGR a 2500 ft, 1–3 km (`--tonemap measurement`): dentro antes
  Y 0,080, G/R 1,37, desvio de Y 0,005 (liso e saturado); dentro depois Y 0,085–0,094, G/R 1,10–1,12, desvio
  0,020–0,032; fora Y 0,073–0,080, G/R 0,99–1,15, desvio 0,012–0,028 — dentro da variação natural. Captura:
  `docs/screenshots/w2-sbgr-airfield-after.jpg`.
- O shader com camadas passou para `TerrainLayeredPS.fxh`, compilado duas vezes: as vistas de depuração têm
  uma técnica própria (`GlobeTerrainLayeredDebug`), porque não cabem mais nos registradores do ps_3_0 ao lado
  do material completo.

### 8.10c Rio de Janeiro e cumes medidos

Região assada (−23,08 … −22,74; −43,52 … −43,02: SBRJ, SBGL, Baía de Guanabara, Niterói, Tijuca, Pão de
Açúcar, Corcovado, Copacabana/Ipanema, Barra e Jacarepaguá): relevo níveis 4–11, imagem Sentinel-2 níveis 6–11
(54 tiles, 10,7 MB, 17 min) e superfície 6–11 (53 tiles, 4,7 MB). Capturas antes/depois:
`docs/screenshots/w2-rio-sbrj.jpg` (decolando da 20L para o Pão de Açúcar), `w2-rio-copacabana.jpg` (sobre
Copacabana olhando o Pão de Açúcar) e `w2-rio-corcovado.jpg` (o Corcovado visto da enseada de Botafogo).

**O relevo cortava os monólitos, e não por causa da malha.** O CDLOD desenha o nível 11 (postes de 38,2 m N–S ×
35,1 m L–O nessa latitude) até ~4,2 km da câmera a 1600 × 900 (6 pixels por célula), com transição para o nível 10
até ~5,7 km. Medido na fonte: o próprio Copernicus GLO-30 dá ~328 m ao Pão de Açúcar (392 m no OSM, 396 m
publicados) e ~632 m ao Corcovado (710 m): o DSM de radar de 30 m arredonda topos estreitos (layover e sombra
nas paredes quase verticais). Os postes do nível 11 perdiam mais ~8 m e ~30 m. Um nível 12 ganharia esses
~10–30 m, não os 60–80 m que faltam.

Correção (`SummitCorrections`, aplicada a toda leitura do DEM no construtor de tiles, então todos os níveis
concordam): onde um nó OSM `natural=peak` com `ele` fica entre 15 e 150 m acima do máximo do DEM a até 200 m
do nó, o relevo num raio de 500 m é esticado:
h' = min(h + d · w(r) · ((h − pé)/(h_máx − pé))², h_medido), com o pé no 20.º percentil de um anel de 500 m.
O topo chega à altura medida, o pé não se move, e o quadrado deixa as encostas baixas quase intactas enquanto a
parte alta fica mais íngreme, que é a forma de domo que o radar arredondou. Cumes de
`sources/summits/*.csv` (colunas pelo cabeçalho; o extrato do Rio veio da frente CITY, OSM ODbL). No Rio: 25 de
590 cumes corrigidos; no nível 11, Pão de Açúcar ~383 m e Corcovado ~703 m (antes ~320 m e ~598 m).
`worldgen summits --region …` lista as correções; depois `worldgen bake --levels 8-11 --force` na região.

Praias saem como areia (imagem + classe "bare"), a arrebentação aparece como espuma ao longo da costa com o
vento do tempo, e a Tijuca fica verde-escura (classe árvore). Lacunas: a cidade é imagem de 10 m (os prédios 3D
são da frente CITY); a água da baía é mais turquesa que o verde-acinzentado real (a cor vem da imagem, e a
névoa da baía não é modelada).

### 8.11 Correções no terreno da W1 feitas pela W2

- **"Lençol verde no céu" e "mar" em volta de SBGR durante o streaming:** com só o nível 4 residente, os
  triângulos de 4,9 km sob o aeroporto ficavam ~10 m acima da pista (nenhuma amostra caía dentro da área
  aplainada), e a câmera na pista enxergava o terreno por baixo. Agora as células de níveis com espaçamento
  > 100 m são sondadas 4 × 4 pelo aplainamento e têm os cantos rebaixados (nunca elevados) até a altura do
  aeroporto (`TerrainTileCache.ApplyFlattening`; teste `CoarseTilesNeverRiseAboveASmallAirport`).
- **Linha no chão, um lado mais escuro:** a troca dura entre o sombreamento completo e o distante a 2,5 km;
  agora as duas se misturam entre 2 e 3 km (`ShadeTerrain`, nos dois pixel shaders).
- **Oceano "quadriculado":** ver §8.7 (reticulados girados, rugosidade de Cox–Munk).

### 8.12 Desempenho medido (GTX 1050 Ti, 1600 × 900, TAA, `--gpu-timing`, mesma vista com `--layers on|off`)

| Cena | Terreno (sombreado) on / off | Quadro inteiro on / off |
|---|---|---|
| Canberra, 3 000 ft AGL | 4,76 / 4,88 ms | 13,4 / 13,2 ms |
| Mar a 5 000 ft (vento 12 kt) | 3,76 / 5,31 ms | — |
| SBGR / Serra do Mar, 7 000 ft | 4,44 / 4,82 ms | — |

O shader com camadas é **mais barato** que o material procedural da W1 (sem os cinco mapas de foto nem as
parcelas procedurais); a síntese das ondas é um desenho de 128² (< 0,1 ms). O custo total da W2 no quadro é
~0,2 ms, dentro do orçamento de 1,5 ms. (Antes de eliminar os uploads por quadro, o `glFinish` do `SetData`
custava ~4,4 ms de GPU ociosa; ver §8.6.) Máquina compartilhada com outras frentes: números de CPU inflados.
Memória: imagem BC1 1024² com mips = 0,7 MB, superfície 512² RGBA8 = 1,4 MB; limites de 192 + 160 texturas
(~400 MB no pior caso, ~30–40 MB nas cenas acima).

### 8.13 Lacunas conhecidas

- **Cobertura:** só as regiões assadas têm camadas; fora delas o material procedural da W1. Falta uma base
  global dos níveis grossos (≤ 5–6) e um modo de gerar sob demanda em voo (o S2 a ~1,8 MB/s é lento demais
  para o nível 11 em tempo real; os overviews de 160 m dariam os níveis grossos).
- **Perto do chão** a imagem de 10 m fica macia abaixo de ~500 ft apesar dos detalhes; NAIP (EUA) e imagem
  aérea aberta de outros países ficam para depois.
- **Exposição noturna:** a medição para em EV −3 sobre cidades (§8.9); as capturas noturnas usam
  `--exposure -1`. Ruas reais (OSM) no lugar do padrão.
- **Água:** reflexo de nuvens no espelho d'água (hoje só o céu pré-filtrado), swell independente do vento
  local, altura das ondas para hidroaviões, transição da cor de água com a profundidade em lagos (sem
  batimetria de lagos).
- **Exposição automática sobre o mar:** o mar mais escuro (físico) faz a exposição automática subir; com EV
  fixo a comparação fica correta. Repassado à frente de look.
- **Luzes noturnas:** composição Black Marble 2016 invertida (~1,5×); o VNP46A4 (radiância medida) exige login
  Earthdata e um leitor HDF5.
- **Uploads de streaming:** cada tile de imagem/superfície ainda faz um `SetData` por nível de mip (um
  `glFinish` cada) quando chega.

## 9. Cidades em 3D (workstream CITY)

Prédios e pontes do OpenStreetMap no mundo inteiro, assados offline em tiles do mesmo quadtree e transmitidos em
streaming; validado no Rio de Janeiro e em São Paulo. Nada disso vai para o repositório: os tiles ficam em
`<data>/city/13/X/Y.wsc`, ao lado do relevo e das camadas.

### 9.1 Dados e licenças

| Dado | Origem | Licença | Tamanho medido |
|---|---|---|---|
| Prédios, `building:part`, ruas, ferrovias, pontes, nós de monumentos | extratos `.osm.pbf` regionais: Geofabrik ou **openstreetmap.fr** (mesmos dados; o Geofabrik baixava a ~40 KB/s daqui, o openstreetmap.fr a ~0,5 MB/s) | ODbL, "© OpenStreetMap contributors" (os tiles são base derivada, ficam com a ODbL e não são redistribuídos) | estado do RJ 92 MB, estado de SP 382 MB (`sources/osm-extracts/`) |
| Uso do solo para o preenchimento procedural | camada de superfície da W2 (ESA WorldCover, CC-BY 4.0) | — | já em disco |
| Modelos de marcos mapeados só como nó | `data/world/landmarks.json` (caixas com dimensões publicadas, cada entrada com fonte) | dados do projeto | 1 entrada (Cristo Redentor) |

O Overpass não é usado para cidades (a W3 continua usando por aeroporto): um extrato regional é um download só e
não sobrecarrega servidores públicos. Leitor PBF próprio (`World/City/Osm/OsmPbfReader.cs`: blobs zlib, nós densos,
ways, relações; ~400 linhas, sem dependência), em três passadas paralelas (relações → nós da caixa → ways).

### 9.2 Bake (`worldgen city`)

```bash
dotnet run --project tools/worldgen -c Release -- city --region -23.08,-43.52,-22.74,-43.02 --pbf rio-de-janeiro-latest.osm.pbf
dotnet run --project tools/worldgen -c Release -- city --region -23.75,-46.85,-23.40,-46.35 --pbf sao-paulo-latest.osm.pbf
dotnet run --project tools/worldgen -- city-info --region S,W,N,E          # contagens e tamanhos
dotnet run --project tools/worldgen -- osm-find --pbf X.osm.pbf --name "Cristo"   # marcação de marcos
dotnet run --project tools/worldgen -- osm-points --region S,W,N,E --pbf X.osm.pbf --out picos.csv  # picos (W2: correção do DEM)
```

- **Geometria:** ways fechados e multipolígonos (`type=multipolygon`, anéis encadeados pelos nós de ponta, buracos
  atribuídos ao anel externo que os contém). Um `building:part` substitui o contorno que o contém (Simple 3D
  Buildings). Footprints < 6 m² ou com nó fora da caixa (+0,01°) caem. Cada prédio vai para o tile do seu centroide
  (não é recortado).
- **Classe** (`BuildingTags.Classify`): casa, apartamentos, comercial, industrial, religioso, cívico, garagem,
  estádio, torre; `building=yes` olha `amenity`/`shop`/`office`.
- **Alturas** (`BuildingHeights`, testadas): `height` (com `m`, `ft`, vírgula decimal) é o topo com o telhado;
  senão `building:levels` × altura de pavimento da classe (3,0 m residencial, 3,8 comercial, 4,0 cívico, 6,0
  industrial/religioso; CTBUH) + 0,6 m de platibanda ou o telhado; `min_height`/`building:min_level` levantam a base.
  Uma altura ou um número de andares **impossível** para o prédio é descartado e cai na regra seguinte
  (`BuildingHeights.IsPlausible`: acima de 830 m, a maior estrutura já construída; acima do máximo da classe, 40 m para
  garagens, coberturas e casas, 170 m para templos, 120 m para estádios; mais esbelto que 30 × o lado curto da planta,
  salvo torres; mais de 165 andares). Caso real: o way 1250470004, uma cobertura perto do Campo de Marte, tem
  `height=5824` no OSM e virava uma torre de 900 m (FECHA 7.1); o relatório do *bake* conta os descartes
  (`ImplausibleTags`). As torres pontuais (`man_made`) acima de 830 m também caem.
  Sem nada marcado: **estatística regional** dos prédios marcados do mesmo grupo de classe e faixa de área (< 60,
  60–150, 150–400, 400–1 000, 1 000–3 000, > 3 000 m²) nos 3 × 3 tiles em volta (~7 km), com ≥ 12 amostras, senão a
  célula de nível 11 (~10 km), senão a região inteira; cada prédio sorteia, de forma determinística pelo id, um
  quantil entre 25 % e 75 % (uma rua de prédios sem tag varia como as marcadas vizinhas). Sem estatística: padrões
  por classe e área (casa 1–2 pavimentos; `yes` de 1 a 4 pela área).
- **Telhados:** `roof:shape` (duas águas, quatro águas, piramidal, uma água, cúpula; os demais no mais próximo). Sem
  tag: casas e prédios baixos quase retangulares (≥ 85 % da caixa orientada) ganham telhado cerâmico (quatro águas
  60 %, duas águas 40 %; metade dos `yes` pequenos fica com laje); altura do telhado a 25° sobre meia largura da caixa
  orientada mínima, salvo `roof:height`/`roof:levels`.
- **Cores e material:** `building:colour`, `roof:colour`, `building:material`; senão por classe e sorteio (fachada
  de vidro em ~55 % das torres comerciais > 40 m, metal em galpões).
- **Marcos:** nós `man_made=statue|tower|mast|…` com `height` viram prismas finos; nós listados em
  `data/world/landmarks.json` viram o modelo de caixas do arquivo. O Cristo Redentor é só um nó (`man_made=monument`,
  sem altura) no OSM: o arquivo dá estátua de 30 m sobre pedestal de 8 m, envergadura de 28 m, revestimento claro de
  pedra-sabão, de frente para o leste (braço direito para a Zona Sul [est]). O Maracanã é um multipolígono
  `building=stadium` sem altura: 5 pavimentos de 6 m pela regra de estádio grande (30 m; real ≈ 32 m).
- **Pontes:** highways e ferrovias com `bridge=*` (≠ `no`): linha central, largura (`width`, senão faixas × 3,5 m +
  1,5, senão o padrão da classe), `layer`, e se cada ponta continua em outro way de ponte (a Rio–Niterói tem dezenas
  de ways).
- **Preenchimento procedural** (`CityInfill`, marcado `Synthetic`, id 0): onde o WorldCover diz construído, o OSM tem
  as ruas e a cobertura mapeada em 120 m é < 4 %, lotes ao longo de cada rua local (residencial, sem classificação,
  living street, terciária, secundária — **não** `service`, que corre em estacionamentos, pátios industriais e
  aeroportos; testada 8–14 m, recuo 2–5 m, profundidade 10–22 m) que só ficam se cantos, meios das arestas e centro
  estiverem em terra construída, seca, fora das ruas (largura da classe + 2 m) e de prédios mapeados (+2 m), e fora das
  **restrições** (`CityConstraints`, das áreas do OSM): aeródromos (`aeroway=aerodrome`) + 150 m, pátios e áreas de
  pista/taxiway + 30 m, linhas de pista/taxiway (meia largura + 30 m), estacionamentos (`amenity=parking`) + 3 m,
  ferrovias (8 m) e todo `landuse` que não seja residencial, comercial, industrial ou varejo (parques, lavoura, mata,
  cemitérios, militar…), além de `leisure` de parques e campos, `natural=*`, escolas, hospitais e presídios
  (testes). 1–4 pavimentos (45/40/12/3 %), metade com laje. Sem ruas no OSM, nada é inventado.
- **Aeroportos:** um prédio do OSM que toque um aeródromo fica com o aeroporto (a W3 o desenha) e sai da cidade; depois
  do preenchimento, o bake monta o layout de cada aeroporto da região (pequeno, médio, grande: OurAirports + o OSM em
  cache, o mesmo que o jogo desenha) e remove todo prédio, do OSM ou procedural, com vértice ou centroide no pavimento
  ou dentro da cerca, que contenha um vértice de pavimento, ou que encoste numa via de serviço
  (`AirportKeepOut`). Em execução, `CityAirportExclusion` ainda pula prédios dentro da cerca, a 25 m da área aplainada
  ou dentro de um prédio de aeroporto carregado (dados assados antes, aeroportos sem cerca mapeada).
- **Formato `.wsc`:** cabeçalho de 40 bytes + Brotli de varints; pontos em ponto fixo 1e-7° com delta zigzag, alturas
  em decímetros, cores sRGB (`CityTileCodec`, ida e volta testada).

Medido (máquina compartilhada, carga ~70 em 16 núcleos):

| Região | Prédios OSM | dos quais com `height` / `levels` / estimados | Partes | Preenchimento | Pontes | Tiles | Disco | Bake |
|---|---|---|---|---|---|---|---|---|
| Rio (W2: −23,08…−22,74; −43,52…−43,02) | 180 722 | 94 343 / 4 679 / 81 700 | 9 995 (7 126 contornos substituídos) | 214 496 | 2 463 | 275 | 6,6 MB | 4 min |
| São Paulo e Campinas (−23,75…−22,85; −47,25…−46,35) | 2 191 488 | 2 007 268 / 14 825 / 169 395 | 2 287 | 591 103 | 4 664 | 1 558 | 65 MB | 19 min |

Deixados aos aeroportos: 350 prédios do OSM no Rio, 515 em São Paulo; removidos pelos layouts: 4 e 7.

São Paulo tem a importação de edificações da prefeitura (alturas em quase tudo); no Rio, metade das alturas vem da
regra regional. A Zona Norte e a Baixada têm ruas mapeadas e poucos prédios: é onde está quase todo o preenchimento.

### 9.3 Runtime

- **World** (`World/City`): `CityTileCache` (decodificação numa thread, LRU de 192 MB, pedidos por prioridade que
  caducam, leitura sem lock) e `CityObstacles.Tallest(lat, lon, raio)`: o prédio de topo mais alto (elipsoidal, pelo
  tile de relevo mais fino residente) numa área, para rádio-altímetro e alerta de terreno — sem colisão nesta rodada
  (teste: sem alocação).
- **Malhas** (`Engine/Graphics/City/CityMeshBuilder`, numa thread, só depois que o tile de relevo de nível 11 sob o
  tile da cidade está residente): quatro níveis, cada um em 4 × 4 células do tile.
  - *Perto:* prisma do footprint (contorno simplificado a 0,25 m, buracos inclusive), paredes com normal para fora;
    a base desce até 0,5 m abaixo do ponto mais baixo do relevo sob o contorno (nunca flutua numa encosta) e o topo
    fica `height` acima da média do chão; telhados inclinados na caixa orientada (beiral de 0,3 m nas casas) ou,
    em footprints convexos, piramidal/cúpula; senão laje triangulada (teste: nenhum triângulo fora do footprint ou
    dentro de um buraco, área igual); pontes com tabuleiro, guarda-corpo e pilares a cada 45 m onde o tabuleiro
    fica > 2 m acima do chão.
  - *Médio:* um prisma por prédio (caixa orientada abaixo de 600 m², contorno a 3 m acima), laje no meio do telhado.
  - *Blocos:* prédios baixos fundidos por célula de 50 m (quadrado da área construída na altura média ponderada), só
    até ~6,5 km em High: além disso um bloco de 15 m tem menos de dois pixels de altura (eram 489 k dos 560 k
    triângulos da vista de SBGR com São Paulo no horizonte).
  - *Skyline:* os mais altos que 60 m, os maiores que 4 000 m², os marcos e as pontes > 400 m, como caixas, até o
    alcance longe.
  - Tabuleiro: chão + vão livre (20 m sobre água para rodovias principais, 8 m para as demais, 6 m sobre terra),
    máximo móvel de ±60 m (nível sobre vales estreitos), média de ±60 m; pontas que não continuam em outra ponte
    descem até a rua em até 300 m (≤ ~5 % de rampa; teste).
  - Vértice de 24 bytes (posição e uv de fachada em 1/8 m, 16 bits; normal, albedo + estilo, dados do prédio em
    bytes).
- **Streaming** (`CityRenderer`): todo tile no alcance tem blocos e skyline; o médio só até o alcance dele (+700 m), o
  perto só em volta da câmera. Enquanto um nível falta, o seguinte (ou blocos + skyline) o substitui com a faixa de fade
  do que falta. Distâncias pela caixa de cada célula (não a esfera, ~400 m pessimista numa célula de 600 m).
  Upload de 2 MB/quadro em blocos; acima do orçamento de GPU (320 MB) saem o perto, depois o médio dos tiles que já
  não os querem, depois tiles inteiros. Reconstrução quando o relevo sob o tile muda (aplainamento de aeroporto).
- **Níveis de detalhe** (`CityLodRanges`, na vista de referência 1600 × 900, 55°; escala com o ângulo do pixel):

| `CityDetail` (preset) | Perto até | Médio até | Blocos até | Skyline até | Sombras | Orçamento de triângulos |
|---|---|---|---|---|---|---|
| Low | 600 m | 2 km | 4 km | 7 km | não | 250 k |
| Medium | 900 m | 3 km | 5 km | 11 km | não | 400 k |
| High (padrão) | 1,2 km | 4 km | 6,5 km | 15 km | sim | 450 k |
| Ultra | 2 km | 6 km | 9 km | 22 km | sim | 1,5 M |

  **Degradação automática:** acima do orçamento (triângulos do passe sombreado; os três passes desenham o mesmo
  conjunto) as distâncias perto/médio/blocos encolhem 3 % por quadro, voltando 1 % por quadro abaixo de 80 % dele; a
  skyline mantém o alcance (teste). Na Paulista a 1 300 ft o fator assenta em 0,60.

  Transição de 15 % por dither com o ruído de gradiente intercalado (o TAA resolve; teste: a soma dos níveis é 1 em
  toda profundidade). `--city off|low|medium|high|ultra` e o menu Configurações → Gráficos ("City detail").
- **Prédios de aeroporto:** os da W3 (terminais, hangares, com materiais próprios) ganham — um prédio da cidade cujo
  centroide cai dentro de um prédio de aeroporto carregado é pulado (`CityAirportExclusion`).

### 9.4 Sombreamento (`City.fx`)

- `ShadeSurface` até 500 m (sombras do foco e das cascatas de vista, IBL, GTAO, luzes locais); além, um caminho
  distante com a sombra das cascatas de vista e a de nuvem, irradiância SH e especular pré-filtrado só no vidro.
  O pré-passe de profundidade rejeita fragmentos escondidos como no terreno (sem early-z com log-depth).
- **Fachadas procedurais:** grade de janelas por estilo (pontuada, apartamento, faixa contínua de escritório,
  pele de vidro, galpão, casa, alta/estreita, cega) e vitrines no térreo dos comerciais; a grade é filtrada pela
  pegada do pixel (integral exata do trem de pulsos) e converge para a média de albedo à distância, sem cintilar.
  Vidro = dielétrico liso escuro que reflete o céu; paredes e telhados ásperos (0,85–0,92: um telhado visto de lado
  não espelha o horizonte), albedos dentro das faixas medidas (`CityPalette`: reboco 0,4–0,75, concreto 0,25–0,4,
  cerâmica 0,2–0,35, membrana branca 0,6–0,75, asfalto ~0,1), com manchas de ±12–16 % nos telhados.
- **Noite:** janela acesa a 25 cd/m² nos escritórios e lojas (o valor das fachadas de aeroporto da W3), 3 500–4 000 K
  e 20 % a 5 000 K; nas casas metade (cortinas, persianas), 75 % a 2 700–3 000 K, 13 % a 4 000 K e 12 % LED fria;
  fração acesa pela hora local e classe (`NightWindows`, teste): residencial ~38 % às 20–21 h, 4–5 % de madrugada;
  escritórios 60–65 % em expediente, 12–18 % à noite, piso de ~6 %. Fachadas recebem a luz das ruas: ρL/2 da
  luminância média do chão da W2 (`NightLightField`), 30 % dela num quarteirão, até 3× perto do poste, na cor das
  lâmpadas do chão da W2 (sódio com parte LED, (1,24; 0,944; 0,578) a luminância unitária).
- **Sombras:** as células perto e médio dentro da distância de sombra (1,5 km) desenham nas cascatas de vista,
  inclusive fora da vista, cada cascata só com as células que a esfera dela (+300 m para o sol) alcança. As cascatas
  de vista custam uma consulta a cada pixel iluminado até 1,5 km (terreno, pavimento: ~1 ms na vista da pista): o
  jogo só as liga com ≥ 10 k triângulos do nível perto em células visíveis a até 700 m (algumas centenas de prédios;
  desliga abaixo de 5 k). Na pista de SBGR a borda da cidade dá 6 k: desligadas; numa rua de Copacabana, ligadas.
- **Luzes locais:** as fachadas fora da esfera de alcance das luzes do avião (a do terreno) pulam o laço de lâmpadas.

### 9.5 Custo medido (GTX 1050 Ti, 1600 × 900, High, TAA, `--gpu-timing`, sob `flock /tmp/claude-1000/wingsim-gpu.lock`, 200 quadros, 2 execuções)

| Vista | Antes (main 8d0ceae): City + pré-passe + casters | Depois | Quadro com cidade / sem (depois) |
|---|---|---|---|
| SBGR 10L, alinhamento (câmera padrão) | 0,29 + 0,17 + 0,04 = 0,49 ms | 0,19 + 0,10 = 0,29 ms | 18,39 / 18,38 e 18,29 / 17,86 ms |
| SBGR 10L, `--orbit 160,3,45` (São Paulo no horizonte) | 0,65 + 0,49–0,67 + 0,03 = 1,2–1,3 ms, cascatas ligadas | 0,21–0,22 + 0,14–0,21 = 0,36–0,43 ms, cascatas desligadas | 18,55 / 18,46 e 19,16 / 19,13 ms |
| Paulista a 1 300 ft, órbita (pior caso) | 3,81 + 0,96 + 0,59 = 5,4 ms; quadro 19,1 ms | 2,74 + 0,32 + 0,28 = 3,3 ms (fator 0,60, 446 k triângulos); quadro 16,1 ms | — |

Na vista de SBGR o quadro com e sem cidade fica igual dentro do ruído (±0,4 ms); "Shadows" 0,30 ms nos dois (as
cascatas de vista não ligam). O que custava: 489 k triângulos de blocos fundidos de São Paulo a 6–15 km (agora só a
skyline, 16 k), a esfera da célula ~400 m pessimista na seleção, e as cascatas de vista ligadas por qualquer prédio
a 1,5 km. Outras cenas (antes das mudanças, GPU compartilhada): SBRJ 20L 0,26 + 0,14 ms; Copacabana a 350 ft
1,25 + 0,26 ms. Memória: SBGR 106 MB, Rio 64–120 MB, Paulista 317 MB. Thread principal: 0 B por quadro.

### 9.6 Capturas (`docs/screenshots/city-*.jpg`)

Rio: decolagem da SBRJ 20L para o Pão de Açúcar (`city-rio-sbrj-20l-sugarloaf`), Copacabana do mar e de perto, com a
visibilidade do sol mostrando as sombras dos prédios, Centro com a SBRJ, a Ponte Rio–Niterói com pilares, o Cristo
no Corcovado; noite em Copacabana (`--exposure 1.5`). São Paulo: Paulista de dia e à noite (`--exposure 2`).

### 9.8 Aeroportos livres de prédios da cidade (`worldgen city-check`)

O dono achou casas procedurais nas taxiways de SBGR, num estacionamento ao lado do pátio e sob os píeres
(`city-sbgr-airfield-before.jpg`, `city-sbgr-piers-before.jpg`): o preenchimento seguia as vias de serviço do aeroporto
e o WorldCover classifica pavimento como construído. Medido com `worldgen city-check` (layout da W3 de cada aeroporto,
prédios a até 8 km):

| Aeroporto | Antes (prédios em pavimento, cerca ou via de serviço) | Depois |
|---|---|---|
| SBGR | 653 (521 procedurais) | 0 |
| SBRJ | 129 (34) | 0 |
| SBSP | 199 (98) | 0 |
| SBKP | — (não assado) | 0 |
| SBMT, SBGL, SBJR, SBAF | — | 0 |

Capturas depois: `city-sbgr-airfield-after.jpg`, `city-sbgr-runways-after.jpg`, `city-sbrj-apron-after.jpg`. Testes
(geometria sintética): prédios do OSM num aeródromo ficam com o aeroporto; nenhum lote em aeródromo + 150 m,
estacionamento, parque, rua ou ferrovia; o keep-out e a exclusão em execução pegam um prédio na pista.

### 9.7 Lacunas conhecidas

- **Exposição noturna:** a medição automática fica em EV100 ≈ −4 sobre a cidade (céu e telhados escuros dominam a
  média); a exposição fotográfica de referência é ≈ +2. Repassado ao RQ com as cenas de teste (Paulista, Copacabana).
- **Luzes de rua da W2** formavam um reticulado sobre os morros florestados (pixel Black Marble atravessando a
  borda da cidade); a W2 corrigiu e vai trocar pelas ruas do OSM (este leitor PBF) — os tiles de superfície do Rio
  precisam ser refeitos.
- **Imagem sob os prédios:** o telhado borrado do Sentinel-2 ainda aparece em volta das paredes; a W2 oferece uma
  máscara de footprints no shader do terreno, a ligar se as capturas mostrarem o halo.
- **Paulista e o orçamento:** o pior caso (horizonte de torres a 400 m de altura) ainda custa 3,3 ms de cidade em
  High depois da degradação automática (quadro 16,1 ms); o custo é de pixel (fachadas), não de vértice. Próximos
  passos: vértices compartilhados com normal por derivada no nível médio (−60 % de memória), índices de 16 bits por
  célula, impostores de fachada, um orçamento por tempo de GPU em vez de triângulos.
- **Telhados:** só formas sobre a caixa orientada ou footprints convexos; sem esqueleto reto para telhados
  inclinados em plantas em L. Sem caixas d'água, antenas, equipamentos de cobertura.
- **Pontes:** perfil genérico (sem o vão de navegação de 72 m da Rio–Niterói); sem estais nem arcos. Ruas e
  calçadas em 3D não existem (o chão é a imagem).
- **Marcos:** só o que tem geometria ou um modelo em `landmarks.json`; a frente do Cristo é estimada.
- **Cobertura:** só as regiões assadas; um modo sob demanda (baixar o extrato do país e assar perto do avião) falta.
- **Prédios de aeroporto ao longe:** os prédios num aeródromo são da W3, que só os desenha para aeroportos carregados
  em detalhe (até ~20 km); além disso os terminais somem.
- **Cor noturna:** com as janelas e a luz de rua quentes, a Paulista ainda mede 4 806 K (limite 4 000 K); o resto vem do
  ambiente noturno (GroundAmbient da RQ em 4 200 K), que a RQ corrigiu em 99f14f6 — refazer a medição após o merge.
