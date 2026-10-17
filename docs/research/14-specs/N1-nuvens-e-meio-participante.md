# N1 — Nuvens e meio participante reescritos: uma iluminação para a camada inteira, uma reconstrução, composição por pixel, nevoeiro e chuva em *froxels*

Frente nova da fase 0 da auditoria de render ([pesquisa 16](../16-auditoria-do-render.md) §2), pedida pelo dono em
2026-10-16: ele suspeita que o desenho atual das nuvens, do nevoeiro e da fumaça está errado na raiz e causa os
problemas do *pipeline* inteiro (piscar, manchas em bloco, degraus, fantasmas, luz vazando pelo deck, custo), e propõe
reimplementar seguindo a prática comprovada: MSFS 2020/2024, X-Plane 12, o Nubis da Guerrilla, as nuvens volumétricas
e o meio participante do Hillaire e do Unreal. A auditoria confirmou a suspeita com evidência (pesquisa 16 §2): o
defeito é de estrutura, não de parâmetro. Esta especificação decide **reescrever** o render das nuvens e do meio,
mantendo o campo que a física lê e os blocos já validados.

**Estado (2026-10-16): N1.1 implementada (peças 1–3) e fechada com medidas, com os critérios do líder atendidos
(custo ≤ `main` por cena, cabine ≤ `main`, céu parado ≤ 46 ppm, quadro na chuva ≤ `main`, nevoeiro pelas fotos); N1.2 a
seguir.** Peça 1: o transporte em colunas, o ambiente de uma fonte e a névoa reacesa
(decisão 10, §3.2). Peça 2: as cascatas de transmitância do sol (§3.1) e a transmitância exata dos discos (decisão 11).
Peça 3: a marcha, o histórico e a composição (§3.3–§3.5). Fecho: o céu claro espectral (15 comprimentos de onda,
`SpectralSampling`, §3.7); a névoa, a chuva e o nevoeiro iluminados pela média do céu e do chão (o meio somava 1,2); o
terreno com a perspectiva aérea reacesa e Rayleigh; o meio até a profundidade opaca visto pela função de transmitância
das nuvens, a profundidade TAA delas depois (`MergeDepth`); o ambiente do IBL através do meio (`WeatherField.hlsli`) e
com a névoa da frente da primeira camada acesa pela sombra na câmera; a fase de cada camada pelo raio efetivo do gênero.
Medido contra o `main` (FECHA 4.12–4.15): piscar no céu da prévia 775 → 17 ppm; pista molhada/deck na tempestade 4,3 →
0,54 e na chuva 1,43 → 0,48 (fotos 0,45–0,53); o véu lilás da chuva ao nascer do sol saiu; morro/horizonte 0,90–0,95.
Depois (critérios da N1.1, §3.4 e §7), nuvens em A/B intercalado com o `main` (três pares por cena, mesma sessão, média
da seção Clouds, GTX 1050 Ti): chuva 1,19 ms (`main` 1,37), subida 1,27 (1,51), Cu em órbita 2,10 (2,23), tempestade
1,59–1,61 (1,62), cabine 1,85–1,87 (2,40); cabine de dia com Cu pela janela 1 310 ppm (`main` 1 498; a sombra do sol sem
pontilhado, FECHA 4.11); céu da prévia parada 20–22 ppm (`main` 723–796), quadro 7 635–7 711 (`main` 9 434–9 447);
St do encoberto pelo LWC (chão/topo 0,221 → 0,154) e a transmissão das nuvens azulada com a espessura (Lee &
Hernández-Andrés 2005): luz sob o encoberto de SBGR 6 535 K (medida publicada 6 320–6 450 K a 5–12° de sol), deck
6 616–6 703 K (fotos 6 400–7 300 K); chuva ao meio-dia com o deck a 7 731 K (fotos 7 060–9 120 K); nevoeiro mais claro
olhando para cima (céu/nível 1,22, fotos 1,23–1,29; cor 6 543 K, fotos 6 470–6 610 K). Em aberto: horizonte/deck na
chuva 0,57 (céu encoberto padrão da CIE 0,59, uma foto 0,98; N1.2), a chuva ao nascer do sol a 9 000 K, os buracos
pequenos do deck um pouco cheios (141 níveis contra 130 da referência; `main` 146) e, na órbita a 20°/s, a mudança
compensada pelo movimento a 2,5× a do `main` (1 264–1 560 contra 516–655 ppm; era 15 000), com os *checks* de piscar e
fantasma abaixo do `main` (FECHA 4.13). Seguimentos no §7.
Fecha a FECHA 4.2, 4.3, 4.7, 4.12, 4.13, 4.14 (parte das nuvens e do meio) e a
parte das nuvens da 4.15; as fotos de referência de cada condição estão em `data/cache/reference-photos` (pesquisa
16 §10).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Reescrever** a iluminação, a marcha, a reconstrução, a composição e o meio; **manter** o campo (`CloudLayers`, `CloudWeatherMap`, `LocalCoverage`, `IsInCloud`), os volumes de ruído e o ladrilhamento de Heitz & Neyret, a calibração da cobertura e a fase de Jendersie & d'Eon | Os defeitos (luz pelo deck, ambiente laranja, piscar, blocos, faixa no horizonte) vêm de quatro estruturas (pesquisa 16 §2): a luz de longe por um mapa que começa dentro do deck e cobre ±25 km; três modelos de ambiente somados; três resoluções com quatro históricos; uma marcha que termina a 30–150 km. Cada remendo da R-FIX acrescentou um limiar a esse *pipeline* (pesquisa 12, "Bordas das nuvens"); remendar de novo seria o quinto. O que foi medido contra fotos e testes fica |
| 2 | **Uma fonte para render e física, como hoje:** a densidade do render é função do mapa de clima por camada (cobertura, tipo, deriva) e do ruído; a física lê a mesma cobertura (`LocalCoverage`, turbulência, `IsInCloud`) e, nova, a profundidade óptica vertical por coluna (§3.2), que também serve à visibilidade dentro da nuvem | Regra do dono: física e visual não divergem |
| 3 | **Luz do sol pela camada inteira, a qualquer elevação:** mapas de transmitância das nuvens ao longo do sol em duas cascatas centradas na câmera (perto: 60 km, ~120 m por texel; longe: 400 km, ~1,6 km), cada texel integrando o raio do topo do conjunto de camadas (esfera, curvatura incluída) até abaixo da base mais baixa; além delas, a transmitância analítica da camada pela cobertura do mapa de clima | Corrige a origem dentro do deck e o fim a 25 km (4.12, 4.13 d, 4.15). O Unreal usa o mapa de sombra "Beer" das nuvens (Hillaire 2020) com alcance configurável; o caminho rasante de 60 km pelo deck a 2° de sol precisa da cascata longa |
| 4 | **Espalhamento múltiplo e ambiente por transporte em colunas:** para cada coluna do mapa de clima, uma solução de dois fluxos pela pilha de camadas (fluxo direto e difuso no topo de cada camada, profundidade óptica acima e abaixo do ponto) dá a luz difusa dentro e debaixo de cada camada; as oitavas de Wrenninge ficam para o espalhamento perto da superfície iluminada | A base de um deck espesso é cinza e neutra porque a luz chega difusa pela vertical (Bohren 1987), não pelo caminho do sol; um Cu debaixo de um OVC recebe a luz difusa que o OVC transmite (4.13 d). Substitui o `CloudAmbient` arbitrário e o `ScatteringScale` calibrado num caso só |
| 5 | **Uma reconstrução:** marcha em compute em ½ resolução, **um histórico** em ½ com reprojeção pela profundidade da nuvem e o vento, caixa de variância 3×3 em YCoCg+T. Os *texels* cujo trecho com nuvem começa a menos de ~2 km (perto: a paralaxe a 70–250 m/s faz fantasma com latência) são marchados **todo quadro**; os demais, 1 de 4 por quadro em padrão 2×2 (1/16 dos pixels de tela, como o HZD e o Nubis). As duas escritas vão para o mesmo alvo e o mesmo histórico, com o peso do novo pela idade do *texel* (todo quadro: 1/(n+1) até o piso; 1 de 4: o mesmo, contando só as visitas): não há segundo histórico para o perto. O TAA do quadro trata pixel de nuvem como mundo estático com o movimento que a nuvem escreve | Hoje: ¼ + ½ + segmento próximo + borda + TAA, quatro históricos. Um histórico só, com uma regra só, é o que dá para provar estável |
| 6 | **Composição por pixel na profundidade de cada pixel:** a marcha não para na profundidade de um texel; ela segue até a maior profundidade do bloco 2×2 de tela e guarda, por texel, a radiância, a transmitância total e uma **função de transmitância ao longo do raio** (profundidade óptica acumulada em 4 profundidades); a composição em resolução cheia avalia T e L na profundidade do próprio pixel | Mata os blocos e degraus na silhueta dos prédios e do morro (4.13 a, b, e) sem marcha de borda; é a ideia das transmitâncias por profundidade do *deep shadow map* (Lokovic & Veach 2000) e da OIT por momentos (Münstermann et al. 2018), com 4 nós fixos por raio |
| 7 | **Nuvem até o horizonte:** a marcha vai até a esfera da camada no horizonte (até ~400 km); além de 60 km a camada estratiforme (St, Sc, Ns, As, OVC) é integrada como placa (profundidade óptica média da coluna e radiância difusa da §3.2), os Cu como amostras grossas | A faixa de céu claro entre a base e a curvatura (4.15) |
| 8 | **Meio em *froxels*** (Hillaire 2015, Frostbite; Wronski 2014): volume 160×90×64 alinhado à câmera, fatias exponenciais até 32 km, injetado em compute com nevoeiro, névoa, chuva e neve, colunas de chuva, nuvem a menos de 600 m (dentro da nuvem), feixes dos faróis e luz do sol com a sombra das nuvens (§3.1); reprojeção temporal por *froxel*; integrado; todo passe (opaco, vidro, partículas, lâmpadas, a composição das nuvens) lê um *texel* na sua posição | Substitui a marcha ¼ + *blur* + composição do `AtmosphereRenderer` e o segmento próximo das nuvens; o objeto fino na névoa recebe o meio na sua própria profundidade (sem marcha de tela que deixe cópias); a perspectiva aérea do terreno ganha a sombra das nuvens e o Rayleigh |
| 9 | **Perspectiva aérea do céu limpo em volume** (32³, Hillaire 2020) com a sombra das nuvens no espalhamento simples do sol | Hoje cada passe calcula a sua (o terreno sem Rayleigh e sem sombra de nuvem, pesquisa 16 §2 item 14) |
| 10 | **Ambiente (IBL) de uma fonte, o transporte em colunas:** o especular é o céu limpo e o chão com as camadas na frente, lidas do mapa de colunas no ponto onde cada direção as encontra (`CloudColumnEnvironment`, `Ibl.fx`); o SH difuso é o gêmeo em CPU do mesmo modelo (`CloudColumnRadianceField`, a coluna da sonda e a cobertura local no ponto de encontro); o ambiente da cena (`SkyAmbient`, `GroundAmbient`, a iluminância difusa do fotômetro) é a coluna da câmera (`CloudColumn.ApplyAmbient`) | Remove o céu CIE encoberto do `ApplyCloudCover`, o `CloudEnvironmentField`, o `AmbientUnderClouds` do meio, a fração 0,2 do fotômetro e a marcha do ambiente das nuvens: quatro modelos e a soma dupla (4.12). Medido na fase 0: o mapa de ambiente das nuvens era a causa do laranja |
| 11 | **Disco do sol e da Lua pela transmitância exata:** um raio em compute por quadro pela pilha de nuvens com precisão cheia, sem o piso de 1 % da marcha. *Implementado (peça 2):* `Clouds.fx` `BodySlices`, 64 fatias × 16 amostras por camada com a densidade completa da marcha, somadas pelos próprios pixels do disco (sem passe de redução); o disco (`Sky.fx` `SunDisc`) e a Lua passam a ser desenhados depois da composição das nuvens, só onde o céu aparece (teste de profundidade no plano distante) | 4.12: disco visível pelo Cb |
| 12 | **O fork estende o que faltar:** `RWTexture3D` e imagens 3D de armazenamento, *dispatch* indireto se a injeção precisar, *subgroup* para a redução do SH; um documento por mudança em `monogame/issues/`, *repro* em `monogame/runtime/repro`, versão da interface do runtime | O fork é nosso (líder, 2026-10-16) |

