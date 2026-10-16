# 05 — Realismo visual: cor, atmosfera, nuvens, materiais, luzes e pós-processamento

> **Histórico (2026-10-16):** escrito para o DesktopGL, que foi substituído pelo Vulkan; as restrições de plataforma
> abaixo não valem mais. A régua atual é o MSFS 2024, medida contra fotografias reais (CLAUDE.md).
>
> Pesquisa técnica para o renderizador do WingSim (C#/.NET 10 + MonoGame 3.8.4.1 DesktopGL, shaders
> HLSL `.fx` → MGCB → `ps_3_0`/`vs_3_0` → MojoShader → GLSL). Termos técnicos ficam em inglês quando é
> o uso corrente. Data: 2026-10-09. Código analisado: `Common.fxh`, `Model.fx`, `Sky.fx`,
> `SkyLighting.cs`, `RenderContext.cs`, `ModelRenderer.cs`, `SkyRenderer.cs`, `RunwayRenderer.cs`,
> `GroundPlane.cs`, `WingSimGame.cs`, `AtmosphericScattering.cs`, `SunPosition.cs`.
> Complementa [03 — Atmosfera, clima e turbulência](03-atmosfera-clima-turbulencia.md) (o *weather map*
> compartilhado física ↔ render, §8.4 de lá, é a fonte das nuvens daqui).

---

## 0. Resumo executivo

1. **O defeito estrutural é o tonemapping dentro de cada shader de objeto.** Sem um buffer HDR não há
   bloom, lens flare, exposição medida na imagem, mistura correta de vidro, luzes de pista com halo nem
   nuvens compostas em luz linear. **P0:** cena em `RenderTarget2D` `HalfVector4` (RGBA16F) com
   radiância **pré-exposta**, e um único passe final: exposição → balanço de branco → tonemap → sRGB →
   *dither* → backbuffer de 8 bits.
2. **Unidades fotométricas reais.** 1,0 no shader = 1 cd/m² (luminância) e 1 lux (iluminância). Sol no topo da
   atmosfera ≈ 128 klux; disco solar ≈ 1,6×10⁹ cd/m²; céu de dia 2–10 kcd/m²; lua cheia ≈ 0,25 lux;
   fundo do céu noturno ≈ 2×10⁻⁴ cd/m². Só com isso luzes de pista (cd), estrelas (magnitude) e o sol
   convivem na mesma imagem. Câmera com **EV100**. Pré-exposição para caber no fp16 (máx. 65504).
3. **Atenção, MonoGame 3.8.4.1 DesktopGL:** um `RenderTarget2D` com MSAA usa **sempre** um renderbuffer
   `GL_RGBA8`, qualquer que seja o `SurfaceFormat` pedido (`GraphicsDevice.OpenGL.cs`, criação do RT).
   **MSAA + HDR não funciona de fábrica.** P0: HDR sem MSAA + SMAA 1x/FXAA + *specular AA*. P1: corrigir no
   MonoGame (PR upstream ou fork) para voltar ao MSAA 4× em RGBA16F, usando o *resolve* com tonemap
   reversível.
4. **Atmosfera:** trocar a LUT de CPU 8×16 de espalhamento simples (×1,25 de "boost") pelo método de
   **Hillaire 2020**: LUTs de transmitância (256×64), espalhamento múltiplo (32×32), *sky-view* (192×108)
   e perspectiva aérea (32³, guardada como **atlas 2D** porque o MonoGame não renderiza em Texture3D),
   todas geradas por *pixel shaders* SM3. Para terreno a 100+ km: fatias de profundidade quadráticas
   até a distância do horizonte (≈ 370 km no FL350), não os 32 km do artigo.
5. **Céu noturno físico:** catálogo BSC5 com magnitude → lux por estrela (≈ 2,1×10⁻⁶ lux para m = 0),
   rotação sideral (o GMST já existe em `SunPosition`) e precessão; lua com fase, paralaxe topocêntrica (até
   1°) e luar como segunda luz direcional. Visão mesópica/escotópica (efeito Purkinje) no tonemap.
