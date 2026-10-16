# A2 — Importador de sistemas JSBSim/FlightGear (`<system>`, `<flight_control>`, regras de propriedade) para o WingSim

Substitui a antiga A2 ("sistemas do 737"), depois da decisão do dono de 2026-10-14: o **A320 do FlightGear**
(família IDG/legoboyvdlp, GPL-2.0) é o avião principal.
- A física continua sendo a do WingSim: o modelo de voo é nosso, validado contra a Airbus e a EASA.
- Os sistemas e a lógica de cabine rodam no barramento e em scripts C#.

Esta frente define como a lógica de sistemas escrita em XML do JSBSim e do FlightGear entra no WingSim sem rodar
JSBSim nem Nasal, e como provar que o resultado é o mesmo.

**Situação (2026-10-14): implementada, com as pendências abaixo.** Os defeitos achados na revisão de 2026-10-16 foram
fechados na [FECHA](FECHA-defeitos-das-frentes-concluidas.md) §2 (2026-10-16): uma saída do grafo nunca cai numa
variável de outro produtor (`SystemGraph.Register` recusa; o mapa renomeia, `fg.engines.N.state`); as propriedades
*string* viram enumerações declaradas (as 4 regras do FMGC importadas) e as escritas em nós `int`/`long`/`bool` convertem
como o SimGear; o CG e as massas do grafo vêm do `MassModel` (nenhuma saída não finita); o custo caiu de 4,8 para
0,86–0,89 ms por segundo simulado (avaliação por eventos). As 729 entradas pendentes do texto abaixo são 694 hoje
(`systems/IMPORT.md`), produzidas pela A3, P1.1–P1.2, A5 e A6. Resultados medidos:
- **Runtime** (`src/WingSim.Systems`, `Runtime/SystemGraph`): todo componente do `FGFCS` (switch, fcs_function, as
  três formas de ganho, summer, deadband, os quatro filtros, pid/integrator, actuator, sensor, accelerometer, gyro,
  magnetometer, kinematic, angle, distributor, waypoint_heading/distance, linear_actuator) e toda regra do FlightGear
  usada (filter nos 13 tipos, flipflop RS/SR/JK/D/T/monostable, logic, pid-controller, pi-simple-controller,
  predict-simple), com `<enable>`, `update-interval-secs`, `initialize-to`, `feedback-if-disabled`, valores condicionais
  e expressões SGExpression. Blocos são `struct` num vetor, funções e condições *bytecode* de pilha (comparações do
  JSBSim fundidas com o desvio), **0 byte alocado por passo** (`SystemGraphAllocatesNothing`, o A320 inteiro).
- **Discretização e fases do JSBSim reproduzidas**: `RunIC` roda cada canal **duas vezes** (Initialize → Run, depois
  Run) com `simulation/channel-dt` = 0; um canal com `execrate` r roda nos quadros r, 2r… (`FGFCSChannel::Execute`), com
  dt = (1/120)·r; o filtro começa da entrada anterior (0), atuador e sensor deixam passar o primeiro quadro; tabelas com
  a ordem de interpolação do `FGTable` (`Core/Mathematics/LookupTable2D`, `LookupTableNd`).
- **Equivalência com o JSBSim** (JSBSim 1.3.2 do PyPI rodando os próprios XML do A320 num avião-esqueleto,
  `tools/validation/jsbsim/systems/run_jsbsim.py`, entradas sintéticas): **bit a bit em todos os quadros**:
  - `A320HydraulicMatchesJsbsimTrace` (77 saídas), `A320ElectricalMatchesJsbsimTrace` (228), `A320FadecLogicMatchesJsbsimTrace`
    (CFM56, 120): 60 s a 120 Hz cada, traços versionados (< 1 MB) em `tests/WingSim.Tests/Data/A320Systems`;
  - toda a parte JSBSim (25 arquivos, **2 394 saídas**): 300 s (36 000 quadros, semente 2) e 20 s (semente 1), erro
    máximo 0 em todas.
- **Cobertura do A320** (os 4 variantes importados): **27 arquivos `<system>`** (o 28º da contagem do §2 é
  `a320-fbw-rules.xml`, um PropertyList), 146 canais, **2 549 de 2 549 componentes**; **713 de 717 regras do FG** em 14
  arquivos (as 4 de fora comparam modos do FMGC com *strings*, "T/O CLB": o barramento não tem *strings*). Construções
  que o JSBSim ignora são ignoradas e relatadas (3 `<defualt>`, 34 nomes de quantização com barra, que o JSBSim não liga).
