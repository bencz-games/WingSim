# Pacotes de aeronave

O núcleo do simulador **não conhece nenhuma aeronave**. Cada veículo (jato, monomotor, caça,
helicóptero, balão, planador) é um **pacote** autocontido, com dados, modelo 3D e scripts. Uma
aeronave nova não deve exigir mudar o código do simulador. No máximo, um tipo novo de *componente*
físico, como "rotor" ou "envelope de gás", que a partir daí serve para qualquer pacote.

## Referência: como os simuladores comerciais fazem

| Simulador | Física | Lógica / sistemas | Animação |
|-----------|--------|-------------------|----------|
| MSFS 2020/2024 | `flight_model.cfg`, `engines.cfg` (tabelas e coeficientes) | XML "ModelBehaviors", JS/HTML (painéis), WASM C++ | clips glTF dirigidos por SimVars (0–100%) |
| X-Plane | `.acf` (geometria e blade element, gerado pelo Plane Maker) | plugins C/C++/Lua lendo e escrevendo *datarefs* | `.obj` com animações ligadas a datarefs |
| JSBSim / FlightGear | XML de componentes (aero, propulsão, FCS) | sistemas em XML, Nasal | XML ligado à *property tree* |

O ponto em comum é um **barramento de variáveis** (SimVars, datarefs, property tree) que desacopla a
física, os sistemas, a animação, os instrumentos e o som. O WingSim adota o mesmo princípio.

## Estrutura de um pacote

```
data/aircraft/b737-max8/
├── package.json          manifesto: id, nome, categoria, fabricante, arquivos de entrada, partidas, cabine, câmeras, HUD (seção 8), dimensões publicadas (seção 10)
├── thumbnail.png         (opcional) miniatura 16:9 da tela de seleção
├── model/model.glb       malha com nós nomeados, armature (asa flexível) e clips de animação
├── model/model.json      (alternativa) modelo em partes: glbs por parte, variantes de motor, cabine (seção 15)
├── cockpit.json          (opcional) a cabine de comando: controles, anunciadores por light ID, telas (seção 15.3)
├── model/materials.json  (opcional) texturas soltas e ajustes de material sobre o glb (seção 6)
├── flight_model.json     componentes físicos: massa, superfícies aero, motores, trem, estrutura
├── variables.json        variáveis próprias do pacote (além das padrão)
├── animations.json       ligação nó/clip ← expressão de variáveis
├── lights.json           (opcional) luzes externas: posição, cor, candelas, distribuição, flash (seção 7)
├── performance.json      (opcional) dados de desempenho de decolagem do "AFM" (seção 11)
├── failures.json         (opcional) catálogo de panes para o instrutor (IOS), cenários e testes (seção 12)
├── systems/*.json        (opcional) grafos de sistemas importados do JSBSim/FlightGear e a sua interface (seção 14)
├── import/               (opcional) mapa de propriedades do FlightGear para o importador (seção 14.4)
├── scripts/*.cs          sistemas: flaps, hidráulica, elétrica, FBW, autopiloto…
├── sounds/*.json         (opcional) som: fontes físicas, gravações (FLAC), avisos; importados do FlightGear em sounds/fg/ (seção 17)
├── panels/  liveries/
└── CREDITS.md
```

## 1. Barramento de variáveis (`VariableBus`)

- Variáveis tipadas, com unidade e nome hierárquico: `controls.flaps.lever`, `surfaces.aileron.L.deg`,
  `engines[0].n1_pct`, `gear.nose.compression_m`.
- Os nomes são resolvidos para um **handle inteiro** uma única vez, na carga. Em runtime, ler ou
  escrever é um acesso a array (SoA de `double`), sem dicionário nem alocação.
- Cada variável tem um **dono** (componente ou script); os demais só leem. Isso torna o fluxo de
  dados explícito e permite paralelizar no futuro.
- Ferramenta de debug: inspetor ao vivo de variáveis (equivalente ao DataRefTool do X-Plane).

## 2. Componentes físicos (data-driven)

`flight_model.json` lista componentes. Cada `type` é registrado no `ComponentRegistry`:

| `type`                | Uso                                                        |
|-----------------------|------------------------------------------------------------|
| `aero.surface`        | asa, empenagem ou winglet por faixas, com superfícies de controle |
| `aero.body`           | fuselagem e naceles (arrasto cruzado, momento de Munk)     |
| `propulsion.turbofan` | N1/N2, tração vs Mach/altitude, EGT, consumo, reversor     |
| `propulsion.propeller` | hélice: mapas BEMT, governador, beta/reverso, embandeiramento, P-factor, esteira (seção 9) |
| `propulsion.turboshaft` | turboélice de eixo único (T56): ciclo Brayton calibrado, TIT, partida, NTS, autofeather |
| `propulsion.piston`   | motor a pistão sobrealimentado (R-4360): MAP, compressor de 2 velocidades, turbo, mistura, aquecimento do carburador |
| `gear.strut`          | trem de pouso: amortecedor, pneus, freios, direção, retração |
| `contact.points`      | pontos de colisão da célula (cauda, naceles, pontas de asa) e o relatório de toque |
| `structure.beam`      | asa flexível (modos de flexão e torção → bones)            |
| `sensor.pitot_static` | sondas de pitot (recuperação angular, dreno, linha) e fontes estáticas (erro de posição, linha); entupimentos (seção 2.3) |
| `sensor.aoa_vane`     | palheta de α no escoamento local (upwash, derrapagem por lado), dinâmica de 2ª ordem ∝ √q̄ |
| `sensor.tat_probe`    | sonda de TAT (fator de recuperação, constante de tempo) |
| `sensor.inertial_unit` | unidade inercial *strapdown* (erros de nível de navegação, alinhamento, NAV/ATT) |
| `sensor.radio_altimeter` | radioaltímetro FMCW: o retorno mais próximo dentro do feixe sobre o chão do `IGroundProvider` |
| `sensor.standby_compass` | bússola de reserva de carta pendular (erros de curva e de aceleração emergem) |
| `sensor.magnetometer` | magnetômetro de três eixos (ferro duro e mole) |
| `sensor.nav_receiver` | receptor VOR/ILS/DME ou ADF sobre o ambiente de rádio do mundo |

Esses dezessete tipos são os registrados hoje (`ComponentRegistry` do FDM). Massa, CG e tanques não são componentes: ficam
no bloco `mass` do `flight_model.json` (`MassModel`). Tipos planejados, ainda **não implementados**:
`propulsion.turbojet` (pós-combustor), `rotor` (helicóptero), `buoyancy.envelope` (balões e dirigíveis), `float`
(flutuadores) e `aero.coefficients` (incrementos por tabela); ver `docs/research/10-jsbsim-parity.md`. O formato dos
demais arquivos do pacote (manifesto, variáveis, animações, luzes, desempenho) é lido pelo projeto `WingSim.Packages`.

Os componentes **leem e escrevem variáveis**. Um aileron, por exemplo, lê
`surfaces.aileron.L.deg` (escrita pelo sistema de comandos) e publica `aero.wing.L.lift_n`.

### 2.1 `propulsion.turbofan`: reversor e tração *flat-rated* (opcionais)

**Reversor:** sem `reverserVar` (ou com o valor vazio) o motor não tem reversor; `engines.N.reverser_pct`
fica em 0. Pacotes que usavam uma alavanca "fantasma" com `reverserEfficiency: 0` continuam funcionando.

Sem o bloco `rating`, o motor usa o modelo antigo: manete toda à frente = `maxN1`, e a tração cai com a
densidade (`σ^densityExponent`). Um dia quente custa tração imediatamente, o que **não** é o que um turbofan
moderno faz. Os pacotes antigos continuam funcionando sem mudança.

Com `"rating": { … }` (todos os campos são opcionais; `"rating": {}` já liga o modelo), o motor passa a ser
descrito em **parâmetros corrigidos** e a FADEC/EEC calcula o N1 como na aeronave real:

- tração = `ratedThrust` · δ · f(N1c/`thrustCorrectedN1`) · (1 − `machLinear`·M + `machQuadratic`·M² − `machCubic`·M³),
  f(n) = n^k + `idleThrustTerm`·n·(1 − n), k = `thrustExponent` + `thrustExponentMach`·M², com N1c = N1/√θ_t2 e
  θ_t2 calculado com a temperatura virtual (a umidade reduz um pouco o N1 corrigido e a tração).
  `thrustCorrectedN1` (padrão 100) é o N1c em que o motor dá `ratedThrust` estático ao nível do mar: um fan cujo
  *rating* de decolagem fica abaixo de 100 % (CFM56-5B4: 89,2 %) declara o seu, e o N1 da cabine é o do motor.
  `thrustExponentMach` faz a tração líquida crescer mais depressa com o N1 em cruzeiro (tração bruta menos o arrasto
  de admissão: ≈ 5 % por % de N1 em M0,78 contra ≈ 3 % parado);
- manete toda à frente = tração de decolagem plena para as condições. O N1 corrigido de cada *rating* é
  constante até o *corner point* ISA + `flatRatedIsaDeviation` (tração "plana"); acima dele a tração cai
  `hotDayThrustLapse` por kelvin (limite de EGT). O N1 corrigido sobe `correctedN1PerKft` % por 1 000 ft de
  altitude-pressão (isso define o lapso de decolagem com δ) e é limitado a `maxCorrectedN1`; o N1 físico é
  limitado a `maxN1` (a *red line* do TCDS);
- `takeoffCorrectedN1`, `continuousCorrectedN1` e `climbCorrectedN1` são os N1 corrigidos dos *ratings* TO,
  CON (MCT) e CLB ao nível do mar; com `thrustCorrectedN1` em TO, `ratedThrust` é a tração estática certificada;
  `takeoffCorrectedN1Altitude`, `continuousCorrectedN1Altitude` e `climbCorrectedN1Altitude` (`[[ft, %], …]`,
  opcionais) trocam a subida linear de um *rating* pela tabela da FADEC por altitude-pressão (A320: a TOGA da
  tabela da FADEC do A320 do FlightGear; a CLB calibrada pelo teto de 66 t);
- entradas opcionais no barramento: `ratingModeVar` (0 TO, 1 CLB, 2 CON, 3 GA; vazio = TO no solo, CLB no
  ar), `assumedTemperatureVar` (°C, método da temperatura assumida, redução limitada a
  `maxAssumedTemperatureReduction`, 25 % pela AC 25-13) e `derateVar` (fração de *derate* fixo);
- saídas: `engines.N.n1_limit_pct` (N1 de referência do *rating* selecionado, o que o FMC mostra),
  `engines.N.n1_max_pct` (N1 da manete toda à frente), `engines.N.n1_corrected_pct` e
  `engines.N.rating_mode`. Um *autothrottle* usa `TurbofanComponent.ThrottleForN1(n1)` para pôr a manete no
  N1 de referência.

| campo | padrão | significado |
|---|---|---|
| `flatRatedIsaDeviation` | 15 K | *corner point* (LEAP-1B, CFM56-7B: ISA+15 = 30 °C ao nível do mar) |
| `hotDayThrustLapse` | 0,01 /K | perda de tração acima do *corner* |
| `takeoffCorrectedN1` | 100 % | N1c de decolagem ao nível do mar |
| `continuousCorrectedN1` | 99 % | N1c de MCT |
| `climbCorrectedN1` | 96 % | N1c de CLB |
| `correctedN1PerKft` | 0,25 %/1000 ft | subida do N1c com a altitude-pressão |
| `maxCorrectedN1` | 103 % | limite aerodinâmico do fan (define a tração de CLB em cruzeiro: ≈ 0,20 T0 em FL350 M0,78) |
| `maxAssumedTemperatureReduction` | 0,25 | redução máxima por temperatura assumida |

Os valores do 737 MAX 8 e a validação contra a Boeing estão em `docs/research/07-desempenho.md`.

**Válvula de corte de combustível e panes (pesquisa 14 A1 §3.3).** `fuelShutoffVar` (opcional) é a válvula de corte
do motor comandada pela manopla de fogo (737: `controls.engine.N.fire_handle`; A320: ENG FIRE pushbutton): com o
valor ≥ 0,5 o combustível não chega ao motor, qualquer que seja a alavanca de partida. Todo motor (turbofan,
turboélice) registra as suas panes no barramento, com os mesmos nomes para qualquer tipo:

| variável | tipo | efeito |
|---|---|---|
| `failures.engine.N.flameout` | bool | a combustão não se sustenta: o motor apaga (estado 5), desacelera e fica em moinho; a ignição automática tenta, e o motor reacende quando a pane é reparada, dentro do envelope de partida |
| `failures.engine.N.seize` | bool | rotores travados (estado 8): N1 e N2 a zero em ≈ 2 s (`seizeTau` 0,4 s [est]), fan travado com `seizedDragFactor` × o arrasto de moinho (2 [est]); o momento angular do rotor passa à célula (torque de reação −dh/dt) |
| `failures.engine.N.fire` | bool | fogo na nacele: EGT + `fireEgtRise` (80 °C [est]); o motor continua até o corte de combustível. Detecção, aviso e extintores são do pacote (737: `scripts/EngineFire.cs`), que zera a variável quando o agente apaga o fogo |
| `failures.engine.N.thrust_loss` | razão 0..1 | perda parcial: a fração da faixa acima da marcha lenta que o EEC não alcança, com EGT + `degradedEgtRise` × perda (150 °C [est]) |
| `failures.engine.N.eec_hang` | bool | só turbofan: o EEC/FADEC fica na demanda de N1 que tinha e não segue mais a manete (nem os *ratings*); reparada, volta a seguir |
| `failures.engine.N.reverser_unlock` | bool | só turbofan com reverso: as luvas abrem no tempo de trânsito, seja qual for a manete, e o fluxo do fan sai pelas cascatas no N1 que a manete pede (Lauda Air 004, 1991: aberto em empuxo de subida) |