6. **Nuvens (fase 2 do roteiro):** Nubis em SM3 é viável. Ruído Perlin-Worley 128³ + Worley 32³ em
   `Texture3D` gerados offline em C#, weather map 2D do `WeatherSnapshot`, ¼ da resolução com
   reprojeção temporal, extinção física (Cu ≈ 0,05–0,1 m⁻¹, o que dá visibilidade de 40–80 m dentro da
   nuvem), Beer + *powder* + HG duplo (ou Jendersie–d'Eon 2023) + oitavas de espalhamento múltiplo
   (Wrenninge). Sombra das nuvens num mapa 2D visto de cima.
7. **Materiais e sombras:** valores de albedo e rugosidade tabelados (§5). A sombra planar de cor
   constante (alpha 0,45) está errada de dia, ao entardecer e com céu encoberto. Correção imediata: a sombra
   deve **remover só a luz direta**. Depois, shadow map dedicado ao avião (2048², ~2 cm/texel) + CSM.
   IBL com cubemap do céu filtrado por GGX.
8. **Luzes:** FAR 25.1389–25.1401 (posição 40/30/5/20 cd; anticolisão ≥ 400 cd efetivas, 40–100
   flashes/min) e FAA AC 150/5345-46E (borda de pista 10 000 cd, eixo 5 000 cd, TDZ 5 000 cd...).
   Renderização como *sprites* fotométricos: a iluminância na pupila, E = I·T/d², é distribuída num núcleo
   de 1–2 px, e o bloom produz o halo.

---

## 1. Diagnóstico do código atual

### 1.1 O que está errado ou limitado

| # | Onde | Problema | Consequência visível | Correção |
|---|---|---|---|---|
| 1 | `Common.fxh: ToneMap()` chamado em `Model.fx: PS_Lit` e `Sky.fx: PS_Sky` | Tonemap + gama aplicados em cada *pixel shader*, saída RGBA8 | Vidro (`BlendState.NonPremultiplied`) misturado depois do tonemap, ou seja, em espaço não linear. Bloom, flare e medição de exposição ficam impossíveis. O MSAA faz o *resolve* de valores já comprimidos (o que até ajuda nas bordas, mas impede todo o resto) | Buffer HDR + passe final (§2.4) |
| 2 | `ToneMap`: `pow(mapped, 1/2.2)` | Gama 2.2 em vez da curva sRGB exata | Nos escuros a diferença é grande: linear 0,001 → 11/255 com gama 2.2 contra 3/255 com sRGB. **Cenas noturnas ficam lavadas** (tabela §2.3) | OETF sRGB exata |
| 3 | `ToneMap` | Sem *dither* antes da quantização em 8 bits | *Banding* no gradiente do céu e na névoa | Ruído triangular de ±1 LSB |
| 4 | `ToneMap` | ACES de Narkowicz aplicado por canal | Saturação e *hue shift* em luzes fortes: o pôr do sol vira amarelo/laranja chapado, luzes vermelhas vão para laranja | AgX ou Khronos PBR Neutral (§2.5) |
| 5 | `AtmosphericScattering.SunIntensity = 6` | Unidade arbitrária | Não dá para misturar com luzes em candela, estrelas em magnitude ou lua em lux | Unidades fotométricas (§2.1) |
| 6 | `SkyLighting.Update`: `Math.Clamp(0.55/key, 0.5, 60)` | Exposição limitada a ~7 stops; a "chave" vem de uma estimativa analítica, não da imagem | Noite real (EV −3) e dia (EV 15) ficam a 18 stops de distância: à noite a imagem fica arbitrária, e cockpit escuro com exterior claro não adapta | EV100 com medição na GPU (§2.2) |
| 7 | `SkyLighting`: LUT de 8 colunas × 16 linhas | 25,7° por coluna em azimute | A auréola de Mie em torno do sol (alguns graus) e a variação de cor do horizonte se perdem na interpolação | *Sky-view LUT* 192×108 com mapeamento não linear (§3.2) |
| 8 | `AtmosphericScattering.MultipleScatteringBoost = 1.25` | Só espalhamento simples | Crepúsculo escuro e saturado demais; o horizonte com sol baixo fica escuro; céu encoberto e névoa espessa são impossíveis | LUT de espalhamento múltiplo de Hillaire |
| 9 | `ApplyAtmosphere` | Névoa exponencial de uma só espécie (haze), Terra plana; *in-scatter* = radiância do céu na mesma direção × (1−T) | Montanhas a 50–150 km não ficam azuladas como deveriam (falta Rayleigh). Olhando para baixo do FL350, `max(dir.y, −0.02)` usa a cor do horizonte em vez do azul-acinzentado visto de cima. Sem curvatura | Volume de perspectiva aérea (§3.4) |
| 10 | `Sky.fx`: `smoothstep(0.999955, 0.999965, cosSun)` | Raio do disco ≈ 0,48–0,54°. O real é **0,2666°** (cos = 0,99998918) | **Sol com o dobro do diâmetro** (4× a área). A radiância do disco (×4000) também é arbitrária: a física dá E/Ω = E × 14 700 | §3.5 |
| 11 | `Sky.fx: StarField` | *Hash* numa grade de direções, preso ao espaço de render | Sem constelações reais e sem rotação sideral. As estrelas cintilam quando a câmera gira (são amostradas por pixel) e o brilho não depende de magnitude nem do pixel | Catálogo + *sprites* (§3.7) |
| 12 | `NightFactor` = smoothstep(−4°, −14°) | Estrelas ligadas por uma regra artística | Aparecem fora de hora e não somem com a lua cheia ou a poluição luminosa | Emergem da física: o fluxo da estrela contra a luminância do céu (§3.7) |
| 13 | `DrawShadow` + `ShadowColor = (0,0,0,0.45)` | Escurece 45 % em qualquer condição | Ao meio-dia a sombra real no asfalto tem ~15–25 % da luminância da área iluminada (escurece 75–85 %). Com sol baixo ou céu encoberto quase some. Sem auto-sombreamento (asa sobre fuselagem, trem) | §5.4 |
| 14 | `ShadePbr` ambiente | Hemisférico de 2 cores, sem oclusão; `envSpec` *ad hoc* | Barriga do avião e poços do trem "brilham"; o reflexo da pintura não mostra o horizonte real | IBL + AO + oclusão especular (§5.3) |
| 15 | `SkyLighting.NightAmbient` constante | Valor arbitrário (0,0012…) | Não acompanha lua, crepúsculo nem cidades | Irradiância vem das LUTs + luar + airglow |
| 16 | `Model.fx` sem UV | Só `BaseColor` por material | Sem textura de pintura, *normal map* nem AO; libreias impossíveis | Pipeline glTF com UV + `ColorSRgb` (§5.1) |
| 17 | `Model.fx` especular | Sem anti-aliasing especular | Cintilação (*sparkle*) em bordas metálicas e na pista molhada à distância | Kaplanyan/Tokuyoshi (§7.6) |

Pontos **corretos** que devem ser mantidos: coeficientes de Rayleigh, Mie e ozônio de Hillaire 2020
(5,802/13,558/33,1 ×10⁻⁶ m⁻¹; ozônio 0,650/1,881/0,085 ×10⁻⁶ m⁻¹, perfil em tenda centrado em 25 km),
raios 6360/6460 km, GGX + Smith + Schlick, a coerência de unidades entre ambiente e difuso
(`ambient*albedo` = albedo·E/π com E = π·L̄), log-depth, render relativo à câmera e refração de Bennett.

### 1.2 Restrições da plataforma (MonoGame 3.8.4.1 DesktopGL, SM3 via MojoShader)

| Recurso | Situação | Implicação de projeto |
|---|---|---|
| RT float (`HalfVector4`, `Vector4`, `Single`, `HalfSingle`, `HdrBlendable`) | OK em GL3; `HalfVector4` aceita *blending* | Cena em RGBA16F |
| **MSAA em RT** | O renderbuffer multisample é criado **sempre como `Rgba8`** (`RenderbufferStorageMultisample(..., RenderbufferStorage.Rgba8, ...)` em `GraphicsDevice.OpenGL.cs`, tag `v3.8.4.1`; continua assim na `v3.8.6`) | MSAA + HDR exige um patch: PR ao MonoGame mapeando o `SurfaceFormat` para o *internal format* (`GL_RGBA16F`). Até lá: AA pós-tonemap |
| `RenderTarget3D` | **Não existe** | LUTs 3D: renderizar num **atlas 2D** e filtrar à mão, ou gerar na CPU e fazer `Texture3D.SetData` |
| `Texture3D` + `tex3Dlod` | OK (`glTexImage3D`) | Ruído de nuvem 128³ |
| `RenderTargetCube` | OK, com render por face e mips | Sonda de ambiente (IBL) |
| MRT (`SetRenderTargets`) | OK (mesmo tamanho) | Cor + profundidade linear R32F |
| Amostrar o *depth buffer* | **Não** | Gravar a profundidade como cor (MRT `Single`) ou num pré-passe |
| `OcclusionQuery` | OK (`OcclusionQuery.OpenGL.cs`) | Visibilidade do sol para o lens flare, com 1 frame de latência |
| Laços em `ps_3_0` | `[loop]` dinâmico, ≤ 255 iterações por laço (registrador `aL`), aninhamento permitido; dentro de laço dinâmico só `tex2Dlod/tex3Dlod` (sem gradiente) | *Raymarch* com `[loop]` e `break` |
| Inteiros/bits | Não há (SM3) | *Hash* em float, Bayer por tabela/textura |
| Constantes | ~224 `float4` em `ps_3_0` e 256 em `vs_3_0` | Listas de luzes vão para textura, não para *arrays* de constantes |
| Texturas no VS | `vs_3_0` + `GraphicsDevice.VertexTextures` | Perspectiva aérea por vértice em terreno distante |
| fp16 | máx. 65 504; precisão relativa ~10⁻³ | **Pré-exposição obrigatória** (§2.2) |

Referências da API: <https://docs.monogame.net/api/Microsoft.Xna.Framework.Graphics.SurfaceFormat.html>,
<https://docs.monogame.net/api/Microsoft.Xna.Framework.Graphics.Texture3D.html>,
<https://docs.monogame.net/api/Microsoft.Xna.Framework.Graphics.RenderTargetCube.html>,
<https://docs.monogame.net/api/Microsoft.Xna.Framework.Graphics.OcclusionQuery.html>,
código GL: <https://github.com/MonoGame/MonoGame/blob/develop/MonoGame.Framework/Platform/Graphics/GraphicsDevice.OpenGL.cs>.

---

## 2. Pipeline de cor

### 2.1 Unidades físicas e valores de referência

Convenção proposta: **radiância/luminância em cd/m² e iluminância em lux**, em RGB linear com primárias
Rec.709/sRGB. A luminância de um RGB é Y = 0,2126R + 0,7152G + 0,0722B. Para isso, cada emissor
(sol, céu, lua, estrelas, luzes) é calibrado em unidades fotométricas. Usar fotométrico em vez de
radiométrico é a convenção do Frostbite (Lagarde & de Rousiers 2014) e do Filament.

| Grandeza | Valor típico | Fonte / observação |
|---|---|---|
| Iluminância solar no topo da atmosfera (incidência normal) | **≈ 128 klux** (CIE ~127,5 klux; Darula, Kittler & Gueymard 2005 propõem ~133,8 klux) | *Solar Energy* 79(5) 2005 |
| Iluminância global horizontal, céu limpo, sol alto | 100–120 klux (o "AM1.5 global" dá 109,9 klux) | <https://en.wikipedia.org/wiki/Daylight> |
| Difusa do céu (sombra ao meio-dia) | 10–25 klux (20 klux típico) | idem |
| Nascer/pôr do sol, céu limpo | ~400 lux | idem |
| Encoberto, meio-dia | 1–2 klux (Cb espesso: < 200 lux) | idem |
| Fim do crepúsculo civil (−6°) | ~3 lux (ordem de grandeza) | Bond & Henderson, USNO |
| Fim do náutico (−12°) | ~0,01 lux | idem |
| Fim do astronômico (−18°) | ~5×10⁻⁴ lux | idem |
| Lua cheia, céu limpo | **0,25 lux** (quarto: 0,01 lux) | <https://en.wikipedia.org/wiki/Daylight> |
| Estrelas + airglow, sem lua | 0,002 lux; só estrelas: 0,0002 lux | idem |
| Luminância do disco solar | E/Ω = 128 000 / 6,80×10⁻⁵ sr ≈ **1,9×10⁹ cd/m²** (TOA); ~1,5×10⁹ ao nível do mar | Ω = π·(0,2666°)² |
| Céu azul limpo (zênite) | 2–8 kcd/m², conforme elevação do sol e turbidez; o horizonte é 2–3× mais claro | medições CIE |
| Nuvem branca iluminada pelo sol | 10–30 kcd/m² | |
| Disco da lua cheia | 0,25 lux / 6,4×10⁻⁵ sr ≈ **3 900 cd/m²** | |
| Fundo do céu noturno escuro | 21,9 mag/arcsec² ≈ **1,7–2×10⁻⁴ cd/m²**; L[cd/m²] = 10,8×10⁴ · 10^(−0,4·m) | <https://en.wikipedia.org/wiki/Sky_brightness> |
| Poluição luminosa urbana | 5–50× o fundo natural | idem |
| Estrela de magnitude m | E = 10^((−14,18 − m)/2,5) lux → m = 0: 2,1×10⁻⁶ lux; Sirius (−1,46): 8,2×10⁻⁶ lux | <https://en.wikipedia.org/wiki/Apparent_magnitude> |

Tabela de valores físicos (albedos, luzes) mantida pela comunidade: <https://physicallybased.info/>.

**Mudança no código:** `AtmosphericScattering.SunIntensity` passa a ser iluminância em lux (128 000).
Como as LUTs são lineares na intensidade, elas podem ser geradas com E = 1 e escaladas no shader; isso
reduz o problema de fp16 nas LUTs.

### 2.2 Modelo de câmera, EV100 e exposição

Relações padrão (ISO 12232 com S = 100, K = 12,5 e q = 0,65; Lagarde 2014 §4):

```
EV100 = log2(N²/t · 100/S)                    // definição fotográfica
EV100 = log2(L_avg · S / K) = log2(L_avg · 8) // medição pela luminância média (K = 12,5)
L_max = 1,2 · 2^EV100                         // luminância que satura o sensor (saturation-based)
exposure = 1 / L_max                          // multiplica a radiância antes do tonemap
```

| Cena | EV100 | L_max (cd/m²) | Luminância média |
|---|---|---|---|
| Sol a pino, regra "sunny 16" | 15 | 39 300 | ~4 000 |
| Céu limpo, sol baixo | 13–14 | 9 800–19 700 | |
| Encoberto | 11–12 | 2 500–4 900 | |
| Pôr do sol | 10–12 | 1 200–4 900 | |
| Crepúsculo civil | 5–8 | 38–300 | |
| Pátio iluminado à noite | 2–4 | 5–20 | ~1 |
| Lua cheia | −2 a −3 | 0,15–0,3 | |
| Só estrelas | −5 a −6 | 0,02–0,04 | |

**Pré-exposição (Frostbite/Filament).** Cada shader de cena escreve `L · PreExposure` no RT RGBA16F.
`PreExposure` vem da exposição do frame anterior (ou da estimativa analítica de hoje em `SkyLighting`).
O passe final aplica só a razão `exposure / PreExposure`. Sem isso, o disco solar (1,5×10⁹) estoura o
fp16. Mesmo pré-exposto, ao pôr do sol (EV 10, exposure ≈ 8×10⁻⁴) o disco ainda passaria de 65 504:
**limite** a saída com `min(x, 60000)` no shader do céu.

**Exposição automática na GPU, sem readback:**
1. Passe de luminância: `log2(max(Y, 1e-6))` num RT `HalfSingle` de 256×128, com peso central (*center-weighted metering*,
   peso gaussiano σ ≈ 0,35 da tela) e máscara opcional do cockpit.
2. Mips até 1×1 (MonoGame gera mips do RT com `mipMap: true`, via `glGenerateMipmap` no *resolve*). O
   1×1 é a média logarítmica (geométrica). Um histograma com percentis 50–90 % é melhor, mas sem compute
   o custo é alto. Alternativa SM3: 64 *bins* calculados num RT 64×1 em que cada pixel varre o 256×128
   em 32 768 amostras por laços aninhados.
3. Passe de adaptação num RT 1×1 `Single` em *ping-pong*:
   `EV = EV_prev + (EV_target − EV_prev)·(1 − e^(−dt/τ))`, com **τ_claro ≈ 0,5–1 s** (adaptação à luz,
   rápida) e **τ_escuro ≈ 3–10 s** (adaptação ao escuro, lenta; a fisiológica completa leva ~20–30 min,
   longa demais para jogo).
4. O passe final e, no frame seguinte, a pré-exposição amostram esse 1×1 (no VS do triângulo de tela
   cheia ou no PS).

**Curva de compensação para manter a noite escura** (o olho não transforma noite em dia):
`EC(EV) = −clamp(0,25·(10 − EV100), 0, 3)` stops. Em EV 15: 0; no crepúsculo (EV 6): −1; com lua
(EV −2): −3. É a ideia da *key value* de Krawczyk et al. 2005 (`a = 1,03 − 2/(2 + log10(L_avg + 1))`).
Limites de EV: [−6, 17]. `ExposureBias` (hoje um multiplicador) vira compensação em stops.

### 2.3 Fluxo linear e codificação sRGB

- **Texturas de cor** (base color e emissivo dos glTF) estão em sRGB: use `SurfaceFormat.ColorSRgb`
  (filtragem correta em linear) ou decodifique no shader. Fatores glTF (`baseColorFactor`) **já são
  lineares**, e o `GltfModelLoader` atual os usa corretamente. Normal, metallic-roughness, AO e máscaras
  são lineares.
- **Saída:** o backbuffer do MonoGame DesktopGL não é sRGB, então a OETF vai no shader final.

| Linear | sRGB exata (×255) | Gama 2.2 (×255) |
|---|---|---|
| 0,0002 | 0,7 | 5,3 |
| 0,001 | 3,3 | 11,0 |
| 0,003 | 9,9 | 18,2 |
| 0,01 | 25,5 | 31,4 |
| 0,05 | 63,2 | 65,3 |
| 0,18 | 117,6 | 117,0 |

Acima de ~0,05 as duas curvas são equivalentes. Abaixo, a gama 2.2 clareia muito: céu noturno, interior do
cockpit e sombras profundas ficam "lavados". **Use a curva exata**, salvo com AgX, cuja saída já vem
codificada para display 2.2 (§2.5).

```hlsl
float3 LinearToSrgb(float3 c)
{
    c = saturate(c);
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(c, 1.0 / 2.4) - 0.055;
    return lerp(hi, lo, step(c, 0.0031308));        // step(a,b) = b >= a
}

// Dither triangular de ±1 LSB antes da quantização em 8 bits (mata o banding do céu).
// pixel = uv * ScreenSize (VPOS não é confiável no caminho MojoShader; passe a uv do VS).
float3 Dither8(float3 c, float2 pixel, float frame)
{
    float2 p = pixel + frame * float2(5.588238, 5.588238);
    float n1 = frac(52.9829189 * frac(dot(p, float2(0.06711056, 0.00583715))));          // IGN (Jimenez 2014)
    float n2 = frac(52.9829189 * frac(dot(p + 17.0, float2(0.06711056, 0.00583715))));
    return c + (n1 - n2) / 255.0;
}
```

### 2.4 Render targets HDR e grafo do frame

```
CPU   efemérides (sol, lua, GMST) · parâmetros da atmosfera · WB · PreExposure (frame anterior)
GPU   [on change] Transmittance 256×64 · MultiScatter 32×32
      [cada frame] SkyView 192×108 · AerialPerspective atlas 1024×32 (MRT ×2) · CloudShadow (amortizado)
      [N frames]   EnvProbe cube 128² + mips GGX
      Shadow maps: avião 2048² (Single) + CSM 3×2048² (P1)
 ┌──  SceneHDR (HalfVector4, Depth24Stencil8) + MRT1 LinearDepth (Single)
 │     céu (sky-view + sol + lua + estrelas) → opacos (terreno, pista, avião) com AP → vidro premultiplicado
 │     nuvens ¼ res + reprojeção + composição por profundidade → sprites de luz (aditivo)
 │  Luminância log → mips → adaptação 1×1
 │  Bloom (6 mips HalfVector4) · flare (occlusion query do sol)
 └─► Final: (cena + bloom·k + flare) · exposure/PreExposure → WB (3×3) → mesópico → tonemap → sRGB → dither
      → AA pós (SMAA 1x / FXAA 3.11) em LDR → HUD/UI
```

Custo de memória em 1920×1080: RGBA16F 16,6 MB, R32F 8,3 MB, bloom ~5,5 MB. Desprezível.

Com MSAA em float corrigido (P1), escreva no RT o **tonemap reversível** `c / (1 + max(c.r, c.g, c.b))` e
inverta após o *resolve* (`c / (1 − max)`). Assim a média do MSAA se comporta como pós-tonemap e uma
borda escura contra o sol não serrilha. Ref.: AMD GPUOpen,
<https://gpuopen.com/learn/optimized-reversible-tonemapper-for-resolve/>.

### 2.5 Tonemapping

| Operador | Prós | Contras | Uso |
|---|---|---|---|
| ACES (fit Narkowicz, o atual) | Barato, contraste "filme" | Por canal, sem RRT/ODT: satura e muda o matiz (azul → roxo, vermelho → laranja), o céu claro vai para ciano | Abandonar |
| ACES (fit Hill: matrizes RRT+ODT) | Mais fiel ao ACES | Ainda escurece e desatura pouco os brilhos | Opcional |
| **AgX** (Sobotka; padrão do Blender 4.x) | Desatura com elegância perto do branco (sol, luzes, nuvens), sem *hue skew*; ótimo para céu e pôr do sol | Um pouco "lavado" sem *look* ("Punchy") | **Padrão recomendado** |
| **Khronos PBR Neutral** (2024) | Preserva a cor de base até ~0,76 (bom para pintura e libré) | Pouca compressão do realce: o sol e as nuvens perdem forma | Modo "fotográfico/inspeção de modelo" |
| Uchimura / GT (Gran Turismo Sport, CEDEC 2017) | Trecho linear configurável, comportamento previsível | Por canal (mesmos *hue shifts* do ACES nos brilhos) | Alternativa |

AgX mínimo (Wrensch, iolite, 2023), portado para HLSL. As matrizes GLSL são *column-major*: em HLSL
escreva os mesmos literais e use `mul(v, M)`.

```hlsl
static const float3x3 AgxIn  = float3x3(0.842479062253094, 0.0423282422610123, 0.0423756549057051,
                                        0.0784335999999992, 0.878468636469772, 0.0784336,
                                        0.0792237451477643, 0.0791661274605434, 0.879142973793104);
static const float3x3 AgxOut = float3x3(1.19687900512017, -0.0528968517574562, -0.0529716355144438,
                                        -0.0980208811401368, 1.15190312990417, -0.0980434501171241,
                                        -0.0990297440797205, -0.0989611768448433, 1.15107367264116);

float3 AgxContrast(float3 x)       // polinômio de 6ª ordem, erro² médio 3,7e-6
{
    float3 x2 = x * x, x4 = x2 * x2;
    return 15.5 * x4 * x2 - 40.14 * x4 * x + 31.96 * x4 - 6.868 * x2 * x + 0.4298 * x2 + 0.1191 * x - 0.00232;
}

float3 AgxDisplay(float3 linearRec709)   // saída já codificada para display (~gama 2.2): NÃO aplicar sRGB de novo
{
    float3 v = mul(max(linearRec709, 1e-10), AgxIn);
    v = (clamp(log2(v), -12.47393, 4.026069) + 12.47393) / 16.499999;
    v = AgxContrast(v);
    // Look "Punchy" opcional: v = pow(v, 1.35); luma = dot(v, Rec709Y); v = luma + 1.4 * (v - luma);
    return saturate(mul(v, AgxOut));
}
```

PBR Neutral (Khronos, código oficial): <https://github.com/KhronosGroup/ToneMapping/blob/main/PBR_Neutral/README.md>.
Constantes: `startCompression = 0.76`, `desaturation = 0.15`, *offset* `x − 6.25x²` para x < 0,08. A saída é
linear, então aplique `LinearToSrgb`. AgX: <https://github.com/sobotka/AgX>,
<https://iolite-engine.com/blog_posts/minimal_agx_implementation>. ACES (Narkowicz):
<https://knarkowicz.wordpress.com/2016/01/06/aces-filmic-tone-mapping-curve/>. Uchimura:
<https://www.slideshare.net/nikuque/hdr-theory-and-practicce-jp>.

### 2.6 Balanço de branco e visão noturna

- **Balanço de branco:** o RGB linear é relativo a D65. Na CPU, calcule o iluminante da cena =
  E_sol·T(câmera→sol)·cosθ + E_céu (irradiância de cima, da LUT), converta para xy e monte uma
  adaptação cromática von Kries/CAT16 (ou Bradford) **parcial**: grau D ≈ 0,6 de dia e ≈ 0,3 ao pôr do sol
  (o olho adapta só em parte; com D = 1 o pôr do sol fica cinza). Envie a matriz 3×3 como uniforme do
  passe final. No cockpit, a iluminação interna não entra no cálculo.
- **Purkinje / mesópico:** quando a luminância adaptada fica abaixo de ~3 cd/m² (faixa mesópica de
  0,005 a 5 cd/m²), misture com uma imagem escotópica dessaturada e levemente azulada. Peso
  `s = saturate((log10(L_adapt) − log10(5)) / (log10(0.005) − log10(5)))`; cor escotópica
  `Y_s · (0.85, 0.95, 1.25)` normalizada. Refs.: Jensen et al. 2000 (*A Night Rendering*), Kirk &
  O'Brien 2011 (*Perceptually Based Tone Mapping for Low-Light Conditions*),
  <https://en.wikipedia.org/wiki/Mesopic_vision>. Assim o luar (fisicamente ~4100 K, mais quente que o
  sol) é **percebido** azulado sem pintar a luz de azul.

