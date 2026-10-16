# WingSim — Arquitetura

Simulador de voo realista em .NET 10 + MonoGame (Native, Vulkan: Linux / Windows / macOS).

## Princípios

1. **Física em `double`, render em `float`.** Toda a simulação usa SI e precisão dupla em coordenadas
   ECEF (WGS-84). O render converte para coordenadas relativas à câmera só no final.
2. **Camadas com dependência em um único sentido.** Física não conhece MonoGame. MonoGame não decide física.
3. **Dados, não código.** Aeronaves, aeroportos e clima vêm de arquivos JSON. O código implementa modelos genéricos.
4. **Passo fixo e determinístico.** A física roda a 240 Hz; o render interpola entre dois estados.
5. **Zero alocação no loop quente.** Structs, `Span<T>`, layout SoA e `Vector<T>` (SIMD portátil AVX2/NEON).

## Projetos

```
WingSim.Core         Matemática double (Vec3d, Quatd, Mat3d), WGS-84, unidades e tabelas. Sem dependências.
WingSim.Physics      Corpo rígido 6-DOF em ECEF rotativo (RK4, J2, Coriolis), contato e contratos de solo.
WingSim.Environment  Atmosfera US-1976, ISA±ΔT/QNH, vento em camadas, turbulência Dryden, sol e clima.
WingSim.World        Terreno (procedural → DEM real), aeroportos/pistas, IGroundProvider.
WingSim.Sdk          API pública dos pacotes: barramento de variáveis, base dos scripts.
WingSim.Scripting    Compilação (Roslyn) e hospedagem dos scripts dos pacotes.
WingSim.Packages     Formato do pacote: manifesto, variáveis, animações, luzes, câmeras, desempenho.
WingSim.FlightDynamics O modelo de dinâmica de voo (FDM), data-driven: aerodinâmica por elementos de pá, propulsão, trem de pouso,
                     comandos, massa/CG/combustível, estrutura elástica (asa flexível), sistemas.
WingSim.Simulation   Orquestração: mundo, entidades, relógio de passo fixo, snapshots para o render.
WingSim.Engine       MonoGame (Native, Vulkan): render (log-depth, HDR), streaming de terreno, céu, malhas glTF com
                     skin, input, câmeras e HUD.
WingSim.Game         Executável: ciclo de vida do MonoGame, conteúdo (shaders de src/WingSim.Shaders, fontes).
WingSim.Shaders      A biblioteca de shaders SM 6.0 (DXC → SPIR-V).
tests/WingSim.Tests  Validação numérica (atmosfera, geodésia, integrador e, depois, performance da aeronave).
```

Dependências (referências de projeto; o grafo real, conferido pelo `ArchitectureTests`, está no `docs/CODEMAP.md`):
`Core ← {Physics, Environment, Sdk}`, `Physics ← World`, `Sdk ← Scripting`, `{Core, Environment} ← Packages` (formato dos
pacotes), `{Core, Physics, Environment, Sdk, Packages} ← FlightDynamics`, `{World, FlightDynamics, Packages, Scripting} ← Simulation ←
Engine ← Game`. O Environment não depende do Physics; o Engine lê o Packages, nunca o FDM diretamente.

### Backend gráfico

A decisão, o plano e o histórico estão em [research/12-monogame-backend.md](research/12-monogame-backend.md).

- **Vulkan:** MonoGame 3.8.6 Native do fork do WingSim (`monogame/`, fonte versionado): o runtime nativo
  (`monogame/runtime`: blend independente por alvo, render targets preservados entre quadros, layout inicial,
  timestamps de GPU, as correções de quadros em voo, a captura assíncrona, compute e recursos de armazenamento), o
  `MonoGame.Framework` em C# (`monogame/framework`, referência de projeto) e o processador de efeitos do MGCB
  (`monogame/pipeline`). O build do Game para sem a biblioteca do runtime.
- **Shaders:** a biblioteca SM 6.0 de `src/WingSim.Shaders`: DXC → SPIR-V, um cbuffer por estágio, 16 texturas por
  estágio. Desde a R2.0 os efeitos podem ter passes de compute (`cs_6_0`), buffers estruturados e imagens de
  armazenamento (`RWTexture2D`), e os perfis SM 6.5 existem para o `RayQuery` (recusado ao carregar até a R2.4); o
  quadro roda compute depois da cena opaca pelo gancho `FrameRenderer.SceneCompute` (`monogame/issues/005`–`008`).
- **O DesktopGL** (SM3, MojoShader) foi apagado na troca e não é referência de nada (decisão do dono, 2026-10-16): a
  régua do visual é o MSFS 2024 como mínimo, medida contra fotografias reais (CLAUDE.md); `tools/parity` serve só
  para não regredir em relação ao `main` anterior. Os limites de SM3 citados em seções antigas são históricos.

## Referenciais

| Referencial  | Eixos                      | Uso                                             |
|--------------|----------------------------|-------------------------------------------------|
| ECEF         | WGS-84                     | estado do corpo rígido (posição/velocidade)     |
| NED local    | Norte, Leste, Baixo        | Euler, vento, instrumentos                      |
| Corpo        | X frente, Y asa dir., Z baixo | forças e momentos, geometria da aeronave     |
| Render (ARS) | ENU de uma âncora, Y-up    | MonoGame; câmera sempre na origem               |

