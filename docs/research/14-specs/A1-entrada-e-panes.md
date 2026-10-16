# A1 — Entrada por motor e panes: manetes, reversores, partida, `FailureMode`, menu do instrutor e cenários

Frente A1 da [pesquisa 13 §30.2](../13-requisitos-simulador-completo.md); fecha o P0-1 e o P1-10 do
[doc 10](../10-jsbsim-parity.md) (§2.1, §3.1). É **genérica**: serve a 1, 2, 3 ou 4 motores, a turbofans com manete
livre (737), a manetes com detentes e autothrust (A320: IDLE, CL, FLX/MCT, TOGA, reverso) e a turboélices com alavanca
de condição (P-3C, E-2D; pacotes arquivados na *tag* `aircraft-archive-2026-10-15` desde a P1).

**Situação (2026-10-14): implementada, com as pendências abaixo.** Resultados medidos:
- **Entrada** (`InputBindingsTests`): E+2 e Page Up por 1 s levam só a manete 2 a 0,35 (a 1 fica em 0) e o dígito não
  mexe nos flapes; E, 1, 3 seleciona 1 e 3 num quadrimotor; eixo `Throttle2` move só a 2, o comum as selecionadas, o
  último que se mexeu manda; a 1 % de CL um eixo sem calibração cai exatamente em 0,556 e um calibrado mapeia por
  partes (monotônico); o reverso não sobe com a manete a 0,2 e trava a manete em idle; zero alocação por quadro.
  Corrida sem GPU pelo caminho do jogador (`HeadlessKeyboardRunAdvancesLeverTwoOnly`): E, 2, Page Up por 2 s → manete
  2 a 0,70, N1 do motor 2 acima de 70 % com o 1 em marcha lenta de solo.
- **Física** (`B737EngineOutTests`): resposta livre a 250 KIAS/10 000 ft, sem amortecedor de guinada, motor 1 em
  marcha lenta e 2 em empuxo máximo: após 5 s r −2,51 °/s, β +1,52°, φ −25,7°; o 737 do JSBSim 1.3.2 (mesmo roteiro,
  `tools/validation/jsbsim/asymmetric_thrust.py`) dá −2,37 °/s, +1,70°, −28,1°; normalizados por N/Izz: 1,34, 1,13 e
  1,16 do JSBSim. Corte em V1 na massa limite de subida do AFM (75,7 t, 8 000 ft ISA, flape 5): 2º segmento 2,33 %
  (exigido 2,4 % ± 0,3). VMCA com o motor cortado em moinho: 104 KIAS.
- **Panes** (`B737EngineTests`): travamento N1 < 1 % em 1,79 s, arrasto 11,46 kN contra 5,73 kN do moinho, ∫−dh/dt
  = h₀ (40 391 N·m·s); apagamento → reacende 46,9 s depois do reparo; perda de 50 %: N1 60,5 % (idle 21 + metade da
  faixa), EGT +75 °C sobre a linha de operação; fogo: aviso em 1 s, sino, motor segue até puxar a manopla, garrafa
  (com esta semente a segunda) apaga.
- **Cenários** (`ScenarioRunnerTests`): borda de subida dispara uma vez, `repeat` rearma, `every` limita por
  `times`, pane intermitente repara sozinha; mesma semente → mesmo instante e mesma pane; o cenário "corte em V1"
  e o teste C# equivalente dão 901 amostras × 11 colunas e o estado final bit a bit iguais.
- **Menus** (`--ui-screenshot pause-engines`, `pause-failures`, `settings-engine-keys`, `settings-lever-axes`):
  Motores (737 e P-3C), Panes (instrutor), as ações novas no editor de teclas, os eixos por manete; 0 B por quadro.
