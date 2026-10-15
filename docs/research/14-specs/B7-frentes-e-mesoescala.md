# B7 — Frentes e mesoescala sintética: frentes mais finas que a grade, zona frontal, nuvens e chuva frontais, advecção

Frente ★ B7 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15)
(§2, §3.1, §21).

O campo 4D da [B1](B1-campo-4d.md) tem a resolução do GFS: uma frente fria real, com alguns km de largura na
superfície, aparece borrada em 2–3 células (50–75 km). Faltam:
- o salto de temperatura e o giro do vento numa passagem de frente;
- o cisalhamento e a turbulência na zona frontal;
- a linha de chuva estreita da frente fria;
- a sequência de nuvens da frente quente.

O B1 §5 empurrou "frentes mais finas que ~50 km" para as frentes B2–B4, que não as cobrem. Esta frente cobre:
- a **detecção** das frentes no próprio campo;
- as **frentes analisadas** pela NOAA, onde existem;
- o **afinamento** físico da zona frontal em 3D;
- as **nuvens e a precipitação** frontais;
- a **correção da posição** pelas passagens vistas nos METARs;
- a **advecção sintética**: uma frente que chega, no clima do menu, sem campo real.

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Detecção objetiva** no campo pelo *thermal front parameter* (TFP) de Renard & Clarke (1965), em θ_w a 850 hPa: TFP = −∇\|∇θ_w\|·∇θ_w/\|∇θ_w\|. A linha frontal fica onde TFP = 0, com \|∇θ_w\| acima de um limiar e a "zona de mascaramento" de Hewson (1998). A classificação (fria, quente, estacionária) vem do sinal da advecção de θ_w pelo vento normal à linha | Método padrão de frentes objetivas (Hewson 1998, *Meteorol. Appl.* 5:37; Jenkner et al. 2010). Usa só o que o campo já tem |
| 2 | **Frentes analisadas da NOAA**: o *Coded Surface Bulletin* do WPC (`https://www.wpc.ncep.noaa.gov/discussions/codsus` e `codsus_hr`, verificado em 2026-10-15). Texto com frentes, cavados e centros de pressão a cada 3 h, na América do Norte e nos oceanos vizinhos. Onde ele existe, a posição analisada vence a detectada | É a análise de um meteorologista; a observação vence o modelo onde existe (regra da B1). Fora da área do boletim, a detecção |
| 3 | **Afinamento da zona frontal:** o perfil suave do modelo ao atravessar a frente é trocado por um perfil em tangente hiperbólica de largura w (1–20 km [est por tipo]), **conservando a diferença entre os dois lados** que o campo dá. Ao longo da superfície frontal inclinada (fria 1:50–1:100, quente 1:100–1:300; Bluestein 1993 vol. II), a correção é ΔX(P, h, t) = X_afinado − X_campo, somada pela cache de cada avião, sem alocação | O modelo global está certo nos dois lados e errado na transição. A correção mexe só na transição. A física de T, p, q e vento continua coerente com a hidrostática (a pressão é integrada da T corrigida) |
| 4 | **Estruturas de mesoescala ligadas à frente:** o jato de baixos níveis à frente da fria (Browning & Pardoe 1973), o giro do vento e o cavado de pressão na linha, o cisalhamento e a turbulência pelo Richardson da zona afinada, a **linha de chuva estreita** (NCFR: convecção rasa de 1–5 km de largura, chuva forte, rajadas), a sequência Ci → Cs → As → Ns da quente, as faixas de chuva pós-frontais | Modelos conceituais de Browning (1986) e das esteiras transportadoras (Carlson 1980). As nuvens e a chuva entram no `CloudLayers` e no meio, a turbulência na `CloudTurbulence`: física e render da mesma origem |
| 5 | **Posição corrigida pelos METARs:** uma passagem de frente numa estação (giro do vento, queda de T, salto de pressão, rajada entre dois relatórios) fixa a hora da passagem ali. A linha frontal é deslocada para passar nas estações na hora observada | A B1 já corrige a camada limite pelos METARs. Sem isto, a frente do modelo chega 1–3 h antes ou depois do real e briga com a análise |
| 6 | **Advecção sintética no menu:** "uma frente chega em X min" no editor de clima. Duas massas de ar (as do menu e as de depois da frente), um tipo e uma velocidade constroem um campo sintético local com o mesmo modelo de zona frontal | Treino de passagem de frente sem depender do tempo real; pesquisa 13 §21 ("advecção sintética") |

