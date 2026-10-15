# W5 — Obstáculos, vegetação e sinalização: torres, fios e aerogeradores com luzes e física, árvores sobre o chão nu, placas que faltam

Frente ★ W5 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15)
(nomeada "W2" no rascunho do cruzamento; renomeada porque W1, W2 e W3 já são as frentes do relevo, da imagem e dos
aeroportos em `docs/WORLD_DATA.md`). Ela põe no mundo o que fica acima do chão e fora dos prédios:
- os **obstáculos fora dos aeroportos** (torres, mastros, chaminés, linhas de transmissão, aerogeradores, guindastes
  fixos), com a **pintura e as luzes do Anexo 14 cap. 6** e com **física** (o avião hoje atravessa tudo o que não é chão);
- a **vegetação 3D**: árvores e arbustos com altura medida, sobre o **chão nu** (o DEM de hoje é uma superfície que já
  inclui as copas), com vento, estação e o seu efeito na **rugosidade** (z₀ e deslocamento d) que a B2 usa;
- as **placas que faltam** no aeródromo: saída de pista, pista livre, distância remanescente, decolagem de interseção,
  identificação de posição, entrada proibida, e o brilho de modo a) com RVR baixo;
- dois restos do mobiliário no backlog 08 §5: a **biruta com rajadas** e a **sombra do sol no mobiliário**.

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Um **conjunto de obstáculos** (`ObstacleSet`, World) por *tile*, assado pelo `worldgen` a partir do **OSM** (pontos e *ways*: `man_made=mast/tower/chimney/communications_tower/crane`, `power=tower/line`, `power=generator` com `generator:source=wind`, `aerialway`) e, nos EUA, do **FAA Digital Obstacle File** (domínio público, ciclo de 56 dias). Os prédios continuam nos *tiles* de cidade (`CityObstacles`) e entram na mesma consulta | O OSM é a única fonte global aberta. O DOF é a fonte oficial dos EUA e serve para medir a cobertura do OSM. O `worldgen osm-points` já extrai pontos com `man_made`, `ele` e `height` (`tools/worldgen/CityCommand.cs:163-185`); falta extrair *ways* (linhas) e gravar *tiles* |
| 2 | **Física contra obstáculos**: um contrato novo `IObstacleProvider` em `Physics/Contact`, ao lado do `IGroundProvider`. Os pontos de colisão do pacote (`ContactPointsComponent`) passam a testar também cápsulas (mastros, troncos), caixas (prédios), catenárias (fios) e volumes de copa. Impacto rígido acima de `CrashSpeed` derruba (`damage.crashed`); fio e copa dão força e dano, não queda automática | Lido no código: o contato só consulta o campo de altura (`IGroundProvider.Query`, `ContactPointsComponent.cs:181, 215`); a própria documentação do componente prevê "collision against buildings and objects" com as mesmas variáveis de dano (`:91-92`). `CityObstacles` diz "no collision" |
| 3 | **Luzes de obstáculo** pela tabela 6-1 do Anexo 14 (baixa intensidade A: vermelha fixa 10 cd; média A: branca piscante 20 000 cd de dia e no crepúsculo, 2 000 cd à noite; alta A: branca piscante 40–60 por minuto, 200 000 / 20 000 / 2 000 cd), escolhidas pela altura e pelo tipo do obstáculo; os degraus dia / crepúsculo / noite pela luminância do fundo | Os valores conferem em reproduções nacionais do Anexo (Dinamarca BL 3-10; resumo da Avlite). As luzes usam o caminho de *sprites* com ofuscamento CIE das luzes do aeródromo (`AirportLightRenderer`), que já foi medido (cintilação, cor noturna) |
| 4 | **Pintura de obstáculo** em faixas laranja e branco (ou vermelho e branco) perpendiculares à maior dimensão, largura ≈ 1/7 da dimensão ou 30 m, o que for menor, extremidades na cor escura, número ímpar de faixas; balizas esféricas nos fios que cruzam vales | RA 3518 (UK CAA) e NZ CAA Part 77 Ap. B reproduzem a regra do Anexo 14 cap. 6; o texto do Anexo em vigor fica a conferir (§0 incertezas) |
| 5 | **Chão nu sob a vegetação.** O Copernicus GLO-30 é um **DSM** (radar TanDEM-X): copas e prédios já sobem a superfície. Árvores desenhadas por cima contariam a altura duas vezes. Proposta: a física e o render passam a usar o **FABDEM** (Hawker et al. 2022, GLO-30 sem florestas e prédios) como chão; as copas voltam como objetos (§3.4–3.6), e os prédios já são objetos do OSM | Medido na literatura: viés médio de 9,6 m do DSM em floresta, 1,5 m depois da remoção (preprint de 2024). O FABDEM é CC BY-NC-SA 4.0: o uso privado é permitido pela regra de licenças do CLAUDE.md, com entrada no `CREDITS.md`. Antes de trocar, a W5.2 mede DSM − FABDEM contra a altura de copa em três regiões (§6). A troca refaz os *tiles* do relevo: pede o OK do dono para o volume de download (§7) |
| 6 | **Altura e cobertura das copas** pelo **ETH Global Canopy Height 2020** (Lang et al. 2023, *Nature Ecology & Evolution* 7:1778; 10 m; CC BY 4.0), na mesma grade de 10 m da classe WorldCover (`SurfaceTile`, `LandClass.Tree/Shrub/Mangrove`); tipo de folha pelo **Copernicus CGLS-LC100** (100 m: perene ou caduca, agulha ou larga) | Mesma resolução da camada que já existe; o tipo de folha decide o arquétipo da árvore e a queda das folhas no inverno |
| 7 | **Árvores como instâncias de arquétipos gerados no Blender** (algoritmo de Weber & Penn 1995, o mesmo do *add-on* Sapling), por bioma: folhosa tropical, folhosa temperada, conífera, palmeira, mangue, arbusto. LOD: malha até ~300 m, **impostores octaédricos** até ~5 km, depois a copa vira sombreamento do terreno (altura, AO e normal da copa) | Arte reprodutível no pipeline headless (`tools/blender`); nada comprado. O MonoGame já desenha com instâncias (`GlobeRenderer` usa `DrawInstancedPrimitives`), então a primeira versão não espera compute. A seleção e o *culling* na GPU vêm depois da R2.0 |
| 8 | **Posição determinística**: árvore i do texel (x, y) nasce de um *hash* do texel, com densidade pela cobertura e raio de copa pela alometria altura → diâmetro (Jucker et al. 2017) [verificar a forma por bioma]. Física (copa, radioaltímetro) e render leem as mesmas árvores | Física = render, a mesma regra do relevo (W1 do WORLD_DATA: teste < 1 cm) |
| 9 | **Rugosidade pela copa**: a W5 entrega por célula a altura média h, a área frontal λ e a cobertura; a B2 troca o z₀ constante da classe "árvores" (1,0 m, tabela B2 §2.2) por z₀ e d de Raupach (1994) a partir de h e λ (no limite denso, z₀ ≈ 0,1·h e d ≈ 0,67·h) | Hoje o z₀ é 0,03 m em todo lugar (`FieldColumn.Roughness`, `:107-108`; `WindProfile` padrão 0,03); a B2 já faz o mapa por classe e deixa a vegetação explícita de fora (B2 §5, "sem vegetação explícita (dossel)") |
| 10 | **Placas que faltam**, geradas pelo Anexo 14 5.4 onde o OSM não as mapeia: saída de pista (informação, amarelo e preto com seta), pista livre (*runway vacated*), decolagem de interseção (TORA restante em metros), identificação de posição, entrada proibida (obrigatória); **distância remanescente** (branco sobre preto, a cada 1 000 ft, FAA AC 150/5340-18) só onde o país as usa, por uma tabela de países no pacote do aeroporto ou na base | O backlog 08 §5 lista "placas de saída/pista livre/distância remanescente". Lido no código: `SignKind` só tem obrigatória, posição e direção (`AirportFurniture.cs:7-17`). A distância remanescente não é padrão ICAO; nos EUA é recomendada para pistas de jatos |
| 11 | **Brilho das placas pelo RVR**: o modo a) do Anexo 14 5.4.1.7 (vermelho 30, amarelo 150, branco 300 cd/m²) abaixo de 800 m de RVR; o b) (10 / 50 / 100) acima, como hoje | Lido no código: só o b) existe (`FurnitureMaterials.cs:123-132`, `SignLuminance` = 100); o comentário já cita o a) para RVR < 800 m |
| 12 | **Biruta** posta pelo vento **local com rajadas** no ponto dela (o mesmo `WindModel` com turbulência que o avião sente), com a dinâmica de primeira ordem do pano; **mobiliário projeta sombra** do sol nas cascatas | Backlog 08 §5 ("sombra do sol no mobiliário, biruta com rajadas"). Lido no código: a pose sai de `WindsockPose(windFrom, knots)` com o vento médio (`FurnitureRenderer.cs:162, 185`) |

