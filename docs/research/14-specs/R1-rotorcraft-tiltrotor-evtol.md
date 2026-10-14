# R1 — Asas rotativas: helicóptero, tiltrotor e eVTOL

**Decisão do dono (2026-10-14):** asas rotativas são desejadas (antes registradas como fora de escopo na pesquisa 13
§32). Helicópteros, tiltrotores e eVTOL entram no plano; o dono fornecerá modelos livres para teste.

Princípio comum (`CLAUDE.md`): **um tipo novo de veículo é um tipo novo de `FlightComponent` no `ComponentRegistry`**,
nunca um avião embutido no código. Tudo o que já existe é reaproveitado:
- `TurboshaftComponent` (ciclo de Brayton, governador; T56) para os motores de helicóptero;
- o código de BEMT da hélice e a esteira sobre as faixas;
- o vetor h giroscópico no integrador (`IForceModel.InternalAngularMomentumBody`);
- os componentes de trem e de contato;
- os blocos do `Sdk/Control` para SAS/AFCS;
- o importador da A2 (helicópteros do FlightGear com sistemas em JSBSim).

O documento tem três partes: **H** (helicóptero), **T** (tiltrotor) e **V** (eVTOL), mais o mundo, os modelos e as
fases com aceite.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Componente **`propulsion.rotor`**: rotor de elementos de pá com **inflow dinâmico de Pitt–Peters** (3 estados; Peters–He opcional), batimento com excentricidade de articulação (quase estático primeiro, depois dinâmico em coordenadas multipá), avanço-recuo só para a análise de ressonância de solo | É o nível dos simuladores de engenharia (GenHel, FLIGHTLAB básico); roda em tempo real e captura sustentação translacional, *inflow roll*, estol da pá recuante e Mach da pá avançante |
| 2 | O **modelo de complexidade mínima de Heffley & Mnich** (NASA CR-177476, 1988) entra **primeiro**, como passo de validação e referência dentro dos testes | Modelo público, completo, com dados de vários helicópteros; dá uma régua independente antes do rotor de elementos de pá |
| 3 | O **FGRotor do JSBSim** é só referência de leitura (LGPL; o exemplo `aircraft/ah1s` de `references/jsbsim`) e de comparação de resultados | Regra do `CLAUDE.md`: estudar e citar, não copiar |
| 4 | Estados do rotor (Ω, inflow, batimento) integrados **dentro do componente** com subpassos no `PreStep`, cargas mantidas nos estágios do RK4 (como o trem), e o teste de convergência da A0 (240/480/960 Hz) estendido ao rotor | O contrato `IForceModel` integra só o corpo rígido; os modos do rotor (1/rev, 4–9 Hz) pedem subpasso |
| 5 | **Motores de turbina livre** (gerador de gás + turbina de potência acoplada ao rotor) como variante do `TurboshaftComponent` (hoje eixo único, de velocidade constante); pistão (R22) pelo `PistonComponent` com governador de rotação | Reaproveita o ciclo de Brayton e a lógica de partida, panes e combustível |
| 6 | eVTOL com **motores elétricos** (`propulsion.electric_motor`, referência `FGElectric`/`FGBrushLessDCMotor` do JSBSim), **bateria** por circuito equivalente (`power.battery`) e **alocação de controle** em script/bloco do `Sdk` | Os mesmos rotores/hélices do componente 1 com outra fonte de potência |

Incertezas:
- dados públicos de série temporal de helicópteros são poucos e espalhados (AGARD, NASA); o aceite das fases usa
  primeiro valores de desempenho e de trimagem;
- a fronteira do VRS e o comportamento dentro dela são empíricos (Johnson 2005);
- os modelos livres de rotorcraft do FlightGear são quase todos YASim (sem sistemas JSBSim para importar)
  [verificar cada um, §M].

---

## Parte H — Helicóptero

### H.1 O que existe

- `src/WingSim.FlightDynamics/Executive/ComponentRegistry.cs:18-26` (tipos atuais: `aero.surface`, `aero.body`,
  `propulsion.turbofan|propeller|turboshaft|piston`, `gear.strut`, `contact.points`, `structure.beam`).
