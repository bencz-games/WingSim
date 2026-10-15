# B1 — Campo meteorológico 4D: GFS/ECMWF, interpolação, coluna no avião, METAR, TAF e modo sem rede

Frente B1 da [pesquisa 13 §21 e §30.2](../13-requisitos-simulador-completo.md). Transforma a atmosfera do WingSim de
"uma coluna" em "um campo" (latitude × longitude × altura × tempo), preservando:
- o contrato atual do `WeatherSnapshot` (imutável, trocado na borda do passo);
- a regra de que física e render leem a mesma origem.

**Estado (2026-10-14): implementada** (§9: o que mudou em relação a este plano, e as medidas).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Fonte primária: **NOAA GFS 0,25°** pelo *grib filter* do NOMADS (recorte por região, variável e nível); secundária: os mesmos arquivos no **AWS Open Data** (`noaa-gfs-bdp-pds`) por intervalos de bytes do `.idx`; alternativa: **ECMWF Open Data** (IFS 0,25°, CC BY 4.0) | O GFS é de domínio público e o NOMADS recorta no servidor (dezenas de kB por hora de modelo). O ECMWF exige decodificar CCSDS e atribuição CC BY |
| 2 | Decodificador **GRIB2 próprio** em C# (seções 0–8; modelos 3.0, 4.0, 5.0, 5.2, 5.3; 5.42/CCSDS quando o ECMWF entrar) | Sem dependência nativa nem licença incompatível: o ecCodes é Apache-2.0 (incompatível com GPL-2.0-only, que é a licença do pacote A320); o GribSharp não declara licença clara |
| 3 | O snapshot ganha `Field` (um `WeatherField` imutável, opcional). Por avião, um `FieldColumnCache` mantém a coluna no ponto do avião + gradientes horizontais e temporais; a amostra por passo = coluna(h) + ∇·Δr + ∂/∂t·Δt | Contínuo em espaço e tempo, sem reconstruir `AtmosphereColumn` a 240 Hz (alocação) e sem saltos ao recentrar |
| 4 | METAR corrige a camada limite do campo perto das estações (incrementos de análise com peso por distância e decaimento na vertical até a altura da CLP); o TAF vira uma **linha do tempo** de incrementos e de fenômenos discretos | Os dados de superfície observados vencem o modelo onde existem; o TAF é a previsão entre observações |
| 5 | Sem rede: o último campo baixado (congelado nos seus tempos de validade, e avisado) ou o cenário sintético atual | Exigência da lista do dono (§25) |
| 6 | Validação contra **IGRA v2** (NOAA NCEI, domínio público) com dados versionados; a Universidade de Wyoming só para conferência manual | O IGRA pode ser redistribuído; os termos do Wyoming não são claros |

Incertezas:
- O empacotamento do GFS 0,25° no `pgrb2` é o modelo 5.3 (complexo com diferenciação espacial) na grande maioria das
  mensagens. Confirmar com o primeiro arquivo baixado (o decodificador rejeita, com erro claro, o que não conhece).
- **Altitude MSL × elipsoidal (lacuna existente):**
  - a física usa a altura elipsoidal como se fosse MSL: `AtmosphereCoupling.Sample` chama
    `wx.Atmosphere.Sample(geo.Height)`, e `AirDataPublisher.cs:100` publica `airdata.altitude_msl_m = geo.Height`;
  - o campo do GFS está em altura geopotencial acima do nível médio do mar (geoide);
  - a ondulação do geoide chega a ±100 m (São Paulo ≈ −5 m; Índia ≈ −100 m);
  - a B1 corrige isso (§3.5).

## 1. O que existe

- Estado do clima:
  - `Environment/Weather/WeatherSnapshot.cs` (coluna `AtmosphereColumn`, `WindProfile`, features, nuvens, meio,
    pista; `IWindField`);
  - `WeatherSystem.cs` (troca na borda do passo, `Synchronize`, `Submit`).
- Coluna: `Environment/Atmosphere/AtmosphereColumn.cs`:
  - níveis T/T_d por altitude geométrica;
  - hidrostática exata por camada; âncora de pressão (`PressureAnchor.AtSeaLevel`, "MSLP of a GRIB field");
  - `Sample` sem alocação, que devolve `AtmosphereSample` via `StandardAtmosphere.FromTemperaturePressure(t, p, e)`.
