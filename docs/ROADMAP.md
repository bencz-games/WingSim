# Roteiro

## Feito

- Nuvens N1.1 (2026-10-16): luz debaixo das nuvens por transporte em colunas (um ambiente para a cena, o IBL e o SH,
  névoa acesa pela luz debaixo do deck), cascatas de transmitância do sol por camada em qualquer elevação, disco do sol
  e Lua pela transmitância exata, uma marcha por *texel* através de todas as camadas com um histórico e a composição na
  profundidade de cada pixel: o laranja do encoberto com o sol baixo e o disco pelo Cb saíram. Fecho: céu claro
  espectral (15 comprimentos de onda), névoa e meio iluminados pela média do céu e do chão, terreno com a perspectiva
  aérea reacesa e Rayleigh, o meio visto pela transmitância das nuvens e o ambiente do IBL através dele: piscar no céu
  775 → 17 ppm, pista molhada/deck 0,48–0,54 (fotos 0,45–0,53), sem o véu lilás na chuva ao nascer do sol (FECHA
  4.12–4.15). Critérios do líder: nuvens ≤ `main` nas quatro cenas de custo (marcha de 1 em 8, marcha extra só quando
  precisa, passos longe pela metade), cabine sobre Cu 1 305 ppm (`main` 1 498), sombra do sol na cabine sem pontilhado
  (FECHA 4.11), St pelo LWC (o encoberto passa 15 % da luz) com a transmissão das nuvens azulada pela espessura (luz sob o
  encoberto 6 535 K, como a medida publicada), nevoeiro mais claro olhando para cima, como nas fotos.
- Núcleo double/WGS-84, corpo rígido 6-DOF em ECEF rotativo (RK4, J2, Coriolis), atmosfera US-1976 + QNH/ISA±ΔT, vento em camadas.
- Pipeline Blender reproduzível (737 MAX 8: 67 peças animáveis, rig de asa com 23 bones, PBR, glTF).
- Pacotes de aeronave: barramento de variáveis, scripts C# compilados (Roslyn), animações declarativas.
- Sistemas em dados (pesquisa 14 A2): `WingSim.Systems` executa os `<system>` do JSBSim e as regras de propriedade do
  FlightGear importados por `tools/fgimport`; a lógica de sistemas do A320 do FG (2 549 componentes, 713 regras) está
  em `data/aircraft/a320-214/systems`, bit a bit com o JSBSim; o que o Nasal fazia está listado para a reescrita em C#.
  FECHA §2 (2026-10-16): um produtor por variável (`engines.N.state` do grafo renomeado), propriedades *string* como
  enumerações e nós `int`/`bool` convertidos como no SimGear, CG e massas do grafo vindos do modelo de massa (nenhuma
  saída não finita), avaliação por eventos (0,9 ms por segundo simulado, era 4,8).
- Reset bit a bit (FECHA 1.6, 2026-10-16): recolocar o 737 ou o A320 repete um avião novo bit a bit
  (`FlightComponent.Reset`, `FlightDynamicsModel.Reset`, `OnReset` dos scripts); o A320 colocado no solo e depois
  no ar apara como direto no ar (1.5).
- FECHA §3 (2026-10-16): as panes que faltavam da A1 no componente que as sofre (trava de cima do trem, pneu
  estourado, freio perdido, vazamento e bomba de combustível, EEC travado, reverso destravado), os congelamentos do
  instrutor (posição, altitude, combustível), "salvar como cenário" com reprodução bit a bit, o menu Cenários
  (`--scenario`), rajada e METAR como ações de cenário e o conversor de roteiros do JSBSim (`fgimport script`).
  THS de decolagem do A320 só pelo CG (1.4), validado pela rotação em todas as CONF, CG e massas.
- A320 FECHA 1.7 (2026-10-16): asa flexível medida em manobra, turbulência e amortecimento, e a pose do modelo igual à
  viga; a flexão "exagerada" em voo vem do fator de carga (a resposta de arfagem da 1.8), não da asa.
