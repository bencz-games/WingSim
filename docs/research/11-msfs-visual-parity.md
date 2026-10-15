# Paridade visual com o MSFS — estado e prioridades (2026-10-13)

Lista de recursos de renderização no nível do MSFS 2020/2024, sugerida pelo dono, comparada com o que o WingSim tem
hoje. Legenda: ✅ feito e medido · 🟡 parcial · 🔴 faltando · ▶ em andamento.

Restrição estrutural: o backend MonoGame 3.8 DesktopGL compila HLSL para GLSL via MojoShader no nível ps_3_0. Isso
significa 224 registradores de constantes por shader, sem compute shaders, sem draw indirect, sem texture arrays nem
bindless. Isso limita diretamente os itens de GPU-driven rendering (§11) e o tamanho dos shaders (já há várias
variantes só para caber). Ver a proposta de estudo do backend no fim.

## 1. Terreno e globo
| Recurso | Estado | Onde / observação |
|---|---|---|
| DEM de alta resolução, LOD contínuo sem pops | ✅ | Copernicus GLO-30/90 + ETOPO, CDLOD com morph (`World/Terrain`, `Engine/Graphics/Terrain`) |
| Streaming de tiles com cache | ✅ | `TerrainTileCache`, `TerrainMeshCache` (livelock corrigido, teste de assentamento) |
| Detalhe procedural perto do solo (pedras, cascalho, grama 3D) | 🔴 | só texturas de detalhe (fotos CC0); sem microgeometria |
| Fotogrametria / TIN | 🔴 | substituída por prédios OSM 3D; sem malhas fotogramétricas abertas |
| Imagem de satélite + blending | 🟡 | Sentinel-2 10 m só em regiões geradas; Blue Marble 500 m no globo |
| Classificação de material | ✅ | ESA WorldCover 10 m → classe por pixel |
| Estradas, rios, lagos | 🟡 | água OSM/WorldCover ✅; estradas só como luz noturna, sem geometria de dia 🔴 |
| Estações e neve | 🟡 | neve no terreno ✅; vegetação sazonal 🔴 |

## 2. Atmosfera e céu
| Recurso | Estado | Observação |
|---|---|---|
| Rayleigh + Mie, espalhamento múltiplo, fotométrico | ✅ | tabelas de céu (`SkyLighting`), unidades lux/cd·m⁻² |
| Ozônio | 🟡 | entra no modelo da CPU que gera as tabelas (`Environment/Celestial/AtmosphericScattering.cs:77-78, 231, 340`: tenda centrada em 25 km); falta conferir a coluna de ~300 DU (14-specs/E5 §3.1) |
| Perspectiva aérea, névoa por umidade | ✅ | Koschmieder, crescimento higroscópico de Hänel |
| Raios crepusculares | ✅ | `AtmosphereRenderer` |
| Céu noturno, Via Láctea, poluição luminosa | ✅ | skyglow por VIIRS (`SkyglowModel`) |
| Auroras | 🔴 | pedido do dono (2026-10-14). Modelo físico:
- emissão de OI 557,7 nm (verde, 100–150 km), OI 630,0 nm (vermelho, > 200 km) e N₂⁺ 427,8 nm (base violeta);
- oval auroral em coordenadas geomagnéticas (o WMM2025 já existe), com intensidade pelo Kp;
- dados reais e grátis: NOAA SWPC, Kp e previsão OVATION, domínio público;
- cortinas volumétricas alinhadas às linhas de campo;
- fotometria em rayleighs → cd/m² (classes IBC I–IV ≈ 1–1 000 kR);
- a mesma atividade degrada o GNSS (pesquisa 13 §29.14);
- aceite contra fotos calibradas e o brilho de catálogo das classes IBC;
- especificação: [14-specs/E5](14-specs/E5-aurora-e-ceu-em-altitude.md). |
| Céu escurecendo com a altitude | 🟡 | modelo físico existe (atmosfera de 100 km, Rayleigh/Mie/ozônio). Topo da imagem medido em 2026-10-14: sRGB 26/52/89 a 35 000 ft, 11/27/51 a 65 000 ft. Falta validar a luminância e a cor do zênite × altitude contra uma referência medida (fotos calibradas de balão estratosférico/U-2) e cobrir 30–100 km. Especificação: [14-specs/E5](14-specs/E5-aurora-e-ceu-em-altitude.md) §3 (densidade de Rayleigh do US-1976 no lugar da exponencial de 8 km, validação contra o libRadtran) |

