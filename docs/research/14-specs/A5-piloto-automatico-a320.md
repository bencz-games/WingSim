# A5 — Piloto automático do A320: FMGC (AP/FD/A/THR), FCU e FMA

Frente A5 da [pesquisa 13 §30.2](../13-requisitos-simulador-completo.md), agora para o A320 (decisão de 2026-10-14).
Usa:
- a A2 para importar as leis de guiagem do FG;
- a A3 para as leis de voo que o AP comanda;
- a A4 (sensores) como única fonte de dados de ar e inércia.

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | Blocos genéricos no `Sdk/Control`; FMGC/FCU do A320 no pacote | O mesmo `Sdk` serve ao autopiloto de outros aviões (MD-11, 777, aviação geral) |
| 2 | Leis de guiagem (malhas externas) **importadas** de `fmgc-pitch.xml`, `fmgc-roll-yaw.xml`, `fmgc-thrust.xml` e `fmgc-drivers.xml` pela A2; **lógica de modos reescrita em C#** a partir do Nasal (`Nasal/FMGC/FMGC-b.nas` "ITAF", `FCU.nas`, `FMGC.nas`) | Os XML são regras de propriedade simples (filtros, PID, lógica); a lógica de modos é Nasal com estado e não se importa |
| 3 | Cadeia de sinais **como no avião**: ADIRU (sensor, nunca a verdade) → FMGC → demandas da lei normal dos ELAC/SEC (fator de carga, taxa de rolamento) → atuadores hidráulicos → superfícies → física | Dado de ar inválido desliga o AP ou degrada a lei sem caso especial |
| 4 | **Ganhos re-sintonizados no FDM do WingSim** (os do FG foram ajustados ao FDM JSBSim do A320 do FG), por linearização/derivadas do `AeroProbe` + testes de resposta a degrau, com metas tiradas do comportamento publicado do A320 | Ver §4 |
| 5 | Taxa: o FMGC roda num ***rate group* de 60 Hz** (a cada 4 passos de 240 Hz); as leis de voo (A3) continuam a 240 Hz | Ver §5 |
| 6 | Fase 1: modos do FCU (seletados) + LOC/G/S + A/THR + FD + FMA; fase 2: modos gerenciados com FMS e navdata FAA CIFP, depois LAND/FLARE/ROLLOUT | O que dá para validar primeiro, e o que depende de navdata |

## 1. Levantamento do FG

### 1.1 Leis de guiagem (regras de propriedade do FG, importadas pela A2)

| Arquivo | Blocos | O que fornece |
|---|---|---|
| `Systems/fmgc-pitch.xml` | 22 `filter`, 5 `logic`, 1 `pid-controller` | controladores de **captura/manutenção de altitude**, **V/S** com proteções de VMO e VLS, **velocidade pela arfagem** (OP CLB/OP DES: ganhos de taxa em kt e Mach, filtros, comando de taxa), **FPA**, **flare** (FD e AP), sincronização; a saída é a "taxa de arfagem alvo" (*System Command: Target Pitch Rate*) |
| `Systems/fmgc-roll-yaw.xml` | 10 `filter`, 1 `logic`, 2 `pid-controller` | **HDG/LNAV**, **VOR/LOC**, alinhamento (*align*) e *rollout* (rolamento e guinada), limites e taxa do rolamento alvo, comando de leme no *rollout* |
| `Systems/fmgc-thrust.xml` | 9 `filter`, 2 `pid-controller` | **A/THR** por velocidade (kt) e Mach (atraso, ganho e filtro de entrada; PID), limites de marcha lenta e de empuxo, sincronização das manetes |
| `Systems/fmgc-drivers.xml` | 46 `filter`, 2 `logic`, 4 `predict-simple` | preditores de IAS/Mach a 5 e 15 s, limite automático de inclinação, velocidades gerenciadas, erros de rumo/trilha/curso, deriva, desvio de navegação, VS e FPA internos, taxa de descida de entrada no *flare*, preditores de rumo e altitude, altitude de aceleração, comandos do FD (rolamento, arfagem de decolagem, FPD) |
| `Systems/a320-fmgc.xml` (JSBSim, 71 componentes) | 47 `fcs_function`, 12 `switch`… | velocidades características e cálculos do FMGC em JSBSim |

### 1.2 Lógica de modos e FMS (Nasal, reescrever)

