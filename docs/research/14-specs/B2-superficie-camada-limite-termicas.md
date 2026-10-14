# B2 — Superfície, camada limite e térmicas: balanço de energia, CLP diurna e noturna, nevoeiro, brisas, z₀ do mapa

Frente B2 da [pesquisa 13 §4, §11, §12 e §30.2](../13-requisitos-simulador-completo.md). Dá à atmosfera do WingSim
o que ela não tem: **uma superfície que troca calor**. Dela saem o ciclo diário da camada limite, as térmicas, o
nevoeiro de radiação, as brisas e a rugosidade sob o avião. Fica por cima do campo 4D da [B1](B1-campo-4d.md), na
escala que o GFS não resolve (0,1–20 km, minutos a horas).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Balanço de energia de superfície** por célula de 1–2 km, com frações das classes do WorldCover e propriedades por classe (albedo, emissividade, inércia térmica, z₀, razão de Bowen dependente da umidade do solo); temperatura do solo pelo **método força-restauração** (Deardorff 1978) | É o modelo de duas camadas usado em modelos de mesoescala, barato (2 estados por célula) e com o ciclo diário correto em amplitude e fase |
| 2 | **Camada de mistura em bloco** para a CLP convectiva (Tennekes 1973; Stull 1988 cap. 11) e camada estável noturna por escala de Zilitinkevich; o resultado ajusta os níveis baixos da coluna e o `BoundaryLayer` do vento | Prediz z_i, θ_m e w* ao longo do dia com as entradas que temos (fluxo de calor, gradiente acima da CLP do B1, subsidência do GFS) |
| 3 | **Térmicas pelo modelo de Allen** (NASA/TM-2006-214382): perfil radial e vertical, raio e espaçamento por z_i e w*; colocadas **pelos pontos quentes** do balanço de energia, com ciclo de vida e deriva pelo vento médio; são `WindFeature`s amostráveis por faixa | Modelo publicado e calibrado contra medidas de avião instrumentado (Lenschow & Stephens 1980), feito para simular planadores |
| 4 | **A mesma fonte para nuvens e física**: as térmicas que alcançam o LCL viram os Cu do render. O B2 escreve um mapa de fontes convectivas que substitui o canal G (células convectivas) do `CloudWeatherMap` na região do B2 | Regra do dono: o visual e o físico têm a mesma origem (pesquisa 13 §5.3); hoje as células são ruído de Worley |
| 5 | **Brisas** (mar/terra, vale/montanha, encosta) como `WindFeature`s paramétricas dirigidas pelo contraste de temperatura do próprio balanço; nada de resolver as equações primitivas | CFD em tempo real ➖ (pesquisa 13 §3.2); a forma das brisas é bem descrita por modelos de corrente de densidade e de escoamento de encosta |
| 6 | Inicialização pelo GFS da B1 (temperatura de superfície, umidade do solo `SOILW`, `TSOIL`) ou por climatologia; *spin-up* de 24 h simulado em segundos ao entrar numa região | Começar com o solo na temperatura certa da hora; sem dado, o *spin-up* acha o ciclo periódico |

Incertezas:
- as propriedades por classe são valores de literatura (faixas largas); a calibração fina é contra FLUXNET (§6);
- o mapa de fontes de térmicas é o ponto mais especulativo: a correlação "superfície quente → térmica" é real, mas
  o disparo também depende de relevo e vento; o modelo usa fluxo de calor sensível + inclinação ao sol + aleatório
  determinístico, e o aceite é estatístico.

## 1. O que existe

- Classes do WorldCover (10 m, CC BY 4.0): `src/WingSim.World/Terrain/Layers/LandClass.cs:10-36` (11 classes),
  `:65-71` (classe → tipo de superfície do trem); a camada de superfície por tile em `Terrain/Layers/SurfaceTile.cs`
  (classe, água, estradas, luzes).
- Camada limite do vento: `src/WingSim.Environment/Weather/WindProfile.cs:42-62` (`BoundaryLayer`: `RoughnessLength`,
  `Height`, `ObukhovLength`, giro de Ekman, lei de Monin–Obukhov ou potência), `:71-94` (função de estabilidade, perfil,
  u*). Hoje z₀, altura e L vêm do **cenário**.
