# E5 — Aurora e céu em altitude: emissão física, oval auroral com dados da NOAA, fotometria; zênite × altitude até 100 km

Frente do bloco E (apresentação, depois da troca para Vulkan). Nasce de dois itens da
[pesquisa 11 §2](../11-msfs-visual-parity.md) acrescentados em 2026-10-14: **auroras** (pedido do dono, 🔴) e **céu
escurecendo com a altitude** (🟡: o modelo físico existe, falta validar contra medida e cobrir 30–100 km). As duas
partes compartilham a mesma física (o céu acima de 20 km e a camada de emissão a 90–300 km) e o mesmo critério:
**fotometria em unidades absolutas** contra referências medidas.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | A aurora é **emissão volumétrica** de três linhas (OI 557,7 nm, OI 630,0 nm, N₂⁺ 427,8 nm) com perfis de altura por linha, distribuída em **cortinas ao longo das linhas de campo** dentro do **oval auroral em coordenadas geomagnéticas**, integrada por *ray-march* em unidades de rayleigh e convertida para luminância | É o que a aurora é fisicamente; a cor, a altura e o brilho emergem; a fotometria é verificável (classes IBC) |
| 2 | A atividade vem de dados **reais da NOAA SWPC** (Kp observado e previsto, OVATION Prime), domínio público, baixados para o cache, com **modo offline** (último baixado congelado, Kp escolhido no menu, ou climatologia) | O dono pediu dados reais; o produto da NOAA é livre e atualizado a cada poucos minutos |
| 3 | O oval usa o **dipolo do WMM2025** (coeficientes g₁₀, g₁₁, h₁₁ já carregados) para latitude e tempo local magnéticos; AACGM fica como refinamento | Sem dependência nova; o erro do dipolo centrado é de poucos graus, menor que a largura do oval |
| 4 | O céu de altitude usa o **perfil de densidade do US-1976** para Rayleigh nas tabelas (não a exponencial de 8 km) e é validado contra o **libRadtran** (GPL-2.0, só como ferramenta offline de referência) e medidas históricas publicadas | A exponencial superestima as moléculas acima de ~20 km (×2,3 a 50 km), o que deixa o céu de altitude claro demais; o libRadtran é a referência de transferência radiativa espectral aberta |
| 5 | Custos medidos na GTX 1050 Ti, preset High, 1600×900; a aurora roda em resolução reduzida com reprojeção temporal e só quando visível | Orçamento do `CLAUDE.md` (60 fps) |

Incertezas:
- a relação entre o produto OVATION (probabilidade de ver aurora / fluxo de energia) e o brilho em kR é empírica;
  usamos a conversão do fluxo de energia (≈ 1 erg·cm⁻²·s⁻¹ → ~1 kR em 427,8 nm e ~2–5 kR em 557,7 nm [verificar
  Rees & Luckey 1974; Strickland et al. 1989]);
- as fotos calibradas em rayleighs (imageadores de céu inteiro) têm licenças de dados a conferir (§4);
- medidas absolutas de luminância do céu diurno acima de 20 km são poucas e antigas (V-2, aviões dos anos 1940–50);
  a referência principal é numérica (libRadtran), conferida contra elas.

## 1. O que o renderer faz hoje

- **Atmosfera física:** `src/WingSim.Environment/Celestial/AtmosphericScattering.cs:31-58` (Hillaire 2020 com tabelas
  de Bruneton: Rayleigh + Mie + ozônio, multiespalhamento), raio da Terra 6 360 km e **topo a 6 460 km = 100 km**
  (`:43-46`), escala de Rayleigh **exponencial de 8 km** (`:51-52`, `:446`), aerossol de 1,2 km (`:54-55`), ozônio em
  tenda centrada em 25 km com meia largura de 15 km (`:77-78`, entra na extinção em `:231` e `:340`: a dúvida da
  pesquisa 11 §2 "verificar se a absorção de ozônio entra" está resolvida: entra). Unidades fotométricas (lux, cd/m²).