| Arquivo | Tamanho | Conteúdo | Destino |
|---|---|---|---|
| `Nasal/FMGC/FMGC-b.nas` | 46 kB | **ITAF** (IT-AUTOFLIGHT): `init`, `loop`, `slowLoop`, `apOffFunction`, `athrMaster`, `setLatMode`, `setLatArm`, `setVertMode`, `updateThrustMode`, `activateLnav/Loc/Gs`, `checkLnav/Loc/Gs`, `checkRadioReversion`, `takeoffGoAround`, `syncKts`, cálculo de Vdev e VS (`FMGC-b.nas:217-1001`) | `Fmgc.ModeLogic` (C#, fase 1) |
| `Nasal/FMGC/FCU.nas` | 19 kB | botões e seletores do FCU (puxar/empurrar, SPD/MACH, HDG/TRK–VS/FPA, EXPED, AP1/2, A/THR, LOC, APPR) | `Fcu` (C#, fase 1), com o `cockpit.json` da E1 |
| `Nasal/FMGC/FMGC.nas` | 48 kB | fases de voo do FMGC, velocidades gerenciadas, desempenho | fase 1 (fases, velocidades) e fase 2 |
| `Nasal/FMGC/FMGC-c.nas` | 16 kB | diversos | caso a caso |
| `Nasal/FMGC/flightplan*.nas`, `winds.nas`, `SimbriefParser.nas` | ~80 kB | plano de voo sobre a navdata interna do FG | fase 2, sobre o FMS do WingSim com CIFP |
| `Nasal/MCDU/*` | ~360 kB (MCDU 56 kB, ARRIVAL 33, F-PLN 24, DEPARTURE 20, INITA/B, PERF, PROG, DIRTO, RADNAV…) | páginas do MCDU | fase 2 + E3 |

Totais: `Nasal/FMGC` ≈ 6 500 linhas.

## 2. Divisão de responsabilidades

### 2.1 `Sdk/Control` (genérico; já existem `Pid`, filtros, `Integrator`, `Kinematic`)

Acrescentar:
- `Pid`:
  - anti-windup por *clamping* e por *back-calculation*;
  - *bumpless transfer* (`Sync(output)`, para a troca de modo sem salto, o "Inactive Sync" do FG);
  - discretização Tustin opcional.
- `RateLimit`, `Limit`, `Deadband` como blocos sem estado oculto.
- Lógica de modos:
  - `Latch` (S/R), `Timer` (*on-delay*, *off-delay*, pulso), `EdgeDetector`, `Debounce`;
  - `ModeMachine<TMode>`: estados com **armado → captura → ativo**, condições de transição, prioridades e
    reversões; registro de transições para o FMA e para os testes.
- Preditores: `LinearPredictor` (o `predict-simple` do FG).

### 2.2 Pacote A320 (`data/aircraft/a320/`)

- `systems/fmgc-*.json`: os quatro XML importados pela A2 (§1.1). Ganhos e limites ficam como **parâmetros do JSON
  sobrescritos** pelo arquivo de sintonia do pacote (`systems/fmgc-tuning.json`), não editados no importado.
  - Reimportar o FG não apaga a sintonia; o relatório da A2 lista os parâmetros sobrescritos.
- Scripts C#:
  - `Fcu`: entradas do painel;
  - `Fmgc` (`ModeLogic`, fases, velocidades-alvo);
  - `Fma`: anúncios de 5 colunas: A/THR | vertical | lateral | abordagem | estado de AP/FD/A/THR, com as caixas
    brancas de 10 s nas mudanças;
  - `FlightDirector` (barras FD/FPD).

### 2.3 Cadeia de sinais

```
ADIRU 1/2/3 (A4: Sensor com validade) ─► FMGC (60 Hz)
   modos (C#) + guiagem (grafo importado)
     ├─ arfagem: Δn_z demandado  ─┐
     ├─ rolamento: p demandado    ├─► ELAC/SEC lei normal (A3, 240 Hz) ─► servos hidráulicos (A3 §3.2) ─► superfícies ─► FDM
     └─ guinada: r/leme (rollout) ┘
   A/THR: N1 ou empuxo comandado ─► FADEC (script) ─► TurbofanComponent
```

- O AP entra na lei normal **como o *sidestick***: soma ao comando de C* (Δn_z) e de taxa de rolamento.
  Proteções e limites da A3 valem para o AP sem código extra.
- Desconexão por invalidez: o `ModeMachine` lê a validade dos sensores e a lei ativa. Desengata o AP quando:
  - um dado necessário fica inválido;
  - a lei sai da normal;
  - o *sidestick* passa do limiar (*instinctive disconnect*: botão ou força) [verificar o limiar do FCOM].
  - O alarme (*cavalry charge*) é da E2/A6.
- O A/THR comanda o FADEC, não as alavancas (no A320 as alavancas não se movem; A1 §2.1
  `autothrottle: "fixed"`). O FADEC limita o comando ao detente em que a alavanca está (CL, MCT…).

## 3. Modos

### 3.1 Fase 1 (FCU)

| Grupo | Modos |
|---|---|
| Velocidade | SPD/MACH seletados (alvo do FCU), troca SPD↔MACH automática no *crossover* |
| Lateral | HDG, TRK, LOC* (captura), LOC, RWY (decolagem), RWY TRK, GA TRK |
| Vertical | ALT*, ALT, V/S, FPA, OP CLB, OP DES, EXPED CLB/DES, G/S*, G/S, SRS (decolagem e arremetida) |
| A/THR | SPEED, MACH, THR CLB, THR IDLE, THR MCT, TOGA LK, A.FLOOR (da A3), THR LK, *armado* (A/THR azul) |
| Engate | AP1, AP2, ambos em APPR (CAT III com LAND na fase 2), FD1/FD2, desconexão por botão, por *sidestick*, por invalidez, por lei |
| FMA | 5 colunas, cores (verde ativo, ciano armado, branco, âmbar/vermelho para avisos), caixa de 10 s na mudança |

### 3.2 Fase 2 (gerenciados e *autoland*)

- NAV, CLB, DES (e ALT CST, ALT CRZ) com FMS:
  - plano de voo e procedimentos ARINC 424 da **FAA CIFP** (domínio público, EUA; pesquisa 13 §15.2);
  - para o Brasil, o AIP do DECEA (verificar termos).
- APP NAV/FINAL (RNAV).
- LAND, FLARE, ROLLOUT (*autoland*) com os dois AP, radioaltímetro (A4) e a lógica de *flare* importada
  (`fmgc-pitch.xml` "Flare").

## 4. Re-sintonia dos ganhos

Os ganhos do FG estão ajustados ao A320 do FG em JSBSim (aerodinâmica tabelada e FBW próprio). No WingSim a planta
é outra: o modelo de faixas e a lei C* da A3. Método:

1. **Planta.**
   - Avião com a lei normal (A3) fechada, linearizado em 6 pontos: 210 kt/FL100 limpo, 250 kt/FL100,
     300 kt/FL250, M0,78/FL370, aproximação conf 3 e conf FULL a 140 kt;
   - pela linearização do doc 10 §3.14 (`FGLinearization` como referência) ou pelas derivadas do `AeroProbe` +
     modelo da lei;
   - entradas: Δn_z e p demandados; empuxo.
2. **Projeto de cada malha** por *loop shaping* sobre a planta, com margens ≥ 6 dB / 45°:

   | Malha | Alvo [est, a confirmar com o comportamento publicado] |
   |---|---|
   | Altitude | ω_c ≈ 0,3–0,5 rad/s |
   | V/S | ω_c ≈ 1 rad/s |
   | Velocidade pela arfagem | ω_c ≈ 0,1–0,15 rad/s |
   | Rumo | ω_c ≈ 0,3 rad/s, com limite de inclinação de 25° (30° em alguns modos) e taxa de rolamento do AP ≤ ~5°/s [verificar FCOM] |
   | A/THR | ω_c ≈ 0,2 rad/s |
   | LOC/G/S | conforme a geometria do feixe e a velocidade de aproximação |

3. **Agendamento** dos ganhos por q̄, Mach e configuração.
4. **Verificação no FDM completo** (não linear): degraus e capturas no `SimHarness`, com turbulência leve (Dryden
   do `AircraftWindCoupling`).
5. **Metas do comportamento publicado do A320:**
   - tempos de captura, inclinação máxima do AP, limites de fator de carga do AP em captura (conforto: ~±0,1 g
     [est]);
   - FCOM DSC-22 (AP/FD/A/THR);
   - vídeos de cabine de domínio público só como conferência qualitativa.

A sintonia é guardada em `fmgc-tuning.json` com o ponto de projeto e as margens obtidas. O teste
`AutopilotLoopMarginsAtDesignPoints` refaz a linearização e confere as margens.

## 5. Taxa de execução

- Decisão: FMGC (modos + guiagem importada) num ***rate group* de 60 Hz**, a cada 4 passos.
  - Saídas mantidas (*zero-order hold*) entre execuções;
  - a lei normal (A3) e os atuadores a 240 Hz.
- Justificativa:
  - as malhas externas têm banda ≤ 1 rad/s; 60 Hz dá > 300 amostras por ciclo de banda (discretização irrelevante);
  - o ADIRU real entrega no ARINC 429 a ~50–64 Hz, então rodar mais rápido que o sensor não acrescenta informação;
  - as regras do FG para as quais os ganhos foram escritos rodavam por quadro (~60 Hz típico);
  - custo 4× menor;
  - determinismo preservado (período fixo, A0 §5).
- Exceções:
  - a desconexão do AP por *sidestick* e por perda da lei é verificada **a 240 Hz** (lógica barata, latência
    mínima);
  - o *flare* roda nos mesmos 60 Hz (banda baixa).

## 6. Aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `AltHoldInLightTurbulence` | `tests/WingSim.Tests/A320/A320AutopilotTests.cs` | ALT: ±20 ft por 5 min em turbulência leve (Dryden, MIL-HDBK-1797 "light") em FL100 e FL350 |
| `HdgHoldInLightTurbulence` | idem | HDG ±1° |
| `SpeedHoldWithAthrInLightTurbulence` | idem | SPD ±2 kt (A/THR SPEED) |
| `AltitudeCaptureWithoutOvershoot` | idem | capturas de V/S 1 000–4 000 fpm e de OP CLB: ultrapassagem ≤ o valor publicado [buscar no FCOM; até lá ≤ 50 ft, est]; n_z na captura dentro de ±0,1 g [est] |
| `HeadingCaptureWithoutOvershoot` | idem | 90° de mudança: ultrapassagem ≤ 1°; inclinação ≤ 25° |
| `LocGsTrackingWithinCsAwo` | idem | aproximação ILS com vento cruzado de 15 kt e turbulência leve: desvios de LOC e G/S dentro dos limites da CS-AWO para a categoria (e AC 120-29A) [transcrever os valores no teste] |
| `FmaMatchesTheFcomModeTables` | `A320/A320FmaTests.cs` | cenários JSON da A1 (decolagem com SRS/RWY → CLB/NAV; OP DES → V/S; captura de LOC/G/S; arremetida): a sequência de anúncios do FMA e os tempos das caixas = tabelas do FCOM (DSC-22-30) transcritas no teste |
| `InvalidAirDataDisconnectsTheAutopilot` | idem | ADR 1 e 2 inválidos (A1 `SensorFailure.Invalid`): AP desliga, lei alternada (A3), aviso; nenhum `if` especial no FMGC (conferido pelo teste de arquitetura de scripts) |
| `AutopilotUsesSensorsNotTruth` | `A320PackageTests` | nenhum script do FMGC resolve `airdata.*`/`motion.*` |
| `AutopilotLoopMarginsAtDesignPoints` | `A320AutopilotTests` | margens ≥ 6 dB / 45° nos 6 pontos |
| `FmgcRunsAt60HzAndAllocatesNothing` | idem | período de 4 passos; `AllocationAssert` 0 bytes |
| `AutolandTouchdownDispersion` (fase 2) | `A320AutolandTests.cs` | Monte Carlo (≥ 200 pousos: vento, turbulência, massa, CG) com dispersão longitudinal e lateral do toque e razão de afundamento dentro dos limites da CS-AWO (e AC 120-28D) [transcrever] |

## 7. Prioridade, custo, arquivos

- **Prioridade:**
  - fase 1 logo depois da A3 (lei normal) e da A4 (sensores);
  - fase 2 com o FMS e o CIFP (frente própria) e com o radioaltímetro.
- **Esforço:**
  - blocos do `Sdk` ~4 dias;
  - importação e sintonia ~1,5 semana;
  - modos, FCU, FMA ~2 semanas;
  - testes ~1 semana.
- **CPU:** ~150 regras importadas + modos a 60 Hz → < 5 µs por passo médio.
- **Arquivos:**
  - `src/WingSim.Sdk/Control/` (`Pid` estendido, `ModeMachine`, `Latch`, `Timer`, `EdgeDetector`,
    `LinearPredictor`, `RateLimit`);
  - pacote A320 (`systems/fmgc-*.json`, `systems/fmgc-tuning.json`, `scripts/autoflight/{Fcu,Fmgc,Fma,FlightDirector}.cs`);
  - testes do §6;
  - documentos: `docs/AIRCRAFT_PACKAGES.md` (sintonia sobre sistema importado), `docs/CODEMAP.md`, doc 10 §3.11.
