# E8 — Óptica atmosférica: refração terrestre e horizonte, miragens, cintilação sobre pista quente e exaustão, glória, arco-íris e halos

Frente ★ E8 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15),
item §17 da pesquisa 13 ("refração terrestre (horizonte, *looming*), miragens, cintilação sobre pista quente e
exaustão, glória, arco-íris"). A refração **dos astros** pelo campo 4D já está feita (R-FIX item 11). Esta frente leva
o mesmo traçado de raios ao **terreno, ao mar e aos objetos distantes**, e acrescenta os fenômenos de espalhamento que
a função de fase suave das nuvens não tem: a **glória** e o **arco de nuvem**, o **arco-íris** na chuva e os **halos** de
cristais de gelo além do anel de 22° de hoje.

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Refração terrestre pelo traçador que já existe** (`AtmosphericRefraction`: Ciddor, camadas esféricas, integração em s² sem singularidade, detecção de duto): uma tabela por câmera, refeita fora da *thread* de render como a `RefractionCache`, que dá para cada direção de visada e cada distância a **elevação aparente de um ponto à altura h**. O terreno, o mar, as cidades, os aeroportos e as luzes distantes são deslocados no *vertex shader* pela diferença entre a elevação aparente e a geométrica | O terreno usa hoje a curvatura geométrica pura (horizonte de 400 km); só o `Sky.fx` e o `Celestial.fx` leem a refração (lido no código). A tabela do perfil real dá o levantamento padrão (k ≈ 0,13), o *looming* e o rebaixamento (*sinking*) sobre água fria ou quente, e os dutos |
| 2 | **Miragem superior e inferior** pelo mesmo traçado: perto da superfície, o perfil de temperatura é o da camada superficial (a B2 dá o fluxo de calor e a temperatura do solo e do pavimento, a W4 a da pista, a W1 do WORLD_DATA o mar), em uma grade fina de 1 cm a 10 m. Onde os raios voltam para cima antes de tocar o chão (miragem inferior, "água" na pista quente) ou descem depois de subir (superior), o pixel mostra o que o raio realmente encontra | A miragem é a mesma refração com gradientes de dezenas de K/m junto ao chão (limiar ~2 °C/m, forte com 4–5 °C/m, Minnaert); não é um efeito à parte. A imagem tem no máximo ~0,5° de altura, de objetos entre dezenas de metros e alguns quilômetros |
| 3 | **Cintilação (*heat shimmer*)** pela turbulência do índice de refração: o desvio angular aleatório ao longo do caminho sai de Cₙ² (de C_T², a estrutura da temperatura) integrado no caminho óptico; sobre a pista quente pela camada superficial (B2/W4), na exaustão dos motores e da APU pela pluma quente (temperatura do jato decaindo com a distância, da M1). Aplicado como distorção na tela com o espectro e a amplitude do modelo, nunca com um "ruído de calor" de amplitude livre | A pesquisa 11 §9 marca "exaustão / distorção de calor" 🔴. O desvio RMS e a escala de tempo saem da teoria de Kolmogorov e da velocidade do vento cruzado (hipótese de Taylor) |
| 4 | **Glória e arco de nuvem** por uma **tabela de Mie espectral** perto do retroespalhamento (170–180°) e em volta do arco de nuvem (~135–145°), para a distribuição gama de gotas com o raio efetivo da nuvem (do tipo de nuvem e, com a B1.1, do campo), somada à fase de Jendersie & d'Eon que já está nas nuvens só nessas faixas de ângulo | Lido no código: as nuvens usam o ajuste HG + Draine (`CloudRenderer.PhaseParameters`, coeficientes do suplemento de Jendersie & d'Eon 2023), suave por construção: sem os anéis da glória. A glória é o que o piloto vê com frequência em cima das nuvens, em volta da sombra do avião (pesquisa 13 §17). Anéis de ~8 a 20° para gotas de ~10 µm (Laven 2005); o tamanho é inversamente proporcional ao raio da gota |
| 5 | **Arco-íris** na chuva iluminada pelo sol: óptica geométrica com a correção de Airy para o tamanho das gotas da chuva (a distribuição de Marshall–Palmer pela taxa de chuva), primário a ~42°, secundário a ~51°, faixa escura de Alexandre, arcos supranumerários para gotas pequenas; desenhado no meio da precipitação que já existe (`PrecipitationRenderer` e as colunas de chuva das nuvens) | A posição, a largura e as cores saem do tamanho das gotas; o arco só aparece onde há gotas iluminadas pelo sol entre o observador e o fundo |
| 6 | **Halos** por hábito do cristal de gelo (pela temperatura da camada: placas e colunas): 22° e 46°, parélios (*sun dogs*), arco circum-horizontal, pilar solar; intensidades por tabelas de traçado de raios em cristais hexagonais (o método de Tränkle & Greenler) pré-calculadas e indexadas pela elevação do sol | Hoje só há o anel de 22° gaussiano no Cs (`Clouds.fx:846-849`) |
| 7 | **Tudo físico e medido em captura**: cada fenômeno tem uma cena de paridade e uma comparação com fotos de referência (como as nuvens), e um orçamento de GPU; nada liga sem os dados físicos que o fazem existir (sem chuva, sem arco-íris; sem gradiente, sem miragem) | A regra das nuvens: comparar com fotos do real, não com a build anterior |