Incertezas:
- **Largura w e inclinação por tipo**, e o limiar de \|∇θ_w\|: valores da literatura [est], escolhidos pelos testes contra
  as frentes do WPC e as séries de METAR (§6).
- **Movimento entre as horas do campo:** a linha frontal é detectada em cada tempo do campo e interpolada casando os
  segmentos. Quando o casamento falha (frontólise, oclusão), a frente some ou nasce com rampa de 30 min [est].
- **Oclusões:** a classificação de Hewson separa fria, quente e estacionária. A oclusão (TROWAL) sai como quente em
  altitude [aproximação a conferir].
- **O boletim do WPC** cobre só a área dele (latitudes médias do hemisfério norte, das Américas ao Atlântico e ao
  Pacífico). Para o Brasil não há equivalente aberto conhecido [verificar a carta sinótica da Marinha e do CPTEC/INPE:
  formato e termos].

## 1. O que existe

- `WeatherField` e `FieldColumnCache` (B1): campo de 0,25°, coluna no avião com gradientes; análise do METAR por
  interpolação ótima perto das estações. Não há nenhuma estrutura frontal; o gradiente horizontal é o do modelo.
- `WindFeature` (`Environment/Weather/WindQuery.cs`): contribuição local **de vento** (microburst, rajadas). Não mexe em
  T, q nem p. Uma frente precisa das três, então a correção entra na cache do campo (§3.3), não como `WindFeature`.
- `WeatherTransition`: muda de um cenário para outro no tempo, igual em todo lugar. Não é uma frente que **passa** por
  um ponto.
- `CloudLayers`: camadas uniformes na região, com cobertura local por ruído. A B1.1 traz a cobertura variável do campo.
  A B7 acrescenta as estruturas mais finas que a grade.

## 2. Fontes

| Fonte | Uso | Licença |
|---|---|---|
| Campo GFS/ECMWF (B1) | θ_w, vento, umidade para a detecção | domínio público / CC BY 4.0 |
| WPC *Coded Surface Bulletin* (`codsus`, `codsus_hr`) | frentes analisadas (fria, quente, estacionária, oclusa, cavado), centros de alta e baixa, a cada 3 h | domínio público (NWS) |
| METARs (B1) | passagens observadas | domínio público |
| Renard & Clarke 1965 (*Mon. Wea. Rev.* 93:547); Hewson 1998; Bluestein 1993 vol. II; Browning 1986 (*Wea. Forecasting* 1:23); Browning & Pardoe 1973 (*QJRMS* 99:619); Carlson 1980 (*Mon. Wea. Rev.* 108:1498) | método e modelos conceituais | citados |

## 3. Modelo

### 3.1 Linhas frontais

- **Detecção:** em cada tempo do campo, numa tarefa em segundo plano quando o campo chega (como os índices de CAT da
  B1.1):
  - θ_w a 850 hPa (com a correção por relevo da B1.1 onde 850 hPa está abaixo do chão);
  - TFP e as linhas TFP = 0 por *marching squares* na grade;
  - filtro: \|∇θ_w\| > limiar e comprimento > 300 km [est];
  - classificação pela advecção.
- **Do WPC:** as polilinhas do boletim mais recente para o horário do campo, decodificadas (os pontos têm 4 ou 7
  dígitos de lat/lon), substituem as detectadas que casam (distância média < 300 km [est]) dentro da área do boletim.
- **No tempo:**
  - os segmentos de dois tempos do campo são casados por proximidade, e a posição é interpolada linearmente;
  - a velocidade da frente sai da interpolação; ela é conferida contra o vento de 700 hPa normal à linha (as frentes
    andam com ele).