- `HorizonZenithAngle` (`:170`), `SkyRadiance` (`:194`), `HorizontalIlluminance` (`:254`), `SkyIrradiance` (`:262`).
- Tabelas de céu da GPU: `src/WingSim.Engine/Graphics/SkyLighting.cs:19-55` (32 × 64 por azimute e zênite,
  `UpdateTables(sun.Elevation, altitude)` em `:129`, *thread* própria).
- Medido em 2026-10-14 (pesquisa 11 §2): topo da imagem sRGB 26/52/89 a 35 000 ft e 11/27/51 a 65 000 ft.
- **Céu noturno natural:** `Environment/Celestial/Photometry.cs:28-48` (21,6 mag/arcsec² ≈ 2,5·10⁻⁴ cd/m² de
  *airglow* + luz zodiacal + estrelas, com o efeito van Rhijn da camada de ~90 km); estrelas (`BrightStarCatalog`),
  Lua, *skyglow* artificial (`Engine/Graphics/SkyglowModel.cs`, Garstang).
- Limitação vista: a tabela de sol das nuvens vai até 20 km (`Engine/Graphics/Clouds/CloudRenderer.cs:164`,
  `SunLutMaxAltitude`): acima disso a luz nas nuvens vistas de cima é extrapolada.
- Campo magnético: `Core/Geodesy/WorldMagneticModel.cs` (WMM2025, declinação, inclinação).

## 2. Aurora

### 2.1 Emissão

| Linha | Altura | Origem | Notas |
|---|---|---|---|
| OI 557,7 nm (verde) | pico ~100–150 km (típico 110–120 km) | O(¹S), vida 0,74 s | a cor dominante; base nítida |
| OI 630,0 nm (vermelho) | > 200 km (pico 200–300 km) | O(¹D), vida ~110 s, *quenching* abaixo de ~200 km | topo vermelho; aurora vermelha de alta latitude e de tempestades fortes (baixa latitude) |
| N₂⁺ 427,8 nm (1NG, azul-violeta) | base ~90–100 km | prompt, proporcional ao fluxo de ionização | ~1/3–1/5 da 557,7 [est]; com a 1PG do N₂ dá a borda inferior rosa/vermelha das auroras intensas (tipo B) |

- Perfis de emissão por linha: forma de Chapman/gaussiana assimétrica em função da energia média dos elétrons E₀
  (parametrização de deposição de energia de Fang et al. 2010, *GRL* 37, para elétrons maxwellianos): E₀ maior → pico
  mais baixo; mais elétrons moles → mais 630,0.
- Razões entre linhas e brilho absoluto pelo fluxo de energia Q (erg·cm⁻²·s⁻¹) e E₀: I(427,8) ≈ 1 kR por erg·cm⁻²·s⁻¹
  (Rees & Luckey 1974 [verificar]), 557,7/427,8 ≈ 2–5, 630/557,7 de 0,1 a > 1.

### 2.2 Geometria

- **Oval**: coordenadas magnéticas (latitude Λ e tempo local magnético MLT) pelo dipolo do WMM; a fronteira equatorial
  e a polar do oval por MLT:
  - com dados: a grade OVATION da NOAA (1° × 1° geográfica) dá a intensidade por célula;
  - sem dados: modelo de Feldstein/Starkov (Starkov 1994, *Geomagn. Aeron.* 34) com o Kp (fronteira equatorial na
    meia-noite magnética ≈ 66° − 2°·Kp de latitude magnética [est, aproximação linear conhecida]).
- **Cortinas**: arcos ao longo de Λ constante com dobras (perturbação de baixa frequência em MLT), espessura de 1–10 km
  na direção norte–sul, raios finos (estrutura de 100 m–1 km por ruído anisotrópico) e extensão vertical ao longo das
  linhas de campo: o plano da cortina é inclinado pela inclinação magnética local do WMM (≈ 75–80° nas latitudes
  aurorais), o que produz a convergência em **corona** quando o observador está sob a cortina.
