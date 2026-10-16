# FECHA — defeitos abertos das frentes dadas como concluídas (2026-10-16)

Em 2026-10-16 o dono leu o backlog 08 e viu "muitos pontinhos vermelhos" em frentes que eu tinha dado como concluídas.
Pediu também uma revisão de **todas** as docs. Havia 55 🔴 e 63 🟡 abertos no backlog 08, mais pendências nas próprias
especificações (A0, A1, A2), na pesquisa 11 e no WORLD_DATA.
A revisão separou três coisas:
- **defeitos do escopo de uma frente concluída** (esta especificação): ficam aqui, com causa e critério;
- **trabalho de outra frente** (A3, A5, E3, P1.x, W4, W5…): foi para a especificação dessa frente, no §7;
- **linhas desatualizadas**: corrigidas na mesma revisão.

Regra a partir daqui (registrada com o dono): uma frente só é "implementada" sem nenhum defeito aberto do próprio
escopo; defeito achado na integração é corrigido antes do *merge*; o que é de outra frente vai para a especificação dela.

Ordem combinada com o dono: A3 etapa 1 (ADIRU) → **FECHA** → A3 etapa 2 (leis). Os grupos 1 e 2 vêm primeiro, porque
os ganhos da lei normal são projetados sobre este modelo de voo e estes sistemas.

## 1. Modelo de voo do A320 (FDM-A320, P1.0, A0)

| # | Defeito (fonte) | Causa conhecida | Aceite |
|---|---|---|---|
| 1.1 | Decolagens pesadas ao nível do mar 12 % curtas: 78 t ISA −12,6 %, 74 t ISA+15 −12,1 % contra os gráficos do AC (backlog 08 §12) | arrasto de perfil dos *flaps* por CONF não calibrado | ΔCD0 por CONF calibrado contra o gradiente de 2º segmento publicado; os 8 pontos de `FieldLengthMatchesTheAirbusTakeoffChart` a ±5 % (hoje ±13 %); `CalculatorMatchesTheAirbusCharts` idem |
| 1.2 | Dia quente fraco: ×1,043 contra ×1,089 do AC (`HotDayLengthensTheRunAtTheSameThrust`) | dependência de σ da corrida (velocidades verdadeiras, tração com o Mach) | ±2 % do fator do AC |
| 1.3 | N1 de cruzeiro 88,8 % contra ≈ 83–85 % (JSBSim FG 83,2 %); N1 de CLB alto em altitude | falta a tabela de N1 corrigido por Mach e altitude do CFM56-5B na FADEC | N1 de cruzeiro FL350 M0,78 64 t entre 83 e 85 %; *specific range* continua a ±5 % da garantia |
| 1.4 | THS de decolagem depende da CONF (CONF 3 pede 1,7° mais *nose down* que 1+F; a 35 % MAC chega a 3,6° DN, perto do batente); o A320 real usa uma tabela só por CG | momento de arfagem dos *flaps* e *downwash* na empenagem por CONF | THS do *trim solver* por CONF a ±0,3° entre si e da tabela do FCOM PER-TOF |
| 1.5 | A320 colocado no solo e depois aparado no ar (10 000 ft, 250 KCAS, 64 t) não converge ("no further progress", resíduo 0,86 m/s²); direto no ar converge (backlog 08 §14) | estado que a colocação no solo deixa (já era assim antes da P1.0) | a sequência solo → ar converge como a direta (resíduo ≤ o da direta); teste do caminho do jogo (prévia, depois voo) |
| 1.6 | Um reset não é um avião novo: 0,003 m e < 0,001 kt depois de um minuto estacionado (A0, backlog 08 §10) | estados de atraso das superfícies, modos da asa flexível, filtros do acoplamento de vento, reconstrução do `MassModel` e atuadores dos scripts sem `OnReset` (só o `EngineFire.cs` do 737 o implementa) | `ReplacingTheAircraftReproducesAFreshFlight` bit a bit |

## 2. Sistemas importados e combustível (A2, FUEL)