---

## 3. Atmosfera

### 3.1 Bruneton × Hillaire

- **Bruneton & Neyret 2008** (<https://inria.hal.science/inria-00288758/document>) e a reimplementação
  **Bruneton 2017** (<https://ebruneton.github.io/precomputed_atmospheric_scattering/>, demo
  <https://ebruneton.github.io/precomputed_atmospheric_scattering/demo.html>): pré-computa
  transmitância 2D, *scattering* 4D (guardado como 3D, ~256×128×32) e irradiância, com N ordens de
  espalhamento exatas. Funciona a **qualquer distância**, inclusive com curvatura: o *in-scatter* entre a
  câmera e um ponto é `S(câm) − T·S(ponto)`. Defeitos: artefatos no horizonte (por isso a
  reimplementação de 2017), custo de pré-cálculo em segundos e parâmetros da atmosfera fixos.
- **Hillaire 2020**, *A Scalable and Production Ready Sky and Atmosphere Rendering Technique*
  (<https://sebh.github.io/publications/egsr2020.pdf>, código <https://github.com/sebh/UnrealEngineSkyAtmosphere>):
  LUTs pequenas recalculadas **a cada frame** (o tempo e os parâmetros podem mudar), espalhamento
  múltiplo por uma aproximação isotrópica de 2ª ordem com série geométrica
  (Ψ_ms = L_2ª·F_ms, F_ms = 1/(1 − f_ms)), vista do espaço sem artefatos. Custos do artigo (PC):
  transmitância 256×64 com 40 passos: 0,01 ms; sky-view 200×100 com 30: 0,05 ms; AP 32³ com 30: 0,04 ms;
  MS 32² com 20: 0,07 ms.

**Recomendação:** Hillaire para tudo o que é visto do avião, com dois ajustes de simulador: a
distância do volume de perspectiva aérea e um caminho de fallback por vértice para terreno muito distante
(§3.4). Bruneton vale como **referência de validação** (rodar a demo e comparar capturas).

### 3.2 As LUTs em SM3 (pixel shaders, sem compute)

`AtmosphereLuts` (Engine) + `AtmosphereLuts.fx` + `Atmosphere.fxh` (funções compartilhadas). Os parâmetros
físicos ficam em `WingSim.Environment.Celestial.AtmosphereParameters` (sem MonoGame), a mesma fonte do
modelo de CPU, que é mantido para testes e para a física (iluminância no solo, sensores).

| LUT | Tamanho/formato | Parametrização | Passos | Atualização |
|---|---|---|---|---|
| Transmitância | 256×64 RGBA16F | u = μ (cos zenital), v = altitude (mapeamento de Bruneton com ρ/H) | 40 | Quando a atmosfera muda (turbidez, ozônio) |
| Multi-scattering Ψ_ms | 32×32 RGBA16F | u = cos(zênite do sol), v = altitude | 20 passos × 64 direções (laços aninhados 8×8, cada um ≤ 255) | Quando a atmosfera muda |
| Sky-view | 192×108 RGBA16F | u = azimute relativo ao sol; v = latitude com **mapeamento não linear** `v = 0,5 ± 0,5·sqrt(|l|/(π/2))` em torno do **horizonte geométrico local** (que desce com a altitude) | 30 | Todo frame (0,05 ms), ou a cada 0,1° de sol / 1 % de altitude |
| Perspectiva aérea | 32×32×32 → **atlas 1024×32**, MRT: RT0 = in-scatter RGB, RT1 = transmitância RGB | x,y = tela; fatia k = 32·sqrt(d/D_max) | 30 (acumulado ao longo das fatias) | Todo frame |

Detalhes SM3:
- `[loop]` com contagem fixa ≤ 255 e `tex2Dlod` dentro do laço. Sem inteiros: o índice do laço é float.
- Sem RT 3D: a fatia k do volume AP ocupa o retângulo `x ∈ [32k, 32k+32)` do atlas. O PS de geração
  calcula k e uv a partir da coordenada do pixel e integra de 0 até d_k. São 32 marchas independentes (custo
  32×32×32×30 ≈ 1 M amostras: trivial). Hillaire acumula fatia a fatia num compute, o que aqui não dá.
- Leitura do atlas com filtragem trilinear manual:

```hlsl
float ApMaxDistance;   // m, ver §3.4
void SampleAerialPerspective(float2 screenUv, float dist, out float3 inscatter, out float3 transmittance)
{
    float w = sqrt(saturate(dist / ApMaxDistance)) * 32.0 - 0.5;
    float k0 = clamp(floor(w), 0.0, 31.0);
    float k1 = min(k0 + 1.0, 31.0);
    float f = saturate(w - k0);
    float x = clamp(screenUv.x, 0.5 / 32.0, 1.0 - 0.5 / 32.0);            // evita vazar para a fatia vizinha
    float2 uv0 = float2((k0 + x) / 32.0, screenUv.y);
    float2 uv1 = float2((k1 + x) / 32.0, screenUv.y);
    inscatter     = lerp(tex2Dlod(ApScatterSampler, float4(uv0, 0, 0)).rgb, tex2Dlod(ApScatterSampler, float4(uv1, 0, 0)).rgb, f);
    transmittance = lerp(tex2Dlod(ApTransSampler,   float4(uv0, 0, 0)).rgb, tex2Dlod(ApTransSampler,   float4(uv1, 0, 0)).rgb, f);
    // Fatia "0" (d < d_0): interpolar de (0, 1) até a fatia 0 com f = w/0.5.
}
// cor final = cor_superfície * transmittance + inscatter   (inscatter já em cd/m² × PreExposure)
```

- **Integração com energia conservada** (Hillaire 2016 §5.6.3) em todos os *raymarches*:
  `S_int = (S − S·exp(−σ_t·Δs)) / σ_t; L += T·S_int; T *= exp(−σ_t·Δs)`.
- **Sol na LUT de sky-view:** não inclua o disco (só o espalhamento). O disco é desenhado à parte com a
  transmitância (§3.5).
- **Irradiância ambiente:** integre a sky-view LUT sobre o hemisfério num passe 1×1 (ou 9 coeficientes
  SH num RT 9×1), ou leia o mip mais rugoso do cubemap de ambiente (§5.3). Na CPU, o `AtmosphericScattering`
  já calcula isso e serve de checagem.

### 3.3 Ozônio, crepúsculo, sombra da Terra, airglow

- **Ozônio** (já presente): sem ele o zênite no crepúsculo fica cinza-amarelado. A banda de Chappuis
  absorve no verde-laranja e dá o **azul profundo do céu "blue hour"** (Hulburt 1953; Kutz 2013, citado
  por Hillaire). Parametrize pela coluna total em Dobson (300 DU ≈ o perfil atual); dados de satélite
  podem variar de 220 a 450 DU.
- **Crepúsculo:** com o sol a −6°, quase toda a luz do céu é de 2ª ordem ou mais. Sem a LUT de
  espalhamento múltiplo, a "boost" ×1,25 escurece demais. Valide a iluminância horizontal: −6° ≈ 3 lux,
  −12° ≈ 10⁻² lux.
- **Sombra da Terra e Cinturão de Vênus:** saem naturalmente do *ray march* da sky-view com o teste de
  visibilidade do sol (raio amostra→sol intersecta o planeta → S = 0). O código de CPU já faz o teste.
  Garanta que a LUT de transmitância devolva 0 abaixo do horizonte do ponto.
- **Airglow:** emissão a ~90–100 km, de ~145 S10 no zênite (~1,1×10⁻⁴ cd/m²), mais forte perto do horizonte
  (efeito van Rhijn: até ~2–3×, por causa do caminho oblíquo na camada). Implemente como emissão
  constante numa casca de 85–100 km dentro do *ray march* da sky-view (assim ela é atenuada corretamente),
  com cor esverdeada (557,7 nm de O I) e intensidade ajustável.
- **Poluição luminosa:** um termo de emissão no solo (das luzes de cidade, §6.5) com espalhamento
  Rayleigh+Mie dá o "domo" laranja das cidades no horizonte. É P2.

### 3.4 Perspectiva aérea para terreno a 100+ km

O problema: Hillaire usa 32 fatias até 32 km, mas no FL350 o horizonte geométrico está a
√(2Rh) ≈ **370 km**, com 3,3° de *dip*. Montanhas e litoral a 150–300 km dominam a imagem.

Solução em camadas:
1. **Distância do volume:** `D_max = clamp(1,2·√(2·R·h_câm) + 60 km, 32 km, 600 km)`, com
   fatias **quadráticas** (k = 32·√(d/D_max)). A primeira fatia fica a D_max/1024: em 400 km, isso dá 390 m,
   ainda adequado para o avião visto de fora a dezenas de metros, desde que a fatia "0" interpole de T = 1.
2. **Resolução:** as componentes de Rayleigh variam devagar em xy, mas perto do horizonte a variação vertical é
   forte. Se aparecer *banding*, suba para 48×48×48 (atlas 2304×48) ou mapeie y não linearmente em
   torno do horizonte, como na sky-view.
3. **Terreno muito distante** (tiles de LOD baixo além de D_max, ou dos 100 km, o que vier antes):
   avalie a AP **por vértice** no VS do terreno com um *ray march* curto (8–12 passos) usando as LUTs de
   transmitância e de espalhamento múltiplo (VTF em `vs_3_0`). Os tiles distantes têm poucos vértices e a
   AP é suave. Alternativa: a diferença de Bruneton `S(c) − T(c→p)·S(p)` com uma LUT 4D em Texture3D gerada
   na CPU.
4. **Olhando para baixo da altitude de cruzeiro:** o *in-scatter* sai do *ray march* entre câmera e
   solo, nunca da "cor do horizonte". Isso corrige o `max(dir.y, −0.02)` atual.
5. **Haze/aerossol** vem do `WeatherSnapshot` (visibilidade METAR → β_Mie pela relação de Koschmieder
   `β = 3,912/Vis`, com altura de escala 1–2 km ou camada limite de topo h_BL), em vez da
   `FogDensity` fixa. Física e render usam o mesmo valor (doc 03 §7.1).
6. O avião, as luzes e as nuvens também passam pela AP (as nuvens com o volume AP na profundidade média
   ponderada pela transmitância do *ray march*).

### 3.5 Disco solar e escurecimento de borda

- Raio angular de **0,2666°**, variando de 0,2617 a 0,2711° ao longo do ano (pode-se usar
  `0,2666°/r_UA`, com a distância já disponível no almanaque).
- Radiância média do disco = E_TOA·T(câmera→sol)/Ω, com Ω = 6,80×10⁻⁵ sr. Na prática: `SunIlluminance /
  SunSolidAngle`.
- **Limb darkening:** lei linear I(μ)/I(1) = 1 − u(1 − μ), com μ = cos do ângulo na superfície solar. O
  escurecimento é mais forte no azul. Uma aproximação razoável para o RGB do display é
  `u ≈ (0,50, 0,58, 0,68)` (ajuste fino com Neckel & Labs 1994; ver
  <https://en.wikipedia.org/wiki/Limb_darkening>). Normalize pela média sobre o disco, (1 − u/3), para a
  integral continuar igual a E.
- A borda é suavizada por 1 pixel, e o ângulo é calculado pela corda para ter precisão em fp32:

```hlsl
float3 SunDisc(float3 d, float3 sunDir, float3 sunIlluminance /* lux após transmitância */, float pixelAngle)
{
    const float R = 0.004653;                       // 0,2666° em rad
    const float Omega = 6.8018e-5;                  // π R²
    float3 c = d - sunDir;
    float ang = sqrt(dot(c, c));                    // ≈ ângulo (corda) para ângulos pequenos
    float edge = saturate((R - ang) / pixelAngle + 0.5);
    float r = saturate(ang / R);
    float mu = sqrt(1.0 - r * r);
    const float3 u = float3(0.50, 0.58, 0.68);
    float3 ld = (1.0 - u * (1.0 - mu)) / (1.0 - u / 3.0);
    return min(sunIlluminance / Omega * ld * edge * PreExposure, 60000.0);
}
```

- Abaixo do horizonte, a sky-view já integra a sombra. O disco é ocultado pelo terreno/geometria (o céu é
  desenhado primeiro). Com a Terra curva vista de cima, o disco abaixo do horizonte *matemático* ainda pode
  estar visível. Por isso use o horizonte geométrico da altitude da câmera, não `d.y > 0`. A refração (Bennett) já
  levanta o sol ~0,57°. O achatamento do disco por refração diferencial perto do horizonte é P2.

### 3.6 Lua e luar

- **Posição:** fórmulas de baixa precisão (Meeus, *Astronomical Algorithms* cap. 47 truncado, ou
  Schlyter, <https://stjarnhimlen.se/comp/ppcomp.html>, ~1–2′). Aplique a **paralaxe topocêntrica** (até
  57′, ou seja ~2 diâmetros lunares!) e a refração. Classe `MoonPosition` em `WingSim.Environment.Celestial`,
  testada contra o exemplo 47.a de Meeus (1992-04-12 0h TT: λ = 133,1627°, β = −3,2291°,
  Δ = 368 409,7 km).
- **Fase e brilho:** ângulo de fase α (sol-lua-terra). Magnitude (Allen):
  `m(α) = −12,73 + 0,026|α| + 4×10⁻⁹·α⁴` (α em graus). A iluminância é `E = 10^((−14,18 − m)/2,5)` lux
  (cheia: 0,26 lux). Escale ainda por (384 400/Δ)² (perigeu/apogeu: ±14 %).
- **Render do disco:** raio de 0,259° (0,245–0,279°). Esfera sombreada com mapa de albedo de domínio
  público (NASA SVS *CGI Moon Kit*, <https://svs.gsfc.nasa.gov/4720>) e BRDF de **Lommel–Seeliger**
  `μ₀/(μ₀ + μ)`, que reproduz a lua cheia "chapada" sem escurecimento de borda, com normalização para dar a E
  acima. **Earthshine** no lado escuro: ordem de 10⁻⁴ da parte iluminada (~0,3 cd/m²), máximo perto da lua
  nova. Desenhe a lua **antes** do espalhamento do céu ser somado (aditivo sobre o céu e atenuado pela
  transmitância). Durante o dia ela aparece sozinha pelo contraste.
- **Luar:** segunda luz direcional no `ShadePbr` (`MoonDirection`, `MoonIlluminance` × transmitância) e
  também na sky-view noturna: rode a mesma LUT com a lua como fonte (multiplicada por E_lua/E_sol), o que
  dá o céu azul-escuro de lua cheia (~ −3 EV acima do céu sem lua). A cor física do luar é levemente mais
  quente que o sol (albedo do regolito sobe para o vermelho). O azul percebido vem do §2.6.

### 3.7 Estrelas com magnitudes reais e rotação sideral

- **Catálogo:** Yale Bright Star Catalogue BSC5 (9 110 estrelas até V ≈ 6,5, domínio público,
  <http://tdc-www.harvard.edu/catalogs/bsc5.html>). HYG (<https://github.com/astronexus/HYG-Database>,
  CC BY-SA) só se for preciso ir além de 6,5. A licença SA exige cuidado (CREDITS.md). Converta para um
  binário compacto (RA, Dec J2000, V, B−V) em `tools/`.
- **Direção:** J2000 → precessão até a data (~50,3″/ano: ~0,37° em 2026, ou 7 px em 55°/1080p, então
  **aplique**) → rotação por GMST + longitude (`SunPosition` já tem o GMST, que deve virar uma função
  compartilhada `Sidereal.Gmst`) → latitude → ENU → render. Refração de Bennett perto do horizonte.
  Planetas visíveis (Vênus −4,6, Júpiter −2,9, Marte, Saturno) pelas fórmulas de Schlyter.
- **Fotometria correta independente da resolução:** cada estrela é um *quad* de ~2×2 px (vértices
  estáticos, 4 por estrela, 36 k vértices) com núcleo gaussiano **normalizado**:
  `L_pixel = E·T(airmass) / Ω_pixel · kernel`, com Ω_pixel = (fov_v/altura)². Exemplo em 1080p e 55°:
  Ω_px = 7,9×10⁻⁷ sr. Sirius dá ~10 cd/m² por pixel; m = 6 dá 0,011 cd/m². Contra um céu diurno de
  5 000 cd/m², Sirius some sozinha; contra o céu noturno (2×10⁻⁴), até m = 6 aparece. **A regra
  `NightFactor` deixa de ser necessária:** a visibilidade emerge da física e da exposição.
- **Cor:** B−V → temperatura (Ballesteros 2012, <https://arxiv.org/abs/1201.1809>:
  `T = 4600·(1/(0,92·BV + 1,7) + 1/(0,92·BV + 0,62))`) → corpo negro → RGB normalizado para Y = 1.
- **Extinção:** T(airmass) pela LUT de transmitância na direção da estrela. Estrelas perto do horizonte
  ficam fracas e avermelhadas.
- **Cintilação:** modulação temporal de ±(5–30 %) crescendo com a massa de ar e **diminuindo com a
  altitude**. No FL350 quase não há cintilação, uma pista sutil e verdadeira.
- A Via Láctea (mapa de fundo, ~21–22 mag/arcsec² no núcleo) é P2 (ESO/Mellinger: verificar licença).

### 3.8 Verificação da atmosfera

- Testes de unidade (xUnit, contra o modelo de CPU e valores publicados): iluminância global horizontal
  ao nível do mar, céu limpo, β_Mie de 23 km de visibilidade: sol a 90° → 105–125 klux; 30° → 45–60 klux;
  0° → 0,3–0,8 klux; −6° → 1–6 lux; −12° → 0,003–0,03 lux (tolerâncias largas de propósito).
- Capturas `--screenshot` em `--time` com sol a 60°, 10°, 0°, −4°, −8° e −14°, comparadas com a demo de
  Bruneton nos mesmos parâmetros e com fotos de referência (fotos de cockpit em cruzeiro ao pôr do sol:
  faixa laranja estreita de 2–4° acima do horizonte, azul profundo acima).
- Modo de depuração "*false colour* EV" no passe final (cada stop uma cor) e leitura de luminância sob o
  cursor em cd/m², para checar contra a tabela da §2.1.

---

## 4. Nuvens volumétricas

### 4.1 Estado da arte

- **Schneider & Vos 2015**, *The Real-time Volumetric Cloudscapes of Horizon Zero Dawn* (Advances in
  Real-Time Rendering, SIGGRAPH 2015),
  <https://advances.realtimerendering.com/s2015/The%20Real-time%20Volumetric%20Cloudscapes%20of%20Horizon%20-%20Zero%20Dawn%20-%20ARTR.pdf>,
  <https://www.guerrilla-games.com/read/the-real-time-volumetric-cloudscapes-of-horizon-zero-dawn>:
  Perlin-Worley 128³ + Worley 32³, *curl noise*, weather map (cobertura, precipitação, tipo), gradientes de
  altura por tipo, Beer–Powder, HG com *silver lining*, ¼ de resolução com 1/16 dos pixels por frame e
  reprojeção. Menos de 2 ms no PS4.
- **Schneider 2017**, *Nubis: Authoring Real-Time Volumetric Cloudscapes with the Decima Engine*,
  <https://www.guerrilla-games.com/read/nubis-authoring-real-time-volumetric-cloudscapes-with-the-decima-engine>:
  modelagem por tipo e densidade, aproximação de espalhamento múltiplo `max(e^(−d), 0,7·e^(−0,25d))` e luz
  ambiente.
- **Schneider 2022**, *Nubis, Evolved* (Horizon Forbidden West: nuvens voáveis),
  <https://www.guerrilla-games.com/read/nubis-evolved>. **Nubis³ 2023** (nuvens em voxel para voo de perto),
  <https://www.guerrilla-games.com/read/nubis-cubed>.
- **Hillaire 2016**, *Physically Based Sky, Atmosphere and Cloud Rendering in Frostbite*,
  <https://media.contentapi.ea.com/content/dam/eacom/frostbite/files/s2016-pbs-frostbite-sky-clouds-new.pdf>:
  integração com energia conservada, oitavas de espalhamento múltiplo e sombra das nuvens.
- **Wrenninge et al.**, *Production Volume Rendering* (SIGGRAPH 2017 course),
  <https://graphics.pixar.com/library/ProductionVolumeRendering/paper.pdf>: aproximação de espalhamento
  múltiplo por oitavas (a, b, c).
- **Jendersie & d'Eon 2023**, *An Approximate Mie Scattering Function for Fog and Cloud Rendering*
  (SIGGRAPH Talks), <https://research.nvidia.com/labs/rtr/approximate-mie/>: HG + Draine, parametrizado
  pelo diâmetro da gota.
- O MSFS (Asobo) também faz *ray march* volumétrico alimentado por meteorologia real. O conceito é o
  mesmo do *weather map* compartilhado do doc 03 §8.4.

### 4.2 Arquitetura que cabe no MonoGame/SM3

```
WeatherSnapshot (CPU, doc 03) ──► CloudWeatherTexture (2D 512², RGBA8, rolante, ~200 m/texel ≈ 100 km)
                               └► CloudLayerUniforms (até 4 camadas: base, topo, tipo, cobertura, σ_max)
Texturas estáticas (geradas offline, cache em disco):
  CloudShape   Texture3D 128³ RGBA8  (R = Perlin-Worley, G/B/A = Worley fbm f, 2f, 4f)   8 MiB
  CloudDetail  Texture3D  32³ RGBA8  (Worley fbm de alta frequência)                    128 KiB
  CloudCurl    Texture2D 128² RGB8   (curl noise para distorcer o detalhe)
Passes por frame:
  1. CloudShadowMap  512² HalfSingle, ortográfico do sol (amortizado: ¼ por frame)
  2. CloudMarch      ¼ res (½×½), RGBA16F: rgb = in-scatter (pré-exposto), a = transmitância
                     MRT1 Single: profundidade média ponderada da nuvem (para AP e reprojeção)
  3. CloudTemporal   ping-pong ¼ res: reprojeção + clamp de vizinhança + mistura 0,1–0,2
  4. CloudComposite  tela cheia: upsample bilateral pela profundidade da cena (LinearDepth MRT)
                     cena = cena·T + inscatter (com AP aplicada à nuvem)
```

- **Profundidade da cena:** o MonoGame não lê o *depth buffer*, então use a MRT `LinearDepth` (Single),
  escrita pelos opacos ao lado da cor (ou um pré-passe de profundidade ¼ res, só de terreno e avião).
- **Ordem com a cabine:** em vista de cockpit, desenhe o exterior, as nuvens, e só depois o interior da
  cabine, para que a nuvem nunca fique "na frente" do painel.

### 4.3 Geração de ruído (offline, C#)

- `tools/noisegen` (ou um passo de *first run* com cache em `cache/clouds/*.bin`), com
  `Parallel.For` + `Vector<float>`: 128³ × 4 canais ≈ 8,4 M amostras de Worley com 27 células vizinhas ≈
  poucos segundos.
- **Perlin-Worley** (HZD): `pw = remap(perlin_fbm, worley_fbm − 1, 1, 0, 1)`. Perlin de 3 oitavas e Worley
  invertido (1 − F1) de 3 oitavas, **tileáveis** (período inteiro de células e *wrap* do índice).
  Frequências G/B/A em 2×, 4× e 8× a base.
- Upload com `Texture3D.SetData`, com mips (gere os níveis na CPU) para LOD à distância.

### 4.4 Weather map e camadas METAR

- Cada camada vem do `WeatherSnapshot`: base, topo, tipo, cobertura em oktas (FEW 1–2, SCT 3–4,
  BKN 5–7, OVC 8 → cobertura 0,19/0,44/0,75/1,0) e σ_max derivado do LWC
  (σ = 3·LWC/(2·ρ_w·r_e); LWC 0,5 g/m³ com r_e 8 µm dá σ = 0,094 m⁻¹, visibilidade 42 m; LWC 0,2 g/m³ com
  6 µm dá σ = 0,05 m⁻¹, visibilidade 78 m, coerente com Kunkel e Gultepe no doc 03 §7.1).
- A textura 2D modula a cobertura localmente (células convectivas, buracos em BKN) e guarda o tipo e a
  precipitação. Canais: R = cobertura baixa, G = cobertura média/alta, B = tipo (0 St … 1 Cb),
  A = precipitação/escurecimento da base.
- O *ray march* intersecta a união das cascas esféricas [base_min, topo_max] (curvatura da Terra incluída).
  A cada amostra, a densidade é o máximo (ou a soma saturada) das camadas.
- **Vento:** desloque as coordenadas do ruído por camada com o vento da camada (o vento em altitude vem da
  física) e acrescente um *skew* vertical (o topo adiantado em relação à base).

### 4.5 Perfis por tipo

Altura normalizada dentro da camada `h ∈ [0,1]`. Perfil `P(h) = smoothstep(a, b, h)·(1 − smoothstep(c, d, h))`.
"Erosão" é o peso do ruído de detalhe que corrói as bordas.

| Tipo | Base típica | Espessura | σ_max (m⁻¹) | Cobertura típica | Perfil (a, b, c, d) | Erosão | Notas |
|---|---|---|---|---|---|---|---|
| **St** | 0–600 m AGL | 100–500 m | 0,02–0,05 | 0,9–1 | (0, 0,05, 0,85, 1) | 0,1 | Base plana, topo plano; nevoeiro quando base ≈ 0 |
| **Sc** | 500–2 000 m | 200–800 m | 0,03–0,06 | 0,5–0,95 | (0, 0,10, 0,60, 1) | 0,3 | Rolos e células grandes (escala do ruído 2–4 km) |
| **Cu** (hum./med.) | LCL ≈ 125 m·(T − T_d) | 0,3–2,5 km | 0,05–0,10 | 0,1–0,5 | (0, 0,07, 0,50, 1) | 0,5–0,7 | Base plana (corte duro), topo em couve-flor; *anvil bias* = 0 |
| **TCu/Cb** | 0,5–2 km | até 9–16 km (tropopausa) | 0,05–0,15 | células de 5–20 km | (0, 0,05, 0,85, 1) + bigorna | 0,4 | Bigorna: alarga a cobertura no topo (Nubis 2015, *anvil bias*); base escura, chuva |
| **Ac** | 2–6 km | 0,2–0,7 km | 0,02–0,05 | 0,3–0,8 | (0, 0,15, 0,60, 1) | 0,5 | Células pequenas (escala 300–800 m) |
| **As** | 2–7 km | 1–3 km | 0,01–0,03 | 0,8–1 | (0, 0,10, 0,90, 1) | 0,15 | Liso, ruído de baixa frequência; sol "como vidro fosco" |
| **Ns** | 0,3–3 km | até 3–6 km | 0,04–0,10 | 1 | (0, 0,05, 0,95, 1) | 0,1 | Uniforme, base difusa com chuva (*virga* de densidade decrescente) |
| **Ci/Cs/Cc** | 6–12 km | 0,5–2 km | 10⁻⁴–10⁻³ (τ 0,03–3) | 0,1–1 | — | — | **Camada 2D** (textura fibrosa rolante), não volumétrica; halo de 22° é P2 |

### 4.6 Iluminação

- **Sol na amostra:** `E_sol(h) = E_TOA · T_atm(h, μ_sol)` lido da LUT de transmitância **na altitude da
  amostra**. As nuvens rosadas ao pôr do sol e iluminadas por baixo no crepúsculo saem daí.
- **Transmitância até o sol:** 6 amostras em cone com distâncias crescentes (p.ex. 30, 75, 150, 300, 600,
  1 200 m) usando só o ruído de forma (mip mais grosso), mais uma amostra distante (3 km) para sombras
  de torres altas. Depois `T_l = exp(−σ·Σ)`.
- **Beer–Powder** (HZD): `E = 2·e^(−d)·(1 − e^(−2d))`. O *powder* escurece as bordas vistas contra o sol.
  Module-o pela fase (só longe da direção do sol), como em Nubis 2017.
- **Fase:** HG duplo `p = lerp(HG(μ, −0,3), HG(μ, 0,8), 0,7)`, ou o modelo HG+Draine de Jendersie & d'Eon
  com diâmetro de gota d = 10–20 µm:
  `g_HG = exp(−0,0990567/(d − 1,67154))`, `g_D = exp(−2,20679/(d + 3,91029) − 0,428934)`,
  `α = exp(3,62489 − 8,29288/(d + 5,52825))`, `w_D = exp(−0,599085/(d − 0,641583) − 0,665888)`,
  `p = (1 − w_D)·HG(g_HG) + w_D·Draine(α, g_D)`, com
  `Draine(θ) = (1/4π)·(1−g²)/(1+g²−2g cosθ)^{3/2} · (1 + α cos²θ)/(1 + α(1+2g²)/3)`.
  O HG+Draine dá o *silver lining* e a glória (o halo colorido em volta da sombra do avião sobre a nuvem!)
  de forma plausível.
- **Espalhamento múltiplo por oitavas** (Wrenninge; Hillaire 2016): para i = 0..N−1 (N = 3),
  `L += aⁱ·σ_s·E_sol·exp(−bⁱ·τ_l)·p(μ, cⁱ·g)`, com a = b = c = 0,5. Mantém o interior de nuvens grossas
  claro.
- **Ambiente:** `lerp(E_solo_refletido, E_céu, h_na_camada) · (1 − exp(−σ·dist_ao_topo_estimada))`,
  isotrópico. E_céu vem da irradiância das LUTs (§3.2); a parte de baixo vem do albedo do solo (neve!).
- **AP:** aplique à cor da nuvem a perspectiva aérea na profundidade média ponderada da nuvem.

### 4.7 Esqueleto do *ray march* em `ps_3_0`

```hlsl
float Remap(float v, float l0, float h0, float l1, float h1) { return l1 + (v - l0) * (h1 - l1) / (h0 - l0); }

float CloudDensity(float3 p, float hLayer, float4 weather, float lod, bool detail)
{
    float4 s = tex3Dlod(ShapeSampler, float4(p * ShapeScale + WindOffset, lod));
    float fbm = s.g * 0.625 + s.b * 0.25 + s.a * 0.125;
    float base = Remap(s.r, fbm - 1.0, 1.0, 0.0, 1.0);
    base *= HeightProfile(hLayer, weather.b);                       // tabela §4.5 interpolada por tipo
    float cov = weather.r;
    base = saturate(Remap(base, 1.0 - cov, 1.0, 0.0, 1.0)) * cov;
    if (detail && base > 0.0)
    {
        float3 d = tex3Dlod(DetailSampler, float4(p * DetailScale, lod)).rgb;
        float hf = d.r * 0.625 + d.g * 0.25 + d.b * 0.125;
        hf = lerp(hf, 1.0 - hf, saturate(hLayer * 10.0));          // fios na base, ondas no topo
        base = saturate(Remap(base, hf * ErosionForType(weather.b), 1.0, 0.0, 1.0));
    }
    return base * SigmaMaxForType(weather.b);                       // m^-1
}

float4 PS_CloudMarch(VSOut i) : COLOR0
{
    // tStart/tEnd: interseção com as cascas e com a profundidade da cena (LinearDepth).
    float jitter = BlueNoise(i.Uv, Frame);                          // 64² tileável, rotacionado por frame
    float t = tStart + jitter * StepNear;
    float3 L = 0; float T = 1;
    [loop] for (float k = 0; k < 128; k += 1)
    {
        if (t > tEnd || T < 0.01) break;
        float3 p = RayOrigin + RayDir * t;
        float h; float4 w = WeatherAt(p, h);
        float ds = lerp(StepNear, StepFar, saturate(t / StepBlendDistance));
        float sigma = CloudDensity(p, h, w, t * LodScale, true);
        if (sigma > 0)
        {
            float tauL = LightMarch(p, w);                           // 6 + 1 amostras, só forma
            float3 S = 0;
            [unroll] for (int o = 0; o < 3; o++)
            {
                float a = pow(0.5, o);
                S += a * SunIlluminanceAt(h) * exp(-a * tauL) * Phase(MuSun, a * PhaseG);
            }
            S = S * Powder(sigma, MuSun) + Ambient(h);
            float e = exp(-sigma * ds);
            L += T * (S - S * e);                                   // σ_s = σ_t (albedo ≈ 1): S·σ_s/σ_t = S
            T *= e;
        }
        else ds *= 2.0;                                              // salto em vazio (forma sem detalhe)
        t += ds;
    }
    return float4(L * PreExposure, T);
}
```

Ver o original HZD para o modo "barato até achar nuvem, caro dentro dela". Com `[loop]` o compilador
não desenrola e respeita o limite de 255.

### 4.8 Reprojeção temporal e LOD

- **Opção A (recomendada primeiro):** ¼ da área (½×½) todo frame, com *jitter* de início por *blue noise*
  e acumulação exponencial (α = 0,1–0,2) mais *clamp* AABB de vizinhança 3×3 no espaço YCoCg. O pixel
  anterior vem da reprojeção pela **profundidade média da nuvem** (MRT1) com as matrizes do frame anterior
  em espaço relativo à câmera: some o deslocamento da câmera, calculado em double na CPU.
- **Opção B (HZD):** 1/16 dos pixels por frame em padrão Bayer 4×4. O pixel atualizado faz o *ray march*,
  os outros reprojetam. Em SM3 isso é um `if (BayerIndex(px) == Frame % 16)`, divergência coerente em
  blocos. Usar quando o orçamento apertar.
- **Movimento rápido** (rolagem a 30°/s, nuvem a 50 m): a reprojeção falha. Rejeite o histórico por
  diferença de profundidade (> 10 %) e caia para o valor atual.
- **LOD:** mip do 3D pela distância (`lod = log2(t/StepNear)·0,5`); detalhe desligado além de ~15 km; passo
  crescente (StepNear 20–50 m fora da nuvem, até 300–500 m à distância); máximo de 128 passos; para o
  horizonte a 300+ km visto do cruzeiro, use passos de 1–2 km com ruído de forma só no mip 3–4.

### 4.9 Sombras das nuvens no solo e no avião

- `CloudShadowMap` 512² (`HalfSingle`) ortográfico ao longo do sol, cobrindo ~60×60 km em torno da câmera
  com *snap* ao texel. Cada texel marcha 16 passos pela união das camadas usando **o perfil analítico
  e o weather map** (ruído só do mip grosso) e guarda `T = exp(−τ)`. Atualize ¼ do mapa por frame.
- Terreno, pista e avião multiplicam a luz **direta** do sol por T. A **ambiente** também cai sob
  camadas OVC: use `lerp(1, 0,3, cobertura_acima)` como aproximação, ou a irradiância calculada sob a camada.
- O mesmo valor serve à física: aquecimento e térmicas (doc 03). Mas a física lê o perfil analítico,
  não a GPU.

### 4.10 Voando dentro das nuvens

- Dentro da camada, o raio começa em t = 0 com StepNear ≈ 2–5 m e *jitter*. Com σ ≈ 0,05–0,1 m⁻¹, a
  visibilidade fica em 40–80 m. Limite a marcha a ~8/σ (T < e⁻⁸) para manter o custo.
- O mesmo σ da física (doc 03 §7.1). Ao entrar, a AP e a névoa devem convergir para a mesma resposta
  visual (sem "pulo" na transição entre o *ray march* e a névoa analítica).
- **Luzes do próprio avião dentro da nuvem:** strobes e beacon iluminando a névoa a cada flash são uma
  pista visual icônica. Some um termo de luz pontual dentro do *ray march* só quando a câmera está na
  nuvem (≤ 4 luzes, `I/d²·phase·T`). Os faróis de pouso formam um feixe volumétrico: integral analítica
  de espalhamento simples de um *spot* em meio homogêneo, como em Sun et al. 2005, *A Practical Analytic
  Single Scattering Model for Real Time Rendering*.
- Gotas e chuva no para-brisa: P2+ (fase de clima).

### 4.11 Orçamento e o que cabe

| Item | Custo estimado (GPU média, 1080p) | Prioridade |
|---|---|---|
| Ruído 3D + weather map + camadas METAR | 8,3 MiB VRAM | P2 |
| Marcha ¼ res, 64–128 passos, 6 amostras de luz | 1,5–4 ms (com saltos em vazio e término antecipado) | P2 |
| Reprojeção + composição | 0,3 ms | P2 |
| Shadow map de nuvem amortizado | 0,1 ms | P2 |
| Cirrus 2D | 0,1 ms | P2 |
| Voxels estilo Nubis³ | inviável em SM3/sem compute | — |

---

## 5. Materiais, reflexões, sombras e oclusão

### 5.1 Regras gerais

- Dielétricos: F0 = 0,04 (n ≈ 1,5), com água 0,02 (n = 1,33). O albedo **linear** fica entre 0,02 e 0,9
  (sRGB 8 bits ≈ 40–243). Carvão ≈ 0,04 é o mais escuro natural; neve fresca, 0,8–0,9 o mais claro
  (Lagarde & de Rousiers 2014, *Moving Frostbite to PBR*,
  <https://seblagarde.wordpress.com/wp-content/uploads/2015/07/course_notes_moving_frostbite_to_pbr_v32.pdf>;
  Lagarde 2011, <https://seblagarde.wordpress.com/2011/08/17/feeding-a-physical-based-lighting-mode/>).
- Metais: albedo = F0 (sRGB ~180–255), sem difuso. Valores intermediários de `metallic` só em transições.
- Albedos de **banda larga** da literatura de clima (grama 0,25) incluem o infravermelho próximo. No
  **visível**, a vegetação é muito mais escura (0,05–0,12), porque reflete forte no NIR. Use valores
  visíveis.
- Inclua no `ModelMaterial` um modo de validação ("PBR validator") que pinta de vermelho pixels com albedo
  fora de [0,02; 0,9] em dielétricos.

### 5.2 Tabela de valores (linear; sRGB 8 bits entre parênteses)

| Material | Base color (linear) | Metallic | Roughness | Observações |
|---|---|---|---|---|
| Pintura branca brilhante (PU, nova) | 0,80–0,85 (231–237) | 0 | 0,12–0,25 | Brilho de 85–90 GU a 60°; TiO₂ ~0,85 no visível |
| Branca envelhecida/suja | 0,60–0,70 (203–218) | 0 | 0,30–0,45 | Sujeira por trás de APU, saídas de dreno e trilhos de flap |
| Cinza "Boeing grey" (barriga) | 0,30–0,45 (149–177) | 0 | 0,25–0,40 | |
| Tinta prata metálica | 0,55–0,65 | 0,7–1,0 | 0,30–0,40 | Idealmente *clear coat* (F0 0,04, r 0,05–0,1) sobre base metálica |
| Alumínio nu polido (Alclad) | F0 (0,913; 0,922; 0,924) | 1 | 0,10–0,20 | F0 de Hoffman / RTR4 |
| Alumínio nu escovado/oxidado | F0 ~(0,85; 0,86; 0,87) | 1 | 0,35–0,55 | Bordos de ataque e carenagens do motor |
| Titânio (escapamento) | F0 (0,542; 0,497; 0,449) | 1 | 0,3–0,5 | Bronzeado/azulado pelo calor em P2 |
| Libré azul escuro (ex.: sRGB 0,32,91) | (0; 0,0144; 0,105) | 0 | 0,15–0,25 | Sempre converta pela EOTF sRGB exata |
| Libré vermelho (sRGB 200,16,46) | (0,578; 0,005; 0,027) | 0 | 0,15–0,25 | |
| Libré amarelo (sRGB 255,205,0) | (1,0 → limitar 0,9; 0,61; 0) | 0 | 0,15–0,25 | Limite o canal a 0,9 |
| Borracha (pneu) | 0,02–0,03 (39–48) | 0 | 0,70–0,85 (banda de rodagem gasta 0,9) | |
| Vidro/para-brisa | transmissão 0,70–0,85 (laminado, filme de aquecimento) | 0 | 0,0–0,05 | F0 0,04; mistura **premultiplicada** em HDR (abaixo) |
| Asfalto novo | 0,04–0,05 (56–63) | 0 | 0,85–0,95 | LBNL: novo ~5 % |
| Asfalto envelhecido | 0,10–0,18 (89–118) | 0 | 0,8–0,9 | LBNL: 10–20 %; TDZ com borracha 0,03–0,05 |
| Concreto novo | 0,35–0,45 (160–177) | 0 | 0,8–0,9 | LBNL: novo 30–50 % (banda larga) |
| Concreto envelhecido | 0,20–0,30 (124–149) | 0 | 0,85–0,95 | LBNL: 20–35 % |
| Tinta de pista branca | 0,60–0,75 | 0 | 0,6–0,7 | Microesferas: termo retrorrefletivo para faróis à noite (P2) |
| Grama verde (visível) | ~(0,06; 0,10; 0,035) | 0 | 0,8–1,0 | Banda larga 0,25; a `GroundPlane` atual está plausível |
| Grama seca | ~(0,18; 0,16; 0,08) | 0 | 0,9 | |
| Floresta (dossel visto de cima) | ~(0,03; 0,05; 0,02) coníferas; ~(0,05; 0,08; 0,03) folhosas | 0 | 0,9–1,0 | Em mapas de satélite o valor vem da imagem: calibre o Sentinel-2 para refletância |
| Solo exposto / terra | 0,12–0,20 | 0 | 0,9 | |
| Água | difuso ~0,01–0,02 | 0 | 0,02–0,2 conforme o vento (Cox–Munk: σ² = 0,003 + 0,00512·U₁₀) | F0 0,02; reflexo de Fresnel do céu domina |
| Neve fresca | 0,80–0,90 | 0 | 0,6–0,9 | Neve velha 0,5–0,7 |

Fontes: <https://heatisland.lbl.gov/coolscience/cool-pavements> (asfalto/concreto),
<https://en.wikipedia.org/wiki/Albedo>, <https://physicallybased.info/>, tabelas de F0 de metais de
*Real-Time Rendering* 4ª ed. e Hoffman (SIGGRAPH PBS course).

**Vidro em HDR:** `BlendState` com `ColorSourceBlend = One`, `ColorDestinationBlend = InverseSourceAlpha`
(premultiplicado). O shader devolve `rgb = especular_refletido + emissivo`, com
`alpha = 1 − (1 − F)·T_vidro`. Assim o reflexo do céu no para-brisa não é atenuado pelo alpha, como é hoje.

### 5.3 Reflexões: IBL com cubemap do céu

- `EnvironmentProbe`: `RenderTargetCube` de 128², `HalfVector4`, com mips, centrado no avião. Renderiza
  sky-view + sol (com o disco reduzido/limitado para não gerar *fireflies*) + nuvens (passe barato de ¼) +
  hemisfério inferior com a cor média do terreno (do mapa de cobertura) e AP. **Uma face por frame**
  (6 frames por ciclo, ~0,1 ms/face) e um re-render completo quando a hora ou o clima saltam.
- **Pré-filtragem GGX** por *importance sampling* com *filtered importance sampling* (lê mips da origem,
  Křivánek & Colbert 2008): mips 128 → 64 → 32 → 16 → 8 para rugosidade 0, 0,25, 0,5, 0,75, 1;
  32–64 amostras por texel em `[loop]`.
- **Difuso:** SH de ordem 2 (9 coeficientes) a partir da sky-view (passe 9×1) ou o mip de 8² (aproximação
  boa para céu suave).
- **Split-sum:** em vez da LUT DFG 2D, a aproximação analítica de Karis/Lazarov (*EnvBRDFApprox*), suficiente
  em SM3 (Karis 2013, *Real Shading in Unreal Engine 4*,
  <https://cdn2.unrealengine.com/Resources/files/2013SiggraphPresentationsNotes-26915738.pdf>).
- **Oclusão especular** (Lagarde 2014): `so = saturate(pow(NdotV + ao, exp2(-16*roughness - 1)) - 1 + ao)`.
  **Oclusão de horizonte** para *normal maps*: `h = saturate(1 + 1.1*dot(r, nGeom)); spec *= h*h`.
- Resultado esperado: a fuselagem branca reflete a faixa clara do horizonte, a barriga reflete o asfalto
  ou a grama, e o alumínio nu ganha caráter.

### 5.4 Sombras: da planar às CSM

**Correção P0 da sombra planar (custo zero):** a sombra deve remover só a luz direta. Para a pista e a
grama (albedo ρ, normal para cima), a fração restante é

```
k = E_amb / (E_amb + E_sol·max(0, n·l))        (por canal, calculado na CPU a cada frame)
```

Desenhe a sombra com *blend* multiplicativo (`ColorSourceBlend = Zero`, `ColorDestinationBlend =
SourceColor`) e o PS devolvendo k (o estêncil atual continua evitando a dupla contagem). Ao meio-dia k ≈
0,15–0,25; com o sol a 5°, ≈ 0,8; encoberto, ≈ 1. A AP sobre a sombra fica levemente errada (escurece também o
*in-scatter*), o que é desprezível a curta distância.

**P1: shadow map dedicado ao avião** (`AircraftShadowMap`): ortográfico do sol, ajustado à esfera envolvente
(737 MAX 8: ~40 m de comprimento → raio ~22 m) em 2048² `Single` (profundidade linear como cor, já que o
MonoGame/SM3 não amostra profundidade com comparação de forma portável). Isso dá **~2,2 cm/texel**:
auto-sombreamento da asa sobre a fuselagem, do motor sobre a asa, da porta e do trem. Também projeta no
solo. PCF manual de 8–12 *taps* Poisson girados por ruído (IGN), *bias* por inclinação mais *normal offset* de
1–2 texels. Precisa da passagem `ShadowDepth` com skinning (a asa flexiona!).

**P1/P2: CSM para o mundo** (terreno, prédios, árvores): 3 cascatas de 2048² num atlas `Single` de
6144×2048 (ou 4096²), com separações em ~[0,3–150 m], [150–1 500 m], [1,5–12 km], estabilizadas (esfera
envolvente + *snap* ao texel) para não cintilar. Além de 12 km: sombras de relevo pré-computadas por tile
(*horizon map*: ângulo do horizonte em 8–16 azimutes, gerado pelo `tools/worldgen`), boas para
montanhas ao pôr do sol. A **sombra das nuvens** (§4.9) multiplica tudo.

Log-depth: os passes de sombra usam projeção ortográfica e profundidade linear. Não precisam de log.

### 5.5 Oclusão ambiente

- **Avião:** AO *bakeado* no pipeline do Blender (já reprodutível), como **atributo de vértice**
  `COLOR_0` (glTF) para não depender de UVs. Peças móveis com AO própria e um termo dinâmico simples para
  as superfícies de comando.
- **Contato avião–solo:** um *decal* elíptico suave de AO sob a fuselagem e sob cada roda (oclusão do céu
  pelo avião). Barato e muito eficaz no taxiamento.
- **SSAO/GTAO** de meia resolução: só P2, e restrito à cabine. O exterior de um simulador ganha pouco.

### 5.6 Anti-aliasing especular

Com MSAA ausente no P0, a cintilação especular é o pior serrilhado. Use a rugosidade geométrica de
Kaplanyan 2016 / Tokuyoshi & Kaplanyan 2019
(<https://www.jp.square-enix.com/tech/library/pdf/ImprovedGeometricSpecularAA.pdf>):

```hlsl
float3 dndu = ddx(n), dndv = ddy(n);
float variance = 0.25 * (dot(dndu, dndu) + dot(dndv, dndv));
float kernel = min(2.0 * variance, 0.18);
float a2 = saturate(a * a + kernel);          // a = roughness²
```

---

## 6. Luzes noturnas

### 6.1 Luzes do avião: FAR 25.1385–25.1401

Ângulos diedros (§25.1387): **L** = 0–110° à esquerda do eixo (vermelha), **R** = 0–110° à direita (verde) e
**A** = 140° para trás (branca, 110–180° de cada lado).

**Intensidade mínima no plano horizontal** (§25.1391, <https://www.law.cornell.edu/cfr/text/14/25.1391>):

| Luz | Ângulo a partir da frente | Mínimo (cd) |
|---|---|---|
| Posição dianteira (vermelha L / verde R) | 0–10° | 40 |
| | 10–20° | 30 |
| | 20–110° | 5 |
| Posição traseira (branca, A) | 110–180° | 20 |

**Fração mínima em planos verticais** (§25.1393, <https://www.law.cornell.edu/cfr/text/14/25.1393>):
0° 1,00; 0–5° 0,90; 5–10° 0,80; 10–15° 0,70; 15–20° 0,50; 20–30° 0,30; 30–40° 0,10; 40–90° 0,05.

**Máximo na sobreposição** (§25.1395, <https://www.law.cornell.edu/cfr/text/14/25.1395>): área A
(10–20° além da fronteira) 10 cd (verde em L, vermelha em R) ou 5 cd (dianteiras em A, traseira em L/R); área
B (> 20°) 1 cd. Exceção de §25.1389(b)(3): com pico > 100 cd, sobreposição ≤ 10 % (A) e ≤ 2,5 % (B) do pico.

**Cores** (§25.1397, <https://www.law.cornell.edu/cfr/text/14/25.1397>): vermelho de aviação
y ≤ 0,335, z ≤ 0,002; verde x ≤ 0,440 − 0,320y, x ≤ y − 0,170, y ≥ 0,390 − 0,170x; branco 0,300 ≤ x ≤
0,540 com limites em y. Em RGB linear Rec.709, **normalizado para Y = 1** (a intensidade em cd fixa a
luminância e a cor só distribui): vermelho ≈ (4,4; 0,10; 0,05), verde azulado ≈ (0; 1,05; 1,2), branco LED
~5000 K ≈ (1,05; 0,99; 0,90), amarelo de aviação ≈ (1,6; 0,92; 0). Valores aproximados, derivados das
cromaticidades; calcule-os na CPU a partir de xy.

**Anticolisão** (§25.1401, <https://www.law.cornell.edu/cfr/text/14/25.1401>): vermelho ou branco de aviação;
cobertura de ±75° na vertical; **frequência efetiva de 40–100 ciclos/min** (até 180 na sobreposição);
**intensidade efetiva mínima**: 0–5°: 400 cd; 5–10°: 240; 10–20°: 80; 20–30°: 40; 30–75°: 20.
Intensidade efetiva de Blondel–Rey: `I_e = ∫I dt / (0,2 + t₂ − t₁)`. Consequência: um pulso retangular
de 10 ms precisa de pico ≥ 400·0,21/0,01 ≈ **8 400 cd**; um de 50 ms, ≥ 2 000 cd. Strobes reais têm
picos de milhares de cd.

**Render de flashes mais curtos que um frame** (10 ms < 16,7 ms): no frame do flash, emita a luz com
intensidade média no frame `I_frame = ∫I dt / Δt_frame`. Assim a energia percebida (e o bloom) não depende do
FPS. Um *afterglow* de 1 frame com 30 % ajuda a 30 fps.

**No pacote, não no motor** (regra do CLAUDE.md): componente `lights` no JSON do avião, por exemplo

```json
{ "type": "light", "id": "strobe_left_wingtip", "kind": "anticollision", "color": "aviationWhite",
  "position_m": [-18.0, -17.9, 0.2], "axis": [0, -1, 0],
  "distribution": "far25.1401", "peak_cd": 3000, "pulse_ms": 30,
  "pattern": { "period_s": 1.2, "flashes": [0.0] },   "variable": "lights.strobe" }
```

O padrão de flashes (Boeing tipicamente um flash por ciclo nos strobes brancos, beacon vermelho em cima e
embaixo da fuselagem) é **dado do pacote**. Verifique no AMM do 737 (cap. 33) e use a faixa legal de 40–100
por minuto como limite de validação no carregador.

**Faróis:** a regra (§25.1383) não fixa intensidade. Valores de engenharia (confirmar com o fabricante do
conjunto): farol de pouso PAR-64 de 600 W ou LED equivalente, pico ~3–6×10⁵ cd, feixe ~±5–6°; táxi
~3–6×10⁴ cd, feixe ~±15–20° horizontal; *runway turnoff* ~2–4×10⁴ cd, apontados 35–55° para os lados;
logo e inspeção de asa ~10³ cd. Estimativa pelo fluxo: `I_pico ≈ Φ_feixe/Ω_feixe` (8 000 lm em feixe de
10° (Ω ≈ 0,024 sr) dão ≈ 3,3×10⁵ cd).

Os faróis **iluminam superfícies**: até 6 *spot lights* do avião no `ShadePbr` (pouso ×2–4, táxi,
*turnoff* ×2), com cone `smoothstep` e atenuação `I(θ)/d²`, além da sombra do *spot* (P2). A pista
iluminada pelo farol a 300 m: E = 3×10⁵/300² ≈ 3,3 lux → L ≈ 0,1·3,3/π ≈ 0,1 cd/m² no asfalto, visível com
exposição noturna.

### 6.2 Luzes de pista (FAA AC 150/5345-46E; ICAO Annex 14 Vol. I cap. 5 / Apêndice 2)

**Intensidade média mínima no feixe principal (candela)**, AC 150/5345-46E, Tabelas 1–3
(<https://www.faa.gov/documentLibrary/media/Advisory_Circular/150-5345-46E.pdf>):

| Tipo | Uso | Feixe principal H × V (elipse) | Branco | Amarelo | Verde | Vermelho | Azul |
|---|---|---|---|---|---|---|---|
| L-850A | Eixo de pista (embutida) | ±5° × 0,2–9° | 5 000 | | | 750 | |
| L-850B | TDZ (embutida, *toe-in*) | −1 a 9° × 2–9° | 5 000 | | | | |
| L-850C | Borda (embutida) | −2 a 9° × 0,2–7° | 10 000 | 5 000 | 3 300 | 1 500 | |
| L-850D/E | Cabeceira (verde) / fim (vermelho) | ±6° × 0,2–4,7° etc. | | | 3 300–5 000 | 2 500 | |
| **L-862** | Borda elevada HIRL | −2 a 9° × 0–7° (10 %: −4 a 11° × −2,5 a 9,5°) | **10 000** | 5 000 | 2 500 | 2 000 | |
| L-862E | Cabeceira/fim elevada | ±6° × 0,2–4,7° | | | 3 200 | 2 500 | |
| L-861 | Borda MIRL (omni) | 2–10° vertical | 75 (média 125) | 37 | 28 | 3 | |
| L-852C | Eixo de taxiway (estreito) | ±3,5° × 1–8° | | 200 | 200 | | |
| L-852D | Eixo de taxiway (largo) | ±30° × 1–10° | 150 | 100 | 100 | | |
| L-861T | Borda de taxiway (omni) | 0–6° | | | | | 2 |

Notas da AC: todos os pontos no feixe principal ≥ 50 % da média; a curva de 10 % é concêntrica; L-862 exige
50 cd omnidirecional até 15° (para circulação). As razões de cor (Y≈50 %, G≈25–33 %, R≈15–20 % do branco)
são as perdas dos filtros. Os valores ICAO do Apêndice 2 do Annex 14 são equivalentes em ordem de grandeza
(borda HI ≈ 10 000 cd, eixo e TDZ ≈ 5 000 cd, ALS central ≈ 20 000 cd). O Annex 14 não é público:
**conferir as figuras A2-1 a A2-23 antes de fixar os valores**.

**Geometria e cores (Annex 14 / FAA AC 150/5340-30):**
- **Borda:** branca, espaçamento ≤ 60 m; em pista por instrumentos, **amarela nos últimos 600 m** (ou no
  último terço). *Toe-in* e elevação de feixe de ~3,5° (L-862).
- **Eixo:** espaçamento de 15 m (CAT II/III) ou 30 m; branca até 900 m do fim, **vermelha e branca
  alternadas de 900 a 300 m**, **vermelha nos últimos 300 m**.
- **TDZ:** barretas brancas da cabeceira até 900 m, a cada 30 ou 60 m.
- **Cabeceira:** verde (para o lado da aproximação); **fim de pista:** vermelho (para dentro da pista).
- **ALS:** CAT I (Calvert) com barretas centrais a cada 30 m por 900 m e barra transversal a 300 m;
  CAT II/III com fileiras laterais vermelhas nos 270 m internos. FAA ALSF-2/MALSR com flashes sequenciais
  ("coelho") a **2 flashes/s** varrendo em direção à cabeceira.
- **PAPI** (AC 150/5345-28H, <https://www.faa.gov/documentLibrary/media/Advisory_Circular/150-5345-28H.pdf>):
  4 unidades à esquerda, branco em cima e vermelho embaixo, **transição ≤ 3′ de arco** no centro do feixe
  (≤ 5′ nas bordas). Para rampa de 3°, ajustes de **3°30′, 3°10′, 2°50′, 2°30′** (a unidade mais perto
  da pista com o ângulo maior). Intensidade conforme a Figura 3-1 (ordem de 10⁴ cd no branco); à noite
  ~5 % ou 20 % do valor diurno (§3.3.8). O shader avalia o ângulo de elevação do olho em relação a cada
  unidade e mistura branco e vermelho com `smoothstep` numa largura de 3′. Esse é o ponto em que a precisão
  importa.
- **Brilho noturno:** o ATC opera os circuitos em passos (5 passos em HIRL). À noite usam-se passos baixos,
  da ordem de 1–25 % do máximo. O máximo é para o dia ou baixa visibilidade. O passo deve ser uma variável do
  aeroporto, ligada à visibilidade.

O gerador procedural (`WORLD_DATA.md` §3) produz `RunwayLightInstance` (posição em double, eixo, tipo,
cor, fase do sequenciador) na camada **World** (sem MonoGame). O Engine só renderiza.

### 6.3 Luzes de cidade (OSM + VIIRS)

- **Perto (< 5–10 km):** pontos ao longo das vias `highway=*` do OSM, com espaçamento ~25–40 m
  (primária/secundária) ou 30–50 m (residencial). Postes de 10–25 klm (~1–3×10³ cd para baixo, ~10² cd
  vistos de lado). Cor: sódio HPS ~2 000–2 100 K (laranja) ou LED 3 000–4 000 K. A mistura é um
  parâmetro regional (o Brasil migra rápido para LED).
- **Longe:** textura emissiva por tile (camada noturna), calibrada pelo **VIIRS Black Marble** da NASA
  (<https://blackmarble.gsfc.nasa.gov/>). A radiância é dada em nW·cm⁻²·sr⁻¹; ordem de grandeza: 1
  nW·cm⁻²·sr⁻¹ ≈ 10⁻⁵ W·m⁻²·sr⁻¹ × ~300–400 lm/W (espectro de lâmpada) ≈ 3–4×10⁻³ cd/m². Centros
  urbanos de 30–100 nW dão ~0,1–0,4 cd/m² de luminância média vista de cima, coerente com ruas de 0,5–2
  cd/m² cobrindo ~20 % da área.
- Janelas de prédios (OSM `building:levels`) como emissivo esparso: P2.

### 6.4 Renderização: *sprites* fotométricos

Para uma fonte não resolvida, o que o olho e a câmera medem é a **iluminância na pupila** `E = I(θ,φ)·T(d)/d²`. O *sprite*
só precisa entregar essa energia; o halo vem do bloom (PSF).

```hlsl
// VS por instância (posição relativa à câmera já em float; I e cor normalizada vêm de textura de instâncias).
float E = Intensity(dirFromLightToEye) * Transmittance(d) / (d * d);    // lux
float r_px = max(1.5, PhysicalRadius / d / PixelAngle);                 // lâmpadas próximas viram discos reais
// PS: gaussiana normalizada para integrar 1 sobre o footprint:
float k = exp(-dot(q, q) * 2.0) / (0.5 * PI * r_px * r_px);             // q = offset/r_px
float3 L = Color * E / PixelSolidAngle * k * PreExposure;               // cd/m², blend aditivo
```

- `Intensity()` é a distribuição do tipo de luz: elipse do feixe principal da tabela §6.2 com queda
  gaussiana até a curva de 10 %, ou os setores da FAR §6.1.
- **Transmitância:** a T(d) da AP (ou analítica Koschmieder com β do clima) é essencial. Na neblina, a
  borda de pista some com distância física, igual ao RVR. Para RVR, use o mesmo β e o limiar de iluminância
  do olho de Allard (~10⁻⁶·⁸ lux à noite, ~10⁻⁴ de dia).
- **Halo de neblina:** com profundidade óptica de espalhamento τ_s = β_s·d, uma fração `1 − e^(−τ_s)` da
  energia vai para um núcleo largo (APSF de Narasimhan & Nayar 2003,
  <https://www.cs.cmu.edu/~ILIM/publications/PDFs/NN-CVPR03.pdf>). Implemente como um segundo
  *sprite* largo (raio angular ∝ √τ_s, poucos graus) com essa energia.
- **Oclusão:** teste de profundidade contra a cena (o *sprite* fica no ponto) mais as nuvens (multiplicar
  pela transmitância da nuvem amostrada na profundidade). Sem *occlusion query* por luz.
- **Escala:** milhares de luzes de pista e dezenas de milhares de postes cabem como *quads* estáticos por
  tile (4 vértices por luz, VB fixo, sem instancing por *draw call*). O MonoGame tem
  `DrawInstancedPrimitives` em GL, mas um VB estático é mais simples e portável.
- **Exemplo de checagem:** borda HIRL a 10 % (1 000 cd) a 2 km dá E = 2,5×10⁻⁴ lux, ou ~320 cd/m² num pixel
  em 1080p. Com exposição noturna (L_max ≈ 1–10 cd/m²) satura e floresce, como no real. O mesmo poste
  ao meio-dia (L_max ≈ 4×10⁴) é invisível, também como no real.

---

## 7. Pós-processamento

### 7.1 Bloom

- **Física:** a dispersão do olho/lente (PSF) é aplicada em toda a imagem, **sem limiar**. O *bloom* é uma
  mistura pequena: `cena = lerp(cena, bloom, 0,03–0,06)`.
- **Algoritmo:** a cadeia de Jimenez 2014 (*Next Generation Post Processing in Call of Duty: Advanced
  Warfare*, <https://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare/>):
  *downsample* de 13 *taps* (com **média de Karis** só no primeiro nível, contra *fireflies*), 6 mips
  `HalfVector4`, *upsample* tenda 3×3 somando os níveis. O *dual filter* de Bjørge (ARM, SIGGRAPH 2015,
  <https://community.arm.com/cfs-file/__key/communityserver-blogs-components-weblogfiles/00-00-00-20-66/siggraph2015_2D00_mmg_2D00_marius_2D00_slides.pdf>,
  5 *taps* para baixo e 8 para cima) é a alternativa mais barata. Custo ≈ 0,3–0,5 ms em 1080p.
- Os pesos por mip formam a PSF: mais energia nos mips pequenos dá o "véu" das luzes à noite.
  Opcional: um núcleo estrelado (*glare* de difração, Spencer et al. 1995) só para fontes muito fortes
  (sol, faróis apontados para a câmera).

### 7.2 Lens flare com *occlusion query*

- `OcclusionQuery` no MonoGame: desenhe um *quad* do tamanho do disco solar com teste de profundidade
  (cor desligada) e leia `PixelCount` no frame seguinte (`IsComplete`). Divida pela área esperada para obter
  a fração visível (0–1) e suavize em ~50 ms.
- **Quando usar:** só nas **câmeras externas** ("câmera de *spotter*"): *ghosts* ao longo da reta
  sol→centro (6–8 *sprites* com tons e tamanhos diferentes) e *starburst* de 6 ou 12 lâminas.
  **Na cabine (olho), sem ghosts**: só bloom, véu de ofuscamento e uma textura de sujeira/riscos no
  para-brisa iluminada pelo sol (espalhamento real do vidro). É o que mais "vende" o sol baixo de frente.
- A intensidade é proporcional a `E_sol·visível·exposure` (passa pela pré-exposição), então não dispara
  à noite nem com névoa.

### 7.3 Motion blur, DoF, grão, vinheta

| Efeito | Recomendação | Motivo |
|---|---|---|
| Motion blur de câmera | **Desligado na cabine** (o olho não "borra" com o *shutter*); opcional nas câmeras externas (*shutter* 1/60–1/125 "estilo foto de spotter") | Reconstrução por profundidade + `ViewProj` anterior em espaço relativo, 8 amostras |
| Motion blur por objeto | Não. Rodas e fan do motor: material de "disco borrado" que entra acima de certa rotação (N1) | Barato e sem vetores de movimento |
| Profundidade de campo | Não (só modo foto) | Simulador = olho focado ao infinito |
| Grão de filme | Não | Esconde detalhe; o *dither* já resolve o *banding* |
| Vinheta | Sutil (≤ 0,15 stop) só nas câmeras externas | Na cabine não |
| Aberração cromática | Não | |

### 7.4 Anti-aliasing

| Técnica | Viabilidade aqui | Recomendação |
|---|---|---|
| MSAA 4× no backbuffer | Funciona hoje, mas só com tonemap no shader (o que se quer abandonar) | — |
| MSAA 4× em RGBA16F | **Quebrado no MonoGame GL 3.8.4.1** (renderbuffer RGBA8) | P1: corrigir no MonoGame (PR) e usar tonemap reversível no *resolve* |
| **SMAA 1x** (<https://github.com/iryoku/smaa>, MIT, tem caminho DX9/SM3) | OK: 3 passes, texturas *area/search* pré-computadas | **P0/P1 padrão** depois do tonemap |
| FXAA 3.11 (<https://developer.download.nvidia.com/assets/gamedev/files/sdk/11/FXAA_WhitePaper.pdf>) | OK, 1 passe | Opção "baixa" |
| TAA | Possível, mas exige vetores de movimento (asa flexível com *skinning*, superfícies animadas) e há *ghosting* em luzes pontuais | Não por enquanto; só a acumulação temporal interna das nuvens |
| *Specular AA* | OK (§5.6) | Sempre |
| Linhas finas (antenas, cabos, pistas distantes) | Rugosidade mínima e espessura mínima de 1 px (luzes já têm 1,5 px mínimo) | Sempre |

---

## 8. Plano de implementação priorizado

Convenções: dados e física em `WingSim.Environment`/`WingSim.World` (sem MonoGame); GPU em
`WingSim.Engine.Graphics.*`; shaders em `src/WingSim.Game/Content/Shaders/`. Hot paths sem alocação.
Testes em `tests/WingSim.Tests`.

### P0: fundação de cor (sem isto o resto não vale) · ~1–2 semanas

| Item | Projeto | Verificação |
|---|---|---|
| **`HdrPipeline`** (`Engine/Graphics/Post/HdrPipeline.cs`) | Possui `SceneColor` (HalfVector4, Depth24Stencil8, **sem MSAA**) e `LinearDepth` (Single, MRT); `BeginScene()`/`EndScene()`; recria no *resize*. `WingSimGame.Draw` passa a desenhar nele e depois chama `PostProcessor.Apply()` | Captura PNG idêntica em cena média e sem *banding* no céu |
| **`PostProcess.fx`** | `PS_Final`: `color · ExposureRatio` → `mul(color, WhiteBalance)` → AgX (ou Neutral) → sRGB/dither. Técnicas `Luminance`, `Adapt`, `Final`, `FalseColorEv` | Modo `--debug-ev` mostra EV coerente com §2.2 |
| Remover `ToneMap` de `Model.fx`/`Sky.fx` | Saída `float4(hdr * PreExposure, a)`; `Common.fxh` ganha `PreExposure` e perde `Exposure` | Mesma aparência em cena diurna (± ajuste de EC) |
| **Unidades fotométricas** | `AtmosphericScattering.SunIntensity = 128000` (lux); `SkyLighting` gera a LUT com E = 1 e escala; `NightAmbient` substituído por airglow + estrelas + lua (até o P1, constante de 2×10⁻⁴ cd/m²) | Teste: iluminância horizontal em 30°/0°/−6° dentro das faixas de §3.8 |
| **`ExposureController`** (`Engine/Graphics/Post`) | Estimativa analítica na CPU → `PreExposure`; RT 1×1 de adaptação na GPU com τ assimétrico e EC(EV); limites [−6, 17] EV | Passagem pista → túnel escuro (ou noite) adapta em segundos; a noite continua escura |
| Vidro premultiplicado | `ModelRenderer.DrawPass(transparent)` com o novo `BlendState`; `Model.fx` com `PS_Glass` | Reflexo do céu no para-brisa visível por fora com sol baixo |
| **Correção da sombra planar** | `DrawShadow` com *blend* multiplicativo e fator `k` por canal calculado em `SkyLighting` | Ao meio-dia a sombra no asfalto tem ~20 % da luminância do lado iluminado (medir no modo EV: −2,3 stops) |
| **Disco solar** correto (§3.5) | Raio 0,2666°, radiância E/Ω, *limb darkening*, `min(…, 60000)` | Disco com ~10 px de diâmetro em 55°/1080p (era ~20 px) |
| AA pós | FXAA 3.11 no LDR (SMAA 1x logo depois) + *specular AA* em `ShadePbr` | Bordas da fuselagem contra o céu e cintilação especular sob controle |

### P1: luz e céu físicos, luzes, sombras (fase 1 do ROADMAP) · ~4–8 semanas

| Item | Projeto | Verificação |
|---|---|---|
| **`AtmosphereLuts`** + `AtmosphereLuts.fx` + `Atmosphere.fxh` | Transmitância, MS, sky-view e atlas AP (MRT) conforme §3.2/§3.4. `AtmosphereParameters` em Environment (Rayleigh, Mie de visibilidade do clima, ozônio em DU, albedo do solo). `SkyRenderer` passa a amostrar a sky-view; `ApplyAtmosphere` passa a amostrar o atlas AP | Comparar com a demo de Bruneton/UE SkyAtmosphere nos mesmos parâmetros; nascer do sol, *blue hour*, Cinturão de Vênus; FL350: horizonte nítido a −3,3° |
| AP para terreno distante | `D_max` dinâmico + fallback por vértice (VTF) | Montanha a 150 km: contraste e cor plausíveis contra foto (Andes/Serra do Mar a partir de cruzeiro) |
| **Céu noturno** | `Environment/Celestial/MoonPosition.cs`, `StarCatalog.cs` (BSC5 binário), `Sidereal.cs` (GMST compartilhado com `SunPosition`), `Engine/Graphics/CelestialRenderer.cs` + `Celestial.fx` (estrelas como *quads* fotométricos, lua com Lommel–Seeliger e *earthshine*) | Testes: Meeus 47.a para a lua; posição de Sirius/Órion numa data e local conhecidos contra o Stellarium; fase correta; visibilidade de m = 6 só em céu escuro |
| Luar | Segunda direcional em `Common.fxh` (`MoonDirection`, `MoonIlluminance`); sky-view noturna com a lua como fonte | Lua cheia: 0,2–0,3 lux horizontal com a lua alta |
| **Mesópico** | No `PS_Final` (§2.6) | A cena de lua cheia fica azulada e dessaturada sem mudar a luz |
| **Bloom** | `BloomRenderer` + `Bloom.fx` (COD AW, 6 mips) | Luzes de pista à noite com halo; sem *fireflies* |
| **Luzes do avião** | Componente `light` no pacote (Sdk/Aircraft: tipo, posição, eixo, distribuição FAR, cor de aviação, padrão de flash, variável do barramento); `Engine/Graphics/Lights/LightSpriteRenderer.cs` + `LightSprites.fx`; até 6 *spots* em `ShadePbr` | Validação no carregador: intensidades ≥ FAR 25.1391/1401 e frequência de 40–100/min; captura noturna de táxi |
| **Luzes de pista** | `World/Airports/RunwayLightingGenerator.cs` (layout ICAO §6.2) → `RunwayLightInstance[]`; render pelo mesmo `LightSpriteRenderer`; PAPI com transição de 3′ | Aproximação a 3°: PAPI com 2 brancas e 2 vermelhas na rampa; a 3,5°, 3 e 1; eixo vermelho/branco nos últimos 900 m |
| **Shadow map do avião** | `Engine/Graphics/Shadows/AircraftShadowMap.cs` + `Shadow.fx` (com skinning); substitui a sombra planar | Auto-sombra do motor na asa ao entardecer; sombra do trem na pista |
| **IBL** | `EnvironmentProbe` (`RenderTargetCube`, 1 face/frame, GGX *prefilter*, SH9) + `EnvBRDFApprox` + oclusão especular | Esfera de teste cromada e branca ao lado do avião: horizonte refletido coerente |
| AO de vértice | Blender: *bake* de AO para `COLOR_0`; `VertexSkinned`/`VertexPositionNormalPacked` ganham cor | Poços do trem e junção asa-fuselagem escurecidos |
| MSAA HDR | PR ao MonoGame (internal format do RT multisample conforme `SurfaceFormat`) + tonemap reversível | Bordas sem serrilhado com sol de frente |

### P2: nuvens e acabamento (fase 2 do ROADMAP) · ~6–10 semanas

| Item | Projeto | Verificação |
|---|---|---|
| **Ruídos** | `tools/noisegen` (C#, SIMD) → `cache/clouds/shape128.bin`, `detail32.bin`, `curl128.bin` | Fatias visualizadas em PNG; *tiling* sem costura |
| **`CloudRenderer`** + `Clouds.fx` | §4.2–§4.8: weather map do `WeatherSnapshot`, camadas METAR, perfis por tipo, ¼ res, reprojeção, composição bilateral | METARs de teste: `FEW030 SCT050`, `BKN008 OVC015`, `TSRA CB`: comparar com fotos de cockpit (base plana de Cu, véu de As) |
| Iluminação de nuvem | Beer–Powder + HG+Draine (Jendersie–d'Eon) + oitavas + ambiente das LUTs + AP | Nuvens rosadas ao pôr do sol; *silver lining*; glória em volta da sombra do avião |
| Sombra de nuvem | `CloudShadowMap` 512² amortizado; multiplica sol (e parte da ambiente) no terreno e no avião | Manchas de sombra deslocando com o vento; avião escurece ao passar sob Cu |
| Dentro da nuvem | Marcha a partir de t = 0, σ físico, strobes iluminando a névoa | Visibilidade ≈ a do `weather.visibility` (40–80 m em Cu); flash do strobe "acende" a nuvem |
| Cirrus 2D | Camada texturizada a 8–12 km | |
| Lens flare (externo) | `OcclusionQuery` + *ghosts* + *starburst*; na cabine, *glare* de para-brisa | Sol de frente na decolagem para leste ao nascer |
| CSM do mundo + *horizon maps* | Quando o terreno existir (`WORLD_DATA` fase 1) | Vales sombreados ao pôr do sol |
| Luzes de cidade | OSM + Black Marble (§6.3) | Aproximação noturna em SBGR comparada com foto de cabine |
| Poluição luminosa, Via Láctea, airglow com estrutura, halo de 22° | Acabamento | |
| Retrorreflexão da tinta de pista; pista molhada (rugosidade baixa, poças, reflexos das luzes alongados) | Acabamento | Reflexos alongados das luzes em pista molhada à noite |

### 8.1 Verificação visual: como medir

1. **Modo de luminância** (`--debug-ev` / tecla): mapa de cores por EV e leitura em cd/m² sob o cursor.
   Metas: cartão cinza 18 % ao meio-dia ≈ 0,18·110 000/π ≈ 6 300 cd/m²; asfalto novo ≈ 1 750 cd/m²;
   pintura branca ≈ 28 000 cd/m²; céu no zênite 2–8 kcd/m²; disco solar ≈ 1,5×10⁹ (no buffer: pré-exposto
   e limitado).
2. **Capturas fixas** (`--screenshot` + `--time` + `--start`) numa grade de condições: sol a 60°, 15°, 2°,
   −4°, −10° e −20° (com e sem lua), em pista, aproximação e cruzeiro. Guardar as PNGs de referência em
   `tests/visual/` e comparar por diferença perceptual (SSIM/ΔE) para detectar regressões. Isso não substitui o
   olho.
3. **Referências externas:** demo de Bruneton e UE SkyAtmosphere (mesmos parâmetros); Stellarium (estrelas,
   lua, planetas); fotos de cockpit e *spotters* com hora, local e direção conhecidos (EXIF: data/hora e, quando
   houver, ISO/abertura/tempo, o que dá o EV100 da foto para comparar).
4. **Testes numéricos** (xUnit): iluminâncias da §3.8, efemérides da lua (Meeus 47.a), magnitudes →
   lux, conformidade das luzes com as tabelas FAR (o carregador rejeita pacote fora da norma), layout
   ICAO das luzes de pista (cores por distância do fim).

---

## 9. Referências

- Hillaire, S. 2020. *A Scalable and Production Ready Sky and Atmosphere Rendering Technique*. EGSR.
  <https://sebh.github.io/publications/egsr2020.pdf> · código <https://github.com/sebh/UnrealEngineSkyAtmosphere>
- Bruneton, E., Neyret, F. 2008. *Precomputed Atmospheric Scattering*. <https://inria.hal.science/inria-00288758/document>
- Bruneton, E. 2017. *Precomputed Atmospheric Scattering: a New Implementation*.
  <https://ebruneton.github.io/precomputed_atmospheric_scattering/>
- Hillaire, S. 2016. *Physically Based Sky, Atmosphere and Cloud Rendering in Frostbite*.
  <https://media.contentapi.ea.com/content/dam/eacom/frostbite/files/s2016-pbs-frostbite-sky-clouds-new.pdf>
- Schneider, A., Vos, N. 2015. *The Real-time Volumetric Cloudscapes of Horizon Zero Dawn*.
  <https://advances.realtimerendering.com/s2015/The%20Real-time%20Volumetric%20Cloudscapes%20of%20Horizon%20-%20Zero%20Dawn%20-%20ARTR.pdf>
- Schneider, A. 2017. *Nubis: Authoring Real-Time Volumetric Cloudscapes with the Decima Engine*.
  <https://www.guerrilla-games.com/read/nubis-authoring-real-time-volumetric-cloudscapes-with-the-decima-engine>
- Schneider, A. 2022. *Nubis, Evolved*. <https://www.guerrilla-games.com/read/nubis-evolved> ·
  2023 *Nubis³*: <https://www.guerrilla-games.com/read/nubis-cubed>
- Wrenninge, M. et al. 2017. *Production Volume Rendering* (SIGGRAPH course).
  <https://graphics.pixar.com/library/ProductionVolumeRendering/paper.pdf>
- Jendersie, J., d'Eon, E. 2023. *An Approximate Mie Scattering Function for Fog and Cloud Rendering*.
  <https://research.nvidia.com/labs/rtr/approximate-mie/>
- Lagarde, S., de Rousiers, C. 2014. *Moving Frostbite to Physically Based Rendering 3.0*.
  <https://seblagarde.wordpress.com/wp-content/uploads/2015/07/course_notes_moving_frostbite_to_pbr_v32.pdf>
- Filament, *Physically Based Rendering in Filament* (exposição, unidades). <https://google.github.io/filament/Filament.html>
- Karis, B. 2013. *Real Shading in Unreal Engine 4*.
  <https://cdn2.unrealengine.com/Resources/files/2013SiggraphPresentationsNotes-26915738.pdf> ·
  *Tone mapping* (média de Karis): <https://graphicrants.blogspot.com/2013/12/tone-mapping.html>
- Jimenez, J. 2014. *Next Generation Post Processing in Call of Duty: Advanced Warfare*.
  <https://www.iryoku.com/next-generation-post-processing-in-call-of-duty-advanced-warfare/>
- Bjørge, M. 2015. *Bandwidth-Efficient Rendering* (dual filtering).
  <https://community.arm.com/cfs-file/__key/communityserver-blogs-components-weblogfiles/00-00-00-20-66/siggraph2015_2D00_mmg_2D00_marius_2D00_slides.pdf>
- Sobotka, T. *AgX*. <https://github.com/sobotka/AgX> · Wrensch, B. *Minimal AgX*.
  <https://iolite-engine.com/blog_posts/minimal_agx_implementation>
- Khronos *PBR Neutral*. <https://github.com/KhronosGroup/ToneMapping/blob/main/PBR_Neutral/README.md>
- Narkowicz, K. 2016. *ACES Filmic Tone Mapping Curve*. <https://knarkowicz.wordpress.com/2016/01/06/aces-filmic-tone-mapping-curve/>
- Uchimura, H. 2017. *HDR Theory and Practice* (CEDEC). <https://www.slideshare.net/nikuque/hdr-theory-and-practicce-jp>
- AMD GPUOpen. *Optimized Reversible Tonemapper for Resolve*. <https://gpuopen.com/learn/optimized-reversible-tonemapper-for-resolve/>
- Tokuyoshi, Y., Kaplanyan, A. 2019. *Improved Geometric Specular Antialiasing*.
  <https://www.jp.square-enix.com/tech/library/pdf/ImprovedGeometricSpecularAA.pdf>
- Narasimhan, S., Nayar, S. 2003. *Shedding Light on the Weather*. <https://www.cs.cmu.edu/~ILIM/publications/PDFs/NN-CVPR03.pdf>
- Ballesteros, F. J. 2012. *New insights into black bodies* (B−V → T). <https://arxiv.org/abs/1201.1809>
- 14 CFR 25.1387–25.1401 (luzes de posição e anticolisão): <https://www.law.cornell.edu/cfr/text/14/25.1391>,
  <https://www.law.cornell.edu/cfr/text/14/25.1393>, <https://www.law.cornell.edu/cfr/text/14/25.1395>,
  <https://www.law.cornell.edu/cfr/text/14/25.1397>, <https://www.law.cornell.edu/cfr/text/14/25.1401>
- FAA AC 150/5345-46E, *Specification for Runway and Taxiway Light Fixtures*.
  <https://www.faa.gov/documentLibrary/media/Advisory_Circular/150-5345-46E.pdf>
- FAA AC 150/5345-28H, *Precision Approach Path Indicator (PAPI) Systems*.
  <https://www.faa.gov/documentLibrary/media/Advisory_Circular/150-5345-28H.pdf>
- ICAO Annex 14 Vol. I, cap. 5 e Apêndice 2 (não público; conferir na publicação oficial).
- Yale Bright Star Catalogue (BSC5). <http://tdc-www.harvard.edu/catalogs/bsc5.html> · HYG <https://github.com/astronexus/HYG-Database>
- NASA SVS *CGI Moon Kit*. <https://svs.gsfc.nasa.gov/4720> · NASA *Black Marble*. <https://blackmarble.gsfc.nasa.gov/>
- Schlyter, P. *How to compute planetary positions*. <https://stjarnhimlen.se/comp/ppcomp.html>
- Wikipedia: *Daylight* <https://en.wikipedia.org/wiki/Daylight>, *Sky brightness* <https://en.wikipedia.org/wiki/Sky_brightness>,
  *Apparent magnitude* <https://en.wikipedia.org/wiki/Apparent_magnitude>, *Exposure value*
  <https://en.wikipedia.org/wiki/Exposure_value>, *sRGB* <https://en.wikipedia.org/wiki/SRGB>,
  *Albedo* <https://en.wikipedia.org/wiki/Albedo>, *Limb darkening* <https://en.wikipedia.org/wiki/Limb_darkening>,
  *Mesopic vision* <https://en.wikipedia.org/wiki/Mesopic_vision>
- LBNL Heat Island Group, *Cool Pavements*. <https://heatisland.lbl.gov/coolscience/cool-pavements>
- Physically Based (base de valores). <https://physicallybased.info/>
- SMAA (Jimenez et al.), <https://github.com/iryoku/smaa> · FXAA 3.11 (Lottes),
  <https://developer.download.nvidia.com/assets/gamedev/files/sdk/11/FXAA_WhitePaper.pdf>
- MonoGame (código GL dos render targets): <https://github.com/MonoGame/MonoGame/blob/develop/MonoGame.Framework/Platform/Graphics/GraphicsDevice.OpenGL.cs>