- **Pendências:** *surge* e ingestão (as panes de trem, pneu, freio e combustível, EEC travado e reverso destravado
  foram feitas na [FECHA](FECHA-defeitos-das-frentes-concluidas.md) 3.1, `FailureEffectsTests`); panes no motor a pistão (os congelamentos do instrutor (`sim.freeze.*`), "salvar como cenário", o menu Cenários e as
  ações de clima (rajada, METAR) nos cenários foram feitos na FECHA 3.2, `InstructorScenarioTests`; o conversor de roteiros do JSBSim na FECHA 3.3, `JsbsimScriptConverterTests`); a calibração de detentes
  só aparece com um pacote que tenha detentes (o A320); `OnReset` implementado só no `EngineFire.cs` (os atuadores
  dos scripts e os estados de atraso dos componentes ainda não voltam ao avião novo: pesquisa 08 §10). Revisão de
  2026-10-16: as pendências do escopo desta frente estão na [FECHA](FECHA-defeitos-das-frentes-concluidas.md) §3 e
  item 1.6; *surge* e ingestão ficam com a [M1](M1-turbofan-completo.md); panes no motor a pistão esperam um pacote a
  pistão (os de pistão foram arquivados em 2026-10-15).

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | O barramento continua com `controls.throttle.N` e `controls.reverser.N` (0..1) por motor; detentes e TLA vêm de um bloco novo do pacote (`cockpit.thrustLevers`) | Nada no FDM muda; 5 pacotes já usam esses nomes |
| 2 | Comandos de motor por **seleção** (como MSFS/X-Plane: E+1…4) **e** ações dedicadas por alavanca; os eixos ganham `Throttle1..4` e `Reverser1..4` | Teclado, joystick de um eixo e quadrantes de 2/4 alavancas cobertos pelo mesmo código |
| 3 | Os controles de partida (start lever, ENG MASTER, condition lever, start switch, ENG MODE) são declarados pelo pacote em `cockpit.engineControls`, por tipo (detente, interruptor momentâneo, seletor) | Cada fabricante tem os seus; o motor de entrada não pode conhecer "737" ou "A320" |
| 4 | Uma pane é **estado do componente que a sofre**, publicado e comandado no barramento como `failures.<sistema>.<item>.<modo>`; o pacote lista as que existem num catálogo `failures.json` | O pitot entupido erra a leitura sem tocar a TAS; o IOS, os cenários e os testes usam o mesmo caminho |
| 5 | O agendamento de panes (agora, em t, a uma velocidade/altitude, aleatória por MTBF) e os cenários JSON vivem em `WingSim.Simulation` e rodam no passo fixo; o menu só edita | Determinismo (A0 §5) e testes sem GPU |
| 6 | O menu do IOS entra depois da troca para Vulkan, nas fontes compartilhadas de `Game/Menus` | O DesktopGL está congelado; a lógica pode ser escrita e testada antes |

## 1. O que existe