- Turbulência mecânica pela rugosidade: `Weather/Turbulence/TurbulenceIntensity.cs` (usa `RoughnessLength`).
- Térmicas implícitas: `Weather/Turbulence/CloudTurbulence.cs:28-37, 98-112, 156-160` — σ_w ≈ 0,6·w* sob bases
  convectivas (w* fixo: 2 m/s sob Cu, 3 m/s sob TCu/Cb) e o padrão de corrente do mapa de cobertura (`Anomaly`).
- LCL e adiabáticas: `Environment/Atmosphere/Moisture.cs` (Bolton), `Humidity.cs`.
- Sol e radiação: `Environment/Celestial/SunPosition.cs`, `SolarDay.cs`, `AtmosphericScattering.cs:254`
  (`HorizontalIlluminance`: direta e difusa em lux) e `:262` (`SkyIrradiance`).
- Nuvens e nevoeiro: `Weather/CloudLayers.cs:130-213` (camadas, `CloudWeatherMap` RGBA idêntico na CPU e na GPU,
  `:448-575`), `Weather/AtmosphericMedium.cs` (nevoeiro por *spread*, estático).
- Coluna: `Environment/Atmosphere/AtmosphereColumn.cs` (níveis T/T_d, hidrostática por camada).

## 2. Modelo

### 2.1 Grade de superfície

- Células de 2 km (1 km perto de aeroportos e no relevo forte) numa janela de 200 × 200 km que anda com o avião
  (recentrada a cada 50 km), no plano tangente local.
- Por célula: frações das 11 classes (agregadas do `SurfaceTile` no nível de 10 m, uma vez por célula), elevação média
  e inclinação/orientação (do DEM filtrado a 1 km), fração de água.
- Estado por célula: T_s (superfície), T₂ (camada profunda), W (umidade do solo, 0–1 da capacidade de campo), neve.
- Atualização a cada 60 s de simulação (o ciclo tem horas; o passo é estável com força-restauração).

### 2.2 Balanço de energia

R_n = (1 − α)·S↓ + ε·L↓ − ε·σ·T_s⁴ = H + LE + G

- S↓: irradiância solar na superfície inclinada (direta × cos do ângulo de incidência + difusa), do modelo de céu
  fotométrico convertido para W/m² (eficácia luminosa do espectro solar ≈ 93 lm/W na superfície [verificar]), atenuada
  pela **cobertura de nuvens do mesmo campo** (`CloudLayers.LocalCoverage`, transmitância pela profundidade óptica).
- L↓: emissividade de céu claro de Brutsaert (1975), ε_a = 1,24·(e/T)^(1/7), com a correção de nuvens de Crawford &
  Duchon (1999) pela fração de nuvens.
- H = ρ·c_p·C_H·U·(T_s − T_a) com C_H de Monin–Obukhov (o mesmo `StabilityFunction` do `WindProfile`).
- Razão de Bowen β = H/LE por classe e umidade do solo (β = β_seco + (β_úmido − β_seco)·W); sobre água, LE pela
  saturação na temperatura da água.
- G pelo método **força-restauração** (Deardorff 1978, JGR 83(C4):1889–1903; Bhumralkar 1975):
  dT_s/dt = (2·√π / (P·√τ))·G − (2π/τ)·(T_s − T₂), dT₂/dt = (T_s − T₂)/τ, com τ = 86 400 s e P a inércia térmica
  (J·m⁻²·K⁻¹·s^-½).
- **Água**: camada de mistura de 10–30 m [est], quase sem ciclo diário; temperatura inicial da superfície do mar do
  GFS (`TMP:surface` sobre água) ou climatologia. O contraste terra–água sai daí.
- Umidade do solo: evaporação a tira e a chuva do campo (B1/B4) repõe [simplificado, Noilhan & Planton 1989 sem a
  vegetação explícita].

Propriedades por classe [est, faixas de Oke 1987 *Boundary Layer Climates* tab. 1.1–1.2, Stull 1988 tab. 7-1,
Wieringa 1992 para z₀]:

| Classe WorldCover | α | ε | P (J m⁻² K⁻¹ s^-½) | z₀ (m) | β úmido / seco |
|---|---|---|---|---|---|
| Árvores | 0,12–0,15 | 0,98 | 1 500 (copa) | 1,0 | 0,3 / 1,5 |
| Arbustos | 0,18–0,22 | 0,97 | 1 200 | 0,2 | 0,8 / 4 |
| Campo | 0,20–0,25 | 0,97 | 1 200 | 0,03 | 0,4 / 3 |
| Lavoura | 0,18–0,23 | 0,97 | 1 300 | 0,1 | 0,3 / 2 |
| Urbano | 0,12–0,18 | 0,93 | 1 800 (concreto, calor armazenado) | 1,0–2,0 | 3 / 10 |
| Solo nu / esparso | 0,25–0,40 | 0,92 | 800 (areia seca) – 1 500 | 0,005 | 2 / 20 |
| Neve e gelo | 0,60–0,85 | 0,99 | 300 (neve) | 0,001 | — |
| Água | 0,06 (cresce no sol baixo) | 0,98 | camada de mistura | Charnock: z₀ = 0,011·u*²/g | — |
| Área úmida | 0,12–0,15 | 0,98 | 2 000 | 0,1 | 0,2 / 0,5 |
| Mangue | 0,13 | 0,98 | 2 000 | 1,0 | 0,2 / 0,5 |
| Musgo e líquen | 0,15–0,20 | 0,97 | 800 | 0,01 | 0,5 / 3 |

### 2.3 Camada limite

**Diurna (convectiva).** Para a coluna sobre cada região (média dos fluxos numa área de 10–20 km em volta do avião e
da âncora do render):
- dz_i/dt = (1 + 2A)·(w'θ'_v)_s / (γ_θ·z_i) + w_s, com A = 0,2 (entranhamento), γ_θ o gradiente de θ acima de z_i
  (da coluna da B1) e w_s a subsidência (`VVEL` do GFS);
- dθ_m/dt = (1 + A)·(w'θ'_v)_s / z_i;
- w* = (g/θ_v · (w'θ'_v)_s · z_i)^(1/3) (escala de Deardorff 1970).

**Noturna (estável).** Depois do pôr do sol, (w'θ')_s < 0: z_i colapsa para a altura da CLP estável
h ≈ 0,4·√(u*·L/f) (Zilitinkevich 1972), a inversão de superfície cresce com o resfriamento integrado e a camada
residual fica acima com θ do fim da tarde.

**Acoplamento:**
- os níveis baixos da `AtmosphereColumn` (abaixo de z_i ou da camada residual) recebem o perfil de θ e de q do bloco
  (bem misturado de dia; inversão exponencial de noite); acima, a coluna da B1 sem mudança;
- o `BoundaryLayer` do vento recebe `Height` = z_i (dia) ou h (noite), `ObukhovLength` = L dos fluxos e
  `RoughnessLength` = z₀ efetivo (§2.6);
- o `WeatherDirector` reconstrói a coluna da âncora a cada 60 s com transição contínua (como já faz); o
  `FieldColumnCache` da B1 aplica o mesmo ajuste por avião.

### 2.4 Térmicas (Allen 2006)

Modelo do NASA/TM-2006-214382 (Allen, *Updraft model for development of autonomous soaring uninhabited air vehicles*):
- velocidade média w̄(z) = w*·(z/z_i)^(1/3)·(1 − 1,1·z/z_i);
- raio externo r₂ = max(10, 0,102·(z/z_i)^(1/3)·(1 − 0,25·z/z_i)·z_i) m; raio interno r₁ pela razão r₁/r₂ da
  tabela de Allen; pico w_p = 3·w̄·(r₂³ − r₂²·r₁)/(r₂³ − r₁³);
- forma radial em sino generalizado (constantes k₁–k₄ da tabela de Allen pela razão r₁/r₂) com o anel de descida em
  volta e a descida ambiente w_e entre térmicas que conserva massa na área;
- número de térmicas por área N = 0,6·A/(z_i·r₂) (espaçamento ≈ 1–1,5 z_i).

Colocação e vida:
- **fontes** = células com anomalia positiva de H (solo nu, urbano, encostas voltadas ao sol, campos secos), sorteio
  determinístico (`CounterRng` com a célula e a janela de tempo) ponderado por H;