Convenção de quaternions: `qAToB.Rotate(vA) == vB`, compostos como `qAToC = qBToC * qAToB`.

## Loop de simulação

```
Update(dtReal):
  input → comandos do piloto
  acumulador += dtReal * timeScale
  enquanto acumulador >= 1/240:
      atuadores (limite de taxa), vento/turbulência
      RK4 do corpo rígido (aero + propulsão + trem + estrutura)
      estados internos: rotores (N1/N2), estrutura elástica, combustível/CG
  alpha = acumulador / dt  → render interpola estado anterior/atual
```

## Modelo de voo

**Aerodinâmica por elementos (blade element / strip theory).** Cada superfície (asa, estabilizador,
deriva, winglet) é dividida em faixas ao longo da envergadura. Cada faixa calcula a velocidade local
(`v + ω×r + vento + downwash + jato do motor`), α local, Mach e Reynolds, e consulta a polar 360° do
perfil, corrigida por flap, slat ou spoiler. Assim, amortecimento, efeito diedro, guinada adversa,
estol assimétrico e parafuso **emergem da geometria**, sem derivadas de estabilidade fixas.

Essa escolha também é o que torna a asa flexível possível: a carga já é calculada faixa por faixa ao
longo da envergadura, que é exatamente a entrada que o modelo estrutural precisa.

## Pacotes de aeronave

O simulador não tem nenhuma aeronave hard-coded. Cada veículo é um pacote com dados, modelo,
animações e scripts C#, ligados por um barramento de variáveis. Ver [AIRCRAFT_PACKAGES.md](AIRCRAFT_PACKAGES.md).
Aeronave principal: **Boeing 737 MAX 8** (modelo de SAIMON584Models, CC-BY-4.0, ver `CREDITS.md`).

## Validação

O modelo de voo é validado por testes que "voam" a aeronave com um piloto automático simples e
comparam com dados reais (`tests/WingSim.Tests/B737FlightTests.cs`): decolagem, cruzeiro, estol, e
equilíbrio no solo. Qualquer mudança em `flight_model.json` ou nos componentes precisa manter esses
testes verdes.

Próximas fases: ver [ROADMAP.md](ROADMAP.md).

## Iluminação da cena

`Graphics/Lighting` (orquestrado por `SceneLighting`, chamado pelo `FrameRenderer` antes do céu) e
`Shaders/Lighting.fxh` (incluído por qualquer shader iluminado, que só chama `ShadeSurface`):

- **Sombras do sol (CSM):** uma cascata "foco" de 2048² ajustada à esfera do avião (≈2 cm/texel), que
  dá a autossombra e, por construção, toda a sombra do avião no chão; mais 3 cascatas da vista (splits
  práticos, esfera, snapping de texel) para outros projetores (terreno, prédios; desligadas enquanto o
  mundo é plano). Profundidade em R32F (escolha da época do DesktopGL, que não amostrava texturas de profundidade; mantida no Vulkan),
  PCSS com o tamanho angular real do sol (penumbra = distância × tan 0,27°), normal offset + bias por
  inclinação. A sombra das nuvens (`CloudShadow`, as cascatas de transmitância de `CloudShadowCascades`: um mapa de
  Beer por camada ao longo do sol, perto 512² em 60 km e longe 256² em 800 km, cada linha entrando na pilha pelo topo
  da camada mais alta em qualquer elevação do sol) multiplica o sol direto no próprio shader.
- **IBL do céu vivo:** irradiância em harmônicos esféricos L2 projetados na CPU a partir das mesmas
  tabelas do céu (sem read-back), separada em céu e chão iluminado; especular GGX pré-filtrado num atlas
  octaédrico de 5 níveis (o MonoGame não renderiza em mips), tabela DFG (split sum) e compensação de
  espalhamento múltiplo (Fdez-Agüera). O hemisfério de baixo é o chão com a névoa, escurecido onde a
  sombra do avião o cobre (sem luz vazando sob as asas).
- **AO:** GTAO em ½ resolução a partir de um pré-passe de profundidade + normal, com blur 4×4 e
  upsampling bilateral; afeta só a luz indireta (multi-bounce no difuso, oclusão especular de Lagarde),
  combinado com o AO do material (`Surface.Occlusion`).

