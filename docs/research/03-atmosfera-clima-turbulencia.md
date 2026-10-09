# 03 — Atmosfera, clima e turbulência para o WingSim

> Pesquisa técnica: física, modelos de tempo real, parâmetros, fontes de dados e acoplamento ao modelo
> de voo por faixas (strip theory) do WingSim. Termos técnicos ficam em inglês quando é o uso corrente.
> Data: 2026-10-09. Escopo: 737 MAX 8 (b = 35,92 m, S = 127 m², ~70 faixas aerodinâmicas), passo fixo de 240 Hz.

---

## 0. Resumo executivo

1. **O maior ganho de realismo por linha de código é amostrar o vento por ponto, não só no CG.** Hoje
   `AircraftFlightModel.BeginStep` calcula **um** `WindNed` (no CG, no início do passo) e cada faixa vê
   `v = V_ar,CG + ω×r`. Com um campo de vento amostrado na posição de cada faixa (ou, no mínimo,
   o gradiente ∇W e as rajadas rotacionais p_g, q_g, r_g), a resposta em rolamento à turbulência, o
   atraso de rajada na cauda, o *wind shear* sobre a envergadura, a esteira de outra aeronave e o
   microburst **emergem da geometria** — exatamente a filosofia do projeto.
2. **Turbulência P0:** Dryden MIL-F-8785C/MIL-HDBK-1797 com **discretização exata** (variância
   estacionária independente de V e de dt), tabela de probabilidade de excedência (a mesma que o JSBSim
   usa), RNG baseado em contador (determinístico, independente de ordem de chamada). **P1:** campo
   congelado 3D von Kármán (caixa FFT) amostrado por faixa — a forma correta de ter correlação espacial
   na envergadura.
3. **Atmosfera:** trocar o `IsaDeviation` uniforme por uma **coluna** T(z)/T_d(z) linear por partes com
   integração hidrostática exata (inversões, sondagens, GRIB), umidade via temperatura virtual,
   publicação de *density altitude*, TAT e QNH local.
4. **Vento médio:** camadas interpoladas **vetorialmente**, camada limite Monin–Obukhov (não só log abaixo
   de 10 m), giro de Ekman, jato de baixos níveis, fator de rajada a partir do METAR.
5. **Wind shear:** Oseguera–Bowles/Vicroy (analítico, divergência zero), *F-factor* no barramento.
   O JSBSim **não** tem microburst funcional (`UpDownBurst()` é um stub).
6. **Pista:** `SurfaceCondition` por terço de pista (RWYCC 0–6, contaminante, profundidade), μ de pista
   molhada dependente de V, aquaplanagem, arrasto de contaminante.
7. **Mapa de clima único** (CPU, double, autoritativo) que alimenta física e nuvens volumétricas; o render
   nunca é lido de volta pela física.

---

## 1. Estado atual do código (o que existe e o que limita)

| Item | Onde | Observação |
|---|---|---|
| US-1976 | `StandardAtmosphere.cs` | Correto (camadas geopotenciais, Sutherland). Ar seco, R = 287,05. |
| Dia não padrão | `AtmosphereModel.cs` | QNH + ΔT **uniforme**; h_p ≈ h_QNH + h·T_isa(h/2)/(T_isa(h/2)+ΔT). Sem perfil arbitrário, sem inversão, sem umidade. |
| Vento | `WindModel.cs` | Camadas (h, direção, velocidade) com interpolação **polar** (direção e módulo separados — mal-condicionado perto de calmaria e em giros grandes); perfil log **apenas abaixo de 10 m**; sem componente vertical; `SetLayers` usa LINQ (ok, fora do loop quente). |
| Acoplamento | `AircraftFlightModel.BeginStep/ComputeLoads` | `WindNed` amostrado **uma vez por passo no CG**, constante nos 4 estágios RK4; `AirVelocityBody = R⁻¹(V_ecef − W_ecef)`. |
| Faixas | `AeroSurfaceComponent.AddLoads` | `v_i = AirVelocityBody + ω_terra × r_i (+ downwash)`. Não há termo de vento local. `AeroBodyComponent` e o arrasto do trem usam `ctx.AirVelocityAt`. |
| Air data | `PublishAirData` | Usa o vento do CG; sem posição de pitot, sem TAT, sem *density altitude*. |
| Atrito | `LandingGearComponent.SurfaceFriction` | Multiplicador por `SurfaceType` (asfalto 1,0; grama 0,55; água 0,08). Sem condição de pista. |

Consequência prática: hoje, uma rajada (quando existir) seria um sinal de translação uniforme; nenhuma
assimetria de envergadura, nenhum atraso asa→cauda, nada de rolamento induzido por turbulência ou esteira.

---

## 2. Referência: como o JSBSim faz (LGPL — estudar algoritmos, não copiar código)

Arquivos lidos: `references/jsbsim/src/models/atmosphere/FGWinds.{h,cpp}`, `FGStandardAtmosphere.{h,cpp}`,
`FGMSIS.{h,cpp}`, `FGAtmosphere.cpp`, `FGAuxiliary.cpp`, `FGSurface.h`.

### 2.1 `FGWinds`
- **Composição:** `vTotalWindNED = vWindNED + vGustNED + vCosineGust + vTurbulenceNED`, um único vetor
  por aeronave; em `FGAuxiliary`: `vAeroUVW = vUVW − Tl2b·TotalWindNED` e `vAeroPQR = vPQR − TurbPQR`.
  Ou seja: **turbulência rotacional entra subtraindo p_g,q_g,r_g da taxa angular aerodinâmica** — a ideia
  que o WingSim deve adotar no P0 (e superar no P1 com amostragem por faixa).
- **Tipos:** `ttCulp` (heurístico senoide + "spikes", não físico — **não adotar**), `ttMilspec` e
  `ttTustin` (ambos Dryden, parâmetros MIL-F-8785C, implementação conforme Yeager, NASA CR-1998-206937).
- **Parâmetros:** h limitado a ≥ 10 ft; h ≤ 1000 ft: `L_u = h/(0.177+0.000823h)^1.2`, `L_w = h`,
  `σ_w = 0.1·W20`, `σ_u = σ_w/(0.177+0.000823h)^0.4`; 1000–2000 ft: interpolação linear; > 2000 ft:
  `L = 1750 ft`, σ da **tabela de probabilidade de excedência** (Fig. 7 da MIL-F-8785C), índice 1–7
  (3 = leve, 4 = moderada, 6 = severa). Valores (ft/s), por altitude:

  | índice \ h (ft) | 500 | 1750 | 3750 | 7500 | 15000 | 25000 | 35000 | 45000 |
  |---|---|---|---|---|---|---|---|---|
  | 3 (leve, 10⁻²) | 6,6 | 6,9 | 7,4 | 6,7 | 4,6 | 2,7 | 0,4 | 0 |
  | 4 (moderada, 10⁻³) | 8,6 | 9,6 | 10,6 | 10,1 | 8,0 | 6,6 | 5,0 | 4,2 |
  | 6 (severa, 10⁻⁵) | 15,6 | 17,6 | 23,0 | 23,6 | 22,1 | 20,0 | 16,0 | 15,1 |

  (×0,3048 para m/s: moderada em FL350 ≈ 1,5 m/s; severa em 7500 ft ≈ 7,2 m/s.) São dados da norma
  militar (domínio público) — podem ir para um JSON de dados do WingSim.
- **Rotacionais (Yeager eq. 8–17):** `σ_p = 1.9 σ_w/√(L_w b)`, `L_p = √(L_w b)/2.6`, `τ_p = L_p/V`;
  `q_g` e `r_g` obtidos derivando w_g e v_g com polos `τ_q = 4b/(πV)`, `τ_r = 3b/(πV)`.
- **Discretização:**
  - `ttMilspec`: Euler explícito, `ξ_k = (1 − T/τ)ξ_{k−1} + σ√(2T/τ)·ν` — e para v e w usa um
    **primeira ordem com τ/2** (forma simplificada da MIL-STD-1797A), perdendo o formato de 2ª ordem do
    Dryden transversal; instável se T > τ (baixa altitude, L pequeno).
  - `ttTustin`: Tustin com *prewarping* (`C_BL = 1/(τ tan(T/2τ))`), 2ª ordem correta para v e w.
  - Detalhe importante (adotar): V usado nas constantes de tempo **exclui a turbulência** (comentário no
    código: realimentar a saída nos coeficientes faz os filtros derivarem).
- **Eixos:** u alinhado com o **azimute do vento médio** (`psiw`) em todas as altitudes; p,q misturados por
  `psiw` e depois levados ao corpo. Para um campo congelado atravessado pela aeronave, o eixo longitudinal
  correto é a **direção de deslocamento relativa ao ar** — recomendação diferente para o WingSim (§4.4).
- **Cosine gust:** perfil temporal *startup/steady/end* com rampas (1−cos)/2, direção fixada no início
  (corpo, vento ou NED), **global** (não espacial). Útil para testes de resposta e para roteiros de
  treinamento ("gusting crosswind").
- **Up/downburst:** estrutura de **anel de vórtice** (lat, lon, altitude do anel, raio, raio do núcleo,
  circulação Γ), mas `UpDownBurst()` só calcula a distância e **não produz vento**. O WingSim precisa de
  modelo próprio (§3.5).
- **RNG:** gerador sequencial do executivo ou semente própria (`atmosphere/randomseed`). Sequencial ⇒ a
  turbulência depende de dt e da ordem das chamadas.

