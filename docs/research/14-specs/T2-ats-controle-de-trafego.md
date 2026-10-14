# T2 — Serviços de tráfego aéreo: ATIS, autorização, solo, torre, saída/aproximação e controle de área

**Decisão do dono (2026-10-14, "SUMA importância"):** ATC é requisito. Esta frente especifica os serviços de
tráfego aéreo para o usuário e para o tráfego IA da [T1](T1-trafego-ia-e-veiculos-de-solo.md) **no mesmo sistema**,
com as regras e a fraseologia da ICAO, da FAA e do **DECEA** (o dono é brasileiro: fraseologia em português e em
inglês como no Brasil), voz sintética **offline** e rádios com alcance físico.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Um **sistema de ATC único** com fichas de progressão de voo (*strips*) e máquina de estados por aeronave; usuário e IA são iguais para o controlador | Separação, sequência e conflitos só fazem sentido com todos no mesmo modelo |
| 2 | **Regras como dados** por região: ICAO (Doc 4444 PANS-ATM, Doc 8168 PANS-OPS para esperas), FAA (JO 7110.65) para aeroportos dos EUA, DECEA (ICA 100-12 Regras do Ar, ICA 100-37 Serviços de Tráfego Aéreo, MCA 100-16 Fraseologia) para o Brasil; mínimos, frases e idiomas por FIR | Cada país tem a sua; o comportamento não pode estar escrito no código |
| 3 | **Fraseologia por gramática** (modelos de frase com campos tipados: indicativo, nível, rumo, frequência, pista) em inglês e português, testada contra os exemplos do Doc 9432 e do MCA 100-16 | Conformidade verificável; a mesma gramática gera a fala, o texto e (depois) restringe o reconhecimento de voz |
| 4 | **Voz offline**: TTS local (Piper ou equivalente) **como processo separado**, com a licença de cada voz conferida (só GPL-compatível ou CC-BY; nunca NC); várias vozes por controlador; nenhum serviço externo obrigatório | Requisito do dono; o motor do Piper atual (`piper1-gpl`) é GPL-3.0 (o original MIT foi arquivado em 10/2025) e as vozes têm licenças próprias (MODEL_CARD) |
| 5 | **Rádio físico**: o COM do avião (receptor da A4) com alcance por linha de visada sobre o DEM, *squelch*, transmissões bloqueadas/sobrepostas e espaçamento de 8,33 kHz onde se aplica | O controlador "some" atrás da serra, como no real; frequências erradas não funcionam |
| 6 | Lado do piloto: **respostas por menu/tecla primeiro** (o *readback* gerado pela gramática), reconhecimento de voz local depois (whisper.cpp, MIT, com a gramática restringindo) | Usabilidade imediata, sem dependência pesada |
| 7 | Integração: autorizações alimentam o plano do FMS (A5); o controlador vigia o usuário pelo *transponder*/ADS-B (A4); o IOS (A1) pode sobrepor ou injetar eventos de ATC | Mesma cadeia física e de sistemas do resto do simulador |

Incertezas:
- edições vigentes dos documentos do DECEA (ICA 100-12, ICA 100-37, MCA 100-16) e termos de reprodução
  [verificar em publicacoes.decea.mil.br]; o Doc 4444 e o Doc 9432 da ICAO **não são livres** (citamos e
  parafraseamos regras; exemplos de frase transcritos só os necessários para os testes, como citação);
- capacidades declaradas de pista de SBGR e SBSP (publicadas pelo DECEA/CGNA) [verificar números e ano];
- licenças das vozes em português do Piper [verificar cada MODEL_CARD].

## 1. O que existe

- METAR/TAF: `src/WingSim.Environment/Weather/Metar/MetarParser.cs`, `MetarReport.cs`, `MetarScenarioBuilder.cs`;
  fonte real `Simulation/Weather/AviationWeatherSource.cs` (AWC); a B1 transforma o TAF em linha do tempo e publica
  `weather.qnh_local_hpa`.
