# A7 — Gravador de voo, *replay* determinístico, salvar/carregar estado e *debrief*

Frente A7 da [pesquisa 13 §29.13 e §30.2](../13-requisitos-simulador-completo.md). Apoia-se na A0 §5 (repetição bit
a bit, chão determinístico) e na A1 §4 (cenários JSON, gravação de `record`). Serve ao instrutor (IOS, A1 §5), à
validação (D: comparar com um ensaio em voo reproduzindo as entradas) e ao piloto (rever o pouso).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | O *replay* é **re-simulação**: grava-se o estado inicial, as sementes e **todas as escritas externas** no barramento (entradas, IOS, cenário, clima aplicado) com o índice do passo; reproduzir é rodar a simulação de novo | A pesquisa 13 §29.13 pede isso; poses interpoladas não reproduzem um avião que voa por forças, nem servem à investigação |
| 2 | Além do registro de entradas, um **gravador de parâmetros** a taxa fixa (FDR) grava o que um analista quer plotar sem re-simular; a lista mínima é a da 14 CFR 121 Ap. M (88 parâmetros) mapeada para o barramento | Debrief e análise rápidos; teste de cobertura: todo parâmetro do Ap. M tem variável ou está declarado "não aplicável" |
| 3 | **Salvar/carregar estado** por serialização explícita: cada componente do FDM, o integrador, o clima por avião (Dryden, fator F), os sensores e os scripts expõem o estado (`IStateful`); um script que não implementa marca o estado como "não restaurável", e o carregamento cai para re-simulação a partir do último ponto de controle | Carregar no meio do voo é necessário para o IOS e para pular no *replay*; scripts são C# arbitrário e não dá para fotografar a memória deles com segurança |
| 4 | O arquivo de *replay* grava o identificador do binário (RID, versão do .NET, hash do executável e dos pacotes); reprodução em outro binário ou plataforma é "aproximada" e avisada | A0 decisão 6: `Math.Sin` e afins diferem entre plataformas |
| 5 | O clima entra pela **origem**, não pelo resultado: o texto dos METAR/TAF aplicados, o hash e o caminho dos campos GRIB da B1 no cache, os parâmetros de cenário e os instantes das transições | O `WeatherSnapshot` é imutável e reconstruível (`WeatherSnapshot.cs:43-44`: "recording the submitted snapshots (or their source parameters) reproduces the weather bit for bit") |
| 6 | O *debrief* é um menu da apresentação (depois do Vulkan), mas a **detecção de eventos** (pouso duro, aproximação não estabilizada, excedências) é código testável em `Simulation` | Mesma divisão da A1 |

Incerteza principal: a lacuna de reset (pesquisa 08 §10): uma colocação ainda não é um avião novo bit a bit
(0,003 m em 60 s). A A7 fecha essa lacuna com o mesmo `IStateful` (salvar o estado de um avião novo e restaurá-lo
**é** o reset).

## 1. O que existe

- Determinismo por construção e testado: `tests/WingSim.Tests/DeterminismTests.cs` (voo de 3 min bit a bit em duas
  execuções, dois aviões intercalados, chão determinístico, reset quase novo). `World/GlobalWorld.cs:55`
  (`DeterministicPhysics`, desligado no jogo "até o replay precisar", pesquisa 08 §10).
- RNG por contador: `src/WingSim.Environment/Stochastic/CounterRng.cs:16-42` (`Hash`/`Uniform`/`Normal` por semente,
  fluxo, contador e canal); o `Sensor` usa xorshift com semente (`Sdk/Control/Sensor.cs:233-245`), que entra no
  estado salvo.
- Cenários: `src/WingSim.Simulation/Scenarios/ScenarioRunner.cs:80-121` (gravação de `record` a uma taxa, colunas
  resolvidas por padrão, amostras em `double`), `:274-284` (`Record`); `ScenarioDocument.cs:44, 240` (`ScenarioRecord`).
- Panes: `Simulation/Failures/FailureScheduler` (passo 0.5), reparo e reset na colocação (`AircraftScript.OnReset`, só
  implementado no `EngineFire.cs`).