| # | Defeito | Causa | Aceite |
|---|---|---|---|
| 2.1 | O grafo importado do A320 sobrescreve `engines.N.state`: o *switch* `/systems/ignition/state-1` de `a320-ignition.json` tem `engines.1.state` como saída, a mesma variável que o `TurbofanComponent` registra (conferido no código em 2026-10-16) | o mapa de nomes traduz `/engines/engine[n]/state` do FG para a variável do WingSim | o importador recusa (ou renomeia) toda saída do grafo que colide com uma variável de componente; teste que percorre o grafo do A320 e não acha colisão; os scripts voltam a poder ler `engines.N.state` |
| 2.2 | Propriedades *string* e tipos `int`/`bool` do FG: 4 regras do FMGC comparam modos com *strings* e não são importadas; uma escrita num nó `int` do FG trunca e no barramento não | o barramento só tem `double` | as 4 regras importadas com uma codificação de enumeração declarada no `interface.json`; a escrita num nó declarado `int` trunca como no FG (teste contra o comportamento do simgear) |
| 2.3 | Divisões por zero no grafo do A320 (`fdm.inertia.zfwcg_*` = Σm·x/Σm com Σm = 0; `fmgc.internal.kts_to_mach_factor` com IAS 0) dão +∞ | `inertia/empty-weight-lbs` e os *pointmass* do grafo não são alimentados | o grafo recebe massa e posições do `MassModel`; nenhuma saída não finita em solo, parado e em voo (teste que varre o grafo) |
| 2.4 | Custo do grafo de sistemas: ≈ 4,8 ms de CPU por segundo simulado no A320 (167 000 blocos/s, 30 ns cada), contra < 1 ms da especificação A2 | interpretação bloco a bloco | ≤ 1 ms de CPU por segundo simulado, medido no mesmo cenário, sem alocação; resultado bit a bit igual ao interpretado |

## 3. Instrutor e panes: pendências da própria A1

| # | Pendência (A1, "Situação") | Aceite |
|---|---|---|
| 3.1 | Panes de trem, pneu, freio e combustível (A1 §3.3), EEC travado e reverso destravado | cada pane do catálogo `failures.json` tem efeito físico pelo componente (não por fora) e um teste com a referência da A1 §3.3 |
| 3.2 | Congelamentos do instrutor (`sim.freeze.*`), "salvar como cenário", menu Cenários, ações de clima (rajada, METAR) nos cenários | pelo menu, com captura `--ui-screenshot`; o cenário salvo e recarregado reproduz o voo bit a bit (mesma semente) |
| 3.3 | Conversor de roteiros do JSBSim para cenários | o roteiro do corte em V1 do JSBSim convertido dá o mesmo resultado do cenário escrito à mão |

*Surge* e ingestão (também listados na A1) são da [M1](M1-turbofan-completo.md) §3.

## 4. Render (R-FIX, E1 fase 1, P1.0, NL)