Incertezas:
- **Cobertura do OSM para obstáculos.** Torres de telecomunicação e linhas de transmissão estão bem mapeadas no Brasil
  e na Europa; a altura (`height`) falta em boa parte. Sem altura, o tipo dá um valor típico marcado [est] (§3.1), e a
  W5.1 mede a fração com altura nas regiões assadas. Nos EUA o DOF dá a medida contra o OSM.
- **Texto do Anexo 14 em vigor.** Os valores das tabelas 6-1 a 6-3, os limiares de altura para cada tipo de luz e a
  faixa de luminância do fundo dia / crepúsculo / noite (50 e 500 cd/m², pela memória das notas da tabela 6-1) vieram de
  reproduções nacionais; conferir no Anexo 14 Vol. I, 9.ª edição ou a em vigor, antes de fechar os testes.
- **Posição longitudinal da placa de saída.** As reproduções achadas dão a distância lateral (8–15 m da borda da pista
  para código 3 ou 4, RA 3516) mas não a distância antes da saída; conferir no Anexo 14 5.4.3.
- **FABDEM** é treinado com GEDI e pode deixar resíduos em florestas tropicais densas; a medida da W5.2 decide
  (decisão 5). Se o resíduo passar de 3 m em média nas três regiões, a alternativa é DSM − k·h com k medido.