### 2.2 `FGStandardAtmosphere` / `FGAtmosphere`
- US-1976 por tabela T(h) com **viés uniforme** (`TemperatureBias`) e **delta graduado** (rampa que zera
  em 86 km); ao mudar qualquer um, recalcula lapse rates e **pressões de quebra** por integração
  hidrostática exata camada a camada. É a mesma ideia que o WingSim deve generalizar para um perfil
  arbitrário (§3.1).
- **Umidade:** fração mássica de vapor `x`; pressão de saturação Magnus (a = 611,2 Pa, b = 17,62,
  c = 243,12 °C); limita x à saturação e a uma tabela de máximos de vapor por altitude (US-1976);
  `R_eng = (x·R_w + R_d)/(1 + x)`, `ρ = p/(R_eng T)`, `a = √(γ R_eng T)`. A pressão continua hidrostática
  com ar seco (aproximação aceitável). Fornece *dew point*, RH, *pressure altitude* e *density altitude*.
- **`FGMSIS`:** wrapper do NRLMSISE-00 (composição variável, F10.7 = 150) — relevante acima de ~80 km.
  **Não adotar** para o 737; se um dia houver climatologia sem GRIB, usar perfis de referência
  (sazonais/latitude) ou médias ERA5, não MSIS.
- **`FGSurface`:** fatores de atrito estático/rolamento, *bumpiness*, força máxima, sólido/não sólido —
  conceito análogo ao `SurfaceCondition` proposto (§6.4).

**O que adotar do JSBSim:** tabela POE; equações de σ_p, τ_p, τ_q, τ_r; V sem turbulência nos filtros;
umidade por R efetivo; recálculo das pressões de quebra; perfil de cosine gust com fases.
**O que fazer melhor:** discretização exata; campo espacial por faixa; eixo u pela trajetória no ar;
RNG por contador; microburst real; eliminar `ttCulp`.

---

## 3. Atmosfera e vento médio

### 3.1 Dia não padrão, perfis arbitrários e inversões

**Física.** Hidrostática `dp/dz = −ρ g = −p g/(R_d T_v)`. Com T(z) linear por partes em altura
geopotencial (como o US-1976), cada segmento tem solução fechada:

```
Γ ≠ 0:  p(z) = p_b · [T_b / (T_b + Γ (z − z_b))]^( g0 / (R_d Γ) )
Γ = 0:  p(z) = p_b · exp( −g0 (z − z_b) / (R_d T_b) )
```

Uma **inversão** é só um segmento com Γ > 0; uma camada isotérmica, Γ = 0. Isso cobre sondagens
(radiossonda, GRIB em níveis de pressão) e cenários de treinamento (inversão de radiação noturna,
inversão de subsidência, tropopausa baixa).

**Modelo proposto (`AtmosphereColumn`).**
- Nós `(z_i geopotencial, T_i, Td_i)`; acima do último nó, continua ISA com o viés do último nó.
- Âncora: pressão ao nível do mar (QNH ou SLP do GRIB) **ou** pressão de estação no elevation do
  aeródromo; integra para cima e para baixo; guarda `p_i` em cada nó (as "pressure breakpoints" do JSBSim).
- Consulta: busca do segmento (índice guardado do passo anterior ⇒ O(1) amortizado), uma `Math.Pow`.
- `IsaDeviation`/`Qnh` atuais viram construtores de conveniência (coluna ISA+ΔT), preservando a API e os
  testes atuais.
- **QNH vs. QFF vs. SLP:** METAR dá QNH (redução ISA da pressão da estação); GRIB dá MSLP (redução com
  temperatura real). Para física use a **pressão da estação** como verdade e reconstrua a coluna; para o
  altímetro do cockpit, o QNH do METAR.

**Gradientes horizontais de pressão.** Quando o campo vem de grade, p_msl(x,y) varia; voando de alta
para baixa pressão com o altímetro fixo, a altitude verdadeira cai ("high to low, look out below") —
emerge sozinho se a física usar a pressão local e o instrumento o ajuste do piloto. Consistência:
o vento geostrófico `V_g = |∇p|/(ρ f)`; 1 hPa/100 km a 45° ⇒ ≈ 8 m/s. Ao gerar cenários sintéticos,
derive o vento de altitude do campo de pressão para não haver contradição visível.

**Temperatura e altímetro.** Com a coluna real, o erro de altímetro em dia frio (relevante para
mínimos de aproximação; correção ICAO/FAA de dia frio) aparece naturalmente: o altímetro integra ISA,
a física integra T real.

### 3.2 Umidade, temperatura virtual e *density altitude*

```
e_s(T)  = 611.2 · exp(17.62·Tc / (243.12 + Tc))          [Pa]  (Magnus; mesmo do JSBSim, WMO/Sonntag)
e       = e_s(Td)       (ou RH·e_s(T))
T_v     = T / (1 − (e/p)(1 − ε)),   ε = R_d/R_v = 0.622
ρ       = p / (R_d · T_v)
a       ≈ √(γ R_d T_v)    (o γ úmido muda < 0,1 %; ignorar)
μ       = Sutherland(T)   (efeito da umidade desprezível para Re)
```

Ordem de grandeza: 30 °C, 100 % RH ao nível do mar ⇒ e/p ≈ 0,042 ⇒ T_v ≈ T·1,016 ⇒ ρ 1,6 % menor ⇒
*density altitude* ≈ +170 m (~550 ft) acima do mesmo dia seco. Para decolagem de 737 em aeroportos
quentes e úmidos, isso é perceptível em V_R/distância e no empuxo (o modelo de motor também deve usar ρ
e T reais; o efeito do vapor no ciclo é de 2ª ordem).

**Density altitude** (inverter a densidade no perfil padrão, troposfera):

```
DA = (T0/L) · [1 − (ρ/ρ0)^(L·R/(g0 − L·R))] ,  L = 0.0065 K/m,  expoente ≈ 0.234969
```
Acima de 11 km usar a camada isotérmica. Publicar `airdata.density_altitude_ft`, `airdata.tat_c`
(`TAT = SAT·(1 + 0.2·r·M²)`, r ≈ 1 para sonda TAT) e `weather.dewpoint_c`.

Fontes: US-1976 <https://ntrs.nasa.gov/citations/19770009539>; Alduchov & Eskridge (1996), Magnus
melhorado, <https://doi.org/10.1175/1520-0450(1996)035%3C0601:IMFAOS%3E2.0.CO;2>.

### 3.3 Ventos em camadas (*winds aloft*)

- Interpolar **componentes (N, E)**, não (direção, módulo). Em altitude, interpolar em **ln p** (ou altura
  geopotencial) entre níveis do GRIB; no tempo, linear entre saídas do modelo (3 h GFS/ECMWF) — ou Hermite
  cúbico se houver 3 saídas, para continuidade da derivada (a derivada temporal do vento é força
  inercial percebida).
- Guardar também **cisalhamento vertical** `∂W/∂z` por camada: é entrada para turbulência de céu claro
  (§4.6) e para a amostragem por faixa (a deriva tem ~10 m de altura).
- Componente vertical média: em grade sinótica é ~cm/s (ignorar); os movimentos verticais relevantes vêm
  dos submodelos (ondas, térmicas, convecção, microburst).

### 3.4 Camada limite (perfil, estabilidade, rajadas, canalização)

**Perfil de superfície (Monin–Obukhov).**

```
U(z) = (u*/κ) · [ ln(z/z0) − ψ_m(z/L_MO) + ψ_m(z0/L_MO) ],   κ = 0.40
estável  (L_MO > 0): ψ_m = −5 z/L_MO
instável (L_MO < 0): x = (1 − 16 z/L_MO)^(1/4)
         ψ_m = 2 ln((1+x)/2) + ln((1+x²)/2) − 2 atan(x) + π/2
```

- Calibrar `u*` pelo vento do METAR em 10 m. Válido até ~0,1·h_BL (50–200 m); acima, misturar
  suavemente até o vento do primeiro nível do GRIB no topo da camada limite (h_BL: 200–500 m noite
  estável, 1–2 km dia convectivo).
- **Giro de Ekman:** o vento de superfície está girado 15–45° para a baixa pressão em relação ao vento
  livre (mais sobre terra e à noite). Distribuir o giro na camada limite — a aproximação final em 737
  sente vento girando com a altura (crosswind muda entre 1000 ft e o toque).
- **Jato de baixos níveis noturno:** sob estabilidade forte, máximo de vento a 100–500 m (às vezes
  supergeostrófico) com forte cisalhamento abaixo; ótimo cenário de treinamento de *wind shear* "suave".
- **Classe de estabilidade sem GRIB:** Pasquill–Gifford a partir de hora solar, cobertura de nuvens e
  vento (do METAR) ⇒ 1/L_MO pela tabela de Golder (1972). **Lei de potência** `U = U_ref (z/z_ref)^α`
  (α ≈ 0,10 instável, 0,14 neutro, 0,25–0,40 estável) é alternativa barata.
- **z0** por tipo de cobertura (aeroporto 0,03 m; campo 0,1; floresta/cidade 0,5–1,5). O terreno do
  WingSim deve expor z0 (classe de uso do solo) junto com `SurfaceType`.
- **Corrigir o atual `WindModel`:** hoje o log só se aplica abaixo de 10 m, então entre 10 m e a primeira
  camada o vento é constante — subestima o cisalhamento na curta final.

**Fator de rajada (METAR `dddffGggKT`).** Com intensidade de turbulência `I_u = σ_u/U ≈ 1/ln(z/z0)`
(neutro) e pico de rajada de 3 s em 10 min `G = U(1 + g·I_u)`, g ≈ 2,5–3:
`σ_u ≈ (G − U)/g`. Esse σ_u ajusta o Dryden de baixa altitude (substitui o `σ_w = 0,1·W20` genérico
quando há rajada reportada: `σ_w ≈ 0,8·σ_u` perto do solo). Rajadas reportadas sem turbulência no modelo
são um dos maiores defeitos de simuladores de consumo.