- **Correção pelos METARs:**
  - para cada estação que viu uma passagem (critérios: giro de direção > 45° e queda de T > 2 K em ≤ 1 h, ou o salto
    de pressão), a hora observada é comparada à hora do modelo;
  - o deslocamento da linha (km) é uma interpolação ótima ao longo da frente (L = 200 km [est]) das defasagens ×
    velocidade da frente.
- **Estrutura de dados:** `FrontalAnalysis` imutável: polilinhas por tempo, tipo, largura e inclinação, deslocamentos.
  Fica no snapshot junto do campo.

### 3.2 A zona frontal em 3D

- **Coordenada frontal:** para um ponto P na altura h, d = distância horizontal assinada à linha (positiva no lado
  frio) menos h/s, com s a inclinação da superfície frontal. A frente fria se inclina para trás, sobre o ar frio; a
  quente se estende à frente, sobre o ar quente.
- **Os dois lados:** X_frio e X_quente são os valores do campo a ±D da linha (D = 1,5 célula), na mesma altura, como a
  cache já amostra.
- **Perfil afinado:** X_afinado(d) = X_quente + (X_frio − X_quente)·½·[1 + tanh(d/w)].
- **Correção:** ΔX = X_afinado(d) − X_campo(P). Ela vale só na faixa |d| < D e vai a zero nas bordas; em T, q e no
  vento horizontal.
- **Pressão:** a coluna corrigida é integrada hidrostaticamente a partir do topo da zona, onde ΔT = 0. O cavado de
  pressão na linha aparece por consequência.
- **Jato de baixos níveis (fria):**
  - um máximo de vento paralelo à frente, do lado quente, a ~1 km e a 50–150 km da linha;
  - intensidade pela advecção quente do campo [est, Browning & Pardoe: 20–30 m/s];
  - ele entra como uma parcela do vento no mesmo ΔX.
- **Cisalhamento e turbulência:** o Richardson da zona afinada sai da coluna corrigida. A `CloudTurbulence` e a CAT da
  B1.1 o recebem sem código novo. O cisalhamento de baixa altitude na passagem é um evento de *windshear* real, que a
  A6 detecta.

### 3.3 Onde a correção entra

- **`FieldColumnCache`:** um termo de "perturbação de submalha":
  - um `ISubgridPerturbation` (B7 é o primeiro; a B3 usa o mesmo para as ondas de montanha) dá ΔT, Δe, Δu, Δv, Δw e
    Δln p em (P, h, t);
  - é somado por passo à amostra linear da cache, sem alocação;
  - a função é analítica na distância a polilinhas pré-processadas (segmentos com caixa delimitadora; a busca é por
    grade espacial grossa).
- **Render:** a coluna de referência do `WeatherDirector` recebe a mesma correção no ponto de referência. As nuvens e
  a precipitação frontais (§3.4) entram no `CloudLayers` e no meio como estruturas localizadas.
- **Contínua:** a correção é contínua em P, h e t (tanh, rampas). O teste de continuidade da cache vale com ela.

### 3.4 Nuvens e precipitação frontais

As estruturas de submalha:
- **Fria:**
  - **NCFR**, linha de convecção rasa de 1–5 km de largura sobre a linha: TCu e Cb raso até 3–4 km, chuva de
    30–100 mm/h [est, Browning], rajada e giro na passagem;
  - atrás dela, Sc e Cu pós-frontais;
  - à frente, onde a B4 confirmar o CAPE, a linha de instabilidade pré-frontal fica com a B4.
- **Quente:** sequência de 300–1 000 km à frente da linha:
  - Ci e Cs a ~8–10 km;
  - As baixando;
  - Ns com chuva contínua nos últimos 200–300 km;
  - St e chuvisco no setor quente.

  A base e o topo seguem a superfície frontal.