- **Licença do CGLS-LC100**: descrito como "livre e aberto" em fonte secundária; conferir o texto da licença do
  Copernicus Global Land Service antes de baixar.
- **Alometria** altura → copa varia por bioma e por espécie; os arquétipos levam faixas, não um valor.

## 1. O que existe (lido no código em 2026-10-15)

- **Contato:** `FlightDynamics/GroundReactions/ContactPointsComponent.cs`: pontos de colisão do pacote (cauda, nacelas,
  pontas de asa, barriga, nariz), mola-amortecedor contra o chão (`env.Ground.Query`, `:181`, `:215`), atrito por
  cerdas, eventos de dano e `damage.crashed` acima de `CrashSpeed` = 6 m/s (`:35`, `:169`, `:251`). Só o chão.
- **Prédios como obstáculos:** `World/City/CityObstacles.cs`: o prédio mais alto num raio, dos *tiles* de cidade
  residentes, para o radioaltímetro e o alerta de terreno, "no collision". Instanciado em `Game/GameWorld.cs:166`.
- **Pontos do OSM:** `tools/worldgen/CityCommand.cs:163-185` (`osm-points`): nós com `natural`, `man_made` ou
  `historic`, com `ele` e `height`, em CSV (usado para corrigir o DEM nos picos). Leitor PBF próprio em
  `World/City/Osm/OsmPbfReader.cs`.
- **Mastros do aeródromo:** `AirportFeatures.LightMasts` (`man_made=mast` de iluminação no pátio) e os mastros gerados
  por `ApronFloodlighting`; luzes por `LightFunction.ApronFloodlight` (`AirportLighting.cs:17-37`). Não há função de
  luz de obstáculo.
- **Uso do solo:** `World/Terrain/Layers/LandClass.cs` (as 11 classes do WorldCover; árvore, arbusto, mangue) na
  camada `SurfaceTile` (512² texels até o nível 10, 1 024² no nível 11: 9,5 m, `SurfaceTile.cs:45-55`).
- **Relevo:** Copernicus GLO-30, um DSM (A4 §1 já registra que "copas e prédios já sobem a superfície").
- **Vento:** z₀ constante 0,03 m (`Environment/Weather/Field/FieldColumn.cs:107-108`, "the land-cover map is
  workstream B2"); `TurbulenceIntensity` escala a turbulência mecânica por z₀ (`:148-160`).
- **Placas:** `World/Airports/AirportFurniture.cs`: `SignKind` obrigatória, posição e direção; placas do OSM, de
  posição de espera e de junção de *taxiways* nomeadas (`PlaceSigns`, `:144-208`). Render em
  `Engine/Graphics/Airport/FurnitureMesh.cs` (faces de 0,8 m a 0,35 m do chão) e `FurnitureMaterials.cs` (atlas,
  brilho noturno b)).
