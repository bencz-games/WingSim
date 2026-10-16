# W6 — Relevo e cidade em alta resolução local, com fontes livres

Pedido do dono (2026-10-16), depois de comparar o Rio do WingSim com a fotogrametria do Google e com o F4map. A regra
dele: **só fontes livres** ("vamos seguir por caminhos livres"). O Cesium ion e a fotogrametria do Google foram
descartados no mesmo dia: os termos só permitem uso online, sem cache além dos cabeçalhos HTTP, com logos e cotas
(registro no índice da pesquisa 14).

Divisão com as frentes vizinhas:
- esta frente traz **dados medidos**: relevo de alta resolução e a altura real de cada prédio onde o dado existe;
- a **V1** (agente de render) faz a **aparência** da cidade (fachadas, telhados, árvores, água) com o F4map como
  mínimo;
- a **W5** traz vegetação, obstáculos e sinalização;
- os serviços Copernicus de atmosfera, mar e vegetação vão para a B6, a W4 e a W5 (§6).

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | O relevo global continua sendo o Copernicus DEM GLO-30/90. As fontes desta frente são **camadas locais por cima**, misturadas na borda | O WingSim cobre o planeta. A alta resolução existe só em lugares (SP, RJ, EUA), e o resto do mundo não pode piorar nem ganhar degraus |
| 2 | A física lê o mesmo chão que o render (regra do WORLD_DATA: física = render, < 1 cm) | Uma pista ou um morro que o avião vê e não sente (ou o contrário) é o defeito mais grave de um simulador |
| 3 | Modelo de superfície (com prédios e árvores) **nunca** vira chão. Do LiDAR saem o **MDT** (chão) e a **altura de cada objeto** (MDS − MDT) | Um MDS como chão faz o avião pousar em telhados e duplica os prédios do OSM |
| 4 | Altura de prédio por ordem de confiança: LiDAR medido > `height` do OSM plausível (FECHA 7.1) > altura de grade aberta (GHSL, Open Buildings 2.5D) > andares do OSM > estimativa regional | Usar o melhor dado disponível em cada prédio, sem perder os que não têm medida |
| 5 | Monólitos com paredes quase verticais (Pão de Açúcar, Morro da Urca, Corcovado, Pedra da Gávea, Dois Irmãos) ganham **modelo dedicado** sobre o relevo, como os marcos da cidade (`LandmarkModels`), e entram na física | Nenhum DEM livre de 20–30 m desenha uma parede de 300 m. O modelo é feito de fotos e medidas publicadas, com a fonte de cada cota |
| 6 | Tudo é gerado offline pelo `worldgen` em tiles, como hoje. O jogo não baixa nada de terceiros em voo | Voo sem rede, determinismo, carga previsível |

## 1. Fontes (conferidas em 2026-10-16)

| Fonte | O que é | Resolução / precisão | Cobertura | Licença / acesso |
|---|---|---|---|---|
| **LiDAR da Prefeitura de São Paulo (2017)** | nuvem de pontos completa (MDS: chão, prédios, árvores) e classificada (MDT); pontos coloridos pela ortofoto | 10 pts/m² em média (5–30), MDS e MDT a 0,50 m, ~10 cm, PEC classe A | município de SP | GeoSampa ("Nuvem de pontos MDS/MDT 2017", restrição de acesso "sem restrições"); espelho no **AWS Open Data** (`pmsp-lidar`, *Entwine Point Tiles*, LAZ) e no OpenTopography (`BR17_SaoPaulo`). A listagem da AWS cita GPL-3.0: **conferir a licença dos dados** antes de redistribuir (uso privado não tem problema) |
| **MDE do IBGE, projeto RJ-25** | modelo de **superfície** fotogramétrico (SOCET SET/ATE) | grade de 20 m, ±5 m na média; anomalias de correlação em sombras | estado do RJ, folhas 1:25 000 | FTP do IBGE (`modelo_digital_de_elevacao/projeto_rj_escala_25mil`), GeoTIFF/ASCII, SIRGAS2000 UTM 23/24 |
| **JRC GHSL GHS-BUILT-H R2023A** | altura média dos prédios por célula (2018), derivada de AW3D30, SRTM30 e Sentinel-2 | 100 m | global | dado aberto da Comissão Europeia, reúso com citação (Pesaresi & Politis 2023) |
| **Google Open Buildings 2.5D Temporal** | presença, contagem fracionária e **altura** dos prédios, anual 2016–2023, de Sentinel-2 | efetiva ~4 m (raster de 0,5 m) | Sul Global: África, Sul e Sudeste da Ásia, **América Latina e Caribe** (Brasil a confirmar no download) | CC BY 4.0 e ODbL 1.0; Google Cloud Storage |
| **Microsoft Global ML Building Footprints** | contornos de prédios por aprendizado de máquina; altura em parte das regiões | — | global (cobertura de altura a conferir) | ODbL |
| **OpenTopography** | portal de LiDAR e DEMs | LiDAR de 1 m (USGS 3DEP nos EUA), ALOS AW3D30, NASADEM | EUA e conjuntos pontuais (inclui o LiDAR de SP) | chave gratuita; licença por conjunto |
| Copernicus DEM GLO-30/90 (em uso) | modelo de superfície global | 30/90 m | global | uso livre com atribuição |