- **Pacote `data/aircraft/a320-214`** (A320-214 CFM; sem `package.json` ainda: o avião entra com o modelo de voo da A3):
  `systems/` com 25 grafos JSBSim (2 294 blocos) + 12 de regras (497), `interface.json`, `IMPORT.md`; `import/fg-property-map.json`
  com 35 entradas da física e dos controles; 3 653 propriedades; **729 entradas pendentes** (427 escritas pelo Nasal,
  116 pela cabine, 63 por instrumentos C++ do FG, 56 pelo núcleo do FG, 31 constantes do `-set.xml`, 23 sem escritor
  achado, 12 só lidas pelo Nasal, 1 XML); 28 escritas em subárvores de física do JSBSim, listadas para a A3 decidir
  (exportar pelo mapa ou manter internas).
- **Custo**: o A320 inteiro (2 791 blocos, ≈ 167 000 avaliações de bloco por segundo simulado: 60 canais a 120 Hz,
  bem acima das ~25 000 estimadas no §5) custa **≈ 20 µs por passo de 240 Hz em Release (≈ 4,8 ms de CPU por segundo
  simulado, ≈ 30 ns por bloco)**, a parte JSBSim ≈ 16 µs; ≈ 70 µs em Debug (`A320GraphTests.WholeA320SetCostPerSimulatedSecond`).
- **Integração**: `package.json` `systems` (`files`, `interface`); `AircraftInstance` registra as saídas antes dos
  scripts, resolve as entradas depois deles (um script pode produzir uma entrada pendente), roda as passagens de
  condição inicial depois do congelamento, executa o grafo antes dos scripts e o reinicia com eles
  (`PackageSystemsTests`). Aresta nova `Simulation → Systems` (`ArchitectureTests`, CODEMAP, READMEs).
- **Testes**: `SystemGraphTests` (componentes contra as fórmulas do JSBSim e respostas analíticas, *rate groups*,
  reset, erro de órfão), `PropertyRuleTests`, `PropertyMapTests`, `FgImportTests` (idempotência byte a byte, interface,
  o que o JSBSim e o FG ignoram, erro de escrita numa entrada da física, e: a importação versionada do A320 é a atual
  quando a fonte existe), `A320GraphTests`, `A320ImportValidationTests`.

Diferenças em relação a este documento:
- **Decisão 2 e §6 (`Sdk/Control`)**: os núcleos do runtime são os do JSBSim, escritos no `WingSim.Systems`, e não os
  blocos de classe do `Sdk/Control` com uma opção "jsbsim". O comportamento bit a bit (fases da primeira execução,
  coeficientes dinâmicos, ordem do atuador, o gatilho do PID) não cabe nos blocos do Sdk sem duplicá-los por dentro, e
  o §3.2 pede `struct` num vetor. Os blocos do Sdk ficam como estão (discretização exata, para scripts); a opção
  "jsbsim" neles não foi feita.
- **Validação**: os scripts ficam em `tools/validation/jsbsim/systems/` (como os da A1), não em `tools/fgimport/validate/`.
  As entradas são sintéticas (degraus aleatórios entre os limiares de cada entrada, só as entradas de que o sistema
  depende): ainda não há voo de A320 no WingSim para gravar (fonte primária do §4.2, depois da A3).
- **Regras do FG**: validadas só por testes unitários contra o código do FlightGear (não há FG rodando aqui); rodam num
  grupo de 60 Hz.
- **Órfãos**: uma entrada sem produtor continua erro de carga, salvo se o `interface.json` a declara `pending` com o
  valor inicial do FG; é essa lista (gerada) que as frentes A3/A5/A6 esvaziam.

Pendências:
- produtores C# das 729 entradas pendentes (o Nasal, por arquivo e frente, em `systems/IMPORT.md`; a A3 começa pelos
  painéis e pela lógica de `electrical.nas`, `hydraulics.nas`, `pneumatics.nas`, `fbw.nas`, `fuel.nas`, `fire.nas`,
  `APU.nas`, `brakesystem.nas`, `fadec-*.nas` e `AircraftConfig/acconfig.nas`; a A5 pelo `FMGC/*`; a A6 pelo `ECAM/*`);
- propriedades *string* do FG: o modo vertical do FMGC é uma enumeração do mapa (FECHA 2.2); os outros textos que o Nasal
  guarda entram como enumerações quando um bloco os comparar;
- as 28 escritas em subárvores de física (tanques, reverso, `inertia/*`): mapear com a A3;
- execução opcional a 240 Hz (`execrate` convertido em segundos); o custo (0,86–0,89 ms/s com a avaliação por eventos,
  FECHA 2.4) depende de quantas entradas mudam por passo: num voo com tudo variando, um compilador para IL ainda pode
  ser preciso;
