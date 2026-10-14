# B3 — Escoamento sobre o relevo: ondas de montanha, rotor, *ridge lift*, canalização, abrigo e esteira de prédios

Frente B3 da [pesquisa 13 §3.2, §11 e §30.2](../13-requisitos-simulador-completo.md). O relevo global (Copernicus
30/90 m) e os prédios do OSM já existem na física e no render; falta o **escoamento** que eles produzem. Fica por cima
do campo da [B1](B1-campo-4d.md) (que fornece U(z), N(z) e a umidade) e ao lado da [B2](B2-superficie-camada-limite-termicas.md)
(camada limite, encostas aquecidas).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Ondas de montanha pela teoria linear** (Smith 1980) resolvida por **FFT 2D do relevo filtrado a 1–2 km**, com estrutura vertical por **matriz de transferência em camadas** do parâmetro de Scorer da coluna (inclui ondas aprisionadas a sotavento e propagação vertical) | A solução linear dá comprimento de onda, amplitude e fase corretos para Nh/U ≲ 1, custa milissegundos numa thread de fundo e é exatamente verificável (Queney 1948, Scorer 1949) |
| 2 | **Ridge lift** = o limite neutro (N → 0) da mesma solução, escoamento potencial, numa janela menor e mais fina (90–250 m) perto do avião, dentro da camada limite | Uma só teoria do campo inteiro; a subida de encosta para planadores é o caso potencial clássico |
| 3 | Regimes **não lineares** (Nh/U > ~1: bloqueio, quebra de onda, rotor, ventos descendentes fortes) são **detectados e parametrizados**, não resolvidos: altura da linha de corrente divisória (Sheppard 1956), zona de quebra com EDR alta, rotor pelo critério de reversão de escoamento junto ao solo | CFD em tempo real ➖; as faixas de parâmetros de cada regime são publicadas (Smith 1989; Doyle & Durran 2002; Vosper 2004) |
| 4 | **Esteira de prédios** só perto das pistas (até ~2 km do eixo), por um modelo paramétrico de déficit e turbulência por bloco OSM, com os critérios do NLR (déficit ≤ 7 kt, desvio-padrão ≤ 4 kt) como aceite | É onde a esteira importa para o voo (aproximação e toque) e onde há critério publicado |
| 5 | **O mesmo campo serve à física e ao render**: o deslocamento η(x, y, z) e a máscara de saturação viram lenticulares, nuvem de capuz e nuvem de rotor; a turbulência de rotor e de quebra entra no `CloudTurbulence`/Dryden | Regra do dono (mesma origem); o piloto vê a lenticular onde está a onda |

Incertezas:
- a escolha do filtro (1 km × 2 km) muda a amplitude das ondas curtas; o aceite contra o T-REX define;
- o critério de rotor é empírico; os limiares vêm de simulações publicadas, não de uma lei;
- o modelo de esteira de prédios usa coeficientes de engenharia do vento [est] calibrados pelos critérios do NLR,
  não por medidas de um aeroporto específico.

## 1. O que existe

- Relevo: `World/Terrain/*` (tiles, `TerrainTileCache`), `World/GlobalWorld.cs:122` (`HeightAt`), física = render.
- Prédios: `World/City/CityObstacles.cs:11-26` (`CityObstacle` com altura e topo; `Tallest` num raio), prédios dos
  aeroportos em `AirportFeatures` (OSM).
- FFT: `src/WingSim.Core/Mathematics/Fft.cs:12-50` (`Forward`, `Inverse`, `Inverse2D`), usada pelo oceano.
- Coluna com N² e cisalhamento: `Environment/Atmosphere/AtmosphereColumn.cs`; `Weather/Turbulence/CloudTurbulence.cs:124-145`
  (`ClearAirEdr` já calcula N² pela θ da coluna e o Richardson).
- Vento: `Weather/WindProfile.cs` (camadas + CLP), `WindFeature`/`IWindField` (`WindQuery.cs:29-54`).
- Nuvens: `Weather/CloudLayers.cs` (gêneros; Ac existe, lenticular não).

## 2. Modelo

### 2.1 Ondas de montanha (linear, 3D)

- **Relevo de entrada:** h(x, y) do DEM numa janela de 256 × 256 pontos a 500 m (128 km) centrada a barlavento do
  avião, com filtro passa-baixa gaussiano de corte 1–2 km (o número de Scorer corta o resto) e janela de Tukey nas
  bordas para não criar ondas espúrias da periodicidade da FFT; base = média da janela (o escoamento reage à
  anomalia).