| # | Defeito | Causa | Aceite |
|---|---|---|---|
| 4.1 | Luzes ficam até 8 quadros sobre o objeto que passa na frente delas com a câmera em movimento (relato do dono, 2026-10-16; R-FIX 1a) | visibilidade = média fixa dos últimos 8 quadros (`LampVisibility.RingLength`), sem rejeição por movimento | a lâmpada some no quadro em que fica coberta (teste com um objeto passando na frente); `--check-lamps` e a cena `lamps` sem piora |
| 4.2 | Buracos pequenos do deck preenchidos pela pré-filtragem da marcha em ¼ (R-FIX 4a) | a pegada de ¼ desliga a erosão e amacia o contraste | erro plano contra a referência *supersampled* de cruzeiro abaixo de 7,8, sem piorar degraus e grão (`cloudedges.py`) |
| 4.3 | Cor do disco do sol por borda e escurecimento vermelho com névoa marinha no horizonte (R-FIX 11a) | o disco usa a transmitância do centro | transmitância por limbo; diferença de cor entre as bordas do disco a 0,5° de altura dentro da extinção diferencial calculada na coluna |
| 4.4 | Farol de pouso do A320 com mancha superexposta no lado da fuselagem, à frente da raiz da asa (backlog 08 §14) | espalhamento do feixe rasante à pele, a 0,9 m do lado | luminância da mancha na cena `landing-lights` no nível do resto da fuselagem iluminada pelo mesmo farol (sem estouro); o feixe continua apontado como em `ExteriorLightsAimWhereTheyShould` |
| 4.5 | Janelas transparentes vistas de fora (relato do dono, 2026-10-14; E1 §11) | a cabine some além de 25 m (`cameraWithin`), interior da fuselagem de face única, vidro com 88 % de transmissão | capturas a 30/60/150/500 m sem janela transparente, ≤ 0,1 ms de GPU a mais |
| 4.6 | Fantasma em bloco de um avião passando na frente de nevoeiro ou nuvem (R-FIX 3, não reproduzido) | histórico de objeto em movimento nos pixels de nuvem | cena nova com o avião cruzando um fundo de nevoeiro e de nuvem (o `--check-ghosts` atual roda em céu limpo) e métrica de fantasma ≤ a do céu limpo |
| 4.7 | Base dos Cu clara demais: base/céu 0,99 contra 0,62–0,88 da foto de Corfidi (pesquisa 12, varredura (b)) | ambiente da base | base/céu dentro da faixa da foto, sem piorar o contraste no cruzeiro (1,59 × 1,55 da foto) |
| 4.8 | Bloom de 4 % forma uma "bola" com lâmpadas muito próximas (backlog 08 §4, NL (a)) | o *kernel* do bloom | raio saturado da luz de navegação a 9 m ≤ 15 px na câmera, bloom 1/θ²–1/θ³ |
| 4.9 | A poça dos faróis entra duas vezes no especular: luz `GroundBounce` e camada do IBL (NL (c)) | dupla contagem | uma só contribuição; energia refletida pela poça igual à da luz sozinha (teste de energia) |
| 4.10 | Barras de ALS na cabeceira deslocada de SBGR 10L apontadas para o avião alinhado (39,8 lux a 15–46 m), e o degrau noturno de 0,12 valendo também no crepúsculo (NL (g)) | dados da W3 | ALS desligado para decolagem na mesma cabeceira, ou degrau ≤ 4 % à noite VMC (FAA/ICAO, degraus 1–3); ≤ 10 lux no avião |
| 4.11 | Granulado na cabine do A320 de dia: pontilhado na transição de luz do sol pelas janelas (glareshield, placa de cima, montantes; relato do dono com prints, 2026-10-16), visível com a câmera parada | reproduzido (cena `--position -23.43,-46.47,8500,122 --time 14:05 --camera cockpit --head -30,-18,1`): **pior no Low** (sem AO e sem o descarte antecipado da cabine) que no Medium, então não é o descarte antecipado; o ruído da penumbra do sol pela janela (sombra ou mapa da cabine) não converge no TAA | energia de alta frequência no recorte do glareshield, câmera parada, no nível de uma referência *supersampled* (`--render-scale 4 --aa off`), em todos os presets; e sem pontilhado com a câmera da cabine em movimento |
| 4.12 | Sol atravessando o encoberto e a tempestade com o sol baixo: com OVC012 às 06:15 (sol a 9°) a cena fica alaranjada e o avião muito claro; com BKN030CB e +SHRA o disco do sol aparece através da nuvem e a pista molhada reflete o sol como metal (relato do dono com prints, 2026-10-16) | **diagnosticado 2026-10-16** (SBRJ, preset Rain, Ns OVC008 800–9 000 ft, sol a 2,3°; `--lighting debug-visibility` e `debug-environment`, capturas em `data/cache/owner-reports/2026-10-16-clouds/`): a luz **direta** está certa (a visibilidade do sol sob o deck é ≈ 0); o termo de **ambiente** (IBL) pinta o pavimento molhado e o avião de laranja forte. O ambiente debaixo do encoberto é o de um céu de nascer do sol, não o da base escura do deck. Suspeita principal: a iluminação das próprias nuvens (o que entra no IBL e na composição do céu) deixa o sol rasante atravessar a camada: a 2–4° o caminho ao sol cruza dezenas de km de nuvem, e o mapa de sombra (início `max(sol.y, 0,1)`) e a amostra de longo alcance de 3 km não cobrem; a mesma causa explicaria o disco do sol visível no Cb e os Cu iluminados sob o OVC050 da 4.13 (d). Relatos do dono: prévia em SBGR 06:15 Overcast, SBRJ 05:39 Rain ("uma grande faixa amarela") | debaixo de um encoberto (profundidade óptica do deck ≫ 1) a irradiância direta no chão e no avião ≤ a transmitância de Beer pela camada, o disco do sol invisível, a cor do ambiente a do céu encoberto (≈ 6 500 K, CIE) e não a do sol baixo; a pista molhada reflete o céu cinza; medido em cenas novas `overcast-lowsun` e `storm-lowsun` (06:15) na paridade |
| 4.13 | Nuvens com tempo real em SBRJ (vídeo do dono, 2026-10-16 03:09, prévia do menu em órbita, GFS + METAR `SBRJ 160600Z 19007KT 7000 -TSRA SCT012 FEW030CB OVC050 24/24`, 09:39 local; quadros em `data/cache/owner-reports/2026-10-16-clouds/`): (a) manchas escuras em blocos e em degraus no horizonte, sobre a cidade e o mar, seguindo o contorno dos prédios e do morro (1, 6, 13 s); (b) degraus horizontais na borda do deck perto do horizonte (17 s); (c) arcos concêntricos no encoberto acima (6 s), como as cascas da marcha corrigidas em 2026-10-14; (d) Cu do SCT012 brancos e iluminados como ao sol debaixo do OVC050 escuro; (e) a nuvem cortada em aresta dura pela silhueta do morro Medido no vídeo, trecho de 3,3 s com a câmera parada (14,6–17,9 s): **774 ppm de pixels piscando** (critério do jogo: 46 ppm), só 75 quadros distintos (≈ 23 fps na prévia); o mapa de desvio temporal mostra (f) as bordas das nuvens tremendo (até 38 níveis), (g) a linha do horizonte piscando sobre a cidade e o mar e (h) granulado no interior das nuvens. | não investigada; (d) tem a mesma raiz provável da 4.12 (a camada de cima não sombreia a de baixo nem o chão); (a), (b) e (e) sugerem a composição de baixa resolução das nuvens contra a profundidade do terreno e da cidade; a paridade não tem cena com tempo real, relevo alto e cidade | o tempo real muda a cada hora (observação do dono): a cena usa o tempo **congelado** do vídeo, cópia do cache em `data/cache/parity/weather/sbrj-2026-10-16T0609Z/` (ciclo GFS 2026-10-16 00Z f005–f016, METARs e TAFs; fora do git), rodando *offline* sobre ela; aceite: piscar ≤ 46 ppm (`--check-flicker`), sem degraus nem manchas em bloco (`cloudedges.py` e inspeção 2×), sem arcos (energia da banda das cascas no nível da varredura de 2026-10-14), Cu sob deck espesso com a luz difusa do deck, borda nuvem/relevo suave como na referência *supersampled*, e a prévia do menu a 60 fps nessa cena no preset do dono |
| 4.14 | Voo com chuva ao meio-dia em SBRJ (prints do dono, 2026-10-16 11:06, Rain, 1 456 ft, e subida a 13 700 ft): "tudo cinza, sem realismo": a base do deck é uma faixa bege uniforme, sem estrutura; a cidade, o morro e o mar no mesmo cinza lavado | não investigada; comparar com fotos de referência de voo sob Ns com chuva (contraste, cor e estrutura da base, véus de chuva, superfícies molhadas escuras e refletivas, visibilidade de 4 km) | contraste e luminância relativa base/chão/horizonte dentro da faixa de fotos calibradas da mesma condição, com a fonte de cada foto; estrutura visível na base (fractus, variação de densidade) |
| 4.15 | Faixa branca brilhante na linha do horizonte, abaixo da base do deck (voando sob o Rain), e tracinhos escuros horizontais no horizonte (abaixo e acima do deck, a 13 700 ft) | não investigada; candidatos: o fim da camada de nuvens a uma distância finita deixando o céu limpo entre a base e a curvatura, e bordas de *tiles* ou saias do terreno/mar ao longe | nenhuma faixa nem traço no horizonte em capturas sob e sobre o deck em SBRJ (cenas novas), inspecionadas em 2× |