- **ciclo de vida** de 10–20 min (Lenschow & Stephens 1980): crescimento (1 − cos) de 2–3 min, maturidade, decaimento;
  bolhas sucessivas da mesma fonte;
- **deriva** com o vento médio da CLP e **inclinação** pelo cisalhamento (a coluna sobe inclinada, deslocamento
  x(z) = ∫U(z)/w(z) dz);
- só existem quando w* > 0,5 m/s e z_i > 300 m [est].

Integração com o que existe:
- `ThermalField : WindFeature` (pura em posição e tempo), entra no `WeatherSnapshot.Features`;
- quando o B2 está ativo, a parte térmica do `CloudTurbulence` (σ_w = 0,6·w* e o padrão de `Anomaly` sob bases
  convectivas, `CloudTurbulence.cs:98-112, 156-160`) é desligada: a térmica explícita a substitui; a turbulência de
  pequena escala dentro da térmica fica como Dryden com σ_w da CLP (Lenschow & Stephens);
- nuvens: uma térmica cuja coluna alcança o LCL da parcela (θ_m, q_m) forma um Cu com base no LCL; o B2 escreve as
  posições e os raios num **mapa de fontes convectivas** (8 bits, como o `CloudWeatherMap`) que alimenta o canal G na
  região do B2, na CPU e na GPU.

### 2.5 Nevoeiro de radiação

- Condições (Gultepe et al. 2007, *Pure Appl. Geophys.* 164; Meyer & Lala 1990): céu claro (perda de onda longa),
  vento a 10 m < 3 m/s [est], ar úmido; formação quando T₂ₘ (do perfil noturno) cai a T_d.
- Profundidade da camada de nevoeiro cresce com o resfriamento acumulado (a água condensada = excesso sobre a
  saturação), LWC → extinção → visibilidade (Koschmieder, já em `Visibility`); o `AtmosphericMedium` recebe o nevoeiro
  como camada com topo e base, por célula (manchas nos vales e sobre áreas úmidas primeiro).
- Dissipação: depois do nascer do sol, o aquecimento do solo levanta o nevoeiro em estrato (topo sobe, base sobe) e
  evapora quando H > 0 suficiente; vento acima de ~5 m/s também dissipa.

### 2.6 z₀ do mapa

- z₀ por classe (tabela do §2.2; Wieringa 1992, *J. Wind Eng. Ind. Aerodyn.* 41–44:357–368) com média logarítmica a
  barlavento: ln z₀_ef = Σ wᵢ·ln z₀ᵢ sobre ~1 km contra o vento (altura de mistura, *blending height*).
- Sobre água, Charnock com u* iterado.
- Perto de pistas, a rugosidade do aeroporto (gramado, z₀ ≈ 0,03) prevalece dentro do sítio (`AirportLayout`).

### 2.7 Brisas