- A320 FECHA 1.8 (2026-10-16, 🟡): a rotação corrigida no modelo, termo a termo com fonte: *downwash* da empenagem
  no efeito solo (ESDU 72023), CG vertical de classe II, THS de decolagem só por CG ancorado no NTSB CHI01FA104, modo
  solo da lei temporária, profundor do DATCOM, curvas de sustentação do hipersustentador (CL de corrida 0,67, VS1g a
  ±0,7 %), momento do Fowler derivado, aviso de estol a 5,6–8,0 %, `performance.json` refeito. 2/3 de *sidestick*:
  4,3°/s (antes 5,2–6,8; FCTM 3); CS 25.107(e) 4,0–4,2°/s; NW985 129 kt (antes 150; alvo 100–115).
- A320 FECHA §1 (2026-10-16): arrasto de perfil próprio de flaps e slats e tração de decolagem em altitude da FADEC:
  os 8 pontos dos gráficos de decolagem do AC e a calculadora a ±5 % (antes ±13 %); CFM56-5B4 com o N1 do motor (TOGA
  89,2 %, cruzeiro FL350 84,0 %, CL 90,1 %, antes 100 / 88,8 / 98,9 %).
- Modelo e cabine do A320 (pesquisa 14 E1, fase 1): conversor reproduzível do FlightGear (`tools/blender/fgconvert`) →
  glTF em partes (célula com asa flexível, motores CFM56/V2500/LEAP-1A/PW1100G, cabine de comando), `animations.json`
  nas variáveis do barramento, `cockpit.json` (598 controles com volumes de seleção, 314 anunciadores por light ID);
  runtime com partes, variantes, lotes por material, compressão BC e lâmpadas da cabine.
- Modelo de voo do A320-214 (pesquisa 14 FDM-A320 e S1): aerodinâmica por faixas calibrada por VS1g de cada CONF,
  CFM56-5B4/3 (TCDS E.003, ICAO EEDB, detentes CL/FLX/MCT/TOGA), trem calibrado nas folgas e cargas do AC da Airbus,
  asa flexível com 1ª flexão de 2,05 Hz, `performance.json` com FLEX e V1/VR/V2; validado contra o AC (decolagem,
  pouso), garantias de *specific range*, MIL-F-8785C e CS-25 (matriz no backlog 08 §12). Comandos de voo em lei
  direta temporária até a A3 (FBW) e sem autothrust até a A5.
- Menus: configuração do voo (aeronave e carga, aeroporto e partida num globo com todos os aeroportos do OurAirports,
  pistas em escala, pista em uso pelo vento, frequências e relevo em volta do aeroporto, data/hora/estação, clima completo em
  `WeatherScenario`), carregamento sem travar, menu de pausa, configurações persistentes (gráficos, controles
  com editor de bindings e eixos, unidades, interface); UI própria em SDF, sem alocação por quadro.
- Modelo de voo por componentes: aerodinâmica por faixas (Mach, flaps Fowler, slats, spoilers, downwash,
  efeito solo, Schrenk), corpos com Munk, turbofan (N1/N2, lapse, TSFC, reversor), trem óleo-pneumático com
  atrito de pneu, freios e direção, colisões de airframe (tail strike, nacele, ponta de asa, crash).
- Validação contra o 737 MAX 8: equilíbrio no solo, decolagem, cruzeiro FL350 M0,78, estol limpo e flaps 30.
- Propulsão a hélice: hélice por elementos de pá/momento (validada na NACA TR-640) com governador, beta/reverso,
  embandeiramento, P-factor, torque e esteira sobre as faixas; turboélice T56 (ciclo Brayton calibrado, TIT, partida,
  NTS); motor a pistão R-4360. Pacotes P-3C Orion e E-2D Hawkeye validados contra dados publicados (arquivados com o
  KC-135R e o E-3A na *tag* `aircraft-archive-2026-10-15`: o `main` tem só o A320-214 e o 737 MAX 8, pesquisa 14 P1 dec. 11; o T56 e a
  hélice 54H60 continuam validados no banco de testes, `tests/WingSim.Tests/Fixtures/Propulsion`).
- Render: log-depth, PBR, skinning, sombras do sol em cascata com penumbra física (PCSS), IBL do céu
  (SH L2 + GGX pré-filtrado), GTAO, pista ICAO, céu por espalhamento físico (Rayleigh/Mie/ozônio),
  posição solar real, crepúsculo, estrelas, perspectiva aérea, adaptação de exposição.
- Anti-aliasing: TAA em HDR (jitter Halton, vetores de movimento do avião com bones, clipping de
  variância, nitidez adaptativa) como padrão, SMAA 1x e FXAA como alternativas, render scale 0,5–2.
