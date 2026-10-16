# Roteiro

## Feito

- Núcleo double/WGS-84, corpo rígido 6-DOF em ECEF rotativo (RK4, J2, Coriolis), atmosfera US-1976 + QNH/ISA±ΔT, vento em camadas.
- Pipeline Blender reproduzível (737 MAX 8: 67 peças animáveis, rig de asa com 23 bones, PBR, glTF).
- Pacotes de aeronave: barramento de variáveis, scripts C# compilados (Roslyn), animações declarativas.
- Sistemas em dados (pesquisa 14 A2): `WingSim.Systems` executa os `<system>` do JSBSim e as regras de propriedade do
  FlightGear importados por `tools/fgimport`; a lógica de sistemas do A320 do FG (2 549 componentes, 713 regras) está
  em `data/aircraft/a320-214/systems`, bit a bit com o JSBSim; o que o Nasal fazia está listado para a reescrita em C#.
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
- R-FIX (2026-10-15, em andamento): lâmpadas e luzes do aeroporto com histórico de oclusão por lâmpada (não piscam mais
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
  verifica o caminho no jogo e `monogame/runtime/repro/ComputeRepro` cada extensão, limpos nas camadas de validação.
- Sensores e ADIRS (pesquisa 14 A4, integrada na fase 1 da A3, 2026-10-16): o FDM mede com as suas sondas de pitot e
  tomadas estáticas (erro de posição, linhas, dreno, entupimentos), palhetas de α, sondas de TAT, unidades inerciais
  *strapdown* (deriva, Schuler, alinhamento por girocompasso, ATT), radioaltímetros (feixe sobre o relevo), bússola,
  magnetômetro e receptores VOR/ILS/DME/ADF com linha de visada sobre o DSM; a aviônica é dos pacotes: três ADR e três
  IR do A320 com a consolidação das leis (mediana, rejeição, desacordo; o caso XL888T reproduzido), o painel ADIRS e a
  bateria de reserva, o ISIS; dois ADIRU, comparadores e o ISFD do 737; palavras na taxa dos rótulos ARINC 429.
  Resíduo do erro de posição dentro da CS 25.1323/1325, ASE de 21 ft em RVSM, erro de frio da ICAO, 0 B por passo.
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

1. **Luz:** luzes de pista (borda, eixo, ALS, PAPI) no mesmo `FrameLights`; sombra projetada dos faróis
   de pouso/táxi (hoje um plano de sombra por luz).
2. **Nuvens volumétricas:** raymarching com ruído Perlin-Worley 3D e mapa de clima 2D. Perfis por tipo
   (Cu, Sc, St, As, Ns, Cb), cirrus como camada 2D. Iluminação com a tabela do céu, reprojeção temporal
   e ¼ da resolução. O mesmo mapa alimenta a física (turbulência, correntes, visibilidade).
3. **Clima:** TAF como linha do tempo, GRIB, gelo na estrutura, virga, raios em Cb, distorção térmica da exaustão, sombra do CSM no meio volumétrico.
4. **Estrutura flexível real** (`structure.beam`): viga modal alimentada pelas cargas das faixas,
   substituindo o `WingFlexPlaceholder`.
5. **Terreno e aeroportos** — ver [WORLD_DATA.md](WORLD_DATA.md). Relevo global feito (W1, §6): Copernicus
   GLO-30/90 + ETOPO 2022 + EGM2008, `tools/worldgen`, streaming, CDLOD, física = render. Faltam
   aeroportos reais (W3), sombra do relevo e o orçamento de GPU. Imagem Sentinel-2, uso do solo WorldCover, água
   com ondas e luzes noturnas (W2, §8) por regiões assadas; falta a cobertura global dos níveis grossos. Cidades
   em 3D do OSM (CITY, §9): Rio e São Paulo assados; falta assar sob demanda e baixar o custo do pior caso.
6. **Cockpit:** PFD/ND/EICAS como texturas renderizadas (render targets), MCP/autopiloto, FMC básico,
   sistemas (hidráulico A/B, elétrico, pneumático, combustível com crossfeed).
7. **Input:** perfis por joystick/yoke/pedais e force feedback (bindings, curvas e o editor já existem: menu Configurações → Controles).
8. **Áudio:** motores por N1/N2 com Doppler, vento, trem de pouso, toque no solo e avisos (GPWS, stall).