- funções nomeadas, tabelas nomeadas e `<property apply=…>`/`#` (não usados pelo A320) não são publicados.

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | O importador gera um **grafo de sistemas em JSON** (`systems/*.json`, esquema `wingsim.systems/1`), executado por um runtime novo, `SystemGraph`, compilado na carga para um vetor plano de operações | Determinístico, sem alocação, validável contra o JSBSim componente a componente. Cumpre o "FCS definido em dados" do doc 10 §3.11 (F3) e o doc 09 F3 |
| 2 | Os componentes do JSBSim viram **os blocos do `Sdk/Control`** onde já existem (actuator, sensor, lag, washout, lead-lag, 2ª ordem, integrator, PID, kinematic) e operações novas onde não existem (switch, summer, gain, fcs_function, tabelas 2D/3D) | Um só conjunto de blocos testados analiticamente (`ControlBlockTests`) serve aos scripts e ao importador |
| 3 | A discretização de cada bloco reproduz **a do JSBSim** (Tustin nos filtros, retângulo/trapézio/AB2/AB3 no integrador) quando importado; os blocos nativos do `Sdk` mantêm a forma exata atual | Equivalência numérica com a referência; a escolha é registrada por bloco (`discretization: "jsbsim"`) |
| 4 | Nomes: caminho do FG → barramento por uma regra mecânica + uma **tabela de mapeamento por pacote** para tudo que cruza para a física ou vem dela | Os sistemas internos ficam com os nomes do FG reconhecíveis; o que é física usa os nomes do WingSim |
| 5 | Taxas: o `execrate` do canal vira um *rate group* do WingSim com o mesmo período físico (FG roda o JSBSim a 120 Hz; `execrate=8` = 15 Hz → a cada 16 passos de 240 Hz) | Preserva timers e filtros; o doc 10 §3.1 pedia *rate groups* |
| 6 | Nasal **não é importado**: a lógica de sistemas em Nasal é reescrita à mão em scripts C# (`AircraftScript`), com testes; o importador lista cada propriedade que só o Nasal escreve | Nasal é uma linguagem inteira; tradução automática geraria código ruim e não verificável |
| 7 | As regras de propriedade do FG (`<autopilot>`/`<property-rule>`: `filter`, `logic`, `flipflop`, `pid-controller`, `predict-simple`, expressões) entram no mesmo grafo, com operações próprias | O A320 usa 719 delas (FMGC, ECAM, PFD) |
| 8 | Validação: o JSBSim compilado offline (ou o pacote Python `jsbsim`, LGPL) roda os mesmos `<system>` num avião-esqueleto, com entradas gravadas, e os traços são comparados | A referência é o próprio código que o XML foi escrito para rodar |

## 1. O que existe

- Blocos: `src/WingSim.Sdk/Control/`:
  - `Actuator.cs` (lag, taxa ±, banda morta, histerese, bias, limites, panes);
  - `Filters.cs` (`LagFilter`, `WashoutFilter`, `FirstOrderFilter.LeadLag`, `SecondOrderFilter`, `Integrator`);
  - `Kinematic.cs`, `Pid.cs`, `Sensor.cs`, `SurfaceDrive.cs`;
  - testes analíticos em `tests/WingSim.Tests/ControlBlockTests.cs`.
- Barramento: `Sdk/Variables/VariableBus.cs`:
  - registro com unidade e dono, congelado depois da carga;
  - acesso por handle (`this[VarHandle]`).
- Scripts: `Sdk/Scripting/AircraftScript.cs`, hospedados por `Scripting/ScriptHost`, rodam a 240 Hz antes do FDM.
- Tabelas: só `Core/Mathematics/LookupTable1D`; não há 2D/3D (lacuna P2-14 do doc 10).
- JSBSim de referência: `references/jsbsim` (LGPL-2.1):
  - componentes em `src/models/flight_control/` (`FGSwitch`, `FGFCSFunction`, `FGActuator`, `FGFilter`, `FGGain`,
    `FGSummer`, `FGDeadBand`, `FGKinemat`, `FGPID`, `FGSensor`, `FGAngles`, `FGDistributor`, `FGWaypoint`,
    `FGAccelerometer`, `FGGyro`, `FGMagnetometer`, `FGLinearActuator`);
  - despachados em `src/models/FGFCS.cpp:540-600`;
  - canais com `execrate`/`execute` em `src/models/FGFCSChannel.h:58-148`;
  - funções em `src/math/FGFunction.cpp:303-871`;
  - condições em `src/math/FGCondition.cpp`.
