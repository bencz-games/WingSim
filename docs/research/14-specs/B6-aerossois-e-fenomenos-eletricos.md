# B6 — Aerossóis e partículas (poeira, areia, fumaça, cinzas vulcânicas) e fenômenos elétricos no avião

Frente ★ B6 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15)
(§5.2, §5.3, §8.2, §17). Ela troca o "aerossol cinza único" de hoje por **espécies com óptica própria e distribuição
3D** vindas de um modelo global aberto:
- poeira mineral;
- sal marinho;
- sulfato;
- matéria orgânica e carbono negro (fumaça);
- cinzas vulcânicas.

Céu, visibilidade, cor do sol e efeitos físicos (motor na M1, sondas na A4, para-brisa) saem dessa mesma origem.

A frente também cobre os **fenômenos elétricos no avião**:
- descarga de raio (fixação, varredura, efeitos);
- carga estática na precipitação (P-static) nos rádios;
- fogo de santelmo.

A B4 só gera a taxa e o visual dos raios entre nuvens e solo.

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Fonte do aerossol: o NOAA GEFS-Aerosols** no bucket público `noaa-gefs-pds` (verificado em 2026-10-15). 3D a 0,5° em 64 níveis híbridos (`chem/pgrb2ap5/…a3d_0p50`): razão de mistura de poeira e sal marinho (frações fina e grossa), carbono negro e matéria orgânica (hidrofílicos e hidrofóbicos) e sulfato. 2D a 0,25° (`…a2d_0p25`): profundidade óptica por espécie a 550 nm e o total em 340–11 000 nm, PM2,5 e PM10 na superfície. Mesmo decodificador GRIB2 da B1 | Domínio público, sem cadastro, global, com previsão de dias. O CAMS (Copernicus) é melhor em algumas espécies, mas exige conta no ADS: só entra se o dono pedir [regra: perguntar antes de cadastrar] |
| 2 | **Óptica por espécie pelo OPAC** (Hess, Koepke & Schult 1998, *BAMS* 79:831): eficiência de extinção mássica, albedo de espalhamento simples e assimetria espectrais, com o crescimento higroscópico pela umidade relativa (o fator de Hänel já existe em `Moisture`) para sulfato, sal e orgânicos. A poeira é não esférica (fase de dupla Henyey–Greenstein). As cinzas usam dados de Mie de vidro vulcânico [fonte a escolher] | Base de dados padrão de óptica de aerossóis [verificar a licença dos arquivos de dados do OPAC]. Com ela, a poeira avermelha o céu e a fumaça deixa o sol alaranjado, porque absorvem no azul, e não por um ajuste de cor |
| 3 | **Céu com espécies:** o modelo de Hillaire 2020 (`AtmosphericScattering`) passa a ter o termo de Mie como soma de espécies, com perfil vertical da coluna (camadas elevadas, como a camada de ar do Saara a 2–5 km e a fumaça de queimadas a 3–6 km), por comprimento de onda das LUTs. A **visibilidade** (MOR) e o RVR que a física lê saem da mesma extinção | Regra da mesma origem para física e render. Hoje o `AtmosphericMedium` tem uma extinção de névoa seca e uma escala de altura, e o céu tem `MieAsymmetry = 0,8` e `MieHeight = 1 200 m` fixos |
| 4 | **Observação vence o modelo:** os grupos do METAR **DU, SA, DS, SS, FU, HZ e VA**, com a visibilidade, corrigem a extinção perto das estações (a mesma interpolação ótima da B1, em ln σ) | Regra da B1 |
| 5 | **Cinzas vulcânicas:** os SIGMETs de VA (API da AWC, já usada na B1.1) e os avisos dos nove VAACs dão o polígono, a faixa de níveis e a hora. A concentração é por categoria (baixa 0,2–2, média 2–4, alta > 4 mg/m³, ICAO Doc 9974), e o efeito físico vai para a M1 (motor), a A4 (pitot) e o para-brisa. **Erupção sintética** no instrutor: uma pluma de *puffs* lagrangianos advectados pelo vento do campo, com sedimentação por tamanho | O GEFS-Aerosols não tem cinzas. Os avisos são a fonte operacional real. A pluma sintética treina o procedimento sem depender de uma erupção real |
| 6 | **Raio no avião:** a probabilidade de descarga por exposição. Ela cresce perto da isoterma de 0 °C, em nuvens com carga (Cb, Ns espesso, a célula da B4), em subida e descida, e em precipitação mista. Calibrada pelas estatísticas publicadas: cerca de um raio a cada 1 000–3 000 h de voo da frota, a maioria entre −5 e +5 °C (Fisher & Plumer, NASA RP-1008; Uman & Rakov 2003). Efeitos: clarão e estrondo (E2), pontos de fixação e saída, varredura, transitórios em sistemas pelo contrato de panes (A1), desvio da bússola de reserva, ofuscamento noturno (E7) | A física real é a de um avião que **dispara** o raio no campo elétrico da nuvem. Sem o campo elétrico da B4, a exposição estatística é o melhor modelo honesto; com a B4, a probabilidade sai do campo da célula |
| 7 | **P-static e fogo de santelmo:** carga do avião pelo fluxo de impacto de partículas (neve, cristais, poeira, cinzas) e descarga pelos descarregadores. Acima de um limiar: ruído nos rádios de VHF e ADF (T2, A4) e corona visível no para-brisa e no nariz à noite | Fenômenos que o piloto vê e ouve. A mesma carga explica os dois |