- R-FIX (2026-10-15; os defeitos que ficaram abertos estão na FECHA §4): lâmpadas e luzes do aeroporto com histórico de oclusão por lâmpada (não piscam mais
  atrás de silhuetas), confiança do histórico do TAA (sem cortina hachurada ao lado de morros), auditoria da migração
  Vulkan (research 12; um corte de câmera dá confiança cheia, e as luzes da cidade vistas do alto voltaram ao brilho de
  antes), luzes locais com *culling* por *tile* na GPU (todas as lâmpadas do avião acesas, sem orçamento
  de 12; a cabine só recebe luz externa pelas janelas), faróis do avião com mapa de sombra do Medium para cima (o farol
  de pouso não ilumina mais a fuselagem através da carenagem), a cabine de comando com a luz do ambiente externo só pelas
  janelas (mapa da cabine: as telas apagadas não refletem mais as nuvens), compressão BC1 sem matiz nos cinzas escuros,
  perspectiva aérea pela marcha do céu até a distância do ponto (sem linha do horizonte do mar nos morros), refração dos
  astros traçada na coluna do tempo (sol achatado no horizonte, horizonte abaixo da horizontal em altitude; a tabela é
  refeita fora da *thread* de render), bordas das nuvens sem degraus nem atraso no movimento e com menos grão (medidas
  contra uma referência supersampled, `tools/parity/cloudedges.py`).
- R2.0 (2026-10-15, base do ray tracing, pesquisa 14 R2): o fork do MonoGame inteiro em `monogame/`, do fonte
  versionado (runtime nativo, `MonoGame.Framework` e o processador de efeitos do MGCB; nada compilado no git), com um
  documento por mudança em `monogame/issues`. A captura de quadros e os *timestamps* de GPU viraram API do fork (sem
  reflexão). Compute no command buffer do quadro (`Dispatch`, `DispatchIndirect`, barreiras gráfico ↔ compute), imagens
  de armazenamento (`RWTexture2D`), buffers estruturados com envio de 64 MB por outra *thread* sem travar o quadro, perfis
  `cs_6_0` e `vs/ps/cs_6_5` (`RayQuery`) e o MGFX 12. Os 142 shaders do jogo saem idênticos; `--check-compute`
  verifica o caminho no jogo e `monogame/runtime/repro/ComputeRepro` cada extensão, limpos nas camadas de validação. Os defeitos que ficaram abertos estão na FECHA §6.
- Sensores e ADIRS (pesquisa 14 A4, integrada na fase 1 da A3, 2026-10-16): o FDM mede com as suas sondas de pitot e
  tomadas estáticas (erro de posição, linhas, dreno, entupimentos), palhetas de α, sondas de TAT, unidades inerciais
  *strapdown* (deriva, Schuler, alinhamento por girocompasso, ATT), radioaltímetros (feixe sobre o relevo), bússola,
  magnetômetro e receptores VOR/ILS/DME/ADF com linha de visada sobre o DSM; a aviônica é dos pacotes: três ADR e três
  IR do A320 com a consolidação das leis (mediana, rejeição, desacordo; o caso XL888T reproduzido), o painel ADIRS e a
  bateria de reserva, o ISIS; dois ADIRU, comparadores e o ISFD do 737; palavras na taxa dos rótulos ARINC 429.
  Resíduo do erro de posição dentro da CS 25.1323/1325, ASE de 21 ft em RVSM, erro de frio da ICAO, 0 B por passo.
- Som (pesquisa 14 E2, 2026-10-16): `WingSim.Audio` sem MonoGame (mixer próprio sem alocação, 0,3 ms por bloco de
  10 ms com 128 vozes; modelo de som e cena 0,065 ms por quadro no A320) e a saída pelo FAudio do *fork*. Fontes físicas
  dirigidas pelo barramento: motores por N1/N2 (tom e banda larga do fan, *buzzsaw*, jato com efeito de voo, compressor
  e núcleo, partida, reverso), ruído aerodinâmico por q̄ e configuração, rolagem, emendas, toque, pneus, freios, chuva,
  granizo, vento, avisos; tempo retardado, Doppler exato, ISO 9613-1, solo por onda esférica e parede dupla da
  fuselagem. A320 e 737 com o mesmo modelo genérico, os sons do FlightGear importados por `fgimport sounds`. Medido: EPNL
  dos três pontos de certificação dos dois aviões a ±3 EPNdB do TCDS, marcha lenta no solo a 1,7 dB da medida em pista
  (ACRP 11-02), cabine em cruzeiro 75,9/76,7 dB(A) contra 74–80 publicados; capturas *offline* do jogo (partida, decolagem,
  pouso) em `--audio-capture`.