Incertezas:
- **Custo da cascata longa com sol rasante:** 256² texels × 64 passos por 400 km; amortizada em 8 quadros [est: 0,1 ms
  por quadro]; medir.
- **Quatro nós de profundidade óptica por raio** bastam para silhuetas de prédio contra Cu? A métrica é o erro de
  borda contra a referência *supersampled* (`cloudedges.py`); se não bastar, 8 nós (mais 1 alvo RGBA16F).
- **Raios dentro do deck espesso** (chuva sob Ns a 1 500 ft, 4.14): a parte perto da câmera vai para os *froxels*;
  a transição de 600 m entre *froxel* e marcha precisa ser contínua (teste dentro da nuvem em movimento).
- **Brilho absoluto da base:** a solução de dois fluxos dá a irradiância; a radiância da base depende da fase das
  oitavas perto da superfície. Calibrar contra as fotos de `overcast-noon-ground` e `rain-under-nimbostratus-air`
  (razão base/horizonte, cromaticidade), não contra a *build* anterior.

## 1. O que existe (lido no código em 2026-10-16)

- `Engine/Graphics/Clouds/CloudRenderer.cs` (1 292 linhas) e `Shaders/Passes/Clouds.fx` (1 481): marcha por camada
  (um *draw* por camada e sentido), ¼ de resolução com rotação 2×2, reconstrução em ½ (`PS_Temporal`), segmento próximo
  em ½ com *blur* e histórico (`PS_NearMedium`, `PS_NearBlur`, `PS_NearTemporal`), composição em resolução cheia com
  marcha de borda (`CompositeColor`, `EdgeFill`), movimento das nuvens para o TAA (`CloudMotion`), fusão de
  profundidade (`PS_DepthMerge`), mapa de sombra Beer de 50 km em 8 faixas (`PS_Shadow`), mapa de ambiente
  (`PS_CloudEnvironment`).
