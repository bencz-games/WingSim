# D — QTG: testes objetivos com a numeração e as tolerâncias da qualificação de simuladores

Bloco D da [pesquisa 13 §29.1 e §30.2](../13-requisitos-simulador-completo.md). Transforma "realista" numa lista de
testes com tolerância, organizada como um *Qualification Test Guide*. O WingSim **não é um dispositivo de
treinamento certificado** (pesquisa 13 §0): usamos o critério de FFS nível D como régua onde houver dado público.

Incorpora o item 9 das revisões externas (pesquisa 13 §32): roteiro de dados de validação, incerteza declarada,
comparação automática por *replay* de manobras, modelo de piloto, modos mais rápidos que o tempo real, SIL/HIL e
DAVE-ML.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | A numeração e as tolerâncias são as da **EASA CS-FSTD(A) Issue 2** (ED Decision 2018/006/R, AMC1 FSTD(A).300, "Table of FSTD Validation Tests"), que tem texto pesquisável; a numeração é a mesma da 14 CFR Part 60 Ap. A, Tabela A2A, e da ICAO Doc 9625 | No eCFR e no *Federal Register* a Tabela A2A da FAA é imagem (FR 2016-05860: "[GRAPHIC] [TIFF OMITTED]"); o texto da EASA foi lido e transcrito (§3) |
| 2 | Um **`QtgHarness`** nos testes: cada teste QTG é um método com atributo `[Qtg("2.c.10", Level.D)]`, condição inicial, entrada (roteiro), as grandezas comparadas, a referência (com a fonte e o tipo do dado) e a tolerância da tabela | Os testes existentes ganham a moldura sem ser reescritos; o relatório sai agrupado pela numeração |
| 3 | A referência de cada teste tem **proveniência e incerteza** declaradas (§5): ensaio em voo, documento do fabricante (FCOM/AFM/AC), certificação (TCDS), literatura, acidente (FDR público), estimativa calibrada, ou só tendência (CT&M) | Sem os dados de ensaio do fabricante (proprietários), o que podemos garantir depende da fonte; isso fica explícito |
| 4 | Testes dinâmicos com dado de série temporal são **reproduzidos com as entradas gravadas** (A7: *replay*) e comparados ponto a ponto com a tolerância | É como o QTG real compara (entradas do ensaio no simulador, saídas sobrepostas) |
| 5 | O **atraso de transporte** é medido de ponta a ponta pelo caminho de captura (entrada injetada → primeiro quadro apresentado com a mudança), separado por canal (visual, instrumento, movimento, som) | Exigência da tabela (4.a); a medida existe só no jogo, não nos testes de unidade |