- Vento: `WindProfile.cs` (camadas + camada limite log/potência com giro de Ekman); `WindQuery.cs` (consulta com
  ECEF, MSL, AGL e tempo).
- No avião: `FlightDynamics/Atmosphere/AtmosphereCoupling.Sample` amostra **uma vez por passo no CG** a atmosfera e
  o vento, e `AircraftWindCoupling` soma a turbulência.
- Fontes reais:
  - `Simulation/Weather/AviationWeatherSource.cs` (METAR/TAF da AWC, ventos em altitude do Open-Meteo,
    climatologia);
  - `Environment/Weather/RealWeather/RealWeather.cs` (interpolação entre estações por inverso do quadrado da
    distância, raio de 150 km; `OpenMeteoPressureLevels` com 8 níveis; `WindsAloftClimatology`);
  - o TAF só é guardado cru (`StationObservation.RawTaf`).
- Transições: `Simulation/Weather/WeatherDirector.cs` e `WeatherTransition` (mistura de cenários no tempo de
  simulação, `WeatherPhysicsTests.TransitionsAreContinuous`).
- Cache: `Core/IO/DataPaths.Cache` + `weather` (`AviationWeatherSource.DefaultCacheDirectory`).

## 2. Fontes de dados e licenças

| Fonte | Acesso | Formato | Licença | Uso |
|---|---|---|---|---|
| GFS 0,25° (NCEP) | NOMADS *grib filter*: `https://nomads.ncep.noaa.gov/cgi-bin/filter_gfs_0p25.pl?dir=/gfs.YYYYMMDD/HH/atmos&file=gfs.tHHz.pgrb2.0p25.fFFF&var_TMP=on&lev_500_mb=on&subregion=&leftlon=…&rightlon=…&toplat=…&bottomlat=…`; ~10 dias de retenção; limite de taxa do NOMADS (bloqueia acima de ~120 acessos/min [verificar]) | GRIB2, recortado no servidor | domínio público (obra do governo dos EUA); NODD: "open to the public and can be used as desired", pede atribuição e proíbe sugerir endosso | primário |
| GFS no AWS | `https://noaa-gfs-bdp-pds.s3.amazonaws.com/gfs.YYYYMMDD/HH/atmos/gfs.tHHz.pgrb2.0p25.fFFF` + `.idx` (intervalos de bytes por mensagem); sem conta; arquivo histórico | GRIB2 global (cada mensagem global ≈ 0,4–0,8 MB) | idem | histórico e reserva; mais pesado (não recorta) |
| ECMWF Open Data (IFS 0,25°) | `https://data.ecmwf.int/forecasts/…` e espelhos (AWS/Azure) com arquivos `.index` | GRIB2 com compressão **CCSDS** desde jul/2023 (modelo 5.42); 0,25° desde fev/2024 | CC BY 4.0 (atribuição "© ECMWF") | alternativa; exige decodificador AEC (CCSDS 121.0-B) |
| Open-Meteo | API atual | JSON por ponto | dados CC BY 4.0; **API gratuita só para uso não comercial** | continua como atalho por ponto, não como campo |
| METAR/TAF | AWC (`aviationweather.gov`), já em uso | texto/JSON/CSV | domínio público | correção de superfície |
| Sondagens IGRA v2 | NCEI: `https://www.ncei.noaa.gov/products/weather-balloon/integrated-global-radiosonde-archive`, arquivos por estação (`<ID>-data.txt.zip`; `-data-beg2021` para o recente) | texto de largura fixa | domínio público | validação (dados versionados nos testes) |
| Universidade de Wyoming | `weather.uwyo.edu/upperair` | HTML/texto | termos não explícitos | só conferência manual |

Variáveis do GFS a baixar (pgrb2.0p25; nomes do `.idx`):
- por nível isobárico (33 níveis de 1000 a 50 hPa): `HGT`, `TMP`, `RH` (ou `SPFH`), `UGRD`, `VGRD`, `VVEL`
  (ω, Pa/s), `CLWMR`, `ICMR` (para gelo, frente C);
- de superfície: `PRMSL`, `PRES:surface`, `HGT:surface`, `TMP:2 m`, `DPT:2 m`, `UGRD/VGRD:10 m`, `GUST:surface`,
  `HPBL`, `CAPE`, `CIN` (frente B4), `TCDC` por camada (nuvens, frente de nuvens).
