# Lacunas frente à especificação e backlog (2026-10-10)

A especificação está no `CLAUDE.md`: simulador **realista, não arcade**, realista tanto na física quanto
no visual, inclusive nas cores. Este documento compara essa meta com o que existe de fato e diz qual
frente cuida de cada lacuna.

O inventário completo da especificação ampla do dono (28 seções, de aerodinâmica a ATC) contra o estado atual, com os
acréscimos de um simulador profissional e o plano de frentes, está em [13-requisitos-simulador-completo.md](13-requisitos-simulador-completo.md).

- Revisar o documento a cada integração.
- Revisão de todas as docs em 2026-10-16 (pedido do dono): os defeitos de frentes dadas como concluídas foram para a
  [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md), com causa e critério; o que é de outra frente aponta para a especificação dela; as linhas
  desatualizadas foram corrigidas. Regra: uma frente só é concluída sem defeito aberto do próprio escopo.
- Nada sai de "faltando" sem um critério de aceite **medido**: dados publicados, referência
  colorimétrica, teste automatizado ou comparação de screenshots.

**Legenda:**
- ✅ feito e validado
- 🟡 parcial / sem validação objetiva
- 🔴 faltando
- ▶ em andamento (frente)
- ⏸ pausado pelo dono ou fora da frota atual
- ➖ fora de escopo ou deliberadamente de outro jeito (a razão está na linha)
- — extensão sem uso ainda (entra com a frente que precisar)

## 1. Experiência de simulador

| Item | Estado | Frente / critério |
|---|---|---|
| Menu de configuração do voo: aeronave, aeroporto/pista/gate, data/hora/estação, clima, peso/combustível | ✅ | UI: tela inicial com cena 3D ao vivo; `docs/screenshots/ui-setup-*.png`. Pinturas e variantes: [P1](14-specs/P1-arquitetura-de-pacotes.md).4. Aeroportos: os do OurAirports pelo globo (W3 e SETUP). |
| Seletor de aeroporto em globo (aba Localização) | 🟡 2026-10-15 | `Engine/Globe`, `Game/Menus/LocationGlobe`: globo com o mapa-base (nível 0 montado das imagens de nível 4, em cache) e as imagens por demanda, atmosfera de espalhamento simples e o Sol da sessão; os ~73 000 aeroportos do OurAirports em uma chamada instanciada, por classe e distância (grandes no globo inteiro, regionais a 3 000 km, aeródromos a 600 km, pistas de grama e hidroportos a 200 km, helipontos a 80 km), rótulos sem sobreposição; mouse, teclado e gamepad; busca e clique pelo mesmo `SelectAirport` (`GlobeSelectorTests`); ao selecionar, aproximação ao aeroporto com as pistas em escala e números de cabeceira, pista em uso pelo vento (METAR/campo/manual), seta do vento e o ponto de partida; painel com pistas e frequências (banco OurAirports v2); "Vista na pista" mantém a prévia 3D. Relevo: o terreno do mundo em volta do aeroporto selecionado (os tiles do próprio mundo, esmaecido até 150 km; normais e saias), que marcadores, aproximação e seleção compartilham. Falta: relevo fora dessa região (o resto do globo é o elipsoide), imagem melhor que o Blue Marble onde não há Sentinel-2 (Innsbruck fica borrado de perto), luzes das cidades no lado noturno, rótulos sem colisão com os painéis, METAR de outro aeroporto antes de selecioná-lo |
| Menu de pausa (reposicionar, trocar clima/hora/avião, sair) | ✅ | UI: hora animada e clima misturado em 6 s; troca de avião em voo verificada por `--ui-screenshot change-aircraft` (medida com o E-2D, hoje arquivado: 17,7 s, maior quadro durante a carga 121 ms); o tempo de carga do A320 é medido pelo perfil de carga da P1.0 e reduzido na P1.1/P1.5. |
| Configurações persistentes: gráficos, controles com editor de bindings e curvas, unidades | ✅ | UI: `settings.json` na pasta do usuário; bindings padrão = teclas antigas (teste `InputBindingsTests`). Sem perfis por joystick/modelo de manche ainda (🟡). |
| Tela de carregamento sem travar a janela | ✅ | UI: carga em thread com uploads de GPU em lote no thread principal (orçamento de 12 ms/quadro). A compilação Roslyn dos scripts domina o tempo (≈ 10–15 s). |
| Cockpit 3D com instrumentos (PFD, ND, EICAS, standby), MCP | 🟡 | cabine 3D do A320 convertida do FlightGear (E1 fase 1, `cockpit.json`); telas: [E3](14-specs/E3-displays.md); controles clicáveis: P1.3; FCU e piloto automático: [A5](14-specs/A5-piloto-automatico-a320.md) |
| Áudio: motores, vento, trem, toque, avisos (GPWS, stall, config) | 🟡 2026-10-16 | [E2](14-specs/E2-audio.md) implementada: `WingSim.Audio`, A320 e 737 (EPNL a ±3 do TCDS, marcha lenta no solo a 1,7 dB da ACRP 11-02, cabine em cruzeiro no publicado). Falta: (a) avisos da FWC do A320 (CRC de *overspeed* e *master warning*, *C-chord*, RETARD, *callouts*), chamadas de cabine e GPWS: esperam a [A6](14-specs/A6-avisos.md) e o Nasal reescrito (`IAircraftContext.DefineSound` e `sound.<name>.play/stop/param` prontos; o *chime* de *master caution* já liga na `ecam.warnings.master_caution_light`, entrada pendente do Nasal); (b) APU (entrada `engines.3.n1` do Nasal, P1.1) e ar-condicionado (as válvulas dos *packs* do grafo ficam fechadas: `systems.air_conditioning.valves.flow_control_valve_N` = 0; o som `cockpit_ecs` espera o ATA 21); (c) a cabine na aproximação dá 58 dB(A) (só TBL, motores e trem pela parede, sem o ar-condicionado); sem referência publicada por fase de voo para calibrar (FAA AC 20-133 dá ≈ 70 dB(A) ou mais em voo); (d) solo: sem descorrelação por turbulência dos dois caminhos (Daigle 1979), o vale do efeito de solo a longa distância rasante fica fundo demais (−32 dB a 500 Hz a 1,2 km sobre grama); (e) jato em dois fluxos (o núcleo em baixa potência entra por uma fonte própria `core_low` calibrada na marcha lenta); (f) o pico lateral da certificação cai perto da decolagem (30–60 m de altura) e não a ~300 m: atenuação lateral (SAE AIR 5662) e instalação do motor; (g) LEAP-1B sem dado de marcha lenta publicado (usa o CFM56-7B do 737-700); (h) saída 5.1/HRTF; (i) `PartSixtySoundHarness` sem gravação real; (j) ouvinte na cabine de passageiros (não há câmera de cabine) Feito em 2026-10-16: a queda ao abrir o dispositivo no ALSA e o SDL2 sem PipeWire/PulseAudio (`monogame/issues/010`, `--check-audio-device`), o volume de escuta (cabine em cruzeiro a −20 LUFS) e o piso da ventilação dos aviônicos, o zoom e a órbita (sem Doppler da câmera, distância de referência pelo tamanho da fonte, *crossfade* do filtro). Falta também: fonte distribuída do jato (vários pontos ao longo da pluma) para a escuta a poucos metros; os *packs* (ATA 21) completam o piso de 60–65 dB(A) da cabine |
| Replay, câmeras externas livres, câmera de torre | 🔴 | replay: [A7](14-specs/A7-gravador-replay-debrief.md); câmeras externas livres e de torre: sem frente ainda |

## 2. Física e desempenho

