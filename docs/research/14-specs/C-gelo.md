# C — Gelo e contaminação aerodinâmica: condições, acréscimo, efeito por faixa, sensores, motores, proteção, solo e degelo

Bloco C da [pesquisa 13 §6 e §30.2](../13-requisitos-simulador-completo.md): hoje tudo 🔴. Depende da [B1](B1-campo-4d.md)
(LWC, temperatura, `CLWMR`/`ICMR` do GFS), da A2/A3 (anti-gelo por sangria e elétrico) e da [A4](A4-sensores-e-instrumentos.md)
(sondas). Incorpora o item 6 das revisões externas (pesquisa 13 §32): **contaminação além do gelo** — chuva forte,
insetos, sujeira e erosão do bordo de ataque, arrasto de neve molhada e lama na corrida, e o efeito aerodinâmico do
fluido de degelo na rotação.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | As **condições** (LWC, MVD, temperatura, fração líquida, cristais) saem do **mesmo campo de nuvens e precipitação** que o render desenha, limitadas pelos envelopes da 14 CFR 25 Ap. C (gotículas), Ap. O (SLD: FZDZ/FZRA) e Part 33 Ap. D (cristais) | Mesma origem; os envelopes são a referência de certificação e evitam valores irreais |
| 2 | **Acréscimo por faixa** do bordo de ataque: eficiência de coleta de Langmuir–Blodgett pelo parâmetro de inércia modificado, fração de congelamento de Messinger pelo balanço de energia no ponto de estagnação, tipo rime/glaze/misto, altura e forma do gelo como poucos parâmetros por faixa (k/c, tipo, extensão) | Modelo de engenharia, barato, com a física certa das tendências (temperatura, velocidade, MVD, corda); o LEWICE (2D, painel + Messinger) é a referência de validação, não um código a embutir |
| 3 | **Efeito aerodinâmico por faixa** como incrementos ΔC_L,max, Δα_stall, ΔC_D, ΔC_m em função de k/c e do tipo de gelo, por tabelas do pacote derivadas de Bragg, Broeren & Blumenthal (2005) e de dados da NASA; aplicados na polar da faixa (`AirfoilModel`) | É a forma em que a literatura publica o efeito; a assimetria entre asas e o estol de cauda emergem por faixa |
| 4 | Proteção (anti-gelo térmico, *boots*, aquecimento de sondas e para-brisa) como **componentes com balanço de calor** e custo de sangria/energia nos grafos da A2/A3 | O gelo de retorno (*runback*) atrás da área protegida e o custo em N1/EGT emergem |
| 5 | **Solo:** geada pela temperatura da superfície (B2) e do combustível frio (F1), neve e lama acumulando; degelo com fluidos tipo I–IV e **tempos de *holdover*** das tabelas da FAA/Transport Canada do ano, carregadas como dados versionados | O erro operacional real (decolar fora do *holdover*) só existe se o tempo correr e o contaminante acumular |
| 6 | **Contaminação além do gelo** pelo mesmo caminho (incrementos por faixa ou por componente): chuva forte (dados de túnel da NASA), rugosidade de insetos/sujeira/erosão como degradação progressiva parametrizada pela idade/estado da célula, arrasto de deslocamento e de impacto de jato de contaminante na corrida (AMC 25.1591) e o fluido de degelo na rotação (SAE AS5900) | Fecha o item 6 das revisões externas sem um modelo novo por fenômeno |

Incertezas:
- os incrementos aerodinâmicos dependem muito da forma do gelo; um modelo de poucos parâmetros erra a forma do chifre
  de glaze; o aceite é por faixas publicadas, não por forma;
- tabelas de *holdover* mudam a cada inverno; os valores entram como dados com a edição citada;
- não há dados públicos do A320 gelado; validação por perfis genéricos e pelo programa de cauda gelada da NASA.

## 1. O que existe

- LWC das nuvens: `src/WingSim.Environment/Weather/CloudLayers.cs:416-425` (`LiquidWaterContent` pela extinção e o
  raio efetivo por gênero), gêneros `:11-30`, `IsConvective` `:347`.