**Canalização pelo terreno e prédios.**
- Modelo de campo diagnóstico **conservativo de massa** (estilo WindNinja: minimizar `∫|u − u0|²`
  sujeito a `∇·u = 0`, malha que segue o terreno). Caro demais para tempo real, mas pode ser
  **pré-computado offline por aeroporto** para 16–36 direções de vento com velocidade unitária e
  escalado linearmente em tempo real. Referência: Forthofer et al. (2014),
  <https://doi.org/10.1071/WF12089>.
- Aceleração sobre morros (Jackson–Hunt): `ΔS ≈ 2H/L_h` (cristas 2D), `≈ 1,6H/L_h` (morros 3D), máxima a
  altura ~ L_h/10.
- **Prédios/hangares:** esteira com déficit de velocidade e σ elevado até ~10 alturas a sotavento;
  modelar como "obstáculos" do pacote de aeroporto (altura, largura) com decaimento gaussiano. P2.

Fonte geral: Stull, *An Introduction to Boundary Layer Meteorology*,
<https://doi.org/10.1007/978-94-009-3027-8>; Monin–Obukhov:
<https://en.wikipedia.org/wiki/Monin%E2%80%93Obukhov_similarity_theory>.

### 3.5 Wind shear, microburst e downburst

**Física.** Coluna de ar frio descendente (evaporação/arrasto de precipitação) que bate no solo e se
espalha radialmente. Escalas: diâmetro do *outflow* ≤ 4 km (microburst), ΔV entre vento de proa e de
cauda 20–40 m/s, descendente de 10–25 m/s a ~300 m, vida útil 5–15 min com pico a ~5 min. A sequência
para o avião em aproximação: aumento de vento de proa (sobe, IAS sobe) → descendente → vento de cauda
(IAS cai, perde energia). O perigo é medido pelo ***F-factor***:

```
F = (dW_x/dt)/g − W_h/V         (W_x: vento de cauda ao longo da trajetória; W_h: vento vertical, + para cima)
```
F > 0 = perda de energia; alertas de sistemas *reactive/predictive* usam F médio em ~1 km ≥ ~0,1
(FAA AC 120-41 / pesquisa NASA). Publicar `weather.windshear_f_factor` no barramento: os scripts do
pacote implementam o PWS/GPWS "WINDSHEAR" do 737 a partir disso.

**Modelo Oseguera–Bowles (NASA TM-100632, 1988)** — analítico, axissimétrico, **divergência nula**,
infinitamente diferenciável (ótimo para strip theory e para o RK4):

```
r, z  : distância radial ao centro e altura AGL
u(r,z) = (λ R² / (2r)) · [1 − e^{−(r/R)²}] · [e^{−z/z*} − e^{−z/ε}]                 (radial, para fora)
w(r,z) = −λ · e^{−(r/R)²} · [ ε (e^{−z/ε} − 1) − z* (e^{−z/z*} − 1) ]               (vertical, + para cima)
```
- R: raio da coluna descendente; z*: escala de altura do escoamento fora da camada limite (~200–600 m);
  ε: espessura da camada limite (~20–50 m); λ [1/s]: intensidade.
- Verificação (fazer em teste): `(1/r)∂(r u)/∂r + ∂w/∂z = 0` exatamente; w(r,0) = 0; acima da camada
  limite `w → −λ(z* − ε)` no centro.
- u máximo em r ≈ 1,121·R e z_m = ln(z*/ε)·z* ε/(z* − ε): dado `u_max` desejado, resolver λ.
- **Vicroy (NASA TM, 1991)** adiciona funções de forma que limitam o excesso de outflow em altitude
  (melhor concordância acima da camada limite). Recomenda-se implementar Vicroy com a mesma interface.
- **Evolução temporal:** multiplicar λ por um envelope (1−cos) de crescimento/decaimento (como o
  `OneMinusCosineProfile` do JSBSim) e permitir deriva do centro com o vento médio.
- **Anel de vórtice** (Ivan 1986; Zhu & Etkin 1985) é a alternativa que o JSBSim esboçou (raio do anel,
  núcleo, Γ, com vórtice-imagem no solo). Útil para downbursts em altitude; O–B é suficiente para P1.
- **Cenários de treinamento:** a FAA *Windshear Training Aid* (1987) e os requisitos de FSTD
  (14 CFR Part 60, App. A) pedem modelos de wind shear reconhecíveis em decolagem e aproximação;
  implemente um conjunto de presets (fraco/moderado/forte, centrado na trajetória de decolagem e na
  final) com parâmetros publicados em JSON.

Fontes: <https://ntrs.nasa.gov/citations/19880018674> (Oseguera & Bowles);
<https://ntrs.nasa.gov/citations/19910011819> (Vicroy 1991);
FAA AC 00-54 Pilot Windshear Guide <https://www.faa.gov/documentLibrary/media/Advisory_Circular/AC%2000-54.pdf>
(sendo substituída pelo FAA-H-8083-28 Aviation Weather Handbook);
AC 120-50 <https://rosap.ntl.bts.gov/view/dot/69960>;
14 CFR Part 60 <https://www.ecfr.gov/current/title-14/chapter-I/subchapter-D/part-60>.

---

## 4. Turbulência

### 4.1 Dryden vs. von Kármán

Hipótese de Taylor (campo congelado): frequência temporal ω = V·Ω (Ω frequência espacial, rad/m).

**von Kármán** (MIL-F-8785C, forma "preferida", melhor ajuste a dados; espectro irracional):
```
Φ_u(Ω) = σ_u² (2L_u/π) / [1 + (1.339 L_u Ω)²]^(5/6)
Φ_w(Ω) = σ_w² (L_w/π) [1 + (8/3)(1.339 L_w Ω)²] / [1 + (1.339 L_w Ω)²]^(11/6)     (v análogo)
```
Inclinação −5/3 em alta frequência (sub-faixa inercial de Kolmogorov) — fisicamente correta.

**Dryden** (racional, filtros exatos de 1ª/2ª ordem; inclinação −2 em alta frequência):
```
H_u(s) = σ_u √(2L_u/(πV)) · 1/(1 + (L_u/V)s)
H_w(s) = σ_w √(L_w/(πV)) · (1 + √3 (L_w/V)s) / (1 + (L_w/V)s)²         (v análogo com L_v)
```
**Convenções de L:** a MIL-F-8785C usa L_w = h em baixa altitude e L_u = L_v; a MIL-HDBK-1797 usa L_w = h/2
e L_u = 2L_v com filtros escritos com 2L — os espectros são equivalentes. **Escolha uma convenção e
documente no código** (recomendo 8785C, a mesma do JSBSim `ttTustin`).

Aproximações racionais de von Kármán (usadas no bloco MathWorks; confira coeficientes na documentação):
```
H_u(s) = σ_u √(2L_u/(πV)) (1 + 0.25 τ s) / (1 + 1.357 τ s + 0.1987 τ² s²),                 τ = L_u/V
H_w(s) = σ_w √(L_w/(πV)) (1 + 2.7478 τ s + 0.3398 τ² s²) / (1 + 2.9958 τ s + 1.9754 τ² s² + 0.1539 τ³ s³)
```

**Rotacionais** (MIL-F-8785C; b = envergadura):
```
p_g: Φ_p(ω) = (σ_w²/(V L_w)) · 0.8 (π L_w/(4b))^(1/3) / [1 + (4bω/(πV))²]
     ≈ filtro 1ª ordem com σ_p = 1.9 σ_w/√(L_w b), τ_p = √(L_w b)/(2.6 V)    (Yeager / JSBSim)
q_g(s) = ± (s/V) / (1 + (4b/(πV)) s) · w_g(s)
r_g(s) = ∓ (s/V) / (1 + (3b/(πV)) s) · v_g(s)
```
(sinais dependem da convenção de eixos; com corpo X-frente, Z-baixo, verifique com o teste de
equivalência da §8.4.)

**Recomendação:** Dryden no P0 (filtros simples e exatos, aceito pela norma), von Kármán no P1 via
campo espacial (§4.5), onde o espectro irracional sai de graça da síntese FFT.

Fontes: MIL-F-8785C <http://everyspec.com/MIL-SPECS/MIL-SPECS-MIL-F/MIL-F-8785C_5295/>;
MathWorks Dryden <https://www.mathworks.com/help/aeroblks/drydenwindturbulencemodelcontinuous.html> e
von Kármán <https://www.mathworks.com/help/aeroblks/vonkarmanwindturbulencemodelcontinuous.html>;
<https://en.wikipedia.org/wiki/Dryden_Wind_Turbulence_Model>;
<https://en.wikipedia.org/wiki/Von_K%C3%A1rm%C3%A1n_wind_turbulence_model>;
Yeager, NASA CR-1998-206937 <https://ntrs.nasa.gov/citations/19980028448>;
NASA TR sobre contribuições ao MIL-STD-1797C <https://ntrs.nasa.gov/api/citations/20205002350/downloads/NESC-CR-19-01448_NASA-CR-2020-5002350.pdf>.

### 4.2 Escalas e intensidades por altitude