- Laço: `Simulation/SimulationSession.cs:48-60` (`Advance`, `StepOnce`), `Simulation/AircraftEntity.cs:88` (`Step`),
  `:108` (`SetState`), `:66` (`IntegrationObserver`); `Game/FlightTrace.cs` (`--trace`, texto).
- Entradas: `Engine/Input/FlightInput.Update` escreve `controls.*` uma vez por quadro, entre passos (A0 §5.3).
- Clima: `WeatherSnapshot.Version`/`ValidFrom` (`WeatherSnapshot.cs:51-55`); `Simulation/Weather/WeatherDirector`
  usa `DateTime.UtcNow` só para as buscas reais (A0 §1).

## 2. Registro de entradas (o *replay*)

### 2.1 O que se grava

| Item | Quando | Forma |
|---|---|---|
| Cabeçalho | início | esquema `wingsim.replay/1`; RID, .NET, hash do executável, id e hash de cada pacote e do `flight_model.json`; mundo (aeroporto, `DeterministicPhysics` = ligado), passo (1/240) |
| Estado inicial | início e pontos de controle (§3) | o estado salvo completo (§3) |
| Sementes | início | semente de turbulência, de panes, dos sensores |
| Escritas externas no barramento | no passo em que entram | (índice do passo, *handle* da variável, valor `double`) — `controls.*`, `instruments.*`, `cockpit.*`, `failures.*`, `sim.freeze.*`, `fmc.*`; só quando o valor muda |
| Clima | em cada `Submit` | origem (cenário, METAR/TAF em texto, referência ao campo GRIB por hash), instante de simulação, transição |
| Eventos de sessão | quando ocorrem | pausa, reposicionamento, mudança de hora |

- O gravador fica **entre o host e o barramento**: o `FlightInput`, os menus e o `ScenarioRunner` escrevem por um
  `ExternalWriter` que grava e escreve. Hoje eles escrevem direto; a frente troca o caminho (sem custo: uma comparação e
  um *append* num *buffer* pré-alocado por escrita que muda).
- Tamanho (estimativa): entradas de um piloto humano ≈ 5–20 kB/min; um voo de 2 h < 3 MB sem compressão.

### 2.2 Reprodução

- `ReplaySession` (Simulation): carrega o cabeçalho, confere binário e pacotes, restaura o estado inicial, aplica o
  clima pela origem e reaplica as escritas no passo gravado. Roda no ritmo real, mais rápido (*headless*, para o
  *debrief* e para a D) ou pulando por pontos de controle.
- Desvio: a cada 240 passos o *replay* compara um hash do estado (como `DeterminismTests`) com o hash gravado; a
  primeira divergência é reportada com o passo e as variáveis que diferem (diagnóstico de não determinismo).
- No jogo, o *replay* usa as mesmas câmeras; o piloto pode **assumir os comandos** em qualquer ponto (o *replay* vira
  voo a partir do estado daquele passo: "retomar daqui").

## 3. Salvar e carregar estado

### 3.1 Contrato

```csharp
// Sdk (scripts) e FlightDynamics (componentes) — esboço
public interface IStateful
{
    void SaveState(IStateWriter w);   // escreve campos com nome e tipo (versão do esquema por componente)
    void LoadState(IStateReader r);
}
```

- Cobertura obrigatória: `RigidBodyState` (+ `PreviousState` da interpolação), barramento inteiro (valores),
  `MassModel` (tanques, ponto de reconstrução), cada `FlightComponent` com estado (separação de Goman–Khrabrov,
  atrasos de dispositivo e de *downwash*, amortecedores, pneus, freios e anti-skid, motores, hélices, viga flexível),
  `AircraftWindCoupling` (filtros de Dryden, fator F), `Sensor` (linhas de atraso, *lag*, RNG), grafo de sistemas
  (estados dos componentes do JSBSim importados: integradores, atrasos, *latches*), scripts (`AircraftScript.SaveState`).
- Um script sem `IStateful` gera aviso na carga do pacote ("o estado deste script não é salvo"); o carregamento então
  re-simula a partir do ponto de controle anterior com as entradas gravadas (sempre possível dentro de um *replay*).
- **Reset = carregar o estado de um avião novo** na posição pedida. É o que fecha a lacuna da pesquisa 08 §10
  com o critério bit a bit.