- Passo de tempo: horário até f120 (0,25°), depois 3-horário. Ciclos 00/06/12/18 UTC, disponíveis ~3,5–5 h depois.

Atribuição no jogo (como hoje com `MetarAttribution`):
- "Weather field: NOAA/NCEP GFS (public domain)";
- ou "© ECMWF, CC BY 4.0".

## 3. Modelo

### 3.1 `WeatherField` (Environment, imutável)

- Grade regular lat/lon (0,25°), níveis isobáricos p_k, tempos t_j (2–3 tempos em memória: o anterior, o atual e o
  seguinte da trajetória do jogo).
- Estrutura SoA em `float[]` por variável, índice `[t][k][i][j]`:
  - z_k (geométrica, de `HGT` geopotencial via `StandardAtmosphere.GeopotentialToGeometric`, acima do geoide);
  - T, q (umidade específica; de RH quando só houver RH), u, v, w;
  - mais as variáveis de superfície (2D).
- Metadados: ciclo, horas de previsão, região (com folga de 2 células), fonte e atribuição.
- Consultas sem alocação:
  - `SampleColumn(lat, lon, t, Span<FieldLevel>)`: 4 colunas, bilinear no plano (em lat/lon, peso pela distância
    angular local; células de 0,25° ≈ 28 × 28 km no equador);
  - linear no tempo; nos níveis, interpolação de T e z em ln p, de u, v, q linear em ln p.
- Altura → pressão: a coluna interpolada dá z(p). Uma altitude geométrica h é localizada entre níveis por z e
  integrada hidrostaticamente com o T_v da camada. É a mesma matemática do `AtmosphereColumn`, que a coluna do campo
  reutiliza: `AtmosphereColumn.FromLevels(levels, PressureAnchor.AtSeaLevel(PRMSL))`.
- Abaixo do nível mais baixo acima do terreno, a camada limite é a do §3.3.

### 3.2 "A coluna do campo no avião" (`FieldColumnCache`, FlightDynamics, por avião)

- A cada **reconstrução**, no máximo 1 Hz, ou ao andar > 2 km, ou ao passar 30 s de simulação:
  1. coluna completa no ponto P₀ e tempo t₀ → `AtmosphereColumn` + `WindProfile` (alocação permitida aqui: rara, num
     *rate group* lento);
  2. gradientes horizontais por diferenças centrais a ±0,5 célula: ∂T/∂x, ∂T/∂y, ∂p/∂x… por nível;
  3. derivada temporal ∂/∂t da interpolação no tempo.
- **Por passo** (240 Hz, sem alocação):
  - X(P, h, t) = X_col(h) + ∂X/∂x·Δx + ∂X/∂y·Δy + ∂X/∂t·(t − t₀), com Δ em metros no plano tangente de P₀;
  - os gradientes são interpolados em h entre os níveis armazenados.
- **Continuidade:**
  - a interpolação bilinear é linear dentro da célula. O erro do modelo de primeira ordem até a próxima
    reconstrução é O(Δr²·∂²X) e aparece só no termo cruzado e ao cruzar bordas de célula;
  - na reconstrução, o salto = esse erro (≪ ruído da interpolação);
  - um filtro de 2 s (*blend*) remove o resto. O teste de continuidade (§6) mede.
- **Consumidores:**
  - `AtmosphereCoupling.Sample` passa a perguntar ao cache (se o snapshot tem `Field`) em vez de
    `wx.Atmosphere.Sample(h)`;
  - o vento médio idem, com as `WindFeature`s somadas por cima, como hoje;
  - sem `Field`, nada muda.
- O `WeatherSnapshot.Atmosphere`/`Wind` continuam existindo: viram a **coluna no ponto de referência** (âncora do
  mundo, ou a câmera), usada pelo render (céu, nuvens) e pelos consumidores de coluna única.
  - O `WeatherDirector` atualiza essa coluna quando a âncora anda, com a transição suave que já faz.
- Amostragem por faixa (frente B5): `IWindField.SampleBatch` com o mesmo cache, avaliando o termo de gradiente por
  ponto.

### 3.3 Camada limite e correção pelo METAR

