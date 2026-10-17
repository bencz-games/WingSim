# V1 — Paridade visual com o MSFS 2024: adaptação local, cabine iluminada, GI, reflexos, para-brisa com chuva, rastros e fumaça em volume, óptica e céu, raios, detalhe do mundo, desempenho

A linha "V1" do índice da [pesquisa 14](README.md): os itens visuais da [pesquisa 11](../11-msfs-visual-parity.md) que
não tinham frente (adaptação local, GI, SSR, *motion blur* e profundidade de campo, estradas 3D, detalhe perto do solo,
sujeira e desgaste do avião, esteira e *spray*, *culling* na GPU, *streaming* de texturas, render em várias *threads*,
FSR 2/3), mais o que o dono pediu em 2026-10-16: **chuva no para-brisa** (hoje "um monte de bolha horrível"), **rastros
e fumaça como volume**, **arco-íris e glória** ([E8](E8-optica-atmosferica.md)), **aurora e céu em altitude**
([E5](E5-aurora-e-ceu-em-altitude.md)) e **raios**. A régua é a do dono: o MSFS 2024 é o **mínimo**, e cada item é
aceito contra **fotografias reais** da mesma condição (`data/cache/reference-photos`, fontes em `SOURCES.md`), nas
cenas dos caminhos do dono (`tools/parity/capture.sh @core` e `@matrix`), com o custo de GPU por seção medido antes e
depois na GTX 1050 Ti (High, 1600×900, 60 fps).