### 3.2 Pontos de controle

- A cada 60 s de simulação [est] o gravador salva o estado completo (dezenas de kB por avião [est]) no arquivo de
  *replay*. Pular no *replay* = carregar o ponto anterior e re-simular até o instante.
- Formato: binário com cabeçalho por bloco (componente, versão, tamanho), *little-endian*, `double` sem perda; JSON só
  para depuração (`--dump-state`).

## 4. Gravador de parâmetros (FDR) e telemetria

- Taxa fixa por parâmetro (as do Ap. M: 0,125–4 s; o gravador usa 8 Hz como padrão e o intervalo do Ap. M como
  mínimo), em colunas `float` (ou `double` onde a resolução pede), com compressão por blocos (delta + LZ4-like, ou
  `System.IO.Compression` Brotli no fechamento).
- Lista mínima: os **88 parâmetros da 14 CFR 121 Ap. M** (https://www.law.cornell.edu/cfr/text/14/appendix-M_to_part_121;
  lidos em 2026-10-14). Mapeamento (`fdr-map.json` do pacote, com padrão no Sdk):

| Ap. M | Parâmetro | Variável do WingSim |
|---|---|---|
| 1 | tempo | passo × Δt; UTC da sessão |
| 2 | altitude-pressão | `adr.1.pressure_alt_ft` (A4) |
| 3 | IAS/CAS | `adr.1.cas_kt` |
| 4 | rumo | `ir.1.hdg_mag_deg` + discreto true/mag |
| 5, 11, 18 | acelerações normal, longitudinal, lateral | `ir.1.n_z`, `.n_x`, `.n_y` (e `motion.*` na verdade, em coluna separada para a validação) |
| 6, 7 | arfagem, rolamento | `ir.1.theta_deg`, `.phi_deg` |
| 9 | empuxo/potência por motor | `engines.N.n1_pct` |
| 10, 25 | AP, A/THR e modos | `fmgc.*` (A5) |
| 12–17 | posições de comando e de superfícies (FBW: comandos do *sidestick*) | `controls.*`, `fctl.cmd.*`, `surfaces.*` |
| 19, 66, 67 | trims | `surfaces.ths_deg` etc. |
| 20, 21, 85, 86 | flapes e slats (comando e posição) | `controls.flaps`, `surfaces.flaps_*`, `surfaces.slats_*` |
| 22 | reversos | `engines.N.reverser_pos` |
| 23, 87 | *spoilers* e freio aerodinâmico | `surfaces.spoiler_*`, `controls.speedbrake` |
| 24 | TAT/OAT | `adr.1.tat_c` |
| 26 | radioaltitude | `ra.1.height_ft` |
| 27, 28, 29 | LOC, GS, marcadores | `nav.1.loc_dots`, `.gs_dots`, `nav.marker` |
| 30 | *master warning* | `warnings.master` |
| 31 | ar/solo | `gear.main.L.wow` |
| 32 | α | `adr.N.alpha_deg` |
| 33, 77 | hidráulico | `hydraulic.<sys>.psi` (A3) |
| 34, 37, 38, 39 | GS, deriva, vento, lat/lon | `ir.1.*` |
| 35, 40, 41, 44 | GPWS, *shaker*/*pusher*, windshear, TCAS | `gpws.*`, `warnings.stall`, `windshear.*`, `tcas.*` (A6) |
| 36 | trem | `gear.position` |
| 42, 43 | manetes, parâmetros de motor | `controls.throttle.N`, `engines.N.*` |
| 45–54 | DME, NAV, ajustes do FCU | `nav.*`, `instruments.*`, `fcu.*` (A4/A5) |
| 55–60 | formatos de tela, alvos de empuxo, combustível de trim, referência de navegação | E3/A5/F1 |
| 61–65 | gelo, alertas de motor | `ice.*` (C), `engines.N.*` |
| 68, 69, 88 | freios, pedais, forças nos comandos | `gear.*.brake_*`, `controls.brake_*`, forças (E6) |
| 70 | derrapagem | `adr.N.beta_deg` (quando existir) |
| 71, 72, 74, 75, 78, 79 | sangria, anti-gelo, barras elétricas, cabine, computadores | A3 |
| 73 | CG calculado | `mass.cg_pct_mac` |
| 80, 81 | HUD, *para-visual* | não aplicável (declarado) |
| 89–91 | amortecedor de guinada, válvula do leme | A3 |

  (O item 76 não aparece no texto do LII lido; conferir no eCFR.)
- O teste de cobertura falha se um item não estiver mapeado nem declarado "não aplicável", com motivo.
- A gravação de `record` dos cenários (A1) passa a usar o mesmo gravador.
- Exportação: CSV (colunas com unidade), e um formato de troca para ferramentas de análise (Parquet ou o CSV do FG
  `flight-recorder.xml` para comparação) [decidir na implementação].

## 5. *Debrief*

### 5.1 Eventos (código, `Simulation/Debrief`)

| Evento | Critério | Fonte |
|---|---|---|
| Pouso duro | n_z pico no toque > 1,8 g ou VS no toque > 600 ft/min [est; limites de inspeção do AMM: 1,7–2,6 g conforme peso, verificar] | `TouchdownMonitor` (`damage.hard_landing`) |
| Aproximação não estabilizada | nos *gates* de 1 000 ft (IMC) e 500 ft (VMC): fora de VREF −5/+10 kt, VS > 1 000 ft/min, desvio > 1 ponto, configuração incompleta | Flight Safety Foundation, *ALAR Briefing Note 7.1* (critérios publicados) |
| Excedências | VMO/MMO, VFE, VLE, inclinação > 35° abaixo de 1 000 ft [est], n_z fora dos limites, *tail strike*, α de aviso | pacote e A6 |
| Desempenho de decolagem/pouso | distâncias, velocidades e tempos contra a calculadora (`performance.json`) | FDM |

A detecção roda sobre a gravação do FDR, então também serve para o *replay* e para a D.

### 5.2 Telas (Game, depois do Vulkan)

- Séries no tempo com cursor sincronizado com a vista 3D do *replay*.
- Trajetória em planta sobre o mapa base e perfil vertical com a rampa do ILS.
- Lista de eventos com "ir para".
- Comparação de dois voos (piloto × referência; WingSim × dado de ensaio da D).

### 5.3 "Salvar como cenário"

- Do IOS (A1 §5) ou de um ponto do *replay*: gera um `*.scenario.json` (A1 §4.2) com:
  - `start.stateFile`: referência a um arquivo de estado salvo (§3), em vez dos `startStates` do pacote;
  - clima pela origem;
  - panes ativas e armadas;
  - eventos opcionais copiados do IOS.
- O `ScenarioDocument` ganha `start.stateFile`. Rodar o cenário reproduz o voo a partir daquele ponto.

## 6. Entradas e saídas, dependências, frequência

- **Barramento:** nada novo para a física; `sim.replay.active`, `sim.replay.step`, `sim.recorder.active` para a
  apresentação.
- **Dependências:** `Sdk` (`IStateful`, `IStateWriter/Reader`, `AircraftScript.SaveState/LoadState`), `FlightDynamics`
  (componentes implementam), `Systems` (estado do grafo), `Environment` (estado dos filtros por avião), `Simulation`
  (`FlightRecorder`, `InputLog`, `ReplaySession`, `StateFile`, `Debrief`), `Game` (menus). Nenhuma aresta nova.
- **Frequência:** escritas externas no passo (esparsas); FDR a 8 Hz por padrão; pontos de controle a cada 60 s.

## 7. Limites de validade

- Bit a bit só no mesmo binário e plataforma (A0).
- Aeroportos em *streaming* ainda dependem do tempo de carga (pesquisa 08 §10: `AirportStreamer`); o *replay* espera o
  aeroporto do instante estar carregado antes de reaplicar (mesma ordem de chegada) ou exige `DeterministicPhysics`
  também para as superfícies de aeroporto (fechar isso é parte da frente).
- O clima real só é reproduzível se o campo GRIB referenciado ainda estiver no cache (o arquivo de *replay* pode
  embutir o recorte, opção "autocontido").

## 8. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `RecordedFlightReplaysBitIdentical` | `tests/WingSim.Tests/Replay/ReplayTests.cs` | 5 min (o voo da `DeterminismTests` com entradas de teclado roteirizadas, uma pane e uma transição de clima) gravado e reproduzido: hashes iguais a cada 240 passos e estado final bit a bit |
| `SaveLoadMidFlightContinuesBitIdentical` | idem | salvar em t = 150 s, carregar numa sessão nova, continuar até 300 s: igual ao voo sem interrupção, bit a bit |
| `ResetIsAFreshAircraft` | `DeterminismTests` (substitui o critério de 0,003 m) | depois de 60 s estacionado e de um voo com panes, o reset dá o traço de uma entidade nova, bit a bit (fecha a pesquisa 08 §10) |
| `ScriptWithoutStateFallsBackToResimulation` | `ReplayTests` | um script de teste sem `IStateful`: aviso na carga; o pulo no *replay* re-simula do ponto de controle e chega ao mesmo estado |
| `ReplayReportsTheFirstDivergence` | idem | perturbar uma entrada gravada: o relatório aponta o passo e as variáveis |
| `FdrMapCoversAppendixM` | `Replay/FdrMapTests.cs` | todos os itens 1–91 do Ap. M mapeados ou "não aplicável" com motivo, para o 737 e o A320 |
| `UnstableApproachIsDetected` | `Replay/DebriefTests.cs` | voo roteirizado com VS 1 200 ft/min a 800 ft: evento no *gate* de 1 000 ft; voo estabilizado: nenhum |
| `SaveAsScenarioReproducesTheFlight` | `ScenarioRunnerTests` | salvar como cenário em t; rodar o cenário com as mesmas entradas dá o mesmo traço do *replay* a partir de t |
| `RecorderAllocatesNothing` | `AllocationAssert` | 0 B por passo com gravador e FDR ativos (os *buffers* crescem por blocos fora do passo) |

## 9. Prioridade, custo, arquivos

- **Prioridade:** P1 depois da A1 (já implementada) e junto da A4 (o FDR precisa dos sensores para ter o que gravar como
  o avião grava; até lá grava a verdade).
- **Esforço:** registro e *replay* ~4 dias; `IStateful` em todos os componentes e no grafo ~6 dias; scripts dos
  pacotes ~3 dias; FDR e mapa do Ap. M ~3 dias; eventos do *debrief* ~2 dias; telas ~4 dias (depois do Vulkan).
- **CPU:** registro < 1 µs/passo; FDR < 3 µs/passo médio; ponto de controle ~1 ms a cada 60 s (fora do passo, em
  *buffer*); *replay headless* no ritmo do FDM (dezenas de vezes o tempo real [medir]).

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Sdk/` | `IStateful`, `IStateWriter`, `IStateReader`; `AircraftScript.SaveState/LoadState` |
| `src/WingSim.FlightDynamics/**` | `IStateful` em cada componente com estado; `FlightDynamicsModel.SaveState/LoadState` |
| `src/WingSim.Systems/Runtime/SystemGraph.cs` | estado do grafo |
| `src/WingSim.Environment/Weather/AircraftWindCoupling.cs`, `Turbulence/DrydenTurbulence.cs`, `Shear/FFactorEstimator.cs` | estado dos filtros |
| `src/WingSim.Sdk/Control/Sensor.cs` e demais blocos | estado (linha de atraso, lag, RNG) |
| `src/WingSim.Simulation/Replay/` (novo) | `FlightRecorder`, `InputLog`, `ExternalWriter`, `ReplaySession`, `StateFile`, `FdrMap` |
| `src/WingSim.Simulation/Debrief/` (novo) | `EventDetector`, critérios |
| `src/WingSim.Simulation/Scenarios/ScenarioDocument.cs` | `start.stateFile` |
| `src/WingSim.Engine/Input/FlightInput.cs`, `Game/Menus` | escrever pelo `ExternalWriter`; menus Replay, Debrief, "Salvar como cenário" |
| pacotes | `fdr-map.json` (opcional; padrão no Sdk) |
| documentos | CODEMAP (Replay, Debrief), READMEs de Sdk/Simulation/FlightDynamics, `AIRCRAFT_PACKAGES.md` (`IStateful` nos scripts), pesquisa 08 §10 (reset) |