- **Biruta:** `FurnitureRenderer.WindsockPose(windFrom, knots)` com o vento médio (`:162`, `:185`).
- **Instâncias na GPU:** `Engine/Globe/GlobeRenderer.cs` usa `DrawInstancedPrimitives`. Não há vegetação.
- **Pesquisa 11 §7:** "Árvores (instâncias/impostores) 🔴 — maior lacuna visual em voo baixo"; prioridade 2 da lista
  dela.

## 2. Fontes de dados e licenças

| Fonte | Licença | Uso |
|---|---|---|
| OpenStreetMap (extratos PBF, já em uso para cidades e aeroportos) | ODbL | obstáculos: torres, mastros, linhas, aerogeradores, guindastes |
| FAA Digital Obstacle File (DOF), ciclo de 56 dias | domínio público (governo dos EUA) | obstáculos dos EUA com altura AGL/AMSL, iluminação e pintura; medida da cobertura do OSM |
| ETH Global Canopy Height 2020 (Lang et al. 2023), 10 m | CC BY 4.0 | altura e incerteza das copas |
| FABDEM V1-2 (Hawker et al. 2022, *Environ. Res. Lett.* 17:024016), 30 m | CC BY-NC-SA 4.0 (uso privado; atribuição ao Copernicus WorldDEM-30 © DLR e Airbus) | chão nu (decisão 5) |
| Copernicus CGLS-LC100 Collection 3, 100 m | livre e aberto [conferir o texto] | tipo de folha e floresta aberta/fechada |
| ESA WorldCover 2021 (já em uso) | CC BY 4.0 | classe por texel |
| ICAO Anexo 14 Vol. I cap. 5 e 6, Ap. 1 e 4 | documento ICAO (referência) | placas, pintura e luzes |
| FAA AC 150/5340-18 (placas), AC 70/7460-1 (pintura e luzes de obstáculo) | domínio público | distância remanescente; equivalentes FAA das luzes (L-810, L-864, L-865) |

Cada fonte nova ganha um `CREDITS.md` junto do dado e uma linha no `CREDITS.md` da raiz.

## 3. Modelo

### 3.1 Conjunto de obstáculos (`World/Obstacles`)

- **Tipos:** mastro estaiado, torre treliçada, chaminé, torre de telecomunicação, torre de linha de transmissão,
  condutor (catenária entre duas torres), aerogerador (torre, nacele, rotor de raio R girando), guindaste fixo,
  teleférico. Cada um tem geometria de colisão simples (cápsula, caixa, catenária, disco do rotor) e um modelo de
  render (arquétipo instanciado, como as árvores).
- **Altura:** `height` do OSM; senão `ele` do topo menos o chão; senão o valor típico do tipo [est] (por exemplo, torre de
  transmissão de 230 kV ≈ 35 m; aerogerador moderno: altura do cubo pelo `generator:output` [est]), com a marca
  `HeightEstimated` que a tela do instrutor mostra.
- **Catenária:** cada vão de `power=line` entre duas torres vira y(x) = a·cosh(x/a) com a flecha de 3 % do vão [est]
  (faixa típica de projeto); até três condutores por fase e o cabo-guarda no topo.
- **Assado:** `worldgen obstacles --region … --pbf …` grava *tiles* no nível dos *tiles* de cidade (`CityTiles.Level`),
  com o mesmo cache (`ObstacleTileCache` ao lado do `CityTileCache`). O DOF entra como fonte a mais nos EUA, e o OSM
  a menos de 50 m de um obstáculo do DOF do mesmo tipo é descartado (o DOF ganha).
- **Consulta:** `ObstacleQuery.Near(ecef, radius, Span<ObstacleHit>)`, sem alocação, de qualquer *thread* (*tiles*
  imutáveis), para a física, o radioaltímetro (A4), o FLTA (A6, que hoje espera "as luzes de obstáculo",
  A6 §163) e a tela do instrutor.

### 3.2 Física contra obstáculos e copas

- **Contrato:** `Physics/Contact/IObstacleProvider` com `Query(Vec3d pointEcef, double radius, Span<ObstacleContact>)`;
  `GlobalWorld` implementa juntando o `ObstacleSet`, os prédios (`CityObstacles`, estendido para dar o polígono) e as
  árvores (§3.5). A FDM continua sem referência ao World (a regra de dependências do CLAUDE.md).
- **Pontos:** os mesmos pontos de colisão do pacote, mais esferas ao longo do bordo de ataque e da fuselagem quando o
  pacote as declara (`contact.json`, opcional; sem elas, só os pontos de hoje).