1. A partir do campo:
   - abaixo do 1º nível isobárico acima do chão, T e q vêm de 2 m e o vento de 10 m do GFS;
   - a altura da CLP é `HPBL`;
   - o perfil do vento entre 10 m e a CLP segue o `BoundaryLayer` atual, com o vento da CLP no topo.
2. **Incrementos de análise nas estações:**
   - δ_s = obs_s − campo(estação, t_obs) para T 2 m, T_d 2 m, vento 10 m (vetor) e pressão reduzida
     (QNH → MSLP pela redução ICAO já em `AtmosphereColumn.FromQnh`).
   - Espalhamento horizontal tipo Barnes:
     - w_s = exp(−d²/L²), L = 75 km [est, escala de correlação de superfície];
     - corte em 150 km (`StationInterpolation.Radius`);
     - δ(P) = Σ w_s·δ_s / (Σ w_s + w₀), com w₀ = 0,2: longe das estações o incremento tende a zero.
   - Vertical:
     - T, T_d e vento: peso 1 até 0,3·CLP, decaindo linearmente a zero em 1,0·CLP;
     - pressão: deslocamento uniforme de ln p na coluna (muda a altura das isóbaras como um QNH diferente).
   - Temporal:
     - o incremento vale integralmente por 30 min após t_obs e decai a zero em 3 h;
     - um METAR novo substitui o antigo com transição de 120 s (`WeatherDirector.RealWeatherTransition`).
3. **Fenômenos discretos** (nuvens baixas, visibilidade, precipitação, pista): continuam vindo do METAR da estação mais
   próxima pelo `MetarScenarioBuilder`. A camada de nuvens do campo (`TCDC`) completa acima do que o METAR vê.

### 3.4 TAF como linha do tempo

- Novo `Environment/Weather/Metar/TafParser` (reaproveita a gramática de grupos do `MetarParser`):
  - cabeçalho e validade;
  - grupos `FM`, `BECMG`, `TEMPO`, `PROB30/40`, `TX/TN`.
- `TafTimeline`: para um instante t, o estado previsto:
  - base + `FM` (troca em 10 min);
  - `BECMG` (mistura linear na janela);
  - `TEMPO`/`PROB`: intermitentes. O sorteio é determinístico (`CounterRng` com semente = estação + validade),
    ocupando no máximo 50 % da janela em blocos de 20–40 min.
- Uso:
  - entre o último METAR e t_obs + 3 h, o estado de superfície da estação vem do METAR com decaimento para o TAF;
  - além disso, do TAF.
  - O incremento de vento e temperatura (TX/TN) do TAF entra como no §3.3. Nuvens, visibilidade e tempo presente do
    TAF alimentam o cenário da estação.
- "Observado × previsto × simulado" (pesquisa 13 §18): o HUD/IOS mostra os três (METAR, TAF em t, valor no avião).

### 3.5 MSL correta

- **Feito na A0 (2026-10-14), com outra forma:** `IGroundProvider.GeoidUndulation(lat, lon)` em vez de um campo na
  `GroundSample` (a amostra é pedida por pneu e por ponto de contato; a ondulação, uma vez por passo). O texto abaixo
  é o plano original.
- `Physics/Contact/GroundSample` ganha `GeoidUndulation` (m), preenchida pela `World` (já tem `Terrain/IGeoid` com o
  EGM2008).
- O `FlightDynamicsModel.BeginStep` calcula h_MSL = h_elipsoidal − N e passa h_MSL à atmosfera, ao vento e ao
  `airdata.altitude_msl_m`.
- `FlatAirportWorld` usa N = 0, então os testes atuais não mudam.
- Teste: `AltitudeMslUsesTheGeoid` (§6).

### 3.6 Memória e rede

- Região: caixa de 1 000 × 1 000 km em volta da rota, ampliada ao longo do plano de voo.
  - A 0,25° são ~40 × 40 a ~40 × 55 colunas (conforme a latitude).
- Por tempo: ~2 200 colunas × 33 níveis × 7 variáveis × 4 B ≈ 2,0 MB, mais superfície ≈ 0,1 MB.
- Com 3 tempos: **≈ 6,5 MB** (a estimativa de 30 MB da pesquisa 13 §21 era conservadora).
- Orçamento máximo do campo em memória: 32 MB (rotas longas: janelas que andam com o avião).
- Rede pelo NOMADS: recorte de 1 000 km × 33 níveis × 7 variáveis por hora de modelo ≈ 1–2 MB em GRIB2 [est,
  medir].
  - Um voo de 2 h com horas a cada 1 h: ~6 arquivos.
  - Baixados em segundo plano (padrão do `AviationWeatherSource`: cache, um pedido por URL por minuto,
    User-Agent).
