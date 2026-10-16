# 16. Auditoria do render contra a realidade (2026-10-16)

Pedido do dono, pelo líder: revisar o *pipeline* de render de ponta a ponta e levá-lo à régua do MSFS 2024 **medida
contra a realidade**: fotografias reais da mesma condição, nunca a *build* anterior. A *build* anterior serve só
para conferir que nada regrediu (`tools/parity/compare.py`). Esta auditoria é a fase 0 da frente de render. Ela traz:
- a lista ordenada do que está fisicamente errado ou abaixo da régua, área por área, com a evidência;
- a decisão sobre nuvens, nevoeiro e fumaça (reescrever, [N1](14-specs/N1-nuvens-e-meio-participante.md));
- o conjunto de fotos de referência e a matriz de cenas (§10);
- o plano de entrega (§11).

As frentes novas estão em [14-specs/N1](14-specs/N1-nuvens-e-meio-participante.md) (nuvens e meio participante) e
[14-specs/V1](14-specs/V1-paridade-visual.md) (paridade visual). Os defeitos da FECHA §4–§6 estão citados pelo número.

Método:
- leitura integral dos arquivos de cada área (`src/WingSim.Engine/Graphics/**`, `src/WingSim.Shaders/**`, o fork em
  `monogame/`), por quatro auditorias paralelas, cada uma com os arquivos inteiros;
- reprodução das cenas do dono na matriz nova (§10), com o tempo real **congelado** do vídeo de SBRJ;
- as medidas de cada linha estão na própria linha. **[H]** marca hipótese ainda não medida; ela é medida antes de
  qualquer correção (regra do dono).

## 1. Resumo: o que mais pesa

| # | Defeito estrutural | Efeito visível (relatos do dono) | Destino |
|---|---|---|---|
| 1 | A luz das nuvens e do mundo debaixo delas não "vê" a camada inteira até o sol: o mapa de sombra das nuvens começa a `(topo − câmera + 1 km)/max(sen h, 0,1)` do centro, cobre ±25 km e esvanece; depois disso vale uma amostra a 3 km, só da própria camada; e o espalhamento múltiplo profundo difunde ao longo do raio do sol | sol baixo "atravessando" o encoberto (4.12, pelo item 2), Cu iluminados sob o OVC (4.13 d), chão e mar ao longe ao sol sob o deck (4.14, faixa branca da 4.15) | N1 |
| 2 | O ambiente (IBL) sai de três modelos que se somam: o céu CIE encoberto (`WeatherVisuals.ApplyCloudCover`), a correção analítica das camadas (`CloudEnvironmentField`, transmitância fixa 0,2) e o mapa de nuvens da GPU, cuja base do deck é iluminada pelo sol rasante através da oitava funda (**medido**: sem esse mapa no especular a pista vai de 2 059 K a 6 927 K, §2) | pavimento e avião laranja sob o encoberto (4.12) | N1 |
| 3 | Reconstrução das nuvens em três resoluções e quatro históricos (marcha ¼, reconstrução ½, segmento próximo ½ com *blur*, composição cheia com marcha de borda, mais o TAA do quadro com regras de nuvem) | 781 ppm de piscar no céu do vídeo congelado (critério 46), manchas em bloco e degraus no horizonte, bordas tremendo (4.13) | N1 |
| 4 | A marcha das nuvens termina em `clamp(4/β_névoa, 30 km, 150 km)` | o deck acaba antes do horizonte: faixa de céu claro entre a base e a curvatura (4.15) | N1 |
| 5 | Exposição da cabine medida com a luz **de fora**: leitura incidente = iluminância horizontal externa, peso 0,75 de dia, para qualquer câmera | cabine 4,5–6,5 *stops* escura (4.16) | V1 §2, FECHA 4.16 |
| 6 | Rotação do filtro de sombra (PCSS/PCF) fixa por pixel: IGN da posição do pixel com a matriz com *jitter*, que projeta o fragmento sempre no centro do pixel | granulado parado na penumbra do sol pelas janelas (4.11) | FECHA 4.11 |
| 7 | Todo passe opaco escreve `SV_Depth` (profundidade log): sem *early-Z* em lugar nenhum | cabine sobre SP 22,6 ms (5.1), terreno 4–6 ms (5.3) | V1 §9 (Z reverso no fork) |
| 8 | Para-brisa: um campo de "gotas" coladas à tela, 8–19 px, opacas a 0,92 | "um monte de bolha horrível" | V1 §4 |