- **Rígidos** (mastro, torre, prédio, nacele de aerogerador): mola-amortecedor como o chão, pela normal da geometria;
  velocidade normal acima de `CrashSpeed` derruba, como no chão.
- **Pá de aerogerador:** o disco do rotor gira na velocidade do vento local; um ponto que cruza o disco testa a pá na
  posição dela naquele passo.
- **Fio:** o condutor resiste como uma mola de rigidez EA/L até a carga de ruptura (por exemplo, ACSR Drake ≈ 140 kN
  [verificar]), depois rompe; o impulso e o ponto de contato vão para as variáveis de dano (`damage.wire_strike`).
- **Copa:** arrasto de meio poroso F = ½·ρ·C_d·a·|V|·V sobre o volume do ponto dentro da copa (a = densidade de área
  foliar, de LAI / altura da copa [est]); tronco com diâmetro acima de 0,2 m [est] é rígido. Pousar sobre floresta
  derruba; raspar a copa com a ponta da asa dá dano e arrasto.
- **Determinismo:** a consulta lê dados imutáveis e o rotor gira pelo tempo de simulação.

### 3.3 Luzes e pintura de obstáculos

- **Escolha da luz** pela altura acima do chão e pelo tipo (Anexo 14 cap. 6; os limiares exatos a conferir):
  baixa intensidade tipo A ou B abaixo de ~45 m; média intensidade A (branca piscante), B (vermelha piscante) ou C
  (vermelha fixa) até ~150 m; alta intensidade A acima, e B nos suportes de fios. Níveis intermediários a cada ≤ 52 m
  [verificar] nas torres altas. Aerogeradores: média intensidade na nacele, sincronizadas no parque.
- **Intensidades** da tabela 6-1 (decisão 3), distribuição vertical das tabelas 6-2 e 6-3 (feixe com ângulo de elevação
  e abertura), cores do Ap. 1 (vermelho e branco aeronáuticos, as mesmas coordenadas CIE das luzes do aeródromo).
- **Dia, crepúsculo e noite** pela luminância do fundo no ponto (a mesma luminância do céu que a exposição usa),
  com os limiares das notas da tabela 6-1 [conferir].
- **Piscar:** 20–60 por minuto conforme o tipo, fase por obstáculo e comum dentro de um grupo (parque eólico, linha).
- **Render:** `ObstacleLightRenderer` reutiliza os *sprites* HDR com ofuscamento CIE 146 e a oclusão por histórico das
  lâmpadas (R-FIX item 1); as fontes contam no orçamento por *tile* da R-FIX item 2 só quando iluminam algo perto.
- **Pintura:** faixas pelo §0 decisão 4, como material do arquétipo (sem textura própria por obstáculo); balizas
  esféricas laranja de 0,6 m [verificar] nos vãos acima de vales e rios mapeados.

### 3.4 Chão nu e altura das copas

- **Chão:** o relevo da física e do render vem do FABDEM onde ele existe (decisão 5); o GLO-30 fica como fallback e
  para comparação. O aplainamento dos aeroportos e o EGM2008 não mudam.
- **Copa:** a altura do ETH (10 m) e a sua incerteza são reamostradas na grade do `SurfaceTile` (nível 11, 9,5 m), num
  canal novo `CanopyHeight` (decímetros, 8 bits até 25,5 m mais um expoente para as florestas altas, ou 16 bits).
- **Coerência:** onde o WorldCover não é árvore, arbusto ou mangue, a copa é zerada (o ETH tem ruído em áreas
  construídas); onde é árvore e o ETH dá menos de 2 m, a célula vira arbusto.

### 3.5 Posição das árvores

- Por texel de 9,5 m: número de árvores N = cobertura × área / área de copa média do arquétipo, arredondado por um
  *hash* do texel; posição, altura (a do texel ± a incerteza do ETH) e rotação por *hash*. Mesmo resultado em qualquer
  ordem de carga.
- **Exclusões:** pavimento do aeroporto, faixa e RESA da pista (o Anexo 14 limpa a *strip*), estradas e prédios (os
  canais da camada de superfície e os polígonos do OSM), água.
- **Arquétipo:** bioma (latitude, clima pelo tipo de folha do CGLS-LC100) × altura; 4–6 variações por arquétipo.
- **Estação:** caducas perdem as folhas pela data e pela latitude (fenologia por graus-dia, ou o MODIS MCD12Q2 [verificar
  licença e acesso]), cor de outono, neve nas copas pela neve do terreno (a neve já existe no shader do terreno).

### 3.6 Render da vegetação