- **Perfil incidente:** U(z), V(z) e N²(z) da coluna da B1 no ponto a barlavento, em 40–60 camadas até 15–20 km.
- Para cada modo (k, l): frequência intrínseca σ(z) = U·k + V·l; equação de Taylor–Goldstein sem rotação,
  ŵ'' + (ℓ²(z) − K²)·ŵ = 0 com ℓ² = N²K²/σ² − (σ''/σ) (Scorer generalizado), K² = k² + l².
  - Camadas com ℓ constante: solução exp(±i·m·z), m² = ℓ² − K²;
  - **matriz de transferência** 2 × 2 por camada, condição de contorno inferior ŵ(0) = i·σ(0)·ĥ e de radiação no topo
    (m com o sinal de σ; evanescente se m² < 0);
  - ressonâncias com m² > 0 embaixo e < 0 em cima produzem as **ondas aprisionadas** de Scorer (1949), com comprimento
    de onda pelo autovalor da guia.
- **Saída:** deslocamento vertical η(x, y, z) e perturbações (u', v', w') por FFT inversa em 48 níveis de 0 a 12 km
  (250 m), numa grade de 128 × 128 a 1 km (o filtro já removeu o que é menor). w' = (U·∂x + V·∂y)η; u' pela
  polarização da onda.
- Validade: Nh/U < ~0,7 → linear; 0,7–1,2 → linear com alerta de quebra; > 1,2 → regime não linear (§2.3).
- Arrasto de onda (diagnóstico): D = ρ₀·U·∫ η·∂h/∂x — publicado para a validação, não aplicado ao avião.

### 2.2 *Ridge lift* (neutro, fino)

- Dentro da camada limite neutra ou convectiva (z < z_i da B2), N_ef → 0 e a mesma solução vira **escoamento
  potencial**: ŵ(k, z) = i·σ·ĥ·e^(−K·z).
- Janela própria de 128 × 128 a 125 m (16 km) em volta do avião, relevo do Copernicus 30 m filtrado a 250 m [est],
  recalculada quando o avião anda 4 km.
- Correção de encosta íngreme (> 0,3): separação a sotavento (§2.4) e limitação da velocidade sobre a crista pelo
  *speed-up* de Jackson & Hunt (1975) ΔS ≈ 2·h/L para morros baixos (fator de *speed-up* publicado).

### 2.3 Regimes não lineares

| Regime | Critério | Efeito no campo |
|---|---|---|
| Bloqueio | Nh/U > 1; abaixo da linha divisória h_d = h·(1 − U/(N·h)) (Sheppard 1956) o ar contorna em vez de subir | vento abaixo de h_d desviado ao longo das curvas de nível do relevo filtrado; velocidade aumentada nas passagens (continuidade) |
| Quebra de onda | linha de corrente vertical: ∂η/∂z ≥ 1 na solução linear (sobretombamento) ou Ri < 0,25 na onda | camada de EDR 0,4–0,7 [est, Sharman et al. 2012] acima e a sotavento da crista; ventos descendentes fortes na encosta (fator de aumento até 2× sobre o linear [est]) |
| Rotor | reversão de escoamento junto ao solo sob a primeira crista de onda aprisionada: u' + U < 0 em z < 0,3·λ, mais o critério de inversão de Vosper (2004) | zona de rotor com vento médio reverso, EDR 0,5–0,8 (severa) e nuvem de rotor no topo; Doyle & Durran (2002), Hertenstein & Kuettner (2005) |

### 2.4 Canalização e abrigo

- **Canalização:** com Froude local < 1 e vale bem definido (DEM filtrado a 1 km, eixo pela matriz hessiana), o vento
  abaixo da crista dos lados é projetado no eixo do vale e acelerado na razão de áreas (estreitamentos).
- **Abrigo a sotavento:** em escoamento neutro, atrás de cristas com inclinação > 0,3: bolha de separação até 5–10 h
  a jusante, déficit de vento de até 50–80 % e σ aumentado (Kaimal & Finnigan 1994 cap. 5) [est].

### 2.5 Esteira de prédios perto das pistas

- Blocos: prédios OSM a até 2 km do eixo de cada pista ativa (os de `AirportFeatures` e `CityObstacles`).
- Para cada bloco de altura H e largura W normal ao vento: esteira com déficit ΔU/U = C_d·(H/x)^n e meia-largura
  crescendo com x, n ≈ 1–1,5, até x ≈ 20–30 H, mais σ_u adicional ∝ ΔU [est; forma de modelos de engenharia do vento,
  p. ex. Wilson & Britter, e o modelo usado pelo NLR para Schiphol].
- Sobreposição de esteiras: soma quadrática do déficit.
- Critérios (NLR, *Wind criteria due to obstacles at and around airports*, NLR-TP-2010-312 [verificar número]):
  déficit de vento ≤ 7 kt e desvio-padrão ≤ 4 kt ao longo da trajetória abaixo de 200 ft: o teste reproduz um
  caso que viola e outro que não.

### 2.6 Compartilhamento com nuvens e turbulência

- **Lenticulares:** onde o deslocamento η eleva uma parcela até a saturação (q da coluna, T pela adiabática seca, η
  como deslocamento), o campo ganha nuvem com forma lenticular nas cristas; a máscara de saturação 3D (8 bits, como o
  mapa de nuvens) é lida pelo render (gênero novo, acrescentado no fim do `CloudType`). Nuvem de capuz (*foehn wall*)
  a barlavento e nuvem de rotor no topo do rotor.
- **Turbulência:** rotor e quebra entram como fontes de EDR no `CloudTurbulence.Evaluate` (mesma soma quadrática);
  a onda laminar fora delas é vento médio (sem EDR).
- **Campo de vento:** `MountainWaveField : WindFeature` (ondas + ridge lift + canalização + abrigo, por interpolação
  trilinear nas grades) e `BuildingWakeField : WindFeature`.

## 3. Entradas e saídas, referenciais, dependências, frequência

- **Barramento:** `weather.wave_w_mps` (componente vertical de onda no CG), `weather.wave_regime` (0 nenhum, 1 linear,
  2 quebra, 3 rotor), `weather.terrain_edr` (EDR de rotor/quebra/esteira no CG).
- **Referenciais:** grades no plano tangente local da janela (ENU); vento convertido para NED na amostra.
- **Dependências:** o relevo e os prédios são `World`; a `Environment` não a referencia: `Simulation` amostra a
  `World` numa `TerrainGrid` (tipo da `Environment`) na thread de fundo, como na B2. FFT do `Core`. Nenhuma aresta nova.
- **Resolução e frequência:**
  - ondas: 256² a 500 m de entrada, 128² × 48 níveis de saída; recálculo quando o avião anda > 30 km da âncora da
    janela, quando a coluna a barlavento muda (B1, ≤ a cada 10 min) ou no início; transição de 60 s entre soluções;
  - *ridge lift*: 128² a 125 m, recálculo a cada 4 km;
  - prédios: lista estática por aeroporto, direção pelo vento médio (recalculada quando o vento gira > 10°);
  - amostragem por passo: interpolação nas grades (< 0,2 µs por ponto).
- **Onde roda a FFT:** numa tarefa de fundo (`Task`) fora do passo; o passo só lê a grade pronta e imutável trocada na
  borda (como o `WeatherSnapshot`).

## 4. Dados e licenças

| Fonte | Licença | Uso |
|---|---|---|
| Copernicus GLO-30/90 (em uso) | licença Copernicus DEM (livre com atribuição) | relevo |
| OSM (em uso) | ODbL | prédios |
| T-REX 2006, NCAR/EOL (https://www.eol.ucar.edu/field_projects/t-rex) | dados abertos com política do EOL [verificar termos de redistribuição] | validação (sondagens, aviões instrumentados, perfiladores) |
| Grubišić et al. 2008, *BAMS* 89:1513–1533 | artigo | casos e valores publicados |

## 5. Limites de validade

- Linear: Nh/U < ~1; sem rotação da Terra (válido abaixo de ~100 km de comprimento de onda); hidrostática não é
  imposta (a matriz de transferência é não hidrostática).
- A camada limite e a fricção não entram na onda (só na correção de *ridge lift* e no rotor paramétrico).
- Esteira de prédios: blocos isolados, sem interação de canyons urbanos.

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `WitchOfAgnesiMatchesQueney` | `tests/WingSim.Tests/Weather/MountainWaveTests.cs` | morro de Agnesi 2D, U e N constantes, hidrostático: η(x, z) = solução analítica de Queney (1948) com erro RMS < 2 % da amplitude |
| `TrappedLeeWaveWavelengthMatchesScorer` | idem | perfil de Scorer em duas camadas: comprimento de onda das ondas aprisionadas = raiz da relação de dispersão de Scorer (1949) ±2 % |
| `IsolatedMountainMatchesSmith1980` | idem | montanha circular gaussiana, Nh/U = 0,3: padrão de onda em leque e amplitude nos níveis publicados em Smith (1980, *Tellus* 32) ±10 % |
| `PotentialFlowRidgeLift` | idem | crista 2D com N = 0: w na encosta = solução potencial (±2 %); *speed-up* sobre a crista ≈ 2h/L para h/L pequeno (Jackson & Hunt) |
| `TRex2006WaveCase` | `Weather/TRexValidationTests.cs` | IOP 6 (25/03/2006) e um IOP de ondas aprisionadas: sondagem a barlavento versionada + relevo da Sierra Nevada → comprimento de onda dentro de ±20 % e amplitude de w dentro de ±40 % dos valores publicados (Grubišić et al. 2008; Doyle et al. 2011); rotor indicado no IOP de rotor |
| `RegimeFlags` | idem | Nh/U = 0,3 → linear; 1,5 → bloqueio com h_d de Sheppard; caso com reversão na superfície → rotor |
| `BuildingWakeNlrCriteria` | `Weather/BuildingWakeTests.cs` | hangar de 25 m a 300 m do eixo com vento cruzado de 25 kt: déficit e σ ao longo da trajetória de pouso contra os limites (7 kt / 4 kt) — viola; o mesmo a 600 m — não viola |
| `LenticularWhereWaveSaturates` | `Weather/MountainWaveTests.cs` | máscara de saturação = parcelas deslocadas por η acima da saturação (1e-9); nenhuma lenticular com ar seco |
| `WaveFieldIsContinuousAcrossRecompute` | idem | voo cruzando a recentragem da janela: salto de w < 0,05 m/s entre passos com a transição |
| `WaveSamplingAllocatesNothing` | `AllocationAssert` | 0 B por passo |

## 7. Prioridade, custo, arquivos

- **Prioridade:** P2, depois da B1 (perfil a barlavento) e com a B2 (CLP para o *ridge lift* e o rotor).
- **Esforço:** ondas lineares + matriz de transferência ~5 dias; *ridge lift* ~2 dias; regimes ~3 dias; prédios
  ~3 dias; nuvens (máscara e render) ~3 dias + render depois do Vulkan; validação (Queney, Scorer, Smith, T-REX)
  ~4 dias.
- **CPU (fundo):** FFT 256² + 65 536 modos × 50 camadas de matriz 2 × 2 complexa ≈ 15–30 ms por recálculo [medir], a
  cada dezenas de km; *ridge lift* ~3 ms a cada 4 km. **Passo:** < 1 µs no CG; com a amostragem por faixa da B5,
  < 30 µs.
- **Memória:** grade de ondas 128² × 48 × 3 componentes × 4 B ≈ 9,4 MB; duas cópias durante a transição ≈ 19 MB.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Weather/Terrain/` (novo) | `TerrainGrid`, `MountainWaveSolver` (FFT + matriz de transferência), `MountainWaveField` (`WindFeature`), `RidgeLiftSolver`, `FlowRegimes`, `BuildingWakeField` |
| `src/WingSim.Environment/Weather/Turbulence/CloudTurbulence.cs` | fontes de EDR de rotor, quebra e esteira |
| `src/WingSim.Environment/Weather/CloudLayers.cs` | gênero lenticular (no fim do `CloudType`), máscara de saturação |
| `src/WingSim.Simulation/Weather/` | `TerrainSampler` (World → `TerrainGrid`, prédios por pista), tarefa de fundo e troca na borda |
| `src/WingSim.Engine/Graphics/Clouds` | lenticulares, capuz e rotor pela máscara (depois do Vulkan) |
| testes e dados | §6; `Fixtures/Weather/TRex/` (sondagens e recorte de relevo com README de fonte e licença) |
| documentos | CODEMAP (weather), README da Environment, `CREDITS.md` (T-REX/NCAR EOL), pesquisa 10 §3.5 (ondas), pesquisa 13 §3.2 |

## 8. Referências

- Smith, R. B., "Linear theory of stratified hydrostatic flow past an isolated mountain", *Tellus* 32 (1980) 348–364;
  "Hydrostatic airflow over mountains", *Adv. Geophys.* 31 (1989).
- Queney, P., "The problem of air flow over mountains", *Bull. AMS* 29 (1948).
- Scorer, R. S., "Theory of waves in the lee of mountains", *QJRMS* 75 (1949) 41–56.
- Sheppard, P. A., "Airflow over mountains", *QJRMS* 82 (1956).
- Jackson, P. S.; Hunt, J. C. R., "Turbulent wind flow over a low hill", *QJRMS* 101 (1975).
- Doyle, J. D.; Durran, D. R., "The dynamics of mountain-wave-induced rotors", *J. Atmos. Sci.* 59 (2002).
- Vosper, S. B., "Inversion effects on mountain lee waves", *QJRMS* 130 (2004).
- Hertenstein, R. F.; Kuettner, J. P., "Rotor types associated with steep lee topography", *Tellus* 57A (2005).
- Grubišić, V. et al., "The Terrain-Induced Rotor Experiment", *BAMS* 89 (2008) 1513–1533; Doyle, J. D. et al.,
  "An intercomparison of T-REX mountain-wave simulations…", *QJRMS* 137 (2011).
- Sharman, R. D. et al., "Mountain wave turbulence…", em *Aviation Turbulence* (Springer, 2016) / *JAMC* 51 (2012).
- Kaimal, J. C.; Finnigan, J. J., *Atmospheric Boundary Layer Flows*, Oxford, 1994.