## 2. Nuvens, nevoeiro, fumaça (decisão: reescrever, [N1](14-specs/N1-nuvens-e-meio-participante.md))

O dono suspeita que o desenho atual está errado na raiz. A auditoria confirma, com evidência no código e na medida.

**Iluminação** (`src/WingSim.Shaders/Passes/Clouds.fx`, `src/WingSim.Engine/Graphics/Clouds/CloudRenderer.cs`):
1. **O mapa de sombra começa dentro do deck com o sol baixo.** `CloudRenderer.RenderShadowMap`:
   `Start = clamp((topo − altCâmera + 1000)/max(sol.y, 0,1), 1 km, 150 km)` (linha 697). Com o sol a 2,3° (`sol.y`
   0,04) o divisor vira 0,1. Ex.: deck de 244–2 743 m e câmera no chão: Start ≈ 37 km. A origem dos raios do mapa fica
   a ≈ 1,5 km de altura, dentro do deck, e os ≈ 30 km do caminho acima dela ficam de fora. Pior, em
   `CloudShadow.hlsli` e `ShadowMapOpticalDepth` a profundidade é `(Start − d·sol)`: um ponto mais perto do sol que a
   origem (no rumo do sol, a mais de 37 km) dá profundidade negativa, isto é, **profundidade óptica 0, luz plena**,
   com a fase HG para a frente. Medido: mudar só o Start não muda a pista nem o céu da cena `core-p-rain-sunrise-sbrj`
   (tabela abaixo); o defeito é real na geometria, mas não é a causa do laranja do relato.
2. **Abaixo de 1,15° de sol** (`sol.y ≤ 0,02`, `RenderShadowMap:673`) o mapa é desligado: nem as nuvens nem o chão
   têm sombra de nuvem.
3. **Fora de ±25 km** (`ShadowExtent` 50 km, esvanece nos 20 % de fora, `CloudShadow.hlsli:20-21`) a nuvem é iluminada
   pela amostra única a 3 km da **própria camada** (`LightOpticalDepth`, linhas 578-593) e o chão recebe sol pleno: os
   Cu do SCT012 vistos no horizonte não sabem do OVC050 por cima (4.13 d); terreno e mar além de 25 km ficam ao sol sob o
   encoberto (4.14, 4.15).
4. **Ambiente das nuvens arbitrário:** `CloudAmbient` = `SkyAmbient·lerp(0,2, 1, hn) + GroundAmbient·0,6(1 − hn)`
   (`Clouds.fx:523-526`), o mesmo para toda camada, sem a camada de cima, sem a profundidade óptica sobre o ponto.
5. **Espalhamento múltiplo pela direção do sol:** a oitava mais funda difunde como `1/(1 + kτ)` ao longo do **raio do
   sol** (`MultipleScattering`, linha 516). Num deck espesso a luz difusa chega à base pela vertical
   (transmitância de dois fluxos da camada), não pelo caminho rasante de dezenas de km. `ScatteringScale` = 3,7 foi
   calibrado num só deck de Sc com o sol a 60°.
6. **O disco do sol atravessa nuvem espessa:** a marcha para em `T < 0,01` e guarda T = 0,01 (linha 709). O disco tem
   5,6·10⁷ cd/m² a 1,5° (pesquisa 12, item 11): 1 % dele ainda é ≈ 70 × o branco da tela. Daí "o disco do sol aparece
   através da nuvem" no Cb (4.12).

**Ambiente (IBL)** (`Lighting/EnvironmentLighting.cs`, `Lighting/CloudEnvironmentField.cs`, `Atmosphere/WeatherVisuals.cs`,
`Passes/Ibl.fx`, `Lighting/SkyRadianceField.cs`):
7. O SH difuso projeta o céu já misturado ao CIE encoberto (`SkyRadianceField.Sky`, `Overcast`), e depois a
   correção das nuvens (`CloudEnvironmentField.Radiance`) **subtrai** esse céu já encoberto e soma `incidente·0,2·c`,
   onde o incidente já é o ambiente reduzido por `ApplyCloudCover`: a cobertura entra duas vezes no difuso.
8. `BaseTransmittance = 0,2` fixo para qualquer camada (Sc de 1 km ou Ns de 3 km com τ ≫ 100) e só a camada mais
   próxima conta.
9. O especular é o mapa de nuvens da GPU (`PS_CloudEnvironment`) por cima do céu: herda os itens 1–3. O pavimento
   molhado e a pintura refletem a faixa laranja.