- **Dinâmica**: deriva das dobras (km/s), aurora pulsante (2–20 s) e o *breakup* de subtempestade (clareamento rápido,
  expansão para o polo), sorteados deterministicamente pela semente e pelo Kp; tempo de simulação.

### 2.3 Fotometria

- 1 R = 10¹⁰/(4π) fótons·m⁻²·s⁻¹·sr⁻¹ (= 10⁶/(4π) por cm²). Radiância de uma linha: L_e = N·h·c/λ.
- Exemplo verificado: 1 kR de 557,7 nm → 7,96·10¹¹ fótons·m⁻²·s⁻¹·sr⁻¹ × 3,56·10⁻¹⁹ J = 2,84·10⁻⁷ W·m⁻²·sr⁻¹ →
  luminância fotópica 683·V(557,7)·L_e ≈ **1,9·10⁻⁴ cd/m²** por kR.
- Classes IBC (*International Brightness Coefficient*, pela 557,7 nm): I = 1 kR, II = 10 kR, III = 100 kR,
  IV = 1 000 kR → ~2·10⁻⁴, 2·10⁻³, 2·10⁻² e 0,2 cd/m² fotópicos. O renderer converte também para escotópico
  (o olho vê a aurora fraca em visão escotópica: a verde parece branca acinzentada abaixo de IBC II), usando a
  adaptação já existente (Purkinje, exposição noturna).
- Cor: cada linha é monocromática; a conversão espectral → XYZ → RGB linear usa as funções de cor CIE (`Colorimetry`)
  com a mistura das três linhas e a absorção atmosférica no caminho (`AerialTransmittance`), as nuvens
  (`CloudTransmittance`) e a extinção pela altitude do observador.

### 2.4 Dados

- Kp observado: `https://services.swpc.noaa.gov/products/noaa-planetary-k-index.json`; previsão de 3 dias:
  `https://services.swpc.noaa.gov/products/noaa-planetary-k-index-forecast.json`; OVATION:
  `https://services.swpc.noaa.gov/json/ovation_aurora_latest.json` [verificar os caminhos atuais e os campos].
- Licença: produtos da NOAA SWPC, obra do governo dos EUA (domínio público) [verificar o aviso do site].
- Cache em `data/cache/space-weather/`, atualização a cada 5–15 min em segundo plano (padrão do
  `AviationWeatherSource`: um pedido por URL por minuto, User-Agent); offline: o último congelado e avisado; menu:
  "atividade real / Kp manual / desligada".
- O mesmo Kp alimenta a degradação ionosférica do GNSS (A4 §6.3).

### 2.5 Render

- Casca de 90–300 km; *ray-march* em ¼ de resolução com 32–64 passos (passos densos na faixa de 100–130 km), amostrando
  um mapa 2D da cortina em (Λ, MLT) e perfis 1D por linha (LUT), com reprojeção temporal (TAA) e *upsample* guiado pela
  profundidade (atrás do terreno e das nuvens não roda).
- Ativo só quando o Sol está abaixo de −6° [est] no observador **e** o oval está acima do horizonte visível; LOD por
  distância ao oval.
- Iluminação da cena: a aurora ilumina o chão e as nuvens com a irradiância integrada (IBC III ≈ 10⁻³ lux [est]) pelo
  termo de ambiente noturno do IBL; neve sob aurora forte fica esverdeada.
- Orçamento: **≤ 0,4 ms** de GPU (High, 1600×900, GTX 1050 Ti) com aurora visível em céu inteiro; 0 ms quando inativa.

## 3. Céu em altitude (zênite × altitude até 100 km)

### 3.1 Física