| Faixa | L (8785C) | σ |
|---|---|---|
| h < 1000 ft AGL | L_w = h; L_u = L_v = h/(0,177+0,000823h)^1,2 (ft) | σ_w = 0,1·W20; σ_u = σ_v = σ_w/(0,177+0,000823h)^0,4 |
| 1000–2000 ft | interpolar linearmente | interpolar |
| > 2000 ft | L = 1750 ft (Dryden) / 2500 ft (von Kármán) | tabela POE (§2.1), isotrópico |

W20 (vento a 20 ft): leve 15 kt, moderada 30 kt, severa 45 kt. h mínimo 10 ft. **Em baixa altitude use a
altura AGL, não MSL** (o JSBSim recebe `AltitudeASL` em `Turbulence(h)` — atenção a isso ao portar ideias).

**Ligação com EDR (padrão ICAO de reporte, ε^{1/3} em m^{2/3}/s).** Igualando a sub-faixa inercial de
von Kármán ao espectro de Kolmogorov (C₁ ≈ 0,49):
```
σ ≈ 1.12 · EDR · L^{1/3}         (L em m; derivado aqui — validar contra dados)
L = 762 m ⇒ σ ≈ 10 · EDR   →  EDR 0.2 ⇒ ~2 m/s;  EDR 0.45 ⇒ ~4.6 m/s
```
Limiares indicativos para aeronaves da classe média (737): moderada a partir de EDR ≈ 0,20, severa a
partir de ≈ 0,45 (pico); os limiares variam com a classe de peso — ver ICAO Annex 3 e Sharman et al.
(2014) <https://doi.org/10.1175/JAMC-D-13-0329.1>. Usar EDR como parâmetro externo do mapa de clima é
vantajoso: é o que os produtos de previsão de turbulência (GTG) e os reportes automáticos usam.

### 4.3 Implementação dos filtros a 240 Hz (discretização exata)

Problema dos esquemas do JSBSim: Euler tem variância errada O(T/τ) e instabilidade se T > τ; Tustin é
estável, mas a variância também depende de T/τ. Para uma aeronave que muda V e h continuamente,
**discretização exata com ruído de covariância casada** mantém a variância estacionária **exatamente**
σ² para qualquer V, L e dt, e não tem transitório quando τ muda.

**Componente u (1ª ordem):** com `a = exp(−V·dt/L_u)` e n ~ N(0,1):
```
x_{k+1} = a·x_k + √(1 − a²)·n_k ;      u_g = σ_u · x
```

**Componentes v, w (2ª ordem, Dryden):** decompor
`(1 + √3τs)/(1+τs)² = √3/(1+τs) + (1−√3)/(1+τs)²` e usar a cadeia
`x1' = (−x1 + η)/τ`, `x2' = (x1 − x2)/τ`, com intensidade de ruído q = τ. Com `h = dt`, `ρ = h/τ`,
`a = e^{−ρ}`:
```
Φ   = [[a, 0], [ρ·a, a]]
Q11 = (1 − a²)/2
Q12 = (1 − a²(1 + 2ρ))/4
Q22 = (1 − a²(1 + 2ρ + 2ρ²))/4
x_{k+1} = Φ x_k + C n_k,   C = chol(Q) (2×2 fechado)
w_g = σ_w · (√3·x1 + (1 − √3)·x2)
```
A covariância estacionária é P = [[1/2, 1/4], [1/4, 1/4]] **para qualquer τ**, e a variância de saída é
exatamente σ_w² (verificado analiticamente via equação de Lyapunov). Custo: 2 `exp` e ~20 flops por
componente por passo.

**Rotacionais:** p_g por AR(1) exato (σ_p, τ_p); q_g e r_g por Tustin sobre a saída já gerada de w_g/v_g
(como no JSBSim) — sem ruído novo.

**Detalhes obrigatórios:**
- V = |velocidade do ar sem a turbulência| (lição do JSBSim); piso V ≥ 5 m/s (no solo parado, a
  turbulência "temporal" ainda existe: use τ = L/max(V, U_vento) — o ar passa pelo avião parado).
- Gerar uma vez por passo (240 Hz), no `BeginStep`, constante nos estágios RK4 (coerente com a
  arquitetura atual). Em 240 Hz e V = 70 m/s o avião anda 0,3 m por passo: aliasing desprezível.
- **RNG por contador** (p.ex. SplitMix64/Philox sobre `(seed, entityId, stepIndex, canal)` + Box–Muller
  ou Ziggurat): determinístico, reprodutível em replay, independente de threads e da ordem das
  entidades. Nunca `System.Random` compartilhado.
- Para várias aeronaves (tráfego IA) a turbulência deveria ser **a mesma no mesmo lugar** — isso só o
  campo espacial (§4.5) garante; os filtros são por aeronave.

### 4.4 Eixos e aplicação ao modelo
- Baixa altitude: u ao longo da projeção horizontal da **velocidade relativa ao ar** (direção de
  deslocamento através do campo congelado), v horizontal transversal, w vertical (NED). Acima de
  2000 ft, isotrópico — mesma convenção serve (o espectro longitudinal deve estar na direção de
  deslocamento). O JSBSim usa o azimute do vento médio; com vento de través forte isso troca espectros
  longitudinal e transversal.
- Aplicação P0: `W_total,NED = W_médio + W_turb + W_rajadas + W_microburst…` e, para as faixas,
  `ω_ar = ω_terra − ω_g` (p_g, q_g, r_g no corpo). Isso já dá rolamento e guinada por turbulência e o
  efeito de q_g sobre a cauda.

### 4.5 Turbulência espacialmente correlacionada para strip theory (P1)

Os filtros 1-ponto + rotacionais são uma **aproximação linear** do campo sobre a aeronave (gradiente
constante). Para uma asa de 36 m e escalas de 50–200 m (baixa altitude, L_w = h!), a distribuição de w
ao longo da envergadura **não** é linear, e a cauda vê o mesmo campo ~0,2 s depois da asa (x_cauda ≈
15–16 m atrás da asa a 70 m/s). O correto é amostrar um **campo de velocidade 3D congelado** na posição de
cada faixa.

**Opção recomendada: caixa periódica von Kármán (ou Mann) gerada por FFT.**
1. Na carga do cenário (thread de fundo), gerar no espaço de Fourier:
   ```
   E(k) = α ε^{2/3} L^{5/3} (Lk)⁴ / [1 + (Lk)²]^{17/6}         (espectro de energia de von Kármán)
   û(k) = √(E(k)/(4π k²) · Δk³) · (I − k kᵀ/k²) · ξ(k)         (ξ gaussiano complexo, simetria hermitiana)
   ```
   O projetor garante **∇·u = 0** (sem fontes falsas no campo). Mann (1998) adiciona a distorção por
   cisalhamento (anisotropia da camada limite) — útil perto do solo.
2. Normalizar para σ = 1 por componente; em tempo real escalar por σ(h) (POE/EDR/W20) — L não muda
   depois de gerada, então gere 2–3 caixas (L ≈ 50, 300, 760 m) e misture por altitude.
3. Tamanho: 1024×64×64 células com Δ = 4 m (4,1 × 0,26 × 0,26 km), 3 componentes em `Half` ≈ 25 MB.
   Δ = 4 m ⇒ ~9 células na envergadura; amostragem trilinear é suave o bastante para faixas de 0,75 m.
4. Coordenada de amostragem: posição da faixa em um referencial **que se move com o vento médio**
   (`x_ar = x_NED − W_médio·t`), envolvida na caixa periódica com uma rotação/offset aleatório por
   caixa para esconder a periodicidade (≈ 17 s de travessia a 240 m/s; somar duas caixas giradas com
   peso 1/√2 aumenta o período de repetição perceptível).
5. **Híbrido (memória menor):** escalas grandes (λ > ~8b ≈ 300 m) por filtros 1-ponto (uniformes sobre
   o avião, sem p,q,r), escalas pequenas pela caixa passa-alta (k > k_c). As duas metades somam o espectro
   total; a caixa pode então ter 512×64×64 com Δ = 2 m.
6. **Não somar p_g, q_g, r_g** quando a caixa está ativa: as rotações já estão no campo (dupla contagem).
7. Custo: ~70 faixas × 240 Hz × 3 componentes × 8 leituras ≈ 400 k leituras/s — irrelevante. FFT 3D de
   4 M pontos em C# (MathNet.Numerics ou FFT radix-2 própria em Core) leva ~1 s, fora do loop.

Vantagens além da física: a turbulência vira **função pura de (posição, tempo, semente)** ⇒ replay e
multiplayer determinísticos; o mesmo campo pode deslocar partículas/nuvens no render; tráfego IA sente a
mesma rajada.

Referências: Mann (1998) <https://doi.org/10.1016/S0266-8920(97)00036-2>; turbulência de baixa altitude
e aeroelasticidade (inclui distribuição na envergadura) <https://arxiv.org/pdf/1908.00372>; vento
espaço-temporal para simulação <https://arxiv.org/pdf/1905.09954>.

### 4.6 Rajadas discretas (1−cos)

MIL-F-8785C (espacial):
```
v(x) = 0                              x < 0
v(x) = (V_m/2) · [1 − cos(π x / d_m)] 0 ≤ x ≤ d_m
v(x) = V_m                            x > d_m      (rampa; ou repetir a descida para rajada completa 2d_m)
```
d_m é varrido para sintonizar os modos da aeronave: a resposta máxima ocorre quando o tempo de
travessia `d_m/V` fica perto de meio período do modo excitado (curto período, Dutch roll, flexão de asa). Para cargas
estruturais (útil ao `structure.beam` futuro), CS-25.341 / 14 CFR 25.341 (*tuned discrete gust*):
`U_ds = U_ref · F_g · (H/107)^{1/6}`, H = 9–107 m, U_ref = 17,07 m/s EAS no nível do mar decrescendo
para 13,41 m/s a 4572 m e 6,36 m/s a 18288 m; F_g = fator de alívio do perfil de voo.