**Reconstrução e composição:**
10. Medido na cena nova `core-p-realwx-sbrj` (tempo real congelado do vídeo, prévia do menu parada, 90 quadros):
    **781 ppm** no céu acima do horizonte (o dono mediu 774 no vídeo; critério 46); o quadro inteiro 10 491 ppm, do
    qual a pista molhada em chuva dá 104 514 ppm na região do chão (manchas de reflexo que mudam de quadro a quadro:
    [H] mapa de sombra das nuvens refeito em faixas a cada quadro, ou o reflexo do mapa de nuvens). Na mesma cena
    (`refphoto.py`, luz linear) o chão (pista molhada) é **1,6× mais claro que o céu** encoberto acima do horizonte
    (céu 0,123, chão 0,199): sob um céu encoberto CIE, E = (7π/9)·L_z e o chão lambertiano de albedo ρ tem
    L = 0,78·ρ·L_z (0,08–0,16 L_z para ρ 0,1–0,2), e o céu a 10–25° de elevação tem 0,45–0,6 L_z; mesmo o reflexo de
    Fresnel da água a ângulo rasante não leva o chão acima do céu que ele reflete. [H] É o ambiente errado dos itens 7–9
    na pista, a menos que o campo deixe buracos no OVC050 e o sol (45° às 09:39) chegue à pista: a separar com
    `--lighting debug-visibility` nessa cena antes de qualquer correção.
11. Quatro históricos com heurísticas próprias (`PS_Temporal`, `PS_NearTemporal`, `EdgeFill`, `CloudCurrentWeight` do
    TAA; `DepthMatch` trata tudo além de 30 km como céu, linha 870): cada remendo da R-FIX resolveu um sintoma e
    acrescentou um limiar.
12. A amostra de ¼ termina na profundidade da cena do seu texel; a composição casa texels pela profundidade
    (`CompositeColor`, `EdgeFill`): na silhueta dos prédios e do morro, a nuvem vira bloco ou aresta dura (4.13 a, e).
13. A marcha termina entre 30 e 150 km (`CloudRenderer.cs:1012-1014`): o deck termina antes do horizonte (4.15).

**Meio (nevoeiro, chuva, névoa):**
14. `AtmosphereRenderer` é outra marcha (¼, 8–16 amostras, *blur* 5×5, composição) com o seu próprio caminho; a
    perspectiva aérea do terreno é analítica por passe (`TerrainShading.hlsli:34-47`), **sem** o fator de sombra de
    nuvem que os outros passes aplicam (`AerialPerspective.hlsli:25`) e **sem o Rayleigh** na transmitância (só
    aerossol): a 30 km o azul transmite ≈ 2,5× demais, e a costura de tom entre a cidade (que usa `ApplyAtmosphere`)
    e o terreno em volta aparece.
15. Rastros e fumaça: fitas e *billboards* sem profundidade óptica pelo ângulo, sem sombra de nuvem, sem perspectiva
    aérea (§6).

**4.12 medido (2026-10-16, cena `core-p-rain-sunrise-sbrj`, `refphoto.py`, região da pista e do céu):**

| Experimento (uma mudança, revertida depois) | Pista (Y linear, CCT, b/r) | Leitura |
|---|---|---|
| Base | 0,374, 2 059 K, 0,00 | laranja saturado |
| Mapa de sombra começando fora do deck (`Start` com `max(sol.y, 0,01)` e 600 km) | 0,375, 2 058 K, 0,00 | não é a causa do chão laranja (o defeito do item 1 existe, mas afeta a luz das nuvens longe) |
| Sem o sol na correção difusa das nuvens (`CloudEnvironmentField.SunOnHorizontal` = 0) | 0,374, 2 058 K, 0,00 | não é a causa |
| Sem o mapa de nuvens no especular do IBL (`EnvironmentClouds` desligado) | 0,078, **6 927 K, 1,10**; pista/céu 0,13 | **causa confirmada:** a radiância que o passe de ambiente das nuvens (`PS_CloudEnvironment` → `MarchSegment`) dá à base do deck vista de baixo com o sol rasante; a pista molhada reflete esse laranja. Sem ele a pista fica cinza neutra e a razão pista/céu cai na faixa física (0,08–0,16 da luminância do zênite sob céu encoberto) |

No `MarchSegment` o sol entra por `SunAt(h)·MultipleScattering(fase, τ_L)` com τ_L do mapa de sombra: a oitava funda
`1/(1 + 0,14·τ)` decai devagar e a fase para a frente aponta para o sol baixo, isto é, o item 5 acima; a N1 troca esse
termo pelo transporte em colunas.