Incertezas:
- **Coeficientes dos níveis híbridos do GEFS** (FV3, 64 níveis, a_k e b_k) para converter para altura [verificar no
  cabeçalho GRIB ou na documentação da NOAA]. Alternativa: a pressão de superfície do próprio arquivo, se presente.
- **Licença dos dados do OPAC** e de uma base de óptica de cinzas [verificar].
- **Formato dos avisos dos VAACs**: texto FV (ICAO Anexo 3) com polígonos por FL. A API da AWC dá os SIGMETs de VA
  globais. Os avisos completos de cada VAAC estão nas páginas de cada centro [verificar o acesso automatizado e os
  termos].
- **A estatística de raios** por exposição é da frota, não por nuvem. Até a B4, a probabilidade por minuto em nuvem com
  carga é calibrada para reproduzi-la em voos sintéticos típicos [est].

## 1. O que existe (lido no código em 2026-10-15)

- **`Environment/Celestial/AtmosphericScattering`** (Hillaire 2020: Rayleigh, Mie e ozônio):
  - **um aerossol**, cinza, de assimetria 0,8 e escala de altura de 1 200 m;
  - razão extinção/espalhamento fixa (albedo ≈ 0,9);
  - carga entre `VeryClearAerosol` e `ClearContinentalAerosol`.
- **`Environment/Weather/AtmosphericMedium`:**
  - `HazeExtinction` e `HazeScaleHeight` (névoa seca da camada limite);
  - nevoeiro, precipitação, umidade de superfície, neve;
  - `LightningRate` (flashes por minuto, 3 com trovoada no METAR).
- **`Atmosphere/Visibility` e `Moisture`:** Koschmieder, Allard para o RVR, crescimento higroscópico de Hänel.
- **Render:** `AtmosphereRenderer`, `WeatherVisuals`, `SkyRadianceField`, `HazeVeilCheck` (tudo com o aerossol único).
- **METAR:** o decodificador lê os grupos de tempo presente. O `MetarScenarioBuilder.Fog` só trata FG (nevoeiro) e BR
  (névoa úmida); a névoa seca sai da visibilidade. **DU, SA, DS, SS, FU, HZ e VA não têm efeito próprio.**
- **Raios no avião, P-static, santelmo, cinzas:** nada.

## 2. Fontes de dados e licenças

| Fonte | Acesso (verificado em 2026-10-15) | Uso | Licença |
|---|---|---|---|
| NOAA GEFS-Aerosols | AWS `noaa-gefs-pds/gefs.YYYYMMDD/HH/chem/pgrb2ap5/gefs.chem.tHHz.a3d_0p50.fFFF.grib2` (+ `.idx`) e `pgrb2ap25/…a2d_0p25…`; também pelo NOMADS | espécies 3D, profundidade óptica, PM | domínio público |
| METAR (B1) | AWC | DU/SA/DS/SS/FU/HZ/VA e visibilidade | domínio público |
| SIGMET de VA | `aviationweather.gov/api/data/isigmet` (B1.1) | polígono e níveis de cinzas | domínio público |
| Avisos dos VAACs | páginas dos centros [verificar] | concentração por categoria, previsão de 6/12/18 h | público, termos por centro |
| OPAC (Hess et al. 1998) | dados dos autores [verificar] | óptica por espécie | [verificar] |
| AERONET (NASA) | `aeronet.gsfc.nasa.gov` [verificar os termos de uso e a citação exigida] | validação: profundidade óptica e Ångström | uso com citação |
| Fisher & Plumer, *Lightning Protection of Aircraft*, NASA RP-1008; Uman & Rakov 2003 (*Prog. Aerosp. Sci.* 39:61); SAE ARP5412/5414 (zonas e forma de onda, citadas) | estatística e efeitos dos raios | NASA: domínio público; SAE: citada |
| ICAO Doc 9974 (*Flight Safety and Volcanic Ash*); Doc 9691 | categorias de concentração, procedimentos | citados |

