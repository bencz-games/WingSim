# 14 — Especificações de engenharia das frentes

As frentes do plano da [pesquisa 13 §30](../13-requisitos-simulador-completo.md), no formato da §28 daquele
documento: entradas e saídas no barramento (SI), modelo e equações com referência, referenciais, dependências (grafo
de projetos do `CLAUDE.md`), resolução e frequência, fontes e licenças, limites de validade, aceite quantitativo,
testes, prioridade e custo, e os arquivos que mudam.
- Escritas a partir de 2026-10-14, em paralelo com a migração para Vulkan, sem compilar nada.
- A implementação segue uma frente por vez (pesquisa 13 §30.3); o estado de cada uma está na coluna "Estado".
- Régua de fidelidade (pesquisa 13 §0): realismo de estudo, física no nível do JSBSim, visual no nível do MSFS 2024,
  toda afirmação medida. O WingSim **não é um dispositivo de treinamento certificado**; os critérios de FFS nível D são
  a régua onde houver dado público (a [D](D-qtg.md) transcreve as tolerâncias).
- Desde 2026-10-14 o avião principal é o **A320** da família do FlightGear (IDG/legoboyvdlp, GPL-2.0; variantes
  A320-214 CFM, -232 IAE, A320neo -251N LEAP-1A, -271N PW1100G):
  - a física é a do WingSim (`flight_model.json` próprio, validado contra Airbus/EASA);
  - sistemas e cabine rodam no barramento e em scripts C#;
  - nada roda Nasal;
  - a arte GPL (SVG, fontes, texturas, sons) é reaproveitada com créditos;
  - ver pesquisa 13 §30.4.

## Índice

Estado: **implementada** (no `main`, com os testes de aceite), **em andamento** (frente aberta), **especificada**
(documento pronto, implementação não começou).