- Cache: `data/cache/weather/gfs/<ciclo>/<fFFF>_<região>.grib2` + `.wsf` (o campo decodificado em binário próprio,
  carregamento rápido).
  - Limpeza por idade (7 dias) e tamanho (500 MB).

### 3.7 Modo sem rede

| Situação | Comportamento |
|---|---|
| Rede caiu no meio do voo | mantém os tempos já baixados; além do último, **congela** o último tempo (campo estacionário) e marca `weather.field_stale = 1` |
| Partida sem rede, com cache | usa o ciclo mais recente do cache que cubra a região; tempos fora da validade → congelado e avisado |
| Sem cache | o cenário sintético atual (menu, preset, climatologia), como hoje |
| Opção "clima histórico" | baixa do AWS o ciclo da data pedida (pesado, com barra de progresso) |

## 4. Entradas e saídas, referenciais, dependências

- **Barramento (novos, publicados pelo `AtmosphereCoupling`):**
  - `weather.source` (enum: 0 cenário, 1 campo GFS, 2 campo ECMWF);
  - `weather.field_age_h` (h desde a análise);
  - `weather.field_stale` (bool);
  - `weather.isa_deviation_c`;
  - `weather.qnh_local_hpa` (o QNH que uma estação no ponto reportaria, para o ATIS e o altímetro da A4).
- **Referenciais:**
  - campo em lat/lon/geopotencial;
  - gradientes no plano tangente local (ENU) do ponto de reconstrução;
  - vento em NED;
  - altitudes MSL pelo geoide (§3.5).
- **Dependências:**
  - `Environment`: `WeatherField`, decodificador GRIB2, `TafParser`, `TafTimeline`, incrementos METAR. Nada de rede;
  - `Simulation`: `GfsSource`/`EcmwfSource` (I/O assíncrono, cache), estendendo o `AviationWeatherSource` e a
    interface `IAreaWeatherSource`;
  - `FlightDynamics`: `FieldColumnCache` no `AtmosphereCoupling`;
  - `Physics`: `GroundSample.GeoidUndulation`.
  - Sem arestas novas no grafo.
- **Resolução/frequência:**
  - campo 0,25° × 33 níveis × 1 h;
  - cache do avião ≤ 1 Hz;
  - amostra por passo a 240 Hz;
  - coluna de render a 4 Hz (como as transições).

## 5. Limites de validade

- O campo tem a resolução do modelo: não há frentes mais finas que ~50 km, brisas, ondas de montanha nem células
  convectivas. Essas entram por cima, nas frentes B2–B4, como `WindFeature`s e perturbações.
- `VVEL` (ω) do GFS é média de célula: vira vento vertical médio de grande escala (centímetros por segundo); as
  correntes convectivas continuam sendo do campo de nuvens.