Incertezas:
- **Perfil junto ao chão.** A miragem depende do gradiente nos primeiros centímetros acima do pavimento, que nem a
  B2 nem a W4 especificam nessa resolução. Proposta: a camada superficial de Monin–Obukhov com a temperatura da
  superfície (B2/W4) e a rugosidade, resolvida em escala logarítmica de 1 cm a 10 m [est]; validação contra fotos e
  contra a altura medida da miragem em estrada (literatura de óptica atmosférica, a reunir na implementação).
- **Raio efetivo das gotas.** Sem a B1.1 (água de nuvem por nível do GFS), o raio efetivo vem do tipo de nuvem
  (continental ~5–8 µm, marítima ~10–15 µm [est, conferir com a literatura de microfísica]).
- **Glória: raio do primeiro anel.** As fontes divergem entre o pico de 178,5° (Laven, 650 nm, 10 µm, uma polarização) e
  ~2,4° do ponto antissolar (Hong Kong Observatory) para o mesmo caso; o teste usa a tabela de Mie (MiePlot de Laven ou
  um código de Mie próprio validado contra ele), não um número de folheto.
- **Custo** da refração no *vertex shader* do terreno: uma consulta de tabela por vértice; medir no `terrain-pass`.

## 1. O que existe (lido no código em 2026-10-15)

- **Refração dos astros:** `Environment/Celestial/AtmosphericRefraction.cs` (326 linhas): índice de Ciddor com vapor,
  traçado em camadas esféricas (Smart 1977; Auer & Standish 2000), horizonte aparente, dutos (`DuctTop`), dispersão.
  `Engine/Graphics/Atmosphere/RefractionCache.cs`: a tabela na câmera, refeita fora da *thread* de render. Usada por
  `Shaders/Passes/Sky.fx:81` (disco achatado) e `Celestial.fx:14-63` (estrelas).
- **Terreno:** horizonte de 400 km com curvatura geométrica (WORLD_DATA §6); nenhum shader de terreno lê a refração. A
  diferença entre o horizonte do terreno (geométrico) e o horizonte aparente do céu (refratado) não foi medida: a E8
  começa por ela (§6).
- **Nuvens:** fase HG + Draine de Jendersie & d'Eon 2023 (`CloudRenderer.PhaseParameters`), por camada, pelo
  diâmetro de gota do gênero (2 rₑ de `CloudTypeProfile.EffectiveRadius`, o mesmo da extinção: St 12 µm, Cu 16 µm,
  Cb 20 µm; N1.1, 2026-10-16; antes um diâmetro único de 15 µm).
- **Halo:** anel de 22° gaussiano no cirrostrato (`Clouds.fx:846-849`, `CirrusStyle.w`).
- **Chuva:** `Engine/Graphics/Particles/PrecipitationRenderer`, colunas de precipitação das nuvens.
- **Rastros de condensação:** `Environment/Atmosphere/Contrails.cs` (a pluma do motor existe para eles, não como
  campo de temperatura).