- **Luzes locais e noite:** as luzes externas do pacote (`lights.json`, ver AIRCRAFT_PACKAGES §7) chegam
  ao `FrameRenderer.Lights` a cada quadro. `LocalLightBudget` escolhe 12 (fluxo / (d² + 40²)) para
  `ShadeSurface` (lobo duplo, inverso do quadrado, plano de sombra por luz; ≈1,4 ms numa GTX 1050 Ti a
  1600×900 com as 12); todas viram sprites HDR (`Lights.fx`) com extinção por névoa e Rayleigh. O
  sprite entrega exatamente E = I·T/d² no olho, dividido pela PSF de ofuscamento (`Glare.fxh`, CIE 146:2002:
  10/θ³ + (5/θ² + 0,1p/θ)(1 + (A/62,5)⁴), A = 40, p = 0,5; 27,7 % além de 0,1°): imagem nítida da lente + halo
  com o formato CIE, inteiro para o olho ou com os 2 % de uma lente de câmera (VGI 1–3 %, ISO 9358; padrão),
  escolha "Light glare" nas configurações / `--glare camera|eye`. O alcance do halo vem da exposição adaptada
  (lida no pixel shader; na época do MojoShader não havia fetch de textura no vertex shader, então o quad é dimensionado
  na CPU para EV ≥ −3). Medido (EV100 −1,5, 1600×900): luz de navegação de 40 cd a 50 m satura 3,3 px (câmera) /
  7,5 px (olho); `LightGlareTests`.
  **Sombras das luzes locais** (`LocalShadows`, `LOCAL_LIGHT_SHADOWS` em Model.fx e Pavement.fx): a cada quadro
  as 2 luzes com `CastsShadows` (projetores do pátio, faróis spot do avião) que mais iluminam o avião (fluxo /
  max(d², R²)) ganham um mapa em perspectiva (atlas 2×1, R32F, profundidade linear ao longo do eixo da vista;
  512² no Medium, 768² no High, 1024² no Ultra) só com o exterior do avião (as partes `interior` ficam de fora): do
  mastro, o cone pela esfera do avião (contém toda a sombra no chão); do farol no avião, o cone inteiro até o corte
  (até 75°). Os faróis do avião têm mapa onde há *slot* (Medium e acima), com a câmera fora da cabine: sem mapa um farol ilumina através da
  fuselagem, e o transbordo do farol de pouso do A320 pintava a fuselagem dianteira através da carenagem (R-FIX item
  7; antes só em Ultra, e o mapa ia só até 0,5 % do pico do feixe). Acima de 200 lux de luz do dia nenhum
  mapa (de dia os faróis de pouso passavam no orçamento e custavam +1,7 ms à toa). PCF de 8 amostras; o pavimento, que tem os projetores por vértice, subtrai por
  pixel a luz dos mastros sombreados (`FloodlightShadowLoss`). Duas é o que cabe: o Model.fx tinha 7 registradores
  livres (forma compacta de 3 float4 por luz) e o Pavement.fx usa `MAX_LOCAL_LIGHTS 10` para caber. Presets: High/
  Ultra 2, Medium 1, Low 0; `--lighting nolocalshadows`. Medido no pátio (GTX 1050 Ti, 1600×900): +0,48 ms de
  mapas, +0,3 ms no pavimento, +0,15 ms no avião. **Retorno das poças dos faróis:** a luz que os faróis
  (pouso, curva, táxi) põem no chão é integrada por feixe (64 direções pesadas pela distribuição) e vira uma luz
  `GroundBounce` no centro de fluxo das poças, ρ = 0,25, com o lobo e o raio de fonte das poças do pátio: o
  ventre, o nariz e os motores deixam de ser silhueta preta sobre a própria poça.
  **Reflexos das luzes do aeroporto** (`EnvironmentLighting`, camada noturna, só no shader do avião): abaixo de
  50 lux horizontais, um segundo atlas especular vê, do avião, (1) as poças das 8 luzes que mais iluminam o chão
  em volta (mastros e faróis do avião, avaliadas por texel no chão do Ibl.fx, ρ = 0,25) e (2) as luzes
  aeronáuticas do aeroporto (até 8 km) espalhadas no mapa octaédrico pela técnica `Environment` do
  AirportLights.fx: E = I(rumo à sonda)·T/d² como radiância E/Ω num tent de 1 texel, Ω = 4·L1(d)³/N² exato
  (`Octahedral.TexelSolidAngle`, soma 4π). O pré-filtro GGX dá os reflexos para cada rugosidade. Os projetores
  do pátio ficam fora (já são luzes locais com sombra), e também todas as luzes a menos de 60 m do avião: estas
  não são "ambiente distante". Como texel do mapa, os poucos lux de uma luz a 15 m viravam um brilho uniforme no
  avião inteiro (o "avião todo dourado" com as barras de ALS à frente da cabeceira deslocada de SBGR 10L, 37 de
  40 lux). Até 4 grupos delas, uma barreta ou alguns dispositivos a menos de 4 m, viram luzes locais
  (`AirportScenery.AddNearLights`). Cada grupo leva o feixe do dispositivo (lobo redondo de mesmo ângulo sólido,
  piso omnidirecional como spill), a soma das intensidades rumo ao avião e nada abaixo do pavimento. Medido
  (`Airport lights at the aircraft` nas capturas): 39,8 lux físicos no E-2D (pacote arquivado), dos quais 36,8 entregues pelas luzes
  próximas e 2,2 pela camada do IBL. Só o desenho do avião usa o atlas local (`ModelRenderer`). Terreno,
  pavimento, prédios e mobiliário continuam com o atlas só de céu (a sonda está no avião; longe dele os reflexos
  viriam do lugar errado). Reconstruído só o atlas local,
  quando a sonda anda > 1 m ou as luzes mudam, no máximo a cada 3 quadros: 0,09 ms em média na aproximação.
  `--lighting nolightlayer`. **Pista molhada:** cada luz aeronáutica ganha um sprite no reflexo (imagem
  espelhada no filme d'água, técnica `Mirror`): o feixe rumo ao ponto de reflexo × Fresnel da água (Schlick,
  F0 = 0,02, ~0,8 rasante) × molhamento, esticado ao longo da visada por 2α (rugosidade 0,12 molhado, 0,02 em
  poça), só onde o chão no ponto de reflexo é o que se vê e nunca acima da própria luz. O céu
  noturno sem lua tem 2,5e-4 cd/m² no zênite (21,6 mag/arcsec²), mais claro no horizonte (van Rhijn +
  extinção, Krisciunas & Schaefer 1991), ≈1,1e-3 lux no chão. A exposição automática mede até EV100
  −7,5 (olho adaptado ao escuro; com a compensação noturna de −2,5 EV a exposição aplicada fica em −5);
  à noite, o medidor dá meio peso ao que passa 4 EV acima da adaptação (a poça do farol de pouso e os
  flashes ofuscam em vez de escurecer o resto). O deslocamento de Purkinje é por pixel: lâmpadas e a
  pista iluminada mantêm a cor, o chão sob as estrelas fica azulado e sem cor.