- Luz: cone de 1–3 amostras + mapa de sombra + amostra a 3 km (`LightOpticalDepth`), oitavas de Wrenninge com a
  mais funda em `1/(1 + kτ)`, ambiente `CloudAmbient`, Beer-Powder, fase HG + Draine.
- `Engine/Graphics/Atmosphere/AtmosphereRenderer.cs` e `Atmosphere.fx`: marcha ¼ (8–16 amostras), *blur*, composição.
- `Engine/Graphics/Atmosphere/WeatherVisuals.cs` (céu encoberto CIE e ambiente), `Lighting/CloudEnvironmentField.cs`,
  `Lighting/EnvironmentLighting.cs` (SH na CPU).
- Física: `Environment/Weather/CloudLayers.cs` (`LocalCoverage`, `IsInCloud`, `FieldOffset`),
  `Turbulence/CloudTurbulence.cs`.
- Custos (GTX 1050 Ti, 1600×900, pesquisa 12): nuvens 1,1–2,6 ms, meio 1,0–1,8 ms.
- Medidas da fase 0: piscar de 781 ppm no céu da cena `core-p-realwx-sbrj` (vídeo do dono: 774; critério 46).

## 2. Fontes

| Fonte | Uso |
|---|---|
| A. Schneider, N. Vos, "The Real-time Volumetric Cloudscapes of Horizon Zero Dawn", SIGGRAPH 2015 Advances | ruído Perlin–Worley, mapa de clima, marcha 1/16 com reconstrução |
| A. Schneider, "Nubis: Authoring Real-Time Volumetric Cloudscapes with the Decima Engine", SIGGRAPH 2017 Advances | cobertura, bigorna, ambiente pela altura |
| A. Schneider, "Nubis, Evolved", SIGGRAPH 2022 Advances (PS4: 960×540, 6 amostras de luz, 60–90 de visada, ≤ 4 ms; *buffer* de distância da nuvem para a reprojeção; perspectiva aérea pela distância média ponderada pela opacidade); "Nubis³" (Nubis Cubed), SIGGRAPH 2023 Advances (luz por voxel com densidade somada, −40 %; marcha adaptativa por SDF; render perto/longe em duas resoluções; raios dentro da nuvem) | voo através das nuvens, passos adaptativos, luz amortizada |
| S. Hillaire, "Towards Unified and Physically-Based Volumetric Lighting in Frostbite", SIGGRAPH 2015 Advances | *froxels*, integração conservativa de energia |
| S. Hillaire, "Physically Based Sky, Atmosphere and Cloud Rendering in Frostbite", SIGGRAPH 2016 Course | oitavas, sombra das nuvens, ambiente |
| S. Hillaire, "A Scalable and Production Ready Sky and Atmosphere Rendering Technique", EGSR 2020; e as nuvens volumétricas do Unreal (SIGGRAPH 2020 Course) | perspectiva aérea em volume, mapa de sombra Beer das nuvens |
| F. Bauer, "Creating the Atmospheric World of Red Dead Redemption 2", SIGGRAPH 2019 Advances | reconstrução temporal, sombras de nuvem, raios de luz |
| M. Wrenninge et al., "Oz: The Great and Volumetric", SIGGRAPH 2013 Talks | oitavas de espalhamento múltiplo |
| J. Jendersie, E. d'Eon, "An Approximate Mie Scattering Function for Fog and Cloud Rendering", SIGGRAPH 2023 Talks | fase (mantida) |
| Y. Zhang et al., *Frostnova* (UPenn CIS 5650, 2023), Nubis³ em Vulkan, sem licença declarada (`references/Frostnova`, só leitura) | implementação de estudo do Nubis³: grade de luz em voxel (−30 a −40 % do tempo, segundo o autor), marcha perto/longe em duas resoluções; lida para o custo das nuvens, não como modelo |
| D. Sakmary, "Real-time Rendering of Atmosphere and Clouds in Vulkan", CESCG 2023 | contraexemplo medido: Hillaire 2020 + Schneider 2015 marchando cada pixel sem reconstrução temporal custa 11,6 ms de nuvem na GTX 1080 a 1080p e 43,7 ms na GTX 1050 *mobile*; confirma a reconstrução de 1/16 da §0 item 5 |
| E. Heitz, F. Neyret, "High-Performance By-Example Noise using a Histogram-Preserving Blending Operator", HPG 2018 | ladrilhamento (mantido) |
| C. Bohren, "Multiple scattering of light and some of its observable consequences", Am. J. Phys. 55 (1987) | dois fluxos: T = 1/(1 + ¾(1 − g)τ) |
| T. Lokovic, E. Veach, "Deep Shadow Maps", SIGGRAPH 2000; C. Münstermann et al., "Moment-Based Order-Independent Transparency", I3D 2018 | função de transmitância por raio |
| B. Wronski, "Volumetric Fog", SIGGRAPH 2014 Advances (Assassin's Creed IV) | *froxels* com reprojeção |
| CIE S 011/E:2003 (céus padrão); Moon & Spencer 1942 | conferência do céu encoberto (só como verificação da solução de colunas) |
| Fotos de `data/cache/reference-photos` (`SOURCES.md`) | aceite |

## 3. Modelo

### 3.1 Transmitância do sol pela pilha de camadas

Para um ponto p e a direção do sol s, `T_sol(p) = exp(−∫ σ(p + t·s) dt)` sobre a pilha inteira. Duas cascatas
ortográficas ao longo de s, centradas na câmera com *snap* de texel: perto 512² sobre 60 km, longe 256² sobre 400 km
(a extensão a cobrir ao rumo do sol é z_topo/tan e: 86 km com topos a 3 km e o sol a 2°). Cada texel parte da esfera
do topo da camada mais alta **no ponto onde o raio a cruza** (não de um plano a uma distância fixa) e marcha até sair
por baixo da base mais baixa, com passos proporcionais ao caminho na camada (o caminho rasante de 2° num deck de 2,5 km
tem ~70 km). Uma frente de profundidade só não representa duas camadas (Hillaire 2020): cada cascata é um *array* com
**um mapa Beer por camada** (distância à primeira nuvem da camada, extinção média depois dela, profundidade óptica
máxima; R11G11B10F ou RGBA16F), e a transmitância de um ponto é o produto das camadas acima dele no raio do sol. Nada
de ESM: a lei de Beer com σ constante leva receptores distantes a zero com o sol baixo (Hillaire 2020; RDR2 usava ESM).
O *blur* bilateral vale para a extinção e a profundidade óptica, nunca para a frente.
*Implementado (peça 2):* um atlas RGBA32F (4 mapas de camada lado a lado por cascata, a cascata longe embaixo; 2 048 ×
768, dois para o *double buffer*, reconstruído em 16 faixas, uma por quadro): o lugar da entrada do raio na pilha, medido ao longo do sol
a partir do plano do centro da cascata, chega a centenas de km com o sol rasante, e meia precisão daria 0,25 km de erro
(≈ 7 de profundidade óptica num Cb); a cascata longe cobre 800 km (±400 km, além do horizonte visto de 12 km, 391 km),
de modo que todo ponto visível fica dentro dela e a fórmula de fora das cascatas não é necessária até o FL 400.
Fora das duas cascatas: `T = Π_camadas [(1 − c) + c·exp(−τ̄_c / μ_s)]`, c e τ̄_c do mapa de clima no ponto onde o raio
cruza a camada. Lido por: a luz das nuvens (além do cone de 1–3 amostras), o chão, o avião, o meio, os rastros.

### 3.2 Transporte em colunas (luz difusa e ambiente)

Numa grade 256² centrada na câmera (200 km; 800 m por célula) e por camada (até 4 volumétricas + cirro):
- profundidade óptica vertical média τ_v da camada na célula (cobertura × σ̄ do tipo × espessura), e a cobertura c;
- de cima para baixo, com o sol a μ₀ e o céu limpo acima da pilha: fluxo direto `F_dir = μ₀E₀·T_sol` e difuso
  descendente `F_↓` no topo de cada camada; através da camada, dois fluxos para placa com albedo de espalhamento 1 e
  g = 0,85 (T_dif = 1/(1 + ¾(1 − g)τ_v), R = 1 − T_dif, com a parte do sol direto convertida em difuso), média por
  célula de céu limpo e nuvem pela cobertura; o chão (albedo da superfície) devolve `F_↑`;
- saída por célula e camada: `F_↓` e `F_↑` no topo e na base, e a profundidade óptica acima de cada altura.

Dentro da nuvem a radiância difusa num ponto à altura h: `L_amb = (F_↓(h)·w_↓ + F_↑(h)·w_↑)/π` com F interpolado
pela profundidade óptica acima do ponto; isto é o ambiente e o termo de espalhamento múltiplo profundo. A oitava 0 (sol
direto pelo cone + §3.1) e as oitavas 1–2 de Wrenninge ficam para a casca iluminada. A física lê τ_v da célula para
a visibilidade dentro da nuvem (§4).

### 3.3 Marcha

Compute, em duas partes como no Nubis³ (Schneider 2023: abaixo de 200 m a 480×270, acima a 960×540, ≈ 50 % mais
barato): **perto** (até ~2 km, onde a paralaxe a 70–250 m/s é grande e uma latência de 4 quadros fantasma) marchado
**todo quadro** em ¼ de resolução; **longe**, ½ resolução, 1 de 4 *texels* por quadro em padrão 2×2 (sequência de 4),
*jitter* dentro do *texel* por ruído azul espaço-temporal (Wolfe et al. 2022); passos que crescem com a distância como
hoje e, nas regiões vazias, passo pelo campo de distância grosso da cobertura (o ganho de 4,2 → 1,3 ms do Nubis
Evolved); as camadas atravessadas **em um só raio** na ordem da distância (sem um *draw* por camada). O avião
(profundidade de poucos metros) fica fora da marcha e é composto pela sua profundidade de resolução cheia. A amostra: densidade (ruído + cobertura, mantidos), luz = sol·T_cone·T_§3.1·fase(oitavas) +
L_amb(§3.2). Termina com T < 10⁻³ e grava T = 0 se a profundidade óptica restante estimada (τ̄ da coluna) passar de 7.
Limite: a profundidade máxima da cena no bloco 2×2 de tela; além de 60 km, as camadas estratiformes por placa (§0
decisão 7). Saída por *texel*: L (RGB), T, a distância representativa (média ponderada) para a reprojeção, e τ em 4
distâncias ao longo do raio (do início ao fim do trecho com nuvem), RGBA16F.

### 3.4 Reconstrução

Um histórico em ½: reprojeta pela distância representativa e o vento do campo; caixa YCoCg+T 3×3 dos *texels*
marchados neste quadro; peso do novo ~ 1/4 parado, mais com movimento; rejeição por desoclusão pela profundidade de tela
do bloco. Os 4 nós de τ são reprojetados e misturados junto.
**Como ficou (2026-10-16):** um *texel* por bloco de 4×2 por quadro (1 em 8, ordem de Bayer); a marcha extra
(`MarchNeed`) só nos quadros com uma camada a menos de 500 m, um salto da câmera ou a vista girando; a mistura por visita
`TemporalBlend` × 8/4 = 0,4 (metade parado), sem ganho por movimento; a caixa e o puxão espacial só com os vizinhos que
veem as mesmas nuvens (o *span* de cada um contra o do *texel*); histórico bilinear; os segmentos além de 5 km com até
metade dos passos.

### 3.5 Composição

Resolução cheia, um passe: para o pixel na profundidade d, reconstrói `τ(d)` pelos 4 nós (linear por partes),
`T(d) = exp(−τ(d))`, e a radiância até d como `L·(1 − T(d))/(1 − T_total)`; bilinear entre os 4 *texels* de ½ em
volta, sem casamento de profundidade. O meio (§3.6) é aplicado depois, por pixel. O movimento das nuvens para o TAA é
escrito como hoje (opacidade de resolução cheia).

*Implementado (peça 3), com o que mudou do texto acima e por quê (medido na GTX 1050 Ti):*
- *pixel shaders* em vez de *compute*: o resultado é o mesmo e o fork ainda não tem a fila assíncrona (V1 §9); a marcha
  agendada roda na grade dos blocos 2×2 (`PS_March`, um *texel* por bloco: marcar 1 de 4 *texels* no lugar deixava três
  *lanes* de cada *warp* paradas e custava como marchar todos, 6× a antiga), e a extra (`PS_MarchExtra`) só onde o
  *stencil* marcou (`PS_MarchNeed`): um *shader* do tamanho da marcha saindo cedo custava 0,3–0,8 ms;
- marchado todo quadro onde a primeira nuvem do histórico está a menos de 500 m (não 2 km: a 2 km a cabine sobre os topos
  de Cu marchava ~4 ms a mais); além disso a reprojeção pela distância da nuvem leva a paralaxe;
- a marcha termina com T < 0,01 e grava T = 0 (não 10⁻³): abaixo de 1 % nem o fundo nem a nuvem além somam algo visível,
  e os discos têm a transmitância exata; ir até 10⁻³ custava metade a mais de passos dentro da nuvem;
- os 4 nós guardam as **distâncias** em que T cai a 0,75, 0,5, 0,25 e 0,05 (`Atmosphere/CloudNodes.hlsli`), entre a
  primeira e a última nuvem: τ exato nos nós e linear entre eles;
- o limite é a superfície mais distante em 4×4 pixels em volta do bloco (estável sob o *jitter*); a distribuição dos nós e
  o *span* do histórico são lidos no *texel* mais próximo (misturar a cabine a 2 m com nuvem a 3 km fazia uma nuvem a
  0,5 km, marchada todo quadro em toda borda de janela);
- o nível de detalhe do ruído é o da grade de ½ (450 linhas a 900): `--cloud-reference 450`;
- luz: espalhamento simples e duas oitavas de Wrenninge (`ScatteringScale` 2,5, calibrado pelo deck) mais a luz difusa da
  coluna; a névoa em frente de cada trecho é a `RelitInScatter`, a mesma da cena.

### 3.6 Meio em *froxels*

160×90×64, fatias exponenciais de 1 m a 32 km (a primeira fatia acompanha o plano próximo da cabine). Injeção:
extinção e espalhamento de névoa seca (o aerossol do céu), nevoeiro (topo exponencial e manchas), chuva e neve (pelo
`AtmosphericMedium`), colunas de chuva dos Cb/TCu (pelo mapa de clima), nuvem a menos de 600 m (a mesma densidade da
§3.3), fumaça e rastros próximos (§3.8); luz: sol × T_sol(§3.1) × fase, ambiente do SH (§3.7), luzes locais do *grid*
(feixes dos faróis). Reprojeção temporal por *froxel* com *jitter* em Z. Integração front-to-back num volume
(radiância acumulada, transmitância). Todo passe aplica `L·… + cor·T` lendo o volume na sua posição de tela e
profundidade. Além de 32 km, a perspectiva aérea de céu limpo (§3.7) com a sombra das nuvens.

### 3.7 Céu, perspectiva aérea e ambiente

Volume de perspectiva aérea 32×32×32 (Hillaire 2020) com o espalhamento simples do sol × T_sol. Mapa octaédrico do
ambiente: céu limpo e chão com as camadas na frente, cada uma com a luz que a coluna diz sair dela no ponto onde a
direção a encontra (a base vista de baixo, F↓/π da parte nublada; o topo visto de cima, F↑/π), a cobertura local ali,
a névoa na frente e a transmitância direta da parte nublada; refeito com o mapa de colunas (a cada 30 quadros ou com
camadas novas), prefiltrado como hoje. O SH difuso é o mesmo modelo na CPU (`CloudColumnRadianceField`, a coluna da
sonda), sem leitura de volta. Sem `ApplyCloudCover`, `CloudEnvironmentField` nem `AmbientUnderClouds`.
Implementado (peça 1): `Engine/Graphics/Clouds/CloudColumn.cs`, `Clouds.fx` `PS_Column`,
`Atmosphere/CloudColumn.hlsli`, `Ibl.fx`, `Engine/Graphics/Lighting/CloudColumnRadianceField.cs`,
`Environment/Weather/CloudColumnTransport.cs`, testes `CloudColumnTransportTests`.

### 3.8 Rastros e fumaça como volume (com a V1 §5)

Os segmentos dos rastros (estado da V1 §5) entram: perto (< 32 km) nos *froxels* como densidade; longe, como
cápsulas com a integral analítica da gaussiana elíptica; as duas formas com T_sol, perspectiva aérea e o mapa de
sombra (os rastros sombreiam o deck e o chão).

## 4. Entradas e saídas, dependências, frequência

| Entrada | De onde | Frequência |
|---|---|---|
| Camadas, mapa de clima, deriva | `WeatherSnapshot.Clouds` (`CloudLayers`, `CloudWeatherMap`) | por quadro |
| Meio (névoa, nevoeiro, precipitação) | `WeatherSnapshot.Medium` | por quadro |
| Sol, tabelas do céu | `SkyLighting` | por quadro |
| Profundidade linear, movimento | `HdrTargets` | por quadro |

| Saída | Para quem |
|---|---|
| T_sol (cascatas) | nuvens, terreno, cidade, pavimento, avião, meio, rastros (substitui `CloudShadow`) |
| Transporte em colunas (τ_v, F_↓, F_↑) | nuvens, meio; a física (`CloudLayers.VerticalOpticalDepth`, nova, CPU, a mesma fórmula) |
| Volume do meio | todo passe de cena |
| SH e mapa do ambiente | `EnvironmentLighting` (substitui a projeção na CPU) |
| Transmitância do disco do sol e da Lua | `SkyRenderer`, `CelestialRenderer`, `LensFlare` |

Grafo de projetos: tudo no `Engine` e no `Environment` (a coluna para a física), sem aresta nova. Fork: `RWTexture3D`
e imagem 3D de armazenamento (`monogame/issues/013`), *subgroup* na redução (se o processador de efeitos exigir).

## 5. Limites de validade

- Camadas planas e esféricas como hoje; convecção com ciclo de vida é a B4.
- O transporte em colunas é horizontal-homogêneo por célula de 800 m (aproximação de coluna independente, IPA); as
  bordas de Cu isolados usam o cone de luz.
- Nevoeiro e precipitação do `AtmosphericMedium`; aerossóis por espécie são a B6.

## 6. Critérios de aceite e testes

Cada critério é medido contra as fotos de referência da mesma condição (`tools/parity/refphoto.py`, regiões nomeadas)
nas cenas `@core` e `@matrix`, com recortes 2× antes/depois ao lado das fotos:
1. **4.12** (`core-p-overcast-lowsun-sbgr`, `core-p-rain-sunrise-sbrj`, `core-p-storm-lowsun-sbrj`): sob deck com
   τ_v > 10, irradiância direta no chão e no avião ≤ a transmitância de Beer pela coluna; disco do sol invisível
   (luminância na posição do disco ≤ a da base em volta); cromaticidade do ambiente debaixo do deck dentro da faixa das
   fotos de `overcast-lowsun-ground` (CCT e x,y), não a do sol baixo; pista molhada reflete o cinza da base.
2. **4.13** (`core-p-realwx-sbrj`): piscar ≤ 46 ppm no céu e no quadro, sem a pista; sem degraus e manchas em bloco
   (`cloudedges.py`, erro de borda ≤ o da referência *supersampled* + 10 %); sem arcos (energia da banda das cascas no
   nível da varredura de 2026-10-14); Cu sob o OVC com a luz difusa do OVC (razão Cu/base do OVC na faixa da foto de
   `cumulus-under-overcast`); a prévia do menu a 60 fps no preset do dono.
3. **4.7:** base dos Cu / céu ao lado na faixa 0,62–0,88 (foto de Corfidi) e nas fotos de `scattered-cumulus-ground`,
   com o contraste no cruzeiro mantido (p95/p5 1,55 ± 0,1 da foto).
4. **4.2:** erro plano do deck no cruzeiro contra a referência *supersampled* < 7,8.
5. **4.3:** cor por limbo do disco a 0,5° (transmitância por limbo).
6. **4.14** (com o meio, `core-f-rain-sbrj`): luminância relativa base/chão/horizonte e contraste dentro da faixa das
   fotos de `rain-under-nimbostratus-air`; estrutura na base (variância espacial da luminância na base dentro da faixa
   das fotos).
7. **4.15** (`core-f-rain-sbrj`, `core-x-rain-climb-sbrj`): nenhuma faixa nem traço no horizonte (perfil de luminância
   por linha na coluna do horizonte, monótono como nas fotos de `above-overcast-horizon`).
8. **Energia:** deck uniforme de Sc (τ 30, sol 60°): R + T ≥ 0,95 com R 0,68 ± 0,03 e T 0,28 ± 0,03 (dois fluxos),
   agora a qualquer elevação do sol (teste de 2° a 90°).
9. **Física:** `IsInCloud` e a visibilidade dentro da nuvem iguais à densidade do render nos mesmos pontos (teste que
   amostra os dois).
10. **Custo** (GTX 1050 Ti, High, 1600×900): nuvens + meio ≤ 3,5 ms nas cenas de nuvem do `@core` (hoje 2,1–4,4 ms
    somados), ≤ 4 ms em tempestade.
11. **Temporal em movimento:** `ghosts-cloud`, `ghosts-fog`, `core-f-scattered-motion`, `core-f-haze-dusk-trail`
    sem piora; `--check-flicker` ≤ 46 ppm nas cenas paradas.
12. **Nevoeiro de dia** (`m-p-fog-day`; regiões medidas em 2026-10-16 nas fotos de `fog-airport` tiradas dentro de
    nevoeiro denso de dia, `It_was_a_wonder…` e `The_runway_lights…`, com `refphoto.py measure`, céu
    `[0.1, 0.05, 0.9, 0.3]`, nevoeiro no nível `[0.1, 0.4, 0.9, 0.5]`, chão velado `[0.05, 0.6, 0.45, 0.67]`): cor do
    nevoeiro xy (0,310–0,313, 0,328–0,334), 6 470–6 610 K, b/r 0,99–1,03; céu/nevoeiro no nível 1,23–1,29 (o nevoeiro é
    mais claro olhando para cima); chão velado/céu 0,57–0,58. Na cena (céu `[0.46, 0.11, 0.98, 0.28]`, nível
    `[0.80, 0.42, 0.98, 0.50]`): 2026-10-16 xy (0,312, 0,328), 6 543 K, b/r 1,01; céu/nível 1,22 (o `main` 7 300 K,
    b/r 1,19, 0,90); o chão perto da câmera não é velado e não se compara com o das fotos.

Testes novos: `CloudTransmittanceTests` (cascatas contra a integral de referência em CPU a 2°, 10°, 60°),
`CloudColumnTransportTests` (dois fluxos contra Bohren e a soma de camadas), `CloudFieldConsistencyTests` (render ×
física), `FroxelMediumTests` (integração contra a forma fechada do nevoeiro exponencial).

## 7. Prioridade, custo e fases

**Caminho por capacidade do dispositivo** (dono, V1 §9 item 9): a GTX 1050 Ti é o piso, não o teto. O fork expõe as
capacidades do Vulkan como API; na partida o render escolhe o caminho: o mapa de colunas, os *froxels* e a marcha vão
para a fila de compute assíncrona onde ela existe (no Pascal, a fila gráfica); a marcha usa fp16 onde ele medir ganho;
os *presets* altos ganham distância e resolução (células menores, mais passos, a marcha perto em ½). Os dois caminhos
dão a mesma imagem dentro da tolerância do `@core`.

**Peças da N1.1, cada uma o código final do desenho, com o código antigo que ela substitui apagado na mesma *commit*,
na ordem que tira primeiro os defeitos visíveis** (decisão do líder, 2026-10-16):
1. ambiente de uma fonte e transporte em colunas (§3.2, decisão 10): tira o laranja da 4.12; apaga o
   `CloudEnvironmentField`, o `ApplyCloudCover`, o `AmbientUnderClouds` e a marcha do ambiente das nuvens;
2. cascatas de transmitância (§3.1) e a transmitância exata do disco do sol (decisão 11): o disco pelo Cb, a luz longe;
3. marcha nova, uma reconstrução, composição por pixel (§3.3–§3.5): piscar, blocos e degraus da 4.13; apaga as
   passadas ¼/½/perto/borda de hoje.

**Seguimentos registrados no fim da N1.1 (2026-10-16), para a N1.2:**
- **Gotas por meio** (Jendersie & d'Eon 2023, https://research.nvidia.com/labs/rtr/approximate-mie/): feito na N1.1 o
  diâmetro por camada, 2 rₑ do gênero (`CloudTypeProfile.EffectiveRadius`, o mesmo da extinção: St 12 µm, Cu 16 µm,
  Cb 20 µm), parâmetros por camada na CPU, sem custo na marcha. Falta: (1) rever os raios efetivos contra medidas
  publicadas (Miles et al. 2000 para estratiformes; espectros de gota de cumulus, 20–30 µm de diâmetro) e citar cada
  valor; (2) o nevoeiro, a névoa úmida e a névoa seca com gotas abaixo de 5 µm usam hoje uma fase de Schlick com g fixo
  (`WeatherField.hlsli` `FogPhase`); o artigo publica ajustes para diâmetros menores (faixas a confirmar no PDF e no
  suplemento, não verificadas aqui: a página não traz as fórmulas), a usar no meio perto do chão, com testes contra os
  valores do artigo.
- **Custo** (critério 10): a marcha de ½ resolução com ¼ dos *texels* por quadro faz 4× os raios da marcha antiga de ¼
  (90 k contra 22,5 k por quadro), e os passes fixos (reconstrução, composição, `MarchNeed`, fusão de profundidade) somam
  ≈ 1,3 ms. Candidatos medidos depois: a grade de luz em voxels do Nubis³ (Schneider 2023; `references/Frostnova`, sem
  licença, só a técnica: o autor relata 30–40 % do tempo) no lugar das amostras do cone, e a marcha em duas resoluções
  (perto em ½, longe em ¼). **Feito 2026-10-16:** 1 em 8 (45 k raios), a marcha extra só quando precisa, os segmentos
  longe com até metade dos passos (além de 3 km, metade a 15 km), as cascatas em 128 faixas e a leitura da marcha extra
  só onde marcada. A/B intercalado (três pares, média da seção Clouds, ms; o `main` não tem a mediana): chuva 1,190–1,197
  (`main` 1,364–1,368), subida 1,265–1,268 (1,510–1,514), Cu em órbita 2,094–2,102 (2,224–2,225, uma corrida do `main`
  carregada 2,834), tempestade 1,592–1,610 (1,618–1,624), cabine 1,850–1,872 (2,402–2,409). A grade de luz do Nubis³ fica
  para quando o custo voltar a apertar. **2026-10-17, depois da correção do movimento** (sem o puxão espacial, caixa e
  mistura em movimento rápido), A/B intercalado de novo: Cu em órbita 2,092–2,094 (`main` 2,219–2,225), tempestade
  1,592–1,601 (1,617–1,620), cabine 1,827–1,866 (2,410–2,411), chuva 1,192–1,197 (1,363–1,365), subida 1,262–1,263
  (1,514–1,521).
- **Estabilidade em movimento rápido** (FECHA 4.13, 2026-10-17): na órbita a 20°/s a mudança que sobra depois de
  compensar o movimento (registro de fase por *tile*) caiu de 14 600–15 460 para 1 264–1 560 ppm; o `main` fica em
  516–655. O histórico bilinear perde para o Catmull-Rom nesse resíduo (943), mas o Catmull-Rom sobe a cabine acima do
  `main` (1 820–1 860 ppm). A seguir: um histórico mais nítido que não afie o ruído nas bordas dos montantes (Catmull-Rom
  com a caixa de recorte só onde o *span* casa, ou a referência `--cloud-reference` com histórico no mesmo caminho de
  câmera como métrica de aceite). Medido em 2026-10-17: a densidade não é a causa (um em quatro enquanto a vista gira:
  1 124 ppm, 2,61 ms contra 2,22 do `main`, não ficou); sem AA a saída das nuvens já é 2,5–3× a do `main` (7 964 contra
  3 139 ppm): a causa está na mistura do histórico (amostra crua por visita contra o "atual" interpolado do `main`).
- **Encoberto ao sol baixo:** debaixo do St OVC do *preset* (τ ≈ 20) o transporte em colunas deixa passar 50 % da luz
  global limpa a 10° de sol (fotos de encoberto espesso: ~10 %), e o feixe quente pesa na cor (deck 5 990 K contra
  6 400–7 300 K das fotos). A medir: o δ-Eddington da coluna em μ₀ = 0,17 contra a referência de Bohren/adding.
  **2026-10-16:** o transporte confere com Bohren; a causa era a extinção do St (LWC 0,14 g/m³, o fundo da faixa), agora
  LWC 0,25 g/m³ (σ 0,0625 m⁻¹, τ 36): chão/topo 0,221 → 0,154. A cor: a nuvem transmitia em cinza a luz quente do topo;
  agora a transmissão difusa azula com a espessura, T(λ) ∝ λ^−c (Lee & Hernández-Andrés 2005, `TransmissionTint`): luz
  no chão 5 931 → 6 535 K, deck 6 616–6 703 K (FECHA 4.12). Falta citar o LWC e o rₑ de cada gênero contra medidas
  (Miles et al. 2000) e medir a profundidade óptica dos grupos do artigo (c por τ foi inferido pela Eq. 2 dele).

Primeira frente da entrega de render (pedido do dono: 4.12 e 4.13 primeiro).
- **N1.1** (incremento 1): §3.1, §3.2, §3.3, §3.4, §3.5, §3.7 (ambiente e SH na GPU) e o disco do sol: 4.12, 4.13,
  4.7, 4.2, 4.3, parte das nuvens da 4.15. Fork: `RWTexture3D` (para a N1.2) e imagens 3D já nesta.
- **N1.2** (incremento 2): §3.6 e a perspectiva aérea em volume (§3.7), sombra das nuvens no terreno, chuva e
  nevoeiro, rastros como volume (§3.8 com a V1 §5): 4.14, 4.15, colunas de chuva, raios dentro da nuvem (V1 §7).

## 8. Arquivos que mudam ou nascem

```
src/WingSim.Engine/Graphics/Clouds/CloudRenderer.cs           reescrito (orquestração dos passes novos)
src/WingSim.Engine/Graphics/Clouds/CloudShadowCascades.cs     §3.1 (novo)
src/WingSim.Engine/Graphics/Clouds/CloudColumnTransport.cs    §3.2 (novo; a fórmula da CPU partilhada com o Environment)
src/WingSim.Engine/Graphics/Atmosphere/MediumVolume.cs        §3.6 (novo; substitui AtmosphereRenderer)
src/WingSim.Engine/Graphics/Atmosphere/AerialPerspectiveVolume.cs §3.7 (novo)
src/WingSim.Engine/Graphics/Lighting/EnvironmentLighting.cs   SH na GPU; sai CloudEnvironmentField
src/WingSim.Engine/Graphics/Atmosphere/WeatherVisuals.cs      sai o céu CIE encoberto
src/WingSim.Environment/Weather/CloudLayers.cs                VerticalOpticalDepth, a coluna da física
src/WingSim.Shaders/Passes/Clouds.fx                          reescrito (compute)
src/WingSim.Shaders/Passes/Medium.fx                          novo (substitui Atmosphere.fx)
src/WingSim.Shaders/Atmosphere/CloudShadow.hlsli, Medium.hlsli, AerialPerspective.hlsli
monogame/runtime, monogame/framework, monogame/pipeline       RWTexture3D, imagem 3D de armazenamento (issues/013)
tests/WingSim.Tests/Clouds/*                                  §6
tools/parity                                                  refphoto.py, regiões das cenas
docs/CODEMAP.md, ARCHITECTURE.md, READMEs do Engine, Environment e Shaders, pesquisa 11, 12, 13, 16, backlog 08, FECHA
```