Incertezas:
- **Atraso de transporte:** o texto da EASA lido dá **150 ms** (FFS C/D: "the FSTD system response does not exceed
  150 ms") e **300 ms** para FFS A/B e os outros dispositivos (CS-FSTD(A) Issue 2, requisito r.1 e tabela 4.a). A
  FAA (Part 60, Tabela A2A 4.a) está em imagem no eCFR; o entendimento corrente (coordenação, revisores) é 100 ms para
  C/D e 300 ms para A/B [verificar no PDF da FAA]. **Meta do WingSim: 100 ms**, aceite mínimo 150 ms.
- As colunas de nível (A–D, FTD, FNPT) da tabela da EASA são imagens no PDF; a aplicação por nível foi conferida só
  onde o texto diz (comentários).
- Pode existir edição mais nova da CS-FSTD(A) que a Issue 2 [verificar na EASA].

## 1. O que existe

- Testes de validação (`tests/WingSim.Tests`): `B737FlightTests` (decolagem, cruzeiro, estol), `B737HandlingQualityTests`,
  `FlightValidation/DynamicModesTests`, `PitchResponseTests`, `ManeuverTests`, `CrosswindApproachTests`,
  `LandingDistanceTests`, `GroundOperationsTests`, `TakeoffRollTrackingTests`, `B737EngineOutTests`, `B737EngineTests`,
  `B737SpeedbrakeTests`, `B737ColumnFeelTests`, `Performance/*` (D6-38A004, calculadora), `A320/*` (matriz da pesquisa 08
  §12: VS1g, estol, atitudes, *specific range*, subida, descida, motores, LTO, folgas, trem, *tail strike*, campo de
  decolagem, VMCA, 2º segmento, pouso, autobrake, modos dinâmicos, asa flexível), `StepConvergenceTests`,
  `DeterminismTests`, `NasaEomCheckCaseTests`, `EnergyAuditTests`.
- Harnesses: `SimHarness` (passo fixo, `Probe()`), `A320Harness`, `TakeoffHarness`, `PackageHarness`.
- Captura e tempo de GPU: `Game/WingSimGame.Capture.cs` (`ReadOutput`), a captura assíncrona do fork do MonoGame
  (`GraphicsDevice.BeginFrameCapture`/`TryPopFrame`)
  (`MGG_FrameCapture_*`, leitura assíncrona dos quadros apresentados), `--keys` e `InputFrame.UpdateScripted`
  (entrada roteirizada), `--gpu-timing`.
- O *replay* e o gravador são a A7; o modelo de movimento e o *control loading* são a E6; o som é a E2.

## 2. `QtgHarness`

```csharp
[Qtg("1.b.4", "Normal take-off", Levels.D, Source = DataSource.ManufacturerChart, Reference = "Airbus AC §3-3")]
public void NormalTakeoff_A320_MaxWeight()
{
    var run = Qtg.Run(A320Scenarios.TakeoffMtowMidCg);            // condição inicial + roteiro de entradas
    run.Compare("airspeed_kt", reference: Data.A320.NormalTakeoff, tolerance: Tol.Abs(3));
    run.Compare("pitch_deg",   Data.A320.NormalTakeoff, Tol.Abs(1.5));
    run.Compare("height_ft",   Data.A320.NormalTakeoff, Tol.Abs(20));
}
```

- Tipos de tolerância: absoluta, relativa, "a maior de" (±5 % ou ±1,5 s), períodos e amortecimento (±10 % do
  período, ±0,02 de ζ), tendência (CT&M: sinal e monotonicidade), espectro por terço de oitava (±5 dB por banda).
- Saída: relatório por número (`tests/WingSim.Tests/bin/.../qtg-report.md` + CSV), com o gráfico de sobreposição
  (gerado offline por `tools/validation/qtg_plots.py`).
- O mesmo teste roda para cada pacote com dado (`[QtgAircraft("a320-214")]`, `[QtgAircraft("b737-max8")]`).

## 3. Tolerâncias (transcritas da EASA CS-FSTD(A) Issue 2, AMC1 FSTD(A).300, "Table of FSTD Validation Tests")

Fonte: https://www.easa.europa.eu/en/downloads/46529/en (*Certification Specifications for Aeroplane Flight Simulation
Training Devices, Issue 2, 3 May 2018*, Book 2, AMC1 FSTD(A).300, páginas 52–92; lido em 2026-10-14). Texto das
tolerâncias resumido sem mudar números; as condições e os comentários completos estão no documento.

### 3.1 Desempenho (1)