`--lighting noshadows,noibl,noao,nolocal` desliga partes (comparações e custo por recurso);
`--lighting debug-ao|debug-visibility|debug-environment` mostra um termo isolado.

## Cor, exposição e transformação de display

Validado contra referências medidas (ColorChecker, CIE, IES), não por gosto; números em
`docs/screenshots/look-colorchecker.md`.

- **Exposição:** cena → display por `π·100/(C·2^EV)` com a constante de fotômetro incidente da ISO 2720
  (C = 250, `Photometry.DisplayExposure`): uma superfície lambertiana de albedo ρ sob a luz lida por um
  fotômetro incidente vira exatamente ρ (cinza 18 % → 0,18; "Sunny 16": EV100 ≈ 15 ao sol). A automática
  mistura, de dia, a leitura incidente (75 %) com a refletida ponderada ao centro; com o sol abaixo de 20°
  e à noite volta à refletida. A incidente é o sol × a sombra média das nuvens num disco de raio 5× a altura
  sobre o chão (200 m–8 km) na altura da câmera, mais a luz difusa que a coluna de nuvens deixa passar na câmera
  (transporte em colunas, N1 §3.2): a sombra de uma nuvem na câmera não diz nada do mar ensolarado que ela olha, e
  dentro e debaixo da nuvem a luz é a difusa. Cenas de teste
  (`--check-exposure min:max` sai com código 4 fora da faixa; a linha `Exposure:` mostra as duas leituras):
  dentro de Cu a 7200 ft 12,9 → 15,1; mar a 6000 ft sob Cu esparso 13,2 → 14,9; Cu sobre o mar a 5000 ft
  13,4 → 14,5; nublado (St 8/8) na pista 13,1 → 13,6; pista ensolarada 15,7 (igual). À noite (EV adaptado
  < 4, plena abaixo de 0) a leitura refletida vira o máximo entre a média log do quadro e o **nível do que
  está aceso**: a média log ponderada pela luminância (limitada a 32 cd/m², então lâmpadas não contam mais que
  uma janela), mostrada no cinza médio antes da compensação noturna. A média do quadro inteiro ficava stops
  abaixo de toda superfície iluminada (céu, mar e telhados pretos) e estourava paredes e pátio. Paulista a
  1300 ft às 20:30: EV −0,7 → +1,0–1,6 (referência de câmera f/2, 1/30 s, ISO 3200 ≈ EV 1,9: paredes escuras,
  mosaico de janelas); Copacabana do mar −5,5 → +1,2–1,7; pista de SBGR às 21:00 −2,1 → +0,9. Emissores
  saturados (placa mandatória do Anexo 14, janela de 2700 K) mantêm a matiz no tonemap (caminho para o branco
  pela luminância com 2 stops de folga, em Oklab). `--exposure EV` fixa.
- **Transformação** (`PostSettings.Tonemapper`, F10, `--tonemap`; referência de CPU em
  `Post/DisplayTransform.cs`, conferida contra a GPU a ±2 códigos): padrão **photographic** — curva no
  maior canal preservando razões RGB (matiz), cinza médio 0,18 → 0,18, gama de sistema 1,15 (Hunt,
  ambiente de visualização escuro), branco difuso perto do branco do display, ombro curto com caminho
  para o branco, ganho de croma 1,2 limitado ao gamut (efeito Hunt). Look opcional **filmic**
  (`--look filmic`); PBR Neutral, AgX base e **measurement** (linear, para ler albedos) continuam.
  ColorChecker sob o sol a 60°: measurement ΔE00 médio 2,5; padrão 3,5 com croma ×1,08 e |Δh| 2°;
  o AgX base anterior dava 6,4 com croma ×0,70 (gama de sistema 0,80, branco em sRGB ~200).
- **Balanço de branco** (`--white-balance`): padrão **daylight** — câmera fixa em "luz do dia" (o
  iluminante do meio-dia claro do modelo → D65): sombra azulada, pôr do sol quente. `adaptive` (olho) e
  `illuminant` (cartão cinza) existem.