| Documento | Frente | Estado | Conteúdo |
|---|---|---|---|
| [A0-nucleo.md](A0-nucleo.md) | A0 | implementada; o reset bit a bit feito na FECHA item 1.6 (2026-10-16) | casos NASA TM-2015-218675 1–3 no kernel RK4/ECEF; auditoria de energia exata; convergência 240/480/960 Hz no toque e na frenagem; repetição bit a bit e fontes de não determinismo; geoide e J2 corrigidos |
| [A1-entrada-e-panes.md](A1-entrada-e-panes.md) | A1 | implementada; as pendências do próprio escopo estão na FECHA §3 | manetes, reversores e controles de partida por motor; contrato `failures.*`; panes nos blocos e componentes; agendador; cenários JSON; menu do instrutor |
| [A2-importador-sistemas-jsbsim.md](A2-importador-sistemas-jsbsim.md) | A2 | implementada; os defeitos da revisão fechados na FECHA §2 (2026-10-16) | importador de `<system>`/`<flight_control>` do JSBSim e regras de propriedade do FG; A320: 2 549/2 549 componentes e 713/717 regras, bit a bit com o JSBSim |
| [A3-a320-fbw-e-sistemas.md](A3-a320-fbw-e-sistemas.md) | A3 | **em andamento**: etapa 1 **feita** 2026-10-16 (b28d971: a A4 integrada e completada no que as leis precisam: ADIRS do A320 sobre os sensores, consolidação `TriplexMonitor`, radioaltímetros; contrato §2.6 entregue); a etapa 2 (leis normal, alternada, direta, reconfiguração, atuadores) vem depois da FECHA; a lei direta temporária ainda voa o pacote | leis do A320 (C*, proteções, alternada, direta, reconfiguração), ELAC/SEC/FAC, atuadores físicos, hidráulico/elétrico/pneumático/cabine |
| [P1-arquitetura-de-pacotes.md](P1-arquitetura-de-pacotes.md) | P1 | **P1.0 implementada** 2026-10-15 (d22ccb5: RAT, sentido dos controles, só A320 e 737, perfil de carga; a mancha do farol na fuselagem e o trim solo → ar estão na FECHA 4.4 e 1.5); P1.1–P1.5 especificadas | lógica de avião em C# por capítulo ATA sobre um *framework* físico de sistemas no SDK (o grafo JSON do FG sai do *runtime* do A320), variáveis tipadas, *cache* do assembly do pacote, cabine clicável com *tooltip*, pinturas, variantes, tempo de carga medido por fase, só A320 e 737 no repositório; correções do RAT e dos *sidesticks* |
| — | SETUP | implementada 2026-10-15 (a94f791) | plano de decolagem pelo tempo em vigor (manual, METAR, campo 4D) até a corrida; globo de seleção de aeroportos (OurAirports, pista em uso, vento, ponto de partida) |
| — | R-FIX | **implementada** 2026-10-15 (8c885d4; item 4 em 3a85ad7): itens 1, 2, 4, 6–11 e a auditoria A1–A3; os defeitos que ficaram abertos (1a, 3, 4a, 11a e os do NL) passaram para a [FECHA](FECHA-defeitos-das-frentes-concluidas.md) §4; o 5 espera a gravação do dono; 2a, 2b, 4b, 6a, 7a e 11b são limitações medidas no backlog 08 §16; a cabine de dia mais escura com a luz só pelas janelas, aceita pelo dono | auditoria da migração Vulkan e os defeitos de render do dono: luzes piscando, orçamento de luzes, fantasma nas nuvens, nuvens, painel, telas, faróis, carpete, horizonte, cortina perto de montanha, nascer do sol e refração pelo campo 4D |
| [FECHA-defeitos-das-frentes-concluidas.md](FECHA-defeitos-das-frentes-concluidas.md) | FECHA | **em andamento** 2026-10-16: §1, §2 e §3 feitos (1.4: THS de decolagem só pelo CG, validado pela rotação, com a força de manche do FCTM em aberto; 3.1 panes de trem, pneu, freio, combustível, EEC e reverso; 3.2 congelamentos, "salvar como cenário", menu Cenários, rajada e METAR; 3.3 conversor de roteiros do JSBSim); §4 e §6 com o agente de render, pela N1 e pela V1 (causas medidas na pesquisa 16; o remendo a26b264 foi desfeito no merge, a N1 reescreve as nuvens); 1.7 feito (a asa está certa: a flexão vista vem do fator de carga das manobras, a resposta de arfagem da 1.8); 1.8 🟡 2026-10-16 (o modelo corrigido: efeito solo da empenagem, CG vertical, THS ancorado no NTSB, modo solo, profundor do DATCOM, curvas de sustentação, momento do Fowler, aviso de estol, 1.1 refeita; abertos a rotação de 4,3°/s com 2/3 de *sidestick* na lei linear, sem curva publicada, e o nariz do NW985 a 129 kt contra 100–115, candidato o *downwash* do jato); ordem restante: §5 | defeitos abertos das frentes dadas como concluídas (FDM-A320, A0, A1, A2, FUEL, P1.0, E1, R-FIX, NL, R2.0), da revisão de todas as docs pedida pelo dono: decolagem pesada curta, dia quente, N1 de cruzeiro, THS por CONF, trim solo → ar, reset; colisão `engines.N.state`, *strings* e `int` do grafo, divisões por zero, custo do grafo; panes e instrutor pendentes da A1; atraso das luzes, buracos do deck, disco do sol, farol na fuselagem, janelas transparentes, fantasma no nevoeiro, base das nuvens, bloom, poça dupla, ALS; 60 fps na cabine sobre a cidade, orçamento da cabine, terreno ≤ 3 ms; fila de transferência e ferramentas |
| [N1-nuvens-e-meio-participante.md](N1-nuvens-e-meio-participante.md) | N1 | **em andamento** 2026-10-16: N1.1 implementada e fechada com medidas (transporte em colunas, cascatas, discos, uma marcha e um histórico, composição por pixel; céu espectral, meio e névoa por um campo difuso, terreno reaceso, ambiente pelo meio): piscar no céu 775 → 17 ppm, pista molhada/deck 0,48–0,54 (fotos 0,45–0,53), o véu lilás fora; critérios do líder atendidos 2026-10-16 (nuvens abaixo do `main` nas cinco cenas em A/B intercalado, cabine 1 310 ppm contra 1 498, céu parado 20–22 ppm, sombra da cabine sem pontilhado, St pelo LWC e transmissão azulada pela espessura: luz sob o encoberto 6 535 K contra 6 320–6 450 K medidos, deck da chuva 7 731 K nas fotos, nevoeiro pelas fotos); em aberto horizonte/deck na chuva (0,57, CIE 0,59, uma foto 0,98), a chuva ao nascer do sol a 9 000 K e o resíduo em movimento rápido a 2,5× o do `main` (era 25×; os *checks* abaixo do `main`); N1.2 depois do incremento de lâmpadas, *bloom* e TAA | nuvens, nevoeiro, chuva e fumaça reescritos (decisão do dono e da auditoria): transmitância do sol pela pilha de camadas em duas cascatas até 400 km, transporte em colunas (dois fluxos) para o espalhamento múltiplo e o ambiente, marcha única em compute com reconstrução única, composição por pixel na profundidade do pixel, nuvem até o horizonte, meio em *froxels*, perspectiva aérea em volume, ambiente e SH na GPU, disco do sol pela transmitância exata; o campo que a física lê fica |
| [V1-paridade-visual.md](V1-paridade-visual.md) | V1 | especificada 2026-10-16 (fase 0 da auditoria de render, [pesquisa 16](../16-auditoria-do-render.md)); §14 acrescentada 2026-10-17 (lista de fotorrealismo do dono: seis itens novos, o resto já feito ou especificado) | paridade visual com o MSFS 2024 aceita contra fotos reais: adaptação do olho e tom local, cabine iluminada (telas, luzes de cabine, transporte pré-computado, sombra própria), GI por sondas e reflexos (sonda do avião, SSR), chuva no para-brisa com física de gotas e limpadores, rastros e fumaça em volume, E5 e E8, raios, estradas 3D, detalhe perto do solo, sujeira e desgaste, esteira e *spray*, Z reverso e *culling* na GPU, *streaming* de texturas, *threads*, upscaler temporal, *motion blur* |
| [W6-relevo-e-cidade-em-alta-resolucao.md](W6-relevo-e-cidade-em-alta-resolucao.md) | W6 ★ | especificada 2026-10-16 (pedido do dono; só fontes livres) | relevo local de alta resolução misturado ao global (LiDAR de SP, MDT 0,5 m; RJ-25 do IBGE onde não há prédios nem mata), monólitos do Rio por modelo, altura real e forma do telhado de cada prédio pelo LiDAR (MDS − MDT), GHSL e Open Buildings 2.5D calibrando a estimativa fora de SP; física = render; os serviços Copernicus de atmosfera (CAMS → B6), mar (CMEMS → W4) e vegetação (NDVI/LAI → W5) |
| [A4-sensores-e-instrumentos.md](A4-sensores-e-instrumentos.md) | A4 | **em andamento**: pitot-estático, palhetas, TAT, IRS *strapdown* com alinhamento e ATT, radioaltímetro, bússola, magnetômetro, VOR/ILS/DME/ADF com linha de visada, ADR/IR/ISIS do A320 e do 737, latência ARINC **implementados** 2026-10-16 (fase 1 da A3; medidas no documento); GNSS, CIFP, emissores de cenário, gelo nas sondas e a cadeia AF447 pendentes | pitot-estático (erro de posição, linhas, dreno, bloqueio), ADIRU *strapdown* com alinhamento e ATT, radioaltímetro com feixe no DEM, bússola pendular, TAT, palhetas de α, ajuste QNH/QFE/STD e erro de frio, VOR/DME/ILS/NDB com linha de visada, GNSS com RAIM, interferência e *spoofing*, latência ARINC 429, ADR/IR/ISIS do A320; "simular, nunca emular" (ARINC 610) |
| [A5-piloto-automatico-a320.md](A5-piloto-automatico-a320.md) | A5 | especificada | FMGC: guiagem importada do FG, modos em C#, cadeia ADIRU → FMGC → lei normal, *rate group* de 60 Hz, FMA, fases 1 e 2 |
| [A6-avisos.md](A6-avisos.md) | A6 | especificada | GPWS/EGPWS modos 1–7 (envelopes como dados) e TAWS no nosso DEM, windshear reativo pelos sensores e preditivo pelo radar, configuração e sobrevelocidade, TCAS II v7.1, FWC/ECAM do A320 |
| [A7-gravador-replay-debrief.md](A7-gravador-replay-debrief.md) | A7 | especificada | *replay* por re-simulação das escritas externas, salvar/carregar estado (`IStateful`; reset = avião novo), FDR pelo 14 CFR 121 Ap. M, eventos de *debrief*, "salvar como cenário" |
| [A8-envelope-estendido-uprt.md](A8-envelope-estendido-uprt.md) | A8 | especificada | validade e política de extrapolação de toda tabela, indicador de envelope para o instrutor, α alto pelo NASA GTM, estol completo, *buffet* de Mach, *coffin corner*, *Mach tuck* |
| [A9-interacoes-propulsivas.md](A9-interacoes-propulsivas.md) | A9 | especificada | *jet blast* e esteira de hélice sobre objetos e tráfego, efluxo do reverso no leme, distorção de entrada, momento da linha de tração (emergente) |
| — (pesquisa 08 §12) | FDM-A320 | implementada | modelo de voo do A320-214 validado contra o AC da Airbus, os TCDS e o ICAO EEDB |
| [R2-ray-tracing.md](R2-ray-tracing.md) | R2 | **em andamento**: R2.0 **implementada** 2026-10-15 (91c2945, 6c661ad, 67d3115; `monogame/issues/001`–`008`): o fork inteiro do MonoGame em `monogame/` (runtime, framework e processador de efeitos do fonte), captura e *timestamps* como API, compute, imagens e buffers de armazenamento, perfis `cs_6_0`/`*_6_5`, `--check-compute`; os defeitos abertos (fila de transferência, tempo de GPU das cenas de *dump*, gramática TPG, CI do Windows não executado) estão na FECHA §6; as extensões que nenhum efeito usa ainda (RW fora do compute, `RWTexture3D`, macOS) entram com as fases R2.1+; R2.1–R2.5 especificadas | uma camada `TraceRay` com *back-end* de software (BVH comprimido em compute, roda na GTX 1050 Ti) e de hardware (`RayQuery`, RTX); extensões do fork (compute, UAV, buffers estruturados, estruturas de aceleração); níveis Off/Software/Hardware/Ultra; sombra e AO da cabine primeiro; ReSTIR DI; referência *path traced* |
| [S1-estrutura-a320.md](S1-estrutura-a320.md) | S1 | implementada (com a FDM-A320) | dados da asa flexível do A320 para o `StructureBeamComponent` e testes |
| [S2-estrutura-dinamica.md](S2-estrutura-dinamica.md) | S2 | especificada; trabalho pausado salvo no branch `worktree-agent-a9384fa24ee9e6306` (9b44e9e + WIP ce41f1b, 11407cf, 2026-10-16) | torção/flexão → α local (reversão de aileron, divergência), modos da fuselagem, fator de carga por estação, cargas por estação, LAF do A320, *flutter* como limite VD/MD |
| — | FUEL | implementada 2026-10-14 | combustível por tanque, folha de carga por pacote, desequilíbrio lateral, script do sistema do A320 |
| [F1-combustivel-fisico.md](F1-combustivel-fisico.md) | F1 | especificada | densidade × temperatura e medição por volume, *cold soak*, *sloshing* (modelos de Abramson), superfície livre e bombas descobertas, água no combustível |
| [B1-campo-4d.md](B1-campo-4d.md) | B1 | **implementada** 2026-10-14 (§9; correção do geoide feita na A0) | campo 4D (GFS 0,25° / ECMWF), decodificador GRIB2 próprio, coluna no avião com gradientes, METAR e TAF, modo sem rede, validação IGRA |
| [B1.1-pendencias-do-campo-4d.md](B1.1-pendencias-do-campo-4d.md) | B1.1 ★ | especificada 2026-10-15 | CLP do campo sobre o relevo real filtrado (inovação do METAR sem o erro de orografia), nuvens do GFS por nível (`TCDC`/`CLMR`/`ICMR`; Sundqvist no ECMWF) com cobertura variável na região e na GPU, visibilidade e precipitação longe das estações, evolução no tempo, tempo discreto METAR → TAF e estações do plano de voo, CAT por índices de Ellrod/frontogênese/Ri convertidos em EDR no estilo do GTG com manchas, SIGMETs e PIREPs da AWC como observação, página "Weather (instructor)" no menu de pausa |
| [W4-superficie-da-pista-e-do-mar.md](W4-superficie-da-pista-e-do-mar.md) | W4 ★ | especificada 2026-10-15 | estado da pista por terço (lâmina d'água de Gallaway, neve, gelo, temperatura do pavimento, borracha; RWYCC como saída da RCAM), aquaplanagem pela sustentação hidrodinâmica da pegada (V_p e desaceleração da roda emergentes), arrasto do contaminante (AMC 25.1591), borracha revertida, temperatura e pressão do pneu, *shimmy* do nariz, solo mole de Bekker–Wong, mar com marulho do WAVEWATCH III e *fetch*, água que não sustenta rodas e amerissagem (US1549), distância de pouso na chegada (SAFO 15009) |
| [W5-obstaculos-vegetacao-e-sinalizacao.md](W5-obstaculos-vegetacao-e-sinalizacao.md) | W5 ★ | especificada 2026-10-15 | obstáculos fora dos aeroportos do OSM e do FAA DOF (torres, mastros, chaminés, linhas de transmissão como catenárias, aerogeradores) com pintura e luzes da tabela 6-1 do Anexo 14 e física (`IObstacleProvider`: mastros, prédios, fios que rompem, copas como meio poroso); vegetação 3D com altura do ETH Global Canopy Height sobre o chão nu (FABDEM no lugar do DSM, medido antes), arquétipos Weber–Penn do Blender, instâncias e impostores octaédricos, vento e estação, (h, λ) da copa para o z₀ e o d da B2; placas de saída, pista livre, decolagem de interseção, posição e distância remanescente, brilho a) com RVR < 800 m; biruta com rajadas e sombra do mobiliário |
| [E7-fisiologia-do-piloto.md](E7-fisiologia-do-piloto.md) | E7 ★ | especificada 2026-10-15 | hipóxia por fisiologia (gás alveolar, lavagem pulmonar, curva de Severinghaus, compartimento cerebral) com o TUC emergente calibrado no FAA AC 61-107B; máscaras e regulador como estado do tripulante (colocação em 5 s, § 91.211); efeitos de G pela coluna hidrostática e barorreflexo (*greyout*, *blackout*, G-LOC com e sem aviso); visão e incapacitação no posto do jogador; névoa de despressurização e fumaça na cabine; página do instrutor |
| [E8-optica-atmosferica.md](E8-optica-atmosferica.md) | E8 ★ | especificada 2026-10-15 | refração terrestre pelo traçador da R-FIX item 11 (terreno, mar e luzes distantes deslocados, horizonte do terreno = do céu, dutos e *looming*), miragens pela camada superficial, cintilação por Cₙ² sobre pista quente e na exaustão, glória e arco de nuvem por tabela de Mie, arco-íris de Airy na chuva, halos por cristal (22°, 46°, parélios, arco circum-horizontal, pilares) |
| [M1-turbofan-completo.md](M1-turbofan-completo.md) | M1 ★ | especificada 2026-10-15 | modelo de ciclo 0-D por componentes em tempo real (mapas genéricos da NASA escalados ao ponto de projeto, balanço de potência dos eixos) no lugar do "deck"; FADEC por vazão de combustível com limitadores e Wf/P3; sangria e potência de eixo emergentes; partida com torque do *starter*, moinho e reacendimento por física; *surge* e estol travado (Moore–Greitzer); óleo, vibração, margem de EGT com a idade (C-MAPSS), ingestão (33.76–33.78, cinzas), fogo de zona com concentração de agente (AC 20-100) |
| [A10-aerodinamica-fina.md](A10-aerodinamica-fina.md) | A10 ★ | especificada 2026-10-15 | Reynolds por faixa e por corpo (μ de Sutherland, atrito de Prandtl–Schlichting relativo a um Re de referência declarado pelo pacote; C_L,max(Re) de Abbott & von Doenhoff e Rudolph), vórtice do *chine* da nacele e origem do estol no recorte do *slat* (NASA CR-4746), validação independente da subida de arrasto (M 0,70–0,84) e do arrasto do trem |
| [B6-aerossois-e-fenomenos-eletricos.md](B6-aerossois-e-fenomenos-eletricos.md) | B6 ★ | especificada 2026-10-15 | aerossóis por espécie do NOAA GEFS-Aerosols (3D a 0,5°, aberto, verificado) com óptica do OPAC e crescimento higroscópico; céu, sol e visibilidade por espécie e por camada; DU/SA/DS/SS/FU/HZ/VA do METAR; cinzas vulcânicas por SIGMET/VAAC e pluma sintética (efeitos na M1 e na A4); raio no avião por exposição calibrada na frota (NASA RP-1008), P-static nos rádios, fogo de santelmo |
| [B7-frentes-e-mesoescala.md](B7-frentes-e-mesoescala.md) | B7 ★ | especificada 2026-10-15 | frentes objetivas no campo (TFP de Renard & Clarke, máscara de Hewson), frentes analisadas do WPC (*Coded Surface Bulletin*, aberto), zona frontal afinada em 3D com a superfície inclinada (correção de submalha `ISubgridPerturbation` na cache, hidrostática), jato de baixos níveis, NCFR e sequência de nuvens da quente, posição corrigida pelas passagens nos METARs, frente sintética no editor e no instrutor |
| [B2-superficie-camada-limite-termicas.md](B2-superficie-camada-limite-termicas.md) | B2 | especificada | balanço de energia por classe do WorldCover (força-restauração), CLP diurna e noturna, térmicas de Allen ligadas aos Cu, nevoeiro de radiação, brisas, z₀ do mapa |
| [B3-escoamento-sobre-relevo.md](B3-escoamento-sobre-relevo.md) | B3 | especificada | ondas de montanha lineares 3D por FFT e matriz de Scorer, *ridge lift*, regimes não lineares e rotor, canalização, abrigo, esteira de prédios (critérios do NLR), lenticulares |
| [B4-conveccao-e-radar.md](B4-conveccao-e-radar.md) | B4 | especificada | CAPE/CIN, células com ciclo de vida compartilhadas por física, render e radar, microburst e frente de rajada da célula, granizo, raios, radar de bordo (Z–R, atenuação, eco de solo, Doppler) |
| [B5-vento-no-aviao-e-esteira.md](B5-vento-no-aviao-e-esteira.md) | B5 | especificada | amostragem por ponto, campo de von Kármán (Dryden desligado com ele), Wagner/Küssner por faixa, esteira de vórtices (Burnham–Hallock, P2P, RECAT) |
| [C-gelo.md](C-gelo.md) | C | especificada | condições dos Ap. C/O e Part 33 Ap. D, acréscimo (Langmuir–Blodgett, Messinger), efeito por faixa, sondas, *rollback* por cristais, carburador, anti-gelo com custo, geada e *holdover*, chuva forte, rugosidade, lama |
| [D-qtg.md](D-qtg.md) | D | especificada | `QtgHarness` com a numeração e as tolerâncias transcritas da EASA CS-FSTD(A) Issue 2, atraso de transporte pela captura, roteiro de proveniência dos dados, *replay* de manobras, modelo de piloto, dados que temos e os que faltam |
| [E1-conversao-modelo-cockpit.md](E1-conversao-modelo-cockpit.md) | E1 | fase 1 implementada; fase 2 especificada (§11); as janelas transparentes vistas de fora e o orçamento de GPU da cabine estão na FECHA (4.5, 5.2) | AC3D + XML do FG → glTF por partes, `animations.json`, `cockpit.json`, orçamentos, rig de asa flexível; fase 2: LODs da cabine, casca escura de cabine, vidro com Fresnel (janelas transparentes vistas de fora) |
| [E2-audio.md](E2-audio.md) | E2 | **fase 1 implementada** 2026-10-16 (`WingSim.Audio`, saída pelo FAudio do *fork*, A320 e 737 com o modelo genérico; EPNL dos dois contra o TCDS a ±3, marcha lenta no solo contra a ACRP 11-02, cabine em cruzeiro contra o publicado); defeitos de integração corrigidos 2026-10-16: queda ao abrir o dispositivo no ALSA e SDL2 sem PipeWire/PulseAudio (`monogame/issues/010`; `--check-audio-device` em PipeWire, PulseAudio e ALSA, 0 *underruns* em 3 min), volume de escuta (cabine em cruzeiro a −20 LUFS) com o piso da ventilação dos aviônicos, zoom e órbita (sem Doppler da câmera, 1/r até o tamanho da fonte, *crossfade* do filtro); avisos da FWC, GPWS e APU esperam a A6 e a P1.1; **da própria frente, em aberto:** descorrelação por turbulência dos dois caminhos do solo (o vale do efeito de solo fundo demais a 1 km), atenuação lateral (SAE AIR 5662), saída 5.1/HRTF, ouvinte na cabine, cabine do A320 na aproximação (58 dB(A): falta o ar-condicionado, ATA 21 com a P1.1) (backlog 08 §1) | mixer próprio, propagação física (ISO 9613-1, Doppler, atraso, solo por onda esférica), fontes da simulação, importador do som do FG, EPNL |
| [E3-displays.md](E3-displays.md) | E3 | especificada | telas de vidro: divisão Engine/Sdk/pacote, `ICanvas2D`, SVG retido, widgets compartilhados, composição emissiva física |
| [E4-hud-externo.md](E4-hud-externo.md) | E4 | especificada | HUD da câmera externa: *layout* em dados, padrão gerado do avião, *scripts*, faixas pelos limites |
| [E5-aurora-e-ceu-em-altitude.md](E5-aurora-e-ceu-em-altitude.md) | E5 | especificada | aurora em três linhas no oval geomagnético com Kp/OVATION da NOAA (com modo offline), fotometria em rayleighs; céu com o perfil US-1976 validado contra o libRadtran até 100 km |
| [E6-estimulos-ao-piloto.md](E6-estimulos-ao-piloto.md) | E6 | especificada | *washout* clássico e plataforma, *cue* vestibular na câmera, *G-seat*, *buffet* e vibração físicos, *control loading*, atraso de transporte por canal |
| [R1-rotorcraft-tiltrotor-evtol.md](R1-rotorcraft-tiltrotor-evtol.md) | R1 | especificada | helicóptero (elementos de pá, Pitt–Peters, batimento, VRS, autorrotação, efeito solo, transmissão, AFCS/ADS-33, esquis), tiltrotor (XV-15), eVTOL (motores elétricos, bateria, alocação, transição), helipontos, modelos livres candidatos |
| [T1-trafego-ia-e-veiculos-de-solo.md](T1-trafego-ia-e-veiculos-de-solo.md) | T1 | especificada | IA de massa pontual com troca para o FDM perto do usuário, grafo de táxi, tráfego real ao vivo plugável (provedores e termos), render com orçamento (1,0 ms / 150 *draws* para 100 aviões), veículos de solo e *turnaround*, *pushback* físico |
| [T2-ats-controle-de-trafego.md](T2-ats-controle-de-trafego.md) | T2 | especificada | ATIS do METAR, autorização, solo, torre, APP, ACC; regras e fraseologia ICAO/FAA/DECEA (pt e en); rádios com linha de visada; TTS offline |