| Nº | Teste | Tolerância | Condição |
|---|---|---|---|
| 1.a.1 | Raio mínimo de curva | ±0,9 m (3 ft) ou ±20 % do raio | solo |
| 1.a.2 | Taxa de curva × ângulo da roda do nariz | ±10 % ou ±2°/s | solo |
| 1.b.1 | Aceleração no solo: tempo e distância | ±5 % ou ±1,5 s (tempo); ±5 % ou ±61 m (200 ft) (distância) | decolagem |
| 1.b.2 | VMCG (só aerodinâmica) | ±25 % do desvio lateral máximo ou ±1,5 m (5 ft); comandos reversíveis: ±10 % ou ±2,2 daN no pedal | decolagem |
| 1.b.3 | VMU (ou rotação antecipada) | ±3 kt; ±1,5° de arfagem | decolagem |
| 1.b.4 | Decolagem normal | ±3 kt; ±1,5° arfagem; ±1,5° AoA; ±6 m (20 ft) de altura; (reversíveis: ±10 % ou ±2,2 daN coluna) | decolagem |
| 1.b.5 | Pane do motor crítico na decolagem | ±3 kt; ±1,5° arfagem; ±1,5° AoA; ±6 m altura; ±2° inclinação e derrapagem; ±3° rumo | decolagem |
| 1.b.6 | Decolagem com vento cruzado | como 1.b.5; vento ≥ 60 % do AFM a 10 m | decolagem |
| 1.b.7 | Decolagem abortada | ±5 % ou ±1,5 s; ±7,5 % ou ±76 m (250 ft) | decolagem |
| 1.b.8 | Pane dinâmica de motor depois da decolagem | ±20 % ou ±2°/s nas taxas angulares | decolagem |
| 1.c.1 | Subida normal | ±3 kt; ±5 % ou ±0,5 m/s (100 ft/min) | limpo |
| 1.c.2 | Subida de 2º segmento OEI | ±3 kt; ±5 % ou ±0,5 m/s, não menos que o AFM | 2º segmento |
| 1.c.3 | Subida em rota OEI | ±10 % tempo, distância e combustível | limpo |
| 1.c.4 | Subida de aproximação OEI (com gelo, se o AFM pedir) | ±3 kt; ±5 % ou ±0,5 m/s | aproximação |
| 1.d.1 / 1.d.2 | Aceleração / desaceleração em nível | ±5 % do tempo | cruzeiro |
| 1.d.3 | Desempenho de cruzeiro | ±0,05 EPR ou ±5 % N1 ou torque; ±5 % fluxo de combustível | cruzeiro |
| 1.d.4 | Descida em marcha lenta | ±3 kt; ±5 % ou ±1,0 m/s (200 ft/min) | limpo |
| 1.d.5 | Descida de emergência | ±5 kt; ±5 % ou ±1,5 m/s (300 ft/min) | AFM |
| 1.e.1 | Parada com freios, seca, sem reverso | ±5 % ou ±1,5 s; até 1 220 m: o menor de ±61 m ou ±10 %; acima: ±5 % | pouso |
| 1.e.2 | Parada com reverso, sem freios | ±5 % ou ±1,5 s; o menor de ±10 % ou ±61 m | pouso |
| 1.e.3 / 1.e.4 | Parada com freios, pista molhada / gelada | ±10 % ou ±61 m | pouso |
| 1.f.1 | Aceleração do motor | ±10 % de T_i ou ±0,25 s; ±10 % de T_t | aproximação |
| 1.f.2 | Desaceleração do motor | ±10 % de T_i ou ±0,25 s; ±10 % de T_t | solo |

### 3.2 Qualidades de voo (2)