**O que fica (validado):** o campo de nuvens que a física também lê (`CloudLayers`, `CloudWeatherMap`,
`LocalCoverage`, `IsInCloud`), os volumes de ruído e o ladrilhamento sem repetição (Heitz & Neyret 2018), a calibração
da cobertura (`CoverageThresholds`), a fase de Jendersie & d'Eon 2023, as métricas (`cloudedges.py`, `tiling.py`).

## 3. Céu, sol, exposição e tom (`Passes/PostExposure.fx`, `PostFinal.fx`, `PostBloom.fx`, `PostLensFlare.fx`, `Post/*`)

1. **Cabine medida com a luz de fora** (4.16 d): `PostProcessor.cs:250-252` dá peso `IncidentMetering` 0,75 de dia,
   só pela elevação do sol; `PostExposure.fx:125-127` usa `DirectHorizontalIlluminance + DiffuseHorizontalIlluminance`
   (fora). Exemplo calculado (sol 60°, 8 500 ft): exposição EV100 ≈ 15,2; painel ρ 0,1 a 260–520 lx → código sRGB ≈ 2:
   preto. Um fotômetro no olho do piloto (ISO 2720) mede a luz da cabine.
2. **Medição sem histograma**, média log de blocos de ≈ 25 px pesada por uma gaussiana de σ 0,35 da altura
   (`PostExposure.fx:66-68`): janelas claras puxam para cima. Falta histograma em compute (percentis, como o Unreal) e,
   na cabine, o peso no olhar + véu de ofuscamento (Moon & Spencer 1945).
3. **Mesópico:** `PostFinal.fx:161` divide o V escotópico de Larson por 2,31 (branco de igual energia); para D65 é
   2,573: brancos 0,16 *stop* claros demais sob bastonetes; e o deslocamento é por luminância do pixel, não pela
   adaptação (CIE 191:2010 define a faixa pela adaptação, 0,005–5 cd/m²).
4. **Receptor incidente plano e horizontal** (C = 250): com o sol a 20–40° uma face voltada ao sol recebe até 1 *stop*
   mais que a leitura; fuselagem e fachadas estouram.
5. **Bloom** em pixels de saída, não em graus (muda com o FOV e a escala), 6 níveis com 4 %; *Karis* no primeiro
   nível (não conserva energia); as luzes do aeroporto entram com o halo CIE 146 **e** o *bloom* (dupla); a lente
   das luzes de navegação brilha a I/(πr²) na malha inteira e o *sprite* soma de novo (4.8).
6. **Sol:** brilho e *flare* com constantes de arte (`LensFlare.cs:147-148`, `PostLensFlare.fx:363-369`); o véu do
   para-brisa (sujeira, espalhamento) não existe (`Model.fx:409` vazio).
7. Falta **adaptação local** (*local tone mapping*): a razão painel/céu de 6–8,5 *stops* não cabe numa curva global.

## 4. Cabine, avião e materiais (`Passes/Model.fx`, `Lighting/Shading.hlsli`, `Graphics/Models/**`)

1. **Albedo da cabine medido no glb** (`data/aircraft/a320-214/model/flightdeck.glb`, Y linear): painéis 0,090
   (mediana 0,119), média ponderada por triângulo 0,088; o modelo de rebatimento usa ρ 0,35 (`Shading.hlsli:544`), 4×
   o real. Tinta de painel cinza FS 36231: Y ≈ 0,22 [a conferir com foto com cartão cinza].
2. **GTAO multiplica a luz da cabine** (raio 2,5 m numa sala de 2 m; `Shading.hlsli:524-528, 557`): oclusão dupla
   sobre a luz que o próprio modelo diz vir das paredes.
3. **Visibilidade das janelas tomada do olho** (`CabinVisibility.cs:83-118`): o painel a 0,6 m à frente "vê" o teto
   pela normal; E(n)·V(n) multiplica duas integrais em vez de integrar L·V·cos.
4. **Telas não emitem** (E3 não existe; `cockpit.json` declara `cdm2: 350`); não há luzes de cabine (*flood*,
   *dome*) no pacote; a iluminação integral é emissiva a 15–30 cd/m² e começa em 0 (`a320-lights.json:157-168`); as
   superfícies interiores só aceitam luzes com mapa de sombra (`Shading.hlsli:381-387`).