- **Pesquisa 11:** §9 "Exaustão / distorção de calor 🔴"; pesquisa 13 §17: miragens, distorção térmica, arco-íris e
  glória 🔴, refração do horizonte e do terreno 🔴.

## 2. Fontes

| Fonte | Uso |
|---|---|
| Ciddor 1996 (já em uso), Smart 1977, Auer & Standish 2000 | refratividade e traçado |
| Minnaert, *Light and Colour in the Outdoors*; Lynch & Livingston, *Color and Light in Nature* | limiares de miragem, arco-íris, halos (referência de fenômeno) |
| Jendersie & d'Eon 2023 (SIGGRAPH Talks, DOI 10.1145/3587421.3595409) e o suplemento | fase das nuvens (já em uso) |
| Laven 2005 (glória, *Applied Optics*), MiePlot | anéis da glória e validação da tabela de Mie |
| Mayer et al. 2004 (*ACP* 4:1255) | glória e raio efetivo no topo das nuvens |
| Teoria de Airy (arco-íris); Marshall & Palmer 1948 | arco por tamanho de gota; distribuição da chuva |
| Tränkle & Greenler 1987; Können (*Polarized Light in Nature*) | halos por traçado em cristais |
| Tatarskii, *Wave Propagation in a Turbulent Medium* | Cₙ², desvio angular, escalas de tempo |

## 3. Modelo

### 3.1 Refração terrestre

- **Tabela:** para a altura da câmera e a coluna do tempo, por elevação aparente e_a (de abaixo do horizonte aparente
  até +5°) o raio é traçado até cada distância d de uma grade logarítmica (100 m a 500 km); guarda a altura do raio
  h(e_a, d). A inversão dá, para um ponto em (d, h), a elevação aparente e o deslocamento em relação à geométrica.
- **Render:** o deslocamento vertical na tela vira um deslocamento do vértice ao longo da vertical local da câmera,
  aplicado a terreno, mar, cidade, aeroporto e luzes além de ~1 km (antes disso é menor que um pixel); os objetos
  próximos não mudam. O céu já usa a mesma tabela, então terreno e céu fecham no mesmo horizonte.
- **Dutos e miragem superior:** onde a tabela tem dois ou três raios para o mesmo ponto (imagens múltiplas, *Fata
  Morgana*), a primeira versão desenha a imagem do raio direto e a esticada (*towering*); as imagens múltiplas ficam
  para a §3.2 em tela.
- **Física:** a linha de visada de rádio (VOR, ILS, DME na A4) usa k = 4/3 (o padrão de rádio); o traçado óptico não muda
  a física.

### 3.2 Miragens junto ao chão

- **Perfil:** camada superficial de Monin–Obukhov com a temperatura da superfície (pavimento da W4, solo da B2, mar),
  em grade logarítmica de 1 cm a 10 m; acima disso, a coluna do tempo.
- **Traçado em tela:** para os pixels de chão a menos de ~5 km com ângulo rasante menor que o crítico, um traçado 2D
  (altura, distância) no perfil local diz se o raio vira para cima; se virar, o pixel lê a imagem na elevação de saída
  do raio (o céu ou um objeto distante refletido, invertido), com o histórico do TAA para não cintilar.
- **Pista quente:** o pavimento ao sol (W4: 50–60 °C com o ar a 30 °C) dá a "água" na pista, que se afasta quando o
  avião se aproxima. Sem a W4, a temperatura do pavimento vem do balanço de energia da B2; sem nenhuma das duas, sem
  miragem.

### 3.3 Cintilação sobre pista quente e na exaustão

- **Pista:** Cₙ² da camada superficial (similaridade de Monin–Obukhov para C_T²) integrado ao longo do raio até o ponto;
  desvio angular RMS ∝ (∫Cₙ² ds)^{1/2}·D^{-1/6} [est, constante da teoria]; escala de tempo pela velocidade transversal do
  vento. Um campo de distorção em tela, de ruído com o espectro de Kolmogorov, escalado por pixel.