| Nº | Teste | Tolerância |
|---|---|---|
| 2.a.1–3 | Calibração posição × força × superfície (arfagem, rolamento, pedais) | *breakout* ±0,9 daN (arfagem, rolamento) / ±2,2 daN (pedais); força ±2,2 / ±1,3 / ±2,2 daN ou ±10 %; superfície ±2° (profundor, aileron, leme), ±3° (spoiler) |
| 2.a.4–5 | Roda do nariz e pedal de direção | ±2° NWA; força ±0,9 daN *breakout*, ±1,3 daN ou ±10 % |
| 2.a.6–7 | Indicador e taxa de trim | ±0,5° de trim; taxa ±10 % ou ±0,5°/s |
| 2.a.8 | Alinhamento das manetes × parâmetro do motor | ±5° de TLA ou ±3 % N1 ou ±0,03 EPR ou ±3 % torque (todos os detentes) |
| 2.a.9 | Pedal de freio × força e pressão | ±2,2 daN ou ±10 %; ±1,0 MPa (150 psi) ou ±10 % |
| 2.a.10 | *Stick pusher* | ±10 % ou ±2,2 daN |
| 2.b.1–3 | Dinâmica dos comandos (arfagem, rolamento, guinada) | subamortecido: ±10 % do tempo de 90 % de A_d ao 1º zero; ±10(n+1) % do período n; ±10 % da amplitude do 1º *overshoot*; ±1 *overshoot*. Superamortecido: ±10 % do tempo de 90 % a 10 % de A_d |
| 2.b.4–6 | Pequenas entradas (arfagem, rolamento, guinada) | ±0,15°/s ou ±20 % da taxa de pico |
| 2.c.1–4 | Dinâmica de mudança de potência, flape, spoiler, trem | ±3 kt; ±30 m (100 ft); ±1,5° ou ±20 % de arfagem (força: ±2,2 daN ou ±10/20 %) |
| 2.c.5 | Trim longitudinal | ±1° profundor; ±0,5° estabilizador; ±1° arfagem; ±5 % empuxo |
| 2.c.6 | Estabilidade de manobra (força/g) | ±2,2 daN ou ±10 % (alternativo: ±1° ou ±10 % de profundor) |
| 2.c.7 | Estabilidade estática longitudinal | ±2,2 daN ou ±10 % (alternativo: ±1° ou ±10 %) |
| 2.c.8a/8b | Estol / aproximação ao estol | ±3 kt (aviso e estol); ±2° de AoA no início do *buffet*; aproximação: ±2° arfagem, AoA, inclinação; reversíveis ±10 % ou ±2,2 daN |
| 2.c.9 | Fugoide | ±10 % do período; ±10 % do tempo para ½ ou 2× amplitude ou ±0,02 de ζ |
| 2.c.10 | Período curto | ±1,5° de arfagem ou ±2°/s; ±0,1 g de n_z |
| 2.d.1 | VMCA/VMCL | ±3 kt |
| 2.d.2 | Resposta de rolamento | ±10 % ou ±2°/s |
| 2.d.3 | Degrau de rolamento (*overshoot*) | ±10 % ou ±2° |
| 2.d.4 | Estabilidade espiral | tendência correta e ±2° ou ±10 % de inclinação em 20 s |
| 2.d.5 | Trim com motor inoperante | ±1° de leme ou tab; ±2° de derrapagem |
| 2.d.6 | Resposta ao leme | ±2°/s ou ±10 % da taxa de guinada |
| 2.d.7 | *Dutch roll* (YD desligado) | ±0,5 s ou ±10 % do período; ±10 % do tempo a ½/2× ou ±0,02 de ζ; ±20 % ou ±1 s entre picos de inclinação e derrapagem |
| 2.d.8 | Derrapagem estabilizada | ±2° inclinação; ±1° derrapagem; ±10 % ou ±2° aileron; ±10 % ou ±5° spoiler |
| 2.e.1–2 | Pouso normal / flape mínimo | ±3 kt; ±1,5° arfagem; ±1,5° AoA; ±3 m (10 ft) ou ±10 % da altura |
| 2.e.3–4 | Pouso com vento cruzado / OEI | idem + ±2° inclinação e derrapagem; ±3° rumo |
| 2.e.5 | *Autoland* | ±1,5 m de altura de *flare*; ±0,5 s ou ±10 % de T_f; ±0,7 m/s (140 ft/min) de VS no toque; ±3 m de desvio lateral |
| 2.e.6–7 | Arremetida com AP (todos os motores / OEI) | ±3 kt; ±1,5° arfagem; ±1,5° AoA (OEI: ±2° inclinação e derrapagem) |
| 2.e.8–9 | Direção com reverso simétrico / assimétrico | ±5 kt; ±2°/s guinada / ±3° rumo |
| 2.f | Efeito solo | ±1° profundor; ±0,5° estabilizador; ±5 % empuxo; ±1° AoA; ±1,5 m ou ±10 % altura; ±3 kt; ±1° arfagem |
| 2.g | Windshear (4 testes) | sem tolerância numérica: modelos representativos (FAA *Windshear Training Aid*, RAE, JAWS) |
| 2.h.1–6 | Proteções de envelope (FBW) | sobrevelocidade ±5 kt; velocidade mínima ±3 kt; fator de carga ±0,1 g; arfagem ±1,5°; inclinação ±2° ou ±10 %; AoA ±1,5° |
| 2.i | Efeitos de gelo (motor e célula) | demonstração com e sem gelo (AMC9 FSTD(A).300(b)(3)) |

