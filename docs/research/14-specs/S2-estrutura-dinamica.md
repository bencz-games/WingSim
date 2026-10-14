# S2 — Estrutura dinâmica: torção → α local, modos da fuselagem, fator de carga por estação, cargas, alívio de carga, *flutter* como limite

Complementa a [S1](S1-estrutura-a320.md) (dados da viga do A320). Nasce do item 1 das revisões externas (pesquisa 13
§32) e das linhas "Torção elástica → α local 🔴" e "Estrutura além da asa" da pesquisa 13 (§1.1, §29.15). Serve ao
737 e ao A320 e a qualquer pacote com `structure.beam`.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Realimentação aeroelástica** pelo contrato já desenhado no código (`IElasticSurface`, `StructureBeamComponent.cs:40-60`): a viga escreve por faixa a incidência elástica Δα = φ·cosΛ − θ·sinΛ, a velocidade de mergulho ẇ e a inclinação θ; as faixas as somam. Só estados integrados voltam (sem laço algébrico) | Perda de eficácia e reversão de aileron, *wash-out* por enflechamento e a divergência emergem; o contrato e a fórmula já foram validados no desenho |
| 2 | Quando a realimentação liga, os **esquemas estáticos** (`ElasticEffectivenessDefinition` da superfície e dos comandos, `AeroSurfaceComponent.cs:39-43, 120-123`) e o amortecimento aerodinâmico próprio da viga (`AeroDampingLiftSlope`) são desligados | Evita contar duas vezes a mesma física |
| 3 | **Fuselagem flexível** como uma segunda viga (vertical e lateral, livre–livre) com os mesmos elementos finitos, carregada pelo trem, pela empenagem e pelas massas; os modos rígidos são removidos da base modal | Vibração na cabine (pesquisa 13 §29.15), sinal físico para a E6 (câmera, movimento) |
| 4 | **Fator de carga em qualquer estação** generaliza `motion.pilot.*`: lista de estações do pacote (cabine, fileiras, *galleys*, cauda), com o corpo rígido + os modos elásticos | Conforto (ISO 2631), forças no *sidestick*/coluna, testes de cargas |
| 5 | **Cargas por estação** (cortante, fletor, torçor) na asa, na fuselagem e na empenagem, monitoradas contra os envelopes limite e último; **alívio ativo de carga** como lógica de pacote (A320: LAF dos primeiros aviões) | Pesquisa 13 §29.15 (25.341 monitorado); a LAF existiu no A320 e foi desativada depois [verificar] |
| 6 | ***Flutter* e divergência nunca simulados**: só **limite de envelope** (VD/MD, a velocidade de divergência calculada pela própria viga como diagnóstico) com aviso e marca de dano | Modelo de *flutter* exige dados não públicos e uma integração que o passo de 240 Hz não resolve com segurança; o limite publicado é o que importa operacionalmente |

Incertezas:
- rigidez em torção (GJ) do A320 [est] na S1: a velocidade de reversão do aileron depende dela e não é pública;
- frequência do 1º modo de flexão da fuselagem do A320 [est ~2,5–4 Hz];
- detalhes da LAF (limiares, superfícies, deflexões) só em material derivado do FCOM [verificar].

## 1. O que existe

- Viga: `src/WingSim.FlightDynamics/Structures/StructureBeamComponent.cs` (modal, carregada pelas forças normais das
  faixas, `:14-34`; contrato `IElasticSurface` planejado `:40-60`; `AeroFeedback` rejeitado na carga `:82-83`),
  `BeamSide.cs` (flexão **e torção**: `TipTwist` `:173`, `BoneTwist` `:188`, `Sample(...)` `:206` com deflexão,
  inclinação, torção e taxa), `BeamFiniteElementModel.cs`, `ModalOscillator.cs` (discretização exata do modo).
- Saídas: `structure.<beam>.<side>.tip_deflection_m`, `.tip_twist_deg`, `.root_moment_nm`, `.root_moment_ratio`,
  `.mode1_hz`, `damage.overstress`, `damage.<beam>.ultimate` (`StructureBeamComponent.cs:150-196`).
- Testes: `B737WingFlexTests`, `A320/A320WingFlexTests` (f1, torção 2,9×f1, deflexão em cruzeiro e no solo, carga
  limite/última, chicote no toque).