- Aeroportos: `World/Airports/Database/AirportCatalog.cs` (OurAirports: pistas, **frequências**, *stands*),
  `AirportFeatures` (taxiways, pontos de espera), `RunwayLineUp`; a T1 constrói o grafo de táxi.
- Tráfego e *transponder*: T1 (IA, vivo), A4 (COM, *transponder*/ADS-B), A6 (TCAS).
- Navdata e FMS: A5 (CIFP nos EUA).
- Áudio: E2 (mixer, rádio com filtro de banda e ruído).
- IOS: A1 §5 (menu de panes; ganha a página de ATC).

## 2. Serviços

| Serviço | Responsabilidade |
|---|---|
| ATIS | mensagem gerada do METAR real (decodificado) e da configuração: letra da informação (troca a cada METAR novo ou mudança de pista), pista em uso, aproximação esperada, vento, visibilidade/RVR, tempo presente, nuvens, temperatura/ponto de orvalho, QNH (e QFE onde se usa), avisos (NOTAM sintéticos), "informe ao primeiro contato que tem a informação X"; inglês e português no Brasil [verificar prática por aeroporto] |
| Autorização (*clearance delivery*) | autorização de rota (destino, SID ou vetores, altitude inicial, frequência de saída, *squawk*) |
| Solo | *pushback* (T1), táxi com rota no grafo e pontos de espera (*hold short*), travessias de pista |
| Torre | alinhamento, decolagem, pouso, arremetida, circuito VFR, sequência na final, separação de esteira na partida |
| Saída / aproximação (APP) | vetores radar, subida/descida, sequência de chegada, esperas, autorização de aproximação, transferência para a torre |
| Controle de área (ACC) | rota, níveis, separação em rota, transferências entre setores |

## 3. Lógica de ATC

- **Ficha e estados por aeronave:** plano (origem, destino, rota, nível, tipo, categoria de esteira), autorização vigente
  (rota, nível, rumo, velocidade, frequência), estado (no *stand*, *pushback*, táxi, espera, pista, partida, rota,
  chegada, aproximação, pouso, táxi de chegada), setor e frequência.
- **Separação** (dados por região): radar 3 NM (terminal) e 5 NM (rota) [Doc 4444 cap. 8]; vertical 1 000 ft
  (RVSM FL290–FL410) e 2 000 ft acima; esteira por categorias ICAO ou RECAT-EU (tabela `data/atm/wake_separation.json`
  da B5), em distância na aproximação e em tempo na partida; separação de pista (ocupação, uma por vez).
- **Sequenciamento**: chegadas por tempo estimado na pista com espaçamento pela esteira e pela ocupação (*arrival
  manager* simples), vetores de alongamento/encurtamento e ajustes de velocidade; partidas pela fila no ponto de espera
  e intervalos de esteira.
- **Esperas** pelo Doc 8168 (entradas direta, paralela e deslocada; tempos e velocidades por nível).
- **Capacidade e ocupação** de pista: tempo de ocupação médio por tipo e saída, conflito partida–chegada (partida
  autorizada se a chegada está além de x NM).
- **Táxi**: rota no grafo da T1 com nomes das taxiways e pontos de espera; LVP (CAT II/III): áreas críticas do ILS
  protegidas, espaçamento maior, rotas de baixa visibilidade [simplificado].
- **Detecção de conflito** (tipo STCA): previsão de CPA a 2 min; instrução de resolução; o TCAS (A6) dos aviões é
  independente.
- **Desvio do piloto** (*pilot deviation*): desvio de altitude > 200 ft [est] da autorizada, de rumo > 15°, entrada na
  pista sem autorização → instrução corretiva e registro (A7, *debrief*).
- **Transferências** entre setores e frequências por fronteiras de setor (dados) e por fase.

## 4. Rádios