### 3.3 Movimento (3), visual (4) e som (5)

| Nº | Teste | Tolerância |
|---|---|---|
| 3.a–c | Resposta em frequência, balanço das pernas, *turn-around* | conforme o requerente |
| 3.e | Repetibilidade | ±0,05 g nas acelerações lineares da plataforma |
| 3.f | Assinatura do *cueing* | registro (sem tolerância) |
| 3.g | Vibrações características (empuxo com freio, trem, flapes, freio aerodinâmico, *buffet* de estol e de Mach) | sem tolerância numérica; picos de frequência dentro de 1–2 Hz dos do avião |
| 4.a.1 | **Atraso de transporte** | **150 ms** ou menos depois do movimento do comando (FFS C/D); **300 ms** ou menos (A/B e demais); um teste por eixo |
| 4.a.2 | Latência (alternativa) | idem, comparando com o avião, nas três condições (decolagem, cruzeiro, aproximação) |
| 4.b | Campo de visão, geometria, contraste ≥ 5:1, brilho ≥ 20 cd/m² (*highlight*) e ≥ 7 cd/m² (branco), resolução ≤ 2′, ponto de luz ≤ 5′ e contraste ≥ 10:1 / 25:1 | valores do texto |
| 4.c | Segmento visual no solo (VGS) a 30 m (100 ft) de altura de roda, RVR 300/350 m | luzes da extremidade próxima visíveis; extremidade distante ±20 % do VGS calculado |
| 5.a.1–8 | Som de jato (antes da partida, idle, potência máxima com freio, subida, cruzeiro, freio aerodinâmico, aproximação inicial e final) | ±5 dB por banda de terço de oitava (bandas 17–42, 50 Hz–16 kHz), média de 20 s |
| 5.b | Som de hélice (9 condições) | ±5 dB por banda |
| 5.d | Ruído de fundo | ±3 dB por banda na recorrência |
| 5.e | Resposta em frequência | ≤ 5 dB em três bandas consecutivas (recorrência) |

O tratamento do teste 4.a.1 para aviões controlados por computador (Apêndice 5 ao AMC1 FSTD(A).300, figura 3): o atraso
**introduzido** = total − atraso inerente do sistema de comando do avião; para o A320, o atraso inerente das leis (A3)
é subtraído.

## 4. Atraso de transporte medido pela captura

- **Entrada:** degrau no barramento (`controls.pitch` etc.) injetado pelo caminho do jogador (`InputFrame.UpdateScripted`)
  num quadro marcado; o instante é o *timestamp* da amostra de entrada (tempo real, `Stopwatch`).
- **Caminho:** `FlightInput` → barramento → passo fixo (scripts com um passo de latência, A0 §4) → lei (A3, subtraída no
  A320) → superfície → física → pose → render → apresentação.
- **Saída por canal:**
  - visual: primeiro quadro apresentado (leitura assíncrona, `GraphicsDevice.TryPopFrame`) em que o horizonte se move além de
    um limiar de pixels (régua: a linha do horizonte numa região fixa da imagem) — tempo da apresentação pelo
    *timestamp* do runtime;
  - instrumento: primeiro quadro em que o PFD (E3) muda;
  - movimento: comando da plataforma (E6) ou o sinal de *cueing* da câmera;
  - som: primeiro *buffer* de áudio (E2) com a mudança.
- **Repetição:** 50 degraus por eixo, distribuição (mediana, P95, máximo); o aceite usa o máximo (≤ 150 ms; meta
  100 ms) em vsync ligado, no preset High, na GTX 1050 Ti, com quadros em voo como no jogo normal.
- Ferramenta: `--check-latency AXIS` (Game), saída no relatório de captura; teste de regressão em `tools/parity`.

## 5. Proveniência, incerteza e roteiro de dados