- `src/WingSim.Engine/Input/FlightInput.cs:177-197`: todas as manetes recebem o mesmo valor ("the first one is the
  reference"); o reverso é uma tecla binária que escreve 1 em todos.
- `Bindings/InputAction.cs:19-23`: só `ThrottleIncrease/Decrease/Idle/Toga` e `Reverse`.
- `Bindings/InputBinding.cs:137-146`: `FlightAxis` tem um único `Throttle`.
- `Input/CockpitLayout.cs:42-43, 92-100`: conta as manetes pelo barramento; não sabe de detentes nem de alavancas de
  partida.
- Pacote: `src/WingSim.Packages/PackageDocuments.cs:80-116` (`CockpitSection`: `engines`, flaps, trim).
- Variáveis de partida existentes:
  - 737 (e o 707/KC-135, arquivados na *tag* `aircraft-archive-2026-10-15`) (`data/aircraft/*/variables.json`): `controls.engine.N.fuel_control` (0 CUTOFF, 1 IDLE) e
    `controls.engine.N.start_switch` (0 GND, 1 OFF, 2 CONT, 3 FLT);
  - P-3C/E-2D (arquivados): `controls.engine.N.condition` (0 FEATHER … 3 AIR START) e `controls.engine.N.start` (botão).
- Componentes de motor já leem tudo por motor (`TurbofanDefinition.cs:174-196`: `throttleVar`, `reverserVar`,
  `startSwitchVar`, `fuelControlVar`, `starterAirVar`…); a física do empuxo assimétrico está validada
  (`B737EngineOutTests`).
- Pane hoje: só os blocos `Sdk/Control/Actuator.cs:4-17` (`ActuatorFailure`: `Zero`, `Hardover`, `Stuck`), sem uso
  pelos scripts. Sensores (`Sdk/Control/Sensor.cs`) sem modo de pane. Dano estrutural como travas `damage.*`.

## 2. Entrada por motor

### 2.1 Pacote: `cockpit.thrustLevers` e `cockpit.engineControls`

```jsonc
"cockpit": {
  "engines": 2,
  "thrustLevers": {
    // Posições do barramento (0..1 na faixa à frente; o reverso é controls.reverser.N 0..1).
    // A320 (TLA em graus, FCOM DSC-70 [verificar]): IDLE 0°, CL 25°, FLX/MCT 35°, TOGA 45°; reverso até −20°.
    "tlaRange": [0, 45], "reverseTlaRange": [0, -20],
    "detents": [ { "name": "IDLE", "at": 0.0 }, { "name": "CL", "at": 0.556 },
                 { "name": "FLX/MCT", "at": 0.778 }, { "name": "TOGA", "at": 1.0 } ],
    "detentCapture": 0.02,          // ±2 % da faixa: a alavanca "cai" no detente
    "reverseRequiresIdle": true,    // trava do reverso: só a partir de IDLE
    "autothrottle": "fixed"         // "fixed" (Airbus: alavancas não se movem) | "driven" (Boeing: o A/T move as manetes)
  },
  "engineControls": [
    { "var": "controls.engine.{n}.master", "kind": "toggle", "labels": ["OFF", "ON"], "label": "ENG {n} MASTER" },
    { "var": "controls.engine.mode", "kind": "selector", "labels": ["CRANK", "NORM", "IGN/START"], "perEngine": false }
  ]
}
```

- 737: sem `detents` (manete livre), `autothrottle: "driven"`, `engineControls` com `fuel_control` (toggle
  CUTOFF/IDLE) e `start_switch` (seletor GND/OFF/CONT/FLT, com retorno de GND para OFF pelo componente).
- Turboélices: `condition` como seletor de 4 posições e `start` como `"kind": "momentary"`.
- Validação na carga (como as variáveis de animação em `Simulation/AircraftInstance.cs:46-50`): toda variável citada
  existe no barramento.

### 2.2 Ações e eixos novos

`InputAction` (persistidas por nome; acrescentar não quebra `settings.json`):

| Ação | Padrão | Efeito |
|---|---|---|
| `EngineSelect1..4`, `EngineSelectAll` | E+1…4 (acorde: E, depois o número em até 1 s), E+E = todos | define o conjunto selecionado; `ThrottleIncrease/Decrease/Idle/Toga/Reverse` agem só nele |
| `Throttle1Increase…Throttle4Decrease` (8) | sem tecla | ação direta por alavanca (botões de quadrante) |
| `ThrottleDetentUp/Down` | Shift+PageUp/PageDown passam a pular de detente onde houver `detents` (hoje: idle/TOGA) | A320: IDLE→CL→FLX/MCT→TOGA |
| `Reverse1..4` (mantidas) e `ReverseToggleSelected` | — | reverso por motor |
| `EngineControlNext/Prev{1..4}` e `EngineControlToggle{1..4}` | sem tecla; o menu de motores (§2.4) cobre o teclado | percorre o primeiro `engineControls` de cada motor |

`FlightAxis`: `Throttle1..4`, `Reverser1..4` (eixos separados de quadrantes como o Airbus TCA). O `Throttle` atual
continua e move as alavancas selecionadas.

Calibração de detentes por eixo, em Configurações → Controles:
- o usuário encosta a alavanca física em cada detente;
- a configuração grava os valores brutos;
- a curva vira um mapa linear por partes bruto → posição do pacote, com a zona de captura;
- um quadrante sem detentes usa o mapa linear de hoje.

### 2.3 `FlightInput` por alavanca

- Estado por alavanca: `_lever[i]`, `_axisActive[i]`, a máscara de seleção `_selected`.
- Incrementar/decrementar soma ao valor **de cada alavanca selecionada**. A assimetria é preservada; hoje a primeira
  manete é copiada para as outras.
- A regra de "o eixo só assume quando se move" (`ThrottleTakeover`, `FlightInput.cs:27, 184-191`) passa a ser por
  alavanca.
- Detente: depois de mover, se |pos − detente| < `detentCapture`, a alavanca vai ao detente. Um eixo calibrado
  dispensa a captura.
- Reverso:
  - com `reverseRequiresIdle`, `controls.reverser.N` só sobe se `controls.throttle.N` ≤ 0,01;
  - teclado: a tecla mantida leva o reverso à posição máxima a 1/s e o solta a 2/s (como o freio);
  - eixo `ReverserN`: direto.
- `autothrottle: "fixed"` (Airbus): o A/THR escreve o comando de empuxo em outra variável (`fadec.athr.*`, frente A5);
  a entrada nunca move a alavanca sozinha. Com `"driven"`, o A/T escreve `controls.throttle.N`, e a entrada só
  assume quando o piloto mexe (*override*, como no 737).
- Alocação zero; vetores dimensionados na construção para `Engines`.

### 2.4 HUD e menu de motores

- O HUD de dados (`Engine/UI/FlightDataHud.cs`) mostra a seleção ("ENG 1+2") e o detente atual (frente E4, que
  substitui este HUD).
- O menu de pausa ganha **Motores**: por motor, os controles de `engineControls` (partida a frio pelo teclado sem
  decorar teclas).

## 3. Panes como estado dos componentes

### 3.1 Contrato no barramento

- Cada pane é uma variável `failures.<sistema>.<item>.<modo>`:
  - registrada **por quem a implementa** (componente C# ou script do pacote), com dono, unidade `"enum"` ou
    `"ratio"` e descrição;
  - 0 = sem pane;
  - um modo de severidade contínua usa 0..1 (p. ex. `failures.engine.1.thrust_loss` = fração perdida).
- `failures.json` do pacote (lido por `Packages`) é o catálogo para o IOS:
  - grupos e rótulos, com o capítulo ATA;
  - variável, valores possíveis, o que aparece no cockpit;
  - se a pane é reparável em voo (p. ex. reset de disjuntor).
  - A carga valida que toda variável existe, como faz com as animações.
- Ninguém aplica efeito "por fora". Um gerador com pane deixa de alimentar a barra, e a barra apaga o que depende dela.

### 3.2 Blocos do `Sdk/Control`

| Bloco | Hoje | A1 acrescenta |
|---|---|---|
| `Actuator` | `Zero`, `Hardover`, `Stuck` | `Floating` (sem pressão: segue a carga aerodinâmica, ver A3 §3.4), `SlowRate` (com fator), `Oscillating` (amplitude/frequência, para *runaway* oscilatório); `Failure` lido de um `VarRef` por conveniência: `actuator.BindFailure(Context.GetVar("failures.fctl.elevator.L.mode"))` |
| `Sensor` | sem pane | `SensorFailure`: `Frozen` (último valor), `Bias` (degrau), `Drift` (rampa), `Noise` (σ extra), `Railed` (fim de escala), `Erratic` (salto + ruído), `Invalid` (NCD: saída marcada inválida) e `Validity` de saída (`Normal`, `NoComputedData`, `FailureWarning`, como o SSM do ARINC 429). Necessário para distinguir "detectado falho" de "válido mas errado" (pesquisa A3 §2.6) |
| novo `Switchable` (fonte/consumidor elétrico ou hidráulico) | — | `Failure` = `Off`, `Degraded(k)`; usado pela A2/A3 |

### 3.3 Panes dos componentes C# (`FlightDynamics`)

`TurbofanComponent` (e, com os mesmos nomes, turboshaft e pistão onde fizer sentido):

| Modo | Variável | Física |
|---|---|---|
| Apagamento | `failures.engine.N.flameout` | combustão cessa; N2 cai pela `CoreRundownTau`; moinho de vento; reacendimento possível pelo envelope atual (`TurbofanComponent.cs` `UpdateState`) |
| Travamento | `failures.engine.N.seize` | N1 e N2 → 0 em ~2 s [est]; arrasto de fan travado: área de arrasto ≈ 2× a do moinho [est, ESDU 81009 como referência a conferir]; o momento angular h vai a zero com o torque de reação aplicado (a lacuna de `−dh/dt` do doc 10 §2.4 fecha aqui) |
| Fogo | `failures.engine.N.fire` | aviso `warnings.engine.N.fire`; EGT sobe [est]; o motor continua até corte de combustível; extinção por garrafas (`controls.engine.N.fire_handle`, `.agent.1/2`) com probabilidade de sucesso por garrafa [est] |
| Perda parcial | `failures.engine.N.thrust_loss` (0..1) | limita o N1 alcançável pelo EEC; EGT sobe para o mesmo N1 (degradação) |
| *Surge* / estol de compressor | `failures.engine.N.surge` | transiente: N1 oscila ±5 % a 2–5 Hz [est] por 2–5 s, EGT +50–150 °C [est], empuxo cai; recupera com a manete em marcha lenta |
| EEC/FADEC travado | `failures.engine.N.eec_hang` | N1 não segue a manete (mantém o último valor) |
| Reverso destravado em voo | `failures.engine.N.reverser_unlock` | a luva abre por sustentação aerodinâmica; empuxo reverso ou arrasto assimétrico (caso Lauda 004) |
| Ingestão (pássaro, granizo) | `failures.engine.N.ingestion` (0..1) | vibração alta (`engines.N.vibration`), perda parcial; acima de 0,7 apaga |

`LandingGearComponent`: `failures.gear.<strut>.jam_up` (não baixa), `failures.gear.<strut>.tyre_burst`
(raio de rolamento e atrito), `failures.brakes.<strut>.loss`.
`MassModel`: `failures.fuel.<tank>.leak_kgps` (vazamento), `failures.fuel.pump.<name>` (bomba parada, a sucção já
existe).
`AeroSurfaceComponent`: nenhuma pane própria; recebe a posição da superfície do script, que recebe a pane do atuador.

### 3.4 Panes dos sistemas dos pacotes (scripts)

Os scripts registram as suas com `Context.DefineVar("failures....")`:
- hidráulico: bomba, vazamento, PTU;
- elétrico: gerador, barra, TR;
- sangria: válvula;
- computadores: ELAC/SEC/FAC no A320 (frente A3);
- sensores: pitot, estática, AoA, ADR (frente A4).

O catálogo `failures.json` dá a cada uma o rótulo do cockpit.

## 4. Agendamento e cenários (`WingSim.Simulation`)

### 4.1 `FailureScheduler`

- Lista de panes armadas. Cada uma tem:
  - variável e valor;
  - gatilho: `Now`, `AtTime(t)`, `When(condição)`, `RandomWithin(t0, t1)` ou `Mtbf(horas)`;
  - duração opcional (panes intermitentes).
- Roda no início do passo fixo, antes dos scripts (passo 0.5 do `AircraftEntity.Step`).
- O aleatório usa `CounterRng.Mix(seed ^ step)`: repetível (A0 §5).
- Reparar = escrever 0, se o catálogo diz `repairable`, ou ao recolocar o avião (`FlightComponent.Repair`).

### 4.2 Formato de cenário (`*.scenario.json`)

Inspirado no `FGScript` do JSBSim (`references/jsbsim/scripts/*.xml`: `<event>` com `<condition>`, `<set>`, `<delay>`,
`persistent`), com nomes do WingSim:

```jsonc
{
  "schema": "wingsim.scenario/1",
  "name": "V1 cut, SBGR 10L, hot day",
  "aircraft": "a320-214",                    // id do pacote
  "start": { "airport": "SBGR", "runway": "10L", "position": "lineup", "utc": "2026-01-15T17:00:00Z",
             "state": "runway" },              // startStates do pacote
  "weather": { "metar": "SBGR 151700Z 09012KT 9999 FEW040 32/18 Q1012" },
  "loadsheet": { "grossMassKg": 72000, "cgPctMac": 28 },
  "seed": 42,
  "events": [
    { "id": "cut",
      "when": { "all": [ { "var": "airdata.ias_kt", "ge": 140 }, { "var": "gear.main.L.wow", "eq": 1 } ] },
      "do": [ { "set": "failures.engine.1.flameout", "value": 1 } ] },
    { "id": "pf", "after": { "event": "cut", "seconds": 2 },
      "do": [ { "ramp": "controls.yaw", "to": -0.6, "seconds": 1.5 } ] },
    { "id": "gusts", "when": { "time": 30 }, "repeat": { "every": 20, "times": 3 },
      "do": [ { "weather": "gust", "speedKt": 15, "durationS": 3 } ] },
    { "id": "random", "do": [ { "randomFailure": { "pool": ["failures.hydraulic.*"], "within": [60, 600] } } ] }
  ],
  "record": { "rateHz": 20, "vars": ["airdata.ias_kt", "attitude.*", "engines.*.n1_pct", "failures.*"] },
  "end": { "when": { "any": [ { "var": "airdata.ias_kt", "le": 5 }, { "time": 900 } ] } },
  "expect": [ { "var": "motion.track_deg", "within": [95, 105], "at": "end" } ]   // usado pelos testes
}
```

Semântica:
- uma condição dispara na **borda de subida**;
- `repeat` rearma na borda de descida ou por período;
- `after` encadeia eventos;
- `ramp` interpola linearmente no passo fixo;
- curingas (`*`) são resolvidos na carga para listas de handles: nada de busca por nome no laço.

O `ScenarioRunner` (Simulation) executa sem jogo. O mesmo arquivo:
- roda num teste (`--scenario` no `SimHarness`);
- roda no jogo, pelo menu Cenários;
- grava o traço CSV de `record`, que é o embrião do gravador da A7.

Conversor: `fgimport script` (`tools/fgimport/ScriptConverter.cs`; FECHA 3.3) traduz um roteiro do JSBSim
(`scripts/*.xml`) para reaproveitar casos de teste. Só os comandos com equivalente; o resto é listado no cabeçalho do
arquivo gerado. Planejado como `tools/scenarios/jsbsim_script_to_json.py`; ficou em C# no importador da A2 porque lê o
mesmo XML do JSBSim e assim o teste converte e voa o roteiro no mesmo processo, sem Python nem arquivo gerado em git.

## 5. Menu do instrutor (IOS) de panes

`Game/Menus/FailuresMenu` (depois do Vulkan; a lógica é o `FailureScheduler`):
- árvore por grupo ATA a partir de `failures.json`;
- por pane: **Agora**, **Armar** (tempo, IAS, altitude, fase de voo), **Aleatória** (janela), **Reparar**;
- lista de armadas com contagem regressiva;
- "Limpar todas" e "Salvar como cenário", que gera o JSON do §4.2 com o estado atual;
- congelamentos de instrutor (posição, altitude, combustível) no mesmo menu, ligados a variáveis
  `sim.freeze.position|altitude|fuel` lidas pela `SimulationSession`.

## 6. Entradas e saídas no barramento (resumo)

| Família | Produtor | Unidade |
|---|---|---|
| `controls.throttle.N`, `controls.reverser.N` | entrada, A/T | razão 0..1 |
| `controls.engine.N.*`, `controls.engine.mode` | entrada, menu de motores | enum |
| `input.engine_select` | entrada | máscara de bits (diagnóstico, HUD) |
| `failures.*` | componentes e scripts (registro); IOS, cenário e agendador (escrita) | enum/razão |
| `warnings.engine.N.fire`, `engines.N.vibration` | turbofan | bool, unidades de vibração (0–5, escala do EICAS) |
| `sim.freeze.*` | IOS | bool |

## 7. Testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `EngineSelectMovesOnlySelectedLevers` | `InputBindingsTests` (ou novo `FlightInputTests`) | com E+2 e PageUp por 1 s, só a alavanca 2 sobe 0,35; a 1 não muda |
| `PerLeverAxesOverrideTheCommonAxis` | idem | eixo `Throttle2` move só a 2; eixo comum move as selecionadas |
| `DetentCaptureAndCalibration` | idem | posição bruta a 1 % do detente CL vira exatamente 0,556; calibração por partes é monotônica |
| `ReverseNeedsIdle` | idem | reverso não sobe com alavanca a 0,2 |
| `AsymmetricThrustYawsAndRollsTowardTheIdleEngine` | `B737EngineOutTests` (e o equivalente A320 quando houver pacote) | doc 10 §2.1 b: 250 KIAS/10 000 ft, mãos livres, YD off; após 5 s, r e β para o motor em marcha lenta, rolamento para o mesmo lado; magnitudes contra o 737 do JSBSim com o fator documentado |
| `EngineCutAtV1WindmillDragMatchesTheAfmGradient` | `B737EngineOutTests` | doc 10 §2.2: gradiente de 2º segmento ≥ 2,4 % com a margem do AFM, ±0,3 ponto |
| `SeizedEngineStopsAndDragsMoreThanWindmilling` | `B737EngineTests` | N1 < 1 % em 3 s; arrasto > moinho; torque de reação = I·dω/dt integrado ≈ h₀ (±5 %) |
| `SurgeRecoversAtIdle` | idem | EGT pico e N1 oscilando; com manete em marcha lenta, recupera em < 10 s |
| `ScheduledFailureFiresOnRisingEdgeOnce` | `ScenarioRunnerTests` | condição verdadeira por 10 s dispara uma vez; `repeat` rearma |
| `ScenarioAndCSharpTestGiveTheSameTrace` | idem | o cenário "corte em V1" e o teste C# equivalente dão traços bit a bit iguais (doc 10 §3.1) |
| `RandomFailuresAreRepeatable` | idem | mesma semente → mesmo instante e mesma pane |
| `FailureCatalogMatchesTheBus` | `B737PackageTests`/pacote A320 | toda variável de `failures.json` existe; toda `failures.*` registrada tem entrada no catálogo (aviso, não erro) |
| `SensorFailureModes` | `ControlBlockTests` | cada modo de `SensorFailure` com resposta analítica; `Validity` coerente |

## 8. Prioridade, custo, limites

- **Prioridade:** P0 (entrada) + P1 (panes), primeira frente de aeronave depois do A0.
- **Esforço:** entrada ~3 dias; contrato de panes + blocos ~3 dias; cenários + agendador ~4 dias; menu IOS ~3 dias
  depois do Vulkan.
- **CPU:**
  - entrada < 5 µs/quadro;
  - agendador: O(panes armadas) por passo, < 2 µs com dezenas;
  - cenário: condições pré-resolvidas, < 10 µs/passo.
- **Limites:** as panes de motor são fenomenológicas onde não há modelo termodinâmico (*surge*, fogo). Os números
  [est] ficam marcados até haver dados (relatórios de incidente, ICAO Engine Emissions Databank para o regime
  normal).

## 9. Arquivos que mudam

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Engine/Input/FlightInput.cs` | alavancas por motor, seleção, detentes, reverso por motor |
| `src/WingSim.Engine/Input/Bindings/InputAction.cs`, `InputBinding.cs` (`FlightAxis`), `InputBindings.cs` | ações e eixos novos, padrões |
| `src/WingSim.Engine/Input/CockpitLayout.cs` | `ThrustLevers`, `EngineControls` |
| `src/WingSim.Packages/PackageDocuments.cs` | `ThrustLeverSection`, `EngineControlDefinition`; `FailureCatalog` (`failures.json`) |
| `src/WingSim.Sdk/Control/Actuator.cs`, `Sensor.cs` | modos de pane novos, `Validity`, `BindFailure` |
| `src/WingSim.FlightDynamics/Propulsion/TurbofanComponent.cs` (+ turboshaft, pistão) | modos de pane; torque de reação do spool |
| `src/WingSim.FlightDynamics/GroundReactions/LandingGearComponent.cs`, `MassBalance/MassModel.cs` | panes de trem, pneu, freio, vazamento |
| novos em `src/WingSim.Simulation/` | `Failures/FailureScheduler.cs`, `Scenarios/ScenarioDocument.cs`, `Scenarios/ScenarioRunner.cs` |
| `src/WingSim.Game/Menus/` | `FailuresMenu`, `EnginesMenu`, `ScenariosMenu` (depois do Vulkan) |
| pacotes | `cockpit.thrustLevers/engineControls`, `failures.json` (737, depois A320 e os outros) |
| documentos | `docs/AIRCRAFT_PACKAGES.md` (blocos e `failures.json`), `docs/CODEMAP.md` (Input, Failures, Scenarios), READMEs de Engine, Sdk, Simulation, Packages; doc 10 §2.1/§3.1 |