- Força específica no olho do piloto: `Auxiliary/AirDataPublisher.cs:63-65` (`motion.pilot.*`).
- Esquemas estáticos de eficácia elástica: `Aerodynamics/AeroSurfaceComponent.cs:39-43, 81-86, 120-123`.

## 2. Modelo

### 2.1 Torção e flexão → escoamento local

- `AeroSurfaceComponent` implementa `IElasticSurface`; a viga preenche no `PreStep` (pelo `Sample`, relativo ao gabarito):
  Δα_i = φ_i·cosΛ − θ_i·sinΛ, ẇ_i, θ_i. As faixas somam Δα à incidência, −ẇ·up à velocidade local e giram up/span por θ.
- O momento de arfagem da faixa sobre c/4 (`StripPitchMoments`, novo) e a carga dos dispositivos (aileron, spoiler,
  flape) entram na torção: é o que produz a **perda de eficácia e a reversão do aileron** (o aileron torce a asa para
  o lado contrário).
- Compensação de torção de gabarito nos pacotes (pesquisa 04 §2.5): a incidência de projeto é a do avião em voo de
  cruzeiro de 1 g; o gabarito = projeto − torção elástica nessa condição.
- Diagnóstico de divergência: a viga calcula q_D (autovalor estático do sistema acoplado) e publica
  `structure.<beam>.divergence_q_pa`; não há modelo de *flutter*.

### 2.2 Fuselagem e empenagem

- `structure.beam` com `"boundary": "free-free"` ao longo do eixo da fuselagem: flexão vertical e lateral, massas
  distribuídas (estrutura, carga paga por estação de `MassModel`, combustível central), cargas do trem (forças dos
  `LandingGearComponent` no ponto da perna), da empenagem (forças das faixas) e dos motores de cauda (quando houver).
- Base modal com os 3–5 primeiros modos elásticos; modos rígidos excluídos (o corpo rígido é o RK4).
- A cauda vê a inclinação elástica da fuselagem como incidência (pequena, mas acopla com o período curto em aviões
  longos) — liga/desliga por pacote.

### 2.3 Estações

- `stations` no pacote: `[{ "id": "cockpit", "position": [...] }, { "id": "row10", ... }, { "id": "tail", ... }]`
  (o olho do piloto continua em `cameras.cockpitEye`).
- Saídas por estação: `motion.station.<id>.nx|ny|nz` (força específica: rígido f_cg + ω̇×r + ω×(ω×r) + aceleração
  elástica dos modos no ponto), `.vib_rms_g` (RMS em banda de 1–80 Hz) e a ponderação de conforto ISO 2631-1 (W_k
  vertical, W_d lateral) como diagnóstico.
- `motion.pilot.*` passa a ser a estação `cockpit` com a mesma fórmula (sem quebrar os nomes atuais).

### 2.4 Cargas e alívio

- Cargas por estação da viga (cortante V, fletor M, torçor T) nas estações de controle do pacote (raiz, quebra,
  pilone, 50 %, 75 % da semienvergadura; fuselagem no trem principal e na cauda), contra o envelope limite e último
  (1,5×); latches `damage.*` por estação (estendem o `damage.overstress`).
- Monitor de rajada 25.341: registra o pico de n_z e de M_raiz em rajadas discretas (B5) para a A7/D.
- **LAF (A320 dos primeiros lotes)** [verificar no FCOM DSC-27]: com aceleração vertical acima de um limiar em relação
  ao voo equilibrado, deflexão simétrica para cima dos ailerons e dos spoilers externos por alguns segundos, reduzindo
  o momento na raiz; script do pacote (A3) lendo `motion.station.*` e os acelerômetros da A4. Opção do pacote
  (`laf: true/false`).

### 2.5 Limites de envelope (*flutter*, divergência)

- VD/MD do TCDS (A320: VD/MD [verificar TCDS A.064]; 737: TCDS); acima de VMO/MMO a A6 avisa; acima de VD/MD o
  `damage.flutter_envelope` arma e o IOS (A8) mostra "fora do envelope estrutural".
- *Whirl flutter* de proprotores: limite de envelope da R1 (tiltrotor), mesma regra.

## 3. Entradas e saídas, dependências, frequência

- **Barramento:** `structure.<beam>.<side>.station.<k>.shear_n|moment_nm|torque_nm`, `structure.fuselage.*`,
  `structure.<beam>.divergence_q_pa`, `motion.station.<id>.*`, `damage.<beam>.<station>`, `damage.flutter_envelope`,
  `fctl.laf_active` (A320).