- Todo valor numérico de pacote e de modelo leva uma **etiqueta de proveniência** (no JSON, campo irmão `"_src"` ou
  comentário padronizado) com uma das classes: `[flt]` ensaio em voo, `[mfr]` documento do fabricante (FCOM, AFM, AC,
  APD), `[cert]` certificação (TCDS, CS-25), `[lit]` literatura, `[acc]` FDR de acidente público, `[cal]` calibrado contra
  outro dado (com o teste que calibra), `[est]` estimativa com método, `[ctm]` só tendência.
- `tools/validation/roadmap.py` gera o **roteiro de dados de validação** (o *validation data roadmap* que o AMC1
  FSTD(A).300 pede, Apêndice 2): para cada dado, a fonte, a classe, a incerteza declarada e os testes que o validam;
  um dado `[est]` sem teste aparece em vermelho.
- **Incerteza por modelo**: cada referência declara a sua (ex.: gráficos do AC lidos a ±1 % de escala; FCOM derivado
  ±2 %; FDR de acidente com a resolução do Ap. M); a tolerância efetiva do teste = a da tabela quando a fonte é `[flt]`,
  ou a da tabela somada à incerteza da fonte (registrada no relatório).

## 6. Comparação por *replay*, modelo de piloto, modos de execução, SIL/HIL, DAVE-ML

| Item | Especificação | Prioridade |
|---|---|---|
| Manobra de ensaio reproduzida | um arquivo de ensaio (CSV com entradas e saídas no tempo, unidades na coluna) vira roteiro do `QtgHarness`: as entradas acionam o simulador pela A7, as saídas são sobrepostas e comparadas com a tolerância | P1 (com a A7) |
| Modelo de piloto | McRuer (*crossover*): Y_p = K_p·e^(−τs)·(T_L·s + 1)/(T_I·s + 1), ω_c 2–4 rad/s, τ 0,2–0,4 s (McRuer & Krendel 1974; AGARD-AG-188); usado em testes de malha fechada (rastreio de arfagem, pouso com vento, ADS-33 dos rotorcraft R1) | P2 |
| Mais rápido que o tempo real e alta fidelidade offline | modos formais do `SimulationSession`: `RealTime`, `AsFastAsPossible` (*headless*, sem render), `HighFidelity` (passo 960 Hz, amostragem por ponto, tudo ligado; para referência e convergência); `--headless --speed N` documentado | P1 |
| SIL/HIL | interface de rede para um FMS/autopiloto externo ou um *joystick* com *force feedback* real (UDP com o esquema do barramento) | L |
| DAVE-ML (ANSI/AIAA S-119-2011) | exportar as tabelas aerodinâmicas medidas pelo `AeroProbe` (coeficientes e derivadas por condição) e importar modelos DAVE-ML como `aero.coefficients` (doc 10 §3.6) para comparação | L |

## 7. Dados disponíveis e faltantes

| Avião | Temos (fonte) | Falta |
|---|---|---|
| A320-214 | Airbus AC (Rev. 44: dimensões, cargas, gráficos de decolagem e pouso), EASA TCDS A.064 e E.003, ICAO EEDB (CFM56-5B4), FCOM derivado (VS1g, limites, autobrake), garantias de *specific range* (SEC), CS-25, MIL-F-8785C; testes da pesquisa 08 §12 | **séries temporais de ensaio** (todos os 2.b–2.e dinâmicos), forças de comando (o A320 é FBW: *sidestick* com forças publicadas no FCOM), espectros de som, vibrações, VMCG/VMU medidos, dados de proteção de envelope (2.h) com tempo. Fontes públicas possíveis: **FDR da NTSB** (US Airways 1549, A320, *docket* público [verificar a disponibilidade do CSV]), BEA (relatórios com gráficos: D-AXLA, AF447 A330), KNKT (QZ8501) — classe `[acc]` |
| 737 MAX 8 | APD D6-38A004 (decolagem, pouso), FCOM/FCTM, JSBSim 737 (comparação), EAIB ET302 (trim, forças, FDR em gráficos), KNKT JT610 (FDR em gráficos), FAA *Summary* (MCAS) | séries temporais de ensaio dos modos; forças de coluna medidas fora dos relatórios de acidente; som |
| Genérico | NASA (GTM para α alto, TSRV 737-100 — relatórios de pesquisa [verificar]), MIL-HDBK-1797 | — |