Sem especificação própria (ficam nas pesquisas): os itens visuais da [pesquisa 11](../11-msfs-visual-parity.md)
(vegetação, glória e arco-íris, luzes de obstáculo, SSR) e o pacote de aviação geral (`ga-trainer`, pesquisa 13 §8.1).
Dependências principais:
- A4 é pré-requisito da A3, da A5 e da A6 (o contrato está em A3 §2.6 e A1 §3.2);
- A7 se apoia em A0 §5 e A1 §4.2; a D usa a A7 para o *replay* de ensaios;
- B1 → B2–B4 e C; B2 → B4 (z_i, w*, fontes) e B5 (campos espaciais);
- C depois da A2/A3 (anti-gelo) e da B1; T2 depois da T1; R1 por fases próprias.

## Ordem de execução (combinada com o dono em 2026-10-15)

Um agente por vez, pela restrição térmica da máquina do dono (`CLAUDE.md`, "Machine load"). O dono pode reordenar a
qualquer momento. As frentes pausadas com trabalho salvo nos seus *worktrees* voltam na sua vez.

| # | Frente | Conteúdo |
|---|---|---|
| 1 | R-FIX (**feita** 2026-10-15; os defeitos que ficaram abertos estão na FECHA §4) | auditoria da migração Vulkan e os 11 defeitos de render relatados pelo dono (luzes piscando, orçamento de luzes, fantasma nas nuvens, degraus e granulado das nuvens, painel, telas, faróis, carpete, horizonte, cortina perto de montanha, nascer do sol e refração pelo campo 4D) |
| 2 | [R2](R2-ray-tracing.md).0 (**feita** 2026-10-15; os defeitos que ficaram abertos estão na FECHA §6) | fork completo do MonoGame em `monogame/` (fonte versionado), compute/UAV/buffers estruturados; **revisão cuidadosa, com leitura integral dos arquivos tocados** |
| 3a | [A3](A3-a320-fbw-e-sistemas.md) etapa 1 (**feita** 2026-10-16, b28d971) | os sensores da [A4](A4-sensores-e-instrumentos.md) que as leis consomem (3 ADIRU com votação, radioaltímetro), sobre o trabalho pausado da A4 |
| 3b | [FECHA](FECHA-defeitos-das-frentes-concluidas.md) (**em andamento**: §1, §2 e §3 feitos, 1.8 🟡 com dois critérios registrados; §4 e §6 com o agente de render) | defeitos abertos das frentes dadas como concluídas (decidido com o dono em 2026-10-16: antes da etapa 2 da A3, porque os ganhos da lei normal são projetados sobre este modelo de voo) |
| 3b′ | [P1](P1-arquitetura-de-pacotes.md).5 adiantada (dono, 2026-10-16: o modelo do A320 leva 14,9 s para carregar) | *cache* em disco das texturas já comprimidas com os *mips* (a decodificação PNG/JPEG, os *mips* e a compressão BC na CPU a cada carga são 9–14 s de CPU), *cache* de *pipelines* do Vulkan persistido, *cache* do assembly dos *scripts* (P1 dec. 5); aceite da P1 dec. 10: carga quente < 3 s, fria < 8 s, perfil por fase no log; primeira vaga de agente que abrir |
| 3c | [A3](A3-a320-fbw-e-sistemas.md) etapa 2 | lei normal do A320 (C*, *auto-trim*, *flare*, proteções), depois alternada, direta e reconfiguração |
| 4 | [P1](P1-arquitetura-de-pacotes.md).1–P1.2 | *cache* de scripts, variáveis tipadas, *framework* de sistemas no SDK; capítulos 24/29/36/49 do A320 em C# |
| 5 | P1.3 | cabine clicável com *tooltip* e borda no controle sob o mouse (alavanca do trem, botões, manetes) |
| 6 | P1.4 | pinturas e variantes (a P1.5, *caches* e tempo de carga, foi adiantada para a linha 3b′) |
| 7 | [E3](E3-displays.md) | telas de vidro: PFD, ND, ECAM, MCDU e os instrumentos de reserva |
| 8 | [E4](E4-hud-externo.md) | HUD simplificado da câmera externa |
| 8b | [N1](N1-nuvens-e-meio-participante.md) e [V1](V1-paridade-visual.md) (especificadas 2026-10-16; a fase 0 da auditoria de render, [pesquisa 16](../16-auditoria-do-render.md), está entregue; N1.1 implementada e fechada com medidas, com os critérios do líder atendidos; horizonte/deck na chuva e a chuva ao nascer do sol em aberto na FECHA 4.12 e 4.14) | nuvens e meio reescritos (N1.1, N1.2), cabine iluminada, desempenho, TAA e lâmpadas, para-brisa, reflexos e GI, óptica e céu (E5, E8), raios, mundo, *culling* e *streaming*: a ordem da V1 §11, que fecha a FECHA §4–§6 no caminho |
| 9 | [E2](E2-audio.md) (**fase 1 feita** 2026-10-16; o que falta da própria frente está na linha do índice e no backlog 08 §1) | som da aeronave |
| 10 | [B5](B5-vento-no-aviao-e-esteira.md) → [B1.1](B1.1-pendencias-do-campo-4d.md)★ → [B2](B2-superficie-camada-limite-termicas.md) → [B3](B3-escoamento-sobre-relevo.md) → [B4](B4-conveccao-e-radar.md) → [C](C-gelo.md), com [B7](B7-frentes-e-mesoescala.md)★, [B6](B6-aerossois-e-fenomenos-eletricos.md)★, [W4](W4-superficie-da-pista-e-do-mar.md)★, [M1](M1-turbofan-completo.md)★, [A10](A10-aerodinamica-fina.md)★ intercaladas | vento por faixa e esteira; pendências do campo 4D (antes da B2, que parte da CLP sobre o relevo real; a parte de render espera a R-FIX e a R2.0); térmicas e camada limite; ondas de montanha; convecção e radar; gelo. ★ = especificações novas (B1.1, W4, M1, A10, B7 e B6; W5, E7 e E8 na linha 12b; todas escritas), do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15): pendências do campo 4D, frentes e mesoescala, aerossóis e fenômenos elétricos, superfície da pista e do mar, turbofan completo, aerodinâmica fina |
| 11 | [A4](A4-sensores-e-instrumentos.md), [A5](A5-piloto-automatico-a320.md), [A6](A6-avisos.md), [S2](S2-estrutura-dinamica.md) | o resto da A4 (GNSS, CIFP, emissores; os sensores e o ADIRS entraram com a A3), piloto automático, avisos, estrutura dinâmica (pausada com trabalho salvo) |
| 12 | R2.1–R2.5 | BVH, primeiros efeitos de RT, ReSTIR, *back-end* de hardware |
| 12b | [W5](W5-obstaculos-vegetacao-e-sinalizacao.md)★, [E7](E7-fisiologia-do-piloto.md)★, [E8](E8-optica-atmosferica.md)★ | obstáculos, vegetação e sinalização; fisiologia do piloto; óptica atmosférica (pesquisa 13 §33) |
| 13 | [T1](T1-trafego-ia-e-veiculos-de-solo.md), [T2](T2-ats-controle-de-trafego.md), [R1](R1-rotorcraft-tiltrotor-evtol.md), [F1](F1-combustivel-fisico.md), [A7](A7-gravador-replay-debrief.md)–[A9](A9-interacoes-propulsivas.md), [D](D-qtg.md), [E5](E5-aurora-e-ceu-em-altitude.md), [E6](E6-estimulos-ao-piloto.md) | tráfego e ATC, asas rotativas, combustível físico, gravador, envelope estendido, interações propulsivas, QTG, céu em altitude, estímulos ao piloto |