| Item | Estado | Frente / critério |
|---|---|---|
| 6-DOF, aero por faixas, Mach, flaps/slats/spoilers, efeito solo | ✅ | B737FlightTests, AeroCharacteristics |
| Estol: quebra gradual, histerese, stick shaker (FAR 25.207), feel da coluna com EFS | ✅ | ColumnFeelTests, StallSpeed |
| Densidade (temperatura, QNH, umidade) → TAS, empuxo, distância de decolagem | ✅ | PERF: `EnvironmentEffectsTests`, matriz Boeing D6-38A004 (docs/research/07) |
| Motor *flat-rated* (LEAP-1B: ISA+15), limite de N1 por TAT/altitude | ✅ | PERF: `TurbofanRatingTests` (docs/research/07 §2) |
| Decolagem FAR 25 (V1/VR/V2, accelerate-stop/go), segundo segmento | 🟡 | PERF: mediana +3 %, 25/32 pontos dentro de ±8 % da Boeing; gradiente de 2º segmento com um motor ≈ 1 ponto baixo (compensamento lateral exige ~20 % de volante → spoilers), docs/research/07 §3.3 |
| Subida, cruzeiro, teto, descida contra dados publicados | 🟡 | PERF: `ClimbCruiseDescentTests`; falta margem de *buffet* 1,3 g para o teto |
| Asa flexível acoplada às cargas | ✅ | B737WingFlexTests |
| Calculadora de decolagem na configuração do voo (flap, V1/VR/V2, peso-limite, temperatura assumida, aviso) | ✅ | FLT: `TakeoffPerformanceCalculatorTests`, docs/research/07 §9; trim de decolagem pelo CG (`TakeoffTrimMatchesTheTrimSolver`); o plano segue o tempo em vigor na pista (manual, METAR ou campo 4D, `Simulation/Performance/TakeoffWeather`; `TakeoffPlanWeatherTests`) e é reaplicado ao avião até a corrida; VR/V1 pelo empuxo de decolagem (a diferença V2 − VR da tabela lida na razão empuxo/peso; FLEX em graus inteiros); falta: a diferença V2 − VR acima do peso máximo da tabela é extrapolada [est], e o harness voa a VR só pela massa (desvio de poucos kt nos pontos quentes/altos do ajuste) |
| Rolagem de decolagem no eixo com vento calmo | ✅ | FLT: `TakeoffRollTrackingTests` (< 1 m, < 0,5° em 8 proas/latitudes; o "puxa para a direita" era o vento dos presets e o calmo que não era calmo) |
| Curvas e puxada (n, taxa de curva, buffet sem proteção de envelope) | ✅ | FLT: `ManeuverTests` (curvas de 30/45/60° a ±4 % da teoria; 2,2 g a 250 KIAS e 2,9 g a 300 KIAS no *shaker*) |
| Speedbrake em voo, ARMED, ground spoilers automáticos e RTO | ✅ | FLT: `B737SpeedbrakeTests` (desaceleração nivelada 0,87 → 1,62 kt/s) |
| Turbulência das nuvens (EDR por gênero), correntes convectivas, CAT por Richardson, turbulência mecânica | ✅ | FLT: `CloudTurbulenceTests` (σ_nz do 737: 0,165 g em TCu, 0,071 g em Cu, 0,016 g em St) |
| Ondas de montanha / rotor a sotavento | 🔴 | [B3](14-specs/B3-escoamento-sobre-relevo.md) |
| Realimentação aeroelástica (torção → α local) | 🔴 | [S2](14-specs/S2-estrutura-dinamica.md): trabalho pausado salvo no branch `worktree-agent-a9384fa24ee9e6306` |
| MCAS, Mach trim, speed trim, auto-slat | ➖ | 737 MAX: dados arquivados no [índice da pesquisa 14](14-specs/README.md#dados-do-737-max-arquivados); o avião principal é o A320 (decisão de 2026-10-14) |
| Sistemas: hidráulico A/B, elétrico, pneumático/pressurização, combustível | 🟡 | A320: lógica do FlightGear importada (A2) e rede elétrica alimentada em voo normal (P1.0); balanço físico: P1.1–P1.2; 737: só o combustível |
| Piloto automático / autothrottle / FMC | 🔴 | [A5](14-specs/A5-piloto-automatico-a320.md) |
| Navegação: VOR/ILS/GPS, radioaltímetro com terreno real | 🔴 | [A4](14-specs/A4-sensores-e-instrumentos.md); o radioaltímetro entra na etapa 1 da A3 (2026-10-16) |
| Gelo, chuva forte no motor, birdstrike, panes configuráveis | 🟡 | panes configuráveis: menu do instrutor e cenários (A1, 2026-10-14); gelo, chuva no motor e ingestão: futura |

## 3. Clima e atmosfera

| Item | Estado | Frente / critério |
|---|---|---|
| Atmosfera com umidade, QNH, ISA±ΔT; vento por camadas; Dryden; rajadas; microburst | ✅ (física) | editor de clima no menu (superfície, vento, turbulência, nuvens, visibilidade, pista); microburst ainda sem controle no menu |
| Estado único de clima (`WeatherScenario`) usado por física e visual | ✅ | `WeatherScenarioMapper` gera um único `WeatherSnapshot` (coluna, vento, turbulência, nuvens, meio, pista), usado pela aeronave e pelo render. `WeatherDirector` faz as transições suaves (`WeatherPhysicsTests.TransitionsAreContinuous`) |
| METAR/TAF real, ventos em altitude reais | ✅ 2026-10-14 (B1) | Fonte aviationweather.gov (JSON `ids=`, CSV *bulk*, TAF), decodificador próprio. Com o campo 4D os ventos e temperaturas em altitude vêm do GFS/ECMWF; o Open-Meteo ou a climatologia só quando o modelo global está desligado. TAF como linha do tempo (`TafTimeline`: FM, BECMG, TEMPO/PROB determinísticos, TX/TN) |
| Campo meteorológico 4D (variação horizontal e temporal: frentes de grande escala, jato, massas de ar ao longo da rota) | ✅ 2026-10-14 (B1) | GFS 0,25° (NOMADS/AWS) ou ECMWF Open Data, decodificador GRIB2/CCSDS próprio, coluna por avião com gradientes (0,5 µs/passo), análise de METAR por interpolação ótima, modo sem rede. IGRA v2: f000 RMS T 1,21 K, vento 2,97 m/s (850–300 hPa). Spec B1 §9 |
| Campo 4D: o que falta | 🟡 | Especificado em [B1.1](14-specs/B1.1-pendencias-do-campo-4d.md) (2026-10-15): (1), (4), (5) e (6) abaixo, mais a CAT por índices do campo e os SIGMETs/PIREPs reais. A B1.1 §1 registra um risco lido no código, a medir antes de corrigir: abaixo do chão do modelo a coluna estende o gradiente da camada entre 2 m e o primeiro nível, que à noite é uma inversão. (1) nuvens do campo (`TCDC`, `CLWMR`) acima do que o METAR vê — frente de nuvens; (2) CAPE/CIN e mesoescala sintética (frentes: [B7](14-specs/B7-frentes-e-mesoescala.md); brisas: B2; células: B4); (3) amostragem por faixa da asa com o mesmo cache (`IWindField.SampleBatch`, B5); (4) os incrementos do METAR pesam na vertical pela orografia do modelo, não pelo relevo real (B2: um aeroporto 100 m acima do chão suavizado do GFS recebe menos correção numa CLP noturna rasa); (5) "observado × previsto × simulado" no HUD/IOS (hoje no menu de clima e no `--trace`); (6) TAF só da estação mais próxima do centro da região; (7) ✅ o plano de decolagem usa o campo na cabeceira (OAT a 2 m, vento a 10 m, QNH local: `TakeoffWeather.FromField`); (8) ✅ corrigido 2026-10-15: trocar de aeroporto com tempo real misturava o campo novo com a coluna antiga extrapolada pelo salto (−49 K em 850 km; NaN em 9 800 km, o script do 737 caía no assentamento): `FieldColumnCache` reconstrói sem mistura quando o campo muda junto com um salto (`FieldJumpTests`) |
| Todos os tipos de nuvem (Cu, TCU, Cb com bigorna, Sc, St, As, Ns, Ac, Ci/Cs/Cc) | 🟡 | Todos os gêneros existem e são distinguíveis: TCu volumétrico, Cs como véu com halo de 22°, Cc em células, colunas de chuva sob Cb/TCu. Faltam: uma bigorna de Cb mais marcada; o nevoeiro visto de cima é o meio analítico, não um St volumétrico |
| Luz volumétrica (raios crepusculares), feixe dos faróis na névoa | 🟡 | `AtmosphereRenderer`: feixes dos faróis na chuva e no nevoeiro ✅. Os raios crepusculares vêm da sombra das nuvens na névoa seca e saem fracos com ar limpo, como na física. Falta a sombra do CSM (a do próprio avião) no meio |
| Névoa e nevoeiro coerentes com visibilidade e RVR (Koschmieder) | ✅ | MOR = 3,0/σ e RVR por Allard (`RunwayLightsDisappearAtTheRvr`). Um METAR com R09/0300 dá RVR de 297 m no meio físico. A visibilidade do céu vem da névoa seca do clima |
| Umidade → base das nuvens (LCL), névoa seca, nevoeiro | ✅ | Base pelo LCL de Bolton (≈ 125 m/°C) e névoa seca pelo crescimento higroscópico de Hänel. Nevoeiro automático com *spread* ≤ 2 °C e vento fraco. A coluna fica saturada nas nuvens |
| Chuva e neve (partículas, para-brisa, pista molhada), virga | 🟡 | Feito: partículas com rastro pela velocidade relativa, chuva no para-brisa (cockpit), pista molhada, neve no terreno do globo e RWYCC do RCAM no atrito. Falta: virga sob As/Ac em ar seco |
| Fumaça de pneu, exaustão, trilhas de condensação (Schmidt–Appleman) | 🟡 | Feito: trilhas (Schmidt–Appleman validado contra Schumann 1996; persistem com RH_gelo ≥ 100 %), fumaça de pneu e fumaça de partida. Falta: a distorção térmica da exaustão e os raios em Cb. **Relato do dono (2026-10-16):** em voo, a trilha aparece SEMPRE acima de certa altitude e é desenhada como uma faixa branca lisa. As fotos `contrails/owner-young-contrails-*` mostram outra coisa: uma pluma por motor, um vão atrás do bocal, textura em grumos, fusão no par de vórtices, alargamento com a idade e deriva com o vento. Causas lidas no código: (a) **formação**: o critério de Schmidt–Appleman está certo; em ar frio de cruzeiro ele é de fato quase sempre satisfeito (trilha curta). Com tempo real e o campo 4D (B1), T e umidade vêm por nível do GFS/ECMWF (`FieldColumn`) e a trilha já varia com a coluna; o motor de efeitos lê a coluna do ponto de referência, não a `FieldColumnCache` do avião. Sem o campo (tempo manual, *presets*, METAR dado), a umidade acima de FL250 é UM valor (60 % climatológico, `WeatherScenario.UpperAirIceHumidityPct`, só ajustável pela linha de comando) aplicado igual em 7,5–12,5 km, e a temperatura sai da curva do cenário: aí não existem as camadas finas supersaturadas em gelo (ISSR, centenas de metros) que fazem a trilha aparecer e sumir ao mudar de nível. O GFS também limita a supersaturação em gelo, e 21 níveis isobáricos têm ~1–1,5 km entre si no cruzeiro: o ISSR fino precisa ser reconstruído dentro do intervalo. A vida da trilha curta (3 s/(1 − RH_gelo)) é uma estimativa sem fonte. Falta ainda o vão de início (a pluma só condensa depois de misturar). (b) **desenho**: `TrailRenderer` é uma fita de quads de 4 m com τ que só alarga. A V1 §5 item 1 especifica o rastro volumétrico (CoCiP, cápsulas e *froxels* da N1, fase de gelo, sombra) e ainda não foi feita. **A fazer:** ISSRs nos *presets* e no editor de clima (camada, espessura, UR_gelo); com o campo, o ISSR sub-nível e a correção da supersaturação do GFS; a coluna do avião no motor de efeitos; vida e início com fonte (Schumann/Kärcher); uma pluma por motor que desce e se funde no par de vórtices; a V1 §5.1. **Aceite:** as fotos novas e as antigas de `contrails`; a trilha some e aparece pela coluna, não pela altitude |

## 4. Visual e cor

| Item | Estado | Frente / critério |
|---|---|---|
| Cores vivas e corretas | ✅ | LOOK: ColorChecker ΔE00 1,16 (medição) / 2,54 (padrão), abaixo do critério de 4 (`tools/parity`, cena `colorchecker`) |
| Exposição e balanço de branco fotográficos | 🟡 | LOOK (sem frente aberta): validação contra fotos e medidas de referência na [V1](14-specs/V1-paridade-visual.md) (especificada 2026-10-16; fotos em `data/cache/reference-photos`, auditoria na pesquisa 16) |
| Céu e perspectiva aérea validados (luminância e cor do zênite, horizonte, azul a distância) | 🟡 | LOOK (sem frente aberta): validação contra fotos e medidas de referência na [V1](14-specs/V1-paridade-visual.md) (especificada 2026-10-16; fotos em `data/cache/reference-photos`, auditoria na pesquisa 16) |
| Albedos calibrados (asfalto, concreto, grama, pintura) | 🟡 | LOOK (sem frente aberta): validação contra fotos e medidas de referência na [V1](14-specs/V1-paridade-visual.md) (especificada 2026-10-16; fotos em `data/cache/reference-photos`, auditoria na pesquisa 16) |
| PBR com texturas, CSM/PCSS, IBL, GTAO, TAA | ✅ | — |
| Lista de fotorrealismo do dono (2026-10-17): *contact shadows*, *sheen* de tecido, imperfeições de lente nas câmeras externas, perfis fotométricos medidos (IES/EULUMDAT), sujeira e uso na cabine, modos de depuração de material e esferas de calibração | 🔴 | [V1](14-specs/V1-paridade-visual.md) §14 (itens 14.1–14.6; o resto da lista já existe ou já estava especificado, tabela na §14) |
| Luzes do avião e do aeroporto, noite escotópica | ✅ | ajustar o halo alaranjado do ALS |
| Noite (NL): ofuscamento físico, sombras dos holofotes, reflexos das luzes | ✅ | NL: PSF CIE 146 (câmera 2 % / olho 27,7 %; nav 40 cd a 50 m satura 3,3 px), 2 mapas de sombra de luz local, camada noturna do IBL do avião, espelho da pista molhada. Os defeitos (a), (c) e (g) estão na [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) (4.8, 4.9, 4.10); (b) o limite de 224 constantes acabou com o Vulkan, os 2 mapas são escolha de custo (R-FIX 2a). Falta: (a) o bloom de 4 % do RQ ainda forma a "bola" de lâmpadas muito próximas (nav a 9 m) — critério: bloom com o formato 1/θ²–1/θ³ ou sem as lâmpadas, raio saturado da nav a 9 m ≤ 15 px na câmera; (b) só 2 mapas de sombra (constantes do Model.fx no limite de 224); (c) a poça dos faróis entra duas vezes no especular (luz `GroundBounce` + camada do IBL); (d) o espelho da pista molhada não distingue pavimento de grama no ponto de reflexo e usa a altura da lente, não o perfil do feixe vertical medido; (e) sombra do trem do nariz nos faróis só em Ultra (custo 0,25 ms por mapa, quase invisível); (f) a camada de luzes é uma sonda única no avião: o pavimento molhado longe dele não reflete luzes pelo IBL (só pelos sprites espelhados); (g) dados da W3: as barras de ALS na área da cabeceira deslocada de SBGR 10L apontam para o avião alinhado (39,8 lux a 15–46 m) e o degrau noturno 0,12 vale também no crepúsculo (até 1,0 ao pôr do sol). Critério: ALS desligado para decolagem na mesma cabeceira ou degrau ≤ 4 % à noite VMC (FAA/ICAO, degraus 1–3), e então ≤ 10 lux no avião; (h) pavimento seco: a reflexão para a frente das poças dos faróis é a das classes CIE de pavimento (concreto R1 com S1 0,17–0,36 para rugosidade 0,75–0,9; asfalto R2–R3; `PavementReflectionTests`). Se o dono quiser menos brilho, falta uma referência medida (tabelas r da CIE 30-2 ou fotos calibradas), não um ajuste de olho |
| Estabilidade temporal (sem cintilação ao longe) | 🟡 | RQ: cena estática p99,9 10 → 3 níveis em SBGR 10L; corrida de decolagem: faixa do horizonte p99,9 21 → 6, nuvens no horizonte 24 → 9 (`rq-shimmer-roll.png`); dentro de Cu, ruído temporal de alta frequência 1,22 → 0,78 e p99,9 16 → 7 níveis, sem véu atrasado (`rq-cloud-dust.png`). Chevrons da *blast pad* e demais marcas por tipo de pavimento: o tipo interpolado comparado com `==` falhava em pixels esparsos, um labirinto de falhas a cada jitter. Início `--benchmark clear`: > 8 níveis 470–940 → 53 ppm, guardado por `--check-flicker`. Falta: largura mínima projetada para mastros e postes (geometria da W3), erro de suavização ao longe (6,0 → 8,2 níveis contra a referência 4×4) |
| Exposição: incidente pela região vista, não pelo ponto da câmera | ✅ | RQ: dentro de Cu 12,9 → 15,1 EV, mar sob Cu 13,2 → 14,9, nublado 13,1 → 13,6, pista ao sol igual (`--check-exposure`); à noite pelo nível do que está aceso: Paulista −0,7 → +1,0–1,6, Copacabana −5,5 → +1,2–1,7; placas e janelas mantêm a cor no tonemap. Falta: adaptação local (operador espacial), convergência da adaptação ao escuro nas capturas (τ 4 s) |
| Presets de qualidade e 60 fps | 🟡 | A cabine do A320 sobre a cidade não fecha os 60 fps (22,6 ms): [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 5.1. RQ: Low/Medium/High/Ultra no menu; High ≈ 14 ms na pista (GTX 1050 Ti), margem pequena. Terreno 7,20 → 6,07 ms na vista inicial com variantes de shader por distância (51d5a54). **Opção adiada:** sombrear o terreno perto a uma taxa reduzida. A distância da iluminação completa fica como está (decisão do coordenador). Restam ≈ 4,2 ms de iluminação completa até 1150 m. Sombrear a meia taxa (tabuleiro de xadrez reconstruído pelo TAA; o MojoShader não tem VRS) recuperaria ≈ 1,5–2 ms. Riscos: rastros sob movimento e cintilação nas bordas da pintura e dos relevos. Critério para retomar: `--benchmark clear` com o terreno ≤ 5,5 ms e `--check-flicker` / `--check-ghosts` sem piorar |
| Saída HDR para monitores HDR (HDR10/PQ ou scRGB, metadados, branco de papel); a cena já é HDR por dentro, a saída é SDR | 🔴 | [V1](14-specs/V1-paridade-visual.md) §1 item 6 (pedido do dono, 2026-10-16); fork: espaço de cor da *swapchain* e metadados HDR |
| Verniz da pintura, bloom e ofuscamento, mar de nuvens em FL350 | 🔴 | [V1](14-specs/V1-paridade-visual.md) §2.5, §3 e §1 (especificada 2026-10-16; a RQ foi encerrada pela troca para o Vulkan); o bloom das lâmpadas próximas é defeito: [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.8 |
| Brilho do céu sobre as cidades (skyglow) e nuvens iluminadas por baixo | ✅ | RQ: espalhamento simples do campo de luzes noturnas da W2 (Garstang/Falchi); São Paulo ≈ 10 mcd/m² no zênite, domo mais claro no horizonte e na direção da cidade; a luz da cidade entra na radiância do chão vista por nuvens, névoa e a barriga do avião (`rq-skyglow.png`). Falta: espalhamento múltiplo, emissão quase horizontal, o brilho na névoa diante do terreno |

## 5. Mundo

| Item | Estado | Frente / critério |
|---|---|---|
| Relevo global (Copernicus 30 m + ETOPO/GEBCO), curvatura, horizonte de 400 km, física = render | 🟡 | W1: relevo global (Copernicus + ETOPO + EGM2008), CDLOD, física = render (teste < 1 cm), horizonte de 400 km com curvatura; falta: GPU ≤ 3 ms (hoje 4–6 ms, [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 5.3), sombra do relevo |
| Aeroportos do mundo (OurAirports + OSM: pistas, taxiways, pátios, gates, terminais), aplainamento | 🟡 | W3 implementada; mobiliário 3D feito (placas, birutas, ILS, estruturas de ALS, cercas, vias de serviço, pontes: WORLD_DATA "Mobiliário 3D"); falta: placas onde o OSM não nomeia taxiways, placas de saída/pista livre/distância remanescente, adaptação local para a placa mandatória à noite (V1), sombra do sol no mobiliário, biruta com rajadas (especificadas na [W5](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md) §3.8–3.9, menos a adaptação, que é da V1) |
| Escala dos aeroportos: largura/comprimento da pista, acostamentos, sinalização ICAO Anexo 14 | ✅ | SCALE: `AirportScaleTests` (SBGR 10L pelo mesmo caminho do simulador; sinalização lida do atlas com o mapeamento do shader); medido na tela de cima: pista 44,9 m (45,1), acostamentos 7,5 m, faixas de cabeceira 30,0 × 1,65 m, ponto de visada 60,0 × 9,0 m |
| Imagem de satélite (Sentinel-2 L2A, mosaico próprio) e uso do solo (ESA WorldCover) | 🟡 | W2 (WORLD_DATA §8): regiões assadas pelo worldgen; albedo sem ganho, névoa por objeto escuro (teste); falta: cobertura global dos níveis grossos (≤ 5), NAIP, imagem mais fina que 10 m perto do chão, comparação medida com albedos de referência (MODIS) |
| Oceano com ondas e reflexo, rios e lagos | 🟡 | W2: FFT de Tessendorf, Cox–Munk (teste), brilho do sol, Fresnel, cor pela profundidade, espuma (Monahan, teste), lagos calmos; falta: reflexo de nuvens no espelho d'água; altura das ondas e swell independente do vento local, especificados na [W4](14-specs/W4-superficie-da-pista-e-do-mar.md) §3.7 (WAVEWATCH III, mesma superfície na CPU e na GPU) |
| Luzes urbanas à noite | 🟡 | W2: Black Marble 2016 invertido para radiância (~1,5× de incerteza) → cd/m²; falta: VNP46A4 (radiância medida, login Earthdata), postes como pontos de luz |
| Cidades: prédios e pontes 3D do OSM | 🟡 | CITY (WORLD_DATA §9): Rio e São Paulo assados (2,3 M prédios), alturas por regra regional (teste), LODs com blocos e skyline, fachadas filtradas, janelas por ocupação horária, sombras; 0,29 ms na vista de referência (quadro igual com/sem cidade, sob lock); degrada sozinho na Paulista (3,3 ms, quadro 16,1 ms); falta: exposição noturna (adaptação local, V1), telhados em plantas não convexas, cobertura além das regiões assadas |
| Vegetação, estradas 3D | 🔴 | vegetação especificada na [W5](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md) (altura de copa do ETH sobre o chão nu, instâncias e impostores, vento, estação; a classe por texel da W2 já está exposta: `SurfaceTile`); estradas 3D futuras |
| Obstáculos fora dos aeroportos (torres, linhas de transmissão, aerogeradores) com luzes e física | 🔴 | [W5](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md) §3.1–3.3: OSM + FAA DOF, Anexo 14 cap. 6; lido no código: o contato só consulta o chão, o avião atravessa prédios e torres |

## 6. Frota

| Item | Estado | Frente |
|---|---|---|
| Motor genérico para qualquer avião (HUD, manetes, câmeras, partida) | ✅ | G2 |
| Escala: envergadura, comprimento e altura no solo desenhados = publicados (±1 %), física = desenho, câmeras que não normalizam o tamanho | ✅ | SCALE: `AircraftScaleTests` (bloco `dimensions` obrigatório em todo pacote); 737 MAX: feather inferior do winglet AT inclinada para baixo no pipeline (36,58 → 35,92 m) |
| E-2D: altura no solo 5,77 m contra 5,58 m publicados (+3,4 %) | ⏸ | pacote arquivado na *tag* `aircraft-archive-2026-10-15` (P1 dec. 11); a dispensa saiu de `AircraftScaleTests` |
| Pacote de aviação geral (`ga-trainer`) | ➖ | fora da frota (P1 dec. 11: só A320 e 737 no repositório) |
| KC-135R, E-3A (escala corrigida) | ⏸ | arquivados na *tag* `aircraft-archive-2026-10-15` (P1 dec. 11) |
| KC-46A, KC-10A | ⏸ | pausado pelo dono em 2026-10-11 (branch `worktree-agent-a36341534670f8e29`); fora da frota desde a P1 dec. 11 |
| P-3C, E-2D + componentes de hélice, turboélice e pistão (validação: NACA TR-640, NATOPS P-3, guia do R-4360, desempenho publicado; ver os README dos pacotes) | ✅ | ACP; os pacotes estão arquivados na *tag* `aircraft-archive-2026-10-15` (P1 dec. 11); o T56 com a 54H60 segue validado no banco (`Fixtures/Propulsion/t56-54h60`, `TurboshaftTests`, `PropellerLoadsTests`) |
| Hélice: rotação aumentada no estol estático, mapas Ct/Cp publicados do 54H60/NP2000, tração de esteira em lâmina (esteira por tira) | ⏸ | com os pacotes de hélice arquivados (P1 dec. 11); ACP |
| R-4360: injeção ADI (3 500 bhp molhado), turbocompressor com limite de rotação e controle de boost real | ⏸ | com os pacotes de pistão arquivados (P1 dec. 11); ACP (com o C-97) |
| C-97 | ⏸ | pausado pelo dono (branch `worktree-agent-a2d5f45ab7802a502`); fora da frota (P1 dec. 11) |

## Processo

- Cada relato do dono vira um teste ou um critério medido, não um ajuste a olho.
- Ferramentas de teste (opções de linha de comando) servem à automação; a experiência do usuário passa
  pelos menus.
- Cada frente entrega screenshots inspecionados, custo medido em GPU e testes; a integração só acontece
  com o build sem warnings e a suíte verde.

## 7. Matriz de validação da dinâmica de voo (frente FLT, 2026-10-12)

Cada linha tem um teste automatizado e uma referência publicada (ou JSBSim/teoria quando não há dado público).
✅ dentro do critério; 🟡 coberto sem referência firme; 🔴 falta.

| Item | Estado | Teste | Critério / referência |
|---|---|---|---|
| Período curto (250 KIAS, 10 000 ft) | ✅ | `B737HandlingQualityTests.ShortPeriod` | ζ 0,35–1,3, ωn 1,0–2,5 rad/s (MIL-F-8785C) |
| CAP e amortecimento do período curto | ✅ | `PitchResponseTests.ShortPeriodIsLevelOne` | MIL-F-8785C §3.2.2.1, nível 1, classe III: cruzeiro (cat. B) CAP 0,38, ζ 0,42; manobra (cat. A) CAP 0,43, ζ 0,45; aproximação flap 30 (cat. C) CAP 0,36, ζ 0,47, ω 1,21 rad/s (limites CAP 0,085/0,28/0,16–3,6) |
| Soltar a coluna × JSBSim 737 | ✅ | `PitchResponseTests.ColumnReleaseMatchesTheJsbSim737` | mesmo protocolo (250 KIAS, 10 000 ft, 48,5 t, Δα 3,3°, 3 s, soltar): ζ 0,48 × 0,48; CAP 0,31 × 0,26. O n/α difere (13,7 × 8,55 g/rad) porque o CLα do JSBSim (4,35/rad) é baixo; o nosso dá 5,3/rad, na faixa de 5,0–5,8 do 737. O nariz volta 0,98 do Δα (JSBSim 0,79, período curto mais lento) |
| Fugoide | ✅ | `DynamicModesTests.PhugoidPeriodAndDamping` | período 68 s × Lanchester 67 s; ζ 0,030 (arrasto: 0,041, menos o lapso de empuxo com a altitude e o gradiente de densidade), na faixa dos jatos de transporte (747: 0,007 em cruzeiro, 0,013 na aproximação) |
| Dutch roll com/sem yaw damper | ✅ | `B737HandlingQualityTests.DutchRoll` | ζ ≥ 0,08 (sem YD), ≥ 0,19 (com) |
| Modo de rolamento | ✅ | `DynamicModesTests.RollModeTimeConstant` | τ_R ≤ 1,4 s (Classe III, nível 1): 0,48 s |
| Espiral | ✅ | `DynamicModesTests.SpiralStability` | tempo para dobrar ≥ 20 s: estável (10° → 5° em 60 s) |
| Desempenho de rolamento | ✅ | `RollPerformance` | 30° em ≤ 2,0 s (250 KIAS), 15–30°/s |
| Curvas niveladas 30/45/60° | ✅ | `ManeuverTests` | n e ω a ±4 % de 1/cos φ e g·tan φ/V |
| Puxada máxima / buffet | ✅ | `ManeuverTests.TwoHandPullReachesTheBuffet` | n ≈ (V/V_S1g)²·C_Lmax(M): ≥ 2,2 g a 250 KIAS, ≥ 2,6 g a 300 KIAS, *shaker* |
| Estol por flap | ✅ | `B737FlightTests.StallSpeed` | VSR doc 02 §3.7 ±4 kt; *shaker* 25.207 |
| Atitudes FCTM (decolagem, aproximação) | ✅ | `B737FlightTests`, `ApproachAttitudeMatchesFctm` | ±1° |
| Trim de decolagem × CG | ✅ | `TakeoffTrimMatchesTheTrimSolver`, `TakeoffTrimFollowsTheCg` | subida em V2+15 kt com empuxo de decolagem: 3,6 u a 24 % MAC (flap 5), 2,9 u por 10 % MAC (tabelas FCOM do 737: ≈ 2,4 u/10 %) |
| Trim de cruzeiro × velocidade | 🟡 | `CruiseFL350Mach078` (imprime 6,6 u) | falta valor publicado |
| Decolagem FAR 25 | ✅ | `TakeoffFieldLengthTests`, matriz | Boeing D6-38A004: mediana +3 % |
| Subida/cruzeiro/descida | ✅ | `ClimbCruiseDescentTests` | QRH/FCTM |
| Aceleração dos motores | ✅ | `B737EngineTests` | idle → 95 % ≈ 6–7 s (solo), ≤ 5 s em voo (14 CFR 33.73) |
| Frenagem, autobrake, RTO, anti-skid | ✅ | `B737GearTests` | níveis do autobrake 737 (doc 04 §4.7) |
| Distância de pouso (FAR 25.125) | ✅ | `LandingDistanceTests.DemonstratedLandingDistanceMatchesTheBoeingChart` | pouso voado inteiro: aproximação de 3°, *flare* de 25 ft (ar ≈ 1 000 ft, toque 5–6 ft/s), speedbrake automático, nariz a 2°/s, freio máximo manual 1 s após o toque (AC 25-32 §8.3). Boeing D6-38A004 Rev K (comprimento de pista certificado × 0,6), flap 30/40, 59 t e MLW: −2,8 a +3,8 % (critério ±5 %); desaceleração 100→40 kt 0,54–0,56 g |
| Reverso: crédito na parada | ✅ | `LandingDistanceTests.ReverseThrustCreditMatchesBoeingAdvisoryData` | dados *advisory* da Boeing (IFALPA 12ADOBL03, 737-900, 59 t, flap 40): o reverso tira 897 m com frenagem POOR (Boeing 896 m) e 57 m no seco (Boeing 34 m). Os absolutos ficam 9–16 % menores: o *advisory* usa 90 % da frenagem certificada no seco (AC 25-32 tab. 2) e é outro avião/motor. Os antigos −26 % vinham do teste começar no chão a 130 kt, sem segmento aéreo nem transição, e de μ seco constante |
| Atrito por RWYCC, anti-skid | ✅ | `ContaminatedRunwayReducesGripAndHydroplanes`, `ContaminatedRunwayLengthensTheStop` | coeficientes de frenagem da FAA AC 25-32 tab. 2 (4: 0,203; 3: 0,163; 2: ½ 25.109(c) ou 0,053 acima de 0,85 V_p; 1: 0,083); molhado pelos polinômios da 14 CFR 25.109(c) × 0,8. O anti-skid persegue o pico da curva μ–escorregamento em qualquer superfície (antes mirava o escorregamento do seco e deixava o pneu deslizando no molhado) |
| Direção no solo, raio de curva | ✅ | `GroundOperationsTests.TurningRadiiMatchTheAirportPlanningDocument` | Boeing D6-38A004 Rev K §4.2.2/§4.3.1 (737-8): a 45°, trem externo/nariz/ponta de asa 19,6/22,7/34,5 m (APD 19,2/22,6/34,1); a 78°, 8,0/16,4/23,2 m (APD com escorregamento: 7,8–8,4/16,5–16,8/22,9–23,5) |
| Vento cruzado: *weathervaning*, controle com leme | ✅ | `TakeoffRollTrackingTests` | 10 kt: 15 % de pedal mantém ±1,1 m |
| *Sideslip* puro: critério publicado no lugar da margem nossa de 0,95 a 26 kt (FECHA 1.8) | 🟡 | `CrosswindApproachTests.SideslipAtTheFctmLimitUsesAboutTwoThirdsOfTheControls` (2026-10-16) | o FCTM do 737NG não recomenda *sideslip* puro acima de 17 kt (flap 15), 20 kt (flap 30) e 23 kt (flap 40) (citado em fóruns de treino; uma edição antiga citada no code7700 dá 26 kt), e a Boeing fixa esse número onde o *sideslip* a 1,1 OEW, CG traseiro e Vref pede 2/3 do comando lateral ou 2/3 do pedal (Boeing, "Crosswind Guidelines", W037s.16–17). O teste agora voa os 20 kt do flap 30: manche 60 %, leme 50 %, inclinação −4,4°, caranguejo 0,2° (critério: o maior dos dois em 0,5–0,85, a 140 KIAS e na massa do *harness*). Medidos e só impressos: 17 kt manche 51 %/leme 35 %, 23 kt 71 %/78 % (inclinação −8,8°, o controlador ainda oscila), 26 kt manche 0,956 com inclinação −2,8° e leme 24,2° de 26° (antes do momento do Fowler derivado: 0,91, −2,6°, 24,9°). A 26 kt o manche passou o leme como comando limitante: aponta para o equilíbrio entre a autoridade de rolagem (ailerons e spoilers de rolagem) e o Clβ com os flaps em baixo. Fecharia: o FCTM do 737-8 (o limite de *sideslip* e a técnica de caranguejo/*decrab*), o vento cruzado demonstrado do 737-8 no AFM, ou Clβ e Clδa com flap 30; e voar o critério da Boeing nas condições dela (1,1 OEW, CG traseiro, Vref) |
| Tabela de compensador de decolagem do 737 refeita do TrimSolver (FECHA 1.8) | ✅ 2026-10-16 | `TakeoffPerformanceFitTests.TakeoffTrimMatchesTheTrimSolver` | o momento do Fowler derivado subiu o compensador de subida: flaps 1/5/10/15/25 no CG de referência 6,92/4,40/3,41/2,60/1,76 → 7,08/4,83/3,98/3,28/2,59 u; inclinações iguais (5,3–6,8 u/m, as ≈ 6 das tabelas do FCOM); a calculadora dá 4,03 u com flaps 5 a 23,8 % MAC (antes 3,60; a reta das tabelas do FCOM, ≈ 8,5 → 2,5 u de 9 a 33 %, dá ≈ 4,8), `TakeoffPerformanceCalculatorTests.TakeoffTrimFollowsTheCg` com a faixa 3,5–5,0 |
| *Decrab* / pouso com vento cruzado | ✅ | `CrosswindApproachTests` | caranguejo = triângulo de vento (−4,06° × −4,04°); *sideslip* 10 kt: 2° de inclinação, 5° de leme; *sideslip* puro no limite do FCTM do 737NG para o flap 30, 20 kt: 60 % do manche e 50 % do leme (critério da Boeing: 2/3 de um deles; a 26 kt só medido); 33 kt (demonstrado) com 5° de caranguejo residual; *decrab* em 1,9 s com 0,7 m de deriva; toque com 5° de caranguejo: carga lateral 191 kN (limite 273 kN) |
| Efeito solo | ✅ | `GroundEffectPitchesNoseDown`, *flare* | doc 01 P1-4 |
| Speedbrake / spoilers | ✅ | `B737SpeedbrakeTests`, `SpeedbrakePlayerTests` (pelo caminho do jogador) | ΔCD 0,02 (JSBSim CDsb). Com as teclas e manete em idle: 0,73 → 1,26 kt/s (−1,6 kt/s com o motor já em idle). Com o empuxo mantido: só 0,57 kt/s. O detent aparece no HUD, há aviso âmbar e *buffet* na cabine |
| Comando de arfagem pelo teclado (soltar a tecla) | ✅ | `KeyboardPitchTests`, `KeyboardHoldModeTests` | padrão agora "segurar" (mão no manche): toque = 2 %, tecla segurada > 0,3 s = 20 %/s, soltar mantém, Delete relaxa a 50 %/s; HUD mostra `COL +35 %`; settings.json v1 migra uma vez para "segurar". Reproduzido no jogo (`--keys`, `--trace`, 250 KCAS / 5 000 ft): no modo mola, puxar 1/2/4 s e soltar dá q mín −0,8/−3,1/−6,5°/s e n mín 0,92/0,81/0,59; a queda do nariz a partir do pico (3,1° e 7,5°) é o Δα ganho (3,2° e 8,1°): física de largar o manche, sem pico de profundor, coluna, trim ou EFS. No modo segurar não há arfagem para baixo ao soltar |
| Turbulência: nuvens, CAT, mecânica | ✅ | `CloudTurbulenceTests`, `DrydenTurbulenceTests` | faixas de EDR ICAO; σ_nz ≈ estimativa de resposta a rajada |
| Temperatura / pressão / densidade | ✅ | `EnvironmentEffectsTests` | DA, IAS/TAS exatos |

**Lacunas abertas desta frente**, com critério de aceite:
- ~~Amortecimento do fugoide~~: **resolvido, não era defeito.** O ζ de 0,030 é constante em oito ciclos.
  - A estimativa só com o arrasto dá 0,041.
  - O empuxo cai ~1,3 %/100 m ao longo do fugoide, e isso tira ~0,01.
  - O 747 tem 0,007–0,013.
  - O nível 1 da MIL-F-8785C (≥ 0,04) não é requisito da FAR 25.
- ~~Trim de decolagem por CG~~: **resolvido.** O `performance.json` ganhou um trim por flap e por CG, tirado do
  TrimSolver: subida em V2+15 kt com empuxo de decolagem, ±0,3 u.
  - O trim calculado entra na partida; a *green band* do aviso de configuração fica ±1 u em volta dele.
  - Falta uma tabela publicada de unidades × %MAC para validar o nível absoluto. A inclinação já bate com a do FCOM.
- **Inclinação da pista na calculadora**: precisa do perfil da pista (W3) → corrigir a distância requerida.
- **Correção de pista molhada** (×1,15, estimada): substituir por 25.109/25.113 molhado voado no *harness*.
- **Turbulência e a forma das nuvens**: a física vê o campo de cobertura (aglomerados de km) e o perfil
  vertical; as nuvens individuais do *shader* (ruído 3D) não. Critério: EDR alto dentro de cada nuvem
  desenhada, com o ruído compartilhado entre CPU e GPU.
- **Ondas de montanha / rotor**: a física do vento ainda não conhece o relevo.
- ~~Nariz batendo sob freio com o nariz alto~~: **resolvido.** Com o freio máximo de uma vez 1 s após o toque, ainda
  com 4–5° de arfagem, o arrasto dos freios abaixo do CG vence o profundor todo cabrado e o nariz desce a 8–10°/s.
  Isso é física (25.493(b)(2) prevê essa aceleração de arfagem). Antes o trem do nariz colapsava; havia duas causas:
  - O limite de 200 kN era estimado. Agora é a reação de frenagem súbita da 25.493(e) (f = 2,0, μ 0,8, MTOW 82,2 t,
    geometria do APD §7.3): 258 kN, ruptura a 1,5× (`NoseGearLimitIsTheSuddenBrakingReactionOf25493`).
  - O orifício era constante e o amortecedor corria até o batente. Um pino dosador [est] fecha o orifício na metade
    final do curso: o impacto fica em 180–215 kN (`BrakingWithTheNoseStillHighDoesNotBreakTheNoseGear`).
  - Pouso nivelado a 10 ft/s com a parcela do nariz (25.479/25.723): 168 kN sem bater no fim; 12 ft/s sem falha;
    20 ft/s colapsa (`NoseGearDropTest`). Frenagem súbita no solo (25.493(d)) a 59–82 t: ≤ 154 kN
    (`SuddenMaximumBrakingStaysWithinTheNoseGearLimit`).
  - A tecla de freio agora empurra o pedal em ≈ 1 s e solta em ≈ 0,5 s (`BrakeKeyTests`); eixos de pedal continuam diretos.
  - Ainda falta o curso real do amortecedor do nariz do 737 NG/MAX (não é público).
- ~~Rodinha de nariz~~: **resolvido.** Antes, a carga oscilava de 0 a 22 kN a partir de 60 kt numa pista
  real e a roda saía do chão. Havia três causas:
  - Com empuxo de decolagem, a carga cai para ≈ 15–20 kN. Isso é física.
  - A pré-carga de 20 kN fazia o amortecedor ficar totalmente estendido; agora segue Currey, 12,3 kN.
  - O pneu, com o amortecedor estendido, só tinha o amortecimento da roda. Agora o amortecimento cresce com a
    deflexão (Hunt–Crossley) e vale para a massa efetiva do avião no ponto de contato.
  - O trim fixo de 5,5 u era cabrado demais para o CG.
  - Medido em pista com ±5 mm de rugosidade, 60–130 kt: antes 11,5 ± 9,0 kN e 2,8 s no ar; agora 17,6 ± 2,8 kN,
    mínimo de 10 kN. Em SBRJ real a carga sai de 23,5 para 13,6 kN sem oscilar.
- ~~Pedal pelo teclado~~: **resolvido com o trim de leme do 737.** Ctrl+Z e Ctrl+X ajustam ±16 unidades, a
  2 u/s; Ctrl+C centra.
  - O trim reposiciona o leme e os pedais, e portanto a rodinha pela ligação dos pedais.
  - O HUD mostra `RUD TRIM`.
  - Um piloto só de teclado, só com o trim, mantém 10 kt de través a ±1,2 m com 3,7 u
    (`CrosswindRollHeldWithTheRudderTrimAlone`).


## 8. Paridade com o JSBSim e organização do código (frente ARCH, 2026-10-13)

A matriz completa, com critério de aceite por item, está em `docs/research/10-jsbsim-parity.md`; a revisão da
organização do código e o plano de migração, em `docs/research/09-architecture-review.md`. As lacunas de maior peso:

| Item | Estado | Critério (doc 10) |
|---|---|---|
| Manetes por motor no jogo (teclas/eixos por manete, seleção de motor, alavancas de partida) | ✅ 2026-10-14 (A1) | §2.1: seleção E+1…4, ações e eixos por manete, detentes do pacote com captura e calibração, trava do reverso, controles de partida (teclas e menu Motores); `InputBindingsTests`, `HeadlessKeyboardRunAdvancesLeverTwoOnly` |
| Resposta livre a empuxo assimétrico; motor cortado (CUTOFF → windmill) | ✅ 2026-10-14 (A1) | §2.1 (b): r, β, φ a 1,34, 1,13 e 1,16 do 737 do JSBSim normalizados por N/Izz; §2.2: 2,33 % no 2º segmento com o motor cortado em V1 na massa limite do AFM (2,4 % ± 0,3) |
| Biblioteca de blocos de controle (atuador com histerese e falhas, cinemática, filtros, PID, sensores) | 🟡 | §3.11: os blocos existem (`Sdk/Control`, com os modos de pane da A1 e `Switchable`); falta os scripts do 737 os usarem |
| Sistemas definidos em dados (FCS e sistemas do JSBSim, regras do FlightGear) | ✅ 2026-10-14 (A2) | §3.11: `WingSim.Systems` + `tools/fgimport`; A320: 2 549/2 549 componentes e 713/717 regras importados; hidráulico, elétrico e FADEC CFM bit a bit com o JSBSim 1.3.2 (`A320ImportValidationTests`), toda a parte JSBSim (2 394 saídas) bit a bit em 300 s; ≈ 20 µs/passo (Release) para o A320 inteiro, 0 alocação |
| Lógica do A320 que só o Nasal produzia | 🔴 (A3, P1.1–P1.2, A5, A6) | 694 entradas pendentes do grafo hoje (729 na primeira importação), listadas por arquivo e frente em `data/aircraft/a320-214/systems/IMPORT.md`; cada uma precisa de um script C# ou de uma entrada do mapa de propriedades |
| Propriedades *string* e tipos `int`/`bool` do FlightGear no grafo de sistemas | ✅ 2026-10-16 (FECHA 2.2) | as 4 regras do FMGC importadas com a enumeração do modo vertical (`enumerations` do mapa e do `interface.json`); as escritas em nós `int`/`long`/`bool` do `-set.xml` convertem como o SimGear (`types` do `interface.json`, `WritesIntoTypedNodesConvertAsSimGear`) |
| Custo do grafo de sistemas | ✅ 2026-10-16 (FECHA 2.4) | avaliação por eventos dos blocos determinísticos: 0,86–0,89 ms de CPU por segundo simulado (antes ≈ 4,8 ms; 167 000 → ≈ 8 800 avaliações/s), bit a bit com o JSBSim, 0 byte alocado |
| Hidráulico A/B/standby, elétrico, sangria/anti-gelo, APU | 🟡 | §3.12: a lógica JSBSim do A320 está importada (A2); falta acoplá-la à física e reescrever o Nasal (P1.1–P1.2; atuadores na A3); nada no 737 |
| Piloto automático e autothrottle | 🔴 | [A5](14-specs/A5-piloto-automatico-a320.md) |
| Injeção de panes (motor, hidráulico, atuador) e cenários por eventos | 🟡 2026-10-14 (A1) | §3.1: panes como estado dos componentes (`failures.*` + `failures.json`), motor (apagamento, travamento, fogo, perda parcial) em todo tipo de motor, fogo e extintores do 737 em script, modos de pane de atuador/sensor/fonte no Sdk, agendador e cenários JSON no passo fixo, página do instrutor no menu de pausa. Panes de trem (trava de cima), pneu, freio, vazamento e bomba de combustível, EEC travado e reverso destravado: FECHA 3.1 ✅ 2026-10-16 (`FailureEffectsTests`). Falta (pendências da A1, [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) §3; *surge* e ingestão: M1): *surge*, ingestão; hidráulico e elétrico (A2/A3). Congelamentos do instrutor (`sim.freeze.position|altitude|fuel`), "salvar como cenário" (reprodução bit a bit), menu Cenários (`--scenario`) e ações de clima (rajada, METAR) nos cenários: FECHA 3.2 ✅ 2026-10-16 (`InstructorScenarioTests`) |
| Dados do ar completos (EAS, α̇, β̇, γ, Nx/Ny, aceleração no posto do piloto) | 🟡 | §3.3 |
| Casos de verificação da NASA (TM-2015-218675) para as equações de movimento | ✅ 2026-10-14 (A0) | casos 1–3 do TM-2015-218675 no kernel RK4/ECEF (`A0-nucleo.md`) |
| Trim completo (lateral, motor inoperante), em curva; linearização | 🔴 | §3.14; a linearização entra na etapa 2 da A3 (projeto dos ganhos pela linearização, A3 §2.2) |
| Combustível: temperatura/densidade, transferência, reabastecimento; CG em %MAC | 🟡 | CG em %MAC ✅ (FUEL, `mass.cg_pct_mac`); transferência por script ✅ (A320, `FuelSystem.cs`); temperatura, densidade e congelamento: [F1](14-specs/F1-combustivel-fisico.md) |

## 9. Nuvens e noite: achados para a reescrita SM6/Vulkan (frente RQ, 2026-10-13)

Trabalho pausado por decisão do dono (a migração para MonoGame Native/Vulkan reescreve estes shaders). Os achados abaixo
alimentam a reescrita. Comandos de reprodução sob `flock /tmp/claude-1000/wingsim-gpu.lock`.

### 9.1 Noite "oliva" (`--benchmark clear --time 21:00`, TAA)

- **Causa 1, corrigida (commit WIP desta seção):** o fotômetro lia a imagem depois do resolve do TAA. O resolve mistura
  as amostras no espaço comprimido de Karis (`c / (1 + L)`) e tira a energia das lentes das lâmpadas, que têm um ou
  dois pixels. A leitura do nível aceso, à noite, segue esses pixels. Resultado: 2,3 EV mais escuro com TAA do que sem
  (EV100 0,11 contra 2,38 com SMAA ou sem AA, na mesma cena), noite 5× clara demais. Agora o fotômetro lê o quadro com
  jitter antes do resolve (`PostProcessor.CaptureMeterSource`), e TAA, SMAA e sem AA medem os mesmos 2,38–2,40.
- **Causa 2, aberta:** com a exposição já igual, o caminho do TAA ainda sai cerca de 2× mais escuro, com o matiz
  deslocado do laranja para o oliva:
  - céu (sRGB 8 bits): 15/9/2 com TAA, 30/14/1 sem;
  - avião: 16/18/5 com TAA, 54/61/26 sem.

  Não é o histórico (`BlendParams.w = 0` dá o mesmo), não é o CAS (nitidez 0 dá o mesmo) e não é o bloom (o bloom tirado
  do quadro bruto só clareia o avião). Fica a reconstrução do quadro corrente no resolve (`PostTemporal.fx`, filtro
  gaussiano em espaço comprimido) ou algo a montante que dependa do jitter. Próximo passo na reescrita: comparar, com
  jitter, o HDR antes e depois do resolve num pixel de céu uniforme.
- **Causa 3, aberta:** as lentes das lâmpadas somem no TAA pelo mesmo motivo da causa 1: um subpixel muito claro, que
  a mistura em espaço comprimido e o recorte pela vizinhança apagam. Sobram só os sprites de brilho, que viram "discos
  borrados verdes e vermelhos". Opções:
  - desenhar as lentes depois do TAA, sem jitter (como os sprites);
  - ou marcar os pixels emissivos e misturá-los em espaço linear.

  No Vulkan (research 12, marcos 2 e 4) as lentes não somem mais: energia das luzes do aeroporto 51 → 7509 com TAA
  (SMAA: 10 390). Falta a nitidez do núcleo (pico mediano 0,60 contra 0,81), que vem do filtro de reconstrução; o
  passo final, desenhar as luzes depois do TAA com a transmitância das nuvens, vai com a reescrita das nuvens.
- Referência para a regressão de noite: SMAA ou sem AA dão céu quase preto com o brilho laranja de São Paulo no
  horizonte, grama preta e luzes nítidas (`night.sh` com `WHERE="--benchmark clear" TIME=21:00 AA=smaa`).

### 9.2 Nuvens rápidas demais: corrigido (5b39b05)

O tempo de deriva era somado duas vezes por quadro: no jogo e no `CloudRenderer.Render(in VolumetricFrameInputs)`. As
camadas andavam ao dobro do vento.

### 9.3 Degraus, "pratos empilhados" e bordas escuras nas nuvens

- **Ecos das capturas do dono** (cópias deslocadas com pontilhado; imagens 87, 88 e 90): não reproduzidos em captura,
  nem com câmera girando (`--orbit-rate`) ou tremendo (`--orbit-shake`), com TAA ou SMAA e no vento do gusty-crosswind.
  Hipótese principal: a posição do campo é `câmera − vento × tempo`. Se o vento de uma camada muda (transição de clima,
  por exemplo depois de editar o tempo em voo), o campo inteiro salta Δvento × tempo a cada reconstrução das camadas, e
  com 300 s de voo isso dá dezenas de metros por reconstrução. A reprojeção (`WindDelta`) só conhece o vento atual, e a
  mesma conta existe na CPU (`CloudLayers.LocalCoverage`). Correção proposta: integrar a deriva por quadro
  (`offset += vento × dt`) num estado compartilhado entre física e render, e reprojetar com a deriva real do quadro.
  **Feito (marco 5 do Vulkan):** cada camada guarda o deslocamento do campo numa época (`CloudLayer.DriftEast/North`,
  `CloudLayers.DriftEpoch`); o `WeatherDirector` continua a deriva da camada anterior do mesmo slot a cada snapshot
  (`ContinueDrift`). Física e render leem `FieldOffset(camada, t)` no mesmo relógio (o da sessão em voo), e a
  reprojeção usa a variação da deriva integrada. Teste: `CloudTests.DriftCarriesOnAcrossAWindChange`.
- **Pisos de variância da reconstrução e do TAA** (5daef6b, cdf82a6): seguram o histórico quando a reprojeção erra
  (nuvem se movendo; pixel de nuvem tratado como mundo estático no TAA). Na reescrita:
  - os pixels de nuvem devem ter vetor de movimento próprio (vento + câmera) e o box estrito; **feito** (research 12,
    vetores de movimento das nuvens; a caixa ficou a larga dos pixels parados, porque a reprojeção é exata);
  - o piso só deve valer onde a reprojeção é exata.
- **Traços escuros na faixa distante e bordas escuras.** Repro: `cloudrep.sh` com `SCENE=ground Q=ultra SIZE=1920x1048
  WX="--weather gusty-crosswind" EXTRA="--aa smaa"`, linhas 280–360. São as **bases planas e escuras das nuvens vistas
  quase de lado**:
  - existem num quadro isolado, sem histórico;
  - com o march em resolução cheia viram linhas de 1 px no contorno inferior das nuvens;
  - um modo de depuração mostra que ali a radiância da nuvem por unidade de opacidade fica abaixo da do céu.

  Não vêm do upsample, do TAA nem da passada da atmosfera (desligá-la não muda nada). Reprojetar pela profundidade de
  nuvem mais próxima também não muda. Em 1/4 de resolução viram traços em degrau. Na reescrita:
  - resolução do march suficiente, ou filtragem da base;
  - uma iluminação da base mais fiel (luz do chão e do céu; hoje o ambiente na base é
    `SkyAmbient·0,3 + GroundAmbient·0,6`);
  - perspectiva aérea forte o bastante na distância.
- **Feito (marco 5 do Vulkan, research 12):** as bordas escuras e os traços sob as nuvens distantes eram a cor e a
  transmitância recortadas em caixas separadas na reconstrução temporal; recorte conjunto em 4D. O espalhamento
  múltiplo foi calibrado num deck de Sc (R + T ≈ 0,95).
- **Anéis nos topos, elipses escuras no céu e ladrilhamento do campo: corrigidos** (research 12, 2026-10-14): os anéis
  e as elipses eram cascas da grade de passos (bissecção da superfície); o campo se repetia numa rede de √2 ladrilhos
  e agora usa cópias do volume por vértice de uma grade triangular, misturadas preservando a variância (pico de
  autocorrelação 0,43 → 0,046). O custo voltou ao nível do GL (research 12, "custo de GPU no nível do GL": seção Clouds
  entre −0,40 e +0,12 ms do GL em todas as cenas com nuvem).
- **Em aberto (aparência, depois da troca):**
  - relevo dos topos de Cu: no cruzeiro, o contraste dentro das nuvens (p95/p5) é 1,39, contra 1,59 na foto de
    referência. Pede a erosão de detalhe à distância e luz de longo alcance pelo mapa de sombra, que levou o
    broken-cruise de 1,27 a 1,67 num teste, sem ganho de custo;
  - ambiente da base (`SkyAmbient·0,3 + GroundAmbient·0,6`): bases de Cu mediocris claras demais contra a foto do
    Corfidi.
- **Aparência.** A auditoria contra a receita Nubis (densidade em três níveis, erosão por detalhe, gradiente de altura
  por gênero, marcha de luz em cone, HG de dois lóbulos, pó, oitavas) não foi feita; fica para a reescrita. Já existem:
  oitavas (`OctaveParams`), pó só longe do sol (`LightParams.y` = 0,35), integração de Hillaire, perspectiva aérea na
  profundidade média e reprojeção com o vento. Faltam medidas contra fotos de referência.

- **Cintilação da linha 302 no Vulkan** (regressão do marco 4, 54 contra 47 ppm): filtragem anisotrópica diferente no
  driver entre as APIs; corrigida com mais memória no TAA para pixels estáticos distantes em repouso (research 12,
  43–44 ppm).

### 9.3b Reescrita N1.1, peças 1–3 (2026-10-16)

Feito ([N1](14-specs/N1-nuvens-e-meio-participante.md), FECHA 4.12): luz debaixo das nuvens por transporte em colunas
(`CloudColumnTransport`, `CloudColumn`, um ambiente para a cena, o IBL e o SH); névoa reacesa pela luz difusa no lugar
da câmera (`RelitInScatter`); cascatas de transmitância do sol por camada (`CloudShadowCascades`, substituem o mapa de
sombra de 384² em 50 km que começava dentro do deck abaixo de 5,7° de sol); disco do sol e Lua depois da composição,
pela transmitância exata (`BodySlices`); uma marcha por *texel* de ½ através de todas as camadas até a superfície mais
distante do bloco, um histórico, a composição na profundidade de cada pixel pela função de transmitância de 4 nós
(`CloudNodes.hlsli`); a marcha, a reconstrução, o segmento próximo, a marcha de borda e o passe de sombra na cena antigos
apagados. Fecho (2026-10-16): céu claro espectral (`SpectralSampling`), névoa e meio pela média do céu e do chão,
terreno com a perspectiva aérea reacesa e Rayleigh, meio até a profundidade opaca pela transmitância das nuvens
(`MergeDepth` depois), ambiente do IBL pelo meio (`WeatherField.hlsli`), fase por camada; histórico em fp16, névoa por
raio, marcha até 400 km, caixa de recorte 3×3 na grade dos blocos. Medidas na FECHA 4.12–4.15. Situação:
- ✅ pista molhada/deck 0,54 na tempestade e 0,48 na chuva (fotos 0,45–0,53); o ambiente 3° à frente 228 → 57 cd/m².
- ✅ piscar no céu da prévia parada 775 (`main`) → 17 ppm (critério 46); sem traços no horizonte; bordas iguais às da
  referência *supersampled* (degraus −0,036 contra −0,028, largura 5,99 px).
- ✅ o véu lilás da chuva ao nascer do sol (o céu RGB de três comprimentos de onda; global no lugar certo do locus da
  luz do dia a ±0,004 de 60° a 0,5°, teste).
- ✅ custo (critérios do líder, 2026-10-16): marcha de 1 em 8 (blocos 4×2), marcha extra só com camada a menos de 500 m,
  salto da câmera ou vista girando, segmentos além de 3 km com até metade dos passos, cascatas em 128 faixas. A/B
  intercalado, três pares, média da seção Clouds: chuva 1,19 ms (`main` 1,37), subida 1,27 (1,51), Cu em órbita 2,10
  (2,23), tempestade 1,59–1,61 (1,62), cabine 1,85–1,87 (2,40). A grade de luz em voxels do Nubis³ fica registrada na N1
  §7 para quando apertar de novo.
- ✅ cabine de dia com Cu pela janela 1 305 ppm (`main` 1 498): a caixa de recorte e o puxão espacial só com os vizinhos
  que veem as mesmas nuvens (os *texels* claros de um montante tomavam as nuvens ao lado: blocos claros piscando nele),
  a mistura por visita escalada pelo agendamento, sombra do sol sem pontilhado (FECHA 4.11). O critério da cena (200)
  segue fora para os dois: as nuvens em movimento a 130 m/s.
- 🟡 buracos pequenos do deck de Cu no cruzeiro um pouco cheios: 141 níveis contra 130 da referência em resolução cheia
  com histórico (`main` 146): o histórico reamostrado entre as visitas de 1 em 8.
- 🟡 órbita a 20°/s (`core-f-scattered-motion`): mudança compensada pelo movimento 1 264–1 560 ppm contra 516–655 do
  `main` (era 14 600–15 460: o puxão espacial e a caixa que apertava com o movimento, corrigidos); *checks* de piscar e
  fantasma abaixo do `main`. Um histórico Catmull-Rom chega ao `main` mas sobe a cabine acima dele; um agendamento de um
  em quatro enquanto a vista gira dá 1 124 ppm a 2,61 ms (o `main` 2,22): nenhum dos dois ficou. Sem AA a saída das
  nuvens é 2,5–3× a do `main`: a causa está na mistura do histórico (N1 §7). Vídeos lado a lado para o dono (FECHA 4.13).
- ✅ ferramenta: a prévia gravada e o relógio de animação do render andam pelo passo do quadro (1/60 s), não pelo relógio
  de parede: o quadro inteiro de `core-p-realwx-sbrj` ia de 7 600 a 11 077 ppm conforme a gravação dos PNG (0,27–0,30 s
  por quadro); agora 92–177 (`main` com a mesma correção 329–330).
- ✅ encoberto de SBGR ao sol baixo: a coluna passa 15 % da luz do topo ao chão (St pelo LWC 0,25 g/m³, era 22 %);
  horizonte/deck e contraste da base dentro das fotos; a transmissão das nuvens azulada com a espessura (Lee &
  Hernández-Andrés 2005, T(λ) ∝ λ^−c): luz no chão 6 535 K (medida publicada a 5–12° de sol 6 320–6 450 K), deck
  6 616–6 703 K (fotos 6 400–7 300 K).
- 🟡 chuva: deck ao meio-dia 7 731 K e chão/deck 0,32 dentro das fotos; horizonte/deck 0,57 contra o céu encoberto padrão
  da CIE (0,59) e uma foto (0,98): para a N1.2 com uma cena de geometria igual à das fotos. Ao nascer do sol (sol a 4°)
  o deck a 9 000 K, no extremo medido pelos autores (9 316 K a 5°).
- ✅ nevoeiro: o campo difuso do meio em primeira ordem (P1) visto ao longo do raio, mais claro olhando para cima: céu/nível
  1,01 → 1,22 (fotos de `fog-airport` 1,23–1,29), cor 6 543 K (fotos 6 470–6 610 K; o `main` 7 300 K). Aceite na N1 §6
  item 12.
- 🟡 cirros acima do deck mais apagados que antes no `core-x-rain-climb-sbrj` (o céu acima do deck deixou de ser
  misturado com o céu CIE encoberto; o céu ficou mais azul, céu perto do horizonte/céu acima 2,06, fotos 1,2–5,0): a
  luz dos cirros é da marcha de hoje, revista na peça 3.
- ✅ no fork, uma textura lida só com `Load` num *pixel shader* vinha zerada (a soma das fatias do disco dava
  transmitância 1): dois defeitos do processador de efeitos, corrigidos e verificados em
  `monogame/runtime/repro/TextureLoadRepro` (`monogame/issues/011`); as fatias são lidas com `Load` de novo.
- 🟡 custo de CPU por troca de *render target* no fork: ≈ 0,9 ms medidos entre os marcadores de cada passe pequeno
  (`CloudShadowCascades` 1,8 ms de CPU, como o mapa antigo); a seção de desempenho da V1.

### 9.4 Ferramentas para capturas temporais

- `--orbit-rate DEG/s` e `--orbit-shake DEG`: câmera orbital girando e tremendo em tempo de simulação, reproduzível.
- `--check-flicker ppm`.
- Scripts de bancada (scratchpad do RQ): `cloudrep.sh`, `night.sh`, `stairs.py` e `nightvals.py`.

## 10. Defeitos encontrados pelas especificações (pesquisa 14, 2026-10-14)

| Item | Estado | Critério |
|---|---|---|
| A física usa a altura elipsoidal como MSL (`AirDataPublisher.cs:100`, e a atmosfera no mesmo ponto): erro igual à ondulação do geoide (≈ −5 m no Rio, até ±100 m no mundo) na pressão, na densidade e na altitude indicada | ✅ 2026-10-14 (A0) | `IGroundProvider.GeoidUndulation` (o mundo tem o geoide; a FDM não referencia a World): `BeginStep` amostra atmosfera e vento em H = h − N e publica `airdata.altitude_msl_m` = H; `GlobalWorld`/`AirportWorld` respondem pelo `IGeoid` (EGM2008 no jogo), `FlatAirportWorld` por `Undulation` (0 nos testes, que não mudam). O jogo monta o clima na elevação MSL do campo (`GameWorld.FieldElevationMsl`) e o render compara as nuvens com a altitude MSL da câmera (`SkyLighting.GeoidUndulation`). Teste `AltitudeMslUsesTheGeoid`: com N = −50 m, `altitude_msl_m` = h + 50 a 1e-9 m e a pressão é a da coluna em H (446 Pa abaixo da de h a 3 km) |
| `Wgs84.J2` não é o valor do WGS-84 | ✅ 2026-10-14 (A0) | J2 = 1,08262982131e-3 (NIMA TR8350.2: −√5·C̄2,0); δg ≈ 5e-8 m/s², nenhum valor de teste mudou; casos NASA 1–3 dentro do envelope publicado |
| O chão que a física vê depende de quais tiles já carregaram (`GlobalWorld`): quebra o determinismo | ✅ 2026-10-14 (A0), modo opcional | `GlobalWorld.DeterministicPhysics`: nível mais grosso acima de 3 km, abaixo o nível mais fino com dados (carregado de forma síncrona); a camada de superfície idem. Teste `GroundQueriesDoNotDependOnTileResidency`: sem o modo, 578,3 m × 609,9 m conforme a residência; com ele, a mesma `GroundSample`. Desligado no jogo até o replay (A7) precisar; ainda dependem do tempo de carregamento os aeroportos em streaming (`AirportStreamer`: aplainamento e superfícies) |
| Um reset (`PlaceOnGround`) não é um avião novo | ✅ 2026-10-16 (FECHA 1.6) | `FlightComponent.Reset` em todo componente, as saídas dos componentes voltam ao valor registrado, acoplamento de vento, `MassModel`, `OnReset` dos scripts (`VarRef.Reset`), época inercial das IRU na partida da unidade; 737: 0 de 658 variáveis diferentes depois da colocação e estado idêntico em todo passo (antes 0,003 m); A320: 0 de 4 692 e 50 s de TOGA idênticos (`ReplacingTheA320ReproducesAFreshFlight`) |
| Água sustenta as rodas: sobre `SurfaceType.Water` o trem calcula penetração e força normal como num chão (μ 0,08, rolamento ×20); o avião "pousa" e rola na água, sem empuxo nem impacto hidrodinâmico | 🔴 lido no código 2026-10-15, a medir | [W4](14-specs/W4-superficie-da-pista-e-do-mar.md) §3.8: o primeiro teste (`WaterDoesNotHoldTheWheels`) registra o comportamento de hoje; depois, a água não sustenta o trem e o avião flutua pelo empuxo |
| A condição da pista do clima vale para toda roda em qualquer lugar: o `AtmosphereCoupling` publica o pior terço e o `LandingGearComponent` aplica esse RWYCC a todas as rodas, em pista, *taxiway*, pátio ou outro aeroporto; o relatório do cenário é sempre uniforme e muda no mesmo instante que a precipitação | 🔴 lido no código 2026-10-15 | [W4](14-specs/W4-superficie-da-pista-e-do-mar.md) §3.1–3.2: estado por pista e por terço, no tempo; cada roda vê o seu terço (`EachWheelSeesItsThird`) |

### 9.5 Faixas residuais no céu (integração de 2026-10-14)

Na vista do solo de SBGR (`cr/ground2.png` do MG, recorte ampliado das linhas 0–260), os topos das nuvens próximas ainda
mostram **faixas onduladas finas e paralelas**: vestígios das cascas do march, reduzidas mas não eliminadas pela correção
dos anéis. Critério para a varredura final: energia da banda de frequência dessas faixas (FFT radial do recorte, período
de 3–8 px) nenhuma faixa visível no recorte ampliado 2× (o critério antigo, contra a captura do DesktopGL, foi aposentado em 2026-10-16:
a régua é a fotografia real).

**Situação depois da varredura final (2026-10-14, pesquisa 12, "Varredura final", item a):**
- **Causa:** o empilhamento da erosão iluminada.
- **Correção:** com a erosão mais fraca na base plana do Cu, a RMS da banda caiu de 1,20 para **0,99** níveis (GL 1,06).
  O critério numérico está cumprido.
- **Ainda aberto, visual:**
  - ondulações fracas nas partes mais claras do recorte 2×;
  - a base do Cu vista do solo ainda um pouco clara: base/céu 0,99 contra 0,62–0,88 da foto de Corfidi.

### 9.6 Lacunas de antialiasing e upscale (varredura final, item e)

- **FSR 2/3:** upscaler temporal por compute fora do sistema de efeitos. Não implementado; é o próximo passo da
  pesquisa 12 §10.
- **DLSS/DLAA e XeSS:** dependem de hardware RTX/Arc e de uma análise das licenças contra a GPL.
- **MSAA:** não adotado.
  - O runtime resolve só o primeiro anexo do MRT, com filtro de caixa.
  - Custaria ≈ 115 MB de alvos em 1600×900 4×.
  - Volta à mesa só com resolve por anexo no runtime e um ganho medido sobre TAA + supersampling.
- **night-colour:** a métrica de cor da noite em regime (mediana
  4–7 de código) também precisa de outro enquadramento para voltar a ser útil.

## 11. A320 convertido do FlightGear (E1 fase 1, 2026-10-14)

Pacote `data/aircraft/a320-214` com o modelo, as animações e a cabine convertidos por `tools/blender/fgconvert`
(pesquisa 14 E1). O que ficou para a fase 2 e para as outras frentes, medido:

| Item | Estado | Critério / frente |
|---|---|---|
| **Modelo de voo**: era um esqueleto sem aerodinâmica | ✅ | FDM-A320 (2026-10-14): voa, validado contra o AC da Airbus, o TCDS e o ICAO EEDB; matriz na seção 12 |
| Altura no solo: os "11,76 m" citados **não estão no AC** (Rev. 44); o AC §2-3-0 dá a altura do topo da deriva por peso e CG: 12,078 m (41,2 t, 26,5 %), 11,996 m (73,9 t, 17 %), 11,805 m (73,9 t, 40 %), 11,832 m (78,4 t, 36,8 %) | 🟡 | com o trem calibrado nas portas e naceles do AC (D1/D4/N1 a ±5 cm, arfagem a ±0,2°, `A320GroundTests`) a deriva fica 0,13–0,18 m alta: é a arte do modelo (a deriva convertida é alta), E1 fase 2. O desvio `a320-214/height` saiu de `AircraftScaleTests.KnownDeviations` (`dimensions.height` agora é a do AC, 12,08 m a 41,2 t, dentro de ±1 %) |
| Distância entre eixos 12,525 m contra 12,64 m (−0,9 %, dentro de ±1 %); pneu principal desenhado com raio 0,544 m contra 0,584 m do 46×17 R20 (AC §2-14-0) | 🟡 | a física usa o pneu do AC (0,584 m) com o contato 0,20 m abaixo da roda desenhada (perna estendida do AC); redesenhar o pneu na E1 fase 2 |
| Olho do piloto: o da vista do FlightGear (−2,610; ∓0,45; −0,753 m), não o *design eye position* da Airbus | 🟡 | ±2 cm do DEP do AC/FCOM quando houver a cota; hoje o teste confere só a coerência cabine/câmera e que o olho está dentro da cabine |
| **GPU na vista da cabine: 3,75 ms (opacos) + 0,94 ms (vidros)** contra o orçamento de 1,5 ms (GTX 1050 Ti, High, 1600×900) | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 5.2.** não é a geometria (0,6 ms; 1,56 ms a 800×450): é o custo por pixel do `Model.fx`, ≈ 4 ms para cobrir a tela, o mesmo do 737 (4,8 ms no mesmo enquadramento externo, 4,07 ms o A320). O `PS_Lit` escreve `SV_Depth` (profundidade logarítmica): **sem early-Z**, toda sobreposição é sombreada. Caminhos: profundidade conservadora (`SV_DepthGreaterEqual`) com o z do VS abaixo do log, ou pré-passe de profundidade em resolução cheia para a cabine; e desenhar a cabine antes do terreno (hoje o terreno e o pavimento atrás do painel são sombreados e cobertos) |
| *Draw calls*: cabine 84 opacos + 10 vidros por passe (356 somando pré-passe, sombra e vetores de movimento); exterior a 50 m 27 + 6 (120 no total) | 🟡 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 5.4.** dentro dos orçamentos (300 / 60) contados por passe; somando todos os passes a cabine passa (356). Reduzir as sombras da cabine (só a cascata 0) e o pré-passe dela |
| Luzes externas do próprio avião vazam para dentro da cabine (manchas retangulares no painel à noite: mapas de sombra das luzes locais grossos demais para a casca da fuselagem) | ✅ 2026-10-15 (R-FIX) | a cabine recebe luz local só pelas janelas (R-FIX itens 2 e 6) e os faróis têm mapa de sombra do Medium para cima (item 7) |
| LODs: célula 92 mil triângulos (meta 60 mil), cabine 439 mil; sem LOD por distância | 🔴 | [E1](14-specs/E1-conversao-modelo-cockpit.md) fase 2. E1 fase 2: LODs por parte, `KHR_mesh_quantization`, instâncias para parafusos e botões repetidos |
| VRAM 233,6 MB (texturas 190,8 MB em BC1/BC3: célula 72, motor 64, cabine 54,8; buffers 42,8 MB), carga 2,9–3,1 s | 🟡 | dentro da meta inicial (≤ 600 MB, ≤ 8 s); texturas 4k do motor podem cair para 2k |
| *Picking* da cabine no runtime (mouse: volumes, arrastar, roda), ações nomeadas (`[CockpitAction]`) | 🔴 | P1.3 (cabine clicável). E1 fase 2; 478 controles chamam Nasal (`fgScript`) a reescrever em C# (A3/A5/E3) |
| 110 pares de volumes de seleção sobrepostos > 5 mm (botões concêntricos, alavanca e trava do reverso, bandeja e descanso de pés) | 🟡 | E1 fase 2: aparar volumes e resolver os empilhados por profundidade; teto de regressão no teste (`KnownOverlaps`) |
| Lâmpadas com condição por *string* ou sem produtor no barramento (rádios VHF/HF, entre outras, listadas em `model/CONVERT.md`) | 🟡 | ficam apagadas, nunca com valor padrão silencioso; acendem quando A3/A5/E3 produzirem as variáveis |
| Telas: superfícies nomeadas apagadas (*placeholders*) | 🔴 | [E3](14-specs/E3-displays.md). E3 (render targets, fontes do FG com licença conferida) |
| Pinturas: só a SWISS HB-JLS (e as texturas de motor SAS/DLH das variantes); troca de pintura e de material, `uvOffset`, animação `material` | 🔴 | P1.4 (pinturas e variantes). E1 fase 2 |
| Cabine de passageiros, serviços de solo e efeitos do FG não convertidos | 🔴 | E1 fase 2 |
| **Janelas transparentes vistas de fora** (relato do dono, 2026-10-14): a cabine de comando some além de 25 m (`model.json` `cameraWithin`), o interior da fuselagem é de face única e o vidro tem 88 % de transmissão (`stage_materials.py`, `PS_Glass`) | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.5.** E1 §11 (fase 2): LODs da cabine, casca escura atrás das janelas de passageiros, vidro com Fresnel; aceite por capturas a 30/60/150/500 m sem janela transparente e ≤ 0,1 ms de GPU a mais |


### 9.7 Corridas entre quadros em voo (2026-10-14, pesquisa 12)

- **Corrigido no runtime (mudanças 14–16):**
  - buffers reaproveitados ou reescritos com quadros em voo;
  - uploads de textura fora da ordem do quadro;
  - flush sem esperar a imagem da swapchain.
- **Corrigido no shader:** curl e histórico das nuvens no mesmo registrador.
- **Verificação:** `tools/parity/glitches.sh` (leitura assíncrona, sem sincronizar).
- **Aberto:**
  - os quadros pretos do vídeo do dono não foram reproduzidos; falta confirmar que a correção 16 os elimina na
    máquina dele;
  - o detector confunde com excursão o movimento muito rápido perto do avião (< 10 m): um critério com compensação de
    movimento deixaria a varredura chegar a 6 m.

## 12. Matriz de validação do A320-214 (frente FDM-A320, 2026-10-14)

Pacote `data/aircraft/a320-214`, testes em `tests/WingSim.Tests/A320`. Referências: Airbus *Aircraft Characteristics –
Airport and Maintenance Planning* (AC) Rev. 44 (jun/2024), EASA TCDS A.064 e E.003 (CFM56-5B4/3), ICAO Engine Emissions
Databank (UID 01P08CM105), tabela de VS1g do FMGC do FlightGear (derivada do FCOM, conferida contra a velocidade de
aproximação final do AC §3-5-0), garantias de *specific range* dos contratos de compra da Airbus (públicas pela SEC),
MIL-F-8785C e CS-25. O JSBSim do A320 do FlightGear entra **só** como comparação de sanidade
(`tools/validation/jsbsim/a320_sanity.py`), nunca como fonte de dado. ✅ dentro do critério; 🟡 coberto, referência
fraca ou desvio explicado; 🔴 falta.

| Item | Estado | Teste | Medido × publicado (critério) |
|---|---|---|---|
| VS1g por CONF (0, 1, 1+F, 2, 3, FULL), CLmax trimado | ✅ | `A320FlightTests.Vs1gFromTrimmedMaximumLift` | −0,8 … +1,7 % da tabela FCOM (±3 %) |
| Estol voado por CONF, aviso | ✅ | `A320FlightTests.StallSpeedsPerConf` | mínima ±2 % de VS1g (±5 %); aviso 5–15 % acima (CS 25.207) |
| Atitude de cruzeiro FL350 M0,78 64 t | ✅ | `A320FlightTests.CruiseAttitudeAtFl350Mach078` | 1,9° (1,5–3,0°; JSBSim FG 2,9°) |
| Atitude de aproximação CONF FULL | ✅ | `A320FlightTests.ApproachAttitudeConfFull` | 3,2° (2,0–4,0°, FCTM; JSBSim FG 4,3°) |
| *Specific range* FL350 / FL370 M0,78 | ✅ | `A320ClimbCruiseDescentTests.SpecificRangeMeetsTheGuarantee` | +6,4 % / +6,6 % da garantia 0,0783 / 0,0839 NM/lb (0,97–1,10: garantia é o mínimo contratual) |
| Subida com CL: FL100 250 kt 70 t, FL370 M0,78 66 t | ✅ | `A320ClimbCruiseDescentTests.ClimbRateWithClimbThrust` | 2 556 ft/min (2 000–3 500); 366 ft/min (300–1 200: 300 ft/min é o teto de serviço) |
| N1 de cruzeiro e de CL (FL350 M0,78 64 t ISA) | ✅ | `CruiseAndClimbN1` | cruzeiro 84,0 % (83–85; FlightGear 83,2 %), CL 90,1 % (antes 88,8 % e 98,9 %; FECHA 1.3) |
| Descida em idle | ✅ | `IdleDescentGradient` | 2,98 NM/1 000 ft (2,6–3,6, regra 3:1 do FCTM) |
| Tração TOGA plana até 30 °C | ✅ | `A320EngineTests.TogaThrustIsTheTcdsRatingFlatTo30C` | 120,1 kN ±1 % até ISA+15, lapso 0,6–1,2 %/K acima (TCDS E.003) |
| Detentes CL / FLX / MCT | ✅ | `LeverDetentsSelectClimbFlexAndMaxContinuous` | MCT 108,7 kN (108,4 ±2 %); FLX 40 °C = tração real a 40 °C (±2 %) |
| Consumo nos 4 pontos LTO | ✅ | `IcaoLtoFuelFlow` | −0,2 / +1,6 / +0,6 / −0,1 % (EEDB) |
| TSFC de cruzeiro | ✅ | `CruiseTsfc` | 0,546 lb/(lbf·h) (0,53–0,58, CFM56-5B4 em M0,8 FL350); FF 2 276 kg/h a 64 t |
| Aceleração dos motores | ✅ | `SpoolUpFromGroundIdleAndFlightIdle` | 6,67 s do idle de solo (5–8), 4,46 s do idle de voo (≤ 5 s, 14 CFR 33.73) |
| Reverso máximo | ✅ | `MaximumReverseThrust` | −18,2 kN/motor a 100 kt com N1 72 % (15–35 % do estático) |
| Folgas no solo (portas D1/D4, nacele, deriva) a 3 pesos | ✅ | `A320GroundTests.GroundClearancesMatchTheAircraftCharacteristics` | D1/D4/N1 ±5 cm, arfagem ±0,2° (AC §2-3-0); deriva +0,13…0,18 m (arte, seção 11) |
| Cargas estáticas do trem | ✅ | `StaticGearLoadsMatchThePavementLoadTable` | nariz +3,3 %, principal −0,5 % (AC §7-3-0, ±4 %) |
| Ângulos de *tail strike* | ✅ | `TailStrikeAttitudes` | 13,66° / 11,5° (FCOM 13,5° / 11,7°) |
| Distância de decolagem FAR (8 pontos dos gráficos do AC, ISA e ISA+15, SL a 8 000 ft) | ✅ | `A320TakeoffFieldLengthTests.FieldLengthMatchesTheAirbusTakeoffChart` | refeito na FECHA 1.8 (2026-10-16): +1,8 / −2,4 / 0,0 / −0,7 / +2,0 / −2,7 / −0,5 / +0,1 % (±5 %; antes até −12,6 %), com a CONF ótima: 3 nos leves, 2 ou 1+F onde o CONF 3 fica abaixo de 2,4 % no 2º segmento (FECHA 1.1). O 74 t ISA+15 (−6,9 % cru) é julgado contra o ISA 74 t do AC × o fator quente medido (decisão do coordenador; resíduo da FECHA 1.2, ver a linha do dia quente) |
| Atitude e velocidade na rotação | ✅ | `AllEnginesTakeoffLiftoffAttitude` | sem *tail strike*, arfagem máxima no solo 7–11,5°, tração na soltura 120,1 kN ±2 % |
| Dia quente (mesma tração, só densidade) | ✅ | `HotDayLengthensTheRunAtTheSameThrust` | FAR com a CONF ótima, 74 t SL: × 1,041 (1,03 a 1/σ = 1,052, o limite de um motor plano até 30 °C) contra × 1,089 do AC; ver lacunas |
| VMCA (CONF 1+F, leve, CG traseiro, 5° de inclinação) | ✅ | `A320EngineOutTests.AirMinimumControlSpeed` | 112 KCAS com leme 25° (100–115; publicado ≈ 106–111 kt) |
| Gradiente de 2º segmento (CS 25.121(b)) | ✅ | `SecondSegmentGradient` | 8 000 ft ISA+15 76,7 t (limite de subida do AC), V2 de subida melhorada: 2,51 % (2,0–3,0 %); SL MTOW ≥ 2,4 % |
| Calculadora de decolagem (sem voo) × gráficos do AC | ✅ | `A320PerformanceTests.CalculatorMatchesTheAirbusCharts` | +4,1 / −1,2 / +2,2 / −4,5 / +1,5 / +0,1 / +4,5 / +0,6 % (±5 %), com V1/VR/V2 e a CONF escolhida (CONF 3, ou 2 nos pesados) |
| FLEX em pista longa | ✅ | `FlexTemperatureOnALongRunway` | 3 500 m, SL, 15 °C, 66 t: FLEX 52 °C, CONF 1+F, V1/VR/V2 133/135/140 (acima do *corner*, redução ≤ 25 %, AC 25-13); nenhuma no molhado |
| Coeficientes do `performance.json` × *harness* | ✅ | `PackageCoefficientsReproduceTheHarness` | 30 pontos (3 CONF × 10 condições, SL–8 000 ft, ISA–ISA+25, 60–78 t; refeitos 2026-10-16): −0,9 … +0,9 % e −0,1 … +0,2 pp (±5 % / ±0,7 pp) |
| THS de decolagem × CG (ajuste só pelo CG, como a Airbus) | ✅ | `A320TakeoffRotationTests`, `TakeoffTrimPerConfFromTheTrimSolver` | `trimByCg` 2,7° UP / 0,5° UP / 1,4° DN a 20/28/35 % MAC em toda CONF: rotação de 2,98–3,24°/s rastreada em CONF 1+F/2/3, 20/28/35 %, 55 e 77 t, *lift-off* a 7,0–9,6°, sem *tail strike*, *sidestick* médio 0,11–0,24 e no máximo 0,40; o trim de subida de cada CONF fica como saída (*trim solver* a V2 + 15: 1+F 0,09°, 2 −0,95°, 3 −1,76° UP a 28 %, mesma inclinação com o CG) |
| Resposta de arfagem ao *sidestick* no solo ≈ 2× a real | 🟡 | `A320TakeoffRotationTests` (FECHA 1.4; refeito na 1.8, 2026-10-16) | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 1.8:** o modelo corrigido (imagem completa da empenagem no solo, CG vertical de classe II, THS só por CG ancorado no NTSB, modo solo 20°/15°, profundor do DATCOM 0,80, curvas de sustentação do hipersustentador, momento do Fowler). 2/3 de *sidestick* mantido, 18 casos: 3,50–5,16°/s, média 4,27 (antes 5,2–6,8; alvo do FCTM 3,0 ± 0,5), VR → *lift-off* 1,8–2,8 s (alvo 3–5), *lift-off* 6,8–8,4° (7–10), sem *tail strike*; CS 25.107(e) com um motor e o *sidestick* todo atrás 4,04–4,22°/s (≥ 3). O resto aponta para a lei *sidestick* → profundor: linear na lei temporária, como no `a320-fcs.xml` do FG; sem curva publicada de ordem do *sidestick* da Airbus, nada foi inventado. Retomar com a lei real (A3 etapa 2) ou com uma fonte da curva |
| NW985: o nariz do A320 com o THS invertido (1,7° UP a 37,6 % MAC) sobe sozinho a ≈ 100 kt (NTSB CHI01FA104) | 🟡 | `A320TakeoffRotationTests.Northwest985NoseLiftCharacterisation` (2026-10-16) | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 1.8:** com o *sidestick* do FCTM a bequilha leva 3–6 kN (0,4–0,9 % do peso) de 102 a 122 kt, descarrega de vez a 129 kt e o nariz sobe 1° a 141 kt (VR 139; alvo 100–115 kt; 150 kt antes da 1.8). Faltam ≈ 60 kN·m cabrar a 110 kt (ΔCm ≈ 0,06–0,09). Medidos e descartados: linha de tração 0°, naceles +5 kN·m, Munk da fuselagem +16 kN·m, empenagem no efeito solo, arrasto do trem. Candidato principal: o *downwash* induzido pelo jato na THS em TOGA (Ricou–Spalding: 5,4° a 110 kt no ar parado, plausível 1–2° no escoamento); decisão do coordenador: só entra no modelo com fonte de validação (túnel ou voo), no A320 e no 737 (pesquisa 13, A9) |
| Distância de pouso demonstrada (AC §3-4-1 × 0,6) | ✅ | `A320LandingTests.DemonstratedLandingDistanceMatchesTheAirbusChart` | 55 / 60 / 64,5 t SL, 60 t 4 000 ft: +8,6 / +5,1 / +0,4 / +2,5 % (±10 %); desaceleração 0,52 g |
| Autobrake MED | ✅ | `AutobrakeMediumHoldsItsDeceleration` | 3,1 m/s² (3,0, FCOM DSC-32-30) |
| Período curto | ✅ | `A320HandlingQualityTests.ShortPeriod` | ζ 0,53, ωn 1,58 rad/s (MIL-F-8785C: ζ 0,35–1,3) |
| Fugoide | ✅ | `Phugoid` | 69 s, ζ 0,030 (Lanchester ±; ζ 0,005–0,08) |
| Dutch roll sem/com yaw damper | ✅ | `DutchRoll` | ζ 0,20 / 0,48 (≥ 0,08 e ζωn ≥ 0,15 / ≥ 0,19) |
| Modo de rolamento, desempenho | ✅ | `RollModeTimeConstant`, `RollPerformance` | τR 0,50 s (≤ 1,4); 30° em 1,59 s, 32,6°/s (≤ 2,0 s, classe III); CONF FULL 140 kt 2,19 s (≤ 2,5 s) |
| Espiral | ✅ | `SpiralStability` | estável (dobrar ≥ 20 s) |
| Asa flexível: f1, torção | ✅ | `A320WingFlexTests.FirstBendingFrequencyInRangeAndTorsionAboveIt` | f1 2,05 Hz cheia / 3,08 vazia (2,0–2,8 Hz, S1 §2); torção 2,9 × f1 |
| Asa flexível: cruzeiro, solo, carga limite e última | ✅ | `CruiseOneGDeflectionAndStripCoupling`, `GroundDroopAndOneGDeflection`, `LimitLoadIsCarriedUltimateBreaks` | ponta 0,53 m em cruzeiro (0,5–0,9), 0,49 m 1 g MTOW, −0,13 m no solo; momento das faixas ±3 % |
| Asa flexível em manobra e turbulência; pose do modelo = viga (FECHA 1.7, "asas extremamente flexíveis" do dono) | ✅ 2026-10-16 | `ManoeuvreTurbulenceAndDampingFollowTheLoadFactor`, `A320ModelTests.PosedRigMatchesTheBeamUnderLoad` | FL100 250 KIAS 70 t: ζ 7,1 % (estrutural 2 % + aerodinâmico; 4–12 %), puxada a 2,2 g: 0,56 m/g contra 0,49 m a 1 g (sem sobressinal dinâmico além da carga), turbulência moderada 0,11 m rms com n_z 0,15 g rms; a 2,5 g o osso da ponta sobe 1,124 m pela normal da asa contra 1,131 m da viga (sem amplificação no *rig*). A asa está certa; a flexão vista vem do fator de carga: 0,2 de *sidestick* puxava 2,2 g a 250 kt na lei direta temporária (resposta de arfagem ≈ 2× a real: FECHA 1.8) |
| Motor mais pesado (LEAP-1A) e chicote no toque | 🟡 | `HeavierEngineLowersTheFirstBendingMode`, `FirmTouchdownWhipsTheWingTipsDownThenDecays` | −0,1 % em f1 (a expectativa de 2–5 % da S1 superestimava: o motor está a 5,6 m da raiz, perto do nó); chicote 13–19 cm |
| Parado com vento de cauda; ground spoilers (relato do dono, 2026-10-14: AOA −175°, "SPDBRK ARM 50°" e a vista da cabine tremendo parado em SBGR 10L) | ✅ | `ParkedInTailwindTests`, `A320GroundSpoilerTests` | buffet = parcela separada × q·S/W (Mabey): zero em repouso (antes saturava com α ≈ 180°); AoA inválido abaixo de 60 kt CAS (ADR Airbus, relatório do BEA sobre o AF447) e alerta de estol só com AoA válido; ground spoilers pela lógica do FCOM DSC-27-10 (pouso só após voo, RTO acima de 72 kt de roda, recolhem ao desarmar ou com manete além de 20° de TLA). Imagem da cabine parada (vento de cauda de 10 kt, 800×450): deslocamento entre quadros máx. 11,9 px / rms 6,2 px → 0,00 px |
| Sanidade × JSBSim FG | 🟡 | `a320_sanity.py` | cruzeiro FL350 M0,78 64 t: α 2,90°, N1 83,2 %, 41,3 kN (nosso: α 1,9°, N1 84,0 %, 40,7 kN); FULL 135 KCAS 60 t: θ 4,3° (nosso 3,2°) |

**Lacunas abertas desta frente**, com critério de aceite:

| Item | Estado | Critério / frente |
|---|---|---|
| Arrasto de perfil dos flaps por CONF não calibrado: decolagens pesadas ao nível do mar 12 % curtas (78 t ISA, 74 t ISA+15), CONF 3 ainda faz 2,4 % em MTOW | ✅ | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 1.1** (2026-10-16): `DeviceDefinition.ProfileDrag` por posição publicada (flap no ângulo real, slats), CONF 3 calibrada; os 8 pontos e a calculadora a ±5 % |
| Dia quente do AC × 1,089 contra × 1,041 (FAR, CONF ótima, 74 t SL) | ✅ | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 1.2** (2026-10-16, critério redefinido pelo líder): com a tração plana do TCDS até 30 °C o fator não passa de 1/σ = 1,052 (o 737 da Boeing: 1,051); o do AC pediria ≈ 2,5 % menos tração a 30 °C. Critério: 1,03 ≤ fator ≤ 1/σ com tração igual, e os dois pontos do gráfico a ±5 %. **Resíduo depois da FECHA 1.8:** o CONF 2 ficou ≈ 3 % mais curto e o ponto quente cru caiu para −6,9 % (1 831 m contra 1 967 m; ISA 1 758 m contra 1 807 m, −2,7 %; fator 1,042). O CONF 1+F daria 1 972 m (+0,3 %), mas o CONF 2 é o mais curto que cumpre os 2,4 % (2,69 %), e excluí-lo leva 8 000 ft 66 t a +10 %; +30 % de arrasto de perfil do CONF 2 move +0,4 %, a deflexão equivalente 13 → 11° +0,7 %. Decisão do coordenador: esse ponto contra o ISA do AC × o fator medido (−2,7 %), o cru impresso ao lado. Retomar se aparecer uma fonte para a tração a 30 °C abaixo do TCDS (sangria, TAT da FADEC) |
| Distância aérea do pouso ≈ 310 m em todos os pesos (o AC encurta com VREF): 55 t +8,6 % | 🟡 | A3 (modo *flare* da lei normal). técnica de *flare* por VREF/peso (A5: *flare law* do FBW) até ±5 % em todos os pesos |
| Leme calibrado com eficácia 2,1 sobre o Δα₀ de placa fina | 🟡 | modelo de leme com folga de dobradiça e efeito de placa de extremidade; VMCG voado no solo (CS 25.149(e)) |
| N1 de CLB alto em altitude e N1 de cruzeiro 88,8 % contra ≈ 83–85 % (JSBSim FG 83,2 %) | ✅ | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 1.3** (2026-10-16): N1c de referência 89,2 % (TOGA da FADEC), expoente da tração com o Mach, tabelas TOGA/CLB por altitude: cruzeiro 84,0 %, CL 90,1 %, SR sem mudança |
| THS de decolagem depende da CONF no modelo (CONF 3 pede 1,7° mais *nose down* que 1+F; a 35 % MAC chega a 3,6° DN, perto do batente de 4°); o A320 real tem uma tabela só por CG | 🟡 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 1.4**, medido 2026-10-16: o flape baixa o α com o mesmo CL e a empenagem vê esse α a menos; o *downwash* pela carga real ao longo da envergadura muda só 0,3°, e um momento de flape com o centro a 0,55 c (literatura Fowler) reduz a diferença de 1,85° para 0,97° mas alonga as decolagens 4–9 %. A tabela PER-TOF não é pública. Redefinido pelo líder: o ajuste do pacote vira tabela só por CG (prática Airbus), aceite pela rotação (≈ 3°/s, FCTM), *lift-off* sem *tail strike* e força no *sidestick* em CONF 1+F/2/3, 20/28/35 % MAC, leve e pesado. **FECHA 1.8 (2026-10-16):** a tabela só por CG está no pacote, ancorada no NTSB CHI01FA104 (37,6 % → 1,7° DN) com a inclinação do compensador de subida (−0,27°/% MAC). A dependência da CONF continua no compensador de subida: a V2 + 15 kt com TOGA, 66 t, o CONF 3 pede 2,3° DN a 28 % e ≈ 4,4° DN a 35 % (3,6° antes da 1.8), além dos 4° DN do curso do THS (`TakeoffTrimPerConfFromTheTrimSolver` mede o CONF 3 até 32 %). Um avião certificado se compensa em todo o envelope (CS 25.161); causa não separada (candidatos: o momento de arfagem dos flaps contra o *downwash* que eles mandam à empenagem), a medir contra dados publicados |
| Inércias e OEW estimados ([est]) | 🟡 | dados de peso e balanceamento da Airbus quando disponíveis |
| Hidráulica, trem e SFCC do grafo importado não comandam a física (os scripts do pacote o fazem) | 🔴 | P1.1–P1.2 (capítulos 29 e 32 em C#) e A3 §3 (atuadores) |
| Leis de voo: direct law temporária (`fctl.cmd.*`) | 🔴 | A3: normal law C*, proteções, alternate/direct, ELAC/SEC/FAC |
| Autothrust, FMGC (sem A/THR: manetes manuais nos detentes) | 🔴 | A5: A/THR por `ThrottleForN1`/`leverDetents`, FMGC, VLS/F/S nas telas |
| Sistema de combustível (transferência das células externas, centro primeiro) | ✅ | `scripts/FuelSystem.cs` (FCOM DSC-28): células externas → internas a 750 kg, bombas do centro AUTO/MAN, *crossfeed*, combustível usado por motor, entradas do grafo; `A320FuelSystemTests`. Falta: energia elétrica real das bombas (A3 elétrico), retorno de combustível do IDG, APU, reabastecimento pelo painel |

### 11.1 Cabine do A320 sobre a cidade: o que falta para 60 fps (2026-10-14, pesquisa 12)

Defeito aberto: [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 5.1 (≤ 16,7 ms de GPU nesta vista).

- **Medido** (GTX 1050 Ti, High, TAA, 1920×1002): quadro de 22,6 ms. Os maiores custos:
  - avião 7,1 ms, limitado por pixel; o PCSS responde por 2,2 ms;
  - AO com pré-passes, 4,2 ms;
  - terreno 2,7 ms;
  - cidade 3,1 ms com o pré-passe.
- **Feito:**
  - descarte antecipado pelo pré-passe de meia resolução no `PS_Lit` (−1,5 ms);
  - acne da cabine (normal offset de 3 texels);
  - dither de LOD da cidade estável sem TAA.
- **Aberto:**
  - malha da cabine densa (33,5 MB de buffers, 863 nós): decimação ou LOD no conversor, depois de medir o
    sobre-sombreamento por quads;
  - PCSS com 8 taps para a cabine;
  - pré-passes de terreno e cidade escondidos pelo painel;
  - GTAO.
- **Restante de cintilação com SMAA:** 3108 ppm na faixa da cidade, aliasing geométrico de casas sub-pixel, que só um
  filtro temporal resolve. TAA: 10 ppm.

## 13. Combustível por tanque, *load sheet* e partida em altitude impossível (frente FUEL, 2026-10-14)

| Item | Estado | Critério / frente |
|---|---|---|
| Menu só controlava o combustível total | ✅ | configuração do voo → Aeronave → Combustível e *load sheet* e Esc → Combustível e carga (instrutor): cada tanque do pacote, *presets* Standard/Balanced/Custom, ZFW/TOW/LW com CG em % MAC contra limites e envelope, desbalanceamento contra o limite do fabricante (`FuelLoadView`, `LoadSheet`); capturas `--ui-screenshot setup-fuel|setup-loadsheet|pause-fuel|pause-loadsheet` |
| Desbalanceamento lateral físico | ✅ | massas pontuais deslocam o CG lateral e a sustentação rola o avião: 737 com 453 kg pede 0,0192 de manche contra 0,0190 do balanço de momentos analítico, linear até 906 kg (`FuelImbalanceTests`) |
| `mass.cg_pct_mac` no 737 | ✅ | MAC publicada (155,81 in, TCDS A16WE); LEMAC [est] pelo quarto de corda da MAC geométrica das faixas; o `performance.json` usa a mesma MAC |
| Envelope de CG do 737-8 e do A320-214 | 🟡 [est] | substituir pela figura do AFM (737-8) e do WBM (A320 WV015) quando disponíveis; `LoadSheetTests` cobre a forma |
| Limites de desbalanceamento do A320 (FCOM LIM-28) a partir de cópias públicas de treinamento | 🟡 | conferir contra um FCOM de operador |
| Partida no ar em condição impossível (`--position …,130000,…`) derrubava o jogo com `Math.Sign(NaN)` no compensador do 737 | ✅ | causa: a coluna de atmosfera levava a depressão do ponto de orvalho do nível mais alto para a estratosfera; acima de ≈ 33 km a pressão de vapor passava a pressão do ar (NaN em p, ρ, a); agora razão de mistura constante acima da sondagem. `TrimSolver` e `AircraftPlacement` nunca escrevem não-finitos; partida sem equilíbrio fica "placed untrimmed" na condição mais próxima, com a mensagem (`PlacementRobustnessTests`) |
| O grafo importado do A320 sobrescreve `engines.N.state` (a ignição do FlightGear escreve `/engines/engine[n]/state`, que o nome traduz para a variável do turbofan do WingSim) | ✅ 2026-10-16 (FECHA 2.1) | `SystemGraph.Register` recusa saídas do grafo em variáveis de outro produtor; `renames` no mapa (`fg.engines.N.state`, `fg.controls.gear.lever`); scripts leem o `engines.N.state` do turbofan; os tanques de tubulação do FG (JSBSim 6–8) produzidos pelo `FuelSystem.cs` |
| Grafo do A320 com divisões por zero (`fdm.inertia.zfwcg_*` = Σm·x/Σm com Σm = 0; `fmgc.internal.kts_to_mach_factor` com IAS 0) → +∞ (o `HUGE_VAL` do JSBSim) | ✅ 2026-10-16 (FECHA 2.3) | o mapa alimenta CG, massa vazia e os 6 *pointmass* a partir do `MassModel`; CG de peso zero do grafo = o do modelo de massa (±0,001 % MAC); 0 variáveis não finitas parado, frio e escuro e em cruzeiro (`A320GraphFinitenessTests`) |
| Bombas e válvulas de combustível sem energia elétrica real | 🔴 | P1.2 (elétrico físico): ligar as barras AC1/AC2/DC2/DC ESS SHED às bombas e válvulas do `FuelSystem.cs` |
| Retorno de combustível do IDG às células, APU, reabastecimento pelo painel, alijamento | 🔴 | P1.2 (IDG e APU) e F1 (reabastecimento e alijamento) |
| Mensagem de partida sem equilíbrio só no console | 🟡 | aviso na tela (HUD ou menu) quando houver um canal de notificações |

## 14. Arquitetura de pacotes v2, fase P1.0 (pesquisa 14 P1, 2026-10-15)

| Item | Estado | Critério / frente |
|---|---|---|
| RAT estendido em voo normal (relato do dono) | ✅ | as barras AC 1/2 estavam mortas (o relógio do FlightGear, as baterias e o AC ESS FEED não tinham produtor); os scripts por capítulo ATA do A320 os produzem; o RAT visto era a pose de repouso do modelo (estendido), agora ligada à exportação `hydraulic.rat.*` (`A320ElectricalTests`) |
| Estados anormais do grafo importado com outras causas em voo normal: FAC 1+2 FAULT e L+R ELEV FAULT (entradas do `fbw.nas`), BLEED 2 FAULT e PACK 1+2 FAULT (`pneumatics.nas`), o *latch* "out of trim" do PID de arfagem do FBW | 🔴 | A3 (capítulos 27 e 36). A3: produzir as entradas dos capítulos 27 e 36 (ou substituí-los em C#); `NoAbnormalLatchInNormalFlight` lista os *latches* normais com o motivo |
| Grafo importado parte da condição inicial do JSBSim a cada colocação: circuitos hidráulicos despressurizados (500 psi/s: BLUE LO PR por 3,5 s numa partida no ar) | 🟡 | P1.2 (condição inicial dos capítulos C#). A3: condição inicial de avião em funcionamento para os capítulos C# (ou um assentamento dos sistemas na colocação); o teste tolera 5 s |
| ADR por sondas perfeitas (`airdata.static_pressure_pa`, `total_pressure_pa` pelo mapa de propriedades) | ✅ | 2026-10-16 (A4): o grafo importado lê as pressões dos sensores (`pitot.capt|fo|stby.pressure_pa`, `static.*`); o aquecimento das sondas espera a frente C (§18) |
| Painéis do A320 sem clique: os botões ELEC/HYD/ADIRS existem como variáveis no estado normal | 🔴 | P1.3 (cabine interativa) |
| Controles da cabine do A320 ao contrário (relato do dono: rolar à direita movia o *sidestick* para a esquerda) | ✅ | o conversor tomava o eixo de um objeto-linha na ordem da lista de vértices; o simgear o ordena pelo maior x (`LineCollector`, FlightGear ≤ 2020.3): 210 nós da cabine invertidos (*sidesticks* em rolagem, manetes, freio de pé esquerdo, alavanca do trem, interruptores do painel superior, botões giratórios). `CockpitControlDirectionTests` |
| FLAPS, SPEED BRAKE e *tiller* da cabine parados | ✅ | entradas do mapa de propriedades (`/controls/flight/flaps`, `/controls/flight/speedbrake`, `/controls/gear/steering`, eixo de *tiller* separado); a posição ARMED do *speedbrake* (puxar a alavanca) ainda não aparece |
| Luz de pouso do A320 ilumina o lado da fuselagem à frente da raiz da asa (mancha superexposta) | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.4.** o feixe aponta para a frente (`ExteriorLightsAimWhereTheyShould`); a mancha é o espalhamento do feixe rasante à pele a 0,9 m do lado; frente de render (plano de sombra da lâmpada ou mapa de sombra local fino) |
| Luz IDG FAULT do grafo importado nunca acende na pane do IDG (testa a rotação depois do desacoplamento) | 🔴 | P1.2 (capítulo 24 em C#). A3: capítulo 24 em C# |
| APU (ATA 49) e energia externa (GPU no estande) sem produtor: o APU GEN e o EXT PWR do grafo nunca entram | 🔴 | P1.2. capítulo 49 em C# (partida, N, EGT, porta, sangria, consumo de combustível) e serviços de solo |
| Baterias do A320 em NaN depois de uma colocação no solo seguida de uma no ar (o caminho do jogo: prévia, depois voo) | ✅ | o `Reset` do grafo deixava a saída `percent` em 0 % com o `percent-calc` em 80 %; a lei de tensão diverge de 0 % assim que a bateria alimenta. As saídas de um bloco começam no valor declarado do bloco (`SystemGraph.Register`); `GroundThenAirPlacementKeepsTheBatteriesCharged`, `PlacementRobustnessTests` |
| A320 colocado no solo e depois aparado no ar (10 000 ft, 250 KCAS, 64 t) não converge ("no further progress", resíduo 0,86 m/s²); direto no ar converge | ✅ | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 1.5** (2026-10-16): fechado pelo reset bit a bit (1.6); solo → ar e direto convergem, α a 2e-6 rad um do outro, resíduo 3e-8 m/s² (`GroundThenAirPlacementKeepsTheBatteriesCharged`) |

## 15. Acoplamentos genéricos que os sistemas de estudo exigem do motor do WingSim (pesquisa 14 P1, 2026-10-15)

Os sistemas do A320 (e de qualquer avião de estudo) precisam destes recursos genéricos no WingSim. Nenhum deles é
específico de avião: os números vêm do pacote.

| Lacuna | Hoje | O que entra no WingSim | Referência |
|---|---|---|---|
| Sangria de ar do motor | `TurbofanComponent` não tem extração; JSBSim tem `BleedDemand` e `<bleed>` (`FGTurbine.h:89,118,207`) | vazão de sangria (kg/s) por porta (HP/IP), tirada do ciclo: N1/N2, EGT e consumo respondem | JSBSim `FGTurbine`; P1 §3; o ciclo que a consome é a [M1](14-specs/M1-turbofan-completo.md) §3.1 |
| Potência de eixo extraída | nenhuma | torque dos geradores e das bombas hidráulicas no eixo do N2 (W), dado pelo balanço elétrico e hidráulico | P1 §3; A3 §0 dec. 4; entra no balanço do eixo HP da [M1](14-specs/M1-turbofan-completo.md) |
| Momento de charneira e atuador hidráulico | superfícies seguem o comando com taxa fixa (scripts) | momento de charneira por superfície a partir das faixas aerodinâmicas; atuador com força = Δp × área, taxa limitada pela vazão, *blow-down*, modo amortecido | A3 §0 dec. 3 |
| RAT como turbina no escoamento | só a animação e a lógica do grafo importado | componente genérico: potência = f(q, área, Cp da hélice), rotação com regulador, arrasto no avião, saída para o hidráulico/gerador | P1 §3 |
| APU como turbina a gás | lógica importada; sem máquina | componente genérico de turbina de eixo com sangria e gerador (reusa a base do `TurboshaftComponent`) | A3 §1 |
| Bateria e cargas | barras do grafo importado (tensões lógicas) | bateria com estado de carga e resistência interna, cargas em W por barra, quedas de tensão | P1 §3 |
| Nós térmicos | TAT com r = 1 | pele pela temperatura de recuperação, combustível frio, freios e pneus | P1 §3; F1; C |

## 16. R-FIX: auditoria da migração Vulkan e defeitos de render do dono (2026-10-15)

Detalhes e medidas em `docs/research/12-monogame-backend.md` ("Luzes que piscam atrás de silhuetas", "Auditoria Vulkan
2026-10-15" e as seções seguintes).

| Item | Estado | Critério / medida |
|---|---|---|
| A1: conjunto de paridade contra o *build* da troca | ✅ | nenhuma diferença sem causa conhecida (nuvens, luzes do aeroporto depois do TAA, HUD); a comparação com o DesktopGL foi aposentada em 2026-10-16 |
| A2: cenas de estresse (morros do Rio, horizonte do mar, cabine perto do terreno e em nuvem, alvorada, nevoeiro, chuva, neve) | ✅ | tabela em research 12 (GL agora contra Vulkan agora); achados encaminhados aos itens 9 e 11; `terrain-pass`, `ghosts-cloud`, `ghosts-fog` na paridade |
| A3: convenções da API (profundidade, geometria, amostradores, formatos, semântica, *early-Z*, sincronização) | ✅ | tabela em research 12; achado: textura lida só por `Load` ficava sem *binding*, corrigido no fork (`monogame/issues/011`, 2026-10-16) |
| 1. Luzes piscando atrás de silhuetas e luzes distantes | ✅ | histórico de oclusão por lâmpada (`LampVisibility`): pior lâmpada 0,05 % (era até 125 %); `--check-lamps`, cena `lamps` |
| 1a. Lâmpadas ficam alguns quadros sobre o objeto que passa na frente delas com a câmera em movimento (relato do dono, 2026-10-16) | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.1.** causa: a visibilidade é a média fixa dos últimos 8 quadros (`LampVisibility.RingLength`, um ciclo do *jitter*), sem levar em conta o movimento; o "esmaecer em cerca de um pixel de deslocamento" do CODEMAP só vale com a câmera parada. A 60 fps, um objeto que cobre a lâmpada leva 8 quadros (~130 ms) para escondê-la por inteiro. Correção: descartar o histórico quando o movimento relativo entre a lâmpada e o que está na frente dela passa de ~1 px (vetores de movimento no texel da lâmpada contra o movimento da própria lâmpada), como a rejeição do histórico do TAA; critério: a lâmpada some no quadro em que fica coberta, com `--check-lamps` e a cena `lamps` sem piora |
| 1b. Granulado na cabine do A320 de dia (relato do dono, 2026-10-16) | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.11**: pontilhado na penumbra do sol pelas janelas, pior no Low; não converge no TAA |
| 1c. Sol atravessando encoberto e tempestade com o sol baixo; pista molhada "de metal" (relato do dono, 2026-10-16) | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.12** |
| 2. Orçamento de 12 luzes derruba as do logotipo | ✅ | *culling* por *tile* na GPU (`LocalLightGrid`, `LightCull.fx`, 2.5D): tabela de 40 luzes (22 lâmpadas + 16 holofotes + 2 rebatimentos, ranqueados à parte); deriva da cauda (fin) 0,021 → 0,227 (as luzes do logotipo voltaram), variação 1,0 %; noite +0,8–0,9 ms; cabine 15,8 → 15,5 ms (superfícies `interior` só com luzes de mapa de sombra); cena `local-lights` |
| 2a. Luz externa dentro da cabine só pelas luzes com mapa de sombra (as 2 que mais iluminam o avião) | 🟡 | as demais não entram pelas janelas; precisaria de visibilidade do casco por luz |
| 2b. Lâmpadas de outros aviões além de 22 por quadro | 🟡 | ficam de fora as de menor pontuação (as mais distantes); os sprites continuam |
| 3. Fantasma em bloco na frente de nevoeiro/nuvem | 🟡 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.6** (cena com o avião cruzando nevoeiro e nuvem). histórico de objeto em movimento rejeitado nos pixels de nuvem; não reproduzido nas cenas `ghosts-cloud`/`ghosts-fog` |
| 4. Bordas das nuvens em degraus e grão | ✅ | `tools/parity/cloudedges.py` (degraus, largura, grão, temporal, erro contra uma referência supersampled `--cloud-reference`); causas: o TAA segurava as nuvens com o peso de repouso (atraso), a decisão nuvem/fundo do movimento era de meia resolução (escada impressa pelo TAA), histórico bilinear, buracos reprojetados como horizonte, casamento de profundidade no centro do texel (pontos azuis na silhueta), caixa de recorte só à direita e abaixo. Cruzeiro: erro de borda 15,0 → 9,3, degraus −0,014 → −0,024, grão 0,56 → 0,49; aproximação: degraus −0,100 → −0,120, erro 7,4 → 6,9; parado: grão 0,72 → 0,68; fantasmas da nuvem 75 → 68; cintilação 46 → 44 ppm; nuvens +0,17–0,23 ms (research 12) |
| 4a. Buracos pequenos do deck cheios pela pré-filtragem da marcha em ¼ | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.2.** a pegada de ¼ desliga a erosão e amacia o contraste: a nuvem desenhada não é a da resolução cheia (sem fixar o nível de detalhe, a referência mostra buracos que o jogo enche; erro plano 7,8 no cruzeiro). Pede uma pré-filtragem que conserve a cobertura média |
| 4b. Grão da aproximação +0,01 e métrica de fantasmas sensível à nitidez | 🟡 | o cúbico do histórico nas bordas sobe o passa-alta da aproximação 0,664 → 0,674 (o erro plano contra a referência cai); `--check-ghosts` conta bordas nítidas da base como fantasma (o *upsample* cúbico na composição foi descartado por isso: 92–152) |
| 5. Ondas de luz e sombra no painel do A320 | 🟡 | causa provável removida: à noite os faróis de pouso iluminavam o painel através da antepara (no Ultra, com o mapa de sombra deles, a acne da sombra do casco no painel); agora a cabine só recebe luz local pelas janelas (itens 2 e 6). De dia, quatro ângulos de sol (`cockpitlook`) sem faixas; falta a gravação do dono para confirmar |
| 6. Telas apagadas refletem nuvens | ✅ | mapa da cabine (`CabinVisibility`): o IBL externo entra nas partes `interior` só pelas janelas; desvio padrão do reflexo de nuvens no PFD 0,011 → 0,0002; +0,4 ms na vista da cabine |
| 6a. Mapa da cabine visto de um ponto (o olho do piloto) e estático | 🟡 | paralaxe de ~1 m nas bordas das janelas; para-sol e portas animados não entram; a luz que entra é uma radiosidade de parede única (ρ 0,35) |
| 6b. Cabine de dia muito escura com a exposição medida pela tela toda | 🔴 reaberto 2026-10-16 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.16**: o dono, com a referência do MSFS ao entardecer, achou a cabine escura demais; o "aceito" de 2026-10-15 foi registrado sem a comparação física com fotos que o próprio item pedia. `cockpit-roll` 13:00: o painel quase preto, rótulos do FCU ainda legíveis (antes do item 6 o painel recebia o céu inteiro pelo teto). A direção física está certa; a magnitude não foi comparada com fotos de cabine de A320 de dia. Duas causas possíveis: o modelo de radiosidade de uma parede (ρ = 0,35) subestima a luz que entra, ou falta a adaptação local do olho (a exposição única é a de uma câmera, não a do piloto). Critério: luminância do painel na captura × fotos de referência com exposição conhecida; decidir com o dono |
| 7. Faróis de pouso na fuselagem e na carenagem | ✅ | os faróis do avião sem mapa de sombra no High iluminavam através da carenagem: mapa para eles do Medium para cima (768² no High), cobrindo o cone até o corte (até 75°), sem as partes `interior`; mancha na fuselagem 0,667 → 0,035 (faróis desligados: 0,037); +0,64 ms de mapas, +0,2–0,3 ms no pavimento; cena `landing-lights` |
| 7a. Faróis sem mapa no Low (sem *slots*) iluminam através da fuselagem | 🟡 | o Low não tem mapas de sombra locais |
| 8. Pontos coloridos no carpete da cabine | ✅ | quadrados 4×4 do codificador BC1 em cinzas escuros (5:6:5 tinge): candidato de cor única ótima por bloco; pixels tingidos no piso 27,7 % → 10,2 % (sem compressão 7,0 %); teste `BlockCompressionKeepsDarkGreysGrey` |
| 9. Linha do horizonte do mar na frente dos morros | ✅ | perspectiva aérea pela marcha do céu até a distância do ponto (11 fatias na textura do céu): sem degrau no mergulho do horizonte; `AerialPerspectiveTests`; terreno +0,06 ms |
| 10. Cortina hachurada ao lado de morros | ✅ | confiança do histórico do TAA: `hatch.py` 1,96 → 0,90–1,01 (SMAA 0,82); cena `terrain-pass`. Regressão corrigida depois: a confiança zerada no corte de câmera apagava as luzes da cidade vistas do alto (`night-colour` 2873 → 2429 K, código 7 → 5); agora o corte dá confiança cheia: 2870 K, código 7, 204 403 px (início 204 533) |
| 11. Sol nascente e mar (disco, glitter, aureola, refração pelo campo 4D) | 🟡 | refração traçada na coluna do tempo (Ciddor, Auer–Standish; horizonte 33,9′, 5° 9,85′, 45° 58,1″; de 10 km o horizonte aparente a −3,01°; inversão +0,1 K/m: 63,7′): sol, Lua e estrelas refratados, disco achatado (0,84 no horizonte), tabela refeita no *thread pool* depois da primeira (`RefractionCache`, `RefractionCacheTests`); cena `sunrise-sea`. O disco branco é físico com 38 km de visibilidade (5,6·10⁷ cd/m² a 1,5° contra o branco de 7,7·10³ na exposição da cena: satura nos três canais); o *glitter* segue Cox–Munk (estreito em calmaria, largo e texturizado com vento: `--wind 090/12`) |
| 11a. Cor do disco por borda (extinção diferencial entre os limbos) e escurecimento vermelho do sol tocando um horizonte com névoa marinha | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.3.** o disco usa a transmitância do centro |
| 11b. Bordas laranja nas ilhas do relato do dono | 🟡 | não reproduzidas na cena `sunrise-sea` (sem nuvens e com nuvens) |

## 17. R2.0: o fork do MonoGame com compute (pesquisa 14 R2, 2026-10-15)

Detalhes em `monogame/issues/001`–`008` e em research 12 ("R2.0"). As fases R2.1–R2.5 (BVH, efeitos, ReSTIR, *back-end*
de hardware) estão na especificação.

| Item | Estado | Critério / medida |
|---|---|---|
| Fork em `monogame/`: runtime, framework e processador de efeitos do fonte, terceiros fixados por commit, nada compilado no git | ✅ | framework compilado sem mudança = DLL do pacote (762 880 bytes); 142 shaders idênticos ao processador oficial (`tools/parity/mgfx_compare.py`) |
| Captura de quadros e *timestamps* como API pública, sem reflexão | ✅ | issues 003/004; `setup-zoom-737` sem *glitch* em 600 quadros; GPU do `bench-clear` 10,896 contra 10,86 ms |
| Compute, `Dispatch`/`DispatchIndirect`, barreiras gráfico ↔ compute, imagens de armazenamento | ✅ | issue 005; `ComputeRepro` (imagem, mip, indireto, 300 quadros em voo) e `--check-compute` (1 166 400 pixels bit a bit), camadas de validação e validação de sincronização sem mensagem |
| Buffers estruturados e envio assíncrono de 64 MB | ✅ | issue 006; por outra *thread*: nenhum quadro acima do limite de travada em 16 envios seguidos (mediana 16,3 ms, máx. 31,1 ms; antes 16,9/25,0 ms); na *thread* de render o mesmo envio faz um quadro de 60,9 ms |
| Perfis `cs_6_0`, `vs/ps/cs_6_5`, `RayQuery` registrado e recusado até a R2.4; MGFX 12 | ✅ | issues 007/008; `EffectCompilerTests` (11) |
| CI do Windows (runtime + solução + testes do fork) | ✅ 2026-10-16 | run #13 do `mgruntime` (push de 59fe749) verde em 7 min 32 s, com o job `solution` (Windows 2022 e Ubuntu 22.04); conferido pelo dono na aba Actions |
| Fila de transferência (cópias de buffers na *copy engine*) | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 6.1.** a cópia roda na fila gráfica entre os quadros: 16 envios seguidos de 64 MB alongaram quadros isolados a 31 ms (`Present` até 23,9 ms), sem passar do limite; critério: o mesmo teste com o intervalo máximo ≤ o de antes |
| Escrita (RW) em *pixel*/*vertex shader* | — | Extensão sem uso ainda: [R2](14-specs/R2-ray-tracing.md) §5 (entra com o efeito que precisar). erro de compilação hoje; precisa de `fragmentStoresAndAtomics`/`vertexPipelineStoresAndAtomics` no runtime (OIT, *splatting*) |
| Mesma textura amostrada e escrita no mesmo *dispatch* | — | Extensão sem uso ainda: [R2](14-specs/R2-ray-tracing.md) §5 (entra com o efeito que precisar). a imagem fica em `GENERAL` e o descritor amostrado espera `SHADER_READ_ONLY`; hoje dois passes alternados |
| `RWTexture3D`, *arrays*, `RWBuffer` tipado, contadores de UAV | — | Extensão sem uso ainda: [R2](14-specs/R2-ray-tracing.md) §5 (entra com o efeito que precisar). erro de compilação com a causa; entram quando um efeito precisar (volumes de nuvem em compute) |
| macOS (MoltenVK) | — | Extensão sem uso ainda: [R2](14-specs/R2-ray-tracing.md) §5 (entra com o efeito que precisar). job do CI desligado desde 2026-10-14 (decisão do dono); compute em MoltenVK não testado |
| Gramática TPG do MGFX regenerada pelo TinyPG | 🟡 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 6.3.** `ComputeShader` editado à mão na gramática e no código gerado, em sincronia; o TinyPG não foi rodado |
| Tempo de GPU das cenas de *dump* de quadros (`lamps`, `cumulus-still`) estável | 🔴 | **[FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 6.2.** a leitura de cada quadro deixa a GPU ociosa e o *clock* cai (708 MHz e 30 % de uso medidos na `lamps`, contra 1746 MHz nas outras cenas): a mesma cena deu 14,3 a 49,2 ms de GPU entre execuções, com todas as seções escalando juntas. Critério: o `compare.py` só compara o tempo de GPU medido no mesmo *clock* (registrado no log da cena), ou a cena fixa o *clock* antes de medir |
| Custo do `ComputeProbe` | — | 2,08 ms de GPU (três passes em RGBA32F na resolução cheia); só no `--check-compute`, nunca no jogo |

## 18. A4 integrada na fase 1 da A3: sensores e ADIRS (2026-10-16)

O trabalho da A4 pausado em 2026-10-14 entrou com a fase 1 da A3 (as leis do A320 só podem ler sensores, A3 §2.6),
revisado e completado. Medidas na [A4](14-specs/A4-sensores-e-instrumentos.md) (seção "Situação").

| Item | Estado | Critério / frente |
|---|---|---|
| Pitot-estático, palhetas de α, TAT, IRS *strapdown*, radioaltímetro, bússola, magnetômetro, receptores de rádio (componentes `sensor.*`) | ✅ | `tests/WingSim.Tests/Sensors/` contra a física (Poiseuille, Schuler, girocompasso), a CS 25.1323/1325, o RVSM, o PANS-OPS e o Anexo 10 |
| ADIRS do A320 (3 ADR, 3 IR, ISIS, consolidação, painel e alimentação) e do 737 (2 ADIRU, comparadores, ISFD) | ✅ | `A320AdirsTests`, `AirDataCalibrationTests`; limiares da votação e taxas ARINC [est] |
| Palavras do ADIRS seguravam, numa partida no ar, o que os scripts calcularam enquanto a colocação acomodava os sistemas (0 kt e −7 ft por um período do rótulo; ajuste do altímetro escolhido com a pressão velha) | ✅ | novo ciclo `AircraftScript.OnPlaced`, chamado depois que a colocação publica o estado de partida; `WordsCarryTheStartStateFromTheFirstStep` |
| IRU publicava n_z = 0 e taxas nulas no instante de uma colocação | ✅ | leitura em repouso pela verdade com os erros sistemáticos (`InertialUnitComponent.MeasureAtRest`) |
| Radioaltímetro lia o plano sob a antena em vez do relevo que sobe para dentro do feixe (crista ao lado: 264 m contra 204 m) | ✅ | lançamento de raio sobre o campo de alturas (`RadioAltimeterComponent.CastRay`): 209 m |
| Ruído dos sensores não se repetia depois de um reset (`Sensor.Reset` não voltava à semente) | ✅ | `SensorResetRepeatsItsNoise` |
| Partida em cruzeiro do A320 no jogo sem *trim* ("singular Jacobian"): o palpite padrão da manete (0,6) fica acima do CL, onde a FADEC já segura o limite CLB a FL350 | ✅ | `TrimSolver` move um controle sem efeito pela faixa antes de declarar o sistema singular; o RVSM de `PositionErrorWithinCertificationLimits` usa o palpite padrão; no jogo o cruzeiro fica estável sem mão (θ 2,09–2,11° em 45 s) |
| Radioaltímetro sobre água calma perde o retorno só além de 65–70° de inclinação (aceite da A4: 40°) | 🔴 | diagrama da antena de RA publicado (hoje gaussiano [est]) |
| `RadioAltimeterUsesTheDeterministicGround` (`GlobalWorld` com e sem tiles finos) | 🔴 | A4 |
| GNSS (RAIM, interferência, *spoofing*, hibridação), CIFP, emissores de cenário, erros de ADF, *bends* e lóbulos do ILS | 🔴 | A4 (linha 11 da ordem) |
| Gelo e água nas sondas, TAT em cristais de gelo, cadeia AF447 (`IcedPitotChainRevertsTheLaw`) | 🔴 | C, A3 fase 2, A5, A6 |
| Consumidores ainda na verdade: alerta de estol do A320 e do 737, *shaker*, HUD externo (`airdata.*`) | 🟡 | A3 fase 2 (alerta e proteções nos sensores), E4 (HUD) |
| Botões dos ajustes do altímetro e do painel ADIRS na cabine | 🔴 | P1.3 |