- Temperatura, nível de congelamento, tipo de precipitação: `AtmosphereColumn`, `AtmosphericMedium` (FZRA/FZDZ lidos do
  METAR e desenhados), `MetarParser`.
- Polares por faixa: `FlightDynamics/Aerodynamics/AirfoilModel.cs` (C_L,max, Goman–Khrabrov `:69, 118`),
  `AeroSurfaceComponent.cs` (faixas, dispositivos).
- Anti-gelo do motor: hoje só seleciona a marcha lenta de aproximação (`TurbofanDefinition.cs:196`, `AntiIceVar`).
- Pista contaminada: `GroundSample.Rwycc`/`ContaminantDepth`, `LandingGearComponent` + `SurfaceFriction` (RCAM,
  AC 25-32), aquaplanagem de Horne (`TyreModel`, `BrakeModel`) — falta o **arrasto** de deslocamento e de spray.
- Pistão com aquecimento de carburador: `PistonComponent`/`PistonDefinition` (R-4360).
- Sensores com panes (`Sdk/Control/Sensor.cs`) e a cadeia da A4.

## 2. Condições

| Fonte | Grandezas | Envelope |
|---|---|---|
| Nuvens estratiformes (St, Sc, As, Ns) | LWC do campo (limitado), MVD 15–40 µm por gênero e temperatura, fração líquida f_L(T) | Ap. C, máximo contínuo: até 22 000 ft, 0 a −30 °C, MED 15–40 µm, extensão padrão 17,4 NM (fig. 1–3; LWC das figuras [transcrever]) |
| Nuvens convectivas (Cu, TCu, Cb) | LWC do campo/célula B4 (limitado), MVD 15–50 µm | Ap. C, máximo intermitente: extensão padrão 2,6 NM (fig. 4–6), LWC até ≈ 2,9 g/m³ em 15 µm [das figuras] |
| Garoa e chuva congelantes | do METAR/B1/B4 (FZDZ/FZRA), distribuição de gotas | Ap. O: FZDZ até 22 000 ft, extensão vertical máx. 12 000 ft; FZRA até 12 000 ft, 7 000 ft de extensão; fator de extensão S = 1,266 − 0,213·log₁₀(H) (texto do Ap. O, Parte I(c)) |
| Cristais de gelo (núcleos e bigornas de Cb, B4) | TWC, MMD 50–200 µm | Part 33 Ap. D: TWC pela ascensão adiabática de ar a 90 % de UR escalada por 0,65 para 17,4 NM; parte líquida ≤ 1,0 g/m³ (0 a −20 °C, ≤ 50 NM), ≤ 0,5 (indefinida), 0 abaixo de −20 °C (tab. 1) |

- Fração líquida: f_L(T) de 1 a 0 °C caindo a ~0 em −40 °C (estatística de Korolev et al. 2003, *QJRMS* 129) com os
  campos `CLWMR`/`ICMR` do GFS quando a B1 estiver ativa.
- Textos lidos em 2026-10-14: https://www.law.cornell.edu/cfr/text/14/appendix-C_to_part_25,
  https://www.law.cornell.edu/cfr/text/14/appendix-O_to_part_25, https://www.law.cornell.edu/cfr/text/14/appendix-D_to_part_33.
  As figuras do Ap. C e do Ap. O são imagens: os valores entram como tabelas versionadas digitadas das figuras do eCFR,
  com a figura citada.

## 3. Acréscimo

Por faixa (bordo de ataque com raio r_LE e corda c), a cada 0,5 s [est]:
- Parâmetro de inércia K = ρ_w·d²·V/(18·μ·c) (d = MVD) e o modificado K₀ = 1/8 + (λ/λ_Stokes)·(K − 1/8) (Langmuir &
  Blodgett 1946, *A mathematical investigation of water droplet trajectories*, AAF TR 5418; a correção λ/λ_Stokes pelo
  número de Reynolds da gota).
- Eficiência de coleta total E ≈ 1,40·(K₀ − 1/8)^0,84 / (1 + 1,40·(K₀ − 1/8)^0,84) (ajuste de Langmuir–Blodgett) e
  local β₀ no ponto de estagnação; extensão de impacto pelo mesmo K₀.