## 3. Modelo

### 3.1 Campo de aerossóis

- **`AerosolField`** (Environment, imutável, como o `WeatherField`):
  - grade da fonte (0,5°), alturas pela conversão dos níveis híbridos, tempos;
  - espécies: poeira (fina, grossa), sal (fina, grossa), sulfato, orgânico, carbono negro;
  - razão de mistura em kg/kg;
  - região e tempos como na B1, com cache em `data/cache/weather/gefs-aer/`.
- **Coluna de aerossol no ponto:** σ_ext(λ, h) = Σ_espécies ρ_ar·q_s·k_ext,s(λ, RH), com a RH da coluna da B1 e o
  crescimento higroscópico.
- **Correção pelo METAR:** a extinção da camada limite perto das estações é puxada para a visibilidade observada,
  quando o tempo presente é DU, SA, DS, SS, FU ou HZ (interpolação ótima em ln σ, L = 75 km, a da B1). O tipo do
  grupo escolhe a espécie corrigida:
  - DU, SA, DS e SS → poeira;
  - FU → orgânico e carbono negro;
  - HZ → sulfato e orgânico.
- **Sem rede ou sem campo:** o cenário do menu ganha a espécie (névoa seca continental, poeira, fumaça) e a visibilidade,
  como hoje, com a óptica certa.
- **Poeira levantada localmente** (antes da B2): onde o vento de superfície passa do limiar de saltação (u*_t de
  Marticorena & Bergametti 1995 para solo seco e nu), uma camada de poeira rasa nasce ao vento do solo exposto. A B2
  fornece o solo e a umidade; até lá, o menu.

### 3.2 Óptica e render

- **LUTs por espécie:** k_ext(λ), ω₀(λ) e g(λ) nos comprimentos de onda das LUTs do céu, e a dependência em RH para as
  hidrofílicas.
- **`AtmosphericScattering`:** o termo de Mie vira a soma das espécies. Cada uma tem o perfil vertical da coluna em
  camadas (até 8), não uma exponencial. A fase de cada espécie é Cornette–Shanks com o g dela; a da poeira, dupla
  Henyey–Greenstein.
- As **LUTs de transmitância e de espalhamento múltiplo** são refeitas quando a coluna muda (a 4 Hz, como o resto do
  clima; o custo é medido). O teste de paridade de céu mede antes e depois.
- **Cor do sol e da lua:** a transmitância espectral pela coluna. A fumaça deixa o disco laranja ou vermelho; a poeira,
  amarelado.
- **Névoa do terreno** (perspectiva aérea): a mesma extinção espectral.
- **Para-brisa:** dano por abrasão de cinzas ou areia (picotamento) aumenta o espalhamento do vidro. O vidro da cabine
  da R-FIX ganha esse parâmetro.

### 3.3 Cinzas vulcânicas

- **Volume de cinzas:** polígonos por faixa de FL e tempo (SIGMET e avisos), com concentração por categoria. A
  concentração varia dentro do polígono por ruído determinístico, com a média da categoria [est].
- **Erupção sintética:**
  - posição do vulcão, altura da pluma, taxa de emissão e duração;
  - *puffs* lagrangianos emitidos ao longo da coluna, advectados pelo vento do campo (B1);
  - dispersão turbulenta horizontal e vertical por difusividade [est, HYSPLIT como referência de método];
  - sedimentação por classe de tamanho (Stokes, com Cunningham para as finas).
- **Efeitos:**
  - motor (M1 §3.7: vitrificação na HPT, erosão, *surge*, apagamento, reacendimento ao sair da nuvem: BA009, KLM867);
  - pitot e estáticas (A4: obstrução progressiva);
  - para-brisa (abrasão);
  - cheiro de enxofre e fumaça na cabine (aviso ao piloto pela E6/E7);
  - santelmo (§3.5);
  - o radar meteorológico não vê cinzas (B4).

### 3.4 Raio no avião

- **Exposição:** a cada passo dentro de uma nuvem com carga (gênero Cb, TCu, Ns espesso; com a B4, a célula e o campo
  dela), a probabilidade por segundo é λ = λ₀·f(T)·g(gênero)·h(fase de voo).
  - f(T): pico entre −5 e +5 °C;
  - h: subida e descida > cruzeiro;
  - a calibração reproduz a taxa da frota (§0, dec. 6) em voos sintéticos com a exposição típica.
  - O sorteio é determinístico (`CounterRng` com a semente do voo): a repetição bit a bit vale (A0).