- **Atmosfera:** a visibilidade (`SkyLighting.VisibilityM`, `--visibility km`, padrão 50 km) define o
  aerossol por Koschmieder (β = 3,912/V); a perspectiva aérea usa o mesmo ar do céu (aerossol cinza +
  Rayleigh por canal, escala 8 km), o in-scatter das linhas de chão da tabela do céu quando se olha para
  baixo, e perde a parcela do sol direto sob sombra de nuvem. Céu validado contra o céu claro padrão
  CIE (tipo 12) escalado pelo difuso IES, cromaticidade medida do zênite e Koschmieder.
- **Cena de teste:** `--scene colorchecker --screenshot x.png` (céu limpo, sol a 60°, carta e painéis de
  albedo na pista) grava `x.md` com ΔE00, croma e matiz por patch para cada transformação, mais as
  imagens measurement/before/after.

## Anti-aliasing

MSAA não é usado (pesquisa 12, varredura final, item (e)): o runtime Vulkan aceita alvos multisample, mas resolve só o
primeiro anexo do MRT com filtro de caixa; a cena escreve cor, profundidade linear e movimento, que não se resolvem por
média, e o MSAA não trata o *aliasing* de sombreamento nem o de *alpha test* (o TAA continua necessário); custaria
≈ 115 MB de alvos em 1600×900 4×. Na época do DesktopGL um alvo multisample era sempre RGBA8, e a cena é HDR. `--aa taa|smaa|fxaa|off` escolhe o filtro (F3 alterna; padrão TAA) e
`--render-scale 0.5–2` muda a resolução da cena (acima de 1 = supersampling; até 4 pela linha de comando,
para capturas de referência 4×4 com `--aa off`); ver `FrameRenderer`.

- **TAA** (`Post/TemporalAntiAliasing`, `PostTemporal.fx`; Karis 2014, Pedersen/INSIDE 2016, Salvi 2016):
  toda a cena rasteriza com um jitter subpixel Halton(2,3) de 8 amostras (média zero) embutido em
  `RenderContext.Projection`/`ViewProjection`; `UnjitteredViewProjection` fica para o que é desenhado
  depois do resolve. O céu desloca os raios pelo mesmo jitter. Movimento: o avião escreve o próprio
  vetor (`IFrameScene.DrawMotionVectors`, `HdrTargets.Motion` com depth buffer próprio; transformação e
  paleta de bones do quadro anterior, relativas à câmera anterior); o resto é reprojetado a partir da
  profundidade linear com o deslocamento da câmera calculado em `double`
  (`TemporalMath.CurrentToPreviousClip`). O resolve roda em HDR antes de bloom/exposição, num espaço
  tonemapeado reversível c/(1+Y): reconstrução gaussiana σ = 0,4 px na cruz de 5 amostras, profundidade
  mais próxima num X (dilata silhuetas), histórico Catmull-Rom (5 taps; 1 tap se parado), clipping na
  caixa de variância YCoCg (γ = 1,5), rejeição por desoclusão com 1000/profundidade guardado no alfa do
  histórico, peso do quadro atual 0,04 parado → 0,2 a 6 px/quadro. O alargamento da caixa para geometria
  estática cai com a velocidade na tela, 1/(1 + (v/1,5 px)²), em vez de desligar a ¼ px: na corrida de
  decolagem o aeroporto distante anda frações de pixel por quadro e guarda o histórico, a pista perto (e a
  sombra do avião nela) anda vários e fica com a caixa justa. Além de 150–500 m a caixa tem um piso de ¼ da
  luminância (faixas de taxiway a 2 km na mesma profundidade da grama somem da vizinhança nos quadros em
  que o jitter não as acerta). Um elemento fino mais próximo que tudo em volta (mastro, beirada de telhado)
  num pixel que anda < 1 px/quadro foi só perdido pelo jitter, não desocluído: o histórico fica, sem clip,
  atualizado devagar; só objetos em movimento (alfa −(1 + 1000/profundidade) no histórico, que sobrevive
  também no céu) deixam rastro a rejeitar: um pixel do mundo estático nunca herda o histórico de um objeto
  em movimento, e pixels reprojetados com o movimento do avião (inclusive o céu ao lado, pela dilatação em
  X) mantêm a rampa estrita de ¼ px. O céu não tem piso de caixa. Sem isso, o E-3A (pacote arquivado) rolando contra o céu
  deixava rastros pontilhados (504 px/quadro → 0, `rq-taa-ghost-roll.png`). Todo histórico (TAA, nuvens, meio próximo) passa por `Finite()` (`Finite.fxh`): NaN/Inf
  viram 0 em vez de se espalharem. Medido na corrida da 10L de SBGR (`--camera tail`, 6 s de potência,
  `--dump-frames`): na faixa do horizonte, p99,9 da variação entre quadros 21 → 6 níveis e pixels com
  > 40 níveis 0,028 % → 0,007 %; na faixa de nuvens logo acima, 24 → 9 e 0,038 % → 0,0025 %
  (`rq-shimmer-roll.png`). Contra a referência 4×4 (terreno plano), o erro médio na faixa do horizonte
  sobe de 6,0 para 8,2 níveis: o preço é um pouco de suavização ao longe. Depois, nitidez adaptativa (estilo
  CAS, `--sharpen`, padrão 0,5) no passe de tonemap, fora do histórico. Sprites das luzes e lens flare
  são desenhados depois do resolve, sem jitter, com teste de profundidade manual (não entram no
  histórico: um strobe não deixa rastro). O vidro escreve vetor de movimento junto com o avião. As nuvens
  são compostas antes do TAA; o renderizador de nuvens pode ignorar o jitter (ver `RenderContext.Jitter`),
  mas deve reprojetar com `UnjitteredViewProjection`.