## 2. Modelo

### 2.1 Relevo local

- **Mistura com o global:** o tile final é `h = w·h_local + (1 − w)·h_global`, com `w` subindo de 0 a 1 numa faixa de
  borda de ≥ 500 m. Dentro da faixa, `h_local` é corrigido pelo viés médio contra o global, para não criar degrau.
- **MDT do LiDAR (SP):** reamostrado de 0,5 m para o nível de tile mais fino da W1 com filtragem (média por área). Os
  níveis mais finos que o atual (L11, ~38 m) ganham **níveis novos só onde há dado** (L12–L15: ~19 m a ~2,4 m), com a
  mesma estrutura de tiles e saias.
- **RJ-25 (Rio):** é modelo de **superfície**. Só entra como chão onde o WorldCover diz que não há prédios nem
  floresta densa (rocha, campo, solo nu), ou depois de descontar a altura de copa (W5, altura do ETH). Na área urbana
  continua o Copernicus, e os prédios vêm do OSM.
- **Monólitos (decisão 5):** malha fechada por marco, com a altitude do cume publicada (Pão de Açúcar 396 m, Urca
  220 m, Corcovado 710 m, Pedra da Gávea 844 m, a conferir na fonte cartográfica) e o contorno das paredes pela
  ortofoto e pela curva de nível do IBGE. O relevo em volta é rebaixado para o pé do modelo, e a física consulta o
  modelo (`IGroundProvider` com o marco por cima do tile).

### 2.2 Altura real dos prédios

- **SP, LiDAR:** para cada contorno do OSM (ou do Microsoft ML, onde o OSM não tem o prédio), a altura é o percentil
  95 de (MDS − MDT) dos pontos classificados como prédio dentro do contorno; o beiral e as árvores ficam de fora pela
  classe e por uma erosão de 1 m do contorno.
  - **Forma do telhado:** com ≥ 30 pontos, ajuste de planos (RANSAC) e escolha entre plano, uma água, duas águas e
    quatro águas. Isso alimenta o `RoofShape` do bake, que hoje vem de tag ou de regra.
- **Fora de SP:** GHSL (média por célula de 100 m) e Open Buildings 2.5D (altura por prédio) **calibram** a estatística
  regional de andares que hoje estima os prédios sem tag. Não substituem tags do OSM plausíveis.
- Tudo passa pela plausibilidade da FECHA 7.1.

### 2.3 Onde mora

- `tools/worldgen`:
  - comandos `lidar-terrain` (MDT → tiles locais);
  - `lidar-buildings` (alturas e telhados por contorno, entrada do `city`);
  - `local-dem` (RJ-25 e outros DSM/DTM com a máscara);
  - `building-heights` (GHSL/Open Buildings → a estatística regional).
- `World/Terrain`: os níveis locais extras e a mistura de borda.
- `World/City`: o bake lê as alturas medidas antes das tags.
- Marcos: `data/world/landmarks.json` (os monólitos ao lado do Cristo) e as malhas em `data/world/landmarks/` (dados
  gerados ficam fora do git, a receita e as fontes dentro).

## 3. Aceite