- Fluxo de água ṁ = E·LWC·V por área frontal.
- **Fração de congelamento** de Messinger (1953, *J. Aero. Sci.* 20): balanço no ponto de estagnação entre calor
  convectivo (h pela correlação de cilindro, rugosidade do gelo), evaporação/sublimação, aquecimento cinético
  (recuperação), calor sensível da água e calor latente: n = 1 → *rime* (opaco, forma aerodinâmica), n < 1 → *glaze*
  (escorre, chifres), intermediário → misto.
- Taxa de crescimento da espessura no estagnação: ḣ = n·ṁ·β₀/ρ_gelo (ρ_rime ≈ 880, ρ_glaze ≈ 917 kg/m³); chifre de glaze
  como extensão em ângulo pela fração que escorre [paramétrico, est].
- **Desprendimento**: gelo com espessura acima de um limite e forças aerodinâmicas/flexão da asa (S1) pode soltar por
  pedaços [est]; *boots* quebram o gelo por ciclo.
- Para cada faixa ficam: altura k (m), tipo, extensão s/c, rugosidade. Superfícies protegidas recebem o resultado do
  balanço do sistema (§6).

## 4. Efeito aerodinâmico

- Classes de Bragg, Broeren & Blumenthal (2005, *Prog. Aerosp. Sci.* 41:323–362): rugosidade, chifre (*horn*), gelo de
  corrente (*streamwise*), crista de envergadura (*spanwise ridge*, a do SLD e do *runback*).
- Incrementos por faixa em função de k/c e da classe (tabelas do pacote [est a partir das curvas publicadas]):
  - ΔC_L,max: rugosidade k/c ~ 10⁻⁴–10⁻³ no bordo → −20 a −40 % (Lynch & Khodadoust 2001, *Prog. Aerosp. Sci.* 37,
    fig. de ΔC_L,max × k/c); chifre → até −40 a −60 %; crista de envergadura atrás da área protegida → até −50 % e
    estol abrupto;
  - Δα_stall: −2 a −10°;
  - ΔC_D (perfil): +50 % a várias vezes em α moderado;
  - ΔC_m pela mudança de distribuição de carga.
- Aplicação: a polar da faixa (`AirfoilModel`) recebe os incrementos como modificadores de C_L,max e α_stall e um
  ΔC_D(α); a separação de Goman–Khrabrov usa o novo α de estol (estol antecipado com histerese).
- **Assimetria** (uma asa protegida e a outra não, desprendimento desigual): emerge por faixa.
- **Estol de cauda** (ICTS): gelo na empenagem horizontal com flapes baixados e empuxo alto → perda de força de cauda
  e arfagem para baixo (programa de cauda gelada NASA/FAA, Ratvasky et al., NASA/TM-2000-209908 [verificar número]).
- O *shaker*/proteção de α **não** corrige o gelo por padrão (efeito real nos aviões sem lógica de gelo); o pacote
  pode declarar a lógica de α reduzido com anti-gelo ligado (A320: α prot/α max com gelo [verificar]).

## 5. Sensores, motores e pistão

- **Sondas** (A4): pitot, estática, palheta de α e TAT recebem o acréscimo do ponto onde estão com o aquecimento da
  A3; cristais de gelo bloqueiam o pitot mesmo aquecido quando TWC excede a capacidade (AF447).
- **Motor a jato:** acréscimo de cristais no compressor de baixa pressão quando TAT ≈ 0 °C e TWC alto (Mason, Strapp &
  Chow 2006, AIAA 2006-206): perda de eficiência do núcleo → *rollback* de N1 com a manete fixa, EGT, possível
  apagamento; gelo no *spinner* e no fan → vibração e desprendimento. Hooks no `TurbofanComponent` (`ingestion`, A1 §3.3)
  por uma entrada contínua `ice.engine.N.core_accretion`.