Panes de trem e de combustível (FECHA 3.1), com o mesmo contrato:

| variável | quem registra | efeito |
|---|---|---|
| `failures.gear.<perna>.jam_up` (bool) | script de sequência do trem do pacote (737 e A320 `scripts/LandingGear.cs`) | a trava de cima não solta: a perna fica recolhida e travada (a que já está embaixo fica até ser recolhida); a posição da perna (`gear.<perna>.position`, o `positionVar` do `gear.strut`) fica em 0 |
| `failures.<variables do gear.strut>.tyre_burst` (contagem) | `gear.strut` | os N primeiros pneus da perna estouram: perdem a pressão em 0,3 s [est] e rodam vazios (≈ 15 % da rigidez, o aro apoia a ≈ 85 % da deflexão do aro inflado, 3 × a resistência ao rolamento) |
| `failures.<variables do gear.strut>.brake_loss` (bool) | `gear.strut` com freio | nenhuma pressão chega aos freios da perna (pedais, *autobrake*, freio de estacionamento) |
| `failures.fuel.<tanque>.leak_kgps` (kg/s) | modelo de massa | o tanque perde a taxa até esvaziar, combustível inutilizável incluído |
| `failures.fuel.pump.<nome>` (bool) | modelo de massa, com `mass.pumpFailures: true` | a bomba (variável de interruptor da linha de alimentação, `<nome>` o último segmento) para: a linha só tem pressão se outra bomba nela funciona. Para pacotes cujas bombas são os interruptores da cabine (737); o A320 publica o estado das bombas pelo seu script, com as panes dentro dele |

Turboélices (`propulsion.turboshaft`): o travamento solta o acoplamento de segurança da caixa de redução (a hélice
fica livre e embandeira pelo NTS), a perda parcial reduz a potência no eixo, o fogo soma `fireTitRise` (50 °C [est])
ao TIT indicado. Um motor a jato publica também o torque de reação da aceleração do fan (`SpoolReactionTorque`,
−dh/dt), que fecha a lacuna do doc 10 §2.4.

### 2.2 Campos do A320 (FDM-A320): detentes Airbus, TSFC em potência parcial, hipersustentadores e MAC

Todos opcionais; sem eles o comportamento é o anterior (737 inalterado).

| bloco / campo | significado |
|---|---|
| turbofan `leverDetents: { climb, flexContinuous, capture }` | manete Airbus: a posição da manete **seleciona o rating** em vez de ir da marcha lenta à tração plena. No detente CL (0,5) = CLB, em FLX/MCT (0,778) = FLX (com `assumedTemperatureVar`) ou MCT, em 1 = TOGA, com interpolação linear entre eles (contínua e monotônica, para o *trim solver* e o *autothrust*: a captura mecânica dos detentes é da camada de entrada, `cockpit.thrustLevers`). `TurbofanComponent.ThrottleForN1` é a inversa. `capture` (0,02) é a janela do detente FLX/MCT para a trava do FLX (armada no solo com temperatura assumida acima da OAT, solta em CL ou TOGA, como a FADEC). Sem o bloco: manete à Boeing |
| turbofan `tsfcThrustSlope` | TSFC em potência parcial: × (1 + slope·(F/(δ·T₀) − 1)). O A320 usa 0,10, o ajuste dos 4 pontos LTO do ICAO EEDB (0,336 → 0,310 lb/(lbf·h) de 100 % a 30 %). 0 = TSFC constante |
| `aero.surface` device `deflectionSchedule` num **slat** | mapeia o valor publicado (ângulo do slat em graus: 0/18/22/27) para a abertura efetiva 0..1, no lugar de `scale`: a primeira posição dá a maior parte do ganho de CLmax |
| device `profileDrag` | Δcd de perfil da seção pelo valor publicado do dispositivo (`[[posição, Δcd], …]`, graus de flap ou de slat; base corrente livre, como o cd0): substitui a estimativa interna do flap (Young/Torenbeek sobre a deflexão equivalente, que veria poucos graus onde o flap real está a 10–35°) e dá ao slat o seu arrasto (sem a tabela ele não tem nenhum). A320: o flap a 0,9·(c_f/c)^1,38·sin²δ do ângulo real, CONF 3 calibrada pelos gráficos de decolagem do AC |
| device flap `clMaxRatio` | parcela do ΔCL do flap que também sobe o CLmax da seção (0,6 padrão, DATCOM 6.1.4.3). Calibrada junto com a deflexão equivalente (`deflectionSchedule`) contra VS1g e a atitude de aproximação |
| device flap `clMaxRatioSchedule` | a mesma parcela por posição publicada do flap (`[[graus, razão], …]`, interpolada; substitui `clMaxRatio`): num Fowler a razão cai com a deflexão (o ganho de sustentação a α constante cresce mais que o de CLmax, DATCOM 6.1.4.3 e Torenbeek G-4), e uma razão única não acerta ao mesmo tempo VS1g e o ângulo de estol em todas as configurações. A320: 0,38–0,50 com a deflexão equivalente 8,3/11/14/16° (CONF 1+F/2/3/FULL), calibradas contra VS1g e a atitude de aproximação (FECHA 1.8) |
| device `effectiveness` (plain) | multiplica o Δα₀ de placa fina do flap simples: a correção empírica do DATCOM 6.1.1.1 para a superfície real (A320: profundor 0,80, folga e bordo de fuga espesso, FECHA 1.8) ou calibração explícita ([cal], ex.: leme do A320 contra VMCA) |
| `mass.mac: { lemac, length }` | LEMAC (x de corpo, m) e MAC do *load sheet*: o `MassModel` publica `mass.cg_pct_mac`, o CG em % MAC como os documentos do fabricante |

`performance.json` (seção 11) ganhou, para pacotes com THS em graus: `lemac`/`mac` (a página mostra o CG em % MAC),
`trimRange` (limites do compensador de decolagem nas unidades do pacote; A320 [−4, 13,5]: 4° DN a 13,5° UP) e, por
flap, `trim` + `trimPerMetre` em graus de THS no CG `trimReferenceCg`; `trimUnit: "deg"` faz a página mostrar o THS em
graus UP/DN, como a página PERF TAKE OFF do MCDU (padrão `"units"`, as unidades do compensador da Boeing). `trimByCg`
(`[[CG % MAC, trim], …]`) é o ajuste só pelo CG, o mesmo em toda configuração, como a Airbus faz (FCOM PER-TOF): um
ajuste de rotação, não o compensador da subida inicial; quando existe, substitui o `trim` dos flaps (A320: 0,5° UP a
28 % MAC, −0,277° por % MAC; `A320TakeoffRotationTests` voa a rotação de 3°/s com ele em CONF 1+F/2/3, 20/28/35 %
MAC, 55 e 77 t).

### 2.3 Sensores (pesquisa 14 A4)

A **física da medição** é do FDM; a **aviônica** é script do pacote. Os componentes `sensor.*` medem a verdade do fim
de cada passo (`FlightDynamics/Sensors/SensorFrame`) e publicam o que o sensor real entrega, com as suas panes; o
script do pacote (ADR, IR, votação, SSM do ARINC 429) faz o resto com os blocos do SDK (`Sdk/Avionics/AirDataComputer`,
`Sdk/Control/ArincLink`, `Sdk/Control/TriplexMonitor`). Posições em coordenadas do *datum* do pacote (m, eixos do corpo).
Um sensor não muda o voo. Exemplo (A320, resumido):

```jsonc
{ "type": "sensor.pitot_static", "name": "pitot_static",   // depois da asa: o erro de posição lê aero.wing.cl do passo
  "probes": [ { "id": "capt", "position": [-3.5, -1.55, 0.35], "line": { "lengthM": 0.8, "diameterMm": 4, "volumeCm3": 15 } } ],
  "staticSources": [ { "id": "capt", "ports": [ { "position": [-6.2, -1.98, 0.6] }, { "position": [-6.2, 1.98, 0.6] } ],
      "line": { "lengthM": 0.8, "diameterMm": 4, "volumeCm3": 15 },
      // Δp/q_c = a0 + cl·C_L + alpha·α + mach2·M² + beta2·β² ± beta·β + Σ perUnit·var (o par cruzado cancela o termo em β)
      "positionError": { "a0": -0.010, "alpha": -0.080, "cl": -0.003, "mach2": 0.006, "beta2": 0.4, "beta": 0.25,
                         "terms": [ { "var": "surfaces.flap.L.deg", "perUnit": -0.00020 } ] } } ] },
{ "type": "sensor.aoa_vane", "name": "aoa1", "index": 1, "position": [-3.2, -1.50, 0.75], "side": -1, "upwash": 1.3 },
{ "type": "sensor.tat_probe", "name": "tat1", "index": 1 },
{ "type": "sensor.inertial_unit", "name": "ir1", "index": 1, "position": [-5.5, -0.3, 1.4],
  "modeVar": "adirs.1.ir_mode_cmd",                // 0 OFF, 1 ALIGN, 2 NAV, 3 ATT (o script do painel escreve)
  "staticPressureVar": "static.capt.pressure_pa",  // amortece o canal vertical
  "seed": 3201, "alignTime": [[0, 300], [45, 543], [78.25, 1035]] },
{ "type": "sensor.radio_altimeter", "name": "ra1", "index": 1, "position": [-9.0, -0.4, 1.95], "zeroOffsetM": 2.30 },
{ "type": "sensor.nav_receiver", "name": "nav1", "index": 1, "kind": "vhf", "antenna": [-1.0, 0, 0.6],
  "frequencyVar": "controls.nav.1.freq_mhz", "courseVar": "controls.nav.1.course_deg" }
```

| Componente | Saídas | Panes (`failures.*`, contrato da A1) |
|---|---|---|
| `sensor.pitot_static` | `pitot.<id>.pressure_pa`, `static.<id>.pressure_pa` (no transdutor) | `pitot.<id>.inlet_blocked`, `.drain_blocked`, `static.<id>.port_blocked` (bool): com a entrada bloqueada e o dreno aberto o pitot cai para a estática; com os dois bloqueados a pressão fica presa |
| `sensor.aoa_vane` | `aoa.N.angle_deg` (ângulo da palheta, antes da correção do ADR) | `aoa.N`: modos do `SensorFailure` (1 congelada, 2 *bias* de `failureBiasDeg`, 5 no batente) |
| `sensor.tat_probe` | `tat.N.temperature_k` | `tat.N` (`SensorFailure`) |
| `sensor.inertial_unit` | `iru.N.mode` (0 OFF, 1 ALIGN, 2 NAV, 3 ATT, 4 FAULT), `.align_remaining_s`, `.align_fault`, `.valid` (atitude, taxas, acelerações), `.hdg_valid`, `.nav_valid` (0 normal, 1 NCD, 2 falha), `.roll_deg`, `.pitch_deg`, `.heading_true_deg`, `.p_dps`/`.q_dps`/`.r_dps`, `.nx`/`.ny`/`.nz`, `.lat_deg`, `.lon_deg`, `.alt_m`, `.vn_mps`/`.ve_mps`/`.vd_mps`; entrada `iru.N.att_heading_entry_deg` (rumo verdadeiro digitado em ATT, −1 = nenhum) | `ir.N` (1 pane da unidade, 2 deriva de giro de 1°/h) |
| `sensor.radio_altimeter` | `ra.N.height_ft`, `ra.N.valid` | `ra.N` (`SensorFailure`) |
| `sensor.standby_compass`, `sensor.magnetometer` | `compass.standby_deg`; `magnetometer.N.bx_nt`/`by_nt`/`bz_nt` | — |
| `sensor.nav_receiver` | `nav.N.*` (VOR: `radial_deg`, `cdi_dots`, `to_from`; ILS: `loc_ddm`, `gs_ddm`, `loc_valid`, `gs_valid`; DME: `dme_nm`, `dme_valid`) ou `adf.N.bearing_deg` | `nav.N`, `adf.N` (bool) |

Campos e padrões (`[est]` quando não há dado público) estão nos comentários XML de `FlightDynamics/Sensors/SensorDefinitions.cs`.
O IR alinhado numa colocação (partida no solo ou no ar: avião já em funcionamento) sai com os erros residuais de um
alinhamento real naquela atitude. A latência das palavras (taxa do rótulo ARINC 429 e atraso de transporte) é do script.

## 3. Scripts (C# por pacote)

- Os arquivos listados em `package.json` `scripts` são compilados **na carga** com Roslyn. Um avião de estudo os organiza
  por capítulo ATA (pesquisa 14 P1 §2: `scripts/ata24-electrical/`, `ata29-hydraulic/`, `ata34-navigation/`…, e
  `scripts/import/` para o que alimenta um grafo importado do FlightGear até ele sair do pacote). Todos são
  compilados juntos, num `AssemblyLoadContext`
  coletável. Têm velocidade de JIT, debugger no Rider/VS e **hot-reload** durante o desenvolvimento.
- A API é estável, num assembly próprio: `WingSim.Sdk`.

  ```csharp
  using WingSim.Sdk.Scripting;

  public sealed class FlapSystem : AircraftScript
  {
      private VarRef _lever, _flapL, _flapR;

      // Declara e resolve variáveis; o barramento ainda aceita registros. O contexto é a propriedade Context.
      public override void OnLoad()
      {
          _lever = Context.GetVar("controls.flaps.lever");
          _flapL = Context.DefineVar("surfaces.flap.L.deg", "deg");
          _flapR = Context.DefineVar("surfaces.flap.R.deg", "deg");
      }

      // Passo fixo (240 Hz), determinístico, sem alocação.
      public override void OnSimulate(double dt) { ... }
  }
  ```
