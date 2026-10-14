# A8 — Envelope estendido, UPRT e estol completo: dados de α alto, indicador de envelope validado, política de extrapolação, *buffet* e *coffin corner*

Frente nova, do item 4 das revisões externas (pesquisa 13 §32) e da linha "Estol dinâmico e recuperação 🟡" da pesquisa 13
§1.1. A regra de 2016 da FAA (14 CFR 60, emenda 60-4, FR 2016-05860) exige que um FSTD usado para treinamento de
estol completo e de recuperação de atitudes anormais (UPRT) tenha modelo de estol avaliado além do ângulo de estol e
**avise o instrutor quando o voo sai do envelope validado**. O WingSim não é um FSTD certificado, mas a regra é a
régua certa contra a **transferência negativa** (um simulador que voa "bonito" fora dos dados ensina errado).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Todo dado tabelado (polares, C_L,max(M), incrementos, motores, trem) declara a **faixa de validade** e a **política de extrapolação** (física de placa plana, mantém o último valor, linear limitada, proibido) | Nada fora da faixa sem saber; o indicador do §3 precisa da faixa de cada fonte |
| 2 | Um **indicador de envelope** no FDM: a cada passo, o estado (α, β, Mach, taxas, n_z, configuração) é comparado com a união das faixas válidas de todos os componentes ativos; resultado em `fdm.envelope.*` (validado / extrapolado por física / sem dado) e no IOS | É o *instructor feedback* que a regra de 2016 pede; também aparece no relatório da D |
| 3 | O modelo de α alto (20–40°, β grande) das asas enflechadas é calibrado contra dados públicos da **NASA GTM** (modelo de transporte genérico, túnel até α e β altos) e literatura de α alto; o resultado é marcado "fora da validação do tipo" | Não há dados públicos de α alto de A320/737; o GTM é o conjunto aberto de referência para transportes enflechados em *upset* |
| 4 | *Buffet* de Mach, *coffin corner* e *Mach tuck* validados contra os gráficos de margem de *buffet* do FCOM (1,3 g) e a tendência de C_m(M) | Linha do doc 10 §3.6 (P2) e da pesquisa 13 §1.1 |
| 5 | As características de estol exigidas para treinamento de estol completo (degradação da estabilidade lateral-direcional, *roll-off*, *buffet*, perda de eficácia dos comandos, arfagem) entram como **testes de tendência e magnitude** (CT&M) com o envelope de α do pacote | A regra pede essas características; os dados do fabricante são proprietários |

Incertezas:
- os dados do GTM vêm com o *GTM DesignSim* sob a NASA Open Source Agreement (NOSA), **incompatível com GPL para
  código**: usamos só os números publicados em relatórios e artigos (fatos), não o código nem os arquivos do pacote
  [verificar se os dados de túnel estão publicados fora do pacote NOSA];
- a forma exata do *instructor feedback* na Part 60 (Anexo 7 ao Ap. A da emenda 60-4) deve ser transcrita do texto
  [verificar seções].

## 1. O que existe

- Polar com pós-estol de placa plana: `src/WingSim.FlightDynamics/Aerodynamics/AirfoilModel.cs:71` (C_N a 90°),
  `:283` (escoamento separado), C_L,max(M) `:19-22`, *Mach tuck* `:37-44`, limite compressível `:125`
  (`MaxCompressibleMach = 0.88`); separação de Goman–Khrabrov com histerese.
- Estol validado: `B737FlightTests.StallSpeed`, `A320FlightTests.StallSpeedsPerConf` (VS1g ±2 %, aviso CS 25.207).
- `AeroProbe` (túnel numérico: coeficientes e derivadas por condição congelada).
- Turbulência e rajadas para *upset* (B5), estrutura e limites (S2).

## 2. Política de extrapolação

