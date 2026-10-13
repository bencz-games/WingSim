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
| Ozônio | 🟡 | verificar se a absorção de ozônio entra nas tabelas |
| Perspectiva aérea, névoa por umidade | ✅ | Koschmieder, crescimento higroscópico de Hänel |
| Raios crepusculares | ✅ | `AtmosphereRenderer` |
| Céu noturno, Via Láctea, poluição luminosa | ✅ | skyglow por VIIRS (`SkyglowModel`) |
| Auroras | 🔴 | baixa prioridade |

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
| Exaustão / distorção de calor, gelo | 🔴 | |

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