- Regime opticamente fino acima de ~20 km: radiância de espalhamento simples no zênite
  L ≈ E_sol·τ_R(h)·P_R(Θ) (+ a luz que sobe da Terra e das nuvens iluminando o ar acima: depende do albedo da cena),
  com τ_R(h) proporcional à pressão p(h). O céu escurece com p(h): ~5 % do valor ao nível do mar a 20 km, ~1 % a 30 km.
- **Mudança no modelo:** densidade de Rayleigh por tabela 1D do US-1976 (`StandardAtmosphere`, até 86 km, extrapolada
  até 100 km) no lugar da exponencial de 8 km; o formato de Bruneton/Hillaire aceita perfis arbitrários (a densidade
  é amostrada nos *ray-marches*). Diferença esperada: −13 % de moléculas a 20 km, −56 % a 50 km.
- Aerossol estratosférico (camada de Junge, ~20 km, profundidade óptica ~0,005–0,01 em fundo [est]) como segunda
  camada de Mie opcional (vulcânico no cenário).
- Ozônio: tenda atual mantida; conferir a coluna de 300 DU (Dobson) contra o pico de 25 km.
- Tabela de sol das nuvens estendida acima de 20 km (`SunLutMaxAltitude`) ou trocada pela transmitância de Bruneton.
- O limbo da Terra visto do alto (faixa azul no horizonte, horizonte rebaixado, curvatura) já sai da geometria
  (`HorizonZenithAngle`); o teste confere o ângulo de depressão do horizonte.

### 3.2 Referências

- **libRadtran** (Emde et al. 2016, *GMD* 9; `uvspec`, GPL-2.0; roda só em `tools/validation/libradtran/`, nada é
  embutido): radiância espectral no zênite e no horizonte para h = 0, 10, 20, 30, 50, 80, 100 km, Sol a 30°, 45°,
  60°, atmosfera US-standard, aerossol de fundo, albedo 0 e 0,3 → integrada com as funções de cor CIE para luminância
  e cromaticidade.
- Medidas históricas: Tousey & Hulburt 1947, "Brightness and polarization of the daylight sky at various altitudes
  above sea level", *JOSA* 37:78 (foguetes V-2); Packer & Lock 1951, *JOSA* 41:473 (avião, 18 000–38 000 ft) — tendência e
  ordem de grandeza [verificar valores nos artigos].
- Fotos de balão estratosférico, U-2 e Concorde: conferência qualitativa de cor (sem calibração absoluta).

## 4. Dados e licenças

| Fonte | Licença | Uso |
|---|---|---|
| NOAA SWPC (Kp, OVATION) | domínio público (governo dos EUA) [verificar aviso] | dados em uso, cache |
| WMM2025 (em uso) | domínio público | dipolo e inclinação |
| libRadtran | GPL-2.0 | ferramenta offline de referência |
| THEMIS GBO ASI (NASA) | dados abertos da NASA [verificar] | forma e dinâmica (não calibrado em R) |
| TREx RGB / REGO (Univ. de Calgary) | política de dados aberta com citação [verificar] | REGO: 630,0 nm calibrado em rayleighs |
| Fotos de referência | só com licença livre ou referência sem cópia | conferência visual |

## 5. Limites de validade

- Aurora: três linhas e perfis paramétricos; sem espectro completo de bandas moleculares; sem aurora de prótons
  (difusa) nem SAR arcs (pode entrar como 630,0 difusa).