## Grafo de projetos: arestas novas propostas

| Projeto novo | Depende de | Usado por | Frente |
|---|---|---|---|
| `WingSim.Systems` | `Core`, `Sdk` | `Simulation` | A2 |
| `WingSim.Audio` | `Core`, `Sdk`, `Systems`, `Packages` | `Engine` | E2 |

Cada uma entra na mesma *commit* que atualiza `ArchitectureTests`, o `docs/CODEMAP.md` e os READMEs.
Nada abaixo do `Engine` passa a referenciar MonoGame.

## Dados do 737 MAX (arquivados)

Levantados para a antiga A3 (trims do 737 MAX) antes da decisão pelo A320. Ficam aqui porque:
- o pacote `b737-max8` continua no repositório;
- servem de ordem de grandeza para a roda de trim do A320 (reserva mecânica).

**MCAS pós-2020** (FAA, *Summary of the FAA's Review of the Boeing 737 MAX*, 18/11/2020, §6.1, p. 22-29):
- taxa do estabilizador 0,27°/s (a mesma do *speed trim* com flaps baixados);
- comando máximo 2,5° de estabilizador em Mach baixo, menor em Mach alto;
- ativação exige a transição de AoA baixo → alto, com flaps recolhidos e voo manual;
- **uma ativação por evento** de AoA alto;
- não rearma pelo trim elétrico do piloto (a espera de 5 s foi eliminada);
- os comandos nariz para baixo somados não passam de um valor da tabela por evento;
- AoA: monitor de palhetas com limiar de 5,5°. Acima disso "por um tempo especificado", MCAS e *speed trim*
  desligados pelo resto do voo (SPEED TRIM FAIL, MASTER CAUTION, FLT CONT);
- seleção do valor do meio entre os dois AoA e a saída anterior (MVS), inicializada em 0;
- com um AoA "detectado falho", opera com o outro;
- limite máximo de comando:
  - desliga MCAS e STS se o estabilizador se afastar do valor da primeira ativação além de um limite que preserva a
    manobra só com a coluna;
  - a referência rearma após 1 min de AP ou 5 min de voo manual abaixo do limiar;
- monitor cruzado de trim entre FCCs (1 s acumulado);
- AOA DISAGREE no PFD: > 10° por > 10 s contínuos, sempre habilitado, mantido abaixo de 400 ft;
- AD da FAA 2020-24-02 (85 FR 74560): software do FCC, AFM, software do MDS, roteamento dos fios do trim, teste do
  sistema de AoA, voo de prontidão.

**Estabilizador do 737 NG/MAX** (EAIB, relatório interino do ET302, mar/2020, tabela 16, a partir do Boeing
D251A122):
- 0 unidade ≈ +4,0° (mecânico −0,71 u = 4,71°; neutro 0° = 4,00 u; limite elétrico ANU 14,00 u = −10°; mecânico
  ANU 16,40 u = −12,40°);
- limite elétrico AND com flaps recolhidos 3,85 u e com flaps baixados −0,45 u;
- o FCC move o estabilizador 3× mais rápido com flaps baixados.
- **Discrepância no pacote:** `FlightControls.cs:36-38` usa 0 u = +4,2° e 17,1°/17 u. O relatório dá 1°/u com
  4,0° em 0 u. Corrigir quando o pacote do 737 for revisado.

**Roda de trim manual:** ~15 voltas por unidade (EAIB, §1.16). Forças medidas no FCTR da Boeing (EAIB §1.16.2,
p. 81):

| Condição | Força |
|---|---|
| solo, 0 kt | 9,3 lbf |
| 12 000 ft, 250 kt, trimado | 15 lbf |
| 12 000 ft, 340 kt, trimado | 21 lbf |
| 15 000 ft, 340 kt, −1,5 u de desequilíbrio | 30–40 lbf (impossível com uma mão) |

Avaliação qualitativa no CAE nível D a 10 000 ft (tabelas 18–19):
- 2,5 u a 220 kt "mal se move";
- 250 e 300 kt "não se move";
- 4,5 u a 220 kt "move com alguma dificuldade".

Força do ET302 na coluna: 90–180 lbf.

**Sistemas do 737 NG/MAX** (`b737.org.uk`, material derivado do FCOM, para ordem de grandeza):
- hidráulico 3 000 psi (mín. 2 800, máx. 3 500); EDP 37 gpm (NG), EMDP 6 gpm, *standby* 3 gpm;
- reservatórios A 5,7 gal, B 8,2 gal;
- bateria principal 24 V Ni-Cd (36 Ah no texto do site, verificar para o NG/MAX), 30 min; com a auxiliar, 60 min;
- APU 131-9B 90 kVA até 31 000 ft, 66 kVA até 41 000 ft;
- programação de pressurização Δp 7,45/7,80/8,35 psi (≤ FL280, ≤ FL370, acima), cabine 8 000 ft;
- buzina de altitude de cabine a 10 000 ft; máscaras a 14 000 ft;
- alívio 8,95 psi (NG/MAX), −1,0 psi negativo.