- **Evento:**
  - fixação em extremidades (nariz, pontas de asa, cauda, naceles), pelas zonas da SAE ARP5414;
  - varredura ao longo da fuselagem;
  - saída em outra extremidade;
  - duração de algumas centenas de ms com 3–4 *strokes*.
- **Efeitos:**
  - clarão (render: luz pontual intensa nos pontos e iluminação da nuvem em volta);
  - estrondo (E2);
  - ofuscamento noturno (E7);
  - transitório: uma chance pequena [est] de panes leves e recuperáveis nos sistemas marcados como sensíveis pelo
    pacote, pelo contrato da A1 (por exemplo, tela piscando, perda momentânea de um ADIRU);
  - magnetização: desvio da bússola de reserva, de alguns graus, até a recalibração;
  - marca de dano na inspeção.

### 3.5 Carga estática, P-static e fogo de santelmo

- **Carga Q do avião:**
  - entra pelo impacto de partículas: corrente ∝ fluxo de massa × carga por impacto, que depende da espécie (cristais
    de gelo e neve carregam mais; poeira e cinzas também);
  - sai pelos descarregadores (corrente por corona acima de um limiar de potencial);
  - a capacitância do avião sai das dimensões do pacote.
- **P-static:** a taxa de descarga dos descarregadores vira ruído de banda larga nos receptores de VHF e ADF (T2, A4),
  em dB acima do piso [est]. Descarregadores faltando (pane) aumentam o ruído.
- **Fogo de santelmo:** campo elétrico local (da carga do avião e da célula da B4 quando houver) acima do limiar de
  corona nas pontas e no para-brisa. Fica visível à noite como brilho azul-violeta. O render tem uma emissão nos pontos
  de corona e no vidro.

## 4. Entradas e saídas, dependências, frequência

- **Barramento:**
  - `weather.aerosol_aod_550` (coluna no avião);
  - `weather.dust_ug_m3`, `weather.smoke_ug_m3`, `weather.ash_mg_m3` (no avião);
  - `airframe.charge_uc`, `airframe.static_noise_db`;
  - `events.lightning_strike` (pulso), `events.lightning_attach_zone`.
- **Referenciais:** campo em lat/lon e altura geométrica (convertida dos níveis híbridos); polígonos em lat/lon e FL.
- **Dependências** (sem aresta nova no grafo):
  - `Environment` (campo, óptica, cinzas, pluma, carga, raio);
  - `Simulation` (`AerosolFieldSource` como a `GfsFieldSource`, `VolcanicAshSource`);
  - `FlightDynamics` (publica as variáveis no avião; os efeitos físicos ficam na M1 e na A4);
  - `Engine` (céu por espécie, sol, vidro, clarão, santelmo);
  - `Game` (menu e instrutor: espécie, erupção sintética).
- **Frequência:**
  - campo uma vez por download (3 h);
  - coluna de render a 4 Hz;
  - no avião, a 240 Hz pela cache (como a B1);
  - raio e carga a 240 Hz (a carga é uma EDO rígida e simples).

## 5. Limites de validade

- O GEFS-Aerosols tem a resolução de 0,5° e o erro de um modelo global de química. Plumas finas de fumaça e o
  levantamento local de poeira ficam borrados; os METARs corrigem perto das estações.
- O OPAC é uma climatologia de propriedades ópticas. A poeira real varia em cor pela mineralogia (hematita). Fica um
  parâmetro por região [est].
- Cinzas: a concentração por categoria é a do aviso, não a medida. A pluma sintética é ilustrativa (dispersão
  gaussiana simples), não um HYSPLIT.