- **Exaustão:** a pluma de cada motor (núcleo e *bypass*) com temperatura que cai com a distância pelo decaimento do jato
  [est: a lei de jato quente auto-semelhante; calibrar contra a temperatura medida atrás de motores no solo, a reunir]
  e a APU; o desvio é o mesmo cálculo com o C_T² da pluma turbulenta. Visto de fora e do cockpit (o motor de outro avião
  na fila de decolagem).
- **Mesma tela:** um passo de distorção depois da opaca e antes do TAA, com vetores de movimento corretos para não
  fantasmar.

### 3.4 Glória e arco de nuvem

- **Tabela de Mie:** espectral (RGB integrado no espectro do sol), por raio efetivo (3–20 µm) e por variância da
  distribuição gama, para ângulos de espalhamento de 130–180°; o resto do ângulo fica com a fase de Jendersie & d'Eon.
- **No meio:** somada à fase das nuvens no espalhamento simples (a glória é dominada pelo espalhamento simples no topo
  da nuvem); o espalhamento múltiplo das oitavas de hoje não muda.
- **Sombra do avião:** a glória fica centrada no ponto antissolar, onde a sombra do avião cai na nuvem quando ela está
  perto (*Brocken*); a sombra já sai do mapa de sombra do sol.
- **Névoa:** o arco de nevoeiro (*fogbow*) sai da mesma tabela no meio do nevoeiro.

### 3.5 Arco-íris

- **Tabela de Airy** por diâmetro de gota (0,1–4 mm) e comprimento de onda, integrada na distribuição de Marshall–Palmer
  da taxa de chuva; fase somada ao meio da precipitação (o mesmo meio participante da chuva no `Medium.hlsli`) onde ele
  está iluminado pelo sol (sombra das nuvens).
- **Geometria:** o arco é um cone em volta do ponto antissolar; visto do ar ele pode ser um círculo completo.

### 3.6 Halos

- **Cristais:** placas (−10 a −20 °C [est]) e colunas (abaixo de −20 °C [est]) pela temperatura da camada de cirros; a
  orientação (placas horizontais dão parélios e arco circum-horizontal) com uma dispersão angular de alguns graus.
- **Tabela:** intensidade por (posição no céu relativa ao sol, elevação do sol) traçada em cristais hexagonais uma vez e
  guardada como textura; somada à fase do cirro no lugar do anel gaussiano de hoje.
- **Pilar solar:** placas horizontais e o sol baixo; também sob luzes fortes no chão em noites de cristais (pilares de
  luz), como fase das luzes dentro do meio.

## 4. Entradas e saídas, dependências, frequência

- **Entradas:** coluna do tempo na câmera (B1); temperatura da superfície (B2, W4, mar); vento junto ao chão; raio
  efetivo das gotas e água de nuvem (B1.1); taxa de chuva; temperatura dos cirros; pluma dos motores (M1, `Contrails`).
- **Saídas:** só render (tabelas e passos de tela); nenhuma variável de física.
- **Dependências:** a §3.1 não depende de nada novo; as miragens e a cintilação da pista esperam a B2 ou a W4; a glória
  fica melhor com a B1.1; as passagens de tela usam as estruturas atuais (sem compute), a tabela de Mie e a de halos são
  pré-calculadas no `tools/`.
- **Frequência:** tabela de refração refeita como a de hoje (coluna nova ou 1 % de altura); tabelas de Mie, Airy e halos
  fixas; distorção por quadro.

## 5. Limites de validade

- Atmosfera em camadas horizontais na tabela da câmera (sem variação horizontal do perfil ao longo de 500 km): os dutos
  locais sobre água fria perto da costa aparecem em toda a volta.
- Miragens só em superfícies com temperatura modelada; imagens múltiplas da *Fata Morgana* só onde o traçado em tela
  as resolve.
- Glória e arco-íris por espalhamento simples sobre a distribuição média das gotas; sem a polarização.
- Halos de cristais ideais; os raros (Parry, Lowitz) ficam fora.

## 6. Critérios de aceite e testes