- **Carburador (pistão):** risco pela carta de temperatura × ponto de orvalho (UK CAA, *Safety Sense Leaflet 14*;
  FAA SAIB CE-09-35); gelo reduz a área do venturi → MAP e potência caem; o aquecimento existente derrete a uma taxa
  pelo calor disponível.

## 6. Proteção e custo

| Sistema | Modelo | Custo |
|---|---|---|
| Anti-gelo térmico de asa (A320: slats 3–5) e de entrada de motor | calor q = ṁ_sangria·c_p·(T_sangria − T_superfície)·η sobre a área protegida; regimes evaporativo / *running wet*; se *running wet*, a água escorre e congela atrás → crista | sangria no grafo pneumático (A3 §4.3) → N1 limite e EGT |
| Degelo pneumático (*boots*, turboélices) | ciclos; gelo residual e entre ciclos [est] | ar do motor |
| Aquecimento elétrico de sondas, para-brisa, *drain mast* | potência por consumidor; falha → acréscimo | carga elétrica (A3 §4.2) |
| Detector de gelo (onde houver) | sonda vibratória: frequência cai com a massa | — |

## 7. Solo: geada, neve, degelo e *holdover*

- **Geada** na superfície da asa: temperatura da pele = combustível frio do tanque (F1: *cold soak*) e radiação para o
  céu (B2), abaixo de 0 °C e do ponto de orvalho → camada de geada crescendo; rugosidade k/c ~ 10⁻⁴ → ΔC_L,max −20 a
  −30 % (Lynch & Khodadoust 2001).
- **Neve e lama** acumulando pela precipitação do campo (taxa e densidade da neve) sobre o avião estacionado.
- **Degelo** (T1: caminhões): remoção com fluido tipo I (aquecido, diluído) e anti-gelo II/III/IV (espessado), com o
  **tempo de *holdover*** pela tabela da edição vigente (tipo de fluido, concentração, OAT, tipo e intensidade de
  precipitação): FAA, *FAA-Approved Deicing Program Updates* (aviso anual N 8900 e as *Holdover Time Guidelines*),
  Transport Canada TP 14052 e as tabelas do mesmo ano; SAE AMS1424 (tipo I) e AMS1428 (II, III, IV).
  Depois do *holdover*, o contaminante volta a acumular pela taxa da precipitação.
- **Fluido na rotação**: o fluido escoa da asa na corrida; o resíduo dá ΔC_L,max de poucos por cento e aumenta o
  arrasto (o ensaio de aceitação aerodinâmica SAE AS5900 mede a espessura de deslocamento da camada limite) [est
  2–8 %, conferir no AS5900 e na literatura do APS Aviation/Transport Canada].

## 8. Contaminação além do gelo

| Fenômeno | Modelo | Referência |
|---|---|---|
| Chuva forte | LWC de chuva pela taxa (Marshall–Palmer: LWC ≈ 0,072·R^0,88 g/m³, R em mm/h); ΔC_L,max e ΔC_D por faixa em função do LWC por tabela de túnel; efeito pequeno (poucos %) nas taxas reais, grande nos extremos | Bezos, Dunham, Gentry & Melson, *Wind tunnel aerodynamic characteristics of a transport-type airfoil in a simulated heavy rain environment*, NASA TP-3184 (1992) |
| Insetos, sujeira, erosão | rugosidade no bordo como k/c pequeno (ΔC_D de perfil e, se grande, ΔC_L,max) mais ΔC_D0 de deterioração da célula por idade/estado (parâmetro do IOS `aircraft.condition`) | Lynch & Khodadoust 2001; deterioração de desempenho em material público dos fabricantes [est 1–3 % de arrasto] |
| Lama, neve molhada, água na corrida | arrasto de deslocamento por pneu D = ½·ρ_c·V²·C_D·A (A = largura × profundidade imersa) + arrasto de impacto do spray no trem e na fuselagem, até a velocidade de aquaplanagem | CS-25 AMC 25.1591 (*Supplementary performance information for runway surface conditions*) [transcrever coeficientes]; a profundidade já chega por `GroundSample.ContaminantDepth` |
| Fluido de degelo na rotação | §7 | SAE AS5900 |

