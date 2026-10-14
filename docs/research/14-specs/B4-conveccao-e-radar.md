# B4 — Convecção organizada e radar meteorológico: CAPE/CIN, células com ciclo de vida, rajada, granizo, raios e o radar

Frente B4 da [pesquisa 13 §4, §5.3, §29.5 e §30.2](../13-requisitos-simulador-completo.md). Hoje o Cb é um gênero
escolhido pelo cenário, com turbulência por EDR, correntes pelo mapa de cobertura e um microburst separado, sem
ligação com a nuvem. A B4 deriva a convecção da **instabilidade da coluna**, dá a cada célula **estrutura e ciclo de
vida**, liga a ela o downdraft, o microburst, a frente de rajada, o granizo e os raios, e faz o **radar** ver a mesma
célula que a física e o render usam.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Índices de instabilidade (CAPE, CIN, LFC, EL, DCAPE, LI) calculados **da coluna** por parcela pseudo-adiabática com temperatura virtual (superfície, camada de mistura de 100 hPa e mais instável) | Cálculo direto e barato; é a definição meteorológica padrão (Doswell & Rasmussen 1994) |
| 2 | Uma **célula convectiva paramétrica** (`ConvectiveCell`, imutável, no `WeatherSnapshot`): posição, raio, topo, estágio do ciclo de vida (Byers & Braham 1949), intensidade do *updraft* pela CAPE, *downdraft* pela DCAPE, precipitação, granizo, taxa de raios; **uma só definição** lida pela física, pelo render e pelo radar | A regra "visual e físico com a mesma origem" (pesquisa 13 §5.3); a célula é o objeto que o piloto vê, desvia pelo radar e encontra |
| 3 | O microburst (Oseguera–Bowles, já existe) e a **frente de rajada** (corrente de densidade) passam a ser **gerados pela célula** no estágio maduro, com intensidade pela DCAPE | Fonte única (pesquisa 13 §5.3: "ligar ao Cb") |
| 4 | O **radar** é um modelo físico simplificado: refletividade da precipitação da célula (Z–R de Marshall–Palmer e relações para neve e granizo), feixe gaussiano com *tilt* e ganho, atenuação por chuva em banda X (ITU-R P.838-3), sombra de radar, eco de solo pelo DEM e modo de turbulência por largura espectral Doppler | É o que o radar de bordo mede; os fenômenos que pegam pilotos (sombra atrás de célula forte, célula seca sem eco) emergem |
| 5 | O ciclo de vida é **determinístico** (sementes por célula com `CounterRng`) e as células nascem de gatilhos físicos: térmicas da B2 que alcançam a LFC, convergência de brisa (B2), elevação orográfica (B3), frentes (B1) | Repetível para replay e testes; nada de nuvens que aparecem do nada |

Incertezas:
- a fração do *updraft* da teoria da parcela que se realiza (k em w = k·√(2·CAPE)) varia muito (entranhamento, carga
  de água); usamos k ≈ 0,3–0,5 [est] calibrado contra as distribuições observadas;
- supercélulas, linhas de instabilidade e sistemas de mesoescala ficam como evolução; a fase 1 tem células
  ordinárias e multicelulares;
- a refletividade de granizo e de neve tem dispersão grande (fator 10 em Z).

## 1. O que existe

- Coluna, LCL, adiabáticas: `Environment/Atmosphere/AtmosphereColumn.cs`, `Moisture.cs` (Bolton), `Humidity.cs`.
- Turbulência e correntes do Cb: `Weather/Turbulence/CloudTurbulence.cs:28-37, 60-66` (EDR de pico 0,6; *updraft* de
  aglomerado 15 m/s; padrão de cobertura; fluxo de saída nos 600 m inferiores com EDR 0,35, `:112-118`).
- Microburst: `Weather/Shear/OsegueraBowlesMicroburst.cs:3-81` (crescimento, manutenção, decaimento, deriva) e o fator
  F (`FFactorEstimator`).