| Teste | Onde | Critério |
|---|---|---|
| `HorizonOfTerrainMatchesSky` | `Engine` + captura | medição primeiro: a diferença de hoje entre a borda do terreno e o horizonte aparente do céu, gravada; depois da E8, menor que 1 px a 1 600×900 em FL350 e a 300 m |
| `StandardRefractionCoefficient` | `Environment/RefractionTests.cs` | atmosfera padrão: levantamento de um objeto distante equivalente a k ≈ 0,13 (dentro de ±0,02) |
| `LoomingOverColdWater` | idem | inversão de 10 K em 100 m sobre o mar: a costa a 60 km sobe acima do horizonte (valor gravado contra o traçado direto) |
| `InferiorMirageThreshold` | idem | gradiente de 1 °C/m junto ao chão: sem miragem para olho a 3 m; 5 °C/m: miragem com altura ≤ 0,5° |
| `ShimmerFromStructureFunction` | idem | desvio angular RMS contra a fórmula de Kolmogorov para Cₙ² e caminho conhecidos |
| `GloryRingsFromMie` | `Environment/MieTests.cs` | tabela de Mie própria contra MiePlot em 5 raios: posição dos três primeiros anéis dentro de 0,1° |
| `RainbowAngles` | idem | gotas de 1 mm: primário 42 ± 0,5°, secundário 51 ± 0,5°, faixa de Alexandre mais escura que o céu dentro do primário |
| `HaloAngles` | idem | 22° e 46° nas posições do traçado; parélio afastando-se do anel com o sol alto |
| Paridade | `tools/parity` | cenas novas `glory-above-deck`, `rainbow-shower`, `hot-runway-mirage`, `exhaust-shimmer`, `coast-looming`; nenhuma cena existente pior; GPU somada ≤ 0,5 ms no High |
| Fotos | `docs/research/` | glória sobre estratocúmulo, arco-íris de avião, miragem em pista, distorção atrás de motor contra fotos de referência |

## 7. Prioridade e custo

| Fase | Conteúdo | Custo | Depende de |
|---|---|---|---|
| E8.1 | medida do horizonte, refração terrestre no vertex shader, dutos | ~4 dias | — |
| E8.2 | glória, arco de nuvem e de nevoeiro (tabela de Mie) | ~3 dias | (B1.1 para o raio efetivo do campo) |
| E8.3 | arco-íris (Airy) e halos (cristais) | ~4 dias | — |
| E8.4 | miragens e cintilação da pista; distorção da exaustão | ~5 dias | B2 ou W4; M1 para a pluma |

## 8. Arquivos que mudam ou nascem

```
src/WingSim.Environment/Celestial/AtmosphericRefraction.cs   traçado até distância e altura (tabela terrestre)
src/WingSim.Environment/Optics/MieTable.cs                   tabela de Mie espectral (novo)
src/WingSim.Environment/Optics/RainbowTable.cs               Airy por diâmetro (novo)
src/WingSim.Environment/Optics/HaloTable.cs                  halos por cristal (novo)
src/WingSim.Environment/Optics/SurfaceLayerOptics.cs         perfil junto ao chão, Cₙ² (novo)
src/WingSim.Engine/Graphics/Atmosphere/RefractionCache.cs    tabela terrestre junto da dos astros
src/WingSim.Engine/Graphics/Post/HeatDistortion.cs           cintilação e exaustão (novo)
src/WingSim.Shaders/Terrain/TerrainShading.hlsli             deslocamento pela refração
src/WingSim.Shaders/Passes/Clouds.fx                         glória, arco de nuvem, halos no cirro
src/WingSim.Shaders/Atmosphere/Medium.hlsli                  arco-íris e arco de nevoeiro no meio
src/WingSim.Shaders/Passes/PostDistortion.fx                 miragem e cintilação em tela (novo)
tools/optics/                                                geração das tabelas (Mie, Airy, halos) (novo)
tests/WingSim.Tests/Environment/RefractionTests.cs, MieTests.cs (novos)
docs/CODEMAP.md, READMEs do Environment, Engine, Shaders e tools
```