- COM 1/2 (A4) com frequências do OurAirports `frequencies.csv` e da navdata; transmissões só chegam com linha de visada
  e potência acima do limiar (modelo de rádio da A4 §6.1 em VHF de 118–137 MHz), com ruído e *squelch*.
- **Transmissões sobrepostas** (dois transmitindo juntos): o receptor ouve a mais forte com heteródino, ou nenhuma
  inteligível; o controlador pede "repita"; ninguém transmite enquanto a frequência está ocupada (IA espera a sua vez).
- **8,33 kHz**: canais nomeados (ex.: 132,005) mapeados para as frequências; aplicado onde a região exige (Europa);
  25 kHz no resto.
- Áudio pela E2 (filtro de banda de rádio, compressão, ruído de fundo, *squelch tail*).

## 5. Voz

- **TTS offline** em processo separado (comunicação por *pipe*), carregado sob demanda:
  - Piper: motor `OHF-Voice/piper1-gpl` (GPL-3.0) ou a versão MIT arquivada (`rhasspy/piper`); usar como **programa
    separado** evita a questão de ligação com o código do WingSim; espeak-ng (fonemas) é GPL;
  - vozes: só as de licença GPL-compatível ou CC-BY (MODEL_CARD de cada uma); vozes inglesas com sotaques variados e
    vozes pt-BR [verificar disponíveis]; várias por controlador (sorteio determinístico por posição);
  - alternativa a avaliar: outros TTS locais com licença compatível [verificar].
- **Reconhecimento de voz** (fase 5): whisper.cpp (MIT) local, com a gramática de fraseologia para restringir a
  decodificação; *push-to-talk* do *binding*.
- Sem voz instalada: texto na tela (legenda) e o som de rádio sem fala.

## 6. Integração

- Autorizações → plano do FMS (A5): SID/STAR/aproximação, níveis e restrições; vetores como modo HDG.
- Vigilância do usuário pelo *transponder*/ADS-B (A4): altitude Mode C/S, *squawk*, IDENT; falha de *transponder*
  (A1) → "radar contact lost".
- IOS: forçar pista, mudar ATIS, injetar evento (arremetida ordenada, mudança de pista, espera), silenciar ATC,
  assumir uma posição de controlador (o instrutor fala pelo microfone).
- A7 grava as transmissões (texto) com o passo; o *debrief* mostra desvios.

## 7. Entradas e saídas, dependências, frequência, custo

- **Barramento (usuário):** `atc.clearance.*` (altitude, rumo, velocidade, rota, frequência, *squawk*), `atc.atis_letter`,
  `atc.last_instruction_id`; `radio.com.N.freq_mhz`, `.rx_signal`; respostas do piloto por ação de *binding*.
- **Dependências:** `Simulation/Atc` (lógica, fichas, regras), T1 (tráfego, grafo), A4 (rádios, *transponder*), A5
  (FMS), E2 (áudio), `Game` (menus, legendas), processo externo de TTS. Nenhuma aresta nova.
- **Frequência:** ciclo do ATC a 1 Hz (decisões), detecção de conflito a 0,2–1 Hz, rádio por evento.
- **Custo [est, medir]:** < 50 µs por aeronave por ciclo de ATC; 100 aeronaves < 5 ms/s; TTS fora do processo do jogo
  (núcleo separado, prioridade baixa; respeitar a regra de carga da máquina).