Para cada teste do §3 sem dado, o `QtgHarness` roda em modo **CT&M** (tendência e magnitude plausíveis) e o relatório
mostra "sem referência" — nunca "aprovado".

## 8. Mapa dos testes existentes para a numeração

| Nº | Teste existente | Situação |
|---|---|---|
| 1.a.1 | `GroundOperationsTests` (raios de curva do APD) | ✅ moldura |
| 1.b.1, 1.b.4 | `B737FlightTests` (decolagem), `A320TakeoffFieldLengthTests`, `TakeoffHarness` | ✅ moldura; referência `[mfr]` |
| 1.b.5 | `B737EngineOutTests`, `A320EngineOutTests` (2º segmento, VMCA) | ✅ |
| 1.b.7 | `LandingDistanceTests`/RTO | 🟡 |
| 1.c.1, 1.c.2, 1.d.3, 1.d.4 | `A320ClimbCruiseDescentTests`, `Performance/ClimbCruiseDescentTests` | ✅ |
| 1.e.1 | `A320LandingTests`, `LandingDistanceTests` | ✅ |
| 1.f.1, 1.f.2 | `A320EngineTests.SpoolUpFromGroundIdleAndFlightIdle`, `B737EngineTests` | ✅ |
| 2.a.1 | `B737ColumnFeelTests` | 🟡 (forças de script; E6 completa) |
| 2.c.8a | `B737FlightTests.StallSpeed`, `A320FlightTests.StallSpeedsPerConf` | ✅ |
| 2.c.9, 2.c.10, 2.d.4, 2.d.7 | `B737HandlingQualityTests`, `DynamicModesTests`, `A320HandlingQualityTests` | ✅ (referência MIL-F-8785C `[cert]`, não série temporal) |
| 2.d.1 | `A320EngineOutTests.AirMinimumControlSpeed` | ✅ |
| 2.e.3 | `CrosswindApproachTests` | 🟡 |
| 2.f | efeito solo (sem teste dedicado) | 🔴 |
| 2.g | `WindShearTests` | 🟡 (modelo; teste dos 4 casos com o *Training Aid*) |
| 2.h | — | 🔴 (A3) |
| 2.i | — | 🔴 (C) |
| 3.* | — | 🔴 (E6) |
| 4.a | — | 🔴 (§4) |
| 4.c | `RunwayLightsDisappearAtTheRvr` | 🟡 (moldura VGS) |
| 5.* | — | 🔴 (E2) |

## 9. Prioridade, custo, arquivos

- **Prioridade:** contínua; a moldura e o roteiro de dados primeiro (P1), o atraso de transporte quando a E3/E6
  existirem, o *replay* de ensaio com a A7.
- **Esforço:** `QtgHarness` e atributos ~3 dias; migração dos testes existentes ~3 dias; roteiro de dados ~3 dias;
  medição de atraso ~3 dias; *replay* de ensaio ~2 dias (com a A7).
- **CPU:** a suíte QTG roda no conjunto normal com `MaxCpuCount=2`; os testes longos marcados `[Trait("qtg","long")]`.

| Arquivo | Mudança |
|---|---|
| `tests/WingSim.Tests/Qtg/` (novo) | `QtgAttribute`, `QtgHarness`, `Tolerance`, `QtgReport`, dados de referência por avião |
| testes existentes | atributo `[Qtg]` e referência declarada |
| `tools/validation/roadmap.py`, `qtg_plots.py` | roteiro e gráficos |
| `src/WingSim.Game` | `--check-latency` |
| `src/WingSim.Simulation/SimulationSession.cs` | modos de execução formais |
| documentos | CODEMAP (testes), `tests/WingSim.Tests/README.md`, pesquisa 08/10/13 |
