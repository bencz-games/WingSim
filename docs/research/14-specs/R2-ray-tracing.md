# R2 — Ray tracing: em software na GPU (compute) hoje, em hardware (RTX) depois, o mesmo código de efeitos

Pedido do dono em 2026-10-15. O plano anterior está em
[pesquisa 11, "Ray tracing"](../11-msfs-visual-parity.md#ray-tracing-planejado-para-depois-da-migração-vulkan): só
plano, sem código.

Esta frente faz duas coisas:
- dá ao WingSim um traçador de raios que roda na GTX 1050 Ti do dono, sem núcleos RT;
- prepara o mesmo código para rodar no hardware de RT quando houver uma placa RTX, RDNA2+ ou Arc, com **mais efeitos e
  mais raios**, não só os mesmos efeitos mais rápidos.

Como toda frente visual, segue a régua do `CLAUDE.md`: fotométrico, estável no tempo, medido contra uma referência,
60 fps no preset High da 1050 Ti a 1600×900.

Ordem: começa depois da auditoria da migração Vulkan (frente R-FIX, fase A). Não se constrói em cima de convenções de
profundidade que ainda estão sendo conferidas.

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Uma camada de consulta de raio com dois *back-ends***: `TraceRay` em HLSL tem uma implementação em software (percurso de BVH nosso, em compute ou pixel shader) e uma em hardware (`RayQuery` do SM 6.5, `VK_KHR_ray_query`). Os efeitos são escritos uma vez sobre essa camada | O dono não quer refazer os efeitos quando trocar de placa. É o modelo do Lumen (UE5), com rastreamento "software" por campos de distância e "hardware" por RT, e do Frostbite |
| 2 | **Níveis de qualidade por *back-end***: o software faz poucos efeitos, com poucos raios e muito filtro (sombras e AO perto do avião). O hardware faz todos os efeitos, com mais raios e menos filtro (reflexos, GI de vários ricochetes, todas as luzes com sombra, vidro e um modo de referência *path traced*) | Pergunta do dono: com RTX a qualidade sobe. Sobe porque a GPU faz o trabalho todo, não só o mesmo trabalho mais rápido (§4) |
| 3 | **Sempre com o caminho rasterizado como reserva**: CSM, IBL e GTAO continuam existindo. Desligar o RT dá a imagem de hoje | Portabilidade (Apple Silicon, placas fracas). Cada efeito de RT tem que ser medido melhor que o raster contra a referência (§6), senão não entra |
| 4 | **O fork do MonoGame (`monogame/`, antes `native/mgruntime`) ganha compute shaders, buffers estruturados, imagens de escrita (UAV) e, no caminho de hardware, estruturas de aceleração.** Cada extensão tem um documento de *issue* em `monogame/issues/` | O sistema de efeitos do MonoGame só tem `vs_6_0`/`ps_6_0`, sem compute, UAV ou buffers estruturados (pesquisa 12 §2). O protótipo da migração já rodou um compute shader no `VkDevice` do MonoGame (pesquisa 12 §4). O dono autorizou estender o fork |
| 5 | **BVH próprio, em dois níveis**: um BLAS por malha (partes do avião, cabine, prédios por tipo, objetos do aeroporto) e um TLAS de instâncias por quadro. Construído na CPU com SAH em *bins*. *Refit* na GPU para o que deforma: a asa flexível, as superfícies móveis e o trem | A asa do WingSim flexiona por ossos (`docs/AEROELASTICITY.md`). Um BVH estático não serve, e reconstruir por quadro é caro. O *refit* é o que os motores fazem para *skinning* |
| 6 | **Terreno por *heightfield*, não por triângulos**: raios contra o terreno marcham na altura do bloco (*min-max mip*, "maximum mipmaps" de Tevs et al. 2008). Triângulos só perto do avião | O terreno inteiro em BLAS de triângulos não cabe na memória da 1050 Ti, e o *heightfield* é exato para o que ele é |
| 7 | **Formato de BVH compacto e largo**: BVH de 4 a 8 filhos com caixas quantizadas, como o CWBVH de Ylitie, Karras & Laine (HPG 2017), percorrido com pilha curta em registradores | Na GPU sem RT o percurso é limitado por memória. O nó comprimido é o que mais rende |
| 8 | **Filtragem espaço-temporal própria**: acúmulo temporal com reprojeção e rejeição por variância (SVGF, Schied et al. 2017), seguido de filtro espacial guiado por normal e profundidade. Validação com o `--check-flicker`/`--check-ghosts` | Com 0,25–1 raio por pixel o ruído é grande. Sem filtro bom não se cumpre a régua de estabilidade |
| 9 | **Amostragem de luzes por reservatório (ReSTIR DI, Bitterli et al. 2020) no caminho de RT**: toda luz do avião e do aeroporto concorre, e a sombra sai do próprio raio | Resolve na raiz o problema de "só 12 luzes por quadro" do relato do dono (a R-FIX trata o raster com *culling* por *cluster*) |
| 10 | **Referência *path traced***: um modo que acumula milhares de amostras por pixel com câmera parada, no caminho de hardware ou no lavapipe (CPU), mais um traçador de referência em C# nos testes | O aceite de cada efeito é o erro contra essa referência, não "parece bom" |

## 1. O que existe hoje

| Item | Estado | Fonte |
|---|---|---|
| Compute, UAV e buffers estruturados | ausentes do sistema de efeitos; um compute shader já rodou no protótipo, fora dele | pesquisa 12 §2 e §4 |
| DXC | 1.9 no `dotnet-mgcb` 3.8.6. Compila SPIR-V com `RayQuery` (`SPV_KHR_ray_query`); o perfil está fixo em `vs_6_0`/`ps_6_0` no processador de efeitos | pesquisa 12 §3 |
| RT em hardware na máquina do dono | **não**: a GTX 1050 Ti (driver 580) não expõe `VK_KHR_acceleration_structure` nem `ray_query` | pesquisa 11 (verificado em 2026-10-13) |
| RT por software em Vulkan | o lavapipe (Mesa 26.2.4) expõe as três extensões. Roda o quadro inteiro na CPU, a poucos fps: só para desenvolver o caminho de hardware | pesquisa 11 |
| Sombras, AO e reflexos hoje | CSM do sol com PCSS, sombra focal do avião, mapas de sombra de 2 luzes locais, GTAO, IBL em atlas; orçamento de 12 luzes locais | CODEMAP, "Night lighting" |
| Defeitos que o RT resolve na raiz | ondas de sombra no painel; luzes descartadas pelo orçamento; borda dos mapas de sombra das lâmpadas; contato do trem e do avião com o chão | relatos do dono de 2026-10-15 (R-FIX) |

## 2. Arquitetura

```
src/WingSim.Engine/Graphics/RayTracing/
  RayTracingDevice.cs      detecção: Off | Software | Hardware (VkPhysicalDeviceType, extensões), nome do dispositivo
  Bvh/BvhBuilder.cs        SAH em bins (CPU, Span/SoA, zero alocação no quadro), BLAS por malha
  Bvh/BvhCompressor.cs     nós largos quantizados (CWBVH)
  Bvh/BvhRefit.cs          refit na GPU (compute) das malhas que deformam: asa, superfícies, trem
  SceneAccel.cs            TLAS de instâncias por quadro (avião, cabine, prédios, objetos do pátio); heightfields do terreno
  Effects/                 SunShadows, AmbientOcclusion, LocalLightsRestir, Reflections, DiffuseGi, GlassTransport
  Denoise/                 acúmulo temporal + filtro espacial (SVGF)
  Reference/PathTracer     modo de referência (acumulação com câmera parada)
src/WingSim.Shaders/RayTracing/
  Trace.hlsli              a interface TraceRay(origem, direção, tMin, tMax, máscara) → acerto (t, instância, primitiva, baricêntricas)
  TraceSoftware.hlsli      percurso do CWBVH + heightfield
  TraceHardware.hlsli      RayQuery (SM 6.5): compilado só no perfil de hardware
monogame/issues/           NNN-compute-and-uav.md, NNN-structured-buffers.md, NNN-acceleration-structures.md, NNN-shader-model-6.5.md
```

O `WingSim.Engine` é o único dono do RT. Nada abaixo dele referencia MonoGame (`ArchitectureTests`). A geometria vem
dos `ModelData` e das partes que o render já tem: o BVH é construído na carga do avião, junto com o modelo, e entra no
`LoadProfile` da P1.

## 3. Extensões do fork (fase R2.0)

**O fork passa a ter também a metade C# do MonoGame.**
- Hoje só a metade nativa é nossa: `native/mgruntime`, em C++ (Vulkan, SDL, FAudio). O `MonoGame.Framework` (C#) e o
  processador de efeitos do MGCB vêm dos pacotes NuGet 3.8.6.
- O que o WingSim já pôs no runtime chega ao C# por fora:
  - `AsyncFrameCapture` e `GpuTimestamps` pegam o ponteiro interno `GraphicsDevice.Handle` por reflexão;
  - e chamam as exportações `MGG_FrameCapture_*` e `MGG_TimestampPool_*` por `NativeLibrary`.
- Isso aguenta duas funções. Não aguenta compute, UAV e buffers estruturados, que precisam de tipos e de técnicas novas
  no sistema de efeitos do C# e de perfis novos no MGCB.

Estrutura proposta, feita no começo da R2.0:

```
monogame/                    fork do MonoGame v3.8.6 (MS-PL): o FONTE versionado no git do WingSim (sem submódulo nem NuGet), compilado daqui; binários nunca
  runtime/                   o atual native/mgruntime (C++), movido; build.sh, CI e patch como hoje
  framework/                 MonoGame.Framework (C#), só a plataforma Native; referência de projeto no lugar do NuGet
  pipeline/                  o processador de efeitos do MGCB (perfis cs_6_0, *_6_5)
  issues/                    um documento por mudança (sintoma, causa, correção, teste), para as três partes
```

O que muda para o código do WingSim:
- as facilidades **genéricas** de GPU viram API pública do fork:
  - captura assíncrona de quadros apresentados (`GraphicsDevice.BeginFrameCapture`/`TryPopFrame`);
  - *timestamps*;
  - compute, UAV e buffers estruturados;
  - estruturas de aceleração;
  - e acaba a reflexão em `GraphicsDevice.Handle`;
- o que é **do WingSim** fica no WingSim: a checagem de *glitches* que usa a captura, o perfilador por seção, os
  efeitos de RT.

O fonte do MonoGame fica **versionado no repositório do WingSim**, como o `native/mgruntime` já está: sem submódulo git, sem pacote NuGet do framework, e com as dependências de terceiros fixadas por commit em `externals.txt`. O que não entra no git são os binários compilados (regra do dono). A versão do upstream fica fixada (v3.8.6). Uma atualização de versão é uma mudança deliberada, com a paridade
(`tools/parity`) antes e depois. O MonoGame não aceita contribuições escritas com IA, então as notas em `upstream/`
continuam sendo material para o dono abrir *issues* se quiser.


| Extensão | O que entra | Documento |
|---|---|---|
| Compute | pipelines de compute, `Dispatch`/`DispatchIndirect`, barreiras compute→gráfico e gráfico→compute no command buffer do quadro | `issues/NNN-compute-and-uav.md` |
| UAV | imagens de armazenamento (`RWTexture2D`), com formatos e *layouts* | idem |
| Buffers estruturados | `StructuredBuffer`/`RWStructuredBuffer`/`ByteAddressBuffer`, envio assíncrono (o anel de *staging* que já existe) | `issues/NNN-structured-buffers.md` |
| Perfis de shader | `cs_6_0` (software); `cs_6_5`/`ps_6_5` com `RayQuery` e as opções do DXC (`-fspv-target-env=vulkan1.2`, `SPV_KHR_ray_query`) | `issues/NNN-shader-model-6.5.md` |
| Estruturas de aceleração (hardware) | `VK_KHR_acceleration_structure` + `buffer_device_address`: BLAS/TLAS, *build*, *refit* (`MODE_UPDATE`), compactação, *scratch*; ligação do TLAS no descritor | `issues/NNN-acceleration-structures.md` |
| Processador de efeitos (MGCB) | técnicas de compute e perfis acima, com a licença do pipeline de conteúdo respeitada (MS-PL) | `issues/NNN-mgcb-profiles.md` |

Cada extensão ganha um teste no `tests/` ou um executável de verificação (`monogame/runtime/repro/`) e o *build* do CI
(`.github/workflows/mgruntime.yml`). Nenhum binário entra no git (regra do dono).

## 4. Níveis de qualidade: o que cada GPU faz

Orçamento no preset High: 60 fps = 16,7 ms. O RT tem no máximo **3 ms** na 1050 Ti. Estimativa de capacidade
(a medir na R2.2):
- percurso em software de raios coerentes contra um BVH de ~1 M triângulos fica na ordem de 100–300 Mraios/s numa
  GPU de 2 TFLOPS como a 1050 Ti;
- isso dá ≈ 0,5 M raios por quadro, ou ~1 raio por pixel em resolução de 1/4 a 1600×900.

| Efeito | Off (raster de hoje) | **Software** (GTX 1050 Ti, compute) | **Hardware** (RTX 3060 para cima) | **Hardware Ultra / referência** |
|---|---|---|---|---|
| Sombra do sol | CSM + PCSS | avião e cabine: 1 raio/px a ¼ de resolução, penumbra do disco solar (0,53°) exata; CSM no resto | toda a cena até ~2 km, 1 raio/px em resolução cheia | vários raios/px, sem filtro espacial |
| Oclusão de ambiente | GTAO (espaço de tela) | cabine e avião: raios curtos (≤ 1 m), ¼ res | cena inteira, ½–1 res | — (dentro da GI) |
| Luzes locais | 12 por quadro (R-FIX: *cluster*), 2 com mapa de sombra | ReSTIR DI só para as luzes do avião, sombras por raio, ¼ res | ReSTIR DI para todas as luzes do aeroporto e da cidade, sombras por raio, resolução cheia | todas, sem limite |
| Reflexos | IBL + SSR | — | pele do avião, vidro, pista molhada, água: 1 raio/px, rugosidade até ~0,3 | até rugosidade 1, vários ricochetes |
| GI difusa | IBL em atlas + *probes* | — | 1 ricochete (ReSTIR GI ou *probes* DDGI atualizados por raio) | vários ricochetes |
| Vidro (para-brisa, janelas) | Fresnel + IBL | — | reflexo e transmissão por raio (a cabine no vidro de fora, o céu no para-brisa de dentro) | — |
| Sombra das nuvens no avião e na cabine | mapa de sombra de nuvens | — | raio no volume de nuvens (marcha curta) | — |
| Referência *path traced* | — | — | modo de acumulação (câmera parada) | o mesmo, milhares de amostras/px |

Resposta à pergunta do dono: **sim, com uma placa RTX a qualidade sobe**. A camada do §2 não muda, mas o nível
"Hardware" liga efeitos que o software não comporta (reflexos, GI, vidro, todas as luzes do aeroporto com sombra) e
usa mais raios por pixel, com menos filtro e menos borrão no tempo. O ganho depende da placa:
- uma RTX 3060 roda o nível Hardware a 60 fps a 1600×900 (meta a medir quando houver a placa);
- uma 4080/4090 roda o Ultra;
- o modo de referência é para validar e para *screenshots*, não para voar.

Configuração (Settings → Graphics → "Ray tracing"): **Off / Auto / Software / Hardware / Ultra**.
- A linha mostra o resultado da detecção e o nome do dispositivo.
- *Auto* escolhe Hardware quando as extensões existem, senão Software se o orçamento couber, senão Off.
- O lavapipe (dispositivo do tipo `CPU`) aparece como "software na CPU (só desenvolvimento)" e nunca é escolhido pelo
  *Auto*.

## 5. Fases

| Fase | Entrega | Aceite |
|---|---|---|
| R2.0 | extensões do fork do §3 (compute, UAV, buffers estruturados, perfis), cada uma com *issue*, teste e CI | um compute shader do WingSim escreve numa imagem que o quadro amostra; um buffer estruturado de 64 MB sobe sem travar o quadro; Windows e Linux no CI |
| R2.1 | BVH (SAH, compressão CWBVH, *refit* na GPU), TLAS por quadro, *heightfield* do terreno; traçador de referência em C# nos testes | testes: acertos iguais ao traçador de referência em 10⁶ raios aleatórios (avião flexionado, cabine, terreno); *refit* da asa flexionada sem raios perdidos; construção do BVH do A320 medida no `LoadProfile` |
| R2.2 | percurso em software + **sombra do sol e AO da cabine e do avião** + filtro | erro contra a referência *path traced* menor que o do CSM/GTAO (RMSE e largura da penumbra contra a analítica do disco solar); `--check-flicker`/`--check-ghosts` dentro dos limites; ≤ 3 ms na 1050 Ti; as ondas do painel (relato do dono) somem por construção |
| R2.3 | ReSTIR DI das luzes do avião com sombra por raio | a deriva iluminada pelo logotipo fica constante em órbita e nos *flashes* (o mesmo critério da R-FIX item 2); custo medido |
| R2.4 | *back-end* de hardware (`RayQuery`, BLAS/TLAS), validado no lavapipe | as mesmas imagens do software (diferença dentro do ruído) com o mesmo código de efeito; camadas de validação do Vulkan sem erro |
| R2.5 | efeitos do nível Hardware (reflexos, GI, vidro, todas as luzes, nuvens) e o modo de referência | medidos em uma placa RTX real quando houver; até lá, corretos no lavapipe contra a referência |

Extensões do fork que a R2.0 deixou de fora porque nenhum efeito as usa ainda (revisão de 2026-10-16). Cada uma entra
na fase cujo efeito precisar dela, com *issue* em `monogame/issues` e teste:
- escrita RW em *pixel* e *vertex shader* (`fragmentStoresAndAtomics`/`vertexPipelineStoresAndAtomics`; OIT, *splatting*);
- a mesma textura amostrada e escrita no mesmo *dispatch* (hoje a imagem fica em `GENERAL` e o descritor amostrado espera
  `SHADER_READ_ONLY`, então são dois passes alternados);
- `RWTexture3D`, *arrays*, `RWBuffer` tipado e contadores de UAV (volumes de nuvem em compute);
- macOS por MoltenVK: o job do CI está desligado desde 2026-10-14 por decisão do dono; o compute em MoltenVK não foi
  testado.

Os defeitos que a R2.0 deixou abertos (fila de transferência, tempo de GPU das cenas de *dump*, gramática TPG, CI do
Windows) estão na [FECHA](FECHA-defeitos-das-frentes-concluidas.md) §6.

## 6. Validação

- **Referência:** o modo *path traced* acumula até a variância cair abaixo de 0,5 % por pixel, no hardware ou no
  lavapipe (lento, mas exato). Cada efeito de tempo real é comparado com ele por RMSE e por métricas próprias:
  - largura de penumbra contra a analítica do disco solar;
  - AO em quinas conhecidas da cabine;
  - luminância refletida da pista molhada contra Fresnel e a rugosidade do material.
- **Estabilidade:** `--check-flicker`, `--check-ghosts` e as variantes com nuvem e névoa da R-FIX, com câmera
  parada e em movimento.
- **Desempenho:** `--gpu-timing` por efeito, nos cenários de paridade (cabine sobre a cidade, pátio à noite,
  aproximação com chuva). Orçamento do §4.
- **Portabilidade:** com RT em Off a imagem é idêntica à de hoje (paridade bit a bit dos cenários).

## 7. Riscos

| Risco | Mitigação |
|---|---|
| O percurso em software não cabe em 3 ms na 1050 Ti | medir na R2.2 antes de expandir; reduzir a ¼ de resolução com filtro; limitar o RT ao avião e à cabine (o que o piloto vê de perto) |
| Barreiras e sincronização no fork (compute no meio do quadro) | `--check-glitches` e as camadas de validação em toda corrida da R2.0; um *issue* por mudança |
| Memória do BVH na placa de 4 GB | BVH comprimido; terreno por *heightfield*; prédios por tipo instanciado |
| macOS (MoltenVK sem RT em hardware) | nível Software ou Off; o raster continua lá |

## 8. Referências

- Ylitie, Karras, Laine, "Efficient Incoherent Ray Traversal on GPUs Through Compressed Wide BVHs", HPG 2017.
- Wald et al., "On fast Construction of SAH-based Bounding Volume Hierarchies", RT 2007 (SAH em *bins*).
- Schied et al., "Spatiotemporal Variance-Guided Filtering", HPG 2017 (SVGF).
- Bitterli et al., "Spatiotemporal reservoir resampling for real-time ray tracing with dynamic direct lighting",
  SIGGRAPH 2020 (ReSTIR DI). Ouyang et al., "ReSTIR GI", HPG 2021.
- Majercik et al., "Dynamic Diffuse Global Illumination with Ray-Traced Irradiance Fields", JCGT 2019 (DDGI).
- Tevs, Ihrke, Seidel, "Maximum Mipmaps for Fast, Accurate, and Scalable Dynamic Height Field Rendering", I3D 2008.
- Epic Games, documentação do Lumen (rastreamento em software por campos de distância e em hardware).
- Khronos, `VK_KHR_acceleration_structure`, `VK_KHR_ray_query`; Microsoft DXR 1.1 (`RayQuery`, SM 6.5).
- A. Mihut (NVIDIA), "Vulkan Ray Tracing Best Practices for Hybrid Rendering", Khronos blog, 2020 (*Wolfenstein: Youngblood*, GDC 2020): pipeline inteiro criado na inicialização (sem travadas de compilação); BLAS dinâmico com *skinning* em compute escrevendo posições num buffer à parte; atualização × reconstrução (mudar primitivas ativas exige reconstruir); agrupar geometrias por BLAS (−60 % de BLAS); corte de instâncias no TLAS pelo tamanho angular; posições estáticas em SNORM16; Tmax curto em superfícies rugosas. Para a asa flexível (ossos) e as superfícies de comando, o BLAS do avião é dinâmico.
- Zydak, *Vulkan-Path-Tracer* (MIT, `references/Vulkan-Path-Tracer`): *path tracer* offline em Vulkan RT com BSDF de energia conservada (compensação de espalhamento múltiplo de microfacetas), NEE+MIS para mapa de ambiente, atmosfera e emissores, volumes OpenVDB com HG/Draine/Mie aproximado, atmosfera de Hillaire. Referência de algoritmo para o modo *path traced* (§0 item 10); exige `VK_KHR_ray_tracing_pipeline` (RTX 2000+/RX 6000+), não roda na GTX 1050 Ti.