- Ciclo de vida (`WingSim.Sdk/Scripting/AircraftScript.cs`): `OnLoad` (registrar e resolver variáveis),
  `OnStart` (barramento congelado), `OnReset` (o avião vai ser recolocado para um novo voo: estados internos de volta aos
  de um avião recém-carregado, para que um reset repita um voo novo bit a bit; `VarRef.Reset()` volta uma variável ao
  valor inicial declarado; o que o hospedeiro põe como estado de partida — flapes, slats, comandos — não se reinicia; o
  FDM já foi reiniciado antes, `FlightDynamicsModel.Reset`, e `DeterminismTests.ReplacingThe*` confere), `OnPlaced` (a colocação terminou e o FDM
  publicou o estado de partida: o que segue uma medição — filtro, enlace de aviônica, integrador de uma lei, ajuste
  escolhido pela condição de voo — parte dele, e não do que a acomodação dos sistemas na colocação deixou, quando o FDM
  não avançava), `OnSimulate(dt)` (passo fixo, antes da física) e `OnFrame(dt)` (taxa de render: só efeitos visuais). Não há `OnEvent`: botões e comandos chegam como
  variáveis.
- **Panes nos scripts:** um sistema registra as suas panes com `Context.DefineVar("failures.<sistema>.<item>.<modo>",
  …)` e as lista no `failures.json`. Os blocos de `WingSim.Sdk.Control` leem a pane direto do barramento:
  `actuator.BindFailure(Context.DefineVar("failures.fctl.elevator.L.mode", "enum"))` (`ActuatorFailure`: 1 zero,
  2 *hardover*, 3 travado, 4 flutuando sem pressão em `FloatPosition`, 5 taxa reduzida por `SlowRateFactor`,
  6 oscilando), `sensor.BindFailure(...)` (`SensorFailure`: 1 congelado, 2 *bias*, 3 deriva, 4 ruído, 5 fim de
  escala, 6 errático, 7 inválido; `Sensor.Validity` = Normal / NoComputedData / FailureWarning como o SSM do
  ARINC 429) e `Switchable.BindFailure(...)` (fonte ou consumidor elétrico/hidráulico: a pane em razão 0..1 é a
  fração perdida, 1 = desligado).
- **Por que C# e não Lua:** mesma linguagem do motor, sem fronteira de interop, tipagem e
  ferramentas completas. O custo é não ter sandbox. Pacotes são código confiável, assim como plugins
  do X-Plane e WASM do MSFS.

## 4. Animação (declarativa)

`animations.json` liga o modelo às variáveis, sem código:

```jsonc
[
  // Rotação simples na dobradiça (o eixo vem da orientação do nó no glTF).
  { "node": "aileron_L", "rotate": { "axis": "local_x", "var": "surfaces.aileron.L.deg" } },

  // Clip glTF criado no Blender e "raspado" por variável (o padrão do MSFS):
  // movimento complexo (trilhos de flap, slats, retração do trem) é desenhado no Blender.
  { "clip": "flap_L", "time": "surfaces.flap.L.pct" },
  { "clip": "gear_main_L_retract", "time": "gear.main.L.position" },

  // Rotação contínua (fan com N1).
  { "node": "fan_L", "spin": { "axis": "local_y", "rpm": "engines[0].n1_rpm" } },

  // Translação (amortecedor do trem).
  { "node": "strut_lower_main_L", "translate": { "axis": "local_z", "var": "gear.main.L.compression_m" } },

  // Deformação da asa: bones dirigidos pelo componente structure.beam.
  { "skeleton": "wing_L", "source": "structure.wing_L" },

  // Visibilidade (o select do FlightGear): o nó aparece enquanto var ≥ min (e ≤ max, se houver).
  { "node": "sharklet_select", "visible": { "var": "options.sharklet", "min": 0.5 }, "part": "airframe" },

  // Look-at (o locked-track do FlightGear): o eixo trackAxis do nó aponta para targetPoint do nó alvo; com elbow,
  // duas barras articuladas (braço de arrasto do trem), a segunda é o slave.
  { "node": "nlgdrag_strut_assembly1_locked_track",
    "lookAt": { "target": "gear_nose", "targetPoint": [-5.16, 0, 2.57], "trackAxis": [-0.54, -0.84, 0],
                "elbow": [-4.83, 0, 2.06], "slave": "nlgdrag_strut_assembly2_locked_track_slave" }, "part": "airframe" }
]
```

`part` (opcional) diz em que parte do modelo em partes (seção 15) o nó está: nomes iguais em partes diferentes não se
confundem. Uma variante de motor traz as próprias ligações (`model/engine_<variante>.animations.json`).

## 5. Convenções do modelo (glTF)

- Origem no nariz, sobre a linha de centro da fuselagem. Metros, escala real.
- No Blender: −Y = frente, +Z = cima, −X = asa direita. O exportador glTF converte para Y-up, +Z-frente.
- Nós móveis têm a **origem na dobradiça** e o **eixo X local ao longo da dobradiça**
  (de dentro para fora), então "girar N graus" é sempre `rotate local_x`.
- Nomes padronizados: `wing_L`, `slat_L1..4`, `krueger_L1..2`, `spoiler_L1..6`, `flap_L_in/out`,
  `aileron_L`, `elevator_L`, `rudder`, `stabilizer`, `fan_L`, `reverser_L`, `gear_nose`,
  `strut_lower_nose`, `wheel_nose_1`, `door_nose_L`…
- Peças de um lado só levam sufixo `_L`/`_R`. Nunca se usam "left"/"right" por extenso.

## 6. Materiais e texturas

O renderer lê o material **metallic-roughness do glTF 2.0** completo: baseColor, metallicRoughness
(G = rugosidade, B = metálico), normal (espaço tangente, convenção OpenGL), occlusion (R, só na luz
indireta) e emissive, com seus fatores, `alphaMode` (`MASK` recorta e projeta sombra recortada,
`BLEND` vai para o passe de vidro), `doubleSided`, os dois conjuntos de UV, `KHR_texture_transform`
e `KHR_materials_emissive_strength`. Sem `TANGENT`, as tangentes são geradas na carga (construção
MikkTSpace). As texturas embutidas são decodificadas e ganham mipmaps na CPU (cor média em luz
linear; o alfa do normal map guarda a variância das normais para o anti-aliasing especular).

Unidade do emissive: emissive 1 (fator × textura × strength) = **500 cd/m²**
(`GltfLoadOptions.EmissiveLuminance`), o brilho de uma janela iluminada ou de um display.
Luzes fortes usam `KHR_materials_emissive_strength` (ou `emissiveStrength` abaixo).

### `model/materials.json`: texturas soltas sem reexportar o glb

Como no MSFS, o modder pode trocar ou acrescentar texturas deixando arquivos PNG/JPEG ao lado do
modelo. O arquivo é opcional e vale para qualquer glb (inclusive no visualizador `--model`). Cada
chave é o **nome do material no glTF**; caminhos são relativos à pasta do `materials.json`.

```jsonc
{
  "materials": {
    "paint_ffffff": {
      // pasta + nome-base: resolve tex/fuselage_albedo.png, tex/fuselage_n.png, tex/fuselage_r.png …
      "textures": "tex/fuselage",
      // arquivos explícitos por slot têm prioridade sobre os resolvidos por sufixo
      "normal": "tex/fuselage_normal_baked.png",
      "normalConvention": "directx",          // "opengl" (padrão) ou "directx" (inverte o verde)
      "texCoord": 0,                           // conjunto de UV das texturas soltas (0 ou 1)
      "transform": { "offset": [0, 0], "scale": [1, 1], "rotation": 0 },  // graus
      // fatores (multiplicam a textura do slot)
      "baseColorFactor": [1, 1, 1, 1],
      "metallicFactor": 0, "roughnessFactor": 1,
      "emissiveFactor": [1, 1, 1], "emissiveStrength": 20,
      "normalScale": 1, "occlusionStrength": 1,
      "alphaMode": "MASK", "alphaCutoff": 0.5, "doubleSided": true,
      // relevo com parallax occlusion mapping; só quando há mapa de altura
      "parallax": { "scale": 0.01, "steps": 12 }
    }
  }
}
```

Sufixos reconhecidos (sem distinção de maiúsculas, `<base>_<sufixo>.png|jpg|jpeg`):

| Sufixo | Slot | Espaço |
|--------|------|--------|
| `_albedo` `_basecolor` `_color` `_diff` | base color | sRGB |
| `_n` `_normal` `_normalgl` | normal (OpenGL, +Y para cima) | linear |
| `_normaldx` | normal DirectX (o verde é invertido na carga) | linear |
| `_r` `_rough` `_roughness` | rugosidade | linear |
| `_m` `_metal` `_metallic` | metálico | linear |
| `_ao` `_occlusion` | oclusão ambiente | linear |
| `_orm` `_arm` | empacotado: R = AO, G = rugosidade, B = metálico | linear |
| `_e` `_emissive` | emissive | sRGB |
| `_h` `_height` `_disp` `_displacement` | altura (branco = alto) para parallax | linear |
| `_opacity` `_alpha` | opacidade (vai para o alfa da base color) | linear |

Regras:

- **Uma textura solta define o valor do slot:** o fator glTF correspondente volta a 1 (como os
  exportadores escrevem para slots com textura), a menos que o `materials.json` defina o fator.
  O emissive solto passa a fator 1, então brilha mesmo se o glb tinha emissive preto.
- **AO, rugosidade e metálico separados viram uma textura ORM** na carga (um único acesso no shader).
  Cada mapa substitui um canal (R, G, B) da base: o `_orm` solto, senão a textura metallicRoughness do
  glb. Mapas em cinza usam o canal R; tamanhos diferentes são reamostrados para o da base.
  Quando há AO solto ou `_orm`, essa mesma textura vira a de oclusão.
- **`_opacity`** substitui o alfa da base color e transforma um material `OPAQUE` em `MASK`.
- **`normalConvention: "directx"` sem `normal` solto** inverte o verde do normal map embutido no glb,
  para corrigir assets cuja tangente e normal map discordam.
- **Parallax** (`_h` + `"parallax"`): `scale` é a profundidade do relevo em unidades de UV do conjunto
  usado; o efeito some suavemente em ângulos rasantes e com a distância (sem buracos na silhueta).
  Em aeronave normalmente basta o normal map; o relevo serve sobretudo para superfícies de solo.
  Função reutilizável: `ParallaxOcclusionUv` em `Content/Shaders/Material.fxh`.
- Nomes de material inexistentes e arquivos ausentes geram aviso no console, sem interromper a carga.

Cena de teste: `python3 -I tools/materials/make_pom_demo.py` gera um piso de pavers com
`_albedo/_h/_n/_r/_ao` e `materials.json`; veja com
`dotnet run --project src/WingSim.Game -- --model assets/test/pom-demo/work/scene.glb --orbit 150,35,7`.

## 7. Luzes externas (`lights.json`)

Opcional, declarado no manifesto (`"lights": "lights.json"`). Cada luz é uma fonte fotométrica: o
renderer desenha a própria lâmpada (um sprite HDR com o brilho físico I·T/d², que vira ofuscamento no
bloom) e a usa para iluminar a fuselagem, as asas e a pista (orçamento de 12 luzes em `ShadeSurface`,
as mais importantes do quadro). Nada disso é específico do 737: é só dado.

```jsonc
{
  "lights": [
    {
      "name": "nav.red",              // único
      "type": "point",                // point (tabelas), spot (feixe) ou flash (pontual piscante)
      "var": "lights.nav",            // variável que liga: 0 desligada, 1 intensidade total (entre = dimmer)
      "position": [16.90, 23.23, 0.24], // espaço do modelo, eixos do Blender: +X asa esquerda, +Y para trás, +Z para cima (m)
      "direction": [0, -1, 0],        // eixo óptico (az/el 0 das tabelas); padrão: para frente
      "up": [0, 0, 1],                // "cima" do referencial da luz; padrão: +Z
      "node": "wing_L_11",            // (opcional) nó/bone que a luz acompanha: trem, flape, asa flexível
      "color": "aviation-red",        // aviation-red | aviation-green | aviation-white | white
      "cct": 5000,                    // (white/aviation-white) temperatura de cor, K
      "chromaticity": [0.70, 0.299],  // (opcional) xy CIE 1931, sobrepõe "color"
      "intensity": 80,                // candelas de pico (pico instantâneo para flash)
      "radius": 0.03,                 // raio da lente, m: tamanho aparente de perto e luminância
      // Distribuição tabelada (point/flash): [ângulo °, fator], linear entre pontos, 0 fora da tabela.
      "horizontal": [[-110, 0.12], [-10, 0.75], [0, 1], [10, 0.12]], // azimute, positivo à direita da luz
      "vertical": [[-90, 0.08], [0, 1], [90, 0.08]],                 // elevação, positiva para cima
      // ou um feixe simétrico (spot): núcleo + espalhamento, cortado pela carcaça
      "beam": { "fwhm": 11, "spill": 0.01, "spillFwhm": 30, "cutoff": 60 },
      // flash: pulsos por minuto, duração (s), quantidade por ciclo, intervalo, fase (fração do ciclo), rampa
      "flash": { "perMinute": 50, "pulse": 0.08, "count": 1, "gap": 0.1, "phase": 0, "rise": 0.005 },
      // lente que brilha: pela chave wingsim_light do material (extras do glTF) ou pelo nome do material
      "lens": { "light": "nav_left", "node": "wing_L" },
      // "sombra" barata: superfícies atrás deste plano não recebem a luz (a superfície onde a lâmpada
      // está montada, a asa que ela ilumina por cima); a câmera atrás dele não vê a lâmpada
      "shadowPlane": { "point": [0, 38, 0], "normal": [1, 0, 0] }
    }
  ]
}
```

Regras e unidades:

- **Cores aeronáuticas** (FAR 25.1397 / SAE AS8037): vermelho, verde e branco são regiões do
  diagrama CIE; os presets ficam dentro delas (testado). Vermelho e verde aeronáuticos estão fora do
  gamut sRGB e são recortados mantendo a luminância.
- **Intensidade e distribuição:** luzes de posição e anticolisão seguem os mínimos da FAR 25.1391/1393
  (40/30/5 cd por setor, fatores verticais), os limites de sobreposição da 25.1389(b)(3) e a 25.1401
  (anticolisão: 40–100 flashes/min, intensidade efetiva ≥ 400 cd em 360° até ±75°, Blondel–Rey
  Ie = ∫I dt / (0,2 + t₂ − t₁)). `tests/WingSim.Tests/ExteriorLightTests.cs` verifica o pacote do 737
  contra essas tabelas; um pacote novo pode copiar o teste. Pouso, táxi, turnoff, logo e asa usam dados
  de lâmpadas reais (pouso LED ≈ 400 kcd com feixe de 11°).
- **Flash:** o nível é a média exata do pulso no intervalo do quadro, então um flash de xenônio de 1 ms
  aparece num quadro com toda a energia, a qualquer taxa de quadros.
- **Interlocks** ficam em scripts: o 737 alimenta a luz de táxi por `lights.taxi.lamp`
  (`scripts/ExteriorLights.cs`: interruptor E trem do nariz baixado e travado).
- **Lentes com `wingsim_light`:** materiais do glb com a chave `wingsim_light` nos extras (o pipeline do
  Blender marca `nav_left`, `nav_right`, `nav_tail`, `beacon`) têm o emissive *controlado pelas luzes*:
  o brilho autorado (emissive do material) vira o aspecto "ligada" e é multiplicado pelo interruptor e
  pelo flash; com a luz desligada a lente fica apagada. Lentes referenciadas por `material` (sem a chave)
  somam o brilho ao emissive próprio. Em ambos os casos soma-se a luminância da lâmpada vista da câmera,
  I(θ) / (π r²). `node` restringe a um nó (o mesmo material nas duas pontas de asa); sem `node`, vale para
  todos os nós que usam o material.
- **Interruptores padrão** (`WingSim.Simulation.ExteriorLightSwitches`): `lights.nav`, `lights.strobe`,
  `lights.beacon`, `lights.landing.L/R`, `lights.turnoff.L/R`, `lights.taxi`, `lights.logo`,
  `lights.wing`. O pacote declara os que tem em `variables.json`; o teclado (L pouso, Shift+L todas,
  N navegação, Shift+N strobe, K beacon, J táxi, U turnoff, O logo, I asa) e os presets de início
  (pista/aproximação: tudo de decolagem ligado; cruzeiro: navegação, strobe e beacon) ignoram os
  ausentes.
- Nós, materiais de lente e variáveis inexistentes: as variáveis são validadas na carga (erro); nós e
  lentes ausentes geram aviso no console.

Para conferir: `--time 23:00 --orbit 30,10,40`; `--set lights.landing.L=0,...` liga/desliga;
`--lights-clock 0.03` fixa o instante do flash numa captura (`--date 2026-10-10` = lua nova);
`--lighting nolocal` desliga a iluminação local (só os sprites).

## 8. Cabine, câmeras, HUD e partidas (`package.json`)

O motor não conhece nenhum tipo de aeronave: o teclado/joystick (`FlightInput`), o HUD de texto
(`FlightDataHud`) e as câmeras leem do manifesto o que muda de um tipo para outro. Todas as seções são
opcionais; sem elas valem os padrões abaixo. Campos desconhecidos são erro de carga (como no resto do
manifesto), assim como valores inválidos (`AircraftPackage.ValidateManifest`).

```jsonc
"cockpit": {
  "engines": 4,                    // manetes: controls.throttle.N / controls.reverser.N, N = 1..engines
  "flapDetents": ["UP","1","2","5","10","15","25","30","40"],  // nomes; índice = posição de controls.flaps.lever
  "speedbrake": true,              // tem alavanca de speedbrake (controls.speedbrake.lever)
  "speedbrakeArm": true,           // (opcional) detent ARMED (lever = −1): os scripts levantam a alavanca no toque
  "trimUnit": "u",                 // rótulo ao lado de controls.stab_trim no HUD
  "trimRange": [0, 17],            // (extra, opcional) batentes do compensador nas teclas Home/End
  "trimRate": 0.3,                 // (extra, opcional) velocidade do compensador, unidades/s
  "rudderTrimRange": 16,           // (opcional) trim de leme ±16 unidades (controls.rudder_trim); Ctrl+Z/Ctrl+X, Ctrl+C centra
  "rudderTrimRate": 2.0,           // (opcional) unidades/s com a tecla segurada
  "thrustLevers": {                // (opcional) quadrante das manetes; A320 como exemplo (o 737 não tem detentes)
    "tlaRange": [0, 45], "reverseTlaRange": [0, -20],          // TLA em graus nas pontas das faixas (exibição)
    "detents": [ { "name": "IDLE", "at": 0.0 }, { "name": "CL", "at": 0.556 },
                 { "name": "FLX/MCT", "at": 0.778 }, { "name": "TOGA", "at": 1.0 } ],   // posições 0..1 de controls.throttle.N
    "detentCapture": 0.02,         // ±2 % da faixa: a alavanca solta perto de um detente cai nele
    "reverseRequiresIdle": true,   // o reverso só sobe com a manete em marcha lenta (e a trava a manete enquanto está fora)
    "autothrottle": "fixed"        // "fixed" (Airbus: as manetes não se movem sozinhas) | "driven" (Boeing: o A/T move as manetes)
  },
  "engineControls": [              // (opcional) controles de partida e combustível, por motor ({n}) ou únicos
    { "var": "controls.engine.{n}.fuel_control", "kind": "toggle",   "labels": ["CUTOFF", "IDLE"], "label": "Start lever {n}" },
    { "var": "controls.engine.{n}.start_switch", "kind": "selector", "labels": ["GND", "OFF", "CONT", "FLT"], "label": "ENG {n} START" },
    { "var": "controls.fire.bell_cutout",        "kind": "momentary","labels": ["BELL CUTOUT"], "label": "Bell cutout", "perEngine": false }
  ]
},
"dimensions": {                    // dimensões publicadas, m (obrigatório para os testes de escala, seção 10)
  "span": 35.92, "length": 39.52, "height": 12.29,
  "source": "Boeing D6-38A004"
},
"cameras": {
  "cockpitEye": [-3.3, -0.55, -0.6],  // olho do piloto, eixos do corpo (X frente, Y direita, Z baixo) a partir do nariz, m
  "chaseDistance": 60, "tailDistance": 45,   // (opcionais) os pacotes incluídos deixam as distâncias para a lei de enquadramento
  "orbitDistance": 70
},
"hud": [                           // instrumentos de motor do HUD, um valor por motor ({n} = 1..engines)
  { "label": "N1",  "var": "engines.{n}.n1_pct",   "format": "0.0", "unit": "%" },
  { "label": "THR", "var": "engines.{n}.thrust_n", "format": "0.0", "unit": "kN", "scale": 0.001, "total": true },
  { "label": "FF",  "var": "engines.{n}.ff_kgph",  "format": "0",   "unit": "kg/h", "total": true }
],
"startConditions": {               // condições das partidas em voo (R / Shift+R / --start)
  "approach": { "distanceNm": 10, "glidePathDeg": 3, "kcas": 145 },
  "cruise":   { "altitudeFt": 35000, "mach": 0.78 }   // ou "kcas" (turbo-hélices); mach tem prioridade
}
```

Padrões e regras:

- **`cockpit.engines`** ausente: conta `controls.throttle.1`, `.2`… existentes no barramento.
- **Manetes por motor (pesquisa 14 A1 §2):** as teclas de potência (Page Up/Down, F1 idle, F4 TO/GA, Shift+Page
  Up/Down de detente em detente) e o eixo comum `Throttle` agem nas manetes **selecionadas**: E e, em até 1 s, 1…4
  (mais dígitos somam motores) seleciona; E, E volta a todas. A seleção vai para `input.engine_select` (máscara de
  bits; 0 = todas) e aparece no HUD. Ações por manete (`Throttle1Increase`…, `Reverse1..4`) e eixos por manete
  (`Throttle1..4`, `Reverser1..4`, quadrantes como o Airbus TCA) movem uma só; o último que se moveu manda. Uma manete
  só é escrita quando o piloto a move, então um A/T `driven` a mantém. F2 (segurar) levanta o reverso das
  selecionadas a 1/s e o recolhe a 2/s (pacotes sem reverso não declaram `controls.reverser.N`); com
  `reverseRequiresIdle` ele não sobe fora da marcha lenta e a manete fica em idle enquanto ele está fora.
- **`thrustLevers.detents`:** a manete movida pelo teclado e solta dentro da zona de captura cai no detente; um eixo
  não calibrado também; um eixo **calibrado** (Configurações → Controles → Joystick axes → *Detents*: o usuário põe a
  alavanca física em cada detente e grava) usa o mapa linear por partes entre as posições gravadas e as do pacote,
  sem captura. A calibração vale para pacotes com os mesmos nomes de detente.
- **`engineControls`:** `toggle` (duas posições), `selector` (valores 0..labels−1) ou `momentary` (botão: o menu
  escreve 1 e o sistema do pacote solta). O menu de pausa → **Motores** mostra todos, por motor; as ações
  `EngineControlToggleN` (primeiro `toggle`: alavanca de partida, ENG MASTER) e `EngineControlNext/PrevN` (primeiro
  `selector`: chave de partida, alavanca de condição) servem botões de quadrante. Toda variável citada deve existir
  no barramento (erro de carga, como nas animações).
- **`flapDetents`** ausente: alavanca de duas posições (`UP`, `DOWN`). 1/2 ou F6/F7 movem um detent,
  F5 recolhe, F8 vai ao último (`detents − 1`). O HUD mostra o nome do detent e, se existirem,
  `surfaces.flap.L.deg` e `surfaces.slat.L.pct`.
- **`speedbrake`** ausente: verdadeiro se `controls.speedbrake.lever` existir. Cada toque move um detent, como a
  alavanca real: B (ou `/`) para fora, DOWN (0) → ARMED (−1, só com `speedbrakeArm`) → FLIGHT DETENT (1,0) → UP (1,2);
  Shift+B (Shift+/) para dentro. O HUD mostra o detent e o ângulo dos painéis (`surfaces.speedbrake.deg`, se o pacote
  publicar) e um aviso âmbar SPEEDBRAKES EXTENDED em voo;
  o speedbrake automático é do pacote (737: `FlightControls.cs`, FCOM 9.10: ARMED + manetes em idle + trem
  principal no solo → UP; RTO acima de 60 kt com reversos → UP; manete avançada → DOWN).
- **`trimRange`** ausente: sem batente na entrada (os scripts do pacote limitam a superfície);
  `trimRate` padrão 0,3 unidade/s.
- **Câmeras:** distâncias ausentes seguem um *raio de enquadramento* F calculado a partir do raio da esfera
  envolvente do modelo (`R`): perseguição 2,0 F, cauda 1,75 F, órbita 2,2 F (a prévia do menu usa 1,2 × a
  órbita). Do avião de referência para cima (R ≥ 27 m, um 737) F é fixo em 27 m, ou seja, a distância não
  muda e um avião maior **ocupa mais a tela**; só um avião muito grande (R > 36 m) afasta a câmera, com
  F = 0,75 R, para caber no quadro. Abaixo da referência F = √(R · 27 m): um monomotor fica mais perto, mas
  continua visivelmente menor que um jato. Distâncias proporcionais ao tamanho (a regra antiga, e os valores
  que os pacotes declaravam) mostravam todos os aviões do mesmo tamanho: o KC-135 (39,9 m de envergadura, pacote hoje arquivado)
  saía 3 % *menor* que o 737 na prévia do menu. O teste `ExternalViewsDoNotNormaliseAircraftSize` garante
  que um avião maior nunca aparece menor. Um pacote ainda pode declarar distâncias próprias. O zoom mínimo
  escala com `R`. Sem `cockpitEye`, o olho fica a 8,4 % do comprimento atrás do nariz — só um paliativo:
  todo pacote deve declarar o seu.
- **`dimensions`**: envergadura (ponto mais largo, com winglets), comprimento e altura no solo publicados, em
  metros, e a fonte. Ver a seção 10.
- **`hud`** ausente: N1 por motor, empuxo total e fluxo de combustível total (o que um
  `propulsion.turbofan` publica). Itens cujas variáveis não existem são omitidos; um turbo-hélice
  declara p. ex. `{ "label": "TQ", "var": "engines.{n}.torque_pct", "format": "0", "unit": "%" }` e
  `{ "label": "RPM", "var": "engines.{n}.rpm", "format": "0" }`. `format` é um formato numérico .NET
  (cultura invariante), `scale` multiplica o valor, `total` soma os motores. Cada valor ocupa 5 colunas.
- **Avisos do HUD:** `warnings.stall`, `warnings.takeoff_config(_reason)` e `damage.*` (bool) aparecem
  se o pacote os publicar. O aviso de freio de estacionamento usa N1 > 40 % ou, sem N1, manete > 20 %.
- **`startConditions`** ausente: valores acima (perfil de um jato comercial). Tipos lentos ou de teto
  baixo (turboélices como o E-2D e o P-3C, hoje arquivados) **devem** declará-las, senão o trim de cruzeiro não converge. A partida no solo usa a
  geometria do próprio trem (`gear.strut` → `contact`; sem trem, os `contact.points`) e `startStates`
  continua definindo a configuração da cabine em cada partida. O trim usa o estabilizador se o pacote
  publicar `surfaces.stabilizer.deg`, senão o profundor — segurado pelo compensador do pacote
  (`controls.stab_trim`, mãos livres) quando os scripts o ligam ao profundor (compensadores de tab, como os do P-3C e do E-2D arquivados),
  senão pelo manche.