5. **Sombra do sol na cabine** (4.11): rotação fixa por pixel (item 6 do §1, `Shading.hlsli:27-30, 152-156`); cascata
   de foco do avião inteiro, texel 2,5 / 3,4 / **5,1 cm** (High/Medium/Low) para penumbras reais de 3–14 mm; base da
   luz em espaço de render sem *snap* (o painel desliza sob a grade a cada mudança de atitude).
6. **Pintura:** sem *clear coat* no A320 (sem `wingsim_family`; rugosidade 0,30/0,45: acetinado); pintura de avião é
   brilho alto (≈ 85–90 GU a 60° [a conferir na ficha do fabricante]).
7. **Reflexos:** o chão do IBL é um plano uniforme `EnvGround` (`Ibl.fx:84`); nenhuma SSR; o avião não reflete pista,
   terminal, terreno ou cidade.
8. **Especular de luz local sem área** (`Shading.hlsli:423-442`): lente de 0,11 m, poça de 25 m e *flood* viram
   pontos; parte da mancha do farol na fuselagem (4.4).
9. **Vidro:** uma interface (F0 0,04; a placa tem duas, ≈ 8 %), absorção como camada difusa iluminada
   (`Model.fx:432`, vidro leitoso ao sol), sem reflexo interno das telas à noite, sem riscos.
10. **Texturas:** mapas de normal em BC3 RGB565 (`GltfModelLoader.cs:275-298`; o padrão é BC5); texturas sRGB
    amostradas como UNORM e decodificadas depois do filtro (filtragem em gama), também no terreno (abaixo).
11. **Janelas dos passageiros sem vidro** (furos para uma casca de albedo 0,03), a causa atual de 4.5 (as causas da
    FECHA estão em parte desatualizadas: o `flightdeck_far` e a casca já existem).
12. **4.9:** a poça dos faróis entra pelo IBL noturno e pela luz `GroundBounce` com difuso **e** especular.

## 5. Terreno, água, cidade, aeroporto

1. **Sombras de nuvem só até 25 km** (§2 item 3) e **nenhuma sombra projetada além de 0,6–1,5 km**
   (`ShadeDistantGround` é só N·L): os morros não sombreiam vales nem a cidade com sol baixo.
2. **Perspectiva aérea do terreno sem Rayleigh e sem sombra de nuvem** (§2 item 14).
3. **Imagem de satélite filtrada em gama** (`TextureCompression.cs:22-39`, BC1 UNORM): mistura de 0,04 e 0,4 sai
   0,16 em vez de 0,22 (−27 %): cidade e costa escuras e contrastadas do alto.
4. **Mar:** Cox–Munk como GGX isotrópico (`TerrainLayers.hlsli:53,89`; o certo é Beckmann anisotrópico filtrado,
   Bruneton et al. 2010), espuma com albedo 0,6 (efetivo medido ≈ 0,22, Koepke 1984); reflexo só pelo IBL do avião.
5. **Cidade:** reboco até albedo 0,89 (`CityPalette.cs:96-98`; reboco envelhecido ≈ 0,6–0,7), prédios assentados no
   terreno mais fino residente enquanto o terreno desenhado é mais grosso (flutuam ou afundam metros nos morros).
6. **Pavimento:** projetores do pátio só por vértice, sem reflexo na pista molhada (`AirportLights.fx:363` os exclui
   do espelho); F0 molhado 0,04 (água 0,02); a tinta escurece molhada (tinta não é porosa); saias com sol pleno sob
   nuvem.
7. **Temporais:** classe de terreno e bandeira de mar amostradas por ponto (`Terrain.fx:234-238`), espuma de
   arrebentação sem filtro (`frac`, `TerrainLayers.hlsli:68-69`), pontos de luz noturnos de 0,5 px, LOD da cidade com
   *dither* dependente da taxa de quadros (`CityRenderer.cs:742`), mobiliário com cortes duros por distância.
8. **Custo:** `SV_Depth` em todo passe (`GroundCommon.hlsli:183`, `City.fx:318`, `Pavement.fx:510`) mais
   `HiddenByPrepass` (4 leituras por fragmento); terreno sem *back-face culling* (`GlobeTerrainRenderer.cs:407`);
   constantes grandes reenviadas por *tile* [H].
9. **ALS (4.10):** um degrau de brilho para todos os sistemas, pela elevação do sol (`AirportLightingControl.cs`), e a
   aproximação acesa na cabeceira só de decolagem.

## 6. Partículas, para-brisa, rastros

