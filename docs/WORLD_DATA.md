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

## 6. Aeroportos do mundo inteiro (workstream W3)

Todo aeroporto do OurAirports (72 594 sem os fechados, 44 034 pistas) é voável; o layout vem do OSM
quando há dados, senão é sintetizado. Nada disso é commitado: tudo é baixado e guardado no diretório
de dados do usuário (`$WINGSIM_DATA`, senão `~/.local/share/WingSim`, `%LOCALAPPDATA%\WingSim`).

### Dados e licenças

| Dado | Origem | Licença | Onde fica |
|---|---|---|---|
| Aeroportos, pistas, navaids, frequências | OurAirports (CSV, ~19 MB, uma vez) | domínio público | `airports/*.csv` → índice `airports/airports.wsad` (**4 MB**, carrega em 90 ms) |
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

### Contrato de terreno com o W1 (`src/WingSim.World/Terrain`)

- `TerrainContracts.cs` (idêntico ao do W1): `ITerrainFlattening.TryFlatten` e
  `IAirportSurfaces.TryGetSurface`, implementados por `AirportSet` para os aeroportos carregados
  (thread-safe: o conjunto é um array imutável trocado atomicamente; sem alocação por consulta). O
  evento `AirportSet.Changed` avisa quando um aeroporto entra/sai (os tiles em volta devem ser refeitos).
- **Aplainamento**: a área pavimentada + a faixa preparada das pistas (75 m para cada lado em código
  3/4, 60 m além das extremidades) toma a altura do aeroporto; 30 m adiante começa um anel de 300 m
  que mistura (smoothstep) com o terreno natural. Distâncias de um campo de distância (EDT) por aeroporto.
- **Ids de superfície**: `(int)WingSim.Physics.Contact.SurfaceType` (Asphalt 0, Concrete 1, Grass 2,
  Dirt 3, Water 4, Gravel 5 — Gravel é novo, com atrito próprio em `SurfaceFriction`).
- **Geoide**: `IGeoid` com `ZeroGeoid` por padrão (MSL = elipsoide). As elevações do OurAirports
  (pés MSL) passam por ele; o W1 entrega o EGM real e ele entra no `AirportStreamer`/`AirportLayoutFactory`.
- Interino até o DEM: `AirportWorld` (`IGroundProvider`) = superfícies dos aeroportos + terreno plano
  na elevação do aeroporto mais próximo, aplainado; o terreno renderizado recebe as mesmas alturas por
  vértice (o MojoShader não tem leitura de textura no vertex shader).

### Render (`src/WingSim.Engine/Graphics/Airport`)

`AirportScenery` prepara os dados de GPU de cada aeroporto numa tarefa (`AirportCpuData`) e sobe no
máximo um por quadro; cada aeroporto desenha pela própria matriz plano → render (o plano do aeroporto
gira em relação à âncora do render pela curvatura: 0,2° a 20 km). `Pavement.fx` e `AirportLights.fx`
recebem `PlanToRender`; `Ground.fx` amostra o mapa do aeroporto nos eixos do plano e pinta pistas de
grama/terra (canal A).

### Jogo

`--airport <ICAO|IATA> [--runway 10L] [--gate 301]` (padrão **SBGR 10L**); `--start approach` usa a
final da pista escolhida; `--runway-condition wet|water:5|slush|ice` define a condição do aeroporto
de partida (vai para `runway.rwycc` e a lâmina d'água do trem); `--osm off` não usa a rede;
`--view-airport` orbita o ponto de referência (capturas). Ferramenta offline:
`dotnet run --project tools/worldgen/airports/WingSim.AirportTool -- info|osm|near|build|download`.

### Capturas (docs/screenshots/w3-*.jpg)

Dia e noite de SBGR, SBSP, KJFK, EGLL, SBRJ, LOWI e da pista de grama SDRA. Conferidas com cartas e
imagens: orientação e comprimento das pistas, rede de taxiways, posição dos terminais (SBGR: terminais
ao norte da 10L/28R; EGLL: T5 no extremo oeste; SBSP: as duas pistas entre os quarteirões).

### Limitações conhecidas

- O terreno ainda é plano e genérico (sem água em KJFK/SBRJ, sem montanhas em LOWI): é o DEM/uso do
  solo do W1; o contrato acima já entrega o aplainamento.
- ILS só é conhecido onde o OurAirports lista frequências; nos demais a regra de plausibilidade pode
  errar (ex.: SBSP 35L recebe MALSR).
- Sem marcação de pátio do OSM além das linhas de taxilane/lead-in; sem holofotes de pátio.
- O cache do OSM não expira (apague `osm/<ICAO>.json` para atualizar).