- Nuvens e meio: `Weather/CloudLayers.cs` (gênero Cb com bigorna no perfil, `LiquidWaterContent` `:416`),
  `AtmosphericMedium.cs` (precipitação, raios visuais como taxa no meio, `ReachesGround`).
- Campo 4D com `CAPE`/`CIN` do GFS (B1) para conferência; térmicas, z_i e brisas da B2; ondas da B3.

## 2. Modelo

### 2.1 Índices da coluna

- Parcela da superfície, da camada de mistura de 100 hPa (média de θ e q) e a mais instável dos 300 hPa inferiores.
- Ascensão seca até o LCL (Bolton), pseudo-adiabática acima (integração de dθ_e conservado, Bolton 1980, ou de
  dT/dp pseudo-adiabático com RK4 em ln p).
- CAPE = ∫_LFC^EL g·(T_v,p − T_v,e)/T_v,e dz; CIN = −∫_sfc^LFC (mesma integral, parte negativa); LFC e EL pelas
  raízes; LI a 500 hPa; DCAPE pela parcela descendente saturada do nível de mínimo θ_e entre 700 e 500 hPa
  (Gilmore & Wicker 1998).
- Saídas para o barramento e para o IOS: `weather.cape_jkg`, `weather.cin_jkg`, `weather.lfc_m`, `weather.el_m`.

### 2.2 Disparo

Uma célula nasce numa posição quando a CIN local é vencida:
- térmicas da B2 com topo (z_i) acima da LFC e w* suficiente (w*²/2 > |CIN|);
- convergência da frente de brisa marítima (B2) ou de uma frente de rajada anterior (§2.4: células filhas);
- elevação orográfica a barlavento (B3: deslocamento η do nível do LCL que alcança a LFC);
- ou o cenário (como hoje: o usuário pede Cb isolados, uma linha, uma área).
Densidade e espaçamento pelo tamanho típico (5–20 km [est]); sorteio determinístico pela grade de fontes.

### 2.3 Célula e ciclo de vida

Estágios (Byers & Braham, *The Thunderstorm*, 1949):

| Estágio | Duração [est] | Estrutura |
|---|---|---|
| Cúmulo | 10–15 min | só *updraft*, topo subindo a ~w_up/2, sem precipitação no solo |
| Maduro | 15–30 min | *updraft* + *downdraft* lado a lado, precipitação no solo, microburst possível, frente de rajada, granizo, raios no máximo |
| Dissipação | 15–30 min | só *downdraft* fraco e chuva estratiforme, bigorna persistente |

- *Updraft*: w_up,max = k·√(2·CAPE), k ≈ 0,3–0,5 [est]; perfil vertical com máximo a ~2/3 entre LFC e EL; radial
  gaussiano com raio 1–4 km (escala com o raio da célula); valores de núcleo da ordem de 5–25 m/s em células ordinárias
  e 30–50 m/s em severas (Byers & Braham; LeMone & Zipser 1980 para oceano: núcleos medianos de 2–5 m/s).
- *Downdraft*: w_down,max ≈ k_d·√(2·DCAPE) mais a carga de precipitação; resfriamento evaporativo como fonte (taxa de
  evaporação pela umidade do ambiente abaixo da base: ar mais seco → downdraft mais forte, a explicação dos microbursts
  secos do Colorado; Wakimoto 1985).
- Topo: EL + *overshoot* ∝ w_up²/(2·N²_estratosfera)^(1/2) [est]; bigorna espalhando na direção do vento no EL.
- Movimento: vento médio de 0–6 km (célula ordinária); a propagação de supercélula (Bunkers et al. 2000) fica para a
  evolução.
- Precipitação: taxa R(x, y, z) no núcleo pelo fluxo de massa do *updraft* e pela eficiência [est 0,3–0,6];
  chuva abaixo do nível de congelamento, neve/graupel acima.

### 2.4 Microburst, frente de rajada, granizo e raios