1. **Para-brisa** (`PrecipitationRenderer.cs:138-189`, `Precipitation.fx:137-189`): duas grades de células com hash
   (14 células na altura da tela), uma "gota" de 8–19 px por célula ocupada (≈ 0,7–1,8 cm a 0,7 m do olho; gotas
   reais 0,5–3 mm), presas à tela (sem paralaxe), deslocamento de UV constante no lugar de lente, α 0,92 com borda
   escura, sem Fresnel, sem desfoque, sem limpadores. Desenho completo na V1 §4.
2. **Chuva:** riscos de 0,6–2 px depois do TAA, sem *jitter* (serrilham e cintilam), iluminação por constantes; sem
   respingos no chão e no avião.
3. **Rastros** (`TrailRenderer.cs:241-289`, `Trails.fx`): fita de frente para a câmera, τ igual de lado e de frente,
   sem sombra de nuvem nem perspectiva aérea, emissão a cada 0,2 s (46 m de vazio na cabeça do rastro em cruzeiro),
   anel de 1 024 pontos (205 s: rastros persistentes de 30 min truncados). Fumaça: *billboard* plano.

## 7. TAA e upscaling (`PostTemporal.fx`, `TemporalAntiAliasing.cs`, `PostFsr.fx`, `PostResample.fx`)

1. **4.6 reproduzido pelo dono** (vídeo de 2026-10-16 05:31, SP ao entardecer com névoa seca): pente de cópias
   verticais de um objeto alto na névoa. A névoa seca é perspectiva aérea analítica por pixel, sem histórico próprio;
   o único histórico ali é o do TAA. [H] o tratamento de repouso dos pixels parados (`missedThin`, caixa larga) com a
   câmera em órbita; cena nova `core-f-haze-dusk-trail`.
2. Compressão c/(1+Y) em unidades pré-expostas, não de tela (`PostTemporal.fx:68-76`, também FSR e *resample*): a
   anticintilação muda com a exposição (cabine vs janela).
3. Sem máscara reativa (telas, anunciadores, reflexos no vidro) e 8 fases de *jitter* a qualquer escala (FSR 2 usa
   8·(saída/render)²).
4. Vizinhança em cruz de 5 (não 3×3): caixa estreita nas diagonais.

## 8. Lâmpadas, luzes locais (`Lights/**`, `Lighting/LampVisibility.hlsli`, `LocalLightGrid`)

1. **4.1:** visibilidade = média simples dos últimos 8 valores (`LampVisibility.hlsli:150-158`), sem rejeição.
2. **4.8:** lente brilhando I/(πr²) em toda a malha do material + *sprite* (`ExteriorLights.cs:330-336`), e o *bloom*.
3. **4.9:** poça em dobro (§4 item 12); o ponto representativo da poça do pátio anda 20 m para a câmera
   (`AirportScenery.cs:211-219`): o difuso do avião muda com a órbita.
4. `LightCull.fx` é um passe de fragmento por um comentário de antes do compute (R2.0).
5. Sombras locais re-ranqueadas a cada quadro sem histerese: sombras pulando entre duas luzes empatadas.

## 9. Desempenho e o fork (FECHA 5.1–5.4, 6.1–6.3)

O fork é nosso (runtime, *framework*, processador): nada se desenha em volta de um limite do MonoGame.
1. **Z reverso com D32F** no fork (`DepthFormat.Depth32F/Depth32FStencil8`, comparação `GreaterEqual`) e fim do
   `SV_Depth`: *early-Z* em toda cena; precisão relativa ≈ 2⁻²⁴ a qualquer distância (melhor que log em D24). Depois,
   ordem de desenho da frente para trás (cabine primeiro, céu por último). Estimado na cabine sobre SP: −2 a −4 ms.
2. **Cabine:** cortar terreno, cidade e prédios cujas direções caem todas na cabine pelo mapa `CabinVisibility` (−2 a
   −3,5 ms estimados); cascata de sol só da cabine com PCF por `SampleCmp`/`Gather` no lugar do PCSS (2,2 ms hoje);
   vidro com *shader* próprio.