- **SMAA 1x** (`Post/Smaa`, `PostSmaa.fx`, preset HIGH; Jimenez et al. 2012, MIT) e **FXAA 3.11** rodam
  na imagem tonemapeada de 8 bits.
- **Render scale:** reamostragem separável em HDR (Mitchell-Netravali para reduzir, Catmull-Rom para
  ampliar, no espaço c/(1+Y)) antes do bloom (`Post/HdrResampler`). Abaixo de 1 o upscaler é escolhido em
  Configurações (`PostSettings.Upscaler`, `--upscaler auto|taau|fsr1`): TAAU (o próprio resolve TAA escreve a
  resolução de saída) ou AMD FSR 1 (`Post/FsrUpscaler`, `PostFsr.fx`: EASU + RCAS no espaço reversível
  c/(1+max)); Auto = TAAU com TAA, FSR 1 sem TAA (matriz medida, pesquisa 12, varredura final, item e).
- **Custo** (GTX 1050 Ti, 1600×900, `--gpu-timing`, timestamps de GPU): resolve TAA 0,54–0,60 ms, passe de
  vetores de movimento ≈0,25 ms (196 draw calls; limitado pela submissão), CAS ≈0,19 ms; SMAA ≈0,5 ms,
  FXAA ≈0,26 ms; render scale 1,5 ≈1,1 ms de reamostragem além da cena maior.
- **Captura:** `--dump-frames dir --frames N` salva cada quadro com passo fixo de 1/60 s (mesmos instantes
  em qualquer configuração) para medir estabilidade temporal e comparar filtros.
  - O primeiro quadro contado reinicia todas as sequências temporais (`FrameRenderer.RestartTemporalSequences`:
    jitter do TAA, fases de jitter das nuvens e da névoa, dither, exposição, históricos). Os quadros desenhados
    enquanto o terreno carrega dependem da carga da máquina; antes, cada execução começava com outra fase de
    jitter e duas execuções idênticas diferiam em todas as bordas.
  - **Resíduo entre execuções idênticas** (início `--benchmark clear`): ≈ 300 pixels > 8 níveis, todos no
    horizonte (prédios da cidade e relevo distantes). O LOD do que é carregado em segundo plano depende do
    caminho da carga: o orçamento de triângulos da cidade (`CityRenderer.UpdateBudget`) se ajusta quadro a
    quadro e para em qualquer ponto da sua histerese. Esse estado é estável dentro de cada execução, então não
    pisca. Pelo bloom e pelo fotômetro, vira ±1–2 níveis no resto da imagem.
  - `--check-flicker ppm` (com `--dump-frames`) sai com código 7 se mais que `ppm` partes por milhão dos
    pixels-quadro variam > 8 níveis entre quadros consecutivos. No início `--benchmark clear`: 470–940 ppm com
    as chevrons da *blast pad* piscando; 50 ppm depois da correção (limite sugerido: 200).

## Clima: um estado para a física e o visual

O menu (ou um preset, ou um METAR) descreve o tempo com um `WeatherScenario`. `WeatherScenarioMapper` o
transforma em **um** `WeatherSnapshot`, que a aeronave usa a cada passo e o renderizador desenha a cada
quadro. Física e visual não têm como divergir.

- **Coluna atmosférica:** T e T_d da estação, ISA±ΔT acima, QNH. A coluna fica saturada dentro de cada
  camada de nuvem e mais seca entre elas. Na altitude de cruzeiro vale a umidade sobre gelo do cenário.
  Densidade, *density altitude*, TAS e empuxo respondem a ISA, QNH e umidade (`WeatherPhysicsTests`).
- **Umidade como causa comum:**
  - a base de Cu sai do LCL (Bolton; ≈ 125 m/°C);
  - a névoa seca cresce com a umidade (Hänel, f(RH) = (1 − RH)^−0,6);
  - no tempo do usuário, *spread* ≤ 2 °C com vento ≤ 5 kt gera névoa úmida ou nevoeiro.
- **Visibilidade particionada:** a visibilidade reportada fixa a extinção total (MOR, 3,0/σ).
  - Nevoeiro (ou o RVR, por Allard) e precipitação ficam com a sua parte; o resto é névoa seca.
  - O céu (`SkyLighting.VisibilityM`, Koschmieder) recebe a visibilidade da névoa seca.
  - O RVR das luzes de pista confere com o reportado: a física e o teste usam o mesmo σ.