| Classe de dado | Faixa típica de validade | Fora dela |
|---|---|---|
| Polar 2D (`AirfoilModel`) | α de −10° a α_stall + 10° com dado | placa plana: C_N = C_N90·sin α, C_L = C_N cos α, C_D = C_N sin α + C_D0 (Hoerner, *Fluid-Dynamic Lift/Drag*) — "extrapolado por física" |
| C_L,max(M), *Mach tuck* | M ≤ 0,82–0,85 (dado) | mantém o último valor até `MaxCompressibleMach`; acima, "sem dado" |
| Incrementos de dispositivos, gelo (C) | as faixas da fonte | mantém o último valor, "extrapolado" |
| Deck de motor (turbofan/turboshaft) | envelope do motor (altitude, Mach, temperatura) | ciclo físico continua; fora do mapa do compressor, "sem dado" |
| Trem, pneu | velocidades e cargas do TSO/AC | continua por física; acima de limites, dano |
| Estrutura (S2) | até VD/MD e cargas últimas | dano / "fora do envelope estrutural" |

- Cada tabela do pacote ganha `"valid": { "alpha": [-10, 25], "mach": [0, 0.82] }` (e afins) e `"extrapolate":
  "flatPlate" | "hold" | "linearClamped" | "forbid"`; a carga do pacote valida a combinação.
- `forbid` lança na carga se a tabela for consultada fora (útil nos testes).

## 3. Indicador de envelope

- `EnvelopeMonitor` no `FlightDynamicsModel.EndStep`: junta as faixas declaradas pelos componentes ativos
  (`IEnvelopeAware.Report(in StepContext)`), as faixas globais do pacote (o **envelope de dados de validação**:
  α, β, Mach, CAS, altitude, n_z, taxas, configuração) e publica:
  - `fdm.envelope.status`: 0 validado, 1 extrapolado por física, 2 sem dado;
  - `fdm.envelope.reason` (máscara: α, β, Mach, taxa, configuração, motor, estrutura);
  - `fdm.envelope.time_outside_s`.
- IOS (A1 §5 / E3): mostra o estado, as grandezas e o histórico (o *instructor feedback*: atitude, α, β, n_z,
  velocidades contra os limites da aeronave e a posição dos comandos [verificar a lista exata no Anexo 7]).
- A7 grava; a D usa para recusar "aprovado" fora do envelope.

## 4. Modelo de α alto e *upset*

- Calibração de α 20–40° e |β| até 20–30° contra o GTM (Foster, Cunningham et al.: AIAA 2005-5933 *Dynamics modeling and
  simulation of large transport airplanes in upset conditions*; Shah 2008, NASA; tendências de C_L, C_m, C_l, C_n com α e β,
  amortecimentos de rolamento que trocam de sinal após o estol) [números dos relatórios publicados].
- Assimetria de estol (*roll-off*): a separação por faixa (Goman–Khrabrov) com pequena assimetria geométrica e de
  incidência já produz; a calibração fixa a magnitude contra o GTM.