- **Dependências:** só `FlightDynamics` (+ scripts do pacote para a LAF). Nenhuma aresta nova.
- **Frequência:** modos integrados no passo (exatos para qualquer ω·Δt, `ModalOscillator`), realimentação por
  estados do início do passo; estações publicadas no passo; cargas por estação a 60 Hz.

## 4. Limites de validade

- Viga de Euler–Bernoulli com torção de Saint-Venant; sem empenamento, sem modos de painel.
- Teoria de faixas quase estacionária para a realimentação (a parte não estacionária é a B5: Wagner/Küssner).
- Fora do envelope VD/MD o modelo é declarado inválido (A8), não "voa diferente".

## 5. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `UniformWingDivergenceMatchesTheory` | `tests/WingSim.Tests/Structures/AeroelasticTests.cs` | asa reta uniforme de teste: q_D = π²·GJ/(4·e·c·C_Lα·l²) (Bisplinghoff, Ashley & Halfman 1955; Hodges & Pierce 2011) ±5 % |
| `AileronReversalSpeedFromTheTypicalSection` | idem | asa de teste com aileron: eficácia de rolamento cai com q e zera na velocidade de reversão analítica da seção típica ±10 % |
| `SweptWingWashesOutUnderLoad` | idem | asa enflechada: carga desloca para dentro (Δα negativo na ponta) pelo termo −θ·sinΛ; C_Lα da asa elástica < rígida |
| `FeedbackReplacesTheStaticSchedules` | idem | com `aeroFeedback`, os esquemas `ElasticEffectiveness` são rejeitados na carga (ou ignorados com aviso) e o resultado em q de referência fica a ±10 % do esquema calibrado anterior |
| `B737/A320 handling tests stay green` | suites existentes | `B737HandlingQualityTests`, `A320HandlingQualityTests`, `B737FlightTests` dentro dos critérios com a realimentação ligada |
| `FuselageFirstModeAndCockpitVibration` | `Structures/FuselageTests.cs` | 1º modo vertical da fuselagem do A320 em 2,5–4 Hz [est]; toque firme: vibração na estação `cockpit` com essa frequência dominante; corrida em pista rugosa: RMS crescente com a velocidade |
| `StationLoadFactorMatchesRigidPlusElastic` | idem | estação na cauda em arfagem pura: n = n_cg + q̇·x/g (rígido) a 1e-9 com modos desligados |
| `StationLoadsInsideEnvelope` | `Structures/LoadsTests.cs` | manobra de 2,5 g: momentos por estação abaixo do limite; 3,75 g (1,5×) quebra (`damage.*`), como a raiz hoje |
| `LafReducesRootBendingInAGust` | `A320/A320LoadAlleviationTests.cs` | rajada 1 − cos de 25.341: momento na raiz com LAF menor que sem LAF [est 10–20 %]; sem efeito em manobra lenta |
| `BeyondVdFlagsTheStructuralEnvelope` | idem | VD + 5 kt: `damage.flutter_envelope` = 1 e o indicador de envelope da A8 |

## 6. Prioridade, custo, arquivos

- **Prioridade:** P1 para a realimentação de torção (completa a física da asa já existente); P2 fuselagem e estações;
  P3 LAF.
- **Esforço:** realimentação ~4 dias; fuselagem ~4 dias; estações ~2 dias; cargas ~2 dias; LAF ~2 dias; testes ~3 dias.
- **CPU:** realimentação < 3 µs/passo (80 faixas); fuselagem com 5 modos < 2 µs/passo.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/Structures/StructureBeamComponent.cs`, `BeamSide.cs`, `StructureBeamDefinition.cs` | `IElasticSurface`, `boundary: free-free`, estações de carga, q_D |
| `src/WingSim.FlightDynamics/Aerodynamics/AeroSurfaceComponent.cs` | `IElasticSurface` (incidência, mergulho, inclinação, momentos por faixa) |
| `src/WingSim.FlightDynamics/Auxiliary/AirDataPublisher.cs` | estações (`motion.station.*`) |
| pacotes | `stations`, viga da fuselagem, `aeroFeedback: true`, compensação de gabarito; A320 `Laf.cs` |
| documentos | `docs/AEROELASTICITY.md`, CODEMAP (Structures), README do FlightDynamics, doc 10 §3.6 (acoplamento), pesquisa 13 §1.1/§29.15 |