## 5. Desempenho (a meta do `CLAUDE.md`: 60 fps no High, GTX 1050 Ti, 1600×900)

| # | Defeito | Medido | Aceite |
|---|---|---|---|
| 5.1 | Cabine do A320 sobre São Paulo: 22,6 ms por quadro (TAA, High, 1920×1002; pesquisa 12, "vídeo do dono"); no jogo do dono, na subida a 8 500 ft, 31 fps com VSync (o quadro passou de 16,7 ms e caiu para 30 fps; print de 2026-10-16) | avião 7,1 ms limitado por pixel (PCSS 2,2 ms dele), AO + pré-passes 4,2 ms, terreno 2,7, cidade 1,6, sombras 1,5 | ≤ 16,7 ms de GPU na mesma vista a 1600×900, e ≤ 16,7 ms a 1920×1002 como meta secundária, com a paridade sem piora |
| 5.2 | Cabine: 3,75 ms (opacos) + 0,94 ms (vidros) contra o orçamento de 1,5 ms da E1 (backlog 08 §11); sem *early-Z* porque o `PS_Lit` escreve `SV_Depth` | | orçamento da E1 cumprido, ou o novo orçamento justificado por medida e aceito pelo dono |
| 5.3 | Terreno: 4–6 ms de GPU contra a meta de ≤ 3 ms da W1 (backlog 08 §5) | | ≤ 3 ms em `--benchmark clear` sem piorar `--check-flicker` |
| 5.4 | *Draw calls* da cabine: 356 somando os passes, acima dos 300 | | ≤ 300 somando todos os passes |