- Características para estol completo (Part 60, Anexo 7 [verificar]): degradação da estabilidade estática e dinâmica
  lateral-direcional, degradação da resposta de comando (rolamento, guinada), *buffet* (S2/E6), arfagem/*pitch-up*,
  perda de altitude na recuperação.
- *Spin* e α > 40° ➖ para transportes (fora do envelope de treinamento).

## 5. *Buffet* de Mach, *coffin corner* e *Mach tuck*

- Início do *buffet*: C_L de início de *buffet* × Mach do pacote (dado), calibrado para que a margem de 1,3 g caia na
  altitude do gráfico do FCOM para o peso (737 MAX e A320 [verificar a fonte de cada gráfico]); intensidade do *buffet*
  pela separação induzida por choque (para a E6).
- *Coffin corner*: altitude onde as fronteiras de 1 g de baixa e alta velocidade se encontram, para o peso e o CG.
- *Mach tuck*: C_m(M) a C_L constante (`AirfoilModel.MachTuck`), tendência de nariz para baixo além do Mach crítico;
  no 737, Mach trim compensa (A3 antiga/737), no A320 a lei normal.

## 6. Entradas e saídas, dependências, frequência

- **Barramento:** `fdm.envelope.*`; `aero.buffet_margin_g` (margem até o *buffet* no estado atual), `aero.buffet_intensity`.
- **Dependências:** `FlightDynamics` (monitor, componentes), `Packages` (faixas e políticas no esquema), `Game/Menus`
  (IOS). Nenhuma aresta nova.
- **Frequência:** monitor no passo (comparações de faixa: barato); histórico a 1 Hz.

## 7. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `EveryTableDeclaresItsValidity` | `tests/WingSim.Tests/Envelope/ExtrapolationPolicyTests.cs` | todos os pacotes: toda tabela com `valid` e `extrapolate`; carga falha sem elas (com período de transição: aviso) |
| `FlatPlateBeyondTheData` | idem | α = 60° numa faixa: C_N = C_N90·sin 60° ±1e-9 e `fdm.envelope.status` = 1 |
| `ForbiddenExtrapolationThrows` | idem | tabela com `forbid` consultada fora → exceção com o nome da tabela |
| `EnvelopeIndicatorDuringAFullStall` | `Envelope/EnvelopeMonitorTests.cs` | estol completo do A320 em lei direta: status 0 até α_stall + margem de dado, 1 depois, 2 acima do α máximo de calibração; tempo fora acumulado |
| `HighAlphaTrendsMatchGtm` | `Envelope/HighAlphaTests.cs` | modelo genérico de transporte enflechado do pacote de teste: C_L(α), C_m(α), C_lp e C_nβ entre 20° e 40° com as tendências e sinais dos relatórios do GTM (magnitudes ±25 %) |
| `FullStallCharacteristics` | `A320/A320StallTests.cs`, `B737StallTests.cs` | em lei direta (A320) e no 737: *buffet* antes do estol, *roll-off* ≤ 20° sem comando [est], perda de altitude na recuperação padrão dentro de uma faixa plausível (CT&M) |
| `BuffetMarginMatchesTheChart` | `Envelope/BuffetTests.cs` | margem de 1,3 g em FL350–FL410 para dois pesos: altitude ±1 000 ft do gráfico (doc 10 §3.6) |
| `CoffinCornerAltitude` | idem | altitude do *coffin corner* para o peso = interseção das curvas do gráfico ±1 000 ft |
| `MachTuckTrend` | idem | 737 com Mach trim desligado: C_m de nariz para baixo crescente acima de M_crit; com ele, compensado |

## 8. Prioridade, custo, arquivos

- **Prioridade:** P1 para a política e o indicador (barato e protege tudo o resto); P2 para a calibração de α alto e
  o *buffet*.
- **Esforço:** política e esquema ~3 dias; monitor e IOS ~3 dias (+ menu depois do Vulkan); α alto ~5 dias; *buffet*/
  *coffin corner* ~3 dias; testes ~3 dias.
- **CPU:** monitor < 1 µs/passo.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/Executive/` | `EnvelopeMonitor`, `IEnvelopeAware` |
| `src/WingSim.FlightDynamics/Aerodynamics/AirfoilModel.cs` e demais componentes | faixas e políticas declaradas |
| `src/WingSim.Core/Mathematics/LookupTable1D.cs` (e as 2D/3D do doc 10 §3.6) | validade e política na tabela |
| `src/WingSim.Packages` | esquema `valid`/`extrapolate`; envelope de dados do pacote |
| `src/WingSim.Game/Menus` | página do IOS com o envelope (depois do Vulkan) |
| documentos | CODEMAP, `AIRCRAFT_PACKAGES.md`, doc 10 §3.6 (*buffet*), pesquisa 13 §1.1 |

## 9. Referências

- FAA, *Flight Simulation Training Device Qualification Standards for Extended Envelope and Adverse Weather Event
  Training Tasks*, final rule, 81 FR 18178 (30/03/2016), FR Doc. 2016-05860 (https://www.govinfo.gov/content/pkg/FR-2016-03-30/html/2016-05860.htm),
  Anexo 7 ao Ap. A da Part 60 [verificar a numeração]; EASA CS-FSTD(A) Issue 2, AMC9/AMC10 FSTD(A).300 (estol e
  recuperação, já citados na tabela da D).
- Foster, J. V. et al., AIAA 2005-5933; Shah, G. H., "Aerodynamic effects and modeling of damage to transport aircraft",
  AIAA 2008-6203; Cunningham, K. et al., NASA GTM [verificar referências exatas de dados].
- Hoerner, S. F., *Fluid-Dynamic Drag* (1965) e *Fluid-Dynamic Lift* (1985).