## 9. Visual (ganchos para o render, depois do Vulkan)

- Por faixa: espessura e tipo do gelo no bordo de ataque (textura/deslocamento no shader do `Model`), geada na
  superfície, fluido (brilho e cor por tipo: I laranja, IV verde).
- Para-brisa: gelo e embaçamento pela temperatura do vidro e o aquecimento (A3).
- O mesmo dado no barramento (`ice.<surface>.k_mm`, `ice.windshield`), lido pela animação (`animations.json`
  `material`).

## 10. Entradas e saídas, dependências, frequência

- **Barramento:** `ice.<surface>.<strip_group>.k_mm`, `.type`, `ice.probe.<id>`, `ice.engine.N.*`, `ice.carb`,
  `ice.windshield`, `ice.detector`; `weather.lwc_gm3`, `weather.mvd_um`, `weather.icing_severity` (trace/light/moderate/severe
  pela taxa de acréscimo, AIM 7-1-21 [verificar]); `ground.holdover_remaining_s`, `ground.contamination`; panes
  `failures.antiice.*`, `failures.probe.<id>.heat`.
- **Dependências:** `Environment` (condições, utilitários de acréscimo), `FlightDynamics` (estado de gelo por faixa,
  incrementos, proteção), A2/A3 (sangria, elétrico), A4 (sondas), B1/B2/B4 (campo, superfície, células), F1 (combustível
  frio), T1 (caminhões de degelo). Nenhuma aresta nova.
- **Frequência:** acréscimo a 2 Hz (o gelo cresce em minutos); efeito aerodinâmico no passo (os incrementos são
  constantes entre atualizações); solo a cada 10 s.

## 11. Dados e licenças

| Fonte | Licença | Uso |
|---|---|---|
| 14 CFR 25 Ap. C/O, 33 Ap. D | domínio público | envelopes |
| NASA (LEWICE: Wright & Rutkowski, NASA/CR-1999-208690; Wright, NASA/CR-2005-213561; impacto de gotas: Papadakis et al., NASA/TM-2002-211700; cauda gelada; NASA TP-3184) | domínio público | validação |
| Bragg, Broeren & Blumenthal 2005; Lynch & Khodadoust 2001; Mason et al. 2006 | artigos | curvas de referência (valores citados) |
| FAA *Holdover Time Guidelines*, Transport Canada TP 14052 | públicos (FAA domínio público; TC: conferir termos) | tabelas de *holdover* |
| CS-25 AMC 25.1591 (EASA) | público | arrasto de contaminante |
| SAE AMS1424/1428, AS5900 | **não livres** | citados |

## 12. Limites de validade

- Gelo 2D por faixa, sem forma tridimensional (*scallops* de asa enflechada).
- Incrementos de túnel aplicados à polar da faixa: a interação com a separação 3D da asa é aproximada.
- *Runback* e cristas de SLD paramétricos.