- Céu: atmosfera esférica e homogênea na horizontal (a mesma do resto do renderer); acima de 86 km o US-1976 é
  extrapolado; acima de 100 km não há espalhamento (não importa para o brilho).

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `RayleighToLuminanceConversion` | `tests/WingSim.Tests/Celestial/AuroraPhotometryTests.cs` | 1 kR de 557,7 nm = 1,93·10⁻⁴ cd/m² fotópico ±1 %; IBC I–IV na escala de 10× |
| `AuroraColourIsTheLineMix` | idem | cromaticidade de 557,7 pura no locus espectral (Δuv < 0,002); com 630/557,7 = 1 desloca para o vermelho pela mistura calculada |
| `EmissionProfilesByLine` | `Celestial/AuroraModelTests.cs` | base da 557,7 a 100 ± 5 km e pico a 110–120 km para E₀ típico; 630 acima de 200 km; base da 427,8 a 90–100 km |
| `OvalFollowsKp` | idem | fronteira equatorial à meia-noite magnética desce com o Kp pelo modelo de Starkov (±1°); com a grade OVATION versionada, o máximo do render na posição da célula de maior intensidade |
| `CurtainsAlongFieldLines` | idem | plano das cortinas inclinado pela inclinação do WMM no local (±0,5°); corona no zênite magnético para o observador sob a cortina |
| `OfflineSpaceWeatherFallback` | `Celestial/SpaceWeatherSourceTests.cs` | sem rede: usa o cache, marca "dados antigos"; sem cache: Kp do menu |
| `AuroraGpuBudget` | captura (`--benchmark aurora`, Tromsø, 23:00 local, Kp 6) | ≤ 0,4 ms (mediana de 300 quadros, `--gpu-timing`); 0 ms com Kp 0 |
| `AuroraAgainstCalibratedImager` | `tools/parity` (manual) | um caso REGO 630,0 nm calibrado: brilho do render no mesmo azimute/elevação dentro de ±30 % |
| `ZenithLuminanceVersusAltitude` | `Celestial/SkyAltitudeTests.cs` | zênite (Sol a 45°, albedo 0) a 0, 10, 20, 30, 50, 80 km: luminância dentro de ±15 % do libRadtran (tabela versionada) e cromaticidade Δuv ≤ 0,01; acima de 25 km, L ∝ p(h) ±10 % (espalhamento simples) |
| `HighAltitudeSkyMatchesHistoricalMeasurements` | idem | tendência com a altitude dentro das faixas de Tousey & Hulburt 1947 e Packer & Lock 1951 (fator 2, pela incerteza das medidas) |
| `HorizonDipFromAltitude` | idem | depressão do horizonte geométrico a 20 km = arccos(R/(R + h)) ±0,05° |
| `SkyAltitudeCapture` | captura (`--start cruise` a 35 000, 65 000 ft e com `--set` de altitude a 30 km) | o topo da imagem segue a luminância do teste anterior (via exposição medida) e escurece monotonicamente; registro dos valores sRGB ao lado dos de 2026-10-14 |

## 7. Prioridade, custo, arquivos

- **Prioridade:** P3 visual (pedido do dono), depois da troca para Vulkan; a parte do céu (perfil do US-1976 e
  validação) pode vir antes, pois é CPU (`Environment`).
- **Esforço:** perfil US-1976 + libRadtran + testes ~4 dias; aurora (modelo, dados, render, testes) ~8 dias.
- **Custo:** aurora ≤ 0,4 ms GPU quando visível; tabelas de céu sem custo novo (mesmo tamanho).

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Celestial/AtmosphericScattering.cs` | densidade de Rayleigh por tabela US-1976; camada de Junge opcional |
| `src/WingSim.Environment/Celestial/Aurora/` (novo) | `AuroralOval` (Starkov, OVATION), `AuroraEmission` (linhas, perfis, fotometria), `GeomagneticCoordinates` (dipolo do WMM) |
| `src/WingSim.Simulation/SpaceWeather/` (novo) | `SpaceWeatherSource` (NOAA SWPC, cache, offline) |
| `src/WingSim.Engine/Graphics/Atmosphere/` | `AuroraRenderer`; tabela de sol das nuvens acima de 20 km |
| `src/WingSim.Shaders/Passes/Aurora.fx` (novo) | *ray-march* da casca |
| `tools/validation/libradtran/` (novo) | roteiro offline e tabela de referência versionada |
| documentos | CODEMAP (render: aurora), README da Environment/Engine/Shaders, `CREDITS.md` (NOAA SWPC, libRadtran como ferramenta), pesquisa 11 §2 |