- Acima de 50 hPa (~FL650), ISA deslocada pelo último nível, como a coluna faz hoje.
- O METAR corrige só a camada limite e só perto das estações (≤ 150 km).

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `Grib2DecodesSimpleAndComplexPacking` | `tests/WingSim.Tests/Weather/Grib2Tests.cs` | arquivos de teste (recortes de poucos kB do GFS, versionados; domínio público): valores iguais aos de referência gerados pelo `wgrib2` (domínio público) no recorte, com a precisão do empacotamento (|Δ| ≤ 0,5·2^E/10^D) |
| `Grib2RejectsUnknownTemplates` | idem | modelo 5.40 sem suporte → exceção com o número do modelo |
| `FieldColumnMatchesAColumnBuiltFromTheSameLevels` | `Weather/WeatherFieldTests.cs` | no ponto de grade, coluna do campo = `AtmosphereColumn.FromLevels` dos mesmos níveis a 1e-9 |
| `GradientCacheIsContinuousAcross1000Km` | idem | voo sintético de 1 000 km a 250 m/s pelo campo real recortado: \|ΔT\| entre passos ≤ 1e-3 K, \|Δp\| ≤ 0,05 Pa, \|ΔV\| ≤ 1e-3 m/s; no instante de reconstrução, salto ≤ 0,01 K / 0,5 Pa / 0,01 m/s |
| `TransitionsAreContinuous` (já existe) | `WeatherPhysicsTests` | continua verde com campo |
| `InterpolatedColumnMatchesIgraSounding` | `Weather/IgraValidationTests.cs` | 6 casos versionados (SBMT/83779 e SBGL/83746 no Brasil [verificar os IDs IGRA, p. ex. BRM00083779]; uma estação de latitude média do hemisfério norte; verão e inverno; 00 e 12 UTC): coluna do GFS (análise f000) no ponto e hora da sondagem, entre 850 e 300 hPa: RMS de T ≤ 1,5 K e de vento vetorial ≤ 4 m/s; com previsão f006: ≤ 2 K e ≤ 5 m/s (a meta "±2 K / ±5 m/s abaixo de FL300" da pesquisa 13) |
| `MetarIncrementPullsTheSurfaceToTheObservation` | `Weather/MetarAnalysisTests.cs` | na estação, T 2 m = METAR ± 0,1 K; a 150 km, incremento < 10 % do da estação; acima da CLP, incremento zero |
| `TafTimelineFollowsFmBecmgTempo` | `Weather/TafTests.cs` | TAFs reais versionados: FM troca em 10 min; BECMG mistura linear; TEMPO ocupa ≤ 50 % da janela e é igual em duas execuções |
| `OfflineFallsBackAndFlagsStale` | `Weather/FieldSourceTests.cs` | sem rede: cache usado, tempo congelado, `weather.field_stale` = 1 |
| `AltitudeMslUsesTheGeoid` | `AirDataTests` | com N = −50 m injetado, `airdata.altitude_msl_m` = h_elips + 50 e a pressão = coluna(h_MSL) |
| `FieldSamplingAllocatesNothing` | `AllocationAssert` | 0 bytes por passo com campo ativo |

Dados versionados:
- `tests/WingSim.Tests/Fixtures/Weather/Gfs/` (recortes GRIB2 + saídas do `wgrib2`);
- `Fixtures/Weather/Igra/` (sondagens + o recorte do GFS do mesmo horário);
- `Fixtures/Weather/Taf/`;
- cada pasta com README (fonte, data, licença).

## 7. Prioridade e custo

- **Prioridade:** P1, intercalada depois da A2/A3 (ordem da pesquisa 13 §30.3).
- **Esforço:**
  - decodificador GRIB2 ~4 dias;
  - campo + cache + continuidade ~4 dias;
  - METAR/TAF ~4 dias;
  - fontes, cache, modo sem rede ~3 dias;
  - validação IGRA ~2 dias;
  - correção do geoide ~1 dia.
- **CPU:**
  - por passo, < 2 µs (≈ 40 multiplicações por grandeza);
  - reconstrução < 0,5 ms a ≤ 1 Hz, em *rate group* lento;
  - decodificação em segundo plano: ~50–100 ms por arquivo [est].
- **Memória:** ≤ 32 MB; típico 7 MB.