| Fenômeno | Modelo | Referências |
|---|---|---|
| Microburst | `OsegueraBowlesMicroburst` criado pela célula no início do estágio maduro: raio R = raio do *downdraft*, λ tal que a velocidade descendente do núcleo = w_down,max, crescimento/decaimento pelo ciclo da célula, deriva com a célula | Oseguera & Bowles 1988 (já em uso); Fujita 1985 *The Downburst* |
| Frente de rajada | `GustFront : WindFeature`: corrente de densidade com velocidade c = k·√(g·(Δθ_v/θ_v)·d), k ≈ 0,7–1,0, profundidade d 0,5–2 km, cabeça elevada, vento de saída atrás e cisalhamento/turbulência na frente; avança radialmente a partir do *downdraft* somado ao movimento da célula; Δθ_v da piscina fria pela DCAPE | Benjamin 1968; Goff 1976; Wakimoto 1982; Simpson 1997 *Gravity Currents* |
| Granizo | existe quando w_up > ~20 m/s acima do nível de congelamento e há água super-resfriada; diâmetro máximo onde a velocidade terminal iguala o *updraft*: v_t ≈ 9·D^0,8 (v em m/s, D em cm) [verificar forma] | Knight & Knight 2001 (*Severe Convective Storms*, AMS) |
| Raios | taxa de descargas F = 3,44·10⁻⁵·H^4,9 descargas/min (continental, H = topo em km) e 6,4·10⁻⁴·H^1,73 (oceânico); eventos sorteados deterministicamente no núcleo; alimentam o visual, o ADF (A4) e, depois, descarga no avião (pesquisa 13 §17) | Price & Rind 1992, *JGR* 97 |
| Turbulência | EDR por região da célula: núcleo do *updraft* e borda (severa, 0,5–0,7), bigorna (moderada), frente de rajada (moderada), consistente com o `CloudTurbulence` atual | Sharman & Lane (eds.), *Aviation Turbulence*, 2016 |

### 2.5 A mesma célula no render

- O `CloudLayers` passa a desenhar os Cb **pelas células** (posição, raio, topo, bigorna, estágio) em vez do ruído de
  Worley do canal G na camada Cb; o mapa de cobertura convectivo é escrito a partir das células (8 bits, idêntico na
  CPU e na GPU, como hoje).
- O `CloudTurbulence` lê as células para EDR e correntes (substitui o `Anomaly` sobre o mapa para Cb).
- Precipitação visual (partículas, cortinas de chuva, *virga* quando a evaporação sob a base consome a chuva) pela taxa
  R da célula; raios pelos eventos.

### 2.6 Radar meteorológico de bordo

- Antena e parâmetros do pacote (`weatherRadar` no `flight_model.json`): banda X 9,3 GHz (λ = 3,2 cm), diâmetro
  0,6–0,76 m → largura de feixe θ ≈ 70·λ/D ≈ 3–3,7°; *tilt* ±15°; ganho; alcance 10–320 NM; varredura ±60–90° a
  ~15°/s [est]. A320: Collins WXR-2100 ou Honeywell RDR-4000 [verificar instalações].
- **Refletividade** a partir da precipitação da célula:
  - chuva: Z = 200·R^1,6 (Marshall & Palmer 1948; Z em mm⁶/m³, R em mm/h);
  - neve: Z_e = 2000·R^2 (Sekhon & Srivastava 1970) com fator dielétrico do gelo (|K|² 0,18 contra 0,93);
  - granizo: Z de 55–70 dBZ no núcleo [est];
  - banda brilhante perto do nível de congelamento (realce de ~5–10 dB [est]).
- **Equação do radar** para alvos distribuídos: P_r ∝ |K|²·Z/r² integrado no volume do feixe (padrão gaussiano em azimute
  e elevação), com a correção de alcance que o radar faz para mostrar Z.
- **Atenuação** de ida e volta: 2·∫A dr, A = k·R^α dB/km com os coeficientes da ITU-R P.838-3 para 9,3 GHz (por
  interpolação na tabela; ordem k ≈ 0,01, α ≈ 1,27 [verificar]); produz a **sombra de radar** atrás de núcleos fortes.
- **Eco de solo**: o feixe intercepta o DEM; σ⁰ por classe de superfície (terra −20 a −10 dB, cidade mais alta, água
  calma muito baixa, mar agitado pela velocidade do vento) e pelo ângulo de incidência [est, Ulaby et al. 1982]; serve
  ao modo de mapeamento e é o ruído que o *tilt* errado mostra.