Implementar **espacialmente** (função da posição de cada faixa ao longo da direção de propagação),
não temporal como o JSBSim — assim a frente da rajada varre o avião do nariz à cauda. Manter também o
modo temporal com fases (*startup/steady/end*) para cenários de treinamento ("gusting crosswind" da
FAA FSTD Directive 2 / Part 60).

Fontes: CS-25 <https://www.easa.europa.eu/en/document-library/easy-access-rules/easy-access-rules-large-aeroplanes-cs-25>;
14 CFR 25 <https://www.ecfr.gov/current/title-14/chapter-I/subchapter-C/part-25>.

### 4.7 CAT, convecção e turbulência mecânica

- **Clear-air turbulence:** instabilidade de Kelvin–Helmholtz quando `Ri = N²/|∂W/∂z|² < 0,25`.
  A partir do GRIB, calcular por camada o índice de Ellrod `TI1 = VWS × DEF` (deformação horizontal) ou
  `Ri` ⇒ mapear a EDR ⇒ σ (§4.2). Ellrod & Knapp (1992) <https://doi.org/10.1175/1520-0434(1992)007%3C0150:AOTAFF%3E2.0.CO;2>.
  CAT ocorre em lâminas finas (algumas centenas de metros) e manchas de dezenas de km: modelar como
  "patches" no mapa de clima com borda suave, não como turbulência uniforme.
- **Convectiva sob/dentro de Cu:** abaixo da base de Cu em dia de térmicas, σ_w ≈ 0,6·w*; dentro de Cu
  moderado σ_w 1–3 m/s; **Cb**: σ_w 3–10 m/s, correntes de 10–30+ m/s. Parametrizar por tipo de nuvem e
  posição relativa (núcleo, borda, bigorna) a partir do mapa de clima (§7.4).
- **Mecânica:** perto do solo cresce com o vento e a rugosidade (já no W20/σ_u do METAR); acrescentar
  multiplicador por obstáculos (prédios, florestas, morros a barlavento) e rotores (§5).

---

## 5. Ondas de montanha, rotores, térmicas e *ridge lift*

### 5.1 Ondas de montanha (teoria linear)
Escoamento estratificado (frequência de Brunt–Väisälä `N² = (g/θ) ∂θ/∂z`) sobre terreno h(x,y). Parâmetro
de Scorer `l² = N²/U² − (1/U) ∂²U/∂z²`. Para o perfil Witch of Agnesi `h = h_m a²/(x² + a²)` em regime
hidrostático (`l = N/U`):
```
η(x,z) = h_m a · [a cos(lz) − x sin(lz)] / (x² + a²)      (deslocamento das linhas de corrente)
w = U ∂η/∂x
```
**Generalização 3D (Smith):** em Fourier, `ŵ(k,l,z) = i σ ĥ(k,l) e^{i m z}`, `σ = U k + V l`,
`m² = (N² − σ²)/σ² · (k² + l²)` (propagante se N² > σ², evanescente caso contrário). Calcular por FFT
sobre um ladrilho de DEM (256×256, Δ = 500 m) ao redor da aeronave, em thread de fundo, quando U, N mudam
(a cada ~60 s); guardar w e u' em ~16 níveis. Smith & Barstad (2004)
<https://doi.org/10.1175/1520-0469(2004)061%3C1377:ALTOOP%3E2.0.CO;2> (mesma técnica).
- **Ondas aprisionadas** (lee waves) quando l diminui com a altura: comprimento ~2πU/N (5–25 km);
  w de 2–10 m/s, nuvens lenticulares (marcar no mapa de nuvens).
- **Não linear / rotores:** `Fr = U/(N h_m) < ~1` ⇒ bloqueio e separação; rotor sob a primeira crista de
  onda, ~1 comprimento de onda a sotavento, com vento reverso perto do solo e turbulência severa
  (EDR 0,4–0,7). Modelar como volume de turbulência elevada + recirculação paramétrica.

### 5.2 Térmicas e convecção (Allen 2006)
Escala convectiva `w* = [(g/T) z_i (w'θ')_s]^{1/3}` (1–3 m/s), z_i = altura da camada de mistura.
```
w_c(z)  = w* (z/z_i)^{1/3} (1 − 1.1 z/z_i)              (pico médio da térmica)
r2(z)   = max(10, 0.102 (z/z_i)^{1/3} (1 − 0.25 z/z_i) z_i)   (raio externo)
perfil radial: ~constante até r1, cai a zero em r2, anel de descendente entre r2 e 2r2,
               mais afundamento ambiente para conservar massa
```
Constantes completas em Allen (2006), AIAA 2006-1510 / <https://ntrs.nasa.gov/citations/20060004052>.
- Posições geradas deterministicamente por hash (célula da grade, época de vida ~15–20 min), ancoradas a
  tipos de solo quentes e às bases de Cu do mapa de clima (Cu = topo da térmica).
- Para um 737 o efeito é "chop" e variação de VS na subida/descida de baixa altitude em dia quente — use
  por realismo, não por planeio.
- **Cb**: corrente ascendente de núcleo (10–30 m/s), descendentes de precipitação, frente de rajada
  (gust front) — a downdraft que toca o solo é o microburst (§3.5).

### 5.3 *Ridge lift*
Da própria teoria linear (componente evanescente perto do terreno) ou, fallback barato,
`w ≈ U_⊥ · ∂h/∂s · exp(−z_agl/H_d)` com H_d ~ meia-largura da encosta; aplicar só a barlavento e somar
aceleração (Jackson–Hunt) e turbulência de sotavento.

---

## 6. Esteira de outras aeronaves (wake turbulence)

**Par de vórtices inicial (carregamento elíptico):**
```
b0 = (π/4)·b         Γ0 = M g / (ρ V b0)        w0 = Γ0 / (2π b0)        t0 = b0 / w0
```
Ex.: 737-800, 70 t, 75 m/s ⇒ b0 ≈ 27 m, Γ0 ≈ 290 m²/s, w0 ≈ 1,7 m/s (desce ~100 m/min), t0 ≈ 16 s.
A380 em aproximação: Γ0 ~ 600–700 m²/s.

**Perfil tangencial (Burnham–Hallock), por vórtice:** `V_θ(r) = Γ/(2π) · r/(r² + r_c²)`, r_c ≈ 0,03–0,05·b.
Lamb–Oseen é alternativa.

**Transporte:** cada segmento (emitido a cada ~0,5–1 s ao longo da trajetória do gerador) é advectado pelo
vento local + descida mútua w0; perto do solo, **vórtices-imagem** ⇒ espalhamento lateral e *rebound*
(sobe de novo); vento de través de 1–3 kt pode **parar o vórtice a barlavento sobre a pista** — o
cenário clássico de perigo.

**Decaimento:** fase 1 lenta (difusão) e fase 2 rápida após início do *linking* (instabilidade de Crow) —
modelo **P2P** de Holzäpfel (DLR), parametrizado por EDR adimensional `ε* = (ε b0)^{1/3}/w0` e
estratificação `N* = N t0`. Implementar a curva média (determinística) do P2P; a parte probabilística
serve para validação. Holzäpfel (2003) <https://doi.org/10.2514/2.3096>; (2006)
<https://doi.org/10.2514/1.16798>; revisão Gerz, Holzäpfel & Darracq (2002)
<https://doi.org/10.1016/S0376-0421(02)00004-0>.

**Acoplamento:** a velocidade induzida é somada **por faixa** — o momento de rolamento imposto ao
seguidor (o perigo real; métrica de severidade usual é C_l induzido vs. autoridade de aileron) emerge da
strip theory sem nenhuma derivada adicional. Custo: N_segmentos_próximos × N_faixas × (2 vórtices +
2 imagens) — usar só segmentos a < ~3 b0 com grade espacial (spatial hash); trivial.

O JSBSim não tem modelo de esteira. P2 (depende de tráfego IA).

---

## 7. Nuvens e precipitação como entradas físicas

### 7.1 Conteúdo de água e visibilidade em nuvem
- LWC típico: St/Sc 0,1–0,5 g/m³; Cu 0,5–1,5; Cb até 3+; Ns 0,2–0,6 (+ gelo). N_d: marítimo ~100 cm⁻³,
  continental 300–1000 cm⁻³; MVD 10–40 µm.
- **Visibilidade (Koschmieder, limiar 2 %):** `Vis = 3.912/β`.
  - Kunkel (1984): `β [km⁻¹] = 144.7 · LWC^0.88` (LWC em g/m³) ⇒ LWC 0,3 ⇒ Vis ≈ 80 m.
  - Gultepe et al.: `Vis [km] = 1.002 / (LWC · N_d)^0.6473` ⇒ LWC 0,3, N_d 100 ⇒ ≈ 110 m.
  <https://link.springer.com/doi/10.1007/978-3-7643-8419-7_4>
- Física e render usam **o mesmo LWC** (o render pode adicionar detalhe de ruído, mas a visibilidade
  reportada ao piloto/ATC, o RVR e o "in cloud" da física vêm do valor analítico do mapa).

### 7.2 Gelo (icing)
**Envelope de certificação:** 14 CFR 25 Apêndice C (contínuo máx.: LWC 0,2–0,8 g/m³, MVD 15–40 µm,
0 a −30 °C; intermitente máx.: até ~3 g/m³ em Cu) e Apêndice O (SLD, gotas grandes).