- Política de licença (doc 06 §6, `CLAUDE.md`): ler e citar o JSBSim, nunca copiar código.
  - O **XML do A320** é GPL-2.0 (`assets/aircraft/FlightGear/A320-family/README.copyright.md`: "version 2 of the GNU
    General Public License").
  - Os dados derivados (JSON) herdam a GPL-2.0 e ficam com crédito no `CREDITS.md`.
  - Atenção: o texto da licença do A320 diz "version 2", não "or later". O WingSim é GPL-2.0-or-later; a obra
    combinada distribuída com o pacote A320 fica, na prática, sob GPL-2.0. Isso é compatível, mas registrar no
    `CREDITS.md` do pacote.

## 2. Levantamento do A320 (`assets/aircraft/FlightGear/A320-family/Systems`)

Feito com um script de leitura dos 45 XML. Números exatos do checkout atual.

### 2.1 Arquivos

- **28 arquivos `<system>` do JSBSim**, carregados por `FDE/A320-200-CFM.xml:17-41` (e equivalentes por variante).
  São 146 canais e ~2 590 componentes. Os maiores:
  - `a320-fwc.xml` (416 componentes: 296 switch, 119 actuator usados como temporizadores);
  - `a320-indicators.xml` (246 switch);
  - `a320-fbw.xml` (222);
  - `a320-electrical.xml` (217);
  - os três FADEC (100/100/155);
  - `a320-fcs.xml` (124);
  - `a320-cockpit.xml` (123, quase todos `lag_filter` de animação de interruptores);
  - `a320-adr.xml` (113, com 34 `sensor`);
  - `a320-pneumatic.xml` (112);
  - `a320-spoilers.xml` (83);
  - `a320-fuel.xml` (82);
  - `a320-aircond.xml` (79);
  - `a320-hydraulic.xml` (77).
- **15 arquivos `PropertyList` do FlightGear**:
  - 9 grupos `<autopilot>` (`A320-main.xml:233-258`): `a320-fbw-rules`, `fmgc-drivers`, `fmgc-roll-yaw`,
    `fmgc-pitch`, `fmgc-thrust`, `core-rules`, `upper-ecam`, `lower-ecam`, `pfd`;
  - 2 `<property-rule>`: `sound-common`, `ecam-proprules`;
  - configuração de instrumentos C++ do FG (`instrumentation.xml`, `pitot-static.xml`);
  - gravador (`flight-recorder.xml`);
  - som (`cfm56-sound.xml`, `leapx-sound.xml`, `v2500-sound.xml`; ver E2).

### 2.2 Componentes JSBSim usados (contagem)

| Componente | N | Bloco do WingSim |
|---|---|---|
| `switch` | 1 334 | novo `SwitchOp` (testes com lógica AND/OR aninhada, `value` constante ou propriedade, `default`) |
| `fcs_function` | 513 | novo `FunctionOp` (árvore de expressão compilada, §3.3) |
| `actuator` | 289 | `Actuator` (+ `rate_limit sense="incr/decr"` como `RateIncrease/RateDecrease`, já existentes) |
| `lag_filter` | 193 | `LagFilter` em discretização Tustin |
| `pure_gain` | 128 | `GainOp` |
| `summer` | 39 | `SummerOp` (bias, `clipto`) |
| `sensor` | 34 | `Sensor` |
| `aerosurface_scale` | 6 | `GainOp` com `domain`/`range` |
| `pid` | 5 | `Pid` (com `trigger` de anti-windup e o integrador do JSBSim) |
| `scheduled_gain` | 3 | `GainOp` com tabela |
| `washout_filter` | 2 | `WashoutFilter` (Tustin) |
| `kinematic` | 2 | `Kinematic` (`traverse`/`setting`) |
| `lead_lag_filter` | 1 | `FirstOrderFilter` |
| não usados: `deadband`, `second_order_filter`, `integrator`, `angle`, `distributor`, `waypoint_*`, `accelerometer`, `gyro`, `magnetometer`, `linear_actuator` | 0 | implementar mesmo assim (outros aviões do FG: MD-11, MD-80, 777) |

Construções dentro deles:

| Construção | Contagem |
|---|---|
| `<test>` (condições de switch) | 2 719 |
| `<default>` | 1 325 |
| `<rate_limit sense=…>` | 416 |
| `<clipto>` | 132 |
| `<quantization>` | 34 (sensores) |
| `<lag>` | 18 |
| tabelas `table` | 264: 1D, 68 com coluna (2D) e 18 com `lookup="table"` (3D); 59 `tableData` com `breakPoint` |
| operações de função | product 270, max 221, min 190, difference 173, sum 171, quotient 147, ifthen 89, eq 56, pow 37, gt 21, floor 21, abs 10, lt 9, nq 8, ge 8, interpolate1d 6, le 5, and 5, or 4, toradians 4, cos 4, sqrt 2, sin 1, not 1, log10 1 |
| canais com `execrate` | 8 → 62 canais; 16 → 12; 4 → 5; 2 → 7; padrão (1) → 60 |
| `execute=` (canal condicional) | 2 |

### 2.3 Regras de propriedade do FG (`PropertyList`)

| Elemento | N |
|---|---|
| `filter` | 579, por tipo: `gain` 532, `noise-spike` (limitador de taxa) 24, `exponential` 18, `derivative` 3, `moving-average` 2 |
| `flipflop` | 107 |
| `logic` | 13 |
| `predict-simple` | 11 |
| `pid-controller` | 5 |
| `pi-simple-controller` | 2 |

Dentro delas, usadas como entradas com condições: `<expression>` 148, `<condition>` 161, `<table>` 111, `<enable>` 21,
`<update-interval-secs>` 36, `<period>` 22.

### 2.4 Propriedades

- ~1 040 caminhos distintos citados nos `<system>`. Por raiz:
  - `systems/*` 1 285 citações (fadec 351, fbw 149, navigation 129, acconfig 112, electrical 110, air-conditioning 82,
    fcs 82, pneumatics 66, fuel 50, hydraulic 44…);
  - `controls/*` 157; `ECAM/*` 107; `engines/*` 86; `instrumentation/*` 74;
  - propriedades internas do JSBSim: `propulsion` 39, `fcs` 28, `inertia` 25, `velocities` 13, `aero` 7, `attitude` 7,
    `position` 7, `gear` 7…
- As internas do JSBSim são as que precisam de mapeamento para as saídas da física do WingSim (§3.4).

### 2.5 O que só o Nasal faz (reescrever em C#)

`Nasal/` tem ~36 mil linhas. Para a lógica de sistemas:

| Arquivo | Linhas | Destino |
|---|---|---|
| `Systems/fire.nas` | 811 | script C# `Fire` (detecção, garrafas, testes) |
| `Systems/brakesystem.nas` | 442 | parte vai para o `LandingGearComponent`/`BrakeModel` (temperatura já existe); a lógica de BSCU (alternado, autobrake A320) em script |
| `Systems/APU.nas` | 364 | script `Apu` + componente de turbina da APU (A3 §4) |
| `Systems/fbw.nas` | 330 | **escolhe a lei** (`/it-fbw/law`, `/it-fbw/yaw-law`) a partir de panes de computador, IR, hidráulico e elétrico: vira o script `FlightControlLaws` da A3 |
| `Systems/fadec-common.nas` + `-cfm` + `-iae` | 674 | script `Fadec` (modos, A/THR, alpha floor) |
| `Systems/electrical.nas`, `hydraulics.nas`, `pneumatics.nas`, `fuel.nas`, `engines.nas` | 246 / 233 / 224 / 103 / 166 | inicialização, painéis e testes; a física está no XML |
| `ECAM/ECAM-logic.nas`, `ECAM-messages.nas` | ~150 kB / ~77 kB | FWC/ECAM em C# (frente de alertas, A6) |
| `FMGC/*`, `MCDU/*` | ~10 mil linhas | FMS (frente A5); fora desta frente |
| `Displays/*`, canvas dos instrumentos | — | frente E3 |
| `view-controller.nas`, `shake.nas`, `property-tree-setup.nas`, `save.nas`, `Autopush/` | — | descartados ou substituídos por funções do WingSim (câmera, *motion cueing* físico, empurrador como força externa, doc 10 §3.13) |

O importador gera um relatório: cada propriedade lida pelo XML e escrita só por Nasal vira uma linha "entrada
órfã". Cada uma precisa de um produtor C# ou de um valor constante declarado.

## 3. O formato e o runtime

### 3.1 `systems/*.json` (`wingsim.systems/1`)

```jsonc
{
  "schema": "wingsim.systems/1",
  "source": "A320-family/Systems/a320-hydraulic.xml @ <commit>",  // rastreabilidade
  "baseRateHz": 120,                    // a taxa do FDM para a qual o XML foi escrito (FG)
  "channels": [
    { "name": "Power Transfer Unit", "everyBaseFrames": 8, "enable": null,
      "blocks": [
        { "op": "switch", "out": "systems.hydraulic.ptu.active",
          "default": 0,
          "tests": [ { "value": 1, "all": [ "systems.hydraulic.green_psi - systems.hydraulic.yellow_psi gt 500" ] } ] },
        { "op": "actuator", "out": "systems.hydraulic.ptu.rpm_norm", "in": "systems.hydraulic.ptu.active",
          "rateUp": 0.5, "rateDown": 1.0 }
      ] }
  ]
}
```

- Uma operação = `op`, saída, entradas (nomes do barramento ou constantes), parâmetros.
- As condições guardam a forma textual do JSBSim (legível, `property op value|property`) e são analisadas na carga.
- `source` aponta o arquivo e o commit de origem; o `CREDITS.md` do pacote cita a fonte.

### 3.2 `SystemGraph` (runtime)

- Projeto novo `src/WingSim.Systems` (depende de `Core` e `Sdk`; referenciado por `Simulation`). Nenhuma dependência
  de MonoGame. Aresta nova na tabela da `ArchitectureTests` e no CODEMAP.
- Carga:
  - resolve todos os nomes para `VarHandle`;
  - registra as saídas no barramento (dono = arquivo do sistema);
  - compila cada bloco para uma `struct` num vetor;
  - compila as funções para bytecode de pilha em `double[]`/`int[]` (sem árvores de objetos nem delegates por nó).
- Execução:
  - `SystemGraph.Step(dt)` roda no passo 1 do `AircraftEntity.Step`, logo antes dos scripts, na ordem do arquivo de
    pacote;
  - cada canal tem seu contador de *rate group*: roda com `dt × período` quando o contador vence, como
    `FGFCSChannel.h:125-134`;
  - a ordem dentro do canal é a do XML (o JSBSim executa em ordem; um bloco lê o valor do passo anterior quando a
    fonte vem depois).
- Alocação zero no passo.
- Período em passos de 240 Hz: `round(240 / baseRateHz × execrate)`:
  - 120 Hz × execrate 8 = 15 Hz → 16 passos;
  - execrate 1 → 2 passos (120 Hz).
  - O `dt` passado aos blocos é o período real. Um sistema importado pode opcionalmente rodar a 240 Hz (`execrate`
    convertido em período em segundos); a validação usa a taxa de origem.

### 3.3 Semântica por bloco (o que precisa ficar igual ao JSBSim)

| Bloco | Pontos de atenção |
|---|---|
| `switch` | primeiro `test` verdadeiro vence; `logic` padrão AND; `value` pode ser propriedade; operadores `eq ne lt le gt ge == != < <= > >=`; testes aninhados; propriedade com sinal `-prop` |
| `fcs_function` | todas as operações de `FGFunction.cpp:382-871` usadas (§2.2); `ifthen`, `switch` (índice), `interpolate1d`; `table` 1D/2D/3D com `breakPoint`; `clipto` com `cyclic`; `random`/`urandom` com semente determinística (A0 §5) |
| `actuator` | ordem: lag → rate (± por `sense`) → deadband → hysteresis → bias → clip; `fail_zero/fail_hardover/fail_stuck` como propriedades; `delay` em quadros. O `Actuator` do `Sdk` usa outra ordem (pane → lag → taxa → deadband → histerese → bias → limites); a diferença é só onde entra a pane. Conferir em `FGActuator.cpp` e alinhar |
| filtros | coeficientes de Tustin como em `FGFilter.cpp` (c1…c6); `trigger` zera o estado |
| `pid` | `type` rect/trap/ab2/ab3, `trigger` (anti-windup) e `pvdot` |
| `sensor` | ordem de `FGSensor.cpp`: lag → noise → drift → quantização → bias → delay → gain; o ruído usa o gerador determinístico do `Sensor` do `Sdk`, não o do JSBSim. A validação desliga o ruído (`noise` = 0) ou compara estatística |
| `kinematic` | `traverse` com `setting`/`time`, `noscale` |
| regras do FG | `filter type=gain` com lista de `<input>` condicionais (a primeira com condição verdadeira vence), `<min>/<max>`, `<period>` (cíclico), `<enable>`, `update-interval-secs`; `noise-spike` = limitador de taxa; `exponential` = lag de 1ª ordem discreto do FG; `flipflop` RS/JK/D/T/monostable; `logic` com `<and>/<or>/<not>/<less-than>…`; `predict-simple` (extrapolação linear por derivada filtrada); expressões SGExpression (`<sum>`, `<product>`, `<dif>`, `<div>`, `<table>`, `<abs>`, `<clip>`, `<min>`, `<max>`, `<property>`, `<value>`…) |

A semântica das regras do FG vem da documentação do FlightGear (`$FG_ROOT/Docs/README.autopilot`,
`README.property-rules`) e do código do simgear/flightgear (GPL). Citar, não copiar.
- O FG roda `<autopilot>` e `<property-rule>` por quadro ou por `update-interval-secs`, não no passo do FDM.
- No WingSim elas rodam num *rate group* fixo (60 Hz por padrão), declarado no JSON: determinístico.

### 3.4 Propriedades → barramento

Regra mecânica para o que é interno aos sistemas:
- tira a barra inicial e troca `/` por `.`;
- `-` vira `_`;
- índices do FG (base 0) viram números de motor/lado do WingSim (base 1): `engines/engine[0]/n2` →
  `engines.1.n2`, `systems/pitot[2]` → `systems.pitot.3`;
- maiúsculas viram minúsculas (`ECAM/warnings/...` → `ecam.warnings...`);
- propriedades do JSBSim sem barra inicial (relativas a `/fdm/jsbsim`) recebem o prefixo `fdm.` antes da tabela.

Tabela por pacote, `import/fg-property-map.json`, obrigatória para tudo que **cruza** com a física ou com a entrada:

| FG/JSBSim | WingSim | Conversão |
|---|---|---|
| `velocities/vc-kts`, `velocities/mach`, `aero/qbar-psf`, `aero/alpha-deg`, `aero/beta-deg` | `airdata.ias_kt`, `airdata.mach`, `airdata.qbar_pa`, `airdata.alpha_deg`, `airdata.beta_deg` | psf → Pa |
| `velocities/p-rad_sec`, `q-…`, `r-…`, `attitude/phi-rad`, `theta-rad` | `motion.p_dps`…, `attitude.roll_deg`… | rad → deg |
| `accelerations/n-pilot-z-norm` | `motion.pilot.load_factor` | sinal |
| `inertia/weight-lbs`, `inertia/cg-x-in` | `mass.total_kg`, `mass.cg_pct_mac` (novo, doc 10 §3.10) | lb → kg; in → %MAC |
| `propulsion/engine[0]/n2`, `/engines/engine[0]/n1` | `engines.1.n2_pct`, `engines.1.n1_pct` | — |
| `gear/unit[1]/WOW` | `gear.main.L.wow` | — |
| `fcs/elevator-pos-rad`, `fcs/left-aileron-pos-rad`, `fcs/spoiler…` | `surfaces.elevator.L.deg`, `surfaces.aileron.L.deg`, `surfaces.spoiler.L{n}.deg` | rad → deg; convenção de sinal do `CLAUDE.md` (bordo de fuga para baixo positivo) |
| `/controls/flight/aileron`, `elevator`, `rudder` | `controls.roll`, `controls.pitch`, `controls.yaw` | sinais |
| `/controls/engines/engine[0]/throttle`, `cutoff-switch` | `controls.throttle.1`, `controls.engine.1.master` | inversão do corte |
| `/instrumentation/*` (instrumentos C++ do FG) | saídas dos sensores e instrumentos da frente A4 | — |

Regras:
- toda entrada sem produtor (nem mapa, nem bloco, nem script) é **erro de carga**, com a lista;
- toda saída que escreve numa propriedade interna do JSBSim (aerodinâmica, propulsão) é erro também: no WingSim
  essas grandezas são da física.

Unidades:
- grandezas internas de sistemas (psi, kt, °C, `-norm`) mantêm a unidade do FG no nome e no rótulo do barramento,
  como as indicações de cabine que já existem (`engines.N.ff_kgph`, `egt_c`);
- o que entra na física é convertido para SI no mapa.

### 3.5 Ferramenta do importador

`tools/fgimport` (console C#, referencia `WingSim.Systems` para validar o resultado):
- `fgimport systems <FDE.xml> <A320-main.xml> --map import/fg-property-map.json --out data/aircraft/a320-214/systems/`;
- relatório `systems/IMPORT.md`: componentes por tipo, construções sem suporte, entradas órfãs (Nasal),
  propriedades mapeadas, saídas para a física bloqueadas;
- idempotente: a reimportação de um commit novo do FG gera um *diff* revisável.

## 4. Validação contra o JSBSim

### 4.1 Corredor de referência

- `tools/fgimport/validate/run_jsbsim.py` usa o pacote Python `jsbsim` (LGPL-2.1, rodas binárias no PyPI; não exige
  compilar). Alternativa: compilar `references/jsbsim` offline com CMake, num momento de máquina livre.
- Um avião-esqueleto (`validate/skeleton.xml`) tem massa, nada de aerodinâmica, os mesmos `<system file=…>` e
  `<propulsion>` vazio.
- As propriedades que viriam do FG, do Nasal ou da física são **forçadas** a cada passo a partir de um CSV de entradas.
- Passo de 1/120 s; grava todas as saídas dos sistemas em CSV.

### 4.2 Entradas gravadas

- Fonte primária: um voo do próprio WingSim (decolagem, subida, cruzeiro, pane, pouso, cerca de 20 min).
  - O gravador da A1 (§4.2 `record`) grava as entradas mapeadas, já convertidas para os nomes e unidades do FG.
- Fonte secundária: sequências sintéticas por sistema (degraus, rampas, varredura de interruptores), geradas por
  `validate/stimuli.py`, para cobrir caminhos que um voo normal não exercita.

### 4.3 Critérios

| Classe de saída | Aceite |
|---|---|
| lógica (switch, flipflop, logic) | igualdade exata em 100 % das amostras, com o período do canal respeitado |
| aritmética e tabelas | |Δ| ≤ 1e-9·max(1, |x|) |
| filtros, atuadores, PID, kinematic | |Δ| ≤ 1e-6·escala da saída, na mesma taxa e mesma discretização |
| sensores | ruído desligado: como aritmética; ligado: média e σ dentro de 3σ/√N |
| tempo | eventos (transições de switch) no mesmo quadro de 120 Hz |

Divergências conhecidas e documentadas, não falhas:
- os canais rodando em outra taxa (se o pacote optar por 240 Hz);
- propriedades escritas pelo Nasal que o C# reescreveu com outra lógica. Essas são comparadas no teste do script, não
  aqui.

### 4.4 Testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `JsbsimComponentSemantics` (um por tipo) | `tests/WingSim.Tests/Systems/SystemGraphTests.cs` | XML mínimo de cada componente → saída igual à fórmula do JSBSim (Tustin, rate ±, ordem do atuador, `clipto` cíclico, tabelas 2D/3D, condições aninhadas) |
| `FgPropertyRuleSemantics` | `Systems/PropertyRuleTests.cs` | `filter gain` com entradas condicionais, `noise-spike`, `exponential`, `flipflop` JK/RS/monostable, `predict-simple` |
| `ExecRateGroupsRunAtTheirPeriod` | `SystemGraphTests` | canal `execrate=8` a 120 Hz roda a cada 16 passos de 240 Hz com dt = 1/15 s |
| `PropertyNamesMapDeterministically` | `Systems/PropertyMapTests.cs` | regras de nome, índices base 1, erros de órfão e de escrita na física |
| `A320HydraulicMatchesJsbsimTrace` | `Systems/A320ImportValidationTests.cs` | traço gravado (CSV versionado, < 1 MB) igual pelo §4.3 |
| `A320ElectricalMatchesJsbsimTrace` | idem | idem |
| `A320FadecLogicMatchesJsbsimTrace` | idem | só as saídas lógicas e de limite (o motor físico é o nosso) |
| `SystemGraphAllocatesNothing` | `SystemGraphTests` com `AllocationAssert` | 0 bytes por passo com o A320 inteiro carregado |
| `ImportIsIdempotent` | `tools` (teste de ferramenta) | duas importações do mesmo commit dão JSON byte a byte igual |

## 5. Entradas e saídas, dependências, validade, custo

- **Barramento:**
  - saídas `systems.*`, `ecam.*`, `fmgc.*` (internas), com dono = arquivo do sistema;
  - entradas da física pelo mapa (§3.4).
- **Dependências:**
  - `WingSim.Systems` ← `Core`, `Sdk`;
  - `Simulation` → `Systems`;
  - o grafo de projetos ganha uma aresta (CODEMAP, `ArchitectureTests`, READMEs);
  - `Core` ganha `LookupTable2D/3D` (com `breakPoint`).
- **Resolução/frequência:** a do XML (15–120 Hz), em *rate groups* sobre o passo de 240 Hz; regras do FG a 60 Hz.
- **Validade:**
  - o importador garante equivalência com o que o XML faz no JSBSim, não que o XML esteja certo em relação ao avião;
  - a validação contra o avião real é da A3 (FCOM, EASA, relatórios).
- **Custo esperado:**
  - ~2 600 blocos JSBSim + ~720 regras;
  - com os períodos (a maioria a 15 Hz), ≈ 25 mil avaliações de bloco por segundo;
  - ~20–40 ns cada → **< 1 ms de CPU por segundo de simulação** (< 0,1 % de um núcleo). A medir com o benchmark de
    CPU (doc 09 A4).
- **Prioridade:** P1, a primeira frente de sistemas do A320 (a A3 depende dela).
- **Esforço:** runtime + blocos novos ~1 semana; importador + relatório ~1 semana; validação com o JSBSim ~1 semana.

## 6. Arquivos que mudam ou nascem

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Systems/` (novo) | `SystemGraph`, `SystemDocument` (JSON), operações (`SwitchOp`, `FunctionOp`, `GainOp`, `SummerOp`, regras do FG), compilador de expressões |
| `src/WingSim.Sdk/Control/` | discretização "jsbsim" opcional em `LagFilter`, `WashoutFilter`, `FirstOrderFilter`; `Actuator` com `delay` e a ordem de pane alinhada; `Pid` com os integradores do JSBSim |
| `src/WingSim.Core/Mathematics/` | `LookupTable2D`, `LookupTable3D` |
| `src/WingSim.Simulation/AircraftEntity.cs`, `AircraftInstance.cs` | carregar e passar os grafos do pacote antes dos scripts |
| `src/WingSim.Packages/` | `package.json` `systems: [...]`; leitura do mapa de propriedades |
| `tools/fgimport/` (novo) | importador, relatório, corredor de validação Python |
| `tests/WingSim.Tests/Systems/` | testes do §4.4 e traços de referência |
| documentos | `docs/AIRCRAFT_PACKAGES.md` (`systems/*.json`), `docs/CODEMAP.md`, README do novo projeto, `ArchitectureTests`, doc 10 §3.11 (F3) |