3. **Fork:** profundidade amostrável com *sampler* de comparação; formatos sRGB e BC5; fila de transferência (6.1:
   família só de transferência, anel de *staging*, semáforos; hoje toda cópia vai na fila gráfica e cada *upload* cria
   64 MB novos); `RWTexture3D` e imagens 3D de armazenamento (o meio em *froxels* precisa); *dispatch*/*draw*
   indiretos; vértices e índices estáticos em memória do dispositivo (hoje `CPU_TO_GPU`, `MGG_Vulkan.cpp:5571`).
4. **6.2:** a cena de *dump* lê cada quadro de volta e codifica PNG: a GPU fica ociosa e baixa o *clock* (708 MHz no
   `lamps`). Medir nos quadros de aquecimento e registrar o *clock* no log; o `compare.py` só compara mesmo *clock*.
5. **6.3:** gramática TPG do MGFX editada à mão (`MGFX.tpg`, `Scanner.cs:906-909` com os *tokens* no fim): regenerar
   com o TinyPG fixado num *commit*, conferir byte a byte com o upstream, `mgfx_compare.py` igual nos 142 *shaders*.

## 10. Referências reais e matriz de cenas

**Fotos de referência** em `data/cache/reference-photos/<condição>/` (fora do git, uso privado), fonte de cada uma em
`SOURCES.md` (autor, data e hora, local, licença, EXIF de exposição quando há), medidas em `MEASUREMENTS.md`
(luminância relativa, cromaticidade, contraste por região) e reproduzíveis por `tools/parity/refphoto.py`. Condições:
encoberto com sol baixo, tempestade com sol baixo, Cu sob encoberto, voo sob Ns com chuva, SBRJ/Rio, sobre o deck no
horizonte, cabine do A320 de dia, ao entardecer e à noite, chuva no para-brisa, encoberto ao meio-dia, Cu do chão e do
ar, céu limpo do ar, sol baixo, entardecer e cidade à noite do ar, nevoeiro, pista molhada, rastros, glória e
arco-íris, aurora, céu em altitude, raios, esteira e *spray*, sujeira de avião. **222 fotos em 26 condições, 183 com
EXIF de exposição** (Wikimedia Commons, NOAA, Flickr CC; elevação do sol calculada para 84; arquivos editados
marcados), 130 delas medidas com 2–5 regiões cada nas 10 condições prioritárias. O que elas dizem e a captura de hoje:

| Condição (fotos) | Nas fotos | Na captura de hoje (`@core`) |
|---|---|---|
| encoberto com sol baixo (15) | o deck fica cinza neutro, xy ≈ (0,30–0,32; 0,32–0,33); só uma faixa fina no horizonte esquenta (b/r 0,68 contra 1,03 do deck); horizonte/deck 0,82–1,17; chão sob o deck escuro (vegetação/deck 0,04, prédios 0,06, mar 0,22–0,39) | pista xy (0,524; 0,422), 2 059 K, b/r 0,00; pista/céu 1,43 |
| Cu sob encoberto (14) | as nuvens de baixo têm a cromaticidade do deck (±0,01) e 0,36–1,0 da luminância dele (luz difusa) | Cu claros como ao sol (4.13 d, inspeção) |
| tempestade com sol baixo (22) | base fria, luz quente só nas aberturas; pista molhada/deck 0,45–0,53 | pista creme brilhante |
| voo sob Ns com chuva (9) | chão/deck 0,16–0,32, faixa clara sob o deck/deck 1,55, horizonte/deck ≈ 1,0 | cinza uniforme (a medir por região no incremento) |
| sobre o deck no horizonte (13) | céu junto ao horizonte mais pálido (xy 0,26–0,30) que o de cima; topo do deck ao longe 1,7–1,9 × o céu do horizonte ao meio-dia; nenhuma faixa branca | traços escuros no horizonte, topo liso |
| cabine do A320 de dia (15) | painel/janela 0,07–0,21; glareshield/janela 0,08–0,18 | painel/janela **0,0057**, glareshield/janela 0,0049 (12–37× escuro demais) |
| cabine do A320 ao entardecer (6) | painel/céu 0,29, telas/céu 0,44 | painel/céu **0,006** (≈ 50× escuro), telas apagadas |
| cabine do A320 à noite (5) | painel/fora ≈ 30 (limite inferior); superfícies do *flood* quentes, xy (0,45; 0,44) | cabine preta |

Lacunas do conjunto: nenhuma foto licenciada de chuva no para-brisa de um avião de linha (há para-brisas de carro, de
um Cessna, janelas de cabine, gelo); poucas de cabine do A320 ao entardecer e à noite (6 e 5); nenhuma aérea de Rio sob
chuva nem noturna de SP/Rio. As razões acima de ~10× são limites inferiores (a curva de tom do JPEG comprime) e as
cromaticidades valem como diferença dentro de uma foto.

**Matriz de cenas** (`tools/parity/capture.sh`, `@matrix`, 112 cenas): vistas {prévia do menu em órbita em SBRJ 20L,
cabine na final de SBRJ, avião em voo passando o Pão de Açúcar, perseguição a 13 700 ft} × condições {limpo, esparso,
encoberto, chuva, tempestade, nevoeiro, tempo real congelado de 2026-10-16} × horas {dia, sol baixo, entardecer,
noite}. `@core` reúne os relatos do dono com o critério de cada um (FECHA 4.6, 4.11–4.16, 5.1). O tempo real roda
*offline* sobre a cópia congelada (`--weather-snapshot`, `Simulation/Weather/OfflineHttpHandler`); a prévia do menu
grava quadros como o dono a vê (`--ui-screenshot … --dump-frames`).

**Linha de base medida (`@core`, 2026-10-16, `main` 64f3806, GTX 1050 Ti, High, 1600×900, render 0,9):**

| Cena | O que mostra | Números |
|---|---|---|
| `core-p-overcast-lowsun-sbgr` | 4.12 em SBGR: chão e céu marrom-alaranjados sob OVC012 às 06:15 | inspeção |
| `core-p-rain-sunrise-sbrj` | 4.12: pista laranja saturada | pista 2 059 K, b/r 0,00; pista/céu 1,43 (físico ≤ 0,3) |
| `core-p-storm-lowsun-sbrj` | 4.12: pista creme brilhante como metal sob Cb e +SHRA | inspeção |
| `core-p-realwx-sbrj` | 4.13: tempo real congelado | piscar 781 ppm no céu (vídeo do dono 774), 10 035–10 491 ppm no quadro (pista molhada) |
| `core-f-rain-sbrj` | 4.14: cinza plano, base sem estrutura | inspeção; `refphoto.py` contra `rain-under-nimbostratus-air` |
| `core-x-rain-climb-sbrj` | 4.15: traços escuros acima do horizonte; topo do deck liso; **halo claro serrilhado em volta do avião** contra o deck (composição das nuvens na silhueta) | inspeção 2× |
| `core-c-day-sp` | 4.11 e 4.16: painel quase preto, granulado no peitoril da janela | EV100 14,5 (incidente 15,26 = luz de fora); piscar com a câmera parada 2 235 ppm; GPU 24,3 ms (AO 3,6, nuvens 3,3, avião 3,6, opacos 8,4; CPU das nuvens 8,0 ms) |
| `core-c-dusk-sbrj` | 4.16: painel escuro, telas apagadas; céu e névoa lilás uniformes (a conferir contra `dusk-air`) | inspeção |
| `core-c-night-sbrj` | 4.16: cabine preta (sem iluminação integral nem *flood*), céu marrom do *skyglow* | inspeção |
| `core-c-city-perf` | 5.1 no tamanho do aceite | GPU 17,35 ms (AO 3,9, avião 4,6, terreno 1,5 + 0,7, cidade 1,1 + 1,2), 350 *draws* de modelo |
| `core-f-scattered-motion` | órbita girando: as métricas atuais não servem em movimento (o piscar e o fantasma contam o movimento legítimo e a textura do terreno) | 79 558 ppm, fantasma 90 956; GPU 21,1 ms (terreno 4,2, pavimento 2,4, AO 3,0, nuvens 3,5) |
| `core-f-haze-dusk-trail` | 4.6: o avião em movimento não deixa pente (o caminho dos objetos móveis rejeita o histórico); a cena precisa de um objeto alto **estático** contra a névoa, como no vídeo | GPU 25,3 ms com **sombras 5,5 ms e AO 6,5 ms** ao entardecer sobre SP (anomalia de custo a investigar) |

Consequências para as ferramentas: o piscar e o fantasma em movimento passam a ser medidos sobre o quadro anterior
**reprojetado** pela profundidade e pela câmera (só o que muda depois de compensar o movimento conta); a cena 4.6 ganha
uma torre ou um prédio alto estático cruzando a névoa (câmera abaixo do topo dele).

## 11. Plano de entrega

Ver o relatório da fase 0 e a §6 da [N1](14-specs/N1-nuvens-e-meio-participante.md) e a §11 da
[V1](14-specs/V1-paridade-visual.md). Cada incremento é completo, aceito contra as fotos nas cenas do dono, com
recortes 2× antes/depois ao lado das fotos, GPU por seção antes e depois, e os documentos de estado na mesma *commit*.