- **Malhas** de 2–8 mil triângulos por árvore até ~300 m, folhas por cartões com alfa e *alpha-to-coverage* (o TAA
  estabiliza); sombra nas cascatas do sol.
- **Impostores octaédricos** (8×8 vistas, cor, normal e profundidade) até ~5 km; transição por *dither* temporal.
- **Longe:** a copa vira parte do terreno: o shader do terreno lê `CanopyHeight` e escurece e desloca a normal (a floresta
  vista de cima tem a textura das copas, não o chão da imagem do Sentinel-2, que já é copa).
- **Vento:** deformação no vértice pelo vento local (o `WindModel` no centro do *tile*) e pela turbulência, com os três
  níveis de Sousa (GPU Gems 3 cap. 16: tronco, galho, folha), fase por árvore.
- **Material:** folhas com transmissão (a luz atravessa: a pesquisa 11 §2 marca "SSS (vegetação) 🔴"), albedo medido
  (folha verde ~0,05–0,1 no visível [verificar fonte]).
- **Orçamento:** ≤ 1,5 ms de GPU no High a 1 600×900 numa GTX 1050 Ti sobre floresta densa a 300 m AGL; a cena nova
  `forest-low` entra no `tools/parity` com o tempo por seção e `--check-flicker` (folhas são o caso clássico de
  cintilação).
- **Depois da R2.0:** seleção, *culling* e LOD na GPU (compute + *draw indirect*); até lá, *culling* por célula na CPU
  como o `FurnitureRenderer`.

### 3.7 Rugosidade pela copa (entrega para a B2)

- Por célula do balanço de energia da B2 (1–2 km): h média, λ (área frontal por área de chão, das árvores colocadas no
  §3.5) e cobertura. A B2 calcula z₀ e d por Raupach (1994) e usa d na lei logarítmica (U ∝ ln((z − d)/z₀)).
- O vento perto do chão numa clareira ou numa pista cercada de floresta cai abaixo do da pista aberta: a B2 resolve isso
  na média a barlavento de ~1 km que ela já especifica (B2 §2.6). A W5 não muda a física do vento.

### 3.8 Placas que faltam

- **Saída de pista** (`SignKind.Information`, amarelo com inscrição preta): no lado da saída, antes do ponto de
  tangência, com o designador da *taxiway* e a seta; posição longitudinal pelo Anexo 14 5.4.3 [conferir], lateral 8–15 m
  da borda da pista (RA 3516). Gerada para toda *taxiway* nomeada que sai da pista em ângulo ≤ 90°.
- **Pista livre** (*runway vacated*, a posição com faixa preta e amarela): no fim da área sensível do ILS ou na borda da
  *strip*, de frente para quem sai.
- **Decolagem de interseção:** na posição de espera de uma interseção, "TORA restante" em metros (da tabela de pistas e
  da geometria do OurAirports).
- **Identificação de posição:** na cabeça de cada posição de estacionamento com referência no OSM.
- **Entrada proibida:** obrigatória, onde uma *taxiway* de mão única (OSM `oneway=yes`) proíbe o sentido.
- **Distância remanescente:** branco sobre preto, milhares de pés restantes, a cada 1 000 ft (AC 150/5340-18), nos dois
  lados ou num só conforme o país; habilitada por país (tabela `data/airports/sign-practices.json`, EUA e Canadá de
  início, mais o que um pacote de aeroporto declarar).
- **Modo a)** abaixo de 800 m de RVR (decisão 11): o RVR é o do campo de tempo no aeroporto.
- **Atlas:** as classes novas ganham linhas no `SignAtlas`; a distância remanescente usa a fonte das placas.

### 3.9 Biruta e sombra do mobiliário

- **Biruta:** vento no ponto dela pelo `WindModel` com turbulência (o mesmo que o avião sente), filtrado pela
  dinâmica do pano (primeira ordem, constante de tempo ~1 s [est]); a pose de hoje (`WindsockPose`) recebe esse vento.
  Teste: com rajada de 10 kt sobre 15 kt, a biruta oscila e nunca fica cheia abaixo de 15 kt (Anexo 14 5.1.1: o cone
  enche a ~15 kt [conferir]).
- **Sombra:** o mobiliário (placas, antenas do ILS, estruturas das luzes, cercas, pontes) entra nas cascatas de sombra
  do sol com o *pre-pass* do `Model.fx`.

## 4. Entradas e saídas, referenciais, dependências, frequência