- **Nuvens, turbulência e pista:**
  - camadas de nuvem com *slot* estável no mapa de clima e cobertura contínua (para transições);
  - turbulência convectiva dentro e abaixo de Cu, TCu e Cb, somada ao Dryden;
  - chuva e neve geram o RWYCC (RCAM), que chega ao atrito dos pneus.
- **Transições:** `WeatherDirector` reconstrói o snapshot 4 vezes por segundo durante uma
  `WeatherTransition`, em tempo de simulação.
  - Camadas do mesmo gênero se transformam; as demais aparecem ou somem pela cobertura.
  - A visibilidade interpola em escala log; o vento, como vetor.
  - Em voo a transição dura 30 s.
- **Tempo real (METAR):** `AviationWeatherSource` busca os dados de aviationweather.gov, que são de domínio
  público:
  - JSON `ids=` para o aeródromo; para a área, o arquivo *bulk* `metars.cache.csv.gz` (ou `bbox=`);
  - TAF, e ventos em altitude da previsão por níveis de pressão do Open-Meteo (CC BY 4.0), ou climatologia
    sem ela;
  - o `rawOb` é decodificado pelo nosso parser (`MetarParser`); os campos JSON só cobrem lacunas;
  - cache em disco, no máximo uma requisição por URL por minuto, `User-Agent` descritivo;
  - sem rede, usa o último cache ou o cenário do menu;
  - as estações próximas são interpoladas (IDW) na posição da aeronave a cada 2 min;
  - o menu mostra o METAR aplicado.

**Renderização** (`Graphics/Atmosphere`, `Graphics/Particles`; ver `FrameRenderer`):

1. **Meio atmosférico** (`AtmosphereRenderer`, `Atmosphere.fx`), depois das nuvens:
   - *ray march* a ¼ da resolução, com 8 amostras (16 com raios crepusculares ou colunas de chuva), até a
     profundidade da cena opaca; cada amostra é vista através da função de transmitância das nuvens
     (`CloudTransmittance.hlsli`): o meio atrás de uma nuvem some na proporção da opacidade dela, o da frente a vela.
     A profundidade TAA das nuvens só entra na profundidade linear depois (`IVolumetricRenderer.MergeDepth`): o meio
     integrado até ela tinha um degrau onde a nuvem cruzava opacidade ½ (manchas claras de borda dura e 270 ppm de
     piscar no céu da prévia com TAA, 36 ppm depois);
   - borra bilateral 5×5;
   - composição em resolução cheia, que recalcula T por pixel em forma fechada (silhuetas nítidas no
     nevoeiro). Pixels de borda sem amostra compatível marcham ali mesmo.
   - O meio inclui:
     - nevoeiro com topo exponencial e manchas;
     - precipitação abaixo da base;
     - colunas de chuva sob Cb e TCu, pelo mapa de clima;
     - o feixe dos 4 faróis mais fortes;
     - a luz do sol que a névoa seca perde nas sombras das nuvens (raios crepusculares, relativos à
       sombra na câmera que `ApplyAtmosphere` já aplica).
   - Dentro do nevoeiro, o sol direto das superfícies é atenuado e a luz espalhada vira radiância difusa.
2. **Luz debaixo das nuvens:** um modelo só, o transporte em colunas (pesquisa 14 N1 §3.2,
   `Environment/Weather/CloudColumnTransport`, `Graphics/Clouds/CloudColumn`): lâminas de dois fluxos δ-Eddington
   ligadas pelo método de adição entre as camadas e o chão. A coluna da câmera dá o ambiente da cena (`SkyAmbient`,
   `GroundAmbient`, a difusa do fotômetro); um mapa de colunas em volta da câmera põe as camadas na frente do céu limpo
   e do chão no ambiente do IBL (base vista de baixo com F↓/π da parte nublada, topo de cima com F↑/π), e o SH difuso é
   o gêmeo do mesmo modelo na CPU. Com o sol rasante sobre um deck espesso a base fica cinza (a luz chega difusa pela
   vertical, Bohren 1987), não laranja.
3. **Sobreposições depois do TAA** (`ISceneOverlay`):
   - chuva e neve: caixa ancorada no mundo, rastros pela velocidade relativa, gotas que brilham no feixe
     dos faróis;
   - chuva no para-brisa, na vista do cockpit;
   - trilhas de condensação: critério de Schmidt–Appleman; persistentes com RH_gelo ≥ 100 %; gelo por metro
     de trilha conforme o CoCiP;
   - fumaça de pneu no *spin-up* e fumaça da partida dos motores.
4. **Nuvens:** os gêneros Cs (véu com halo de 22°) e Cc (células) existem na folha de gelo; TCu é volumétrico.
   A neve acumulada no terreno do globo vem de `WeatherSnowCover`.

Custos medidos com `--gpu-timing` (GTX 1050 Ti, 1600×900; GPU compartilhada, mínimo de 3 execuções):

| Cena | Meio atmosférico | dos quais o *march* | Partículas |
|---|---|---|---|
| Chuva forte, faróis | 1,08 ms | 0,49 ms | 0,17 ms |
| Raios crepusculares | 1,0 ms | — | — |
| Nevoeiro denso | 1,7 ms | 1,1 ms | — |
| Neve | 1,74 ms | 1,15 ms | 0,07 ms |
| Colunas de Cb | 1,81 ms | 1,19 ms | — |
| Para-brisa (cockpit) | — | — | 0,33 ms |