| Brisa | Disparo | Estrutura | Referências |
|---|---|---|---|
| Marítima | contraste ΔT = T_terra − T_mar > ~2 K e índice de Biggs & Graves ε = U²/(c_p·ΔT) < 3 (vento sinótico fraco ou de terra) | corrente de densidade com frente que avança terra adentro, c ≈ k·√(g'·d) (k ≈ 0,7–1), entrada de 3–7 m/s numa camada de 0,5–1 km, retorno acima, convergência na frente (linha de Cu) | Simpson 1994, *Sea breeze and local winds*; Biggs & Graves 1962 |
| Terrestre | à noite, inverso, mais fraco (1–3 m/s, camada de 100–300 m) | idem | idem |
| Anabática / catabática (encosta) | aquecimento/resfriamento da encosta (B2) | camada fina (50–200 m) ao longo do gradiente do DEM filtrado a 1 km; perfil de Prandtl (1942); 1–5 m/s de dia, 1–3 m/s de noite | Whiteman 2000, *Mountain Meteorology* |
| Vale / montanha | gradiente de temperatura ao longo do vale | vento ao longo do eixo do vale com atraso de 2–3 h em relação à encosta | Whiteman 2000 |

- A linha de costa vem da camada de água (WorldCover/OSM, já usada pelo render): segmentos pré-calculados por janela.
- Cada brisa é uma `WindFeature` com intensidade dirigida pelo ΔT do balanço; somam-se ao vento do campo.

## 3. Entradas e saídas, referenciais, dependências, frequência

- **Entradas:** classes e água (`World`), DEM filtrado, sol e céu (`Environment/Celestial`), nuvens (`CloudLayers`),
  coluna e campo (B1), precipitação (B1/B4).
- **Saídas no barramento** (por avião, publicadas pelo `AtmosphereCoupling`): `weather.surface_temp_c` (sob o avião),
  `weather.bl_height_m`, `weather.wstar_mps`, `weather.thermal_updraft_mps` (componente vertical das térmicas no CG),
  `weather.z0_m`, `weather.fog_top_m`.
- **Estado compartilhado:** `SurfaceState` (imutável, trocado na borda do passo como o snapshot) no `WeatherSnapshot`;
  térmicas e brisas em `Features`.
- **Referenciais:** grade no plano tangente local da janela; vento NED.
- **Dependências:** o balanço precisa de dados da `World` (classes, água, DEM); a `Environment` não referencia a
  `World`. Solução: `Simulation` amostra a `World` e entrega à `Environment` um `SurfaceGrid` (classes por célula,
  elevação, inclinação), tipo da `Environment`. Nenhuma aresta nova.
- **Frequência:** balanço e CLP a cada 60 s; térmicas: posições recalculadas a cada 10 s, avaliação pura por passo;
  nevoeiro a cada 60 s.

## 4. Dados e licenças

| Fonte | Licença | Uso |
|---|---|---|
| ESA WorldCover 2021 (já em uso) | CC BY 4.0 | classes |
| GFS (B1): `TMP:surface`, `SOILW`, `TSOIL`, `HPBL`, `SHTFL`, `LHTFL` | domínio público | inicialização e conferência |
| MODIS MCD43 (albedo) / SMAP (umidade do solo), NASA | sem restrição (NASA EOSDIS) | opcional, refinamento |
| FLUXNET2015 (Pastorello et al. 2020) | CC BY 4.0 (Tier 1) | validação de H e LE por classe |
| Cabauw (KNMI, CESAR) | dados abertos do KNMI [verificar licença] | validação de CLP e nevoeiro |
| IGRA v2 (B1) | domínio público | z_i diurno por sondagens |

## 5. Limites de validade

- Terreno plano a moderado; em montanha alta, a CLP real é tridimensional e o bloco é uma aproximação.
- Térmicas secas e Cu rasos; a convecção profunda (TCu, Cb) é da B4, que usa o mesmo w* e z_i como entrada.
- Sem vegetação explícita (dossel) e sem orvalho/geada na superfície (a geada na asa é da frente C).
- As brisas são paramétricas: posição da frente e intensidade em ordem de grandeza (±30 %).

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `ForceRestoreMatchesTheAnalyticSine` | `tests/WingSim.Tests/Weather/SurfaceEnergyTests.cs` | forçamento senoidal de G: amplitude e fase de T_s = solução analítica da equação do calor na superfície (±2 %, ±5 min) |
| `DiurnalSurfaceTemperatureRange` | idem | dia claro de verão a 45° de latitude: amplitude diária de T_s em campo 15–25 K, solo nu 25–40 K, água < 1 K [Oke 1987]; contraste terra–mar à tarde ≥ 5 K |
| `FluxesMatchFluxnetSites` | `Weather/FluxnetValidationTests.cs` | 4 sítios versionados (floresta, campo, lavoura, urbano ou semiárido; dias claros de verão): H e LE ao meio-dia dentro de ±30 %, fase do pico ±1 h |
| `MixedLayerGrowsToTheSoundingHeight` | `Weather/BoundaryLayerTests.cs` | sondagem das 12 UTC + fluxos do dia: z_i das 15 h local dentro de ±20 % da altura medida pela sondagem da tarde (casos IGRA com sondagem vespertina, ou Cabauw) |
| `WStarInSummerContinentalRange` | idem | dia de verão continental: w* 1,5–3 m/s à tarde; z_i 1–2,5 km (Stull 1988 cap. 11; pesquisa 13 §4) |
| `CumulusBaseFollowsTheLcl` | idem | ao longo da tarde, a base dos Cu gerados = LCL da camada de mistura ±50 m e sobe com o *spread* (pesquisa 13 §4) |
| `AllenProfileReproduced` | `Weather/ThermalTests.cs` | w(r, z) do `ThermalField` = equações de Allen (1e-9) e conservação de massa na área (fluxo líquido ≈ 0, ±5 %) |
| `ThermalStatisticsMatchGliderData` | idem | 200 térmicas amostradas por um planador sintético circulando no núcleo: taxa média de subida 1–3 m/s com w* 2 m/s, raio 100–300 m, espaçamento 1–1,5 z_i (Lenschow & Stephens 1980; Allen 2006 fig. de validação) |
| `ThermalsAreTheCumulusSources` | idem | cada Cu do mapa de fontes tem uma térmica embaixo que alcança o LCL; nenhum Cu sem térmica na região do B2 |
| `RadiationFogFormsAndBurnsOff` | `Weather/FogTests.cs` | noite clara, vento 1 m/s, T_d alta: nevoeiro forma na hora de T₂ₘ = T_d (±30 min), mais cedo na área úmida que no urbano; dissipa 1–3 h depois do nascer do sol; com vento de 6 m/s não forma |
| `SeaBreezeFrontPenetratesInland` | `Weather/BreezeTests.cs` | costa reta, vento sinótico 2 m/s de terra, dia de verão: frente forma no fim da manhã e avança 10–40 km até o fim da tarde a 2–5 m/s; com vento sinótico de 10 m/s não forma |
| `RoughnessFromLandCover` | `Weather/BoundaryLayerTests.cs` | sobre floresta, z₀_ef ≈ 1 m; sobre o mar, Charnock; transição de costa a barlavento pela média log em ~1 km |
| `SurfaceStepAllocatesNothing` | `AllocationAssert` | amostragem de térmicas e brisas por passo: 0 B |

## 7. Prioridade, custo, arquivos

- **Prioridade:** P2, depois da B1 (campo) e antes da B4 (convecção usa z_i, w* e as fontes).
- **Esforço:** grade e balanço ~4 dias; CLP ~3 dias; térmicas e mapa de fontes ~5 dias; nevoeiro ~2 dias; brisas
  ~4 dias; z₀ ~1 dia; validação (FLUXNET, IGRA, Cabauw) ~4 dias.
- **CPU:** balanço de 10⁴ células a cada 60 s ≈ 1 ms (fora do passo); térmicas: busca espacial em grade, ≤ 20
  térmicas candidatas por ponto, < 1 µs por amostra; com a amostragem por faixa da B5 (≈ 60 pontos) < 60 µs/passo
  [medir].
- **Memória:** < 5 MB.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Surface/` | `SurfaceGrid`, `SurfaceClassProperties`, `SurfaceEnergyBalance` (força-restauração), `SurfaceState` |
| `src/WingSim.Environment/Weather/BoundaryLayer/` (novo) | `MixedLayerModel`, `StableLayerModel`, ajuste da coluna |
| `src/WingSim.Environment/Weather/Thermals/` (novo) | `ThermalField` (`WindFeature`, Allen), `ThermalSources`, mapa de fontes convectivas |
| `src/WingSim.Environment/Weather/LocalWinds/` (novo) | `SeaBreeze`, `SlopeWind`, `ValleyWind` |
| `src/WingSim.Environment/Weather/CloudLayers.cs`, `Turbulence/CloudTurbulence.cs` | canal G pelas fontes do B2; térmicas implícitas desligadas com o B2 ativo |
| `src/WingSim.Environment/Weather/AtmosphericMedium.cs` | nevoeiro de radiação por célula |
| `src/WingSim.Simulation/Weather/` | `SurfaceSampler` (World → `SurfaceGrid`), integração com o `WeatherDirector` |
| `src/WingSim.Engine/Graphics/Clouds` | ler o mapa de fontes no canal G (depois do Vulkan) |
| testes e dados | §6; `tests/WingSim.Tests/Fixtures/Weather/Fluxnet/` com README de fonte e licença |
| documentos | CODEMAP (weather), README da Environment, `CREDITS.md` (FLUXNET, KNMI), pesquisa 13 §4/§11/§12 |