- **Entradas:** extratos PBF do OSM e o DOF (assados pelo `worldgen`); ETH, FABDEM e CGLS-LC100 (camadas do `worldgen`,
  na grade dos *tiles*); data, vento e RVR do tempo; posição dos pontos de contato.
- **Saídas:** `ObstacleSet` por *tile*; `IObstacleProvider` para a física; canais `CanopyHeight` e `LeafType` no
  `SurfaceTile`; (h, λ, cobertura) por célula para a B2; variáveis `damage.wire_strike`, `damage.tree_strike`,
  `damage.obstacle_strike`; placas novas no `AirportFurniture`.
- **Referenciais:** posições em lat/lon no assado, ECEF na consulta da física, ENU do *tile* no render (as regras do
  CLAUDE.md).
- **Dependências:** física após a W5.1 (dados); render da vegetação com instâncias já, GPU-driven depois da R2.0; z₀
  pela B2; FLTA pela A6; radioaltímetro pela A4 (sobre copas, lê o topo da copa e não o chão nu: o mesmo resultado
  de hoje com o DSM).
- **Frequência:** consulta de obstáculos a 240 Hz só para pontos a menos de 200 m de um obstáculo (o resto é um teste
  por célula); vento nas árvores por quadro; estação por dia simulado.

## 5. Limites de validade

- Obstáculos só onde o OSM ou o DOF os têm; altura estimada marcada.
- Árvores são arquétipos, não espécies; a densidade sai da cobertura média do texel, sem árvores isoladas medidas.
- A copa como meio poroso dá a ordem de grandeza do arrasto; a dinâmica de quebra de galhos não é modelada.
- Fios: só os de `power=line` (alta tensão); fios de distribuição e de telefone (`power=minor_line`) ficam fora na
  primeira versão (densidade e altura muito incertas).
- Sem gramíneas 3D nesta frente (grama de aeródromo já tem detalhe no terreno).

## 6. Critérios de aceite e testes

| Teste | Onde | Critério |
|---|---|---|
| `ObstacleTilesRoundTrip` | `World/ObstacleTests.cs` | assar e ler um *tile* devolve os mesmos obstáculos; catenária com a flecha pedida |
| `DofAndOsmAgree` | idem | numa região dos EUA com DOF, a fração de torres > 60 m do DOF achadas no OSM e o erro de altura são medidos e gravados (sem limite: é a medida da cobertura) |
| `AircraftHitsAMast` | `FlightDynamics/ObstacleContactTests.cs` | o avião voado pelo `SimHarness` contra um mastro de 100 m a 140 kt derruba (`damage.crashed`); a 5 m de distância, nada |
| `WireStrikeBreaksTheConductor` | idem | a ponta da asa contra um condutor dá impulso limitado pela carga de ruptura e `damage.wire_strike`; o avião segue voando |
| `TreeCanopyDrag` | idem | rolar para fora da pista para uma floresta desacelera e derruba acima de `CrashSpeed`; a ponta da asa na copa dá arrasto e dano |
| `ObstacleLightTable` | `World/ObstacleLightingTests.cs` | intensidade por tipo e por fundo = tabela 6-1; escolha do tipo pela altura; piscar na faixa e sincronizado no parque |
| `ObstacleMarkingBands` | idem | faixas: ímpares, extremidades escuras, largura min(1/7, 30 m) |
| `BareEarthUnderForest` | `World/CanopyTests.cs` | em três regiões (Cantareira, Tijuca, Amazônia perto de SBMN), média de (GLO-30 − FABDEM) contra a altura de copa do ETH: resíduo e desvio gravados; decisão 5 pelo resíduo ≤ 3 m |
| `TreesArePlacedDeterministically` | idem | mesmas árvores em qualquer ordem de carga e em qualquer *thread*; nenhuma na *strip*, em pavimento, prédio ou água |
| `RadioAltimeterOverForest` | `FlightDynamics/RadioAltimeterTests.cs` (A4) | sobre floresta, o RA lê o topo da copa como hoje, com o chão nu por baixo |
| `RoughnessFromCanopy` | `Weather/BoundaryLayerTests.cs` (com a B2) | z₀ e d de Raupach para h e λ conhecidos; no limite denso ≈ 0,1·h e 0,67·h |
| `NewSignsAtSbgr` | `World/AirportFurnitureTests.cs` | SBGR: placas de saída em todas as saídas nomeadas, no lado certo; decolagem de interseção com a TORA da tabela; sem distância remanescente (Brasil); KSFO: distância remanescente a cada 1 000 ft |
| `SignLuminanceByRvr` | `Engine` (atlas) | b) acima de 800 m de RVR, a) abaixo, medidos no atlas como hoje |
| `WindsockFollowsGusts` | `FurnitureTests` | com rajada, a pose varia com o vento local e a constante de tempo do pano |
| Paridade | `tools/parity` | cenas novas `forest-low` (300 m AGL sobre floresta, dia), `obstacles-night` (linha de transmissão e parque eólico à noite) e `sbgr-exit-signs`; GPU ≤ 1,5 ms da vegetação; cintilação medida; nenhuma métrica das cenas existentes pior |
| Fotos | `docs/research/` | floresta de baixa altura e torres com luzes à noite contra fotos de referência (contraste, cor, densidade), como nas nuvens |