## 6. Fork do MonoGame e ferramentas (R2.0)

| # | Defeito | Aceite |
|---|---|---|
| 6.1 | Cópias de buffers na fila gráfica: 16 envios de 64 MB alongaram quadros isolados a 26–31 ms | fila de transferência dedicada (*copy engine*); o mesmo teste com intervalo máximo ≤ o de antes dos envios |
| 6.2 | Tempo de GPU das cenas de *dump* de quadros (`lamps`, `cumulus-still`) dependente do *clock* da GPU (14,3 a 49,2 ms entre execuções) | o `compare.py` só compara tempos medidos no mesmo *clock* (registrado no log da cena), ou a cena aquece a GPU antes de medir |
| 6.3 | Gramática TPG do MGFX editada à mão | gramática regenerada pelo TinyPG, código gerado idêntico ao versionado |
| 6.4 | CI do Windows (`solution`) nunca executado | ✅ 2026-10-16: o run #13 do `mgruntime` (push de 59fe749) passou em 7 min 32 s, contra ~3 min antes do job novo; conferido pelo dono na aba Actions |

## 7. O que a revisão mandou para outras frentes

| Item | Frente |
|---|---|
| Leis de voo, reconfiguração, *latches* anormais (FAC FAULT, ELEV FAULT, BLEED/PACK FAULT, "out of trim"), distância aérea do pouso pela técnica de *flare* | A3 |
| Hidráulico, elétrico, pneumático e cabine com balanço físico; bombas de combustível com energia real; IDG FAULT; APU e energia externa; condição inicial dos sistemas na colocação | P1.1–P1.2 (e A3 §3 para os atuadores) |
| Painéis clicáveis, iluminação da cabine como controles | P1.3 |
| Pinturas e variantes | P1.4 |
| LODs da célula e da cabine, pneu e deriva redesenhados, cabine de passageiros | E1 fase 2 |
| Telas | E3 |
| Escrita RW fora do compute, mesma textura lida e escrita, `RWTexture3D`, contadores de UAV, macOS (MoltenVK) | R2.1+ (entram quando um efeito precisar) |
| Água sustentando as rodas, RWYCC por terço | W4 |
| Vegetação, obstáculos, placas de saída e distância remanescente | W5 |
| *Surge*, ingestão, óleo, vibração | M1 |
| Itens visuais sem frente da pesquisa 11 (adaptação local, GI, SSR, *motion blur*, estradas 3D, detalhe perto do solo, sujeira do avião, esteira na água, GPU-driven, streaming de texturas, render em várias *threads*, FSR 2/3) | **V1** (a especificar; índice da pesquisa 14) |

## 8. Entrega

- Uma *commit* por item ou grupo, com o teste ou a medida do aceite; o lead integra grupo a grupo (1–2, depois 3, 4–5,
  6), com a rotina de integração (build sem avisos, suíte inteira, capturas de paridade, log térmico).
- Cada item fechado sai do backlog 08 como ✅ com a medida; nada vira 🔴 de novo sem ser de outra frente.
- Documentos: este, o índice da pesquisa 14, o backlog 08, a pesquisa 13, o ROADMAP, o CODEMAP e os READMEs tocados.