## 8. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `AtisMatchesTheMetar` | `tests/WingSim.Tests/Atc/AtisTests.cs` | 30 METARs reais versionados (SBGR, SBSP, KJFK, EGLL): todos os campos do ATIS = os decodificados; letra muda com METAR novo; QNH em hPa (Brasil/Europa) ou inHg (EUA) |
| `SeparationNeverBelowMinima` | `Atc/SeparationTests.cs` | 200 execuções automáticas (*headless*, sementes diferentes) de 2 h com 40 IA na TMA de São Paulo: separação radar, vertical e de esteira nunca abaixo dos mínimos da região |
| `PhraseologyMatchesDoc9432` | `Atc/PhraseologyTests.cs` | as frases geradas para os casos de exemplo do Doc 9432 (inglês) e do MCA 100-16 (português) iguais ao exemplo, com os campos substituídos (tabela de casos com a seção citada) |
| `RunwayThroughputWithinCapacity` | `Atc/CapacityTests.cs` | SBGR e SBSP em hora de pico sintética: movimentos por hora entre 85 % e 100 % da capacidade declarada publicada [verificar valores], nunca acima |
| `TaxiClearanceFollowsTheGraph` | `Atc/GroundTests.cs` | rota autorizada = caminho mais curto permitido; pontos de espera antes de cada pista cruzada |
| `HoldingEntryByDoc8168` | `Atc/HoldingTests.cs` | as três entradas pelos setores do PANS-OPS |
| `RadioShadowedByTerrain` | `Atc/RadioTests.cs` | APP atrás da serra a 20 NM e 2 000 ft: sem recepção; a 6 000 ft: recebe |
| `SteppedOnTransmission` | idem | duas transmissões simultâneas: o receptor ouve a mais forte com heteródino ou nada; o controlador pede repetição |
| `PilotDeviationIsDetected` | `Atc/DeviationTests.cs` | usuário 300 ft acima da autorizada: instrução corretiva em ≤ 10 s e registro |
| `IosCanInjectAtcEvents` | `Atc/IosTests.cs` | arremetida ordenada injetada: a instrução sai na frequência certa e a IA/usuário recebe |
| `AtcAllocatesNothingPerTick` | `AllocationAssert` | 0 B por ciclo em regime |

## 9. Fases (com a T1)

1. Veículos de solo e *pushback* do usuário (T1).
2. Tráfego IA no solo e no circuito (T1).
3. **ATIS, solo e torre** (esta frente): ATIS do METAR, autorização, táxi, torre, circuito; TTS; respostas por menu.
4. **Saída e aproximação** com vetores e procedimentos (CIFP nos EUA; vetores no resto), esperas, sequenciamento.
5. **Controle de área** e tráfego ao vivo (T1 §4); reconhecimento de voz.

## 10. Arquivos

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Simulation/Atc/` (novo) | `AtcSystem`, `FlightStrip`, `Controller` por serviço, `Sequencer`, `ConflictProbe`, `Holding`, `AtisBuilder`, `Phraseology` (gramáticas), `RegionRules` |
| `data/atm/` (novo) | regras por região (mínimos, idiomas), gramáticas en/pt, setores e frequências sintéticos, `wake_separation.json` (B5) |
| `src/WingSim.Engine/Audio` (E2) | canal de rádio, TTS por processo externo |
| `src/WingSim.Game/Menus` | página de ATC (respostas, legendas), IOS de ATC |
| `tools/tts/` (novo) | instalação e verificação das vozes (licenças registradas) |
| documentos | CODEMAP (ATC), READMEs, `CREDITS.md` (vozes, motores de TTS), pesquisa 13 §18 |

## 11. Referências

- ICAO Doc 4444 (PANS-ATM), Doc 8168 (PANS-OPS), Doc 9432 (*Manual of Radiotelephony*): não livres (citados).
- FAA JO 7110.65 (*Air Traffic Control*): domínio público.
- DECEA: ICA 100-12 (*Regras do Ar*), ICA 100-37 (*Serviços de Tráfego Aéreo*), MCA 100-16 (*Fraseologia de Tráfego
  Aéreo*) [verificar edições e termos]; capacidade declarada dos aeroportos (CGNA) [verificar].
- Piper TTS (`OHF-Voice/piper1-gpl`, GPL-3.0; `rhasspy/piper`, MIT, arquivado em 10/2025); whisper.cpp (MIT).