## 7. Prioridade e custo

| Fase | Conteúdo | Custo | Depende de |
|---|---|---|---|
| W5.1 | obstáculos assados (OSM + DOF), luzes e pintura, placas que faltam, brilho a), biruta com rajadas, sombra do mobiliário | ~8 dias | — |
| W5.2 | canopy ETH e tipo de folha no `SurfaceTile`, medida DSM × FABDEM, troca para o chão nu (com o OK do dono para o download do FABDEM e o novo assado do relevo) | ~5 dias | W5.1 não |
| W5.3 | árvores: arquétipos no Blender, posição, render com instâncias e impostores, vento, estação, paridade | ~12 dias | W5.2 |
| W5.4 | física: `IObstacleProvider`, mastros, prédios, fios, copas, pás | ~6 dias | W5.1, W5.2 |
| W5.5 | entrega de (h, λ) para a B2; seleção na GPU | ~3 dias | B2, R2.0 |

Os obstáculos e as placas (W5.1) entram cedo: o FLTA da A6 espera por eles. A vegetação vem depois da R-FIX e cabe
antes da R2.0 com instâncias.

## 8. Arquivos que mudam ou nascem

```
src/WingSim.Physics/Contact/IObstacleProvider.cs           contrato da consulta de obstáculos (novo)
src/WingSim.World/Obstacles/ObstacleSet.cs                 tipos, geometria, catenária (novo)
src/WingSim.World/Obstacles/ObstacleTileCache.cs           cache de tiles (novo)
src/WingSim.World/Obstacles/ObstacleLighting.cs            escolha e características das luzes, pintura (novo)
src/WingSim.World/Vegetation/CanopyLayer.cs                altura e tipo de folha no SurfaceTile (novo)
src/WingSim.World/Vegetation/TreePlacement.cs              posição determinística por texel (novo)
src/WingSim.World/City/CityObstacles.cs                    polígono do prédio para a colisão
src/WingSim.World/GlobalWorld.cs                           IObstacleProvider
src/WingSim.World/Terrain/Layers/SurfaceTile.cs            canais CanopyHeight, LeafType
src/WingSim.World/Airports/AirportFurniture.cs             placas novas (SignKind.Information, distância remanescente)
src/WingSim.FlightDynamics/GroundReactions/ContactPointsComponent.cs  contato com obstáculos e copas, variáveis de dano
src/WingSim.Engine/Graphics/Vegetation/                    VegetationRenderer, ImpostorAtlas (novo)
src/WingSim.Engine/Graphics/Obstacles/                     ObstacleRenderer, ObstacleLightRenderer (novo)
src/WingSim.Engine/Graphics/Airport/FurnitureMaterials.cs  atlas das placas novas, brilho a)
src/WingSim.Engine/Graphics/Airport/FurnitureRenderer.cs   biruta pelo vento local, sombra
src/WingSim.Shaders/Passes/Vegetation.fx                   árvores, impostores, vento, transmissão (novo)
src/WingSim.Shaders/Terrain/TerrainLayers.hlsli            copa distante no terreno
tools/worldgen/ObstacleCommand.cs, CanopyCommand.cs        assados (novos)
tools/blender/vegetation/                                  arquétipos Weber–Penn e impostores (novo)
data/airports/sign-practices.json                          países com distância remanescente (novo)
tests/WingSim.Tests/World/ObstacleTests.cs, CanopyTests.cs, ObstacleLightingTests.cs (novos)
tests/WingSim.Tests/FlightDynamics/ObstacleContactTests.cs (novo)
docs/WORLD_DATA.md, docs/CODEMAP.md, READMEs do World, Engine, Shaders e tools
```