- `Propulsion/TurboshaftComponent.cs:25-37` (núcleo de eixo único do T56: Brayton unidimensional, TIT pela manete,
  governador), `PropellerComponent.cs:29` (BEMT de quatro quadrantes `PropellerPerformance.cs:37`, governador, beta,
  embandeiramento, fator P azimutal, giroscópico, `ISlipstreamSource`), `PropellerSlipstream.cs`/`ActuatorDiscWake`.
- Integrador com h: `Physics/RigidBody/RigidBodyIntegrator.cs` (`I ω̇ = M − ω × (Iω + h)`).
- Trem e contatos: `GroundReactions/LandingGearComponent.cs`, `ContactPointsComponent.cs`.
- Blocos de controle: `Sdk/Control` (PID, filtros, atuadores, sensores, cinemática).
- JSBSim: `references/jsbsim/src/models/propulsion/FGRotor.h:76-116` (`inflowlag`, razões de *inflow*),
  `aircraft/ah1s/Engines/ah1s_rotor.xml`, `ah1s_tail_rotor.xml`, `engine/s64_rotor.xml`.

### H.2 Rotor principal (`propulsion.rotor`)

- **Geometria (pacote):** número de pás, raio, corda e torção por estação, perfil (polares do `AirfoilModel` com Mach),
  excentricidade da articulação e, número de Lock γ, momento de inércia da pá, rigidez de batimento (rotores
  sem articulação/*hingeless* como o Bo105 por articulação equivalente), sentido de rotação, inclinação do mastro,
  posição do cubo.
- **Aerodinâmica:** elementos de pá (10–20 por pá) em N_ψ azimutes (12–24, "pás virtuais" igualmente espaçadas) a cada
  avaliação; velocidade local = rotação + avanço + *inflow* + batimento + movimento do corpo + vento amostrado (B5);
  sustentação e arrasto das polares (estol e compressibilidade incluídos) → força e momento no cubo.
- ***Inflow* dinâmico (Pitt–Peters 1981):** estados λ₀, λ₁c, λ₁s com a matriz de massa aparente e a de ganho em
  função do ângulo de esteira χ; Peters–He (estados harmônicos superiores) como opção.
- **Batimento:** fase 1 quase estático de primeiro harmônico (β₀, β₁c, β₁s em forma fechada com e e γ); fase 2
  dinâmico em coordenadas multipá (com β_d para 4+ pás), subpassos.
- **Avanço-recuo:** não simulado no tempo; a **ressonância de solo** é uma verificação de estabilidade de
  Coleman & Feingold (NACA Report 1351, 1958) com a rigidez e o amortecimento do trem (§H.8).
- **Controles:** prato oscilante: coletivo θ₀ e cíclicos θ₁c, θ₁s com ângulo de fase e o mixer do pacote (configurações
  tandem e coaxial: coletivo e cíclico diferenciais).
- **Velocidade do rotor:** I_R·dΩ/dt = Q_motor·η − Q_aero − Q_rotor_cauda·n − Q_acessórios (o mesmo eixo da transmissão,
  §H.6).

### H.3 Rotor de cauda, fenestron e NOTAR

- Rotor de cauda: o mesmo componente em escala menor (Bailey simplificado), com δ₃, bloqueio da deriva (*fin blockage*)
  e a esteira do rotor principal amostrada pelas pás virtuais (B5).
- **Perda de eficácia do rotor de cauda (LTE)** emerge: vento relativo de ~285–315° (rotor principal anti-horário) leva o
  vórtice do disco principal ao rotor de cauda; ~210–330° põe o rotor de cauda em VRS; estabilidade de cata-vento da
  deriva (FAA AC 90-95, *Unanticipated right yaw in helicopters*).
- **Fenestron:** rotor carenado (empuxo do duto ~50 % em pairado [est]); **NOTAR:** sustentação por controle de
  circulação na cauda (efeito Coandă) + jato direto rotativo [paramétrico].

### H.4 Regimes aerodinâmicos

| Regime | Como emerge / modelo | Teste |
|---|---|---|
| Sustentação translacional | queda do *inflow* com a razão de avanço + o *inflow* longitudinal (λ₁c) → rolagem por *inflow* (*transverse flow effect*) | potência × velocidade com o "balde" em 15–25 kt e a rolagem característica |
| **VRS** | fora do alcance da teoria de momento: aumento empírico do *inflow* e flutuação de empuxo na região de Johnson (NASA/TP-2005-213477, *Model for vortex ring state influence on rotorcraft flight dynamics*); fronteira de Wolkovitch (1972) como comparação | fronteira de razão de descida × velocidade (§Fases 2) |
| Estol da pá recuante | α dos elementos em ψ ≈ 270° além do estol da polar → vibração e rolagem/arfagem | razão de avanço alta: limite de velocidade coerente com o VNE do pacote |
| Mach da pá avançante | compressibilidade da polar na ponta em ψ ≈ 90° | potência e vibração crescendo acima do Mach de divergência |
| Autorrotação | Ω pela equação de torque com a roda livre aberta; entrada, regime estável e *flare* (energia do rotor) | razão de descida estável e RPM (§Fases 2) |

### H.5 Solo, fuselagem e empenagem

- **Efeito solo:** Cheeseman & Bennett (1955), T_IGE/T_OGE = 1/(1 − (R/4z)²), com a correção pela velocidade
  (fator (μ/λ)²); Hayden (1976) para a potência; o chão inclinado e o mar (nível pela onda) usam a altura local.
- **Fuselagem e empenagem na esteira:** a esteira do rotor (velocidade induzida com o ângulo de esteira) é um campo
  local amostrado pelas faixas do estabilizador e da deriva e pelos corpos: *download* da fuselagem em pairado
  (3–8 % [est]), arfagem para cima na transição quando a esteira passa pelo estabilizador (o UH-60 tem estabilizador
  móvel por isso).

### H.6 Transmissão, governador e motor

- Transmissão: relações e inércias (rotor principal, rotor de cauda, acessórios), limite de torque do mastro (TQ %),
  **roda livre** (*sprag*) que desacopla quando o motor fica para trás.
- Governador de NR (FADEC ou mecânico): mantém Ω a 100 % pelo comando do gerador de gás; antecipação pelo coletivo.
- **Turbina livre**: gerador de gás (N_g) pelo ciclo de Brayton existente; turbina de potência (N_p) acoplada à
  transmissão; partida e panes (A1) reaproveitadas.
- Pistão com correlador manete–coletivo e governador (R22).

### H.7 AFCS

- SAS (amortecimento de taxas), retenção de atitude, de rumo, de altitude e de velocidade, modos acoplados; blocos do
  `Sdk/Control`, scripts do pacote; atuadores em série e em paralelo (*trim actuators*).
- Critérios do **ADS-33E-PRF** (US Army, 2000): largura de banda e atraso de fase, *attitude quickness*, acoplamentos;
  níveis 1/2/3.

### H.8 Trem: esquis e rodas

- **Esqui**: tipo de contato novo (`gear.skid`): contato de linha (dois pontos por esqui com a rigidez e o amortecimento
  dos tubos transversais), atrito de deslizamento por superfície (grama, concreto, neve), deslizamento lateral no pouso
  com corrida.
- Rodas: `gear.strut` existente.
- Ressonância de solo: verificação de estabilidade (Coleman) na carga do pacote e no IOS ao pousar (amortecedores de
  avanço-recuo × trem); pane de amortecedor → instável (cenário).

### H.9 Visual

- *Downwash* no chão: o campo da esteira perto do solo vira jato de parede radial (A9) → poeira (*brownout*), *spray* de
  água, grama e árvores deflexionadas; render depois do Vulkan; o mesmo campo empurra objetos leves (A9/T1).

### H.10 Dados de validação

| Fonte | Conteúdo | Licença |
|---|---|---|
| Heffley & Mnich, *Minimum-complexity helicopter simulation math model*, NASA CR-177476 (1988) | modelo e dados de vários helicópteros | domínio público |
| Howlett, *UH-60A Black Hawk engineering simulation program*, NASA CR-166309 (1981); Ballin, NASA TM-88360 (1987, validação do GenHel) | modelo GenHel e comparação com ensaio | domínio público |
| AGARD-AR-280, *Rotorcraft System Identification* (1991) | dados de ensaio e modelos identificados do Bo105 (DLR), AH-64, SH-2 | público (NATO/AGARD) [verificar redistribuição] |
| Padfield, *Helicopter Flight Dynamics* (3ª ed., 2018); Johnson, *Rotorcraft Aeromechanics* (2013) | teoria, dados do Bo105/Puma/Lynx | livros (citação) |
| ADS-33E-PRF | critérios de qualidades de voo | domínio público (EUA) |
| FAA *Helicopter Flying Handbook*, FAA-H-8083-21B | desempenho, autorrotação, VRS, LTE, diagrama H-V | domínio público |
| JSBSim `aircraft/ah1s` | comparação | LGPL-2.1 |

---

## Parte T — Tiltrotor

- **Proprotores** com o mesmo `propulsion.rotor` (cubo gimbalado/rígido no plano), operando como rotor (pairado),
  em conversão e como hélice (avião), com a teoria de elementos de pá válida em *inflow* axial alto.
- **Atuador de inclinação das naceles** (taxa e limites do pacote, XV-15 ~ 7,5°/s [verificar]) e o **corredor de
  conversão** (velocidade × ângulo da nacele, limites inferior pela sustentação da asa e superior pela estrutura/potência),
  publicado no pacote e monitorado (A8).
- **Download da asa em pairado** (~10–14 % do empuxo no XV-15 [verificar]) e o *fountain flow* sobre a fuselagem;
  aerodinâmica de interação rotor–asa pelas faixas que amostram a esteira (B5).
- **Whirl flutter** só como **limite de envelope** (como o *flutter* na S2).
- Controles: em pairado, cíclico e coletivo diferenciais dos rotores; em avião, superfícies; a mistura pelo ângulo da
  nacele (script do pacote).
- **Validação:** XV-15 (Ferguson, *A mathematical model for real time flight simulation of a generic tilt-rotor
  aircraft*, NASA CR-166536 [verificar número], o GTRSIM; Maisel et al., *The History of the XV-15 Tilt Rotor Research
  Aircraft*, NASA SP-2000-4517; relatórios de ensaio da NASA Ames); V-22 público onde houver (NAVAIR, artigos).

---

## Parte V — eVTOL (multicóptero, *lift+cruise*, asa basculante/empuxo vetorado)

### V.1 Propulsão elétrica distribuída

- `propulsion.electric_motor`: motor sem escovas com K_v, K_t, resistência, corrente máxima do ESC, tensão do barramento,
  perdas (cobre I²R, ferro ∝ ω, atrito) e **modelo térmico** (enrolamento e carcaça, primeira ordem cada) com
  *derating* acima de um limite; referências `FGElectric.cpp` e `FGBrushLessDCMotor.cpp` do JSBSim (só leitura).
- Hélices/rotores pelo `propulsion.propeller` (BEMT) ou `propulsion.rotor` (cíclico, se houver).

### V.2 Bateria (`power.battery`)

- Circuito equivalente de Thévenin: OCV(SOC, T) + R₀(SOC, T) + 1–2 ramos RC; tensão sob carga (*sag*), SOC por
  contagem de carga, temperatura (massa térmica, I²R), limites de corrente e de tensão mínima.
- **Reserva**: energia mínima de pouso do pacote; avisos (requisitos de reserva conforme as regras de VTOL da EASA,
  *Special Condition VTOL* / MOC [verificar]).
- Dados de célula: conjuntos públicos (NASA Prognostics Center *battery data set*, domínio público) e artigos com
  parâmetros de células 18650/21700 [est por tipo].

### V.3 Alocação de controle

- Mistura de comandos (forças e momentos desejados → empuxo/torque de cada motor e superfícies) por mínimos quadrados
  ponderados com saturação (Härkegård 2002, *Efficient active set algorithms for solving constrained least squares
  problems in aircraft control allocation*), bloco `ControlAllocator` no `Sdk/Control`.
- **Motor inoperante**: realocação; hexa/octo seguem controláveis, quadricóptero perde o controle de guinada
  (teste); a pane vem da A1.

### V.4 Transição

- *Lift+cruise*: sustentação da asa cresce com a velocidade, rotores de sustentação reduzidos e parados (perda de
  sustentação e arrasto dos rotores parados).
- Asa basculante/empuxo vetorado: programação do ângulo da asa × velocidade; estol da asa durante a transição pela
  separação por faixa (risco real).

### V.5 Validação

- Veículos conceituais do **NASA RVLT** (Silva, Johnson et al., *VTOL Urban Air Mobility Concept Vehicles for
  Technology Development*, AIAA 2018-3847): quadricóptero, *side-by-side*, *lift+cruise*, asa basculante, com modelos
  OpenVSP e dados de dimensionamento do NDARC (públicos) — peso, carga de disco, potência em pairado e em cruzeiro.
- Números públicos de fabricantes onde houver (só como ordem de grandeza).

---

## Mundo: helipontos

- Heliportos e helipontos do OSM (`aeroway=heliport`, `aeroway=helipad`, inclusive em telhados: `building` com helipad
  e `height`/`roof:height`), e do OurAirports (`type=heliport`) no pipeline de aeroportos (`World/Airports`):
  geometria, marcação H (ICAO Anexo 14 Vol. II), luzes (TLOF/FATO), biruta.
- Contato no telhado: o `IGroundProvider` responde a altura do prédio no heliponto (superfície plana do TLOF).
- Vertiportos (FAA EB 105A; EASA PTS-VPT-DSN) depois.

## Modelos (§M): candidatos livres

Regra: só GPL-compatível ou CC-BY (nunca NC); `CREDITS.md` obrigatório; a arte de origem fica em `assets/` (não
versionado); conversão pelos pipelines `tools/blender/fgconvert` (geometria e animações) e `tools/fgimport` (sistemas
JSBSim, quando houver).

| Modelo | Origem | FDM no FG | Licença | Observação |
|---|---|---|---|---|
| Bo105 | FlightGear FGAddon (atualizado pela FGUK) | YASim [verificar] | GPL-2.0 [verificar] | ótimo alvo: dados do Bo105 (DLR/AGARD) públicos |
| EC135 | FGAddon | YASim [verificar] | GPL [verificar] | — |
| EC130 B4 | FGAddon ("sistemas mais detalhados") | [verificar] | GPL [verificar] | sistemas para a A2 se forem JSBSim |
| Alouette III (SA316) | FGAddon | YASim | GPL [verificar] | — |
| UH-60 | FGUK | YASim [verificar] | GPL [verificar] | combina com o GenHel (validação) |
| R22, S-76C, AS350, UH-1, CH-47 | FGAddon | [verificar] | [verificar] | pistão (R22), tandem (CH-47) |
| V-22 | FGAddon | YASim [verificar] | [verificar] | tiltrotor |
| AH-1S | JSBSim (`references/jsbsim/aircraft/ah1s`) | JSBSim (FGRotor) | LGPL-2.1 | só FDM (sem arte); comparação |

Lista a conferir com o dono antes de qualquer conversão; os modelos que ele trouxer entram na mesma tabela.

## Entradas e saídas, dependências, frequência

- **Barramento:** `controls.collective`, `controls.cyclic_lon|lat`, `controls.pedals`, `controls.nacelle_deg` (tiltrotor),
  `rotor.<id>.rpm_pct`, `.thrust_n`, `.torque_nm`, `.inflow`, `.flap_*_deg`, `.vrs` (indicador), `drivetrain.mast_torque_pct`,
  `engines.N.ng_pct|np_pct|tot_c`, `battery.*` (SOC, tensão, corrente, temperatura), `motor.N.*` (eVTOL), `afcs.*`.
- **Dependências:** `FlightDynamics` (componentes novos), `Sdk/Control` (alocação, AFCS), `World` (helipontos),
  `Packages` (esquemas). Nenhuma aresta nova.
- **Frequência:** rotor com subpassos (≥ 8 por passo de 240 Hz para o batimento dinâmico [medir]); bateria e térmica a
  60 Hz.
- **Custo [est, medir]:** rotor principal 16 azimutes × 15 elementos ≈ 240 avaliações de polar por subpasso; com 4
  subpassos a 240 Hz ≈ 230 mil/s ≈ 25–50 µs/passo; rotor de cauda ~¼ disso; eVTOL de 8 rotores BEMT ~30 µs/passo.

## Fases e aceite

| Fase | Conteúdo | Aceite |
|---|---|---|
| 1. Pairado e voo à frente (helicóptero) | Heffley–Mnich nos testes; `propulsion.rotor` com Pitt–Peters e batimento quase estático; transmissão, governador, turbina livre; efeito solo; Bo105 ou UH-60 | modelo de referência de Heffley–Mnich reproduzido (1e-6 contra a implementação do relatório); potência em pairado × peso dentro e fora do efeito solo ±10 % do publicado (POH/HFH ou GenHel); trimagem (coletivo, cíclicos, arfagem, rolamento) × velocidade de 0 a VNE ±10 % (ou ±1°) dos dados do GenHel/Bo105; razão IGE/OGE = Cheeseman–Bennett ±3 %; convergência 240/480/960 Hz ≤ 1 % |
| 2. Autorrotação e VRS | roda livre, energia do rotor, VRS de Johnson, estol da pá recuante | fronteira de VRS (razão de descida × velocidade) dentro de ±10 % da de Johnson (NASA/TP-2005-213477); razão de descida em autorrotação estável e NR ±10 % dos valores publicados para o tipo (manual/HFH); queda de NR depois de pane de motor coerente com o tempo de reação do diagrama H-V; *flare* até o toque com velocidade vertical abaixo do limite do trem |
| 3. AFCS | SAS e modos | ADS-33E-PRF: largura de banda e atraso de fase em arfagem e rolamento no nível 1 com SAS, nível 2/3 sem (tendência do tipo); retenção de atitude ±1° em turbulência leve |
| 4. Tiltrotor | proprotores, naceles, corredor, *download*, *whirl flutter* como limite | XV-15: potência em pairado com *download* ±10 % do GTRSIM; corredor de conversão do pacote respeitado (A8 avisa fora); desempenho em modo avião ±10 % |
| 5. eVTOL | motores elétricos, bateria, alocação, transição | curva de descarga contra o conjunto de dados de célula (tensão RMS ≤ 3 %); quadricóptero do NASA RVLT: potência em pairado ±10 % do NDARC; motor inoperante: hexa controlável, quadri perde guinada; transição *lift+cruise* sem perda de altitude além do esperado |

Testes em `tests/WingSim.Tests/Rotorcraft/` (`HeffleyMnichTests`, `RotorTrimTests`, `GroundEffectTests`,
`AutorotationTests`, `VortexRingStateTests`, `AdsHandlingTests`, `TiltrotorTests`, `EvtolTests`, `BatteryTests`,
`ControlAllocationTests`, `GroundResonanceCheckTests`, `RotorAllocatesNothing`).

## Prioridade, esforço, arquivos

- **Prioridade:** P3 depois das frentes do avião principal; fase 1 pode começar quando houver modelo livre para testar.
- **Esforço [est]:** fase 1 ~4 semanas; fase 2 ~2; fase 3 ~2; fase 4 ~3; fase 5 ~3; helipontos ~1.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/Propulsion/Rotor/` (novo) | `RotorComponent` (`propulsion.rotor`), `PittPetersInflow`, `BladeFlapping`, `Swashplate`, `VortexRingState`, `RotorGroundEffect`, `RotorWake` |
| `src/WingSim.FlightDynamics/Propulsion/` | `Drivetrain` (transmissão, roda livre, governador), variante de turbina livre no `TurboshaftComponent`, `ElectricMotorComponent` |
| `src/WingSim.FlightDynamics/Power/` (novo) | `BatteryComponent` |
| `src/WingSim.FlightDynamics/GroundReactions/` | `SkidComponent` (`gear.skid`), verificação de ressonância de solo |
| `src/WingSim.Sdk/Control/` | `ControlAllocator` |
| `src/WingSim.World/Airports/` | helipontos e heliportos (OSM, OurAirports) |
| pacotes | um pacote de helicóptero, depois tiltrotor e eVTOL (`data/aircraft/<id>`) |
| documentos | CODEMAP (rotorcraft), READMEs, `AIRCRAFT_PACKAGES.md` (componentes novos), `CREDITS.md`, pesquisa 10 (FGRotor, FGElectric na matriz) |