Seleção de aeronave: no **menu** (tela de configuração do voo → Aeronave, ou Esc → Trocar aeronave em voo).
A lista mostra todos os pacotes em `data/aircraft/`, validados como o simulador os carrega: um pacote inválido
aparece com o erro e não pode ser escolhido. Para cada pacote a tela mostra nome, fabricante, categoria,
versão, a linha de créditos (autor e licença lidos do `CREDITS.md`), a miniatura, a descrição e o editor de
carga: a massa de cada estação de `mass.payload`, o combustível tanque a tanque (total na ordem padrão do
fabricante, `mass.fillOrder`, ou balanceado, ou personalizado) e o *load sheet* (seção 16): ZFW, TOW e LW com o CG em
% MAC contra os limites e o envelope do pacote, e o desbalanceamento lateral de cada par contra o limite do fabricante.
Campos opcionais do manifesto para essa tela:

```jsonc
"manufacturer": "Boeing",
"description": "Uma ou duas frases para a tela de seleção.",
"thumbnail": "thumbnail.png"     // 16:9; sem ela, o simulador captura a prévia e guarda no cache do usuário
```

A troca carrega o pacote numa thread, atrás da tela de carregamento, e descarta a aeronave anterior (scripts,
modelo e texturas). Se o pacote falhar, o erro aparece no menu e a aeronave atual continua. As opções
`--aircraft <id>`/`--fly` e `--list-aircraft` continuam para automação e testes.

## 9. Hélices, turboélices e motores a pistão

Um motor de hélice são **dois componentes**: o motor (`propulsion.turboshaft` ou `propulsion.piston`) e a hélice
(`propulsion.propeller`), ligados só pelo barramento (`PropellerShaft`, para o motor N):

| Variável | Quem escreve | Significado |
|---|---|---|
| `engines.N.shaft_torque_nm` | motor | torque entregue ao eixo da hélice (após a redução) |
| `engines.N.drive_inertia` | motor | inércia do rotor do motor refletida no eixo da hélice |
| `engines.N.prop_mode` | motor | 0 governando, 1 beta (ângulo comandado), 2 embandeirar |
| `engines.N.prop_rpm_cmd`, `prop_beta_cmd` | motor | rpm governada; ângulo de pá no beta |
| `engines.N.hold_steady` | motor | trim: ponto de operação permanente |
| `engines.N.prop_rpm`, `prop_torque_nm`, `prop_thrust_n` | hélice | rotação do eixo, torque aerodinâmico, tração |

O motor vem **antes** da sua hélice em `flight_model.json`. A hélice integra a rotação do eixo, move as pás
(governador PI com amortecimento, batente de passo mínimo em voo, beta/reverso no solo, bomba de
embandeiramento) e aplica tração, força normal e deslocamento do centro de tração (P-factor), a reação de torque
e o momento giroscópico. Os mapas C_T*/C_Q* (ângulo de avanço × ângulo de pá × Mach de ponta) são gerados na carga
por elementos de pá/momento a partir da geometria (`blade`: corda ou fator de atividade, torção, espessura,
perfil); validação contra a NACA TR-640 em `tests/WingSim.Tests/PropellerTests.cs`.

A esteira (disco atuador: desenvolvimento, contração, rotação e mistura) é a única ligação com a aerodinâmica:
cada faixa de `aero.surface` soma `ISlipstreamSource.SlipstreamVelocity` à sua velocidade, então asa e cauda atrás
do disco veem mais pressão dinâmica e o giro da esteira. `slipstreamEfficiency` corrige o jato finito (≈0,7).

Turboélice (manetes): `throttleVar` 0..1 = faixa de voo (marcha lenta de voo → decolagem); `reverserVar` 0..1 =
faixa de solo (marcha lenta de solo → reverso máximo, só no solo com a manete na marcha lenta; marcha lenta no
solo é a de solo). `conditionVar` 0 EMBANDEIRAR, 1 CORTE, 2 RUN, 3 PARTIDA EM VOO. Saídas por motor: `shp`,
`eshp`, `torque_pct`, `tit_c`, `rpm_pct`, `ff_kgph`, `pla_deg`, `nts`, `decoupled`, `state` (mesma numeração do
turbofan). Pistão: `throttleVar`, `mixtureVar`, `propLeverVar`, `blowerVar`, `carbHeatVar`, `magnetoVar`,
`starterVar`; saídas `bhp`, `map_inhg`, `bsfc`, `cht_c`, `equivalence_ratio`. Os motores implementam
`IStartableEngine` (partida com motores ligados / cold and dark) e `ITrimmablePropulsion`.

## 10. Escala: dimensões publicadas (`dimensions`)

Todo pacote declara as dimensões publicadas do tipo, em metros, com a fonte:

```jsonc
"dimensions": { "span": 34.10, "length": 37.57, "height": 12.08, "track": 7.59, "wheelbase": 12.64,
  "source": "Airbus A320 Aircraft Characteristics - Airport and Maintenance Planning, Rev. 44: §2-2-0, §2-3-0" }
```

- `span`: envergadura no ponto mais largo, com winglets e tanques de ponta; `length`: do nariz ao ponto mais à
  ré (cone de cauda, boom, leme); `height`: altura **no solo**, com amortecedores e pneus na compressão estática,
  como os fabricantes publicam. Valores fora de 0–200 m (0–50 m na altura) são erro de carga: pegam um modelo ou
  um bloco escrito em centímetros.
- `tests/WingSim.Tests/AircraftScaleTests.cs` mede o modelo **como ele é desenhado**: a pose de repouso do glb
  pela mesma classe que o carregador usa (`GltfRestPose`: transformações dos nós, *skinning* de bind e todas as
  instâncias de cada malha), levada aos eixos do corpo por `Frames.ModelToBody`, sem nenhuma escala no caminho.
  Envergadura e comprimento têm de ficar a ±1 % dos publicados. A altura é medida com o avião apoiado no próprio
  trem depois do assentamento da física, da carga padrão (mais baixo) ao peso vazio operacional (mais alto); a
  altura publicada tem de cair nessa faixa, ±1 % (a ficha raramente diz o peso e o CG dela, e o trem cede
  0,2–0,4 m entre os dois).
- O mesmo arquivo confere a física contra o desenho: o contato do trem mais baixo (`contact` z − `modelCompression`)
  a 3 cm das rodas desenhadas, a envergadura de referência aerodinâmica (`reference.span`) a ±1 % da publicada, o
  CG e o olho do piloto dentro da fuselagem; e que as câmeras externas não normalizam o tamanho (seção 8).
- `track` (bitola do trem principal, entre os centros das rodas) e `wheelbase` (distância entre trem de nariz e
  principal), opcionais: medidos nas rodas desenhadas, ±1 %.
- Desvios conhecidos e explicados ficam numa lista no teste (`KnownDeviations`) e em
  `docs/research/08-lacunas-e-backlog.md`; a dispensa expira sozinha: quando o modelo é corrigido, o teste falha
  até a entrada ser removida.
- Para ver: `--orbit -16,89.9,1500 --fov 4` dá uma vista de cima quase ortográfica com escala conhecida,
  `px/m = altura da imagem / (2 · d · tan(fov/2))` no chão (`d` = distância da câmera ao chão).

## 11. Desempenho de decolagem (`performance.json`)

O "AFM" da aeronave simulada, usado pela página de desempenho de decolagem da configuração do voo (Aeronave →
Take-off performance, só na partida na pista) como um EFB: para a pista escolhida (distância disponível a
partir do ponto de alinhamento, 60 m do fim), altitude-pressão (elevação + QNH), OAT, componente de vento,
RWYCC e o peso da carga, ele dá por posição de flap a distância FAR requerida, o gradiente de 2º segmento
com um motor, os pesos-limite de pista e de subida, V1/VR/V2 e a temperatura assumida possível. "Auto"
escolhe o menor flap que permite o peso; acima do limite aparece o aviso e um botão que reduz a carga paga.
Na partida, o flap escolhido (`state` do flap), os *bugs* `fmc.takeoff.v1_kt/vr_kt/v2_kt` (o HUD os mostra), o THS
e a temperatura assumida (`fmc.takeoff.assumed_temp_c`, −99 = tração plena; a do motor com `assumedTemperatureVar`)
vão para o barramento.

```jsonc
"takeoff": {
  "referenceMass": 82644, "maximumMass": 82644,   // kg: VSR ∝ √(W/ref); MTOW estrutural
  "v2OverVsr": 1.13, "vmcg": 107, "vmca": 108,    // 25.107; V1 ≥ VMCG, V2 ≥ 1,1 VMCA
  "rotationSpread": [[60000, 8], [80000, 6]],     // V2 − VR (kt) × massa
  "minimumSecondSegmentGradient": 0.024,          // 25.121(b), bimotor
  "headwindFactor": 0.5, "tailwindFactor": 1.5,   // 25.105(d)
  "uphillPerPercent": 0.046, "downhillPerPercent": 0.044, "wetFactor": 1.15, "maxThrustReduction": 0.25,
  "flaps": [ { "name": "5", "vsr": 144, "fieldLengthK": 2181.6, "fieldLengthC": 111.6, "climbA": 0.4355,
               "climbB": 0.0964, "v1BelowVr": 2, "state": { "controls.flaps.lever": 3, "surfaces.flap.L.deg": 5, … } } ]
}
```

Modelos por flap: distância = C + K·(W/W_ref)²/(σ·T/T_ref) e gradiente = A·T/W − B, com T o empuxo estático de
decolagem **dos próprios motores do pacote** (`TurbofanComponent.StaticTakeoffThrust`: *flat rating*, lapso
quente, altitude). O 737 MAX 8 tem os coeficientes ajustados às decolagens FAR 25 do próprio simulador
(`TakeoffHarness`), todos os 41 pontos dentro de ±1,6 % (`TakeoffPerformanceFitTests`). Pistas contaminadas
(RWYCC ≤ 4) não têm dados: a página avisa. Sem `performance.json` a página diz que a aeronave não tem dados.

## 12. Panes (`failures.json`)