- **Estacionária:** como a quente, mais fraca.
- **Integração com a B1.1:**
  - as camadas do campo dão a cobertura em escala de grade;
  - a B7 modula, dentro da zona frontal, a cobertura (a linha da NCFR com cobertura 1 e largura de km), a base e o
    gênero;
  - a precipitação local vira uma intensidade por posição no meio (`AtmosphericMedium`), a mesma que a física (gelo,
    pista da W1, visibilidade) usa.
- **Render:** a linha da NCFR é uma camada convectiva com cobertura em faixa (a textura de cobertura por camada da
  B1.1 recebe a modulação da B7). Depois da R-FIX e da R2.0, como a B1.1.

### 3.5 Frente sintética (menu)

- **Editor de clima:** "frente fria / quente chegando".
  - Dados:
    - o tempo de agora (o cenário do menu);
    - o depois da frente: T, T_d, vento, QNH e nuvens;
    - o tipo;
    - a velocidade, a direção de onde vem e a hora da passagem.
  - Daí sai um `WeatherField` sintético local: duas massas de ar com o mesmo modelo de zona frontal (§3.2) e as
    estruturas do §3.4. Ele passa pela mesma cache, então física e render não sabem que é sintético.
- **Instrutor:** o mesmo, também com o tempo real, como cenário de treino ("frente fria em 20 min").

## 4. Entradas e saídas, referenciais, dependências, frequência

- **Barramento:**
  - `weather.front_distance_km` (assinada; positiva no lado frio);
  - `weather.front_type` (0 nenhuma, 1 fria, 2 quente, 3 estacionária, 4 oclusa);
  - `weather.front_source` (0 detectada, 1 WPC, 2 sintética).
- **Instrutor:** a página "Weather (instructor)" da B1.1 mostra as frentes no mapa; o globo do SETUP também.
- **Referenciais:**
  - polilinhas em lat/lon;
  - distâncias no plano tangente local do segmento mais próximo;
  - alturas na geométrica US-1976 da coluna.
- **Dependências** (sem aresta nova no grafo):
  - `Environment` (detecção, decodificação do WPC, zona frontal, estruturas, `ISubgridPerturbation`);
  - `Simulation` (`FrontalBulletinSource` com cache e modo sem rede; o editor);
  - `Engine` (cobertura modulada);
  - `Game` (editor e instrutor).
- **Frequência:**
  - detecção uma vez por campo;
  - boletim do WPC a cada 3 h (relógio de parede);
  - correção por passo, como a cache.

## 5. Limites de validade

- A zona frontal afinada é um modelo cinemático (perfil imposto), não dinâmico: não há frontogênese no tempo de
  simulação, além do que os tempos do campo trazem.
- A detecção pelo TFP dá frentes falsas em gradientes de relevo e costeiros. O filtro de comprimento e a máscara de
  terra alta [est] reduzem isso; o teste mede contra o WPC.
- Nos trópicos (Brasil ao norte de ~20° S) as frentes são fracas em θ e marcadas pela umidade e pelo vento. O TFP em
  θ_w ainda as vê, com menos certeza; o limiar é por latitude [est].