| Teste / medida | Critério |
|---|---|
| `LocalDemBlendHasNoStep` | na faixa de borda, degrau máximo entre amostras vizinhas ≤ o do global no mesmo lugar |
| `LidarTerrainMatchesTheSurveyPoints` | MDT do tile contra pontos de chão do LiDAR: RMS ≤ 0,3 m nos níveis locais |
| `BuildingHeightsFromLidar` | 200 prédios de SP com `height` medido no OSM ou altura publicada: mediana do erro ≤ 1,5 m, p90 ≤ 4 m |
| `RoofShapesFromLidar` | amostra rotulada à mão (≥ 100 telhados): ≥ 80 % da forma certa |
| `SugarloafSummitAndWalls` | cume a ±2 m da altitude publicada; face norte com a inclinação medida na ortofoto/curva de nível ±5° |
| `PhysicsEqualsRenderOnLocalTiles` | < 1 cm, como a W1, nos níveis novos e nos marcos |
| Capturas | Pão de Açúcar, Urca e Botafogo vistos da aproximação do Santos Dumont, e São Paulo a 3 000 ft, contra fotografias reais com a fonte registrada (regra do `CLAUDE.md`) |
| Custo | GPU do terreno dentro do orçamento da FECHA 5.3; disco por região medido e registrado |

## 4. Entradas e saídas, frequência

- Nenhuma variável nova no barramento: o chão chega pelo `IGroundProvider`, como hoje.
- Tudo offline, no `worldgen`. Em voo, só a leitura dos tiles.

## 5. Riscos

- Licença dos dados do LiDAR de SP sem campo preenchido no GeoSampa: uso privado sem problema; antes de qualquer
  distribuição, confirmar com a prefeitura (regra do `CLAUDE.md`).
- O RJ-25 tem anomalias de correlação em sombras: filtro de *outliers* contra o Copernicus (diferença > 3σ cai).
- Volume: a nuvem de SP tem bilhões de pontos. O processamento é por tile, por *streaming* do EPT, sem baixar tudo de
  uma vez, e sob `tools/heavy.sh`.

## 6. Copernicus além do relevo (para as frentes donas)

Fontes livres que o dono aprovou em 2026-10-16. Cada uma entra na especificação da frente dona com a mesma
conferência de licença e cobertura:

| Serviço | Produto | Resolução | Frente |
|---|---|---|---|
| **CAMS** (atmosfera) | previsão global de composição: profundidade óptica por tipo de aerossol (poeira, sal marinho, matéria orgânica, carbono negro, sulfato, nitrato, amônio) | 0,4°, horária até 120 h; GRIB/NetCDF pelo *Atmosphere Data Store* (conta e aceite da licença) | **B6** (cor e densidade da névoa e do céu pelo aerossol real) |
| **CMEMS** (marinho) | *Global Ocean Waves Analysis and Forecast* (MFWAM, Météo-France): altura significativa, período e direção, partições de vagas e de 1º e 2º *swell*, deriva de Stokes | 1/12°, 3-horário, previsão de 10 dias (DOI 10.48670/moi-00017) | **W4** (o mar do dia: ondas, ondulação de longe) |
| **Global Land / CLMS** (vegetação) | NDVI e LAI globais | 300 m, 10-diários, desde 2014; pelo *Copernicus Data Space Ecosystem* | **W5** (a cor da vegetação pela estação, pela seca e pela chuva) |
| **CLMS** (uso do solo, Europa) | Urban Atlas com alturas de prédios, densidade de árvores, impermeabilização | — | W6 na Europa, W5 |

## 7. Fontes

- Prefeitura de São Paulo / GeoSampa, metadados "Nuvem de pontos MDS 2017" e "MDT 2017"; AWS Open Data `pmsp-lidar`;
  SPAMLab IAG-USP, "Free LiDAR data for São Paulo City"; OpenTopography `BR17_SaoPaulo`.
- IBGE, "Metadados do produto Modelo Digital de Elevação 1:25.000 do Projeto RJ-25".
- Pesaresi, M.; Politis, P. (2023), *GHS-BUILT-H R2023A*, JRC.
- Google Research, *Open Buildings 2.5D Temporal* (Earth Engine `GOOGLE/Research/open-buildings-temporal/v1`).
- ECMWF/CAMS, *CAMS global atmospheric composition forecasts* (ADS); Copernicus Marine,
  `GLOBAL_ANALYSISFORECAST_WAV_001_027`; Copernicus Land, NDVI v3 300 m e LAI v2 300 m.