## 3. Nuvens volumétricas
| Recurso | Estado | Observação |
|---|---|---|
| Ray-march volumétrico, gêneros (Cu, St, Ci, Cb…) | ✅ / ▶ | **o visual ainda não convence** (forma em couve-flor, contraste, base escura) — frente de render |
| Muitas camadas com parâmetros | 🟡 | camadas do `WeatherScenario`; validar 32+ como no MSFS |
| Auto-sombra, sombra no solo | ✅ | |
| Formação/dissipação dinâmica, updrafts | 🔴 | campo advectado; física de turbulência por nuvem já existe |
| Iluminação diferencial no crepúsculo | ✅ | |
| Contrails | 🟡 | partículas (Schmidt–Appleman validado); não volumétricos |
| Vórtices de ponta de asa | 🔴 | |

## 4. Iluminação e sombras
| Recurso | Estado | Observação |
|---|---|---|
| Fotométrico, HDR, exposição adaptativa | ✅ | ISO 2720, medição noturna |
| CSM + PCSS (sombra com penumbra) | ✅ | + sombras de luzes locais (2 mapas) |
| Iluminação global (GI) | 🔴 | só IBL (SH + GGX) e rebatimento local de pátio; sem SSGI/probes |
| AO de alta qualidade | ✅ | GTAO |
| Brilho da cidade na barriga do avião | ✅ | |

## 5. Materiais
| Recurso | Estado | Observação |
|---|---|---|
| PBR, clear coat | ✅ | |
| Anisotropia, SSS (vegetação) | 🔴 | |
| Molhado, neve, sujeira, desgaste | 🟡 | pista ✅; sujeira/desgaste no avião 🔴 |
| Para-brisa com chuva | 🟡 | gotas no cockpit ✅; condensação/gelo 🔴 |
| **Cockpit 3D** | 🔴 | **não existe** — grande lacuna (também para instrumentos) |

## 6. Água
| Recurso | Estado | Observação |
|---|---|---|
| Ondas espectrais, espuma, costa | ✅ | Cox–Munk, espuma por vento |
| Reflexo nítido (SSR) / refração | 🟡 | reflexo só via IBL; lagos calmos ficam borrados |
| Esteira, spray | 🔴 | |

## 7. Vegetação e ambiente
| Recurso | Estado | Observação |
|---|---|---|
| **Árvores (instâncias/impostores)** | 🔴 | **maior lacuna visual em voo baixo** |
| Grama 3D, arbustos, vento | 🔴 | |
| Biomas | 🟡 | WorldCover dá a classe; sem vegetação 3D |
| Tráfego (carros, navios, aviões IA) | 🔴 | |

## 8. Prédios e infraestrutura
| Recurso | Estado | Observação |
|---|---|---|
| Prédios procedurais com LOD | ✅ | OSM + preenchimento sintético, orçamento de triângulos |
| Aeroportos | ✅ | layout OSM, pátio inferido, mobiliário, luzes ICAO |
| Janelas acesas | ✅ | |
| Estradas com tráfego | 🔴 | |

## 9. Avião
| Recurso | Estado | Observação |
|---|---|---|
| PBR completo, reflexos | ✅ | IBL com nuvens e luzes de aeroporto |
| LODs | 🟡 | |
| Exaustão / distorção de calor, gelo | 🔴 | distorção: [E8](14-specs/E8-optica-atmosferica.md) §3.3 |

## 10. Pós-processamento
| Recurso | Estado | Observação |
|---|---|---|
| TAA + upscaling temporal | ✅ | render scale + TAA; verificações de flicker/ghost |
| Bloom, lens flare | ✅ | |
| Tonemap/grade | ✅ | transformação fotográfica, ΔE medido |
| Motion blur, profundidade de campo | 🔴 | |
| SSR | 🔴 | |