**Estado (2026-10-16): especificada.** Auditoria em que se apoia: [pesquisa 16](../16-auditoria-do-render.md). As
nuvens e o meio participante são a [N1](N1-nuvens-e-meio-participante.md).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Nenhum limite do MonoGame é limite do desenho:** o fork é nosso (`monogame/`); o que o melhor render pedir entra no fork como API genérica (Z reverso D32F, profundidade amostrável com comparação, BC5 e formatos sRGB, `RWTexture3D`, *texture arrays*, fila de transferência, *draw*/*dispatch* indiretos, *timeline semaphores*, *subgroups*, *half*), um documento por mudança em `monogame/issues/`, teste em `monogame/runtime/repro`, versão da interface do runtime | Pedido do dono (líder, 2026-10-16) |
| 2 | **Adaptação do olho e tom local** antes de qualquer brilho novo: a cabine é escura hoje porque o fotômetro mede a luz de fora (pesquisa 16 §3) | Medido: painel ρ 0,1 a ≈ 260–520 lx sob EV100 15,2 sai código sRGB 2. Nenhum termo de luz resolve isso sem a adaptação |
| 3 | **Luz da cabine por transporte pré-computado** (volume de irradiância com matrizes de transferência, resolvido na carga e guardado em *cache*), telas e luzes de cabine como fontes, especular por uma sonda reiluminável no olho | A cabine é rígida no referencial do avião (só alavancas e *sidesticks* se movem): o caso clássico de PRT (Sloan, Kautz & Snyder 2002) e de *lightmaps*/volumes de irradiância de interiores estáticos |
| 4 | **GI de fora sem RT:** sondas de irradiância esparsas em volta do avião e do aeroporto, atualizadas por rasterização de cubos de baixa resolução em rodízio; a GI fina fica com a R2 (traçado em software/hardware) | A GTX 1050 Ti não tem RT; DDGI exige raios; sondas rasterizadas cabem no orçamento e dão o que mais aparece: a pista clara refletindo na barriga, o pátio iluminando o avião |
| 5 | **Reflexos:** sonda dinâmica no avião (cena real, cubo de 6×128² em rodízio) + SSR estocástica em ½ resolução com *fallback* para a sonda e o IBL; a água e a pista molhada usam a mesma SSR | O avião hoje reflete um plano cinza uniforme (`EnvGround`) |
| 6 | **Para-brisa como superfície com estado físico:** gotas e filme d'água em compute no espaço UV de cada vidro, dirigidas pelo escoamento (velocidade, α, β) e pela aceleração, com limpadores do barramento; desenhadas no próprio vidro com refração da cena | Hoje: células coladas à tela, 10× grandes demais, opacas (pesquisa 16 §6) |
| 7 | **Rastros e fumaça em volume**, com microfísica de rastro tipo CoCiP (Schumann 2012) e a sombra das nuvens; a parte próxima nos *froxels* da N1 | Fitas e *billboards* têm a profundidade óptica errada pelo ângulo e não recebem sombra nem perspectiva aérea |
| 8 | **E5 e E8 implementadas como especificadas** (aurora, céu até 100 km, glória, arco de nuvem, arco-íris, halos), com cena e foto cada uma | Já especificadas em 2026-10-15; esta frente as executa |
| 9 | **Raios** pela física da B4/B6 quando existir; até lá, a geração das descargas por célula de Cb do campo (taxa pela cobertura e o tipo) com canal por quebra dielétrica e brilho por fotometria publicada | O dono pediu raios; o canal, a duração e a iluminação da nuvem por dentro são física publicada, não arte |
| 10 | Nada liga sem o dado físico que o causa (sem chuva, sem gota; sem gelo com UR_gelo ≥ 100 %, sem rastro persistente; sem Kp, sem aurora) | Regra das frentes de óptica (E8 §0.7) |

Incertezas (cada uma vira medida na implementação): refletância da tinta do painel do A320 (Y ≈ 0,22 para FS 36231
[est]; medir em foto com cartão cinza); luminância das telas (350 cd/m² declarado no pacote [est, E3 §3]); fotometria das
luzes de cabine do A320 (nenhuma ficha achada); limiar de escorrimento de gotas no vidro do para-brisa (Milne &
Amirfazli 2009; White & Schmucker 2008: 8–15 m/s para 1–3 mm em vidro limpo [a conferir]); ciclos dos limpadores
(FCOM).

## 1. Adaptação do olho, exposição e tom local

**Modelo.**
1. **Medição por histograma em compute** (128 classes de log₂ L, 10–90 % como o Unreal), em vez da média log em
   blocos de ≈ 25 px.
2. **Na câmera da cabine:** a leitura incidente é a irradiância no olho pela luz da cabine (§2.3) no hemisfério da
   visada; a refletida pesa o centro do olhar (σ ≈ 0,15 da altura) e soma o véu de ofuscamento de Stiles–Holladay
   (L_v = 10·ΣE/θ²) das fontes no campo (janelas ao sol, telas, lâmpadas), lido do *bloom*.
3. **Constantes de adaptação** dos cones e bastonetes (Pattanaik et al. 2000; Ferwerda et al. 1996): segundos para
   clarear, minutos para escurecer; o deslocamento de Purkinje pela luminância **adaptada** (CIE 191:2010, 0,005–5
   cd/m²) com a normalização para D65 (V/Y = 2,573; hoje 2,31).
4. **Tom local** por grade bilateral em log de luminância como no Ghost of Tsushima (Patry, SIGGRAPH 2021 Advances:
   grade 64×32×64 montada no passe do histograma, base = 40 % bilateral + 60 % gaussiana larga contra o *ringing*,
   I_o = c·(B − M) + d·(I_i − B) + M; ≈ 0,25 ms no PS4 a 1080p) ou fusão de exposições a ¼ de resolução (Mertens et
   al. 2007; Wronski 2022) se a grade deixar halos; comprime as janelas em até 3 *stops* mantendo o contraste local,
   calibrado para que a razão painel/céu na tela fique na faixa das fotos de cabine com exposição conhecida. Exposição
   pela iluminância, não pelo albedo (o laço exposição/albedo que o Ghost of Tsushima relata).
5. **Receptor incidente em domo voltado à câmera** (C ≈ 330) pelo SH do céu mais o sol, no lugar do plano horizontal.
6. **Saída HDR para monitores HDR** (dono, 2026-10-16: "o nosso render tem que ser minimamente HDR"). A cena já é HDR por
   dentro (RGBA16F, radiância pré-exposta em unidades fotométricas, sol a 5,6·10⁷ cd/m², EV100, *bloom*, transformação
   fotográfica), mas a saída é sempre SDR (sRGB 8 bits). Falta:
   - no fork: o espaço de cor da *swapchain* (`VK_EXT_swapchain_colorspace`: HDR10 ST 2084/PQ com primárias BT.2020, ou
     scRGB linear em FP16) e os metadados HDR (`VK_EXT_hdr_metadata`: luminância máxima e média), pela API genérica,
     com o caminho SDR quando o monitor ou o sistema não oferecem HDR;
   - no WingSim: uma segunda transformação de tela para HDR (a mesma curva da cena até o branco de referência de
     papel, 200 nits por padrão, ombro só perto do pico do monitor), a interface desenhada no branco de papel, e o
     menu com pico, branco de papel e uma tela de calibração.

   **SDR continua de primeira classe** (dono: "precisamos ter suporte para monitores que não têm HDR"). O caminho SDR
   não é um modo degradado: é o padrão em todo monitor sem HDR (e quando o sistema não liga o HDR), escolhido sozinho
   na partida pelo que a *swapchain* oferece, com a troca também pelo menu. Os dois caminhos saem da mesma cena e da
   mesma exposição; só a transformação de tela muda.

   **Aceite:**
   - num monitor HDR (o do dono é HDR: validação na máquina dele), a luminância medida na tela (PQ decodificado da
     captura) segue a cena até o pico declarado, sem cortar o sol nem as lâmpadas abaixo dele, e a interface fica no
     branco de papel;
   - em SDR (monitor sem HDR, ou HDR desligado), a imagem é igual à de hoje (ColorChecker ΔE00 igual) e continua
     sendo melhorada pelos outros itens da V1;
   - as cenas `@core` capturadas nos dois caminhos.

**Aceite:** razão painel/céu da janela na tela dentro da faixa das fotos de `a320-cockpit-day`, `-dusk`, `-night`
(regiões nomeadas, `refphoto.py`); ColorChecker igual ou melhor (ΔE00); exposição nas cenas de dia de fora sem mudar
mais que ±0,2 EV. **Custo:** histograma 0,05 ms, grade bilateral 0,3–0,4 ms.

## 2. Cabine iluminada (FECHA 4.16 com 4.11)

1. **Telas (a):** superfície emissiva com a luminância declarada × brilho do barramento × conteúdo (E3 quando existir;
   antes dela, o nível de preto medido de um LCD ligado, L_max/1000, nunca uma imagem falsa); reflexo do sol e do
   céu no vidro da tela pelo caminho de vidro.
2. **Luzes de cabine (b):** seção nova `cockpit.json → lights` no formato fotométrico do `lights.json` (cd, feixe,
   CCT, variável de brilho, nó), com *flood* do painel e do pedestal, *dome*, console e leitura do A320 nas posições
   do FG; ligadas por padrão com o sol abaixo de 6° pelo estado inicial da colocação (os controles são da P1.3);
   sombras por mapa estático no referencial do avião, refeito só quando um nó animado entra no feixe; legendas
   integrais com a luminância corrigida (≈ 2–5 cd/m²).
3. **Rebatimento (c):** volume de irradiância sobre a cabine (≈ 24×16×12 sondas a 12 cm) com, por sonda, uma matriz de
   transferência SH-L2 do ambiente de fora para SH-L1 de irradiância (pelo vidro, todas as reflexões com o albedo medido
   por material), uma tabela do sol por direção (≈ 512 direções) e um SH-L1 por tela e por luz; resolvido na carga por
   hemicubos rasterizados e iterado até a variação < 1 % entre iterações, guardado em `data/cache`; em tempo real,
   CPU: rotação do SH de fora para o avião × matriz + sol × sombra de nuvem + telas + luzes. Substitui
   `CabinDiffuseVisibility`/`cabinIrradiance` (ρ 0,35 fixo, 4× o albedo real). O GTAO nos pixels de cabine vira
   micro-oclusão (raio 0,2 m).
4. **Adaptação (d):** §1.
5. **Especular (e):** sonda reiluminável no olho (G-buffer octaédrico 128² feito na carga, reiluminado por quadro pelo
   volume, pela cascata da cabine e pelos emissivos), normalização de esfera/tubo para as luzes locais (Karis 2013) e
   LTC para as telas (Heitz et al. 2016).
6. **Sombra do sol na cabine (4.11):** cascata própria no referencial do avião (≈ 4,5 m; texels de 2,2/2,9/4,4 mm),
   a cabine fora do mapa de foco; filtro determinístico (mínimo/médio de profundidade em mip para o bloqueador,
   *Gather* bilinear com padrão fixo), sem rotação aleatória por pixel; se ficar parte estocástica, sequência de ruído
   azul de período ≥ 32 desacoplada das 8 fases do *jitter*. **Feito 2026-10-16 (na N1.1) o filtro:** *Gather* bilinear
   em cada amostra do PCSS, sem rotação abaixo de 3 *texels* de penumbra, busca de bloqueadores sem rotação (FECHA 4.11:
   sem pontilhado; energia de alta frequência no nível da referência *supersampled* em High e Low). Falta a cascata da
   cabine, para a largura física da penumbra (3–14 mm; hoje ≥ 1,5 *texel* da cascata de foco, 3 cm no High, como no
   `main`): este item é o dono dela, a FECHA 4.11 remete aqui.

**Aceite:** 4.16 e 4.11 como na FECHA (razão painel/janela das fotos; energia de alta frequência no glareshield igual à
referência `--render-scale 4 --aa off` em todos os *presets*, parado e em movimento; rebatimento convergido).
**Custo:** +0,9–1,4 ms pelos termos novos, −0,5 a −1,0 ms pela cascata da cabine no lugar do PCSS.

## 3. GI e reflexos

1. **Sondas de fora:** grade esparsa (avião e pátio, 8 m; aeroporto, 64 m) de SH-L2 atualizada por cubos 6×32² em
   rodízio (≈ 16 sondas por quadro), com a visibilidade por profundidade das sondas (Majercik et al. 2019, sem os raios:
   a profundidade sai do próprio cubo rasterizado).
2. **Sonda dinâmica do avião:** cubo 6×128² da cena real em baixo LOD em rodízio (0,3 ms amortizado), prefiltrado
   GGX; substitui o `EnvGround` uniforme.
3. **SSR** estocástica em ½ resolução, traçado por Hi-Z (Uludag 2014; Stachowiak 2015), reprojeção temporal, *fallback*
   para a sonda; pista molhada, água calma, pintura com *clear coat*.

**Aceite:** a barriga do avião sobre a pista ao sol: razão barriga/pista nas fotos de `scattered-cumulus-ground` e
de aviões na pista; reflexo de lagos calmos nítido contra fotos. **Custo:** sondas 0,2 ms, sonda do avião 0,3 ms, SSR
0,4–0,6 ms.

## 4. Chuva, granizo e gelo no para-brisa

**Física.**
- Gotas pela distribuição de Marshall–Palmer N(D) = 8 000·e^{−ΛD} m⁻³mm⁻¹, Λ = 4,1·R^−0,21 mm⁻¹; velocidade terminal
  v_t(D) ≈ 9,65 − 10,3·e^{−0,6D} m/s (Atlas et al. 1973); fluxo de impactos no vidro de normal n̂:
  ∫N(D)·|(V_ar − v_t·ŷ)·n̂| dD (ex.: 5 mm/h a 150 kt, ≈ 11 impactos/cm²/s; no táxi, ≈ 0,1).
- Retenção contra escorrimento: gravidade ao longo do vidro (com o fator de carga e a aceleração da FDM) + arrasto do
  escoamento na altura da gota contra a adesão de Furmidge (σ·w·(cos θ_r − cos θ_a)), histerese por textura de
  contaminação; opção de repelente hidrofóbico.
- Direção do escorrimento: mapa de escoamento por vidro no UV, três campos base (axial, ∂/∂α, ∂/∂β) de um cálculo de
  escoamento potencial em volta do nariz no *pipeline* do Blender (por pacote), combinados por TAS, α, β e q.
- Limpadores do A320: OFF/SLOW/FAST por lado no barramento (ciclos do FCOM), lâmina como segmento móvel no UV que
  remove água acima de um filme residual; limite de uso de 230 kt [fontes secundárias; conferir no FCOM].
- Os para-brisas de avião de linha são aquecidos (anti-gelo e anti-embaçamento): embaçamento ou geada só no *cold
  soak* antes do aquecimento ou numa pane do WINDOW HEAT; o granizo quica, não gruda. O MSFS 2024 não é a régua aqui
  (o comportamento varia, relatos dos usuários); a régua são vídeos de cabine com velocidade e chuva conhecidas.
- Granizo: impactos com marca breve e som (E2); embaçamento e gelo depois (C).

**GPU.** Estado por vidro (2 para-brisas 512², 2 janelas laterais 256²): altura do filme e memória de molhado; gotas em
`RWStructuredBuffer` (≈ 32 k: uv, volume, velocidade, presa, semente); coalescência sem atômicos por formulação de
reticulado que recolhe massa dos vizinhos na direção da força (Kaneda et al. 1993, 1999), em pingue-pongue; regatos
pela memória de molhado. **Desenho no `PS_Glass`** (`ApplyGlassWeather`): normal pela altura das gotas e do filme;
refração de Snell ar–água–vidro com a direção refratada projetada na cena HDR anterior ao vidro, num mip pela curvatura
(a gota é uma lente: imagem invertida e reduzida); Fresnel e reflexão interna total na borda; desfoque pela pupila
(2–4 mm) à distância do vidro. Sai a sobreposição de tela de hoje.

**Aceite:** contra `windshield-rain` (no chão: contas paradas, tamanho e densidade; em voo: escorrimento para cima e
para fora, regatos): distribuição de tamanhos aparentes, direção do escorrimento por velocidade, área limpa pelos
limpadores. **Custo:** simulação ≤ 0,15 ms, vidro +0,15–0,2 ms (sai a sobreposição de 0,33 ms).

## 5. Rastros, fumaça, vórtices e exaustão

1. **Rastros:** segmentos com estado (número e tamanho dos cristais, σ_h, σ_v, inclinação pelo cisalhamento) advectados
   pelo vento da altitude; espalhamento dσ²/dt pelo cisalhamento e difusão, sublimação por UR_gelo, sedimentação
   (Schumann 2012, CoCiP); espaçamento adaptativo pela idade (30 min cabem). Desenho: perto nos *froxels* da N1 como
   densidade, longe como cápsulas com a integral analítica do tubo gaussiano elíptico (τ ∝ 1/|sen ψ|), com T_sol da N1,
   fase de cristal de gelo (Baum et al.) com o halo de 22°, perspectiva aérea; o τ dos tubos entra no mapa de sombra
   (sombra de rastro no deck e no chão).
2. **Fumaça de pneu e de partida:** *flipbooks* iluminados por 6 direções gerados offline de uma simulação
   volumétrica, iluminados pelo sol e pelo SH, partículas suaves.
3. **Vórtices de ponta e vapor sobre a asa** em ar úmido: queda de pressão do escoamento contra o ponto de orvalho
   (FDM), condensação no núcleo do vórtice.
4. **Calor da exaustão:** distorção de tela pela pluma (E8 §3.3), Δn ∝ ΔT/T.

**Relato do dono (2026-10-16), aceite acrescentado:** a trilha de hoje é uma faixa branca lisa que aparece sempre acima de certa altitude. As fotos `contrails/owner-young-contrails-*` (747 e A380) são o alvo do rastro jovem: uma pluma por motor, um vão até a condensação, borda em grumos (instabilidade da mistura), fusão e descida no par de vórtices (≈ 2–3 envergaduras, depois Crow) e deriva com o vento da altitude. A formação: sem o campo 4D, a umidade acima de FL250 é um valor único; entram ISSRs nos *presets* e no editor, e com o campo o ISSR sub-nível (backlog 08, fumaça e trilhas).

**Aceite:** fotos de `contrails` (largura aparente pela idade, sombra no deck, e o rastro jovem das fotos do dono), de fumaça de toque. **Custo:** rastros
0,2–0,4 ms, fumaça 0,1–0,2 ms.

## 6. Óptica atmosférica e céu (E8, E5)

Implementar a [E8](E8-optica-atmosferica.md) (glória e arco de nuvem por tabela de Mie, arco-íris de Airy, halos,
refração terrestre, miragens, cintilação) e a [E5](E5-aurora-e-ceu-em-altitude.md) (aurora em três linhas com
Kp/OVATION e fotometria em rayleighs; céu com o US-1976 até 100 km validado contra o libRadtran) como especificadas, com
as fotos de `glory-rainbow`, `aurora-air` e `high-altitude-sky`. Correção à E8 §0.4: o primeiro máximo da glória
para gotas de raio 10 µm a 650 nm está a 178,5° (≈ 1,5° do ponto antissolar; Laven, Appl. Opt. 2005), e os raios dos
anéis variam ≈ 1/r: anéis de 2–5° pedem r ≈ 3–7 µm. A tabela de Mie entra só no espalhamento simples (as ordens
seguintes ficam com HG, Hillaire 2020); validada contra o MiePlot (< 1 % RMS em log). Aurora: 1 R = 10¹⁰ fótons
m⁻²s⁻¹ na coluna; 557,7 nm ≈ 1,9·10⁻⁷ cd/m² por R fotópico (IBC III ≈ 0,02 cd/m², mesópico) e o vermelho de 630 nm
≈ 100× mais fraco para os bastonetes (o olho o vê sem cor; a câmera, vermelho): entra no modelo mesópico da §1.

## 7. Raios

- Taxa de descargas por célula de Cb/TCu do campo (cobertura, tipo, topo), até a B4 dar a eletrificação; intra-nuvem e
  nuvem-solo na proporção climatológica.
- Canal por modelo de quebra dielétrica (Niemeyer, Pietronero & Wiesmann 1984; Kim & Lin, Pacific Graphics 2004 e
  IEEE TVCG 2007 para o tempo real): biblioteca de canais gerada offline, sorteada e girada em tempo real.
- Tempo e brilho: 3–5 descargas de retorno por clarão, 40–60 ms entre elas, 0,2–0,5 s no total, corrente contínua com
  brilho mais longo; a luz da descarga sobe em ≈ 15 µs e tem o pico ≈ 60 µs depois do pico do campo (Guo & Krider,
  JGR 87, 1982); potência eletromagnética de pico 2±2·10¹⁰ W na primeira descarga e 3±4·10⁹ W nas seguintes, a óptica
  (0,4–1,1 µm) ≈ 2 ordens abaixo (Krider & Guo, JGR 88, 1983); canal ≈ 30 000 K (Rakov & Uman 2003). A 60 Hz cada
  descarga é um impulso de energia num quadro mais o brilho contínuo.
- Clarão dentro da nuvem (mais frequente que nuvem-solo): fonte de linha dentro do volume, com a transmitância por um
  pequeno volume de profundidade óptica do clarão e uma oitava de espalhamento múltiplo, na marcha da N1 (o Nubis³ usa
  um brilho interno barato; aqui, a fonte física); luz no chão e no avião como luz de linha com sombra; som pela E2.

**Aceite:** fotos de `lightning` (largura, ramificação, brilho relativo à nuvem iluminada). **Custo:** ≤ 0,1 ms fora do
clarão.

## 8. Mundo: estradas 3D, detalhe perto do solo, sujeira, água

1. **Estradas de dia como o MSFS faz** (Fuentes, "Designing the Terrain System of Flight Simulator", GDC 2022: as vias
   do vetor são rasterizadas em texturas por *tile* projetadas no terreno, independentes da resolução da foto, com
   campos de distância de polígonos para misturar, aplainar e molhar): eixos do OSM (`highway`, `lanes`, `width`,
   `surface`) rasterizados por página em albedo, normal, rugosidade e material, com as faixas pela classe; malha só
   para pontes, viadutos e aterros; o terreno aplainado ao longo da via pelo campo de distância. A camada de
   superfície já guarda a distância às vias (canal B, hoje só à noite).
2. **Detalhe perto do solo:** instâncias geradas em compute por classe do WorldCover (pedras, cascalho, grama) perto
   da câmera, com *culling* na GPU (Ghost of Tsushima, Wohllaib 2021 [a conferir]; Horizon Zero Dawn, 2017).
3. **Sujeira e desgaste do avião:** máscaras geradas na carga pela geometria (curvatura, oclusão, o fluxo da exaustão e
   das saídas de APU e de drenos) em camadas de material (fuligem, graxa do trem, erosão do bordo de ataque, manchas de
   fluido), com intensidade por pacote; avião molhado na chuva (filme, regatos).
4. **Água:** esteira de Kelvin (19,47°) e espuma advectada, *spray* de pneus em pista molhada e do reverso (padrões dos
   ensaios da FAA [a conferir]), partículas de ondas (Yuksel et al. 2007).
5. **Pendências físicas da auditoria** (pesquisa 16 §5): imagem de satélite filtrada em luz linear com formato sRGB
   do fork; Beckmann anisotrópico no mar (Bruneton et al. 2010) e espuma com albedo medido; sombras de relevo longe
   (mapa de sombra do terreno ao longo do sol, ~200 km); reboco da cidade com albedo medido; prédios no terreno
   desenhado; reflexo dos projetores na pista molhada.

6. **Cidade com a variedade do F4map, do mesmo OSM** (dono, 2026-10-16: "casinhas todas iguais, mapas meio que sempre
   iguais"; referência <https://demo.f4map.com/#lat=-22.9143335&lon=-43.1647591&zoom=18&camera.theta=69.687&camera.phi=38.206>,
   Botafogo e Urca). O F4map é o **mínimo** para a geração da cidade e da água; o MSFS, para a luz e a atmosfera. Nada
   dos modelos nem dos *tiles* deles é copiado: as técnicas são reimplementadas no nosso *bake* do OSM
   (`src/WingSim.World/City/*`, render em `src/WingSim.Engine/Graphics/City/*`; a regra de plausibilidade de altura da
   FECHA 7.1, `BuildingHeights.IsPlausible`, já está no `main`). Hoje o *bake* lê `roof:shape` (reduzido a seis
   formas), `building:colour`, `roof:colour`, `building:material` e trata `building:part` como um prédio; as fachadas
   vêm de uma paleta pequena; não há árvores.
   - ***Simple 3D Buildings* completo:** `building:part` com `min_height`/`min_level` e `height`/`levels` por parte (o
     contorno `building=*` sem desenho quando tem partes, como a especificação S3DB), todas as formas de `roof:shape`
     com geometria própria (*gabled*, *hipped*, *half-hipped*, *gambrel*, *mansard*, *pyramidal*, *skillion*, *dome*,
     *onion*, *round*, *saltbox*), `roof:direction`/`roof:orientation`, `roof:angle`, `roof:height`, cores e materiais
     do telhado e da fachada.
   - **Sem etiqueta, do dado e da região:** cor de telhado pela refletância da imagem Sentinel-2 dentro do contorno
     (média do *pixel* do telhado, não da quadra); fachada por tipo, idade e região (paleta medida em fotos de rua com
     cartão cinza, albedos plausíveis: reboco envelhecido 0,5–0,7, não os 0,89 de hoje); padrão de janelas pela classe,
     pelo pé-direito e pela largura de vão (2,5–4 m), térreo comercial onde há `shop=*`/`amenity=*`, varandas nos
     residenciais altos do Brasil; texturas de fachada por tipo com variação por prédio (semente, desgaste, sujeira).
   - **Árvores:** cada `natural=tree`, `natural=tree_row`, e densidade em `landuse=forest`, `natural=wood`, parques e
     canteiros pela cobertura de árvores do WorldCover e a altura do ETH Global Canopy Height (com a
     [W5](W5-obstaculos-vegetacao-e-sinalizacao.md), dona da vegetação 3D).
   - **Alturas e telhados medidos** vêm da [W6](W6-relevo-e-cidade-em-alta-resolucao.md) (LiDAR de São Paulo:
     altura e forma do telhado por contorno; GHSL e Open Buildings 2.5D calibrando a estimativa fora de SP); esta
     seção desenha o que o *bake* recebe.
   - **Mapas que não parecem iguais:** imagem de ≥ 10 m em toda a área do dono (hoje Sentinel-2 só nas regiões
     geradas, Blue Marble de 500 m fora), filtrada em luz linear (pesquisa 16 §5 item 3).
   **Aceite (medido no *bake* e na captura, Botafogo/Urca e Copacabana como na referência):** 100 % das etiquetas S3DB
   presentes no OSM da área desenhadas (relatório do *bake*: partes, formas, cores, materiais); entropia de Shannon da
   classe de fachada (material × padrão de janela × cor quantizada) por quadra ≥ 2 bits em quadras de ≥ 6 prédios e
   nenhuma quadra de ≥ 6 prédios com uma fachada só; distribuição de cor dos telhados na captura de cima contra a da
   imagem Sentinel-2 na mesma área (ΔE00 médio ≤ 8); 100 % dos `natural=tree` e densidade de copas nas áreas de árvore
   do WorldCover a ±10 % da fração de cobertura; fotos de rua e aéreas de `sbrj-rio` com as razões de luminância
   fachada/rua/céu na faixa das fotos.
7. **Água no mínimo do F4map e acima:** ondas (já Cox–Munk, a corrigir para Beckmann anisotrópico), **reflexo do céu,
   das nuvens, do relevo e da cidade** (SSR da §3 com o *fallback* da sonda), linha de costa com espuma e arrebentação
   pela batimetria e pela distância à costa, cor da água pela profundidade (fundo atenuado), molhado da areia.
   **Aceite:** razão de luminância água/céu em função do ângulo de visada contra Fresnel e contra as fotos de
   `sbrj-rio` e `clear-day-air` (baía de Guanabara, Copacabana); largura da faixa de espuma na arrebentação contra fotos
   aéreas com o mar do dia (WAVEWATCH III da W4).

**Aceite:** fotos de `clear-day-air`, `water-wake-spray`, `aircraft-dirt-wear`, `wet-runway`, `sbrj-rio`.

## 9. Desempenho: Z reverso, *culling* na GPU, *streaming*, *threads*, upscaler

1. **Z reverso D32F no fork** e fim do `SV_Depth` em todos os passes (early-Z; ordem da frente para trás; céu por
   último); o `HiddenByPrepass` sai.
2. **Cabine:** corte do mundo pelo mapa de janelas (`CabinVisibility`), cascata própria (§2.6), vidro com *shader*
   próprio, vértices quantizados (56 → 28 B) em memória do dispositivo.
3. ***Culling* e desenho na GPU:** *frustum* e Hi-Z em compute com *draw indirect* (Haar & Aaltonen 2015; Wihlidal
   2016) para terreno, cidade e mobiliário.
4. ***Streaming* de texturas:** *feedback* de mips por *tile*, residência por prioridade, imagem em cache virtual
   (Chen 2015, "Adaptive Virtual Textures") quando o *sparse* do Vulkan estiver no fork.
5. **Fila de transferência** (FECHA 6.1), **clock da GPU nas cenas de dump** (6.2), **gramática TPG** (6.3).
6. **Render em várias *threads*:** gravação de *command buffers* secundários por passe no fork.
7. **Upscaler temporal da classe FSR 2:** máscara reativa, fases de *jitter* pela escala, compressão pela exposição.
8. **Orçamento por passe antes de otimizar** (acréscimo do líder, 2026-10-16, pedido do dono): uma tabela de ms de GPU por
   passe e de ms de CPU por sistema nas cenas `@core`, no tamanho do aceite, com o *clock* da GPU registrado, e uma meta
   por passe que some 16,6 ms com margem. Cada otimização mede antes e depois. As anomalias já vistas entram primeiro:
   - AO de 3,0–6,5 ms (um GTAO em ½ resolução com acumulação temporal custa uma fração disso);
   - sombras de 5,5 ms ao entardecer sobre SP;
   - **8,0 ms de CPU nas nuvens** na cena `core-c-day-sp`;
   - 350 *draws* de modelo na cabine.
9. **Níveis de capacidade da GPU (dono, 2026-10-16: "não podemos ficar presos na minha GPU").** A GTX 1050 Ti é o
   **piso** (60 fps no High em 1600×900), não o teto. O render consulta as capacidades do dispositivo na partida (o fork
   expõe as *features* e extensões do Vulkan como API genérica, com a versão da interface do runtime) e escolhe o
   caminho de cada técnica; os dois caminhos produzem a mesma imagem dentro da tolerância das cenas `@core`, e os testes
   cobrem os dois (o caminho moderno forçado desligado numa GPU nova reproduz o do piso):

   | Técnica | Caminho moderno (Turing/RDNA2/Arc e depois, Apple pelo MoltenVK onde houver) | Caminho do piso (Pascal, GP107) |
   |---|---|---|
   | *Culling* e geometria | *mesh/task shaders* (`VK_EXT_mesh_shader`) com *meshlets* e corte por cone de normais na GPU | compute + *multi-draw indirect* + Hi-Z de dois passes (profundidade do quadro anterior reprojetada, depois a do atual para os que reapareceram) |
   | Taxa de sombreamento | VRS (`VK_KHR_fragment_shading_rate`) por imagem: cabine escura, névoa densa, bordas do quadro, movimento rápido | xadrez reconstruído pelo TAA onde compensar (medido) |
   | Precisão | fp16 de verdade (`shaderFloat16`, taxa 2× em placas novas) nos *shaders* que medirem ganho | fp32 (fp16 de Pascal de consumo não acelera; `RelaxedPrecision` vira fp32) |
   | Recursos | *descriptor indexing*/*bindless*, *buffer device address*: menos trocas de estado e *draws* agrupados por material | tabelas de *descriptors* por material, *instancing* |
   | Compute assíncrono | fila de compute dedicada para nuvens, AO, sondas e *froxels* em sobreposição com a rasterização | serial na fila gráfica (o agendamento de Pascal sobrepõe pouco) [a medir] |
   | Upscaling | FSR 2/3 e XeSS (abertos, integrados no fork ou como biblioteca), DLSS onde houver licença e placa; geração de quadros como opção | o upscaler temporal próprio (item 7) |
   | Ray tracing | a [R2](R2-ray-tracing.md): sombras, reflexos e GI por *ray query* (`VK_KHR_ray_query`, perfis SM 6.5 do fork) | sondas rasterizadas, SSR e mapas de sombra (§3) |
   | *Streaming* de texturas | *sparse residency* do Vulkan com *feedback* | páginas virtuais em atlas comum |

   Presets acima do High (Ultra e um "Épico") usam o que o caminho moderno libera: mais distância de nuvens e de sombras,
   *froxels* mais finos, RT. Cada caminho tem o seu orçamento medido em uma placa de referência daquele nível (a
   registrar quando houver acesso a uma; até lá o caminho moderno é validado pela imagem, não pelo tempo).

10. **Técnicas não óbvias a avaliar, cada uma medida, nos dois níveis:**
   - **largura de banda primeiro:** R11G11B10F no lugar de RGBA16F onde não há alfa, passes de pós-processo fundidos num
     *compute* (um *read*/*write* da cena em vez de vários), BC7/BC5 nas texturas, mips sempre presentes, anisotropia
     pela distância;
   - **amortização temporal:** cascatas de sombra longe e o mapa de sombra das nuvens refeitos em rodízio (cascatas
     estáticas guardadas e só recompostas com o movimento), sondas e IBL a cada N quadros, terreno e cidade com sombra
     pré-computada ao longe;
   - **ocupação:** pressão de registradores dos *shaders* grandes (Model, Terrain, Clouds) medida no SPIR-V/*driver*,
     *specialization constants* no lugar de ramos uniformes, *subgroup ops* nas reduções (histograma, SH, Hi-Z);
   - **CPU:** *instancing* e lotes por material na cidade e no mobiliário, ordenação por estado, *pipeline cache* e
     *descriptor* persistentes, gravação em várias *threads* (item 6), nenhuma alocação por quadro;
   - **LOD:** impostores octaédricos para prédios e árvores ao longe, *cluster culling* por cone de normais na CPU para
     a malha do avião e da cabine no caminho do piso (no moderno, os *meshlets* da tabela acima).

**Aceite:** FECHA 5.1–5.4 e 6.1–6.3 como escritos, e 60 fps no High em 1600×900 nas cenas `@core` na GTX 1050 Ti (o piso); cada técnica do caminho moderno com a imagem igual à do piso dentro da tolerância das cenas `@core`, ligada só quando o dispositivo declara a capacidade.

## 10. *Motion blur* e profundidade de campo

Reconstrução de McGuire et al. 2012 e Jimenez 2014 só nas câmeras externas, desligado na cabine (o olho não tem
obturador); profundidade de campo só no modo foto (Abadie 2018). Aceite: sem fantasma no `ghosts-*`.

## 11. Ordem de execução

Uma entrega por incremento, cada um completo, com fotos e capturas 2× antes/depois nas cenas do dono:
1. **N1.1** — nuvens reescritas (4.12, 4.13, 4.7, 4.2, 4.3, nuvens da 4.15).
2. **Lâmpadas, brilho e TAA** (adiantado pelo dono em 2026-10-16: "as luzes estão com um *glow* muito forte") — 4.8
   (o halo CIE 146 e o *bloom* somados, a lente das luzes de navegação na malha inteira mais o *sprite*), *bloom* em
   graus e não em pixels, 4.1, 4.10, 4.6 (TAA, com a cena da torre parada na névoa), máscara reativa (§9.7).
   Referência medida: fotos e vídeos reais de pista e táxi à noite; os quadros do vídeo do MSFS 2024 do dono como o
   mínimo.
3. **N1.2** — meio em *froxels*, perspectiva aérea em volume, sombra das nuvens no mundo (4.14, 4.15), rastros em
   volume (§5.1).
4. **Cabine** — §1 e §2 (4.16, 4.11), 4.4, 4.5, 4.9.
5. **Desempenho** — §9.1–9.2, 9.5 (5.1–5.4, 6.1–6.3), Z reverso no fork.
6. **Para-brisa** — §4.
7. **Reflexos e GI** — §3.
8. **Óptica e céu** — §6 (E8, E5), raios (§7).
9. **Mundo** — §8.
10. ***Culling* na GPU, *streaming*, *threads*** — §9.3–9.6; §10.

## 12. Arquivos que mudam ou nascem

```
monogame/runtime, monogame/framework, monogame/pipeline   D32F e Z reverso, profundidade amostrável com comparação, BC5,
                                                          sRGB, RWTexture3D, texture arrays, fila de transferência,
                                                          indiretos, timeline semaphores, subgroups (issues/013+)
src/WingSim.Engine/Graphics/Post/                         histograma, tom local, adaptação da cabine, bloom em graus
src/WingSim.Engine/Graphics/Cockpit/                      volume de irradiância, sonda reiluminável, luzes de cabine
src/WingSim.Engine/Graphics/Lighting/                     sondas de fora, sonda do avião, SSR, cascata da cabine
src/WingSim.Engine/Graphics/Particles/                    para-brisa (simulação e desenho), rastros, fumaça
src/WingSim.Engine/Graphics/Atmosphere/                   raios
src/WingSim.Packages/Cockpit/CockpitDocument.cs           seção lights
data/aircraft/a320-214/cockpit.json, model/               luzes de cabine, mapa de escoamento do para-brisa
tools/blender/fgconvert/                                  mapa de escoamento, máscaras de sujeira
src/WingSim.Shaders/Passes/*                              Model.fx (vidro, cabine), Post*.fx, Windshield.fx (novo), ...
tests/WingSim.Tests/Rendering/*                           por item
docs/CODEMAP.md, ARCHITECTURE.md, READMEs, pesquisa 11, 13, 16, backlog 08, FECHA
```

## 13. Referências

Pesquisa 16 (auditoria, com as evidências por arquivo e linha) e as fontes citadas em cada seção acima; a lista
completa com URLs entra na implementação de cada item, verificada.

## 14. Lista de fotorrealismo do dono (2026-10-17): o que já existe, o que está especificado, o que entra

O dono trouxe uma lista geral de técnicas de fotorrealismo (fundamentos, materiais, luz direta, indireta, reflexos,
atmosfera, pós, arquitetura, validação). Ela foi cruzada com o código e as especificações. Só o que faltava entra
como item novo (14.1–14.6).

| Bloco da lista | No WingSim |
|---|---|
| Fluxo linear, HDR em ponto flutuante | feito: cor em linear, *targets* fp16, saída sRGB no fim |
| Unidades físicas de luz | feito: sol e céu em lux/cd·m⁻², luzes em cd (`lights.json`, ICAO para o aeroporto), EV100 |
| Exposição física e adaptação | feito: medição incidente pela região vista com constantes do olho (`PostExposure.fx`); tom local e adaptação na §1 |
| Tonemapping fílmico | feito: transformação fotográfica própria (Fry 2017), Khronos PBR Neutral e AgX (`DisplayTransform`) |
| LUT 3D de *grading* | **não adotada como padrão**: a meta é colorimétrica (ColorChecker ΔE00 1,16–2,54) e o aceite é contra fotos; um *look* artístico em cima estragaria a medição. Pode entrar só como opção do usuário, desligada |
| GGX, Smith correlacionado, Schlick; metal/rugosidade | feito (`Brdf.hlsli`) |
| Compensação de multiespalhamento | feito (Fdez-Agüera 2019, `EnvironmentBrdf`) |
| *Specular antialiasing* | feito (`Brdf.hlsli`, `Material.hlsli`) |
| Tangentes MikkTSpace | feito (`TangentGenerator`) |
| *Parallax occlusion* | feito no pavimento (`Pavement.fx`) |
| *Clear coat* | feito no `Model.fx`; reflexo de verdade na pintura pela §3 (SSR e sonda do avião) |
| *Sheen* (tecido) | **falta**: 14.2 |
| Luzes de área (LTC, ponto representativo) | especificado: §2.5 (esfera/tubo de Karis 2013 para luzes locais, LTC para as telas) |
| Atenuação inversa do quadrado com janela | feito: inverso do quadrado em cd (`Shading.hlsli`); a luz é descartada onde o pico cai abaixo de 10⁻⁴·d², sem função de janela (sem degrau visível nesse nível) |
| Perfis IES | parcial: feixes em cd por ângulo nos pacotes e no ICAO; **falta** tabela angular medida: 14.4 |
| CSM estáveis com PCF/PCSS | feito; cascata da cabine na §2.6 |
| *Contact shadows* | **falta**: 14.1 |
| IBL (SH, *split-sum*), sonda do céu dinâmica | feito (`Ibl.fx`, céu e nuvens no mapa a cada mudança) |
| Sondas locais com correção de paralaxe, volumes de irradiância | especificado: §3.1–3.2 (fora, avião) e §2.3 (cabine, transporte pré-calculado: melhor que *lightmap* porque o sol se move) |
| GTAO e oclusão especular | feito (GTAO; oclusão especular de Lagarde 2014) |
| SSGI | coberto pelas sondas da §3 e, em GPU moderna, pela GI por raio da [R2](R2-ray-tracing.md) |
| SSR, reflexo planar | SSR especificada na §3.3; reflexo planar não entra (a SSR com *fallback* para a sonda cobre água e pista; a R2 faz o fora da tela) |
| Céu de Hillaire, perspectiva aérea | feito, espectral (15 comprimentos de onda) |
| Neblina em *froxels* | especificada: [N1](N1-nuvens-e-meio-participante.md).2 |
| Nuvens volumétricas | feito (N1.1); o quadriculado do relato de 2026-10-17 está com a N1 |
| TAA, *bloom* sem limiar, *flare*, nitidez | feito (TAA de Karis, *bloom* em pirâmide sem limiar, *flare*, RCAS do FSR 1); ajustes no incremento de lâmpadas e TAA (§11.2) |
| Profundidade de campo, *motion blur* | especificados: §10 (câmeras externas e modo foto; desligados na cabine) |
| Imperfeições de lente (vinheta, aberração, grão, sujeira) | **falta**: 14.3 |
| Forward+ em *tiles*, *prepass*, vetores de movimento | feito (`LightCull.fx`) |
| Decalques | parcial: sujeira e desgaste do avião na §8.3; **falta** a cabine: 14.5 |
| Albedo plausível, modos de depuração | parcial: ColorChecker e falsa cor de EV100 existem; **faltam** os modos de material e a marcação de albedo inválido: 14.6 |
| Esferas de calibração (cinza 18 %, cromada) | **falta**: 14.6 |

**Itens novos:**
1. ***Contact shadows* em tela** (caminho Pascal; na GPU moderna a sombra por raio da R2): uma marcha curta pela
   profundidade em direção ao sol, ≤ 16 passos, comprimento em metros pela distância (pneus e trem no pavimento,
   botões e legendas do painel, frestas). Aceite: a linha de contato do pneu nas fotos de avião na pista ao sol;
   sem halo na silhueta, parado e em movimento (`ghosts-*`); custo ≤ 0,2 ms. Incremento Cabine (§11.4) para o painel,
   Reflexos e GI (§11.7) para o resto.
2. ***Sheen* para tecidos** (bancos, carpete, cortinas, cintos): o lobo de Charlie (Estevez e Kulla 2017) com o
   albedo direcional pré-calculado para conservar energia, `sheenColor`/`sheenRoughness` do glTF
   (`KHR_materials_sheen`). Aceite: bancos da cabine contra fotos de cabine de A320 com a mesma luz. Incremento
   Cabine.
3. **Imperfeições de lente, só nas câmeras externas e no modo foto** (na cabine é o olho, que não tem nenhuma):
   - vinheta de cos⁴ pelo campo de visão;
   - aberração cromática lateral de lente real (≤ 1 px na borda a 1600×900);
   - grão pelo ISO da exposição;
   - sujeira na lente acesa pelo *bloom*.
   Tudo desligado por padrão e medido contra fotos da mesma lente. Junto da §10.
4. **Perfis fotométricos medidos**: tabela angular (importação IES LM-63 ou EULUMDAT) por luz no `lights.json` e no
   `cockpit.json → lights`, no lugar do feixe analítico onde o fabricante publica a curva (faróis de pouso e táxi,
   *flood*). Aceite: isolux no pavimento contra a curva publicada. Incremento de lâmpadas (§11.2).
5. **Sujeira e uso na cabine**: variação de rugosidade por máscara (dedos nas telas e nos botões, desgaste do
   *sidestick*, poeira no glareshield), gerada na carga pela geometria, como a §8.3 faz para o lado de fora. Aceite:
   os reflexos nas telas e no glareshield contra fotos de cabine com o sol. Incremento Cabine.
6. **Validação de material**:
   - modos de depuração `--debug-view albedo|normal|roughness|metal|lighting` ("só luz" com o material cinza 18 %);
   - marcação em falsa cor de albedo fora de 0,03–0,90 e de metal parcial;
   - um relatório de albedo por material na carga do pacote;
   - na cena `colorchecker` e numa cena de pista, uma esfera cinza 18 % e uma cromada, comparadas com fotos de sonda
     HDR da mesma condição.
   É a ferramenta que acha erro de material sem adivinhar. Entra antes do incremento Cabine, porque ele depende disso.