Uma pane é **estado do componente ou script que a sofre**, publicada e comandada no barramento como
`failures.<sistema>.<item>.<modo>` (0 = sem pane; um modo de severidade contínua usa 0..1). Quem implementa registra
a variável (componente C#: `failures.engine.N.*`, seção 2.1; script: `Context.DefineVar`) e produz o efeito; o
instrutor (menu de pausa → **Failures**), os cenários e os testes só escrevem a variável. O catálogo diz como
apresentá-las:

```jsonc
{
  "schema": "wingsim.failures/1",
  "groups": [
    { "ata": "26", "label": "Fire protection", "failures": [
        { "var": "failures.engine.{n}.fire", "perEngine": true, "label": "Engine {n} fire", "kind": "bool",
          "cockpit": "ENG {n} fire switch light, FIRE WARN, bell", "repairable": false } ] },
    { "ata": "72", "label": "Engine", "failures": [
        { "var": "failures.engine.{n}.thrust_loss", "perEngine": true, "label": "Engine {n} partial power loss",
          "kind": "ratio", "values": [ { "value": 0.5, "label": "50 % lost" }, { "value": 1.0, "label": "Idle only" } ] } ] }
  ]
}
```

- `kind`: `bool` (1 = falhado), `enum` (os `values` são os modos) ou `ratio` (os `values` são severidades 0..1
  oferecidas). 0 nunca é um modo. `perEngine` expande `{n}` em `var`, `label` e `cockpit` para 1..`cockpit.engines`.
- `cockpit`: o que a tripulação vê e ouve; `repairable`: a tripulação recupera em voo (o IOS oferece Reparar).
- Validação: toda variável do catálogo deve estar registrada (erro de carga em `AircraftInstance.Create`); toda
  `failures.*` registrada deve ter entrada (aviso: `FailureCatalogMatchesTheBus`).
- Um reposicionamento (reset, troca de partida) repara todas as panes e limpa as armadas.

## 13. Cenários (`data/scenarios/*.scenario.json`)

Roteiros no estilo do `FGScript` do JSBSim, com os nomes do WingSim (pesquisa 14 A1 §4.2), executados no passo fixo
por `Simulation/Scenarios/ScenarioRunner` (antes do agendador de panes e dos scripts): o mesmo arquivo roda num teste,
no jogo pelo menu de pausa → Cenários (instalados em `data/scenarios`, os do usuário em `<config>/WingSim/scenarios`) e
pela linha de comando (`--scenario ARQUIVO`). Exemplo: `data/scenarios/b737-max8-v1-cut.scenario.json`. Um roteiro do
JSBSim vira cenário com `fgimport script` (`tools/fgimport/README.md`).

```jsonc
{
  "schema": "wingsim.scenario/1", "name": "V1 cut", "aircraft": "b737-max8",
  "start": { "airport": "KSEA", "runway": "16L", "position": "lineup", "utc": "2026-10-16T22:09:14Z",
             "state": "runway" },      // startStates do pacote; sem airport/runway/utc ficam os do setup
  "weather": { "metar": "KSEA 162153Z 18012KT 10SM BKN030 12/08 A2992" },   // ou { "preset": "rain" } ou { "custom": "<WeatherScenario>" }
  "loadsheet": { "grossMassKg": 70000, "cgPctMac": 28, "fuelKg": 9000 },     // ou "payload"/"fuelTanks" por estação/tanque, kg
  "seed": 42,                               // toda escolha aleatória do cenário (e a semente do agendador de panes)
  "events": [
    { "id": "release", "do": [ { "set": "controls.throttle.*", "value": 0.95 } ] },              // sem when/after: no início
    { "id": "cut", "when": { "all": [ { "var": "airdata.ias_kt", "ge": 120 }, { "var": "gear.main.L.wow", "eq": 1 } ] },
      "do": [ { "set": "failures.engine.1.flameout", "value": 1 } ] },                           // borda de subida
    { "id": "pf", "after": { "event": "cut", "seconds": 2 }, "do": [ { "ramp": "controls.yaw", "to": 0.6, "seconds": 1.5 } ] },
    { "id": "gusts", "when": { "time": 30 }, "repeat": { "every": 20, "times": 3 },
      "do": [ { "weather": "gust", "speedKt": 15, "fromDeg": 250, "durationS": 3 } ] },          // rajada (1 − cos)
    { "id": "arm", "do": [ { "arm": "failures.engine.2.seize", "trigger": { "when": { "var": "airdata.ias_kt", "lt": 200 } },
                             "duration": 30 } ] },                                            // armada no agendador
    { "id": "random", "do": [ { "randomFailure": { "pool": ["failures.engine.*"], "within": [60, 600] } } ] }
  ],
  "record": { "rateHz": 20, "vars": ["airdata.ias_kt", "engines.*.n1_pct"] },   // traço (CSV: ScenarioRunner.WriteCsv)
  "end": { "when": { "any": [ { "var": "airdata.ias_kt", "le": 5 }, { "time": 900 } ] } },
  "expect": [ { "var": "engines.2.n1_pct", "within": [90, 106], "at": "end" } ]            // usado pelos testes
}
```

- Condições: exatamente um de `all`, `any`, `var` (com um de `eq ne lt le gt ge`) ou `time` (tempo do cenário ≥, s).
- `when` dispara na borda de subida; `repeat.every` repete a cada N s, `repeat` sem `every` rearma na borda de
  descida; `repeat.times` limita os disparos (o primeiro incluído). `after` dispara N s depois de cada disparo do
  evento citado. Um evento sem ações só é aceito quando outro o segue com `after` (o `delay` de um evento do JSBSim).
- Ações: `set` (padrões `*` permitidos), `ramp` (linear no passo fixo a partir do valor no disparo, primeiro
  incremento no próprio passo), `randomFailure` (sorteia uma variável do `pool` e um instante na janela, com a
  semente, e arma no agendador de panes), `repair` (escreve 0 e desarma o que estava armado para ela), `arm` (com
  `trigger`: exatamente um de `now`, `at` (s do agendador), `within` [de, até], `mtbfHours` ou `when` (condição);
  `value` 1 por padrão, `duration` opcional), `disarm` (id do agendador: ordem de armação no voo), `clearArmed`,
  `repairAll`, `weather: "gust"` (`speedKt`, `durationS`, `fromDeg` opcional, padrão de frente: um terço subindo, um
  mantido, um caindo; sobrevive às trocas de clima do diretor e sai quando acaba) e `weather: "metar"` (`metar`: o clima
  do relatório no jogo, pelo diretor; sem jogo, a camada de superfície do sistema de clima do avião). Uma ação
  desconhecida é erro de carga.
- Congelamentos do instrutor: `sim.freeze.position|altitude|fuel` (bool, do host), escritos com `set`: o avião voa,
  mas a latitude/longitude, a altura ou o combustível (consumo e vazamentos) ficam onde estavam.
- "Salvar como cenário" (menu Cenários, `Simulation/Failures/InstructorStation.SaveAsScenario`): o cabeçalho é o setup
  do voo (`Simulation/Setup/ScenarioSetup.Header`: aeroporto, pista, hora, clima congelado como METAR/preset/custom,
  carga por estação e tanque, semente) e cada ação do instrutor desde o posicionamento vira um evento `when: {time: k·dt}`
  no passo em que foi tomada; voado de novo da mesma partida, o cenário reproduz o voo bit a bit
  (`InstructorScenarioTests`).
- `*` casa qualquer sequência (pontos incluídos); os padrões viram listas de handles na carga.

## 14. Sistemas em dados (`systems/*.json`, pesquisa 14 A2)

A lógica de sistemas escrita em XML do JSBSim (`<system>`, `<flight_control>`) e nas regras de propriedade do
FlightGear (`<autopilot>`, `<property-rule>`) entra no pacote como **grafos de sistemas** em JSON, executados por
`WingSim.Systems` (`Runtime/SystemGraph`) no passo fixo, antes dos scripts. Nada roda JSBSim nem Nasal: o importador
(`tools/fgimport`) traduz o XML e lista o que só o Nasal produzia, para reescrever em scripts C#.

```jsonc
// package.json
"systems": {
  "files": ["systems/a320-electrical.json", "systems/a320-hydraulic.json", "systems/core-rules.json"],  // ordem de execução
  "interface": "systems/interface.json"
}
```

**Ciclo de vida** (`AircraftInstance.Create`): o grafo registra suas saídas antes dos scripts carregarem (os scripts as
leem), resolve as entradas depois (um script pode produzir uma entrada: a reescrita do Nasal), o barramento congela e a
passagem de condição inicial roda (a do JSBSim: cada canal duas vezes, `simulation/channel-dt` = 0). `Simulate` executa o
grafo e depois os scripts; `Reset` volta as variáveis do grafo aos valores iniciais e refaz a passagem inicial. As saídas de um mesmo bloco são um sinal só (o `SetOutput` do JSBSim): a que não tem valor declarado começa no valor declarado de outra saída do bloco (a bateria do A320: `percent-calc` 80 % e a saída `percent`).

### 14.1 Documento (`wingsim.systems/1`)

```jsonc
{
  "schema": "wingsim.systems/1",
  "name": "a320-hydraulic",
  "source": "A320-family/Systems/a320-hydraulic.xml @ 2509",   // rastreabilidade
  "licence": "GPL-2.0-only",
  "kind": "jsbsim",               // ou "fg-rules"
  "baseRateHz": 120,              // a taxa para a qual o XML foi escrito (FG roda o JSBSim a 120 Hz; as regras: 60 Hz aqui)
  "properties": [ { "name": "systems.hydraulic.sys_incr_rate", "initial": 500 } ],   // <property value=…> e valores do -set.xml
  "channels": [
    { "name": "Green", "execrate": 8, "enable": null, "blocks": [
        { "op": "switch", "name": "/systems/hydraulic/green-edp", "out": ["systems.hydraulic.green_edp"], "default": 0,
          "tests": [ { "value": 1, "condition": { "and": ["engines.1.n2 ge 59", "controls.hydraulic.switches.green_edp eq 1"] } } ] },
        { "op": "actuator", "name": "/systems/hydraulic/green-psi", "in": ["systems.hydraulic.green_psi_cmd"],
          "out": ["systems.hydraulic.green_psi"], "rateUp": 1000, "rateDown": "systems.hydraulic.sys_decr_rate" }
    ] }
  ]
}
```

- Um canal roda a cada `execrate` quadros da taxa base, com `dt = execrate / baseRateHz`, na fase do
  `FGFCSChannel::Execute` (quadros r, 2r…); `enable` é o `execute=` do JSBSim. No WingSim (240 Hz) um canal a 120 Hz
  roda a cada 2 passos; `execrate` 8 = 15 Hz = a cada 16 passos.
- Os blocos rodam na ordem do arquivo; um bloco que lê uma saída de um bloco posterior vê o valor do quadro anterior.
- Parâmetros (`default`, `gain`, `rateUp`, `c1`…, limites de `clip`) são número ou variável (`"-nome"` nega).

**Blocos JSBSim** (`op` = o nome do elemento; semântica de `references/jsbsim/src/models/flight_control/`, bit a bit):

| `op` | Campos | Notas |
|---|---|---|
| `switch` | `default`, `tests[{value, condition}]`, `delay` | o primeiro teste verdadeiro vence; sem `default` = 0 |
| `fcs_function` | `function`, `in` (opcional, multiplica) | expressão (14.2) |
| `pure_gain`, `scheduled_gain`, `aerosurface_scale` | `gain`, `table`, `domain`, `range`, `zeroCentered` | |
| `summer`, `deadband` | `in[]`, `bias`; `width`, `gain` | |
| `lag_filter`, `lead_lag_filter`, `washout_filter`, `second_order_filter` | `c1`…`c6` | Tustin do `FGFilter`; a primeira execução copia a entrada anterior (0) |
| `pid` (e `integrator`) | `kp`, `ki`, `kd`, `integrator` (`rect`/`trap`/`ab2`/`ab3`), `trigger`, `pvdot`, `standard` | |
| `actuator` | `rateUp`, `rateDown`, `lag` (largura de banda, 1/s), `deadband`, `hysteresis`, `bias`, `delay`, `failure` | ordem: lag → taxa → banda morta → histerese → bias → atraso → clip |
| `sensor`, `gyro`, `accelerometer`, `magnetometer` | `lag`, `noise`, `driftRate`, `gain`, `bias`, `quantization`, `delay`, `axis`, `orientation`, `location`, `failure` | ruído com o gerador determinístico do WingSim; vetores de entrada pelo mapa |
| `kinematic` | `detents`, `times`, `noScale` | |
| `angle`, `waypoint_heading`, `waypoint_distance` | `operands[{role, var, unit}]`, `unit` | waypoint em Vincenty (o JSBSim usa GeographicLib; < 1 mm) |
| `distributor` | `exclusive`, `cases[{test, assign[{var, value}]}]` | |
| `linear_actuator` | `settings` (`set`, `reset`, `versus`, `bias`, `module`, `hysteresis`, `rate`, `lag`), `gain` | |

Comum: `out` (as saídas `<output>` primeiro, a propriedade do componente por último), `clip` (`{min, max, cyclic}`).
`failure`: variável de pane (contrato `failures.*` da A1) — atuador 1 = zero, 2 = *hard-over*, 3 = travado; sensor
1 = travado, 5 = no topo, 8 = no fundo.

**Regras do FlightGear** (`kind: "fg-rules"`; semântica de `flightgear/src/Autopilot`): `fg_filter` (`type`: `gain`,
`exponential`, `double-exponential`, `moving-average`, `noise-spike`, `rate-limit`, `reciprocal`, `derivative`,
`high-pass`, `lead-lag`, `integrator`, `damped-oscillation`, `coherent-noise`), `fg_flipflop` (`RS`, `SR`, `JK`, `D`,
`T`, `monostable`), `fg_logic`, `fg_pid`, `fg_pi_simple`, `fg_predict`. Campos: `inputs` e `reference` (listas de
valores: o primeiro habilitado vence), `min`/`max` (com uma das duas, a outra vale 0, como no FG), `period`, `params`
(as listas por nome do FG: `gain`, `filter-time`, `Kp`, `time`…), `constants` (`alpha`, `beta`, `Ts`…), `conditions`
(entradas digitais por nome), `digitalOutputs`, `inverted`, `enable`, `interval` (`update-interval-secs`), `initializeTo`,
`feedbackIfDisabled`. Um valor do FG é número, variável ou `{var|expression|value, scale, offset, min, max, period, abs,
condition}`.

### 14.2 Expressões e condições

- Expressão: número, variável (`"-x"` nega), `["op", arg…]`, `{"table": …}` (tabela do JSBSim sobre variáveis),
  `{"interp": {input, x, y, nearest}}` (tabela do FG sobre uma expressão), `{"random": {a, b, seed}}`/`{"urandom": …}`.
  Operações do JSBSim (`FGFunction`): `sum product difference min max avg quotient pow atan2 fmod mod roundmultiple lt le
  gt ge eq nq and or not ifthen switch interpolate1d abs sin cos tan asin acos atan exp floor ceil sqrt ln log10 log2 sign
  toradians todegrees fraction integer`; onde a aritmética do FG difere: `fg_div fg_mod fg_sqrt fg_log fg_log10 sqr sinh
  cosh tanh clip`. Compiladas para *bytecode* de pilha na carga (sem árvore de objetos, sem alocação).
- Tabela do JSBSim: `{"axes": [linha, coluna, tabela…], "rows", "columns", "values"}` (1D sem `columns`; 3D+ com
  `breakpoints` e `tables`); interpolação e extrapolação do `FGTable` bit a bit (`Core/Mathematics/LookupTable2D`, `LookupTableNd`).
- Condição do JSBSim: `"a op b"` (`eq ne lt le gt ge == != < <= > >=`), ou `{"and": […]}`/`{"or": […]}`.
- Condição do FG: `{"and"|"or": […]}`, `{"not": c}`, `{"var": x}`, `{"eq"|"ne"|"lt"|"le"|"gt"|"ge": [a, b, precisão?]}`,
  `true`, `false` (comparação com precisão como o `doComp` do SimGear; propriedades `int`/`bool` do `-set.xml` comparadas
  truncadas ou como verdade).

### 14.3 Interface (`systems/interface.json`) e nomes

```jsonc
{
  "schema": "wingsim.systems-interface/1",
  "inputs":  [ { "var": "fdm.aero.qbar_psf", "wingSim": "airdata.qbar_pa", "scale": 0.020885434233150126, "offset": 0 } ],
  "exports": [ ],                                                  // var → WingSim depois de cada passo
  "pending": [ { "var": "controls.hydraulic.switches.ptu", "initial": 1, "writer": "nasal",
                 "source": "/controls/hydraulic/switches/ptu", "files": ["Nasal/Systems/hydraulics.nas"] } ]
}
```

- `inputs`: o grafo mantém nomes e unidades do FG (`fdm.aero.qbar_psf`); a física mantém SI e os seus. Antes de cada
  passo, `var = wingSim · scale + offset`.
- `pending`: o que o grafo lê e ninguém produz ainda (no FG: Nasal, núcleo do FG, instrumentos C++, cabine). Fica
  registrado com o valor inicial do FG até um script C# (ou uma entrada nova do mapa) produzi-lo. Uma entrada que não está
  em lugar nenhum é **erro de carga**, com a lista.
- Nomes (`Systems/Naming/FgPropertyPath`): sem a barra inicial, `/` → `.`, `-` → `_`, minúsculas, índices base 1
  (`engines/engine[0]/n2` → `engines.1.n2`), propriedades relativas do JSBSim sob `fdm.` (`fcs/x` → `fdm.fcs.x`). A unidade
  vem do sufixo do nome (`_psi`, `_kts` → kt, `_rad_sec` → rad/s, `_norm`…).

### 14.4 Importação e validação

```bash
dotnet run --project tools/fgimport -- systems assets/aircraft/FlightGear/A320-family \
    --fdm FDE/A320-200-CFM.xml --set A320-200-CFM-set.xml \
    --map data/aircraft/a320-214/import/fg-property-map.json --out data/aircraft/a320-214/systems
```

- `import/fg-property-map.json` (`wingsim.fg-property-map/1`): `inputs` (`fg = wingSim · scale + offset`), `outputs`
  (`wingSim = fg · scale + offset`), `constants`, `physicsPrefixes`, `renames` e `enumerations`. Um bloco que escreve uma
  propriedade que o mapa calcula a partir do WingSim é erro de importação, e também um bloco cujo nome no barramento é
  uma variável que o mapa dá como do WingSim (o FlightGear usa `/engines/engine[0]/state` para o seu motor e o WingSim
  `engines.1.state` para o turbofan): `renames` dá à propriedade do FlightGear um nome próprio (`fg.engines.1.state`).
  Cada variável do barramento tem um só produtor: `SystemGraph.Register` recusa no carregamento uma saída do grafo sobre
  a variável de um componente ou script. `enumerations` leva uma propriedade *string* do FlightGear (o modo vertical do
  FMGC) como códigos declarados: comparações de igualdade com o texto viram comparações com o código. Os tipos dos nós
  (`type="int"|"long"|"bool"` no `-set.xml`) vão para `interface.json` `types`, e uma escrita converte como o SimGear
  (`int(x)` em direção a zero).
- `systems/IMPORT.md`: componentes e construções importados, o que não foi traduzido, a interface e a lista do que o
  Nasal produzia, por arquivo e frente (A3, A5, A6, E3…).
- Validação: `tools/validation/jsbsim/systems/run_jsbsim.py` roda os mesmos XML no JSBSim (PyPI) e grava traços;
  `A320ImportValidationTests` os reproduz bit a bit.
- Licença: os dados importados herdam a do avião (A320: GPL-2.0-only); `CREDITS.md` do pacote.

## 15. Modelo em partes, variantes e cabine (pesquisa 14 E1)

Um avião de estudo não cabe num glb só: a cabine tem centenas de milhares de triângulos que só se veem de dentro, e o
mesmo avião voa com motores diferentes. `package.json` aponta `"model": "model/model.json"` em vez do glb, escolhe as
variantes (`"modelVariants": { "engine": "cfm56" }`) e a cabine (`"flightDeck": "cockpit.json"`). O primeiro pacote assim
é o `a320-214`, convertido do A320 do FlightGear por `tools/blender/fgconvert` (`tools/blender/README.md`).

### 15.1 `model/model.json` (`wingsim.model/1`)

```jsonc
{
  "schema": "wingsim.model/1",
  "parts": [
    { "id": "airframe", "glb": "airframe.glb", "batch": true },
    // A parte de uma variante: o glb vem da opção escolhida. attach: nó desta parte → nó de uma parte anterior.
    { "id": "engines", "variant": "engine", "attach": { "engine_L": "wing_L_03", "engine_R": "wing_R_03" }, "batch": true },
    // Desenhada só com a câmera a até 25 m da caixa da parte (a cabine completa).
    { "id": "flightdeck", "glb": "flightdeck.glb", "visible": { "cameraWithin": 25.0 }, "batch": true, "interior": true },
    // O LOD distante da cabine: assume exatamente onde a completa para (25 m) e vai até 400 m.
    { "id": "flightdeck_far", "glb": "flightdeck_far.glb", "visible": { "cameraBeyond": 25.0, "cameraWithin": 400.0 }, "batch": true,
      "interior": true }
  ],
  "variants": { "engine": { "default": "cfm56", "options": {
    "cfm56": { "glb": "engine_cfm56.glb", "animations": "engine_cfm56.animations.json", "description": "CFM56-5B (A320-214)" },
    "leap1a": { "glb": "engine_leap1a.glb", "animations": "engine_leap1a.animations.json" } } } },
  "textureCompression": "bc"
}
```

- **Partes** carregam na ordem e viram uma árvore de nós só (`Engine/Graphics/Models/ModelComposer`). Um nó em
  `attach` sai do pai na sua parte (um raiz de agrupamento) e passa a filho do alvo, mantendo a posição modelada: o
  motor segue o bone da asa flexível a partir da pose de repouso do bone.
- **Variantes**: um grupo, uma opção por pacote (`modelVariants`; sem ela, `default`). Cada opção traz o seu glb e as
  suas animações.
- **`visible.cameraWithin`** / **`cameraBeyond`**: a parte só é desenhada (e sombreada) com a câmera entre essas
  distâncias da sua caixa (m, `cameraBeyond` 0 = sem limite interno); fora disso não custa nada. Dois níveis da mesma
  parte se revezam com o mesmo limite (`cameraWithin` de um = `cameraBeyond` do outro): em nenhuma distância some
  tudo. Foi o que deixou as janelas transparentes vistas de fora na fase 1: a cabine sumia além de 25 m e nada a
  substituía.
- **`batch`**: os nós rígidos da parte viram um *draw* por material. Cada vértice leva o índice do nó
  (`VertexModelBatched`), e o *vertex shader* lê a transformação do nó numa textura de paleta por instância e parte
  (até 1024 nós; acima disso a parte é desenhada nó a nó). Nós *skinned* (a asa) continuam com o próprio *draw*.
- **`interior`**: as superfícies da parte ficam dentro do casco pressurizado (a cabine de comando). As luzes locais de
  fora (as lâmpadas do avião, os holofotes do pátio) não as alcançam através do revestimento: elas recebem só as luzes
  com mapa de sombra (`LocalShadows`), em que o casco projeta sombra e o vidro não, ou seja, a luz que entra pelas
  janelas. Um vidro visto pelo verso também conta como interior. Sem isso, cada lâmpada externa iluminava o painel
  através da fuselagem e custava a passada inteira (`Shading.hlsli`, `AddLocalLights`). A luz do ambiente (céu, nuvens,
  chão) também só entra pelas janelas: na carga o motor desenha o avião do olho do piloto (`cockpitEye`) e guarda as
  direções que saem por uma janela (`CabinVisibility`); as telas apagadas refletem a cabine, não as nuvens.
- **`textureCompression: "bc"`**: as texturas PNG/JPEG do glb são comprimidas em BC1 (opacas) / BC3 (com alfa) na
  carga (`BlockCompressor`), com mipmaps.
- O jogo imprime `MODEL …` na carga: tempo, VRAM por parte (texturas, buffers), *draws* de nó e de lote.

### 15.1.1 O que o modelo convertido traz da fase 2 (E1, 2026-10-14)

- **LOD distante da cabine** (`flightdeck_far.glb`, `tools/blender/fgconvert/stage_lod_export.export_far_lod`): a cabine
  inteira em espaço de modelo, dizimada a 30 mil triângulos, materiais sem textura com a cor média de cada textura
  (linear) e o mesmo *roughness*; vidros e lentes fora.
- **Casca interna da fuselagem** (`cabin_shell` da célula): a pele da fuselagem copiada com as faces viradas para
  dentro e um material escuro fosco (albedo 0,03 [est]). Vista de fora através de uma janela, a parede oposta é a
  casca, nunca o céu; as aberturas das janelas da pele continuam abertas.
- **Vidro da cabine**: opacidade 0,22 (transmissão 0,78 [est]), *roughness* 0,03 e um mapa de *roughness* na segunda
  UV (`stage_glass.py`: arcos do limpador nos para-brisas, sujeira leve perto das molduras). A reflexão é o Fresnel
  dielétrico do `PS_Glass` (F0 0,04); `ApplyGlassWeather` é o gancho (vazio) para chuva e gelo.
- **Superfícies na asa flexível**: cada superfície móvel anda no bone do seu trecho; as longas (*slat* externo de
  10 m, *flaps*, aileron) são cortadas nas estações dos bones em segmentos `<nó>_s1…sN`, cada um com a animação do
  original. Os dispositivos de ponta (*fence*, *sharklet*) são separados por lado e andam no último bone.

### 15.2 Light ID por vértice e lâmpadas

As lâmpadas e anunciadores da cabine não são nós (seriam centenas de *draws*): cada vértice leva um **light ID**
(atributo glTF `_LIGHTID`, 0 = não é lâmpada). A cada quadro, `Engine/Graphics/Cockpit/CockpitLamps` avalia o
`cockpit.json` no barramento e grava, por light ID, luminância RGB (cd/m²) e "aceso" num buffer de 512 lâmpadas (uma
textura, lida pelo `Model.fx`). Geometria de lâmpada apagada é descartada (o select do FlightGear); acesa, emite
`cdm2 × colour × brilho × cor da textura`. `--lamp-test` acende todas no máximo.

### 15.3 `cockpit.json` (`wingsim.cockpit/1`)

```jsonc
{
  "schema": "wingsim.cockpit/1",
  "part": "flightdeck",
  // Estado próprio da cabine que nenhum sistema lê ainda (curso de botões, posições de seletores): dono "cockpit".
  "variables": [ { "name": "controls.apu.agent_btn", "unit": "", "initial": 0, "description": "…" } ],
  "controls": [
    { "id": "ils", "kind": "toggle", "var": "modes.pfd.ils1", "values": [0, 1], "node": "ils_translate",
      "pick": { "node": "ils_translate", "center": [-1.967, -0.241, -0.530],
                "axes": [[0, -1, 0], [-1, 0, 0], [0, 0, -1]], "half": [0.0102, 0.0094, 0.0094] } },
    { "id": "mask_stow_cpt", "kind": "knob", "var": "controls.cockpit.oxygen_mask_cockpit_door_cpt", "min": 0, "max": 1, "pick": { … } },
    { "id": "pfd1_screen", "kind": "action", "action": "fg.canvas_pfd.showPFD1", "fgScript": "canvas_pfd.showPFD1();", "pick": { … } }
  ],
  "annunciators": [
    { "lightId": 2, "name": "clock_display_illuminated",
      "show": { "var": "controls.lighting.main_panel_norm", "op": "ge", "value": 0.25 },
      "brightness": { "var": "controls.lighting.main_panel_norm", "scale": 1, "offset": 0 },
      "colour": [0, 0, 1], "cdm2": 300 }
  ],
  "displays": [ { "surface": "display_pfd_capt", "name": "pfd_capt", "size": [1024, 1024], "hz": 30, "cdm2": 350,
                  "brightness": { "var": "controls.lighting.du.du1", "scale": 1, "offset": 0 } } ],
  "eyePoints": { "captain": [-2.61, -0.45, -0.753], "fo": [-2.61, 0.45, -0.753] }
}
```

- **Controles** (`kind`): `toggle` (alterna entre `values`), `guarded` (toggle sob a tampa `guard`), `button` (vale
  `values[1]` enquanto pressionado, `values[0]` ao soltar), `rotary` (posições fixas `values`), `knob` (contínuo, `step`
  por clique, `min..max`, `wrap`), `slider`, `lever` (detentes do pacote), `wheel` (roda de compensador), `action` (uma
  ação nomeada de script do pacote; do FlightGear vem o Nasal em `fgScript`, para a reescrita em C#). Um controle pode
  ter variável e ação ao mesmo tempo (o botão FD1 move a tecla e chama o FCU). `pick` é a caixa orientada de seleção em
  eixos do corpo (m), que acompanha o nó `pick.node`; o conversor a mede da geometria do controle (margem de 3 mm).
- **Anunciadores**: `show` é a condição do FlightGear em JSON (`var`/`op`/`value`, `all`, `any`, `not`); sem `show`,
  sempre visível (iluminação integral de painel). `brightness` é o dimmer; `cdm2` a luminância no máximo (legenda
  acesa ~300, iluminação integral ~30, *dome* do FlightGear 0,2 × 30); `colour` o matiz linear (canal mais forte = 1).
- **Telas**: superfícies nomeadas, hoje *placeholders* apagados; a frente E3 as desenha em *render targets*.
- **Variáveis**: tudo o que um controle escreve tem de existir no barramento (pacote, sistemas, física) ou em
  `variables` do próprio `cockpit.json`; um nome que não está em lugar nenhum é erro de carga
  (`AircraftPackage.FlightDeckVariables`).
- Validação de carga: light IDs positivos e únicos, caixas de seleção com três eixos e meias-medidas em (0, 1) m,
  cores com três canais em 0..1.
- `tests/WingSim.Tests/A320/A320ModelTests.cs` confere o A320: todo nó animado existe e tem produtor no barramento,
  as caixas de seleção não se sobrepõem além do inventário conhecido, light IDs únicos, o *rig* segue a viga, o olho
  dentro da cabine.

### 15.4 Entradas pendentes e opções do modelo

**As animações externas leem só variáveis do WingSim.** Toda ligação fora da cabine de comando lê uma variável que a
física, um script do pacote, uma entrada do pacote ou da cabine, ou um *export* do grafo de sistemas produz; nunca um
estado interno do grafo importado (as posições de flap, portas do trem e limpadores do FCS do FlightGear ficam paradas
quando as entradas do Nasal estão pendentes). `AircraftInstance.Create` recusa o pacote
(`AircraftPackage.ExteriorAnimationVariables`; `ExteriorAnimationProducerTests` confere todo pacote instalado). O
conversor liga o modelo do FlightGear às variáveis do WingSim pela seção `model` de `import/fg-property-map.json`
(`fg = wingSim · scale + offset`, `{side}` = lado do nó): os *flaps* em `surfaces.flap.{side}.deg` / 40, os *slats* em
`surfaces.slat.{side}.deg` / 27, as superfícies primárias e os *spoilers* 1:1, as portas do trem em
`gear.door.*.position` (`scripts/LandingGear.cs`). O que não tem produtor do WingSim fica na pose de repouso e aparece
em `model/CONVERT.md` (RAT, válvula de *outflow*, limpadores).

O que o modelo do FlightGear lê e o WingSim ainda não produz **não recebe valor padrão silencioso**: a ligação fica de
fora (o nó fica na pose de repouso) e `model/CONVERT.md` a lista com a propriedade, a variável e o motivo. Opções do
FlightGear que o `-set.xml` deixa sem valor (falso no FlightGear: HUD, EFB, transferência ECAM/ND) viram variáveis do
pacote com o valor explícito do avião (`options.enable_hud = 0` no HB-JLS). As entradas pendentes do grafo de sistemas
seguem a seção 14.3.

## 16. Massa, tanques e *load sheet* (`flight_model.json` → `mass`)

O bloco `mass` descreve a célula vazia, as estações de carga (`payload`), os tanques e, para o *load sheet* do menu e o
instrutor, a ordem de abastecimento do fabricante, os limites de desbalanceamento lateral, os limites de peso e o
envelope de CG aprovado. Nada disso é código do motor: cada pacote declara os seus (`MassModel`, `LoadSheet`).

```jsonc
"mass": {
  "emptyMass": 45000, "emptyCg": [-18.45, 0, 0.6], "emptyInertia": [1.0e6, 2.8e6, 3.7e6, 1.0e5],
  "payload": [ { "name": "cabin", "mass": 12000, "position": [-18.8, 0, 0.2] } ],
  "crossfeedVar": "controls.fuel.crossfeed",
  "tanks": [
    { "name": "left", "label": "Main tank 1", "capacity": 3890, "initial": 3620, "unusable": 20,
      "position": [-19.5, -5.5, 1.0], "priority": 1,
      "feeds": [ { "engine": 1, "pumps": ["controls.fuel.pump.l_fwd", "controls.fuel.pump.l_aft"], "suction": true } ] }
  ],
  "mac": { "lemac": -17.63, "length": 3.958 },
  "limits": { "maxTaxi": 82644, "maxTakeoff": 82191, "maxLanding": 69309, "maxZeroFuel": 65952 },
  "cgEnvelope": { "forward": [[40000, 7], [60000, 7], [82644, 13]], "aft": [[40000, 33], [65000, 33], [82644, 29]] },
  "fillOrder": [["left", "right"], ["center"]],
  "imbalance": [ { "name": "main", "left": ["left"], "right": ["right"], "limit": [[0, 453]] } ]
}
```

| campo | significado |
|---|---|
| `tanks[].label` | nome do fabricante para o *load sheet* ("Main tank 1", "Left outer cell"); sem ele, o `name` |
| `tanks[].position` | centroide do combustível (m, eixos do corpo): os tanques são massas pontuais no CG e na inércia, então combustível numa asa só desloca o CG lateralmente e a sustentação (na linha de centro) rola o avião para o lado pesado. Nenhum termo extra: o momento sai da física |
| `tanks[].priority`, `feeds` | ordem de consumo e linhas de alimentação (bombas, sucção, *crossfeed*), seção do `MassModel` |
| `mac` | LEMAC e MAC do *load sheet*: publica `mass.cg_pct_mac`; o `performance.json` deve usar os mesmos valores (teste `LoadSheetTests`) |
| `limits` | MTW/MTOW/MLW/MZFW certificados (kg); o *load sheet* compara ZFW, TOW e LW |
| `cgEnvelope` | limites dianteiro e traseiro em % MAC por massa (`[kg, %MAC]`, crescente); fora da faixa de massa o envelope não vale |
| `fillOrder` | grupos de tanques enchidos um após o outro, os de um grupo por igual (o mesmo % do espaço livre). Sem o campo: ordem inversa de consumo. Tanques não citados entram por último. `MassModel.SetGrossMass` e o menu usam essa ordem |
| `imbalance[]` | pares de lados com limite de desbalanceamento: `limit` (voo e pouso) e `takeoffLimit` (opcional) como `[combustível no lado mais pesado kg, desbalanceamento máximo kg]`, linear entre pontos e constante fora; um ponto = limite fixo |

Saídas no barramento (além de `fuel.<tank>.kg`, `fuel.total_kg`, `fuel.usable_kg`, `mass.total_kg`, `mass.cg_x_m`,
`mass.cg_y_m`, `mass.cg_pct_mac`): `fuel.<tank>.capacity_kg` e `fuel.<tank>.unusable_kg` (constantes, para scripts e o
instrutor), `mass.zero_fuel_kg`, e por par `fuel.imbalance.<name>.kg` (direita − esquerda), `.limit_kg` (limite em voo na
quantidade atual) e `.exceeded`. Os alertas da cabine são do pacote: o 737 tem `scripts/FuelIndication.cs` (IMBAL com a
histerese do FCOM, LOW por tanque principal) e o A320 o `scripts/FuelSystem.cs` (`warnings.fuel_imbalance`,
`warnings.fuel_mode_sel_fault`).

Um script de sistema de combustível move combustível entre tanques escrevendo `fuel.<tank>.kg` (o `MassModel` lê as
edições no início do passo) e liga as linhas de alimentação escrevendo as variáveis de bomba que elas citam. O A320
(`scripts/FuelSystem.cs`) faz assim: células externas sem alimentação que transferem para os tanques internos a 750 kg,
bombas do centro em AUTO/MAN, *crossfeed*, combustível usado por motor, e as entradas pendentes do grafo importado.

Asas flexíveis com mais de um tanque por asa (`structure.beam` → `fuel[]`): uma baia por tanque, cada uma com a sua
`distribution` e `wingFuelShare`, a fração do combustível de asa de um caso limite (`limitCases[].wingFuel`) que ela
leva; sem o campo, o combustível de asa se divide por igual entre as baias.

O menu (configuração do voo → Aeronave → Combustível e carga, e Esc → Combustível e carga, o instrutor) mostra cada
tanque com nome, capacidade e quantidade, os *presets* (ordem padrão do fabricante, balanceado, personalizado), ZFW, TOW e
LW com o CG em % MAC contra os limites e o envelope, e o desbalanceamento de cada par contra o limite do fabricante.

## 17. Som (`sounds/*.json`, pesquisa 14 E2)

O `package.json` lista os arquivos de som em ordem (`"sounds": ["sounds/fg/A320-common-sound.json", …, "sounds/a320.json"]`);
o `WingSim.Audio` (`Document/SoundSet`) os funde: um som posterior de mesmo `name` substitui o anterior, `disable`
remove nomes e `patches` alteram os sons já lidos cujo nome casa com `match` (curingas `*`). Os arquivos importados do
FlightGear (`tools/fgimport sounds`, em `sounds/fg/`) ficam como o importador os escreveu (reimportáveis); o arquivo
próprio do pacote acrescenta as fontes físicas e recalibra ou religa os importados. Nada no motor conhece uma aeronave:
tudo o que soa é dado do pacote, lido de variáveis do barramento.

Documento (`wingsim.sounds/1`, JSON com comentários):

| campo | significado |
|---|---|
| `sounds[]` | os sons (tabela abaixo) |
| `generators` | sinais sintetizados por nome: `noise` (espectro em terços de oitava `[[Hz, dB], …]`), `tones` (fundamental + harmônicos com largura relativa: o "palheiro" de um tom de fan), `orders` (ordens do eixo com níveis sorteados e a ordem das pás em destaque: o *buzzsaw*), `impulse` (rajada com decaimento: junta de pista, gota); `burst` toca uma vez `seconds`; `maxPitch` corta o que passaria de Nyquist no pitch máximo |
| `directivityTables` | diretividades por nome: `[[ângulo do eixo (°), dB], …]` (entrada do fan, *buzzsaw*, saída do fan, jato) |
| `fuselage` | a parede entre um som exterior e um ouvinte dentro: `surfaceMassKgM2` (revestimento), `liningMassKgM2` e `cavityDepthM` (parede dupla com ressonância massa–ar–massa), `apertureFraction` (vazamento), `openings[]` (`var` 0–1 × `fraction` da potência: janela, porta) |
| `spaces[]` | volumes internos (`cockpit`, `cabin`) como caixas `min`/`max` em eixos do corpo a partir do datum: a câmera dentro de uma caixa ouve os sons daquele espaço e os exteriores pela parede |
| `controlClicks`, `controlClickGainDb` | clique por tipo de controle do `cockpit.json` (`toggle`, `button`, `knob`, `rotary`): cada controle da cabine toca o seu quando a variável dele muda |
| `patches[]` | `match`, e o que muda: `levelDb`, `gainDb`, `directivity`, `axis`, `referenceDistance`, `category`, `crosses`, `enabled`, `note` |
| `disable[]` | nomes removidos |

Cada som (`sounds[]`), com a semântica do SimGear (`SGXmlSound`) e os acréscimos do WingSim:

| campo | significado |
|---|---|
| `name` | único; `file` (FLAC/WAV do pacote) ou `generator` (sinal sintetizado) |
| `mode` | `once` (borda de subida), `loop` (enquanto vale), `inTransit` (enquanto a variável muda: atuadores), `repeat` (eventos à taxa dos termos `rate`, em Hz: espaçados por igual, ou aleatórios de Poisson com `poisson` e `seed`) |
| `when` / `property` (+ `onChange`) | gatilho: condição na gramática dos grafos de sistemas, ou variável não nula; `onChange` dispara a cada mudança (alavancas, botões, `sound.<name>.play`) |
| `stopProperty` | cada mudança dessa variável para o som (`sound.<name>.stop`) |
| `delaySeconds` | o gatilho precisa durar isso antes de tocar |
| `volume[]`, `pitch[]`, `rate[]` | produtos de termos: `input` (variável ou expressão) → `type` (`lin`, `log`, `ln`, `sqrt`, `inv`, `abs`, ou `db`: 10^(v/20), uma lei em decibéis como 80·log₁₀ V de Lighthill) → × `factor` → `min`/`max`, `offset`; `expression`; `internal` (`dt_play`, `dt_stop`) |
| `levelDb` | nível calibrado: dB SPL na `referenceDistance` com os termos de volume = 1 (o sinal é normalizado pelo RMS e não é cortado em 1: os termos são a lei de nível em torno dele). Sem ele, o nível da gravação e o corte do FlightGear |
| `position`, `axis`, `cone`, `directivity` | posição em eixos do corpo (m, x à frente, y à direita, z para baixo) a partir do datum (sem posição: no ouvinte); eixo e cone (OpenAL) e/ou tabela de diretividade |
| `referenceDistance`, `maxDistance` | o nível não cresce dentro da primeira; não toca além da segunda. Use o tamanho da fonte (o campo próximo: a entrada de um motor ≈ 3 m, um jato ≈ 10 m, meia asa ≈ 8 m), não os 60 m do FlightGear, e dê o `levelDb` nessa distância: senão o som fica travado ao chegar perto |
| `space`, `crosses` | `exterior` (propaga pelo ar: atraso r/c, Doppler, absorção ISO 9613-1, reflexão no solo; pela parede para quem está dentro), `cockpit`, `cabin`; `crosses: false` num som exterior que tem gravação interna própria |
| `category`, `priority` | volume do menu (`engines`, `environment`, `cockpit`, `warnings`, `atc`); prioridade da voz (avisos 10) |

Variáveis que o modelo de som lê além das do pacote: `engines.<n>.n1_pct`, `n1_corrected_pct`, `n1_rpm`, `thrust_n`,
`ff_kgph`, `reverser_pct`, `starter`, `ignition`; `airdata.*` (TAS, pressão total, TAT, q̄); `surfaces.*`,
`gear.<strut>.wow`, `.wheel_speed_mps`, `.slip_speed_mps` (guincho do pneu), `.surface` (asfalto, concreto, grama…),
`.touchdown_sink_mps`, `.brake_pressure_psi`; `weather.rain_rate_mmh`, `hail_rate_mmh`, `snow_rate_mmh`,
`precip_fall_speed_mps`, `wind_speed_kt`; `aero.wing.buffet`; `warnings.*` e as do grafo importado (`ecam.*`).

**Avisos sonoros e *callouts* com lógica própria:** um script do pacote declara o som com
`IAircraftContext.DefineSound("name")` (`Sdk/Audio/ISoundControl`) e o toca e para por `Play()`/`Stop()` (contadores
`sound.<name>.play`/`.stop` no barramento) e `SetParam(1–4, v)` (`sound.<name>.param1–4`, que os termos podem ler); o
arquivo de som liga `property: "sound.<name>.play"` com `onChange: true` e `stopProperty: "sound.<name>.stop"`. Assim a
fila de avisos da FWC do A320 (RETARD, *callouts* de altitude: pesquisa 14 A6) entra como script sem tocar no motor.

A calibração é medida: `tests/WingSim.Tests/Audio/CertificationNoiseTests` voa os procedimentos de certificação de ruído
(ICAO Anexo 16) com o som inteiro do pacote e compara o EPNL lateral, de sobrevoo e de aproximação com o TCDS de ruído
da EASA (±3 EPNdB); `GroundIdleNoiseTests` mede os motores em marcha lenta no solo a 45,7 m em volta do avião contra
a diretividade medida em aviões CFM56 taxiando (ACRP 11-02 Task 8, Figura 22); `CockpitNoiseTests` mede o nível no ouvido do comandante em cruzeiro contra medições publicadas;
`PackageSoundTests` exige que todo som compile, decodifique e caiba em 64 MB residentes.