- **Doppler e turbulência**: velocidade radial média (vento da célula projetado) e largura espectral σ_v pela EDR
  (σ_v² ∝ (ε·L)^(2/3) na escala do volume do feixe); alerta de turbulência (magenta) quando σ_v ≥ 5 m/s dentro do alcance
  do modo (critério dos radares certificados: FAA AC 20-149? / TSO-C63e e DO-220A [verificar]).
- **Telas** (E3): cores pelos níveis padrão (verde, amarelo, vermelho, magenta) por limiares de dBZ do pacote
  (convenção ARINC 708A [verificar]); a física fornece a imagem polar a cada varredura.
- O PWS da A6 usa as velocidades radiais deste modelo.

## 3. Entradas e saídas, referenciais, dependências, frequência

- **Barramento:** índices (`weather.cape_jkg` …); `wxr.tilt_deg`, `wxr.gain`, `wxr.range_nm`, `wxr.mode` (entradas da
  cabine); `wxr.*` de diagnóstico; a imagem polar não vai ao barramento (é um *buffer* do componente lido pela E3).
- **Estado compartilhado:** `ImmutableArray<ConvectiveCell>` no `WeatherSnapshot`; microbursts e frentes de rajada nas
  `Features`.
- **Dependências:** coluna (B1), térmicas/brisas (B2), ondas (B3); radar como componente do FDM (`WeatherRadarComponent`)
  com o chão pelo `IGroundProvider`. Nenhuma aresta nova.
- **Frequência:** células atualizadas a 1 Hz (o ciclo tem minutos; a avaliação é pura no tempo); índices a cada
  atualização da coluna; radar a 10–15 Hz de linhas de varredura (uma radial por chamada), a imagem completa a cada
  4–8 s como no equipamento.

## 4. Dados e licenças

| Fonte | Licença | Uso |
|---|---|---|
| IGRA v2 (B1) e MetPy (BSD-3, só como ferramenta offline de referência) | domínio público / BSD-3 | CAPE/CIN de referência |
| NEXRAD Level II/III (NOAA, AWS Open Data) | domínio público | perfis de refletividade de casos reais (comparação qualitativa e de faixas) |
| ITU-R P.838-3 | publicação da ITU (consulta e citação) | coeficientes de atenuação |
| Literatura (Fujita, Wakimoto, Wilson et al. 1984 JAWS, Byers & Braham) | artigos | faixas de validação |

## 5. Limites de validade