## 13. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `ConditionsStayInsideAppendixC` | `tests/WingSim.Tests/Icing/IcingConditionsTests.cs` | para cada gênero e temperatura, LWC e MVD dentro do envelope digitado das figuras do Ap. C; Ap. O e Part 33 Ap. D idem |
| `CollectionEfficiencyMatchesPublishedData` | `Icing/AccretionTests.cs` | β₀ e extensão de impacto num NACA 0012 (casos de Papadakis et al.) dentro de ±15 % |
| `RimeAndGlazeByTemperature` | idem | mesma LWC/V/MVD: −20 °C → n = 1 (rime); −3 °C → n < 1 (glaze), na fronteira de Messinger ±1 °C |
| `IceThicknessMatchesLewiceCases` | idem | 6 casos de validação do LEWICE (IRT, rime e glaze): espessura máxima no estagnação e massa dentro de ±25 % do experimento |
| `IcedWingStallsEarlier` | `Icing/IcedAeroTests.cs` | k/c = 5·10⁻⁴ no bordo: ΔC_L,max do avião e Δα_stall dentro das faixas de Bragg et al.; V_S sobe pelo valor coerente com ΔC_L,max (±5 %) |
| `AsymmetricIceRolls` | idem | anti-gelo de uma asa falho: rolamento em direção à asa gelada perto do estol, momento pelo ΔC_L das faixas |
| `IcedTailplaneStallWithFlaps` | idem | gelo na empenagem, flapes de pouso, empuxo alto e empurrão na coluna: perda de força de cauda e arfagem para baixo como o relatório da NASA (tendência e ordem de grandeza) |
| `AntiIceBleedCostsN1AndEgt` | `A320/A320IcingTests.cs` | anti-gelo de asa + motores: ΔN1 de limite e ΔEGT nas faixas do FCOM PER [verificar] (mesmo teste da A3) |
| `RunningWetMakesARidge` | idem | calor insuficiente (falha parcial): crista atrás da área protegida e ΔC_L,max de crista |
| `IceCrystalRollback` | `Icing/EngineIcingTests.cs` | TWC de Ap. D com TAT ≈ 0 °C por 2 min: N1 cai com a manete fixa (tendência dos eventos de Mason et al.) e recupera fora da nuvem |
| `CarburettorIceRiskChart` | `Icing/EngineIcingTests.cs` | pontos da carta (T, T_d): gelo no lado "sério em qualquer potência" e nenhum fora; potência cai e volta com aquecimento |
| `HoldoverTimesFromTheTable` | `Icing/GroundDeicingTests.cs` | tipo IV 100 %, −3 °C, neve leve: *holdover* = célula da tabela versionada; depois dele, a contaminação volta a crescer |
| `FrostFromColdSoakedFuel` | idem | avião estacionado com combustível a −10 °C (F1), ar a +5 °C e úmido: geada na região dos tanques, não fora |
| `SlushDisplacementDrag` | `Icing/ContaminantDragTests.cs` | 13 mm de lama: arrasto por pneu = fórmula da AMC 25.1591 ±5 %; corrida de decolagem mais longa coerente |
| `HeavyRainDegradation` | idem | LWC de túnel do NASA TP-3184: ΔC_L,max e ΔC_D da faixa = tabela ±10 %; com 50 mm/h, efeito < 2 % |
| `IcingAllocatesNothing` | `AllocationAssert` | 0 B por passo |

## 14. Prioridade, custo, arquivos

- **Prioridade:** P2, depois da A2/A3 (anti-gelo) e da B1 (LWC, T); a parte de solo depois da B2/F1 e da T1.
- **Esforço:** condições ~3 dias; acréscimo ~5 dias; efeito aerodinâmico ~4 dias; sensores e motores ~4 dias;
  proteção ~4 dias; solo e *holdover* ~4 dias; contaminação além do gelo ~3 dias; validação ~5 dias.
- **CPU:** acréscimo de ~80 faixas a 2 Hz ≈ 20 µs/s; incrementos no passo < 2 µs.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Weather/Icing/` (novo) | `IcingConditions` (envelopes Ap. C/O/D), `CollectionEfficiency`, `MessingerBalance` |
| `src/WingSim.FlightDynamics/Aerodynamics/` | `IceState` por faixa, incrementos na polar (`AirfoilModel`), tabelas do pacote |
| `src/WingSim.FlightDynamics/Systems/` (A3) | `ThermalAntiIce`, `DeiceBoots`, `ProbeHeat` |
| `src/WingSim.FlightDynamics/Propulsion/TurbofanComponent.cs`, `PistonComponent.cs` | acréscimo de cristais, gelo de carburador |
| `src/WingSim.FlightDynamics/GroundReactions/LandingGearComponent.cs` | arrasto de deslocamento e de spray |
| `src/WingSim.Simulation/` | contaminação no solo, *holdover*, degelo (com a T1) |
| `data/icing/` (novo) | envelopes digitados, tabelas de *holdover* da edição, tabelas de incremento genéricas |
| pacotes | `icing` no `flight_model.json` (áreas protegidas, sondas, incrementos) |
| documentos | CODEMAP, READMEs, `CREDITS.md`, doc 10 §3.6 (gelo), pesquisa 13 §6 |