## 11. Desempenho e escala
| Recurso | Estado | Observação |
|---|---|---|
| LOD agressivo, culling por frustum e distância | ✅ | |
| Streaming de assets | ✅ | disco local (`data/world`); sem nuvem |
| GPU-driven, draw indirect, culling na GPU, Hi-Z | 🔴 | **impossível no backend atual** (sem compute) |
| Texturas virtuais / streaming fino | 🔴 | |
| Renderização multithread | 🔴 | proposta E4 do review de arquitetura (simulação em thread própria) |

## 12. Avançado
Ray tracing, ML, CFD: 🔴 fora do backend atual. Câmera fotométrica ✅. Clima real (METAR/TAF) ✅.

## Prioridades propostas
1. **Nuvens com aparência real** (▶ em andamento).
2. **Vegetação 3D:** florestas e árvores por classe WorldCover, com instâncias e impostores, LOD e vento.
3. **Cockpit 3D do 737 com instrumentos** (PFD, ND, EICAS, MCP) — necessário também para o piloto automático.
4. **Estradas de dia** (geometria/textura a partir do OSM) e tráfego simples.
5. **Reflexo nítido em água e pista molhada** (SSR ou plano de reflexo) e motion blur.
6. **GI aproximada** (probes de luz por região) e detalhe procedural perto do solo.
7. **Estudo de backend**: avaliar o que o MonoGame mais novo oferece (shader model 5 / compute / Vulkan ou DirectX)
   frente aos limites de ps_3_0 — sem trocar nada antes de um protótipo medido e da aprovação do dono.
   Feito: ver [12-monogame-backend.md](12-monogame-backend.md) (Vulkan único, shaders SM 6.0 reescritos).

## Ray tracing (planejado para depois da migração Vulkan)

Especificação detalhada: [pesquisa 14 R2](14-specs/R2-ray-tracing.md) (2026-10-15).

Verificado nesta máquina (2026-10-13):
- **lavapipe** (Mesa 26.2.4, Vulkan em software na CPU) expõe `VK_KHR_acceleration_structure`, `VK_KHR_ray_query` e
  `VK_KHR_ray_tracing_pipeline`;
- a **GTX 1050 Ti** (driver NVIDIA 580) não expõe nenhuma das três: não há RT em hardware.

O lavapipe é um *dispositivo Vulkan separado* (a CPU). Não dá para misturar o RT dele com a renderização da NVIDIA
no mesmo quadro de forma útil. O uso dele é de **desenvolvimento**: rodar o jogo inteiro no lavapipe (poucos fps)
para escrever e validar o código de RT, com as camadas de validação, até haver uma placa RTX/RDNA2+/Arc.

Requisitos do lado do motor:
- **Runtime nativo (fork `native/mgruntime`):** habilitar as extensões quando presentes; construir e atualizar BLAS
  (avião skinned/flexível, terreno por tile, cidade instanciada) e TLAS; expor ao C#.
- **Shaders:** ray queries exigem shader model 6.5 (`RayQuery`) e o compilador de efeitos do MonoGame fixa
  vs_6_0/ps_6_0. Será preciso estender o pipeline de conteúdo (ferramenta, licença MS-PL) para um perfil 6.5.
- **Usos, por prioridade:** sombras do sol e de luzes locais (contato e penumbra corretos), reflexos no avião e na
  pista molhada, oclusão de ambiente; sempre com o caminho atual (CSM/IBL/GTAO) como reserva.

Configuração (Settings > Graphics > "Ray tracing"):
- **Off / Auto / On.** O jogo detecta o dispositivo: `VkPhysicalDeviceType` = `CPU` → "software (muito lento)",
  `DISCRETE_GPU`/`INTEGRATED_GPU` com as extensões → "hardware", sem as extensões → "não suportado". *Auto* liga só
  em hardware. A linha mostra o resultado da detecção e o nome do dispositivo.
- Aceite: com RT ligado, cada efeito bate com uma referência de alta amostragem (path traced offline) melhor que o
  caminho rasterizado, medido; desempenho medido em hardware real.