- Células ordinárias e multicelulares; supercélula, linhas de instabilidade e MCS ➖ na fase 1.
- Sem microfísica explícita: precipitação e granizo paramétricos.
- Radar: sem polarização dupla, sem efeitos de lóbulos laterais detalhados, sem interferência entre aviões.
- Tornados e trombas ➖ (pesquisa 13 §5.3).

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `CapeCinMatchReferenceSoundings` | `tests/WingSim.Tests/Weather/InstabilityTests.cs` | 8 sondagens IGRA versionadas (estável, condicional, muito instável; tropical e de latitude média): CAPE e CIN dentro de ±5 % (ou ±25 J/kg quando pequenos) do valor de referência calculado pelo MetPy com o mesmo método de parcela (pesquisa 13 §4) |
| `UpdraftScalesWithCape` | `Weather/ConvectiveCellTests.cs` | w_up,max = k·√(2·CAPE) (1e-9); com CAPE 500 / 1 500 / 3 000 J/kg, núcleos de 10–15 / 15–25 / 25–40 m/s, dentro das faixas observadas (Byers & Braham; Thunderstorm Project) |
| `LifecycleStagesInOrder` | idem | estágios cúmulo → maduro → dissipação com as durações do pacote; precipitação no solo só no maduro |
| `MicroburstBelongsToTheCell` | idem | o microburst nasce no maduro sob o *downdraft*, deriva com a célula e some com ela; ΔV de saída 10–50 m/s em 1–4 km, na faixa observada pelo JAWS (Wilson et al. 1984) para DCAPE típica |
| `DrierSubCloudLayerMakesStrongerDowndraft` | idem | mesma CAPE, camada abaixo da base mais seca: w_down maior (Wakimoto 1985) |
| `GustFrontSpeedIsADensityCurrent` | idem | c = k·√(g'·d) ±5 % do modelo; 5–15 m/s para Δθ 2–6 K e d 1 km (Goff 1976) |
| `LightningRateFollowsPriceRind` | idem | taxa = 3,44·10⁻⁵·H^4,9 (±1 % na média de 1 h de eventos determinísticos) |
| `RadarSeesTheSameCell` | `Weather/WeatherRadarTests.cs` | célula a 40 NM: o máximo de refletividade na tela está na posição da célula ±1 largura de feixe; o avião que voa até lá encontra o EDR do núcleo |
| `MarshallPalmerAndAttenuation` | idem | célula de 50 mm/h: dBZ = 10·log₁₀(200·50^1,6) ±0,5 dB; uma segunda célula atrás aparece atenuada pela integral de ida e volta (sombra) ±1 dB |
| `GroundClutterWithDownTilt` | idem | *tilt* −5° a FL100 sobre montanha do DEM: eco de solo onde o feixe toca o relevo; sobre o mar calmo, quase nenhum |
| `TurbulenceModeFlagsWideSpectrum` | idem | região com EDR 0,5: σ_v ≥ 5 m/s → magenta; chuva estratiforme forte sem turbulência: sem magenta |
| `DryMicroburstHasWeakEcho` | idem | microburst seco (precipitação evaporando antes do solo): eco < 35 dBZ e cisalhamento forte, como os casos do Colorado (Wakimoto 1985) |
| `CellsAreDeterministic` | idem | mesma semente → mesmas células, estágios e raios em duas execuções |
| `ConvectionAllocatesNothing` | `AllocationAssert` | amostragem de células por passo: 0 B |

## 7. Prioridade, custo, arquivos

- **Prioridade:** P2, depois da B1 e da B2. O radar desenhado espera a E3 (telas); a física do radar e o PWS (A6)
  podem vir antes.
- **Esforço:** índices ~2 dias; células e ciclo de vida ~6 dias; microburst/frente/granizo/raios ~4 dias; render das
  células ~4 dias (depois do Vulkan); radar físico ~6 dias; validação ~4 dias.
- **CPU:** índices < 1 ms por coluna; células a 1 Hz < 0,2 ms para 100 células; amostragem por passo com busca em grade
  < 1 µs (CG), < 50 µs por faixa (B5); radar: 1 radial de 512 portas × 3 sub-feixes a 15 Hz ≈ 0,3 ms/s [est, medir].

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Atmosphere/Instability.cs` (novo) | CAPE, CIN, LFC, EL, LI, DCAPE |
| `src/WingSim.Environment/Weather/Convection/` (novo) | `ConvectiveCell`, `CellLifecycle`, `ConvectionModel` (disparo, movimento), `GustFront` (`WindFeature`), `Hail`, `Lightning` |
| `src/WingSim.Environment/Weather/WeatherSnapshot.cs` | `Cells` |
| `src/WingSim.Environment/Weather/Turbulence/CloudTurbulence.cs`, `CloudLayers.cs` | Cb pelas células |
| `src/WingSim.FlightDynamics/Sensors/WeatherRadarComponent.cs` (novo) | radar físico, imagem polar, Doppler |
| `src/WingSim.Simulation/Weather/WeatherDirector.cs` | atualização das células a 1 Hz, troca na borda |
| `src/WingSim.Engine/Graphics/Clouds`, `Particles` | Cb, chuva e raios pelas células (depois do Vulkan) |
| testes e dados | §6; `Fixtures/Weather/Soundings/` (IGRA + valores de referência do MetPy com README) |
| documentos | CODEMAP, README da Environment e do FlightDynamics, `CREDITS.md` (NEXRAD se usado), pesquisa 13 §4/§5.3/§29.5 |