**Acreção por faixa (modelo de engenharia, inspirado em LEWICE/Messinger):**
```
ṁ' = E_m · LWC · V · h_proj          (kg/s por metro de envergadura; h_proj ≈ altura projetada do bordo de ataque)
K  = ρ_w d² V / (18 μ D)             (parâmetro de inércia; D = escala do bordo de ataque, d = MVD)
E_m ≈ 1.4 (K0 − 1/8)^0.84 / (1 + 1.4 (K0 − 1/8)^0.84),   K0 = 1/8 + (λ/λ_s)(K − 1/8)   (Langmuir–Blodgett)
fração de congelamento n (Messinger): n ≈ 1 (rime) para SAT < −10 °C; 0 < n < 1 (glaze) entre −10 e 0 °C
espessura acumulada: dk/dt = n · ṁ' / (ρ_ice · c_efetivo)
```
Para tempo real, pré-tabelar `E_m(MVD, V, raio do bordo)` por superfície offline e manter **um estado por
faixa** (espessura k/c, tipo rime/glaze) atualizado no `PostStep` (dinâmica lenta).

**Efeitos aerodinâmicos** (Bragg et al., *Iced-airfoil aerodynamics*, 2005
<https://doi.org/10.1016/j.paerosci.2005.07.001>; Ratvasky et al., modelagem de efeitos de gelo em
desempenho, estabilidade e controle <https://ntrs.nasa.gov/citations/20090005992>):
- Rugosidade/gelo inicial (k/c ~ 2·10⁻⁴–10⁻³): CL_max −15 a −30 %, α_stall −3 a −6°.
- Rime aerodinâmico: CL_max −10 a −25 %, CD0 +20 a +100 %.
- Glaze com "horn": CL_max −30 a −60 %, CD +100 a +300 %, momento de charneira alterado.
- **Estabilizador** gelado ⇒ *tailplane stall* com flaps — cenário de treinamento importante.

Encaixe no código: `AirfoilModel.Evaluate` já recebe estado por faixa (`DeviceState`); adicionar um
parâmetro de contaminação (k/c, tipo) que modifica CL_max, α_stall, CD0 e a pós-estol. Sistemas
(anti-ice térmico de asa e naceles do 737) são scripts do pacote que zeram/limitam a acreção nas faixas
protegidas via barramento (`ice.wing.L.thickness_mm`, etc.). Pitot congelado ⇒ IAS errada (falha de
sensor, não de física).

### 7.3 Chuva
- Taxa R ⇒ LWC (Marshall–Palmer): `LWC ≈ 0.089 · R^0.84` g/m³ (R em mm/h); 100 mm/h ⇒ ~4 g/m³.
- Efeito aerodinâmico (túnel NASA, chuva extrema 25–40 g/m³): CL_max −7 a −20 %, arrasto ↑ — significativo
  só em chuva torrencial (em geral junto a microburst). Modelar como rugosidade adicional proporcional a
  LWC, limitada. Referências: Bezos et al., NASA TP-3184 (1992); Haines & Luers, *J. Aircraft* 20(2) (1983).
- Ingestão nos motores, para-brisa, visibilidade — sistemas/render.

### 7.4 Pista: água, neve, gelo (RCAM/GRF)
**RWYCC** (TALPA/GRF, ICAO Doc 9981 / Circ. 355; reportado por terço de pista; usa-se o menor):

| RWYCC | Ação de frenagem | Exemplos de contaminante | μ_B efetivo indicativo* |
|---|---|---|---|
| 6 | — (seca) | seco | 0,40–0,50 |
| 5 | Good | molhada (≤ 3 mm), geada, neve seca/molhada ≤ 3 mm | curva de pista molhada (25.109), 0,20–0,35 |
| 4 | Good to medium | neve compactada ≤ −15 °C OAT | ~0,20 |
| 3 | Medium | molhada escorregadia; neve compactada > −15 °C; neve seca/molhada > 3 mm | ~0,15 |
| 2 | Medium to poor | água parada/slush > 3 mm | ~0,10 (+ aquaplanagem) |
| 1 | Poor | gelo | ~0,07 |
| 0 | Nil | gelo molhado, água sobre neve compactada | ≤ 0,05 |

\* μ_B = coeficiente de frenagem **do avião** (com anti-skid), não μ de pico do pneu; valores
indicativos para calibração — conferir AMC 25.1591 / AC 25-32 antes de fixar.
Fontes: <https://en.wikipedia.org/wiki/Takeoff_and_Landing_Performance_Assessment>;
EASA GRF <https://www.easa.europa.eu/community/topics/runway-contamination-and-grf>;
CS 25.1591 <https://www.easa.europa.eu/en/document-library/easy-access-rules/online-publications/easy-access-rules-large-aeroplanes-cs-25?page=51>.

**Pista molhada lisa/ranhurada:** 14 CFR 25.109(c)/(d) dá μ_max(V, pressão do pneu) como cúbicas em
V/100 — usar diretamente <https://www.ecfr.gov/current/title-14/chapter-I/subchapter-C/part-25/subpart-B/subject-group-ECFR14f0e2fcc647a42/section-25.109>.

**Aquaplanagem (Horne):** `V_P ≈ 9·√p` kt (pneu girando, p em psi) e `≈ 7,7·√p` (pneu já travado/
desacelerado). Pneu principal do 737 MAX ~200 psi ⇒ ~127 kt / ~109 kt. Acima de V_P com água > ~3 mm:
μ cai para ~0,05 e a roda pode desacelerar (spin-down) — afeta o `wheelRpm` publicado.

**Arrasto de contaminante (slush/água/neve):** deslocamento + impacto de spray,
`D = ½ ρ_c V² · C_D · A`, C_D ≈ 0,75, A ≈ largura do pneu × profundidade (por pneu), com ρ_c da
água/slush/neve; desaparece acima de V_P (pneu "planando"). Importante para aceleração na decolagem
(V1 reduzido em pista contaminada).

**Hidrologia simples (P2):** `dd/dt = R_chuva − d/τ_dren` (τ 10–30 min; menor com ranhuras); neve acumula
por taxa, compacta com tráfego; temperatura da superfície decide gelo.

Encaixe no código: `IGroundProvider.Query` → `GroundSample` ganha `SurfaceCondition` (contaminante,
profundidade, RWYCC, textura ranhurada, temperatura). `LandingGearComponent` troca
`SurfaceFriction(SurfaceType)` por `μ_peak(V, p_pneu, condition)` + arrasto de contaminante +
aquaplanagem. `ContactPointsComponent` usa o mesmo μ.

---

## 8. Integração de clima real e mapa compartilhado

### 8.1 Fontes
| Dado | Fonte | Notas |
|---|---|---|
| METAR/TAF | AviationWeather.gov Data API <https://aviationweather.gov/data/api/> | JSON/XML, `ids`, `bbox`, `hours`; substitui o ADDS. Cache local; respeitar limites. |
| GFS 0,25° | NOAA NOMADS <https://nomads.ncep.noaa.gov/> (grib filter por variável/nível/bbox); AWS <https://registry.opendata.aws/noaa-gfs-bdp-pds/> | 4×/dia, passos de 1–3 h; níveis de pressão 1000–100 hPa: u, v, T, RH, HGT, w (omega); superfície: MSLP, T2m, u10/v10, cloud cover. |
| ECMWF IFS/AIFS 0,25° | <https://www.ecmwf.int/en/forecasts/datasets/open-data> (data.ecmwf.int, CC-BY-4.0) | Retém ~12 rodadas; mirrors em AWS/Azure/GCP. Atribuição obrigatória (adicionar a `CREDITS.md`). |
| Decodificação GRIB2 | ecCodes <https://confluence.ecmwf.int/display/ECC> | Recomendo **pré-processar fora do runtime** (ferramenta em `tools/weather/`) para um formato binário próprio compacto; evita dependência nativa e os vários esquemas de empacotamento (JPEG2000, CCSDS). |

### 8.2 Parser METAR/TAF (C#)
Gramática por tokens (sem regex gigante): estação, hora, vento `dddff(Gfg)KT|MPS`, variação `dddVddd`,
visibilidade (m / SM / frações / CAVOK), RVR `R27/P1500`, fenômenos (intensidade ±, descritor TS/SH/FZ/BL,
precipitação RA/SN/DZ/GR/PL, obscurecimento BR/FG/HZ), nuvens `FEW/SCT/BKN/OVC hhh (CB|TCU)`, VV, T/Td
(`M` negativo), QNH `Q1013`/`A2992`, `WS R27`, RMK (`SLPxxx`, `T0123M0045` décimos). TAF: grupos `FM`,
`BECMG`, `TEMPO`, `PROB30/40` ⇒ linha do tempo de estados. Testes com um corpus de METARs reais
(incluindo casos patológicos).

### 8.3 Interpolação no espaço e no tempo
- **Horizontal:** bilinear em lat/lon da grade (0,25° ≈ 28 km).
- **Vertical:** em ln p entre níveis; converter para altura geométrica com a coluna hidrostática (§3.1).
- **Tempo:** linear entre duas saídas (ou Hermite com três). Transição suave quando chega uma nova rodada
  (cross-fade de 5–10 min de tempo de simulação, nunca salto).
- **Assimilação de METAR na camada limite:** corrigir o campo de superfície com incrementos
  `Δ = METAR − GRIB_na_estação`, espalhados com pesos `exp(−(d/R)²)` (R ≈ 50–100 km) e decaindo com a
  altura `exp(−z/1500 m)`. Perto do aeroporto (< 10 km) o METAR domina — o piloto compara ATIS com o que
  sente.
- **Nuvens:** cobertura/base do METAR perto das estações, cloud cover em níveis do GRIB longe delas;
  Cb/TCU do METAR ⇒ células convectivas discretas (posição sintetizada deterministicamente no setor).

### 8.4 O "weather map" compartilhado física ↔ render

```
         (thread de I/O)                  (thread de clima, ~1–10 Hz)              (física, 240 Hz)
 METAR/TAF ─┐                         ┌─────────────────────────────────┐
 GFS/ECMWF ─┼─► WeatherSourceData ──► │ WeatherBuilder                  │ ─► WeatherSnapshot (imutável,
 cenário   ─┘    (bruto, cache)       │  colunas, vento, camadas de     │     double, versão + simTime)
                                      │  nuvem, células Cb, EDR, LWC,   │        │
                                      │  precipitação, pista            │        ├─► WeatherSystem (física)
                                      └─────────────────────────────────┘        └─► CloudRenderer (Engine):
                                                                                      texturas 2D/3D derivadas
```
- **Mapa 2D local** (p.ex. 256×256 células de 400 m ≈ 100 km, rolante com a aeronave): cobertura, tipo
  (St/Sc/Cu/Cb/Ns/As), base, topo, LWC_max, taxa/tipo de precipitação, EDR convectivo, w de base de Cu.
  É o mesmo conceito do mapa de clima do Nubis (Schneider, *Advances in Real-Time Rendering* 2015/2017,
  <http://advances.realtimerendering.com/s2015/index.html>) que o ROADMAP fase 2 já prevê.
- **Perfil vertical analítico por tipo de nuvem** (densidade normalizada vs. altura relativa) — o render
  multiplica por ruído Perlin–Worley; a física usa **só o perfil analítico** ⇒ nunca lê GPU, nunca
  depende de resolução gráfica, determinística.
- Snapshot trocado **em fronteira de passo**, com `simTime` de aplicação gravado; o replay grava os
  snapshots (ou o hash das fontes + parâmetros) ⇒ reprodução bit a bit.

---

## 9. Acoplamento ao modelo de voo (detalhado)

### 9.1 Cinemática correta por ponto
Para um ponto da aeronave na posição r (relativa ao CG, eixos corpo):
```
v_ar(r) = V_CG,corpo + ω_terra × r − R_ned→corpo · W_ned(x_CG + R_corpo→ned · r, t)
```
Linearizando o campo em torno do CG:
```
W(r) ≈ W(CG) + (∇W) · r       ⇒   v_ar(r) ≈ V_ar,CG + ω × r − G_corpo · r
```
onde `G_corpo = R ∇W Rᵀ` (3×3). A parte antissimétrica de G é exatamente **−ω_g** (rajada rotacional: p_g
= ∂w/∂y etc., com sinais da convenção); a parte simétrica (deformação) não tem equivalente em
"ω_ar = ω − ω_g" — é o que o JSBSim perde e a amostragem por faixa captura (p.ex. ∂u/∂y: vento de proa
maior numa semi-asa ⇒ rolamento por diferença de pressão dinâmica, típico de cisalhamento e esteira).

### 9.2 Mudanças concretas propostas (sem alocação no loop quente)
1. `StepContext` ganha:
   - `WindNed` (médio no CG, como hoje), `WindGradientBody` (`Mat3d`, opcional), `GustRatesBody`
     (p_g, q_g, r_g — usado só se não houver campo espacial);
   - `IWindSampler WindField` (interface implementada pelo `WeatherSystem` do Environment).
2. `LoadContext` ganha `AirAngularRateBody = ω − ω_g` e `AirVelocityAt(datum)` passa a incluir o
   termo de vento local:
   `AirVelocityBody + ω × r − _gustBody(...)`.
3. `AeroSurfaceComponent`:
   - novo array SoA `_gustBody: Vec3d[]` alocado em `BuildStrips`;
   - `PreStep`: transforma a posição de cada faixa para NED, chama `env.WindField.SampleBatch(pontos,
     t, destino)` (um único call por superfície, span-based) e guarda `W_local − W_CG` em corpo;
   - `AddLoads`: `v = ctx.AirVelocityBody + ω × r − _gustBody[i]`. Uma subtração a mais por faixa.
   - Atenção ao downwash e ao Mach/qFree: usar a velocidade **local** da faixa para q e α (já é assim).
4. `AeroBodyComponent`, `LandingGear` (arrasto aerodinâmico) e motores (entrada de ar, crosswind na
   nacele) usam `AirVelocityAt` — ganham o efeito automaticamente.
5. `PublishAirData`: air data na **posição do pitot/estática/vane** (definida no pacote) com lag de
   sensor de 1ª ordem; publicar `weather.*` (vento, OAT, TAT, DA, visibilidade, in_cloud, precip,
   F-factor, EDR local, LWC, RWYCC sob o avião).
6. Amostragem uma vez por passo (início), constante nos estágios RK4 — consistente com o vento atual.
   A 240 Hz o erro é desprezível; não reamostrar por estágio (custo ×4 sem ganho).

### 9.3 Testes de acoplamento (física, não só estatística)
- **Invariância galileana:** vento uniforme constante ⇒ forças idênticas a voar com V_ar igual sem
  vento; ground speed = TAS ± vento.
- **Equivalência rotacional:** campo com `w(y) = −p0·y` (vento vertical linear na envergadura) e aeronave
  sem rotação ⇒ mesmo momento de rolamento que aeronave rolando a p0 em ar parado (testa sinal de p_g e a
  amostragem por faixa).
- **Atraso da cauda:** rajada vertical em degrau espacial ⇒ incremento de sustentação na cauda atrasado
  de `Δx/V` (±1 passo).
- **Microburst:** penetração do 737 no modelo O–B com autopiloto da `SimHarness` ⇒ sequência proa →
  descendente → cauda, F-factor máximo coerente com o especificado.

---

## 10. Plano de implementação priorizado

### P0 — fundação (destrava todo o resto; ~2–3 semanas)
| # | Entrega | Classes (namespace) | Testes de validação |
|---|---|---|---|
| 1 | Coluna atmosférica | `Environment.Atmosphere.AtmosphereColumn` (nós T/Td, âncora QNH ou p_estação, integração hidrostática exata, umidade/T_v, DA); `AtmosphereModel` vira fachada | US-1976 (tabelas existentes) com coluna ISA; ISA±ΔT vs. integração numérica fina (< 1 m até 15 km); inversão: continuidade de p e T; ρ úmido vs. valores de referência (30 °C/100 % ⇒ −1,6 %); DA vs. calculadora padrão |
| 2 | Vento médio | `Environment.Weather.WindProfile` (componentes, ln p, camada limite MO + Ekman, gust factor), interface `IWindSampler` com `Sample(in Vec3d posNed, double t)` e `SampleBatch(ReadOnlySpan<Vec3d>, double, Span<Vec3d>)` | perfil log neutro = κ-lei; MO estável/instável vs. Businger–Dyer; interpolação vetorial através de calmaria; veer monotônico |
| 3 | Vento por ponto no modelo de voo | `StepContext`/`LoadContext`/`AeroSurfaceComponent._gustBody`; `AirAngularRateBody` | invariância galileana; equivalência rotacional; B737FlightTests/GroundTests verdes |
| 4 | Turbulência Dryden exata | `Environment.Weather.Turbulence.DrydenTurbulence` (u, v, w, p, q, r), `TurbulenceIntensity` (8785C low/medium/high + tabela POE em JSON + EDR + W20/gust), `CounterRng` em Core | variância de 10⁵ amostras dentro de ±2 %; PSD (Welch) vs. analítica em 3 decadas; autocorrelação; variância invariante a V e dt (60/120/240 Hz); bit-a-bit com mesma semente |
| 5 | Rajadas discretas | `DiscreteGust` (espacial 1−cos 8785C, tuned gust CS-25.341, modo temporal com fases) | forma e amplitude; frente varre nariz→cauda; resposta em Δn do 737 a rajada CS-25 plausível |
| 6 | Condição de pista | `Physics.Contact.SurfaceCondition`, μ(V, p, condição) em `LandingGearComponent`; aquaplanagem; arrasto de contaminante | razão de distância de parada molhada/seca e por RWYCC dentro de faixas publicadas; V_P de Horne; ground roll na decolagem mais longo em slush |
| 7 | Variáveis `weather.*`/air data estendidos | `PublishAirData`, posição de sensores no pacote | TAT, DA, OAT coerentes; lag de pitot |

### P1 — clima "de verdade" (~4–6 semanas)
| # | Entrega | Notas |
|---|---|---|
| 8 | Microburst O–B + Vicroy, F-factor, presets de treinamento | teste de divergência numérica ≈ 0; r(u_max) ≈ 1,12R; voo da SimHarness |
| 9 | METAR/TAF: cliente + parser + timeline | `Environment.Weather.Metar` (parser puro, sem I/O); cliente HTTP no Simulation/Game (Environment não faz rede); corpus de testes |
| 10 | GRIB → `WeatherGrid` 4D | ferramenta `tools/weather` (ecCodes) gera binário; `WeatherGrid` com interpolação bilinear/ln p/tempo; assimilação METAR |
| 11 | `WeatherBuilder` + `WeatherSnapshot` + mapa 2D compartilhado | double-buffer, troca em fronteira de passo, gravado em replay; texturas para o renderer de nuvens (fase 2 do ROADMAP) |
| 12 | Campo espacial von Kármán (caixa FFT, híbrido) | substitui p_g/q_g/r_g; testes: ∇·u ≈ 0, espectro radial, coerência na envergadura vs. teoria, sem periodicidade perceptível |
| 13 | Visibilidade/LWC em nuvem, CAT por Ri/Ellrod→EDR, turbulência convectiva por tipo de nuvem, térmicas (Allen) | Vis por Kunkel/Gultepe vs. tabelas; EDR→σ |

### P2 — fenômenos avançados
| # | Entrega |
|---|---|
| 14 | Gelo: acreção por faixa, efeitos no `AirfoilModel`, anti-ice via scripts, tailplane stall |
| 15 | Ondas de montanha (FFT linear sobre DEM), rotores, ridge lift; canalização pré-computada por aeroporto; esteira de prédios |
| 16 | Esteira de tráfego IA (Burnham–Hallock + P2P + imagens no solo + transporte) |
| 17 | Hidrologia de pista (água/neve/gelo ao longo do tempo), chuva forte no aero |

### 10.1 Arquitetura C# sugerida (resumo)
```
WingSim.Core
  Random/CounterRng.cs            SplitMix64/Philox + normal; puro, sem estado global
  Numerics/Fft.cs                 (ou MathNet.Numerics) — só para geração offline/fundo
WingSim.Environment
  Atmosphere/AtmosphereColumn.cs  perfil T/Td, hidrostática exata, umidade, DA
  Atmosphere/AtmosphereModel.cs   fachada compatível (QNH, ΔT)
  Weather/IWindSampler.cs         Sample / SampleBatch (Span) — contrato da física
  Weather/WindProfile.cs          camadas + camada limite MO + Ekman
  Weather/Turbulence/*.cs         DrydenTurbulence, TurbulenceIntensity, FrozenTurbulenceField
  Weather/Gusts/*.cs              DiscreteGust, Microburst (OsegueraBowles, Vicroy)
  Weather/Convection/*.cs         Thermals, ConvectiveCell, MountainWave, WakeVortexField (P2)
  Weather/Metar/*.cs              tokenizer, MetarReport, TafTimeline (sem I/O)
  Weather/Grid/WeatherGrid.cs     4D, formato binário próprio
  Weather/WeatherSnapshot.cs      imutável, versionado por simTime
  Weather/WeatherSystem.cs        compõe tudo; implementa IWindSampler e IAtmosphereSampler
WingSim.Physics.Contact
  SurfaceCondition.cs             contaminante, profundidade, RWYCC, textura, T_superfície
WingSim.Aircraft
  FlightModel/StepContext         + WindField, gradiente, rates de rajada
  Aerodynamics/AeroSurface...     _gustBody[] por faixa; contaminação de gelo por faixa (P2)
  Gear/LandingGearComponent       μ(V, p, condição), arrasto de contaminante, aquaplanagem
WingSim.Simulation
  WeatherService                  I/O (HTTP, arquivos), builder em thread de fundo, troca de snapshot
WingSim.Engine
  CloudRenderer                   consome WeatherSnapshot → texturas; nunca escreve na física
```
Regras: Environment não faz rede nem lê GPU; física lê só `WeatherSnapshot` imutável; tudo em SI e
`double` exceto a caixa de turbulência (`Half`/`float`, é perturbação); zero alocação no `PreStep/AddLoads`
(buffers por superfície alocados em `Bind`); componentes vetoriais por SoA quando valer SIMD
(`SampleBatch` trilinear é um bom candidato a `Vector<T>`).

### 10.2 Determinismo e desempenho
- Fonte de aleatoriedade única: `CounterRng(seed, streamId, stepIndex)`; campo congelado gerado de semente
  ⇒ turbulência = f(posição, tempo, semente).
- Snapshot de clima com `simTime` de aplicação; replay grava snapshots/hashes; nunca usar relógio de
  parede na física (regra do projeto).
- Orçamento por passo (estimado): coluna atmosférica O(1); vento médio + MO ~100 ns; Dryden ~200 ns;
  campo espacial ~70 faixas × ~30 ns ≈ 2 µs; microburst/células ~100 ns cada. Total < 5 µs por aeronave
  por passo (≈ 1 ms/s de simulação a 240 Hz) — folgado.
- Trabalho pesado (FFT de turbulência, ondas de montanha, GRIB, METAR) sempre em background com
  resultado publicado em snapshot.

---

## 11. Referências (consolidado)
- MIL-F-8785C — <http://everyspec.com/MIL-SPECS/MIL-SPECS-MIL-F/MIL-F-8785C_5295/>
- Yeager, *Implementation and Testing of Turbulence Models for the F18-HARV*, NASA CR-1998-206937 — <https://ntrs.nasa.gov/citations/19980028448>
- MathWorks Dryden/von Kármán — <https://www.mathworks.com/help/aeroblks/drydenwindturbulencemodelcontinuous.html>, <https://www.mathworks.com/help/aeroblks/vonkarmanwindturbulencemodelcontinuous.html>
- Wikipedia: Dryden <https://en.wikipedia.org/wiki/Dryden_Wind_Turbulence_Model>, von Kármán <https://en.wikipedia.org/wiki/Von_K%C3%A1rm%C3%A1n_wind_turbulence_model>, Continuous gusts <https://en.wikipedia.org/wiki/Continuous_gusts>
- NASA, contribuições ao MIL-STD-1797C — <https://ntrs.nasa.gov/api/citations/20205002350/downloads/NESC-CR-19-01448_NASA-CR-2020-5002350.pdf>
- Turbulência de baixa altitude para aeroelasticidade — <https://arxiv.org/pdf/1908.00372>; vento espaço-temporal — <https://arxiv.org/pdf/1905.09954>
- Mann (1998), *Wind field simulation* — <https://doi.org/10.1016/S0266-8920(97)00036-2>
- Oseguera & Bowles (1988), NASA TM-100632 — <https://ntrs.nasa.gov/citations/19880018674>; Vicroy (1991) — <https://ntrs.nasa.gov/citations/19910011819>
- FAA AC 00-54 — <https://www.faa.gov/documentLibrary/media/Advisory_Circular/AC%2000-54.pdf>; AC 120-50 — <https://rosap.ntl.bts.gov/view/dot/69960>; 14 CFR Part 60 — <https://www.ecfr.gov/current/title-14/chapter-I/subchapter-D/part-60>
- Allen (2006), updraft model — <https://ntrs.nasa.gov/citations/20060004052>
- Holzäpfel P2P — <https://doi.org/10.2514/2.3096>, <https://doi.org/10.2514/1.16798>; Gerz et al. (2002) — <https://doi.org/10.1016/S0376-0421(02)00004-0>
- Smith & Barstad (2004) — <https://doi.org/10.1175/1520-0469(2004)061%3C1377:ALTOOP%3E2.0.CO;2>
- Ellrod & Knapp (1992) — <https://doi.org/10.1175/1520-0434(1992)007%3C0150:AOTAFF%3E2.0.CO;2>; Sharman et al. (2014) — <https://doi.org/10.1175/JAMC-D-13-0329.1>
- WindNinja / Forthofer et al. (2014) — <https://doi.org/10.1071/WF12089>
- Bragg et al. (2005) — <https://doi.org/10.1016/j.paerosci.2005.07.001>; Ratvasky et al. — <https://ntrs.nasa.gov/citations/20090005992>
- Gultepe et al., visibilidade em nevoeiro — <https://link.springer.com/doi/10.1007/978-3-7643-8419-7_4>
- US-1976 — <https://ntrs.nasa.gov/citations/19770009539>; Alduchov & Eskridge (1996) — <https://doi.org/10.1175/1520-0450(1996)035%3C0601:IMFAOS%3E2.0.CO;2>
- 14 CFR 25.109 — <https://www.ecfr.gov/current/title-14/chapter-I/subchapter-C/part-25/subpart-B/subject-group-ECFR14f0e2fcc647a42/section-25.109>; 14 CFR 25 — <https://www.ecfr.gov/current/title-14/chapter-I/subchapter-C/part-25>; CS-25 — <https://www.easa.europa.eu/en/document-library/easy-access-rules/easy-access-rules-large-aeroplanes-cs-25>
- TALPA/RCAM — <https://en.wikipedia.org/wiki/Takeoff_and_Landing_Performance_Assessment>; EASA GRF — <https://www.easa.europa.eu/community/topics/runway-contamination-and-grf>
- AviationWeather Data API — <https://aviationweather.gov/data/api/>; NOMADS — <https://nomads.ncep.noaa.gov/>; GFS na AWS — <https://registry.opendata.aws/noaa-gfs-bdp-pds/>; ECMWF open data — <https://www.ecmwf.int/en/forecasts/datasets/open-data>; ecCodes — <https://confluence.ecmwf.int/display/ECC>
- Monin–Obukhov — <https://en.wikipedia.org/wiki/Monin%E2%80%93Obukhov_similarity_theory>; Stull — <https://doi.org/10.1007/978-94-009-3027-8>
- Nubis (Schneider) — <http://advances.realtimerendering.com/s2015/index.html>
- JSBSim (LGPL-2.1), lido em `references/jsbsim/src/models/atmosphere/` — algoritmos estudados, nenhum código copiado.

**Avisos de verificação:** as equações do Oseguera–Bowles foram reconstruídas e checadas por continuidade
(o PDF da NTRS é escaneado); os coeficientes das aproximações racionais de von Kármán e os μ_B por RWYCC
devem ser conferidos nas fontes primárias (MathWorks, AMC 25.1591/AC 25-32) antes de virar dado de
pacote; a relação σ ≈ 1,12·EDR·L^{1/3} foi derivada aqui (casamento da sub-faixa inercial) e deve ser
validada contra dados de EDR in situ.