## 8. Arquivos que mudam ou nascem

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Weather/Field/` (novo) | `WeatherField`, `FieldLevel`, `Grib2Reader` (+ `Grib2Templates`), `FieldColumn` |
| `src/WingSim.Environment/Weather/Metar/` | `TafParser`, `TafReport`, `TafTimeline`; `MetarAnalysis` (incrementos) |
| `src/WingSim.Environment/Weather/WeatherSnapshot.cs` | `Field` opcional; documentação do papel da coluna de referência |
| `src/WingSim.FlightDynamics/Atmosphere/AtmosphereCoupling.cs` | `FieldColumnCache`; variáveis `weather.*` novas; h_MSL |
| `src/WingSim.FlightDynamics/Auxiliary/AirDataPublisher.cs` | `altitude_msl_m` pelo geoide |
| `src/WingSim.Physics/Contact/IGroundProvider.cs` | `GroundSample.GeoidUndulation` |
| `src/WingSim.World/GlobalWorld.cs`, `AirportWorld.cs` | preencher N pelo `IGeoid` |
| `src/WingSim.Simulation/Weather/` | `GfsSource`, `EcmwfSource` (depois), integração com `WeatherDirector` |
| testes e dados | §6 |
| documentos | `docs/CODEMAP.md` (Wind, weather), README de Environment e Simulation, `CREDITS.md` (NOAA/ECMWF/IGRA), pesquisa 08 (geoide na física) |

## 9. Estado da implementação (2026-10-14)

**Implementada.** O que mudou em relação ao plano acima, e por quê:

| Plano | Implementado | Por quê |
|---|---|---|
| 33 níveis isobáricos | 21 níveis, 1000–100 hPa (GFS), 12 (ECMWF Open Data) | acima de 100 hPa (~16 km) a coluna continua como ISA deslocada; metade do download |
| `VVEL` (ω) → w | `DZDT` (w geométrico) do GFS; ω convertido por ρ = p/(R_d·T_v) só no ECMWF | o GFS já publica w |
| `RH` como alternativa | `SPFH` (umidade específica) em todos os níveis; RH só se faltar | sem ambiguidade água/gelo |
| Barnes, δ = Σwδ/(Σw + 0,2) | **interpolação ótima** (Gandin 1963; Daley 1991): (C + εI)a = δ, C gaussiana com L = 75 km, ε = 0,01, corte em 4L | a fórmula do plano dá só 83 % da inovação na estação e não passaria no próprio aceite (± 0,1 K); a OI reproduz cada observação a 1 % e vai a zero longe das estações |
| decaimento só depois de t_obs | simétrico (|t − t_obs|) | o relógio da sessão é o do usuário, não o de agora |
| `FieldColumnCache` na FlightDynamics | em `Environment/Weather/Field`, uma instância por avião dentro do `AtmosphereCoupling` | é matemática do clima sem tipos da FDM; a amostragem por faixa (B5) e os testes usam o mesmo cache |
| gradientes por diferenças a ±½ célula | ±0,1 célula | dentro da célula a bilinear é linear: o termo de primeira ordem fica exato, salvo o termo cruzado; reduziu o salto bruto na reconstrução em ~25 % |
| altitude h → coluna | h geométrica → geopotencial com gravidade normal de Somigliana e raio efetivo (`Atmosphere/Geopotential`) → coluna em "geométrica US-1976" | o US-1976 usa um raio só (45°): erro de ~27 m a 10 km no equador; o JSBSim também usa raio fixo |
| âncora `AtSeaLevel(PRMSL)` | âncora na pressão de superfície do modelo sobre a orografia do modelo (ou no nível mais baixo, sem superfície) | a PRMSL é uma redução abaixo do solo; a pressão de superfície é a grandeza prognóstica |
| `.wsf` para tudo | `.grib2` dos recortes do NOMADS como chegam (decodificar leva ~1 ms); `.wsf` para os recortes de mensagens globais (AWS, ECMWF) | |
| AWS como reserva | AWS só para ciclos com mais de 9 dias ou com o NOMADS fora do ar | uma hora global são ~100 MB |
| correção do geoide (§3.5) | feita na A0 | — |

Medidas (todos os números vêm dos testes em `tests/WingSim.Tests/Weather`):

| Aceite | Medido |
|---|---|
| decodificador GRIB2 | idêntico ao ecCodes em 5.0, 5.2, 5.3, 5.42 e bitmap (recortes versionados) e numa mensagem global inteira do GFS (5.3) e do ECMWF (CCSDS): 15 ms e 50 ms por mensagem de 1 038 240 pontos |
| coluna do campo = `AtmosphereColumn.FromLevels` | 1e-9 (relativo), três pontos de grade |
| consistência hidrostática | as isóbaras do modelo ficam a RMS 1,4 m (pior 14,6 m) das alturas do próprio GFS, 2 820 níveis |
| continuidade, 1 008 km a 280 m/s, 240 Hz | por passo: ≤ 2,1e-4 K, 0,028 Pa, 3,6e-4 m/s (1 500 m) e 6,6e-5 K, 0,010 Pa, 2,7e-4 m/s (9 500 m); salto na reconstrução ≤ 2e-12 K, 4e-9 Pa, 2e-12 m/s. O desvio bruto da linearização em 2 km (que o *blend* de 2 s remove) é 0,08 K / 12 Pa / 0,14 m/s a 1 500 m e 0,03 K / 4 Pa / 0,11 m/s a 9 500 m; cache × coluna exata ≤ 0,032 K, 4,7 Pa, 0,10 m/s |
| alocação por passo | 0 bytes |
| custo | 0,49 µs por passo (com as reconstruções); reconstrução 0,11 ms (mediana) |
| sondagens IGRA v2 (850–300 hPa) | 10 lançamentos (SBMT jan/jul 00/12, SBGL jul 00/12, Pittsburgh jan/jul 00/12), na pressão de cada nível, com a deriva do balão integrada dos ventos (Pittsburgh: até 39 km; os registros brasileiros não têm tempo decorrido): **f000 RMS de T 1,21 K (295 níveis), vento vetorial 2,97 m/s (337)**; **f006 1,28 K e 3,30 m/s**. Alturas das isóbaras obrigatórias: mediana 13 gpm (a SBMT codifica 400/300 hPa em decâmetros; um registro de Pittsburgh tem 500 hPa 200 m abaixo do GFS) |
| METAR na estação | T 2 m e T_d = METAR ± 0,1 K, vento 10 m ± 0,15 m/s, QNH ± 0,1 hPa; a 150 km < 10 %; acima da CLP, zero |
| TAF | FM em 10 min, BECMG linear, TEMPO em blocos de 20–40 min ≤ 50 % da janela, iguais em duas execuções; TX/TN |
| sem rede | cache usado, tempo congelado, `weather.field_stale = 1` no barramento; sem cache: nada (fica o cenário) |
| 737 com o campo ligado (`FieldFlightTests`) | decolagem na orografia do GFS perto de SBGR (717 m), 21 h locais: OAT 20,7 °C contra 10,3 °C ISA, σ 0,895 contra 0,933, vento de proa 3,2 kt: VR a 1 180 m contra 1 158 m (σ e vento preveem 1 156 m). Cruzeiro M 0,79 a 10 668 m: SAT −38,5 °C (ISA +12, normal nos trópicos), TAS 242,6 contra 234,3 m/s (= √T), N1 86,7 contra 85,5 %, α 2,41° contra 2,81°, vento 49 kt. Com o campo desligado nada muda: os testes do 737 e do A320 continuam iguais |

Verificação no jogo (2026-10-14, `--real-weather --weather-field gfs`, 737 MAX 8, SBGR, 17:30 locais; ciclo GFS
2026-10-14 18Z baixado do NOMADS e depois servido pelo cache, 34 METARs analisados). A linha `wx` do `--trace` compara
o ar que a física usou com a coluna do campo recalculada do zero no mesmo ponto e instante:

| Voo | Física × coluna do GFS |
|---|---|
| cruzeiro FL350 a partir de SBGR, 600 s, ~140 km | T igual a 0,01 K e vento a 0,1 kt em toda a perna (SAT −41,3 °C, ISA +9,5, vento 275/57 kt de cauda; o altímetro mostra 33 389 ft a 35 000 ft geométricos, como num dia quente) |
| perna a 4 000 ft a leste de SBGR, 300 s, dentro e acima da CLP | ≤ 0,07 K e ≤ 0,1 kt depois de 30 s; 0,23 K e 1,1 kt nos primeiros segundos após o posicionamento (o *blend* da reconstrução) |
| aproximação e corrida no solo em SBGR | ≤ 0,11 K perto do chão (a linearização em 2 km dentro da camada limite) e vento a ≤ 0,7 kt (a altura AGL real × a do modelo) |
| mesma aproximação com o campo desligado | coluna do METAR: 21,3 °C e 309/7 kt a 122 m contra 23,2 °C e 293/14 kt do campo (o METAR das 22Z, 1,4 h depois do horário da sessão, pesa 64 %) |

O início "approach" do 737 em SBGR posiciona o avião a 2,6 km e 122 m AGL e, sem piloto, ele toca sem arredondar,
com ou sem o campo: não é efeito do clima.

Repetido em 2026-10-15 03Z sobre o `main` 434bd39 (previsão +26,6 h do ciclo 18Z, 26 METARs, que não pesam: 17 h
de diferença para o horário da sessão): perna a 4 000 ft a leste de SBGR, física × coluna ≤ 0,06 K e ≤ 0,3 kt; cruzeiro
FL350 por 300 s, 0,00 K e 0,0 kt em todas as amostras (SAT −41,0 °C, vento 296/58 kt, GS 507 kt a M 0,79). Suíte
completa: 1 485 testes verdes.