Meta: ≤ 1,5 ms para a luz volumétrica e ≤ 1 ms para a precipitação. A precipitação cabe; o meio passa da
meta nas cenas densas. Por isso o *march* roda a ¼ da resolução, com poucas amostras, limitado à
profundidade óptica 7.

## Asa flexível (aeroelasticidade)

Ver [AEROELASTICITY.md](AEROELASTICITY.md).

## Menus, configurações e entrada

O simulador abre na **tela de configuração do voo** (aeronave e carga, aeroporto e posição de partida,
data/hora/estação, clima) sobre a cena 3D ao vivo, com a aeronave escolhida em órbita lenta no aeroporto
escolhido. **Esc** em voo abre o menu de pausa: retomar, hora e clima ao vivo (o sol anda em 1,6 s, o clima
se mistura em 6 s), reposicionar, trocar de aeronave, configurações, voltar à configuração do voo, sair. As
opções de linha de comando continuam para automação (`--fly`, capturas, `--ui-screenshot <tela>`).

- **Estados** (`WingSimGame`): Setup → Loading → Flying ⇄ Paused. A carga (pacote, compilação dos scripts,
  modelo, clima, posicionamento/trim) roda numa thread; os uploads de GPU vão em blocos para o thread principal
  (`MainThreadWork`, 6–12 ms por quadro) e a janela continua desenhando. Troca de aeronave em voo medida:
  maior quadro durante a carga 121 ms (`--ui-screenshot change-aircraft`).
- **Contrato com os menus** (`Game/Menus/ISimulatorShell`): os menus editam `FlightSetup` e `UserSettings` e
  pedem ações; o jogo as executa entre quadros. Aeroportos vêm de `IAirportCatalog` (`World/Airports`;
  hoje `SyntheticAirportCatalog`, a W3 implementa o OurAirports) e o mundo de `GameWorld` (W1). Clima real
  passa por `IRealWeatherSource` (frente de clima).
- **Clima**: um único `WeatherScenario` (`Environment/Weather`), serializável, com presets em `data/weather`;
  `Apply` monta a coluna atmosférica ancorada no QNH, o vento (METAR + ventos em altitude), a turbulência e a
  pista (RCAM); `BuildClouds` gera as camadas em m MSL; a visibilidade alimenta `SkyLighting.VisibilityM`.
- **Configurações** (`Engine/Settings/UserSettings`): `settings.json` na pasta do usuário
  (`~/.config/WingSim`, `%APPDATA%\WingSim`, `~/Library/Application Support/WingSim`): gráficos, controles,
  unidades, interface e o último voo. **Entrada** (`Engine/Input/Bindings`): cada comando é uma `InputAction`
  com teclas (modificadores exatos) e botões; eixos com deadzone, expo, sensibilidade e inversão. Os padrões
  são as teclas de sempre (teste `InputBindingsTests`).

**UI** (`Engine/UI`): imediata (sem objetos de widget), desenhada por um único shader (`Ui.fx`): retângulos
arredondados por SDF (preenchimento, borda, sombra suave, gradiente), texto e ícones por campo de distância
(Inter regular/semibold/bold e Material Icons, um canal do atlas RGBA cada, gerados em execução pelo
stb_truetype e guardados em cache), imagens de um atlas próprio e painéis de vidro fosco sobre a cena borrada
(dual Kawase, ½ → ⅛). O recorte é por vértice, então um menu inteiro sai em 1–2 draw calls. Navegação por
mouse, teclado (setas espaciais, Tab, Enter, Esc, Ctrl+Tab) e gamepad (D-pad/analógico, A/B, LB/RB). Escala
pelo tamanho da tela (900 unidades de altura) vezes a escala do usuário: o texto continua nítido em
qualquer resolução. Custo medido (Release, GTX 1050 Ti, 1600×900): 0,08–0,44 ms de CPU por quadro na
mediana, conforme a tela, e **zero bytes alocados por quadro** em regime.

Avaliação feita antes da escolha (mesma tela de teste: 20 rótulos, 5 botões, lista de 50 itens, slider,
600 quadros): Myra 1.6.7, 2,3 KB alocados por quadro e 0,33 ms; Gum.MonoGame 2026.10.1, 66 B por quadro e
0,75 ms; ambos com fontes em bitmap por tamanho. A UI própria atende o "zero alocação" e o texto nítido
em qualquer escala, e tem o visual sob controle.

## Pipeline de assets

```
assets/aircraft/<id>/source/*.blend   arte original (não vai para o jogo)
tools/blender/<id>/build.sh           pipeline por scripts (limpeza → peças → rig → glb), reproduzível
data/aircraft/<id>/model.glb          malha final: nós nomeados, armature com skin
data/aircraft/<id>/aircraft.json      definição física (geometria aero, massa, motores, trem, estrutura)
```

O runtime carrega `.glb` diretamente (SharpGLTF), sem passar pelo MGCB. Assim, nós nomeados, skins e
hot-reload continuam funcionando. Os shaders (`.fx`) e as fontes continuam no MGCB.