- As estruturas de nuvens são modelos conceituais, não a nuvem daquele dia: a posição e a intensidade vêm do campo e da
  frente; a forma é a típica.

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `TfpFindsAnAnalyticFront` | `Weather/FrontTests.cs` | campo sintético com uma zona de θ em tanh: a linha detectada a < 0,1 célula da verdadeira; tipo certo pela advecção |
| `DetectedFrontsMatchTheWpcAnalysis` | idem | ≥ 10 casos versionados (GFS f000 + boletim do WPC da mesma hora): distância média entre linhas casadas < 100 km [est]; ≥ 70 % das frentes do WPC com comprimento > 500 km detectadas [est] |
| `WpcBulletinDecodes` | idem | boletins reais versionados (formatos `codsus` e `codsus_hr`): todas as frentes, cavados e centros decodificados; coordenadas iguais às do texto |
| `SharpenedZoneKeepsBothAirMasses` | idem | a ±D da linha, T, q e vento iguais aos do campo a 1e-9; a variação de 10 % a 90 % da diferença acontece em ≈ 2,2·w; a pressão continua hidrostática |
| `FrontalPassageMatchesMetarSeries` | `Weather/FrontPassageTests.cs` | ≥ 5 passagens de frente fria versionadas com METAR a cada 30–60 min (ex.: SBPA, SBGR, EGLL, KORD [escolher casos]): hora da passagem simulada (giro de vento, queda de T) a ±30 min da observada depois da correção pelos METARs; a queda de T simulada em 1 h dentro de ±30 % da observada |
| `CacheIsContinuousThroughTheFront` | `Weather/WeatherFieldTests.cs` | voo a 250 m/s e a 150 m/s cruzando a zona: \|ΔT\| por passo ≤ o permitido pela própria rampa da zona (sem salto), sem alocação |
| `LowLevelJetAheadOfTheColdFront` | `Weather/FrontTests.cs` | máximo de vento paralelo à frente do lado quente, entre 0,5 e 1,5 km, na faixa de 50–150 km |
| `NcfrIsANarrowHeavyRainLine` | idem | a chuva na linha passa de 30 mm/h numa faixa de largura entre 1 e 5 km; a física (pista W1, visibilidade) e o render veem a mesma linha |
| `SyntheticFrontArrivesOnTime` | `Weather/SyntheticFrontTests.cs` | frente do menu com passagem marcada para t₀: o vento gira e a T cai no aeroporto em t₀ ± 1 min; a transição tem a largura pedida |
| `FrontSamplingAllocatesNothing` | `AllocationAssert` | 0 bytes por passo |

Verificação no jogo:
- uma passagem de frente fria real em Porto Alegre ou em São Paulo com o campo GFS: a linha de chuva, o giro do vento
  na decolagem e a turbulência na zona;
- uma frente sintética em SBGR, com capturas.

## 7. Prioridade e custo

- **Prioridade:** P2 no bloco 10. Vem depois da B1.1, porque usa a correção por relevo, as nuvens do campo e o mapa do
  instrutor. Vem antes da B4, que trata a convecção pré-frontal e usa a linha da frente como gatilho. A interface
  `ISubgridPerturbation` serve também à B3.
- **Esforço:**
  - detecção e classificação: 3 dias;
  - boletim do WPC: 1 dia;
  - zona frontal e cache: 4 dias;
  - jato e estruturas de nuvem e chuva: 4 dias;
  - correção pelos METARs: 2 dias;
  - frente sintética e editor: 3 dias;
  - validação (casos versionados): 3 dias.
- **CPU:**
  - detecção < 10 ms por tempo do campo, em segundo plano;
  - correção por passo < 0,5 µs (distância a segmentos com grade espacial).

## 8. Arquivos que mudam ou nascem

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Weather/Fronts/` (novo) | `FrontDetector` (TFP), `FrontalAnalysis`, `WpcBulletinParser`, `FrontalZone` (perfil, jato, estruturas), `MetarFrontCorrection`, `SyntheticFront` |
| `src/WingSim.Environment/Weather/Field/FieldColumnCache.cs`, `ISubgridPerturbation.cs` (novo) | correção de submalha por passo |
| `src/WingSim.Environment/Weather/CloudLayers.cs`, `AtmosphericMedium.cs` | modulação frontal da cobertura e da precipitação local |
| `src/WingSim.Simulation/Weather/FrontalBulletinSource.cs` (novo), `WeatherDirector.cs` | boletim do WPC com cache; análise frontal no snapshot; frente sintética |
| `src/WingSim.Engine` (nuvens), `src/WingSim.Shaders` | cobertura modulada (sobre a textura da B1.1) |
| `src/WingSim.Game/Menus/WeatherPage.cs`, `WeatherStatusPage.cs` (B1.1), `LocationGlobe.cs` | editor da frente sintética; frentes no mapa do instrutor e no globo |
| testes e dados | §6 (casos do GFS, do WPC e dos METARs, com README de fonte) |
| documentos | `docs/CODEMAP.md`, README do Environment e da Simulation, `CREDITS.md` (WPC), pesquisa 13 (§2, §3.1, §21), backlog 08 §3 |