- Raios: modelo estatístico de exposição até a B4; não há canal de raio nem campo elétrico 3D.

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `GefsAerosolDecodes` | `Weather/AerosolFieldTests.cs` | recortes versionados das duas grades: razões de mistura e profundidade óptica iguais às do ecCodes, como na B1 |
| `ColumnAodMatchesTheModelAod` | idem | a profundidade óptica a 550 nm integrada da coluna 3D com a óptica do OPAC = a profundidade óptica do próprio GEFS a ±15 % [est; mede a coerência óptica] em ≥ 20 colunas de espécies diferentes (Saara, Amazônia em queimadas, oceano, Europa) |
| `AeronetSkyAgreement` | idem | AOD e expoente de Ångström simulados × AERONET em 5 estações e datas versionadas [verificar os termos]: AOD ±0,05 + 15 %, Ångström ±0,3 (a faixa de erro dos produtos de satélite) |
| `DustVisibilityMatchesMetar` | `Weather/AerosolMetarTests.cs` | METARs versionados com DU/SA/DS (Oriente Médio, Saara): a MOR simulada na estação = a do METAR a ±10 % depois da correção; a 150 km, o modelo |
| `SmokeReddensTheSun` | `Celestial/AerosolOpticsTests.cs` | coluna com fumaça de AOD 1: transmitância a 450 nm < transmitância a 650 nm pela razão de Beer–Lambert com a óptica da espécie, a 1 %; o disco no render tem a cor calculada (captura e medida) |
| `SkyParityWithoutAerosolChange` | `tools/parity` | com o aerossol de referência de hoje (continental limpo), o céu fica igual ao atual (PSNR acima do limiar da paridade); só muda quando a espécie muda |
| `AshPolygonGivesConcentration` | `Weather/VolcanicAshTests.cs` | SIGMET de VA versionado: dentro do polígono e da faixa, a concentração da categoria; fora, zero; continuidade na borda |
| `SyntheticPlumeAdvectsWithTheField` | idem | pluma de uma hora num campo de vento uniforme: o centro de massa anda com o vento a 1 %; as grossas descem com a velocidade de Stokes |
| `LightningStrikeRateMatchesFleetStatistics` | `Weather/LightningTests.cs` | 10 000 h de voos sintéticos com exposição típica: 1 raio a cada 1 000–3 000 h; ≥ 60 % dos raios entre −5 e +5 °C [Fisher & Plumer]; repetição bit a bit com a mesma semente |
| `PStaticNoiseInSnow` | `Weather/StaticChargeTests.cs` | voo em neve: a carga sobe até o equilíbrio com os descarregadores; o ruído aparece nos rádios; com os descarregadores em pane, o ruído é maior |
| `AerosolSamplingAllocatesNothing` | `AllocationAssert` | 0 bytes por passo |

Verificação no jogo:
- dia de queimada em Porto Velho (SBPV, FU no METAR), com o sol laranja e a visibilidade do METAR;
- tempestade de areia em Dubai;
- erupção sintética com voo através da nuvem: motor, sondas e santelmo;
- noite em Cb com um raio e o clarão.

## 7. Prioridade e custo

- **Prioridade:** P3 no bloco 10. Depende:
  - da B1.1 (SIGMETs e a página do instrutor);
  - da M1 (efeitos no motor);
  - da A4 (sondas);
  - da R2.0 (céu com mais termos);
  - da B4 (campo elétrico, para refinar os raios).

  A parte de céu e visibilidade pode vir antes da M1.
- **Esforço:**
  - campo e fonte: 3 dias;
  - óptica e LUTs do céu: 5 dias;
  - correção pelos METARs: 1 dia;
  - cinzas e pluma: 4 dias;
  - raio: 3 dias;
  - carga, P-static e santelmo: 3 dias;
  - render (sol, vidro, clarão, corona): 4 dias;
  - validação: 3 dias.
- **CPU e GPU:**
  - reconstrução das LUTs a 4 Hz [medir; se passar de 0,5 ms, a reconstrução é distribuída por quadros];
  - por passo, < 1 µs.

## 8. Arquivos que mudam ou nascem

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Weather/Aerosols/` (novo) | `AerosolField`, `AerosolSpecies`, `AerosolOptics` (OPAC), `AerosolColumn`, `VolcanicAsh`, `AshPlume`, `DustUplift` |
| `src/WingSim.Environment/Weather/Electrical/` (novo) | `LightningExposure`, `AirframeCharge` |
| `src/WingSim.Environment/Celestial/AtmosphericScattering.cs` | Mie por espécie e por camada |
| `src/WingSim.Environment/Weather/AtmosphericMedium.cs`, `Metar/MetarScenarioBuilder.cs` | extinção por espécie; DU/SA/DS/SS/FU/VA |
| `src/WingSim.Simulation/Weather/AerosolFieldSource.cs`, `VolcanicAshSource.cs` (novos), `WeatherDirector.cs` | fontes com cache; aerossol no snapshot |
| `src/WingSim.Engine/Graphics/Atmosphere/*`, `Lighting/*`, `src/WingSim.Shaders` | céu, sol e névoa por espécie; vidro com abrasão; clarão e corona |
| `src/WingSim.Game/Menus/*` | espécie no editor de clima; erupção sintética no instrutor |
| testes e dados | §6 |
| documentos | `docs/CODEMAP.md`, READMEs, `CREDITS.md` (GEFS-Aerosols, OPAC, AERONET), pesquisa 13 (§5.2, §5.3, §8.2, §17), backlog 08 §3–4 |