- Luzes externas do pacote (`lights.json`): navegação, beacons, strobes, pouso, turnoff, táxi, logo e asa
  com intensidades e distribuições da FAR 25, sprites HDR, iluminação local da pista e da fuselagem;
  noite sem lua física (luminescência atmosférica, adaptação escotópica, Purkinje por pixel).
- Clima: um único estado para física e render (`WeatherScenario` → `WeatherSnapshot`), com transições suaves.
  - METAR real do aviationweather.gov, com decodificador próprio, interpolação entre estações e ventos em
    altitude.
  - Umidade como causa de base de Cu (LCL), névoa seca e nevoeiro; visibilidade e RVR coerentes com a física
    (Koschmieder/Allard).
  - Meio volumétrico: nevoeiro, chuva, colunas sob Cb, raios crepusculares e feixe dos faróis.
  - Chuva e neve com rastros, chuva no para-brisa, neve no solo e céu encoberto no IBL.
  - Todos os gêneros de nuvem; trilhas de Schmidt–Appleman; fumaça de pneu e de partida.

## Próximas fases

A ordem combinada com o dono e o estado de cada frente estão no índice da
[pesquisa 14](research/14-specs/README.md) ("Ordem de execução"); este resumo a segue (revisão de 2026-10-16: a lista
antiga trazia como futuras coisas já feitas: nuvens volumétricas, TAF, viga da asa flexível, aeroportos reais).

1. **A3 etapa 1** (em andamento): os sensores que as leis do A320 consomem (3 ADIRU com votação, radioaltímetro), sobre
   o trabalho pausado da A4.
2. **FECHA:** os defeitos abertos das frentes dadas como concluídas
   ([especificação](research/14-specs/FECHA-defeitos-das-frentes-concluidas.md)): decolagem pesada e dia quente do
   A320, N1 de cruzeiro, THS por CONF, trim solo → ar, reset bit a bit; colisão `engines.N.state`, *strings* e custo do
   grafo de sistemas; panes e instrutor pendentes da A1 (feitos, §3); atraso das luzes, nuvens, sol, farol, janelas; 60 fps na cabine
   sobre a cidade; fila de transferência do fork.
3. **A3 etapa 2:** lei normal (C*, *auto-trim*, *flare*, proteções), depois alternada, direta e reconfiguração.
4. **P1.1–P1.5:** *cache* de scripts e variáveis tipadas; sistemas do A320 por capítulo ATA com balanço físico
   (hidráulico, elétrico, pneumático, APU); cabine clicável com *tooltip* e borda; pinturas e variantes; tempo de carga.
5. **Telas e HUD:** E3 (PFD, ND, ECAM, MCDU, reserva) e E4 (HUD da câmera externa).
6. **V1** e **N1** (especificadas 2026-10-16, a fase 0 da auditoria de render na pesquisa 16): nuvens e meio reescritos, cabine iluminada, desempenho, para-brisa, reflexos, óptica e céu, raios, mundo; ordem na V1 §11.
7. **Áudio:** os avisos da FWC do A320 (CRC, *C-chord*, RETARD, *callouts*) e o GPWS com a A6; APU e ar-condicionado com a
   P1.1 (backlog 08 §1).
8. **Tempo e superfície:** B5 → B1.1 → B2 → B3 → B4 → C, com B7, B6, W4, M1 e A10 intercaladas.
9. **Aviônica:** o resto da A4, A5 (piloto automático e FMGC), A6 (avisos), S2 (estrutura dinâmica, trabalho salvo).
10. **R2.1–R2.5** (ray tracing), depois W5, E7, E8, e por fim T1, T2, R1, F1, A7–A9, D, E5 e E6.

Sem frente própria ainda: perfis de entrada por joystick, *yoke* e pedais (backlog 08 §1; o editor de *bindings*,
curvas e eixos já existe), *force feedback* (E6), sombra do relevo e orçamento de GPU do terreno (W1; o orçamento está
na FECHA 5.3), cobertura global da imagem nos níveis grossos e cidades assadas sob demanda (W2, CITY).
