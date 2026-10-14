# A6 — Avisos: GPWS/EGPWS e TAWS no nosso DEM, windshear reativo e preditivo, configuração, sobrevelocidade, TCAS e o FWC do A320

Frente A6 da [pesquisa 13 §29.4 e §30.2](../13-requisitos-simulador-completo.md). Os avisos são a parte da aviônica
que mais depende de a física, os sensores (A4) e o ambiente estarem certos: um GPWS só avisa na hora certa se o
radioaltímetro, a VS barométrica e o terreno forem os do mundo.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | O **EGPWC é um componente genérico do FDM** (`TerrainAwarenessComponent`), configurado por dados (`taws.json` do pacote: envelopes dos modos 1–7, categorias, opções), como o computador real é um só para muitos aviões com pinos de configuração | A previsão de terreno precisa do chão (`IGroundProvider`), que os scripts não veem; os envelopes são dados, não código |
| 2 | Os **envelopes dos modos 1–6** são transcritos como dados a partir do código GPL do FlightGear (`src/Instrumentation/mk_viii.cxx`, Jean-Yves Lefort, GPL-2.0-or-later, modelado sobre o Honeywell MK VIII) e conferidos contra o FAA AC 25-23, a TSO-C151d e o *Pilot's Guide* do MK V/VII; nenhum código do FG é copiado | O DO-161A e o DO-367 (RTCA) não são livres; o MK VIII do FG é a transcrição pública mais completa dos envelopes Honeywell, com licença compatível |
| 3 | O **terreno do TAWS é o nosso DEM** (Copernicus GLO-30/90 + ETOPO, o mesmo da física), não uma base reduzida a 30″ como a do EGPWS real; a base de pistas é a do OurAirports | Um TAWS mais preciso que o real só reduz alarmes falsos; quando quisermos o comportamento real (alertas sobre obstáculos que a base não tem), o pacote escolhe uma resolução degradada (`terrainResolutionM`) |
| 4 | **Windshear reativo** pelo fator F que já existe (`FFactorEstimator`), com os limiares e as regras de alarme falso do FAA AC 25-12 e da TSO-C117a; **preditivo** pelo radar da B4 (fator F estimado à frente a partir das velocidades Doppler) | O fator F é a métrica certificada; o preditivo é o mesmo cálculo sobre o campo que o radar vê |
| 5 | **Prioridades e inibições** são do pacote (o FWC do A320 importado pela A2 e reescrito em C#; o 737 com os scripts dele); o componente só publica os alertas brutos | Cada fabricante ordena os alertas de um jeito (14 CFR 25.1322) |
| 6 | **TCAS II v7.1** como componente, na fase 2, depois do tráfego (pesquisa 13 §29.16); o contrato `ITrafficEnvironment` (Core/Navigation) chega antes, com tráfego roteirizado nos testes | Sem tráfego não há o que avisar; a lógica é testável com alvos sintéticos |

Incertezas:
- os envelopes do MK VIII do FG representam a "categoria de tipo de avião" 1 e 4 da Honeywell; o A320 usa a
  configuração do `A320-main.xml:2122-2160` (categoria 1 = 255 "não informada" no FG). A categoria certa do A320 vem
  do *Pilot's Guide* [verificar];
- os limiares do FLTA (tempo de alerta e ângulos de busca) não são publicados em detalhe fora do DO-367;
  usamos os tempos nominais da TSO-C151d [verificar] e do AC 25-23;
- a tabela de sensibilidade do TCAS II v7.1 está no material da FAA (§5) e precisa ser conferida linha a linha.

## 1. O que existe

- Fator F: `src/WingSim.Environment/Weather/Shear/FFactorEstimator.cs:3-67` (instantâneo e médio em ~1 km, F =
  (dW_x/dt)/g − W_h/V); publicado como `weather.windshear_f_factor` e `_avg` (`FlightDynamics/Atmosphere/AtmosphereCoupling.cs:60-61, 109-110`).
  **Hoje ele usa o vento verdadeiro**; o sistema real estima o fator F a partir dos sensores (A4): a frente troca a
  fonte (§3).
- Microburst: `Environment/Weather/Shear/OsegueraBowlesMicroburst.cs` (NASA TM-100632), feature do campo de vento.
- Scripts de aviso: `data/aircraft/b737-max8/scripts/StallWarning.cs`, `TakeoffConfigWarning.cs`, `EngineFire.cs`;
  `data/aircraft/a320-214/scripts/StallWarning.cs`. Variáveis `warnings.*` (CODEMAP, barramento).
- O FWC do A320 do FG: `Systems/a320-fwc.xml` (416 componentes), `a320-fwc-phases.xml`, `Nasal/ECAM/*.nas`
  (ECAM-logic, ECAM-messages, fases); o importador da A2 já traduz os XML (`data/aircraft/a320-214/systems/`), e o
  `IMPORT.md` lista o Nasal a reescrever.
- O FG configura o MK VIII e os radioaltímetros no `A320-main.xml:2122-2201`; o TCAS em `:2100-2114`.

## 2. GPWS/EGPWS: modos 1–7 e TAWS

### 2.1 Entradas (todas da A4, nunca da verdade)

RA (`ra.N.height_ft`), VS barométrica e inercial, CAS, posição (IR/GNSS), rumo e trajetória, desvio de GS
(`nav.N.gs_dots`), trem, flapes, modo de pouso (*flap override*, *gear override*, *terrain inhibit*), fase de voo.

### 2.2 Envelopes (unidades de aviação dos documentos; o componente converte)

Valores do MK VIII do FG, categoria 1 [conferir contra o *Pilot's Guide* e o AC 25-23]:

| Modo | Alerta | Condição (RA em ft, VS em ft/min negativa na descida, CAS em kt) |
|---|---|---|
| 1 Razão de descida excessiva | SINK RATE | 10 < RA < 2 450 e RA < −572 − 0,6035·(VS + viés); viés com desvio de GS e *flap override* |
| | PULL UP | RA < 284: RA < −1 620 − 1,1133·VS; 284 ≤ RA < 2 450: RA < −400 − 0,4·VS |
| 2A Razão de aproximação do terreno (flapes recolhidos) | TERRAIN, PULL UP | RA < 1 220: RA < −1 579 + 0,7895·Ḣ_fech; acima: teto de 1 650 ft (CAS ≤ 190) a 2 450 ft (CAS ≥ 280), RA < 522 + 0,1968·Ḣ_fech |
| 2B (flapes de pouso) | TERRAIN | envelope reduzido (mesma forma, teto menor) |
| 3 Perda de altitude depois da decolagem | DON'T SINK | RA < 1 500 e perda > 5,4 + 0,092·RA |
| 4A Pouco terreno com trem recolhido | TOO LOW GEAR / TOO LOW TERRAIN | CAS < 190: RA < 500; 190–250 kt: RA < −1 083 + 8,333·CAS, até 1 000 ft |
| 4B Pouco terreno com flapes fora de pouso | TOO LOW FLAPS / TOO LOW TERRAIN | CAS < 159: RA < 245; acima: mesma reta, até 1 000 ft |
| 5 Abaixo da rampa | GLIDESLOPE (suave / forte) | suave: 30 < RA < 1 000 e desvio > 1,3 ponto (abaixo de 150 ft: RA > 243 − 71,43·pontos); forte: 30 < RA < 300 e desvio > 2 pontos |
| 6 Avisos | chamadas de altitude, BANK ANGLE | chamadas pela RA e pelo DH; inclinação: > 55° acima de 2 450 ft, reta interpolada até 10° a 5–30 ft (categoria 2 do FG) |
| 7 Windshear reativo | WINDSHEAR (§3) | — |
| TAWS FLTA | CAUTION TERRAIN / TERRAIN AHEAD PULL UP | §2.3 |
| TAWS PDA / TCF | TOO LOW TERRAIN | piso de distância à pista mais próxima (curva de piso em função da distância, AC 25-23 [verificar]) |

O Ḣ_fech do modo 2 é a derivada da RA filtrada (o filtro do MK VIII é parte do dado). A ordem de repetição (SINK
RATE a cada 20 % de perda de altura, PULL UP contínuo) vem do mesmo código e do *Pilot's Guide*.

### 2.3 Terreno à frente (FLTA) e tela de terreno

- Busca à frente pela trajetória prevista (posição, trajetória, ângulo de trajetória, curva atual), em leque de
  ±(3° + curva) [est], até o tempo de previsão: cuidado ≈ 60 s e aviso ≈ 30 s antes do impacto previsto [TSO-C151d
  verificar], reduzidos perto da pista (TCF).
- Teste de cada ponto contra o terreno do DEM + uma margem de altura que cresce com a distância da pista (até 700 ft
  em rota [est]).
- Tela de terreno (desenhada na E3): cores pela altura relativa (vermelho > 2 000 ft acima do avião, âmbar
  1 000–2 000, verde abaixo, magenta sem dado) [verificar contra o *Pilot's Guide*]; amostrada do DEM numa grade
  polar (64 × 128) a 1 Hz.
- Panes: `failures.taws.*` (base de terreno, posição inválida → TERR FAIL); posição falsa por *spoofing* (A4 §6.3)
  produz alertas falsos, como relatado em voo.

## 3. Windshear

### 3.1 Reativo

- O fator F passa a ser estimado como no avião: dW_x/dt = (dV_tas/dt) − (dV_gs,x/dt) pelos sensores (ADR + IR), e
  W_h/V pela VS inercial menos a trajetória no ar (AC 25-12; Bowles, programa de windshear da NASA Langley, a mesma
  referência do `FFactorEstimator`) [verificar a forma exata de estimação no AC].
  O `FFactorEstimator` da verdade continua para diagnóstico e para o teste que compara os dois.
- Alertas (TSO-C117a e AC 25-12 [verificar números]): aviso de cisalhamento com perda de desempenho quando F̄ ≥ ~0,13
  sustentado; aviso de cuidado com ganho de desempenho; ativo entre a decolagem e 1 500 ft RA e na aproximação abaixo
  de 1 000 ft.
- Requisitos de alarme falso: nenhum aviso em turbulência moderada de Dryden (σ_w de MIL-HDBK-1797 moderada) na
  aproximação (AC 25-12 exige taxa de alarme falso muito baixa).

### 3.2 Preditivo (PWS, depois do radar da B4)

- O radar da B4 mede velocidade radial em células à frente; o fator F à frente é F ≈ (∂V_r/∂r)·V/g − w/V, com w de
  uma estimativa de continuidade (perfil do Oseguera–Bowles: w ∝ divergência × altura) [Britt & Bracalente,
  NASA CP-10139, 1994].
- Avisos por distância e ângulo (≈ 0,5–3 NM, ±25° [verificar TSO-C63e/AC 20-182]), inibidos acima de 1 200 ft RA
  e durante parte da corrida de decolagem.
- O teste usa a mesma célula da B4 que causa a turbulência: o PWS avisa onde o avião depois encontra o cisalhamento.

## 4. Configuração, sobrevelocidade e outros

| Aviso | Lógica (pacote) | Origem dos números |
|---|---|---|
| Configuração de decolagem | manetes em TOGA/FLX com flapes, slats, spoilers, freio de estacionamento, *pitch trim* fora da faixa (A320: T.O CONFIG, FWC) | FCOM [verificar]; 737 já tem `TakeoffConfigWarning.cs` |
| Configuração de pouso | trem não travado com flapes de pouso ou RA < 750 ft e manetes em idle (A320: LANDING GEAR NOT DOWN, FWC) | FCOM |
| Sobrevelocidade | CAS > VMO + 4 kt ou Mach > MMO + 0,006 (A320 [verificar]); VFE/VLE por configuração; 737: *clacker* | TCDS A.064 (VMO 350, MMO 0,82) |
| Estol | já existe (`StallWarning.cs`, CS 25.207); A320 em lei alternada/direta | A3 |
| Velocidade baixa | SPEED SPEED SPEED (A320, FAC) | A3 |
| Altitude | alerta de desvio da altitude selecionada (FCU) | A5 |
| *Master warning/caution* | agregação do pacote | FWC |

## 5. TCAS II (fase 2, depois do tráfego)

- Entradas: alvos pelo `ITrafficEnvironment` (posição, altitude-pressão do *transponder* com quantização de 25/100
  ft, velocidade), com a geometria e a linha de visada de 1 030/1 090 MHz do §6.1 da A4.
- Lógica da v7.1 (FAA, *Introduction to TCAS II Version 7.1*, fev/2011, domínio público): τ = distância/velocidade de
  aproximação; limiares por nível de sensibilidade [verificar a tabela no documento]:

| SL | Altitude | τ TA (s) | τ RA (s) | DMOD TA/RA (NM) | ZTHR TA/RA (ft) | ALIM (ft) |
|---|---|---|---|---|---|---|
| 2 | < 1 000 ft AGL | 20 | — | 0,30 / — | 850 / — | — |
| 3 | 1 000–2 350 ft AGL | 25 | 15 | 0,33 / 0,20 | 850 / 600 | 300 |
| 4 | 2 350–5 000 ft | 30 | 20 | 0,48 / 0,35 | 850 / 600 | 300 |
| 5 | 5 000–10 000 ft | 40 | 25 | 0,75 / 0,55 | 850 / 600 | 350 |
| 6 | 10 000–20 000 ft | 45 | 30 | 1,00 / 0,80 | 850 / 600 | 400 |
| 7 | 20 000–42 000 ft | 48 | 35 | 1,30 / 1,10 | 850 / 700 | 600 |
| 7 | > 42 000 ft | 48 | 35 | 1,30 / 1,10 | 1 200 / 800 | 700 |

- Seleção do sentido e da força do RA (CLIMB, DESCEND, ADJUST VERTICAL SPEED, crossing, reversão), coordenação entre
  dois TCAS (os dois aviões simulados), inibições por altitude (sem DESCEND abaixo de 1 100 ft, etc.).
- O A320 com AP/FD TCAS (modo da A5 fase 2) segue o RA.
- ADS-B *out/in* e o *transponder* Mode S entram com o tráfego; ACAS X fica registrado como evolução.

## 6. O FWC do A320 e a A3

- A lógica do FWC vem do grafo importado (A2: `a320-fwc.xml`, `a320-fwc-phases.xml`) e das mensagens do ECAM (Nasal
  reescrito em C#: `Fwc.cs`, `EcamMessages.cs`), com as **fases de voo** do FWC (1–10) e as inibições por fase.
- Os alertas desta frente entram no FWC como entradas (`gpws.*`, `windshear.*`, `tcas.*`), e o FWC decide prioridade,
  som (E2) e mensagem (E3). Os alertas da A3 (lei, ELAC, hidráulico) e da A2 entram pelo mesmo caminho.
- Prioridade sonora [verificar a do FCOM do A320; a ordem certificada segue o 25.1322 e o AC 25.1322-1]: windshear,
  estol, GPWS/TAWS acima de TCAS; TCAS inibido durante alertas de GPWS e windshear.

## 7. Entradas e saídas, dependências, frequência

- **Barramento:** `gpws.mode1_sink`, `.mode1_pullup`, `.mode2`, `.mode3`, `.mode4_gear|flaps|terrain`, `.mode5_soft|hard`,
  `.bank_angle`, `.callout_ft`, `taws.caution`, `taws.warning`, `taws.terrain_display_*` (para a E3), `windshear.reactive_caution|warning`,
  `windshear.pws_caution|warning`, `tcas.ta`, `tcas.ra_sense`, `tcas.ra_vs_target_fpm`; panes `failures.gpws`,
  `failures.taws.terrain_db`, `failures.tcas`. Os alertas finais do pacote em `warnings.*` (E2 toca, E3 mostra).
- **Dependências:** A4 (todas as entradas), B4 (radar para o PWS), tráfego (TCAS), A2/A3 (FWC); `Core/Navigation`
  (`ITrafficEnvironment`), `FlightDynamics/Warnings` (componentes), `World` (base de pistas para o TCF, terreno pelo
  `IGroundProvider`). Nenhuma aresta nova.
- **Frequência:** modos 1–6 a 20 Hz (o MK VIII roda a ~20 Hz [verificar]), FLTA a 1–2 Hz, TCAS a 1 Hz (ciclo de
  vigilância), windshear reativo a 20 Hz.

## 8. Limites de validade

- Envelopes de uma categoria Honeywell; outras famílias (Collins, Thales) diferem em detalhes.
- O FLTA usa o DEM; obstáculos artificiais (torres) só depois das luzes de obstáculo da pesquisa 13 §14 (dados OSM).
- O PWS depende da física do radar (B4) e herda as limitações dela (célula sem precipitação = sem eco: microburst
  seco não é visto, como no real).

## 9. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `Mode1BoundaryMatchesTheEnvelope` | `tests/WingSim.Tests/Warnings/GpwsTests.cs` | descidas sintéticas em 12 pontos do envelope: o alerta dispara quando a reta é cruzada, ±1 passo de 20 Hz e ±2 % da VS; nenhum alerta 5 % dentro do envelope |
| `Mode2To6BoundaryPoints` | idem | idem para 2A, 3, 4A, 4B, 5, 6 (pontos tabelados no teste com a fonte) |
| `GpwsUsesSensorsNotTruth` | idem | com o RA 1 falho (`Railed`), o modo 1 usa o RA 2 ou fica inoperante com TERR/GPWS FAULT, nunca a altura verdadeira |
| `ControlledFlightIntoTerrainIsWarned` | `Warnings/TawsTests.cs` | voo nivelado a 250 kt contra uma montanha do DEM de teste: CAUTION entre 50 e 70 s antes do impacto, WARNING entre 25 e 35 s [após verificação da TSO] |
| `NoNuisanceOnAStandardApproach` | idem | ILS de 3° a uma pista do OurAirports com relevo real próximo (caso versionado): nenhum alerta de 2 500 ft ao toque |
| `ReactiveWindshearWarnsInsideAMicroburst` | `Warnings/WindshearTests.cs` | microburst de Oseguera–Bowles na aproximação (caso do FAA *Windshear Training Aid*): aviso quando F̄ (dos sensores) ≥ limiar; o F̄ dos sensores segue o da verdade ±0,02 |
| `NoWindshearAlertInModerateTurbulence` | idem | 50 aproximações com Dryden moderada e sementes diferentes: zero alertas |
| `PredictiveWindshearSeesTheCellAhead` | idem (com a B4) | célula da B4 a 3 NM: PWS avisa; o avião que continua encontra F̄ ≥ limiar na posição avisada |
| `TakeoffAndLandingConfigWarnings` | `A320/A320WarningTests.cs` | T.O CONFIG com flapes recolhidos e TOGA; LANDING GEAR NOT DOWN a 700 ft RA em idle |
| `OverspeedAtVmoPlusFour` | idem | aviso a 354 ± 1 kt; MMO + 0,006 |
| `TcasTaAndRaTimes` | `Warnings/TcasTests.cs` | encontro frontal a FL350 com 480 kt cada: TA em τ = 48 ± 1 s, RA em τ = 35 ± 1 s; RA coordenado de sentidos opostos entre os dois aviões |
| `TcasInhibitedByGpws` | idem | com PULL UP ativo, o RA não é anunciado |
| `WarningsAllocateNothing` | `AllocationAssert` | 0 B por passo |

## 10. Prioridade, custo, arquivos

- **Prioridade:** P1 depois da A4 (entradas) e junto da A3 (FWC). PWS depois da B4; TCAS depois do tráfego.
- **Esforço:** modos 1–6 ~4 dias; FLTA e tela ~4 dias; windshear reativo ~2 dias; preditivo ~3 dias (com a B4);
  avisos de configuração no FWC ~3 dias; TCAS ~6 dias.
- **CPU:** modos 1–6 < 2 µs/passo médio; FLTA ~0,3 ms a 2 Hz (≈ 400 consultas de terreno [est]); TCAS < 50 µs a 1 Hz
  para 20 alvos.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/Warnings/` (novo) | `TerrainAwarenessComponent` (modos 1–6, FLTA, TCF, tela), `ReactiveWindshearComponent`, `TcasComponent`; registro no `ComponentRegistry` |
| `src/WingSim.Environment/Weather/Shear/FFactorEstimator.cs` | sem mudança (continua a referência da verdade); o estimador dos sensores fica no componente |
| `src/WingSim.Core/Navigation/` | `ITrafficEnvironment` |
| `src/WingSim.Packages` | esquema `taws.json` (envelopes por modo como tabelas, categorias, opções) |
| pacotes | `taws.json`, scripts `Fwc.cs`, `EcamMessages.cs` (A320), `GroundProximity.cs`/`TakeoffConfigWarning.cs` (737), `failures.json` |
| documentos | CODEMAP (Warnings), README do FlightDynamics, `AIRCRAFT_PACKAGES.md` (`taws.json`), `CREDITS.md` (FlightGear MK VIII como fonte dos envelopes, GPL-2.0-or-later) |

## 11. Fontes

- FlightGear, `src/Instrumentation/mk_viii.cxx` (https://gitlab.com/flightgear/flightgear, GPL-2.0-or-later):
  envelopes e filtros do MK VIII (lidos em 2026-10-14; funções `m1_t1_min_agl1/2`, `Mode2Handler::is_a`,
  `m3_t1_max_alt_loss`, `m4_t1_min_agl2`, `Mode5Handler::is_hard/is_soft`, `m6_t2_is_bank_angle`).
- FAA TSO-C151d (TAWS, 2017; cópia em https://skybrary.aero/sites/default/files/bookshelf/32933.pdf), AC 25-23 (instalação
  de TAWS), TSO-C117a e AC 25-12 (windshear), TSO-C119 e *Introduction to TCAS II Version 7.1* (2011): domínio público.
- RTCA DO-161A, DO-367, DO-185B: não livres (citados, não transcritos).
- Honeywell, *MK V and MK VII EGPWS Pilot's Guide* (060-4241-000): material público do fabricante, usado para conferir.
- FAA, *Windshear Training Aid* (1987): perfis de microburst para os testes.
