# W4 — Superfície da pista e do mar: água e neve no tempo, aquaplanagem física, pneu, *shimmy*, solo mole, mar e amerissagem

Frente ★ W4 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15)
(nomeada "W1" no rascunho do cruzamento; renomeada porque W1, W2 e W3 já são as frentes do relevo, da imagem e dos
aeroportos em `docs/WORLD_DATA.md`).
Ela faz da superfície sob as rodas um estado físico que evolui com o tempo e com o tráfego. Hoje essa superfície é um
código RWYCC aplicado igual a tudo. A frente cobre:
- a lâmina de água, a neve e o gelo de cada terço da pista, com drenagem e temperatura do pavimento;
- a aquaplanagem dinâmica, viscosa e por borracha revertida, como **física do pneu**, não como tabela;
- o arrasto do contaminante;
- a temperatura do pneu;
- o *shimmy* do trem de nariz;
- o afundamento em solo mole;
- o estado do mar com marulho independente do vento local;
- a amerissagem (*ditching*);
- a avaliação de desempenho de pouso no momento da chegada (FAA SAFO 15009 / AC 25-32).

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | A condição da pista passa a ser **por pista e por terço**, num estado `RunwaySurfaceState` (lâmina d'água, neve, gelo, temperatura do pavimento, depósito de borracha) que evolui no tempo de simulação. O RWYCC passa a ser **saída** desse estado (pela RCAM), não entrada da física | O `WeatherSnapshot` já tem `Runways` com três terços, mas o cenário constrói um relatório uniforme. O `AtmosphereCoupling` publica o pior terço, e o trem aplica esse valor a **todas** as rodas, em qualquer pavimento (§1) |
| 2 | Aquaplanagem dinâmica pela **sustentação hidrodinâmica da pegada** (Horne & Dreher 1963, NASA TN D-2056): a pressão de estagnação da água sob o pneu divide a carga entre a água e o contato seco. O atrito só age na parte em contato; o centro de pressão à frente do eixo gera o **momento que desacelera a roda** | V_p = 9·√p kt sai do equilíbrio ½ρ_w·V²·C_L = p, em vez de ser um degrau a 0,85·V_p como hoje. A desaceleração da roda (V_p de 7,7·√p ao tocar com a roda parada, Horne 1968) também sai dele |
| 3 | **Arrasto do contaminante** (deslocamento e impacto do *spray*) pelo método da EASA AMC 25.1591 e da ESDU 83042 / 98001 [verificar o texto em vigor] | Hoje é só "resistência ao rolamento × (1 + 0,3·profundidade em mm)" [est] |
| 4 | Lâmina d'água pela **fórmula de Gallaway** (FHWA-RD-79-31, 1979) com a inclinação transversal (Anexo 14: 1–1,5 %), a textura e o *grooving* do pavimento; evaporação por transferência de massa; neve pelo equivalente em água da precipitação e pela compactação do tráfego; gelo por chuva congelante ou água sobre pavimento abaixo de 0 °C | Os acúmulos e a drenagem têm literatura de engenharia rodoviária e aeroportuária; o RCAM transforma o estado em código |
| 5 | **Temperatura do pavimento** por condução 1D numa laje (asfalto ou concreto, 6 nós até 0,5 m), forçada por sol, céu, ar e vento | O gelo e a neve dependem da superfície, não do ar (pesquisa 13 §5.2, §10). A B2 trata a superfície natural; a pista é um material próprio |
| 6 | **Água não sustenta rodas.** Sobre `SurfaceType.Water`, a superfície deixa de ser chão para o trem. Rodas, nacelas e fuselagem recebem **forças hidrodinâmicas** (impacto de Wagner e von Kármán, planeio, empuxo do volume submerso) | Lido no código: a água é hoje um chão com μ 0,08 e rolamento ×20. O trem apoia o avião nela como numa pista (§1) |
| 7 | **Mar:** o espectro de vento local de hoje (Pierson–Moskowitz, só no render) mais o **marulho do WAVEWATCH III** (NOAA, domínio público, pelo NOMADS como o GFS). Mesma superfície para física e render (alturas, não só inclinações) | O marulho vem de tempestades distantes e não segue o vento local (pesquisa 13 §11, §29.18) |
| 8 | ***Shimmy*** com um grau de liberdade de torção na perna do nariz, com o pneu de "tangente reta" de von Schlippe e Dietrich (o comprimento de relaxação já existe no `TyreModel`), o amortecedor de *shimmy* e a folga, como dados do pacote | É o modelo clássico de estabilidade (Pacejka cap. 9; Somieski 1997; Besselink 2000). Hoje a direção é cinemática (`MoveTowards`) e não tem esse modo |
| 9 | **Solo mole** pela terramecânica de Bekker–Wong (pressão × afundamento, resistência de compactação) por classe de solo e umidade (da B2) | A grama e a terra são hoje fatores fixos (aderência 0,55, rolamento ×4). A saída de pista na grama molhada e a pista de terra depois da chuva dependem do afundamento |
| 10 | **Desempenho de pouso no momento da chegada** (AC 25-32, SAFO 15009) calculado das tabelas do próprio simulador por RWYCC, com o fator de 1,15, e mostrado ao instrutor e ao planejamento | As tabelas de decolagem já saem de decolagens simuladas (`performance.json`); o pouso fica igual |

Incertezas:
- **C_L da pegada** (Horne usa ≈ 0,7 implícito em 9·√p). A dependência da profundidade da água em relação à profundidade
  dos sulcos do pneu é empírica [est]; o teste da §6 ajusta contra os dados de esteira da NASA (TN D-2056, TN D-4406).
- **Coeficientes do arrasto de *spray*** (ESDU 98001) dependem da geometria de cada avião (posição das nacelas e dos
  flaps em relação ao leque do pneu). Por pacote, como dados com proveniência.
- **Depósito de borracha:** não há dado real por aeroporto. Proposta: nível por categoria de tráfego do aeroporto (o
  OurAirports dá o tipo) e ajuste pelo instrutor, faixas do ICAO Doc 9137 parte 2 [verificar a edição].
- **Validação da amerissagem:** o US1549 (NTSB/AAR-10/03) tem as condições do toque. As acelerações exatas do FDR
  e o regime de dano precisam ser conferidos no relatório [verificar]. Há ensaios de modelos de transporte da NACA/NASA
  em tanque [verificar quais estão publicados e livres].
- **Limites de vento cruzado por RWYCC** do A320 (FCOM) e do 737: como dados do pacote, com a fonte de cada um
  [verificar].

## 1. O que existe (lido no código em 2026-10-15)

- **Contaminante e RWYCC:** `Environment/Surface/RunwayCondition.cs`:
  - `RunwayContaminant` (14 tipos do GRF);
  - `RunwayCondition.Assess` (RCAM da Circular 355);
  - `RunwayConditionReport` (três terços, `At(fraction)`, `Lowest`).
- **Do clima à pista:** `WeatherScenarioMapper.BuildRunway`:
  - o contaminante do cenário, ou o da precipitação: chuva fraca 0,5 mm, moderada 2 mm, forte 5 mm, neve, mistura,
    congelante;
  - sempre **uniforme** nos três terços (`RunwayConditionReport.Uniform`);
  - **sem tempo**: começa a chover e a pista está molhada no mesmo instante; para de chover e ela seca no mesmo instante.
- **O que a física recebe:** `AtmosphereCoupling` publica `weather.runway_rwycc`, `weather.runway_contaminant` e
  `weather.runway_contaminant_depth_mm`, **o pior terço**.
  - O `LandingGearComponent` usa o pior entre esse valor, `runway.rwycc` (do instrutor) e o `GroundSample.Rwycc` da
    roda (`AirportSet`: **uma** condição por aeroporto, `AirportRunwayCondition`).
  - Esse pior vale para **toda roda**, em pista, *taxiway* ou pátio, e longe do aeroporto também.
- **Atrito:** `FlightDynamics/GroundReactions/SurfaceFriction.Evaluate`:
  - fator do μ de pico por RWYCC (AC 25-32 tabela 2; 25.109(c) para molhado);
  - código 2 abaixo de 0,85·V_p: metade do molhado (≤ 0,163); acima, 0,053. É um degrau na velocidade;
  - a resistência ao rolamento do contaminante é ×(1 + 0,3·mm) até 13 mm [est];
  - fora do pavimento, fatores fixos: grama, terra, cascalho e água (0,08 e rolamento ×20).
- **Pneu:** `TyreModel` e `TyreDefinition`: ponto de contato único, deflexões transitórias (comprimentos de relaxação),
  característica combinada, V_p = 9·√p. Sem temperatura do pneu nem pressão variável. O freio tem modelo térmico
  (`BrakeModel`, *fuse plugs*).
- **Direção do nariz:** `ReadInputs` move o ângulo para o comando a `SteeringRate` (cinemático). Sem grau de liberdade
  de torção, sem amortecedor de *shimmy*.
- **Rugosidade:** `World/Airports/SurfaceRoughness` (perfil ISO 8608 pelo IRI por material). Sem textura (micro e
  macro) nem *grooving* nos dados do aeroporto: `RunwayCondition.Grooved` existe, mas nada o preenche.
- **Água:**
  - `SurfaceType.Water` ("no support for wheels", diz o comentário), mas o trem calcula penetração e força normal
    sobre ela como sobre qualquer chão;
  - **o avião pousa na água e rola** com μ 0,08 e muito arrasto (efeito lido no código; o primeiro teste da §6 mede);
  - não há empuxo nem impacto hidrodinâmico, e a fuselagem não tem pontos de contato na água.
- **Mar:** `Environment/Ocean`:
  - `OceanSpectrum`: Pierson–Moskowitz de mar plenamente desenvolvido pelo vento de 10 m, Cox–Munk, espuma;
  - `OceanWaveField`: Tessendorf, dois *cascades* de 128², **só inclinações**, para o render.

  A física não vê ondas. Não há marulho, *fetch* nem duração.
- **Desempenho:** só de decolagem (`FlightDynamics/Performance/TakeoffPerformanceModel`,
  `Simulation/Performance/TakeoffPlanning`). O pouso é validado em testes (`LandingDistanceTests`: 737 D6-38A004 ±5 %;
  `A320LandingTests`), mas não há cálculo de pouso no jogo.

## 2. Fontes de dados e licenças

| Fonte | Uso | Licença |
|---|---|---|
| NASA TN D-2056 (Horne & Dreher 1963), TN D-4406 (Horne, Yager & Taylor 1968), TP-2917 (737/727 em pista molhada e contaminada) | aquaplanagem, μ molhado, desaceleração da roda | domínio público |
| FAA AC 25-32 (2015), SAFO 15009 (2015), 14 CFR 25.109 | RWYCC × μ, distância na chegada, fator 1,15 | domínio público |
| EASA CS-25 AMC 25.1591 | arrasto de deslocamento e de *spray*, μ por contaminante | público (EASA) |
| ESDU 83042, 98001 | leque de *spray* e arrasto de impacto | pago: só citado; os coeficientes por pacote vêm da AMC ou ficam [est] |
| FHWA-RD-79-31 (Gallaway et al. 1979) | lâmina d'água pela drenagem | domínio público |
| ICAO Anexo 14 vol. I, Doc 9137 parte 2, Circular 355 | inclinações, textura, borracha, RCAM | citado |
| NOAA WAVEWATCH III (`gfswave.tHHz.global.0p25`), pelo NOMADS (recorte) ou pela AWS (`noaa-gfs-bdp-pds/gfs.YYYYMMDD/HH/wave/gridded/`, por `.idx`) | verificado em 2026-10-15 no `.idx` do f006 de 2026-10-14 12Z: `HTSGW`, `PERPW`, `DIRPW` (total); `WVHGT`, `WVPER`, `WVDIR` (mar de vento); `SWELL`, `SWPER`, `SWDIR` em 3 trens ("1/2/3 in sequence"); vento a 10 m | domínio público |
| NTSB/AAR-10/03 (US1549) | condições do toque na água do A320 | domínio público |
| Wong, *Theory of Ground Vehicles* (4.ª ed.), tabelas de Bekker | parâmetros de solo | citado |
| Pacejka, *Tire and Vehicle Dynamics* cap. 9; Somieski 1997 (*Aerospace Science and Technology* 1:545); Besselink 2000 (tese, TU Eindhoven) | *shimmy* | citados |

## 3. Modelo

### 3.1 Estado da superfície da pista (`RunwaySurfaceState`, Environment)

**Por pista e por terço:**
- lâmina d'água h_w (m);
- neve: equivalente em água, densidade (seca, úmida, compactada);
- gelo (m);
- temperatura do pavimento: 6 nós até 0,5 m;
- depósito de borracha: fração da macrotextura perdida, só na zona de toque.

Constantes da pista:
- material (do OurAirports e do OSM);
- inclinação transversal (padrão 1,5 %; do OSM quando houver);
- largura;
- textura média;
- *grooving*;
- um estado para *taxiways* e pátio (sem borracha).

**Integração** num *rate group* lento (1 Hz), no `WeatherDirector`, como parte do snapshot (imutável na borda do passo).

**Água:**
- dh_w/dt = P − D(h_w) − E − I;
- P: precipitação (mm/h do cenário ou do campo B1.1);
- D: escoamento lateral. A lâmina de equilíbrio sob chuva constante é a de Gallaway:
  WFD = 0,01485·T^0,11·L^0,43·I^0,59/S^0,42 − T (em polegadas), com T a textura, L o caminho de drenagem (meia largura
  dividida pelo cosseno do ângulo entre o caminho e a pista), I a chuva e S a inclinação;
- a lâmina relaxa para o equilíbrio com a constante de tempo da onda cinemática do escoamento (Manning; minutos);
- com *grooving*, a lâmina acima da textura escoa pelos sulcos e só passa de 3 mm com chuva forte [est, ajustar pela
  AC 150/5320-12 da FAA];
- E: evaporação por transferência de massa, E = ρ·C_E·U·(q_sat(T_s) − q_a), com C_E ≈ 1,3e-3 (Dalton) e T_s do
  pavimento;
- I: infiltração (zero no pavimento; o solo mole é da §3.6).

**Neve:**
- entra o equivalente em água da precipitação de neve;
- a densidade evolui (compactação por tempo e por passagens de roda, que a T1 fornece depois; até lá, pelo horário do
  aeroporto [est]);
- derrete com o balanço de energia do pavimento;
- **limpeza** e **tratamento químico** são ações do instrutor (e da T1, com veículos de solo).

**Gelo:**
- chuva ou garoa congelante sobre o pavimento abaixo de 0 °C;
- água da lâmina que congela quando o pavimento cruza 0 °C (calor latente no nó da superfície).

**Pavimento:**
- condução 1D implícita (Crank–Nicolson), com as propriedades do asfalto ou do concreto (condutividade, capacidade
  térmica, albedo 0,1 / 0,3, emissividade 0,93) [valores tabelados, com fonte no código];
- topo: sol direto e difuso (`Environment/Celestial` e as nuvens), onda longa do céu (Brutsaert 1975, pela coluna) e
  convecção pelo vento;
- base: temperatura média anual [est, da climatologia do campo].

**RWYCC de saída:** o contaminante dominante e a profundidade de cada terço passam pelo `RunwayCondition.Assess`
(RCAM), com a temperatura do **ar** que a RCAM usa (−15 °C para neve compactada).

**Relatório publicado:** o "*RWYCC 5/5/3*" de cada pista vai para o ATIS (T2) e para o instrutor.

**Entrada do METAR:** o grupo de estado da pista (`R…/`), quando existe, e o relatório do instrutor **ajustam o
estado** (não substituem o código), para a física continuar coerente com o que se vê.

### 3.2 O que a roda vê

- `GroundSample` passa a carregar, por ponto:
  - a lâmina d'água;
  - a profundidade e a densidade da neve ou da lama;
  - o gelo;
  - a textura (micro e macro);
  - a temperatura da superfície.

  A `World` responde pelo terço da pista em que o ponto está (do eixo e da cabeceira) ou pelo estado de *taxiway* e
  pátio.
- `runway.rwycc` do instrutor continua existindo como **piso** (o "pior entre" de hoje).
- Some a aplicação global de `weather.runway_rwycc` a todas as rodas. As variáveis `weather.runway_*` continuam
  publicadas (agora a pista em uso), para o HUD e os scripts.

### 3.3 Pneu sobre contaminante

**Sustentação hidrodinâmica** (aquaplanagem dinâmica):
- L_h = ½·ρ_w·V²·C_L·A_p·φ(h_w/d_g);
- A_p: área da pegada (≈ F_z/p);
- d_g: profundidade dos sulcos do pneu (dado do pacote, desgaste ajustável);
- φ: fração da pegada coberta pela cunha d'água, de 0 com água abaixo da textura até 1 com h_w ≥ d_g [est];
- C_L: escolhido para reproduzir V_p = 9·√p com h_w ≥ d_g;
- a carga em contato seco é F_c = max(0, F_z − L_h). O atrito e a força lateral escalam com F_c.

**Momento de desaceleração da roda:**
- o centro de pressão da cunha fica à frente do eixo (Horne: ~0,4 do comprimento da pegada [est]);
- M = L_h·e soma ao torque da roda;
- emerge a desaceleração e o V_p de 7,7·√p para uma roda parada no toque, que **não gira** acima dessa velocidade.

**Aquaplanagem viscosa:**
- a curva molhada do 25.109(c) vale para uma textura de referência;
- a perda de microtextura (borracha, pavimento polido) desloca a curva para baixo pelo fator de textura da ESDU 71026
  [verificar a referência exata] ou pelas medições da NASA TP-2917.

**Borracha revertida:** roda travada (anti-skid desligado ou em pane), pista molhada e velocidade acima de ~20 kt
[est]:
- a temperatura da pegada (§3.4) passa de 200 °C [est] e gera vapor;
- μ_slide cai para ~0,05 (Horne et al. 1968);
- o pneu fica com a marca de "borracha revertida" (dano).

**Arrasto do contaminante:**
- deslocamento: D_d = ½·ρ_c·V²·C_D·b·h_c por pneu, com C_D ≈ 0,75 [verificar na AMC 25.1591], decaindo acima de V_p,
  quando o pneu planeia;
- impacto do *spray*: o leque de cada pneu atinge a fuselagem, a nacela e os flaps; um coeficiente por pacote ×
  ½·ρ_c·V² (AMC 25.1591; ESDU 98001);
- os dois entram como força no ponto de contato e no ponto de impacto (momento de arfagem);
- a ingestão de água pelo motor fica com a M1.

### 3.4 Temperatura e pressão do pneu

- **Calor gerado** por histerese: Q = η·F_z·V·C_rr, com η ≈ 0,8 da energia de rolamento virando calor na carcaça.
- **Na pegada, ao frear derrapando:** μ·F_z·V_slip.
- **Massa térmica:** carcaça e ar.
- **Arrefecimento** convectivo pelo vento relativo, pela roda e pelo freio quente vizinho (o `BrakeModel` já tem a
  temperatura da roda; o pneu troca calor com ela).
- **Pressão:** p = p₀·T/T₀ (gás ideal a volume constante).
- O V_p e a rigidez acompanham a pressão.
- **Limites:**
  - velocidade nominal (TSO-C62e: 225 mph típico [verificar por pacote]);
  - temperatura máxima do pneu [est por pacote].

  Acima deles a falha é probabilística determinística (semente do voo), pelo contrato de panes da A1. O *fuse plug*
  continua sendo o do freio.
- **Táxi longo:** a temperatura sobe com a distância e a carga. É o limite de "km de táxi" dos fabricantes.

### 3.5 *Shimmy* do trem de nariz

- **Grau de liberdade:** ângulo de torção ψ da perna em torno do eixo de esterçamento, além do comando.
  - I_ψ·ψ̈ = M_pneu + M_amortecedor + M_rigidez(ψ − ψ_cmd) + M_folga;
  - M_pneu = −F_y·e − M_z, com e o *trail* mecânico (dado do pacote) e M_z o momento auto-alinhante;
  - o deslocamento lateral do pneu sai do comprimento de relaxação (já em `TyreModel`, o modelo de "tangente reta").
- **Amortecedor de *shimmy*:**
  - linear ou quadrático, com folga (zona morta);
  - dados por pacote: A320 e 737, os valores do fabricante quando houver, senão [est] com a fonte do método.
- **Integração:** junto da roda, nos subpassos de 960 Hz. O modo fica entre 10 e 30 Hz.
- **Resultados:**
  - a fronteira de estabilidade (velocidade × amortecimento) deve sair a do modelo publicado de Somieski;
  - com o amortecedor "falho" (pane da A1), o nariz vibra acima da velocidade crítica e o piloto sente pela E6.

### 3.6 Solo mole

- **Pressão × afundamento de Bekker:** p = (k_c/b + k_φ)·z^n.
- **Resistência de compactação:** R_c = b·(k_c/b + k_φ)·z^(n+1)/(n + 1).
- **Tração máxima de Mohr–Coulomb:** c·A + W·tan φ.
- **Parâmetros:** por classe de solo (WorldCover da B2 × textura do solo [fonte a escolher na B2]) e umidade (B2, ou a
  chuva acumulada da §3.1 enquanto a B2 não existe), das tabelas de Wong.
- **Grama:** camada de raízes por cima, com coesão maior [est].
- **No trem:** o afundamento soma à deflexão vertical; a resistência entra como força longitudinal; o μ lateral cai.
- **Pistas de terra e grama** (o `SurfaceType`) usam o mesmo modelo, não mais os fatores fixos.
- **Saída de pista:** o avião afunda e desacelera como na terra real. As áreas de frenagem EMAS (FAA AC 150/5220-22B),
  onde o OSM as marcar, são um material próprio com curva de esmagamento [verificar a etiqueta do OSM].

### 3.7 Mar

**Superfície:**
- η(x, t) = mar de vento local (o `OceanWaveField` de hoje, agora também com **alturas** e o deslocamento horizontal de
  Tessendorf) + **marulho**;
- o marulho são até 3 trens de ondas de Airy, com altura significativa, período de pico e direção do WAVEWATCH III, e
  espalhamento estreito (cos^2s com s alto) e espectro JONSWAP de γ = 3,3;
- o mar de vento passa a respeitar **fetch e duração** (JONSWAP com o fetch até a costa pela máscara de terra da
  `World`): lagos e baías não têm o mar do oceano aberto.

**Física:**
- `IGroundProvider.WaterSurface(lat, lon, t)` devolve a altura, a normal e a velocidade orbital da superfície. É a
  mesma soma que o render desenha: o mesmo espectro e a mesma semente, avaliados na CPU nos pontos de contato (dezenas
  por passo, soma direta das componentes de baixa frequência + FFT dos dois *cascades* no tempo do quadro);
- critério: CPU = GPU a 1 mm.

**Fonte:** `Simulation/Weather/WaveFieldSource`. Mesmo padrão do `GfsFieldSource`: NOMADS por recorte, cache, modo sem
rede; sem rede, o mar de vento pelo vento do campo.

### 3.8 Amerissagem

**Contato com a água** (pontos novos no pacote: um casco de seções da fuselagem, as nacelas, as pontas de asa e o
trem):
- **Impacto e planeio:** a teoria de momento de von Kármán (1929) e Wagner (1932) por seção:
  F_n = d/dt(m_a·v_n), com m_a = ½·π·ρ_w·c(z)² por unidade de comprimento (c a meia largura molhada); a correção de
  Wagner para a elevação da superfície; arrasto de planeio pela pressão e pelo atrito;
- **Empuxo:** ρ_w·g·V_submerso pela geometria das seções;
- **Arrasto e momento** do trem baixado na água: o trem abaixado é uma das causas de capotamento. A recomendação é
  amerissar com o trem recolhido.

**Dano:**
- a pressão de impacto acima do limite da estrutura (dado do pacote; ex.: o painel de pressurização traseiro do A320
  no US1549) abre uma brecha;
- a brecha alaga o compartimento pela área e pela profundidade (Torricelli), e o avião perde flutuação no tempo;
- as válvulas de *ditching* (o botão DITCHING do A320 fecha as válvulas abaixo da linha d'água) reduzem o alagamento:
  o pacote liga o botão às áreas de entrada.

**Validação:**
- US1549: toque a ~125 kt, α ~9,5° e afundamento de ~12,5 ft/s [verificar no relatório];
- o avião flutua e a cauda afunda primeiro;
- a desaceleração e o tempo até parar ficam dentro do registrado.

### 3.9 Desempenho de pouso no momento da chegada

- Uma ferramenta gera a tabela de pouso de cada pacote voando o próprio simulador, como o `performance.json` da
  decolagem:
  - massa × altitude × temperatura × vento × inclinação × RWYCC 6…1 × autobrake / manual × reversos;
  - procedimento da AC 25-32: distância no ar de 1 500 ft para RWYCC ≤ 5 [verificar o valor] e frenagem com o μ da
    física.
- No jogo:
  - "distância de pouso na chegada" = tabela × 1,15 (SAFO 15009), contra o comprimento disponível da pista em uso;
  - mostrada na página do instrutor, no planejamento do SETUP e no ATIS (T2).
- **Vento cruzado máximo por RWYCC:** dado do pacote, com a fonte, mostrado com a mesma regra.

## 4. Entradas e saídas, referenciais, dependências, frequência

- **Barramento** (novos):
  - por roda e perna: `gear.<leg>.tyre_temp_c`, `.tyre_pressure_psi`, `.hydroplaning` (0–1, fração da carga na água),
    `.contact_load_n`, `.contaminant_drag_n`;
  - nariz: `gear.<leg>.shimmy_deg` (amplitude);
  - pista: `runway.water_depth_mm`, `runway.surface_temp_c`, `runway.rwycc_thirds` (3 inteiros codificados, o
    "5/5/3"), na pista em uso;
  - mar: `ocean.wave_height_m` (altura significativa), `ocean.swell_period_s`;
  - amerissagem: `damage.hull_breach` e `hull.flooded_m3`.
- **Referenciais:**
  - pista: ao longo do eixo a partir da cabeceira em uso (terços), transversal à direita;
  - mar: ENU local com x a leste e z ao sul no render (como o `OceanWaveField`), convertido em NED na física.
- **Dependências** (sem aresta nova no grafo):
  - `Environment`: `RunwaySurfaceState`, pavimento, lâmina, neve, gelo, marulho e mar com *fetch*;
  - `Physics`: `GroundSample` ampliada; `IGroundProvider.WaterSurface`;
  - `World`: terço da pista por ponto, material, *grooving*, inclinação, máscara de terra para o *fetch*, EMAS;
  - `FlightDynamics`: pneu (sustentação hidrodinâmica, arrasto, temperatura e pressão), *shimmy*, terramecânica, o
    componente de contato com a água (`HydrodynamicContactComponent`);
  - `Packages`: dados do pneu (sulcos, velocidade nominal, temperatura máxima), do *shimmy*, das seções do casco e dos
    coeficientes de *spray*;
  - `Simulation`: o estado da superfície no `WeatherDirector`, o `WaveFieldSource`, o planejamento de pouso;
  - `Engine`: o render do mar com alturas e marulho, a pista molhada pelo estado (a umidade visual já existe em
    `AirportRunwayCondition.Wetness`), a neve e o gelo;
  - `Game`: instrutor e SETUP.
- **Frequência:**
  - estado da pista a 1 Hz;
  - pneu, *shimmy* e água a 240 Hz, com os subpassos de 960 Hz do trem;
  - superfície do mar no tempo do passo, nos pontos de contato.

## 5. Limites de validade

- A lâmina d'água por Gallaway é um equilíbrio de drenagem de superfície plana. Ignora:
  - poças em depressões (a rugosidade do pavimento não está em escala de cm no DEM);
  - o vento empurrando a água.
- A aquaplanagem é a de um pneu de ponto único (sem a forma da pegada). A NASA TN D-2056 dá a ordem de grandeza; o
  ajuste fica em ±10 % no V_p.
- O *shimmy* linear com folga reproduz a fronteira de estabilidade e o ciclo limite. Não reproduz a flexibilidade
  lateral da perna (o modo de *gear walk*): os parâmetros de Besselink ficam para depois, com dado.
- A terramecânica de Bekker vale para afundamentos menores que o raio da roda. Atolar até o eixo é um limite.
- A amerissagem por teoria de faixas não capta o jato lateral, a cavitação nem a ventilação do casco. O resultado é a
  ordem de grandeza das cargas e a atitude, não a dinâmica de CFD.
- O marulho do WAVEWATCH III tem a resolução de 0,25°: não vê a refração perto da costa.

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `WaterDoesNotHoldTheWheels` | `GroundReactions/WaterContactTests.cs` | antes da mudança, medir e registrar: o 737 "pousa" na água e rola. Depois: o trem não sustenta, a fuselagem entra na água e flutua com o calado dado pelo empuxo do volume a 2 % |
| `HydroplaningSpeedEmergesFromTheFootprintLift` | `GroundReactions/HydroplaningTests.cs` | pneu de 207 psi rolando sobre 10 mm de água: F_c → 0 em V = 9·√p kt ± 5 %; com a roda parada no toque, o giro não começa acima de 7,7·√p ± 5 % (TN D-2056, TN D-4406) |
| `WheelSpinsDownWhenHydroplaning` | idem | acima de V_p, sem freio, a roda desacelera e chega a < 20 % da velocidade de rolamento em menos de 2 s [est; conferir com os registros de esteira da NASA] |
| `WetBrakingStillMatches25109` | idem | com h_w ≤ 1 mm e textura de referência, o coeficiente de frenagem efetivo × 25.109(c) a 2 % (o teste de hoje continua) |
| `RevertedRubberNeedsALockedWheel` | idem | anti-skid desligado, pista molhada e 80 kt: depois do travamento, μ_slide 0,05 ± 0,02 e marca de dano; com anti-skid, nunca |
| `ContaminantDragMatchesAmc251591` | `GroundReactions/ContaminantDragTests.cs` | 13 mm de lama e 100 kt: arrasto de deslocamento por pneu = fórmula da AMC a 2 %; decolagem do A320 com 13 mm de água: aceleração menor e distância maior, na ordem das tabelas de contaminante da Airbus [verificar se públicas; senão, AC 25-32 apêndice] |
| `WaterFilmFollowsGallaway` | `Surface/RunwaySurfaceTests.cs` | chuva constante de 10, 25 e 50 mm/h, pista de 45 m com 1,5 %: lâmina de equilíbrio = Gallaway a 5 %; *grooving* abaixo de 3 mm até 25 mm/h [est] |
| `RunwayDriesAfterTheRain` | idem | depois da chuva, a lâmina volta a < 0,1 mm em tempo da ordem de dezenas de minutos ao sol, mais de horas à noite com ar úmido (medido; sem aceite fixo até haver dado de comparação) |
| `ThirdsDifferWithRubberAndTraffic` | idem | a mesma chuva dá RWYCC pior na zona de toque com borracha (5/5/5 → 3/5/5 no limiar do Doc 9137) |
| `PavementFreezesBeforeTheAir` | idem | noite clara, ar a +1 °C e vento fraco: o pavimento passa abaixo de 0 °C pela onda longa, e a garoa vira gelo (RWYCC 0–1) com o ar acima de zero |
| `RwyccComesOutOfTheState` | idem | todos os casos da RCAM (Circular 355) reproduzidos a partir de estados físicos equivalentes |
| `EachWheelSeesItsThird` | `GroundReactions/RunwayThirdsTests.cs` | 5/5/2: o pouso desacelera menos no último terço; a roda na *taxiway* não vê o código da pista |
| `TyreHeatsOnALongTaxi` | `GroundReactions/TyreThermalTests.cs` | 737 com MTOW, 10 km de táxi a 20 kt: elevação de temperatura e de pressão na faixa publicada pelos fabricantes de pneu [verificar a fonte; Michelin/Goodyear *data books* são públicos] |
| `NoseShimmyStabilityBoundary` | `GroundReactions/ShimmyTests.cs` | com os parâmetros de Somieski (1997): a velocidade crítica × amortecimento sai a do artigo a 5 %; com o amortecedor da pane, o ciclo limite aparece acima dela |
| `SoftGroundSinksAndDrags` | `GroundReactions/TerramechanicsTests.cs` | roda em areia de Wong: afundamento e resistência de compactação = Bekker analítico a 1 %; saída de pista na grama molhada desacelera mais que na seca |
| `OceanHeightsAreTheSameOnCpuAndGpu` | `Ocean/OceanSurfaceTests.cs` | 1 000 pontos: altura da CPU × leitura do render a 1 mm |
| `SwellIndependentOfLocalWind` | idem | WAVEWATCH III versionado com marulho de 3 m / 12 s e vento local de 2 m/s: H_s total ≈ √(H_swell² + H_vento²) a 5 % |
| `FetchLimitsTheLakeSea` | idem | lago com fetch de 5 km e 15 m/s: H_s de JONSWAP com fetch a 5 %, menor que o PM do oceano |
| `Us1549DitchingIsSurvivable` | `A320/A320DitchingTests.cs` | condições do US1549: o avião não capota, flutua, a cauda afunda primeiro; pico de carga e tempo até parar na faixa do NTSB [verificar os números] |
| `LandingDistanceAtArrival` | `Performance/LandingPerformanceTests.cs` | tabela gerada × pousos simulados a 2 %; fator 1,15; com RWYCC 3 a distância cresce como no exemplo da AC 25-32 |
| `SurfaceStepsAllocateNothing` | `AllocationAssert` | 0 bytes por passo com água, *shimmy* e terramecânica ativos |
| testes de hoje | `B737*`, `A320*`, `LandingDistanceTests` | continuam verdes no seco (a física do seco não muda) |

Verificação no jogo:
- chuva forte em SBGR com a pista enchendo de água e a pouso medido;
- garoa a 0 °C ao amanhecer;
- o 737 parando na grama molhada;
- o A320 na baía da Guanabara com marulho;
- o US1549 no Hudson;
- capturas do mar com marulho e da pista molhada (o render usa o mesmo estado).

## 7. Prioridade e custo

- **Prioridade:** P2, no bloco de clima (item 10 da ordem).
  - Depende da B1.1 (precipitação do campo, temperatura e vento sobre a pista). Partes dependem da B2 (umidade do solo
    para o solo mole) e da T1 (compactação da neve e borracha por tráfego).
  - A aquaplanagem física e o "água não sustenta rodas" podem vir antes, sozinhos (não dependem de nada).
- **Esforço:**
  - estado da pista, pavimento, drenagem e neve: 5 dias;
  - por terço na `World` e na roda: 2 dias;
  - aquaplanagem, arrasto e borracha revertida: 4 dias;
  - temperatura do pneu: 2 dias;
  - *shimmy*: 3 dias;
  - terramecânica: 3 dias;
  - mar (alturas, *fetch*, WAVEWATCH III): 4 dias;
  - amerissagem: 6 dias;
  - desempenho de pouso: 3 dias;
  - render (pista e mar): 3 dias;
  - validação: 3 dias.
- **CPU:**
  - pista a 1 Hz < 0,1 ms;
  - por roda e passo, + < 0,5 µs;
  - superfície do mar nos pontos de contato < 20 µs por passo [est, medir].
- **Rede:** o WAVEWATCH III recortado, ~50 kB por hora [est].

## 8. Arquivos que mudam ou nascem

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Surface/RunwaySurfaceState.cs`, `PavementThermal.cs`, `WaterFilm.cs` (novos) | estado da pista por terço, pavimento, drenagem, neve, gelo |
| `src/WingSim.Environment/Surface/RunwayCondition.cs` | RCAM a partir do estado |
| `src/WingSim.Environment/Weather/WeatherScenarioMapper.cs`, `WeatherSnapshot.cs` | relatório por pista e por terço a partir do estado; sem "uniforme imediato" |
| `src/WingSim.Environment/Ocean/` | alturas e deslocamento; JONSWAP com *fetch*; marulho; `OceanSurface` comum à CPU e à GPU |
| `src/WingSim.Physics/Contact/IGroundProvider.cs` | `GroundSample` com água, neve, gelo, textura e temperatura; `WaterSurface` |
| `src/WingSim.World/Airports/*` | terço da pista por ponto, material, *grooving*, inclinação; EMAS do OSM; `AirportRunwayCondition` substituída pelo estado |
| `src/WingSim.FlightDynamics/GroundReactions/SurfaceFriction.cs`, `TyreModel.cs`, `LandingGearComponent.cs` | sustentação hidrodinâmica, desaceleração da roda, arrasto, borracha revertida, temperatura e pressão do pneu, *shimmy*, terramecânica; o `weather.runway_*` global sai do trem |
| `src/WingSim.FlightDynamics/GroundReactions/HydrodynamicContactComponent.cs` (novo) | casco por seções, impacto, planeio, empuxo, brechas e alagamento |
| `src/WingSim.Packages` | dados novos de pneu, *shimmy*, casco, *spray* |
| `data/aircraft/a320-214/`, `data/aircraft/b737-max8/` | os dados acima com fonte; `performance.json` com o pouso; o botão DITCHING ligado às áreas de entrada (A320) |
| `src/WingSim.Simulation/Weather/WaveFieldSource.cs` (novo), `WeatherDirector.cs` | WAVEWATCH III; estado da pista no snapshot |
| `src/WingSim.Simulation/Performance/LandingPlanning.cs` (novo) | distância na chegada |
| `src/WingSim.Engine` (mar, pista), `src/WingSim.Shaders` | alturas do mar e marulho; pista molhada, neve e gelo pelo estado |
| `src/WingSim.Game/Menus/*` | relatório por terço, ações do instrutor (limpar, tratar), desempenho de pouso |
| `tools/performance/` (novo) | geração das tabelas de pouso |
| testes e dados | §6 |
| documentos | `docs/CODEMAP.md`, READMEs dos projetos e dos pacotes, `docs/AIRCRAFT_PACKAGES.md` (dados novos), `CREDITS.md` (WAVEWATCH III), pesquisa 13 (§5.2, §10, §11, §20, §29.18), backlog 08 |
