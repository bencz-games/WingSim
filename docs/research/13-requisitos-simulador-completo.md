# 13 — Requisitos de um simulador completo: lista do dono × estado do WingSim (2026-10-14)

O dono escreveu uma especificação ampla, com 28 seções, de tudo que um simulador com realismo físico e ambiental
precisa ter. Este documento faz três coisas:

1. compara **cada item** da lista com o que o WingSim tem hoje (código, testes, documentos);
2. **completa** a lista com o que um simulador profissional tem e ela não menciona (§29);
3. propõe as **frentes de trabalho**, a ordem e o que pode correr em paralelo com a migração para Vulkan (§30).

Complementa:
- [08-lacunas-e-backlog.md](08-lacunas-e-backlog.md): backlog medido, revisado a cada integração;
- [10-jsbsim-parity.md](10-jsbsim-parity.md): paridade com o JSBSim, com teste de aceite por item;
- [11-msfs-visual-parity.md](11-msfs-visual-parity.md): paridade visual com o MSFS.

Quando um item já tem critério de aceite num desses documentos, aqui só há a referência.

> Estado das tabelas §1–22: atualizado item a item a cada integração (última: 2026-10-16, revisão de todas as docs; os
> defeitos abertos das frentes concluídas estão na [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md)). O estado de cada frente está no [índice da pesquisa 14](14-specs/README.md).

**Legenda:**
- ✅ feito e validado contra referência;
- 🟡 parcial, ou feito sem validação objetiva;
- 🔴 faltando;
- ➖ fora de escopo, ou deliberadamente feito de outro jeito (a razão está na linha).

## 0. Resumo

A lista é boa e está alinhada com a arquitetura que o projeto já tem. A frase central dela ("as variáveis não podem ser
efeitos independentes; uma cadeia física fechada da atmosfera às forças, ao movimento, aos instrumentos") é exatamente o
desenho do WingSim:
- um único estado de clima (`WeatherSnapshot`) serve à física e ao render;
- a densidade local alimenta as faixas aerodinâmicas e o motor;
- o movimento sai só da integração das forças.

Contagem aproximada pelos itens da lista (≈ 330 linhas):

| Grupo de seções | ✅ | 🟡 | 🔴 |
|---|---|---|---|
| Física do voo, massa, motores, comandos, trem (§1, 7–10) | maioria | ~20 % | sistemas, gelo, sensores |
| Atmosfera, vento, geometria, solar (§2, 3, 12, 13) | coluna vertical completa | vento em altitude real | variação horizontal, efeitos locais |
| Térmicas, nuvens, tempestades, gelo (§4–6) | nuvens e turbulência | precipitação | convecção física, ciclo de vida, gelo |
| Instrumentos, automação, cabine, falhas, ATC (§15, 16, 18, 19) | dados de aeroporto | METAR/TAF | quase tudo |
| Visibilidade, percepção (§14) | quase tudo | — | cockpit |
| Validação, numérica, arquitetura (§22–26) | maioria | — | replay, cenários, QTG |

**As quatro grandes lacunas estruturais** (o resto são itens dentro delas):

1. **O último elo da cadeia: sensores, instrumentos e automação.**
   - Os valores do barramento eram perfeitos. Desde 2026-10-16 (A4 na fase 1 da A3) há pitot-estático, palhetas de α,
     TAT, IRS, radioaltímetro, bússola e rádios no FDM, e o ADIRS do A320 e do 737 em scripts; faltam a cabine
     funcional (telas, E3), o piloto automático (A5) e as leis do A320 (A3, fase 2).
   - A cadeia atmosfera → forças → movimento está fechada e validada; movimento → sensores → aviônica também (A4).
     Aviônica → telas → piloto/automação ainda não existe.
2. **A atmosfera é uma coluna vertical, não um campo 4D.**
   - Temperatura, pressão, umidade e vento variam com a altitude (sondagens, inversões, camadas) e no tempo (transições).
     Não variam na horizontal, exceto o campo de cobertura das nuvens e as *features* localizadas (microburst, rajadas).
   - Por isso não existem frentes, brisas, ondas de montanha, térmicas nem ciclo diurno: todos precisam de variação
     espacial e de uma superfície que troque calor.
3. **Sistemas da aeronave e falhas.**
   - Em 2026-10-14 só o combustível existia. Hoje: a lógica de sistemas do A320 do FlightGear está importada (A2), a rede
     elétrica é alimentada em voo normal (P1.0) e as panes são estado dos componentes (A1). Faltam o balanço físico de
     hidráulico, elétrico, pneumático, pressurização e APU (P1.1–P1.2) e o anti-gelo (C). Os trims do 737 MAX ficaram
     como registro (§30.4).
4. **Gelo e contaminação aerodinâmica:** inexistente (§6).

O que a lista **não menciona** e um simulador profissional tem (§29) inclui:
- o padrão de qualificação de simuladores (ICAO 9625 / FAA Part 60 / EASA CS-FSTD), que transforma "realista" em uma
  lista de testes com tolerância;
- áudio;
- avisos (GPWS/EGPWS, TCAS, windshear);
- radar meteorológico;
- estação do instrutor;
- *motion cueing*;
- operações de solo;
- *holdover* de degelo;
- interferência em GNSS.

**Propósito e régua de fidelidade.** O objetivo do dono (`CLAUDE.md`) é realismo de estudo: física no nível do
JSBSim, visual no nível do MSFS 2024, toda afirmação medida. O WingSim **não é um dispositivo de treinamento
certificado** e não busca qualificação. Onde houver dado público, a régua são os critérios de um FFS **nível D**
(ICAO 9625 / 14 CFR 60 / EASA CS-FSTD(A)), com as tolerâncias transcritas na
[especificação D](14-specs/D-qtg.md); onde não houver, o teste declara a fonte e a incerteza do dado usado.

**Paralelismo (§30):** quase tudo da lista vive abaixo do `Engine` (Environment, FlightDynamics, Sdk, Packages,
Simulation, World) e não depende da migração para Vulkan. A restrição real é a máquina:
- O PC do dono trava sob carga contínua (de novo hoje). A regra é **um agente pesado por vez**.
- Em paralelo com o Vulkan, só trabalho sem compilação: especificações no formato da §28 da lista, levantamento de
  dados e licenças.
- A implementação entra em série quando a troca para Vulkan terminar, ou antes, se o dono aceitar duas frentes com
  builds serializados pelo lock.

---

## 1. Física fundamental do voo

### 1.1 Aerodinâmica

| Item | Estado | Onde / evidência | Lacuna e critério |
|---|---|---|---|
| Sustentação, arrasto, momento; C_L, C_D, C_m | ✅ | teoria de faixas (`AeroSurfaceComponent`, `AirfoilModel`) + corpos de Munk (`AeroBodyComponent`); derivadas emergem e são medidas (`StabilityDerivativeTests`, `AeroProbe`) | — |
| AoA e derrapagem | ✅ | `Auxiliary/AirData`, por faixa com rotação, downwash e sidewash | — |
| Curvas por configuração | ✅ | flaps Fowler, slats, spoilers, trem | — |
| Separação e estol | ✅ | Goman–Khrabrov com histerese; `B737FlightTests.StallSpeed` (VSR ±4 kt), *shaker* 25.207 | — |
| Estol dinâmico e recuperação | 🟡 | histerese de recolamento ✅ | pós-estol profundo e regime de *upset* (α 20–40°, β grande) sem dados validados; a regra de 2016 da FAA (Part 60, UPRT) exige envelope estendido. Critério: modelo de α alto calibrado contra túnel publicado de asa enflechada (NASA TM de transportes genéricos, p. ex. GTM) e marcado como "fora da validação" no envelope |
| Reynolds | 🔴 | polares independentes de Re | baixo peso no 737 em voo; pesa em aviões pequenos, no estol em baixa velocidade e no gelo. Critério: C_Lmax(Re) de NACA TR-824 para o perfil do pacote |
| Mach | ✅ | polares com Mach, C_Lmax(M) | *buffet* 1,3 g não validado (doc 10 §3.6, P2) |
| Distribuição ao longo da asa | 🟡 | carga por faixa (Schrenk + correção de linha sustentadora); alimenta a asa flexível | distribuição na corda (pressão) ➖: só seria necessária para o choque/*buffet*; usar a fronteira de *buffet* publicada |
| Interferência asa/fuselagem/empenagem/naceles | 🟡 | downwash com atraso, sidewash do corpo, esteira da hélice | vórtice do *chine* da nacele e interferência nacele–asa no estol 🔴 (efeito conhecido do 737 MAX em α alto, motivação do MCAS) |
| Arrasto induzido, parasita, de onda, de interferência | ✅ / 🟡 | induzido e parasita ✅; onda pelas polares com Mach 🟡; interferência agregada | validar o arrasto de onda contra a polar de cruzeiro publicada (doc 02) em M 0,74–0,82 |
| Flap, slat, spoiler, trem, freio aerodinâmico | ✅ | `B737SpeedbrakeTests` (ΔCD 0,02) | incremento do trem baixado contra valor publicado (doc 10 P2-14) |
| Vórtices de ponta e esteira | 🔴 | — | ver §3.3 (esteira de outras aeronaves) e §29.9 (visual) |
| Efeito solo | ✅ | Wieselsberger + vórtice imagem na cauda; *flare* | — |
| Momentos de charneira (forças de comando) | 🔴 | feel da coluna é tabela de script | doc 10 §3.6 |
| Torção elástica → α local | 🔴 | flexão ✅ (`StructureBeamComponent`) | doc 10 §3.6; reversão de aileron |

### 1.2 Dinâmica de voo

| Item | Estado | Onde / evidência |
|---|---|---|
| Posição, velocidade, acelerações, taxas angulares | ✅ | RK4 em ECEF rotativo a 240 Hz (`RigidBodyIntegrator`) |
| Tensor de inércia, produtos de inércia | ✅ | `MassModel` (massas pontuais; forma própria dos tanques 🔴, L) |
| Gravidade local | ✅ | WGS-84 com J2 |
| Forças, torques, acoplamento entre eixos, giroscópico | ✅ | `I ω̇ = M − ω × (Iω + h)`, h dos fans e hélices |
| Estabilidade estática e dinâmica; Dutch roll, fugoide, período curto, espiral, rolamento | ✅ | `B737HandlingQualityTests`, `DynamicModesTests`, `PitchResponseTests` (MIL-F-8785C, comparação com o JSBSim 737) |
| Assimetria de empuxo e sustentação | ✅ | o empuxo de cada motor age na sua posição (`B737EngineOutTests`); manetes por motor desde a A1 (2026-10-14) |
| Transições para manobras e regimes extremos | 🟡 | curvas e puxadas ✅ (`ManeuverTests`); *upset* ver §1.1 |
| Casos de verificação da NASA (TM-2015-218675) | ✅ | A0 (2026-10-14): casos 1–3 |

### 1.3 Grandezas e referenciais

| Item | Estado | Observação |
|---|---|---|
| CAS, EAS, TAS, Mach, GS | ✅ | `airdata.*`, `AirDataTests` |
| IAS (com erro de instrumento e de posição) | 🟡 | os ADR leem a CAS com o erro de posição residual depois da SSEC (A4, `AirDataCalibrationTests`: ≤ 0,21 kt no A320); o HUD externo ainda mostra a CAS verdadeira (`airdata.ias_kt`) ao lado das ADR |
| Altitude geométrica, geopotencial, de pressão, densidade | ✅ | US-1976, `EnvironmentEffectsTests` |
| Altitude indicada (Kollsman) | 🟡 | `adr.N.alt_ft` com o ajuste de cada lado (`instruments.<lado>.baro_hpa`/`baro_std`: STD acima do FL180 ou o QNH reportado numa colocação, A4); falta o botão do ajuste na cabine (P1.3) |
| VS, γ, rumo, energia | ✅ / 🟡 | γ e VS ✅; energia total e taxa de energia (TECS, vetor de trajetória, VNAV) 🟡: trivial, publicar quando o AP chegar |
| Referenciais: ECEF, NED, corpo, inercial; geodésicas ↔ cartesianas | ✅ | `Core/Geodesy`, convenções do `CLAUDE.md` |
| Movimento só por integração (sem animação) | ✅ | regra de arquitetura; colocação no ar por trim (`AircraftPlacement`) |

## 2. Atmosfera e propriedades do ar

| Variável | Estado | Observação |
|---|---|---|
| Temperatura, pressão, densidade | ✅ | `AtmosphereColumn` (qualquer sondagem, pressão integrada), US-1976 até 86 km |
| Umidade e temperatura virtual | ✅ | `Humidity`, `Moisture` (LCL de Bolton); entra na densidade e no N1 corrigido |
| Velocidade do som | ✅ | |
| Viscosidade | 🟡 | Sutherland disponível; sem uso aerodinâmico (polares sem Re, §1.1) |
| Compressibilidade | ✅ | Mach nas polares; pressão de impacto compressível |
| Gravidade | ✅ | J2 na dinâmica; geopotencial na atmosfera |
| Estratificação, inversões, tropopausa | ✅ | camadas da coluna; inversão vinda de sondagem ou cenário |
| Composição | ✅ | ar seco padrão + vapor |
| ISA e desvio ISA | ✅ | modo de referência reproduzível; os testes de desempenho rodam nele |
| Atmosfera meteorológica | ✅ | campo 4D GFS/ECMWF com METAR e TAF (B1, 2026-10-14; IGRA: 1,21 K / 2,97 m/s) |
| Nível de congelamento, transições de fase | 🟡 | sai da coluna (T); usado no tipo de precipitação e na neve; não alimenta gelo (§6) |
| Mudanças bruscas entre massas de ar | 🟡 | na escala do modelo pelo campo 4D (B1); frentes mais finas: B7 (§33) |

## 3. Vento e massa de ar

### 3.1 Grande escala

| Item | Estado | Observação |
|---|---|---|
| Direção e velocidade por altitude | ✅ | `WindProfile` em camadas; camada limite log/potência com giro de Ekman |
| Gradiente vertical | ✅ | cisalhamento entre camadas; CAT por Richardson |
| Gradiente horizontal | ✅ | campo 4D (B1), na escala do modelo |
| Jet streams | 🟡 | aparecem quando o vento em altitude real os tem; sem modelo sintético |
| Frentes, advecção de massas de ar | 🔴 | §21 |
| Variação diurna e sazonal | 🔴 | §12 (ciclo diurno da camada limite) |

### 3.2 Vento local e relevo

Tudo 🔴, exceto a rugosidade da camada limite, que vem do cenário e não do mapa de uso do solo:
- brisa marítima e terrestre;
- vale e montanha;
- encostas e cristas (*ridge lift*);
- ondas orográficas e rotor;
- canalização;
- abrigo;
- obstáculos e prédios perto da pista.

O relevo global já existe (Copernicus 30 m na física e no render), os prédios do OSM também (`CityObstacles`) e o uso
do solo também (WorldCover). O que falta é a física do escoamento. Abordagem recomendada no §30, bloco B3:
- ondas de montanha pela **teoria linear** (Smith 1980, solução por FFT do relevo com o perfil de Scorer da coluna),
  rotor por critério de razão de amplitude;
- *ridge lift* por escoamento potencial sobre a crista;
- esteira de prédios por um modelo paramétrico de bloco (turbulência e déficit a sotavento), só perto das pistas.

CFD em tempo real ➖ (a própria lista diz isso no §23.1).

### 3.3 Variações rápidas

| Item | Estado | Observação |
|---|---|---|
| Rajadas | ✅ | 1−cos temporal e espacial (`DiscreteGusts`); rajada do METAR |
| Cisalhamento vertical e horizontal | ✅ / 🔴 | vertical ✅; horizontal só no microburst |
| CAT, mecânica, convectiva | ✅ | `CloudTurbulence` (EDR por gênero, `σ_nz` medido), Richardson, rugosidade |
| Ondas atmosféricas | 🔴 | §3.2 |
| Microburst e windshear | ✅ física / 🟡 menu | Oseguera–Bowles + fator F; sem controle no menu e **não ligado a um Cb** (§5.3) |
| Esteira de outras aeronaves | 🔴 | precisa de tráfego (§18); modelo de Burnham–Hallock com decaimento e deriva pelo vento, como `WindFeature` |
| Turbulência variando ao longo do avião | 🔴 | `IWindField.SampleBatch` pronto para amostrar por faixa (doc 10 §3.5) |

A distinção entre vento médio, turbulência e velocidade relativa ao ar já é a do código:
- campo suave (`IWindField`);
- turbulência por aeronave (Dryden);
- vento removido da velocidade no `ComputeLoads`.

## 4. Termodinâmica, térmicas e convecção

| Item | Estado | Observação |
|---|---|---|
| LCL | ✅ | Bolton; base dos Cu |
| Correntes dentro das nuvens convectivas | ✅ | `CloudTurbulence` (convectiva por gênero) |
| Aquecimento solar, albedo, fluxos sensível e latente | 🔴 | o albedo existe só para o render |
| Parcelas, flutuabilidade, gradientes adiabáticos | 🟡 | gradientes adiabáticos ✅ (`Moisture`); parcela 🔴 |
| LFC, EL, CAPE, CIN | 🔴 | cálculo direto da coluna (parcela pseudo-adiabática); barato |
| Altura da camada limite convectiva, ciclo diário | 🔴 | §12 |
| Térmicas como fenômeno físico | 🔴 | modelo de Allen (NASA TM-2006-214382: distribuição de w(z/z_i), raio e espaçamento pela altura da CLP e pelo fluxo de calor) posicionado pelo albedo e pela classe do solo |
| Cu, Cu congestus, Cb | 🟡 | todos os gêneros existem, mas **escolhidos pelo cenário**, não derivados da instabilidade |
| Downdrafts, evaporação da precipitação | 🟡 | microburst cinemático; sem resfriamento evaporativo |
| Interação térmicas × vento × relevo; ciclo de vida das células | 🔴 | §30, bloco B4 |

Critérios de aceite propostos:
- CAPE e CIN de sondagens publicadas (exemplos da Universidade de Wyoming) com erro ≤ 5 %;
- térmicas: w médio e z_i contra observações de planadores (escala de Deardorff, w* ≈ 1–3 m/s em dia de verão
  continental);
- a base dos Cu do dia segue o LCL ao longo da tarde.

## 5. Nuvens, umidade e precipitação

### 5.1 Formação e estrutura

| Item | Estado | Observação |
|---|---|---|
| UR, ponto de orvalho | ✅ | |
| Condensação, evaporação, sublimação | 🟡 | saturação usada na base e na persistência de trilhas (gelo); sem microfísica |
| Base, topo, espessura | ✅ | `CloudLayers` |
| Estratiformes e convectivas | ✅ | todos os gêneros |
| Orográficas e lenticulares | 🔴 | dependem do §3.2 |
| Névoa, nevoeiro, névoa seca | ✅ | Koschmieder, Hänel; nevoeiro por *spread* |
| Água super-resfriada × gelo nas nuvens | 🔴 | entra com o gelo (§6): LWC e MVD por gênero e temperatura |
| Visibilidade dentro e fora | ✅ | `Visibility` compartilhada por física e render |
| Distribuição espacial | ✅ | campo de cobertura com deriva integrada, igual na CPU e na GPU |
| Evolução temporal (formação, dissipação) | 🔴 | só deriva com o vento |

### 5.2 Precipitação

| Item | Estado | Observação |
|---|---|---|
| Chuva, garoa, neve | ✅ | partículas, para-brisa, neve no solo |
| Granizo | 🟡 | lido do METAR, visual; sem dano nem ingestão |
| Graupel, cristais de gelo | 🔴 | cristais de gelo importam para pitot e motor (§6) |
| Precipitação congelante | 🟡 | FZRA lido e desenhado; sem acúmulo de gelo |
| Virga | 🟡 | `AtmosphericMedium.ReachesGround`; falta sob As/Ac em ar seco (doc 08 §3) |
| Intensidade, efeitos na visibilidade | ✅ | |
| Acúmulo em superfícies | 🟡 | pista pelo RWYCC do cenário; sem acúmulo ao longo do tempo (lâmina d'água por intensidade e drenagem) |
| Contaminação de pistas | ✅ | RCAM/RWYCC, AC 25-32 (§10) |

### 5.3 Tempestades

| Item | Estado | Observação |
|---|---|---|
| Microburst, windshear | ✅ física | ligar ao Cb (fonte única, como a lista exige) |
| Frente de rajada | 🔴 | `WindFeature` com densidade de corrente (fluxo de densidade), avançando a partir do Cb |
| Raios | 🟡 | taxa visual no meio; sem descarga no avião, sem efeito em sistemas |
| Turbulência severa | ✅ | EDR do Cb |
| Gelo intenso | 🔴 | §6 |
| Tornados, trombas | ➖ | baixo valor para o escopo; reavaliar depois do B4 |
| Correntes extremas | 🟡 | turbulência por gênero; sem estrutura de célula (núcleo de updraft, downdraft) |
| Ciclo de vida | 🔴 | §30, bloco B4 |

Regra "o visual e o físico têm a mesma origem":
- ✅ para cobertura, camadas e deriva;
- 🟡 porque as formas individuais das nuvens vêm de ruído só na GPU. A física vê o campo de km, não cada nuvem
  (doc 08 §7, "turbulência e a forma das nuvens"). Critério: o mesmo ruído na CPU e na GPU, e EDR alto dentro de cada
  nuvem desenhada.

## 6. Gelo e contaminação aerodinâmica

Tudo 🔴. A única exceção é o anti-gelo do motor, que hoje só seleciona a marcha lenta de aproximação. Proposta (bloco C
do §30):

| Parte | Modelo | Referência / aceite |
|---|---|---|
| Condições | LWC, MVD e temperatura por gênero de nuvem e precipitação, dentro dos envelopes da 14 CFR 25 **Apêndice C** (gotículas) e **Apêndice O** (SLD/FZDZ/FZRA) e do **Apêndice D da Part 33** (cristais de gelo) | as tabelas dos apêndices |
| Acréscimo | taxa = eficiência de coleta (por Stokes/MVD e raio do bordo de ataque) × LWC × V; gelo *rime* / *glaze* / misto pelo número de Messinger (fração de congelamento) | comparação com casos do LEWICE (NASA) em espessura e forma qualitativa |
| Efeito aerodinâmico | incrementos por faixa: ΔC_Lmax, Δα_stall, ΔC_D, ΔC_m em função da altura do gelo/corda (Bragg, Broeren & Blumenthal 2005, *Iced-airfoil aerodynamics*); assimetria entre asas | estol antecipado e aumento de V_S nas faixas publicadas; o *shaker* do 737 não corrige gelo (o aviso dispara tarde: efeito real) |
| Sensores | pitot bloqueado por gelo ou cristais (AF447): IAS falsa; tomada estática | §15.1, §19 |
| Motores | ingestão de cristais (perda de potência, *rollback*), gelo no *spinner*/fan, carburador em pistão | |
| Sistemas | anti-gelo de asa e motor por sangria (custo em N1/EGT, §8.4); degelo pneumático (*boots*) para turboélices | incrementos do FCOM |
| Solo | geada e neve na asa (decolagem com contaminação: perda de C_Lmax de até ~30 %), degelo com fluidos tipo I/IV e **tempos de *holdover*** (tabelas FAA/Transport Canada) | §29.12 |
| Visual | gelo no bordo de ataque, para-brisa embaçado/congelado (render, depois do Vulkan) | |

## 7. Peso, balanceamento e massa

| Item | Estado | Observação |
|---|---|---|
| Massa vazia, equipamentos, passageiros, carga, combustível por tanque | ✅ | `MassModel`, estações de *payload*, folha de carga no menu |
| Fluidos hidráulicos, água potável | 🔴 | baixo peso; entram com os sistemas |
| MTOW | ✅ | folha de carga com MZFW/MTOW/MLW (FUEL, 2026-10-14; `Game/Menus/FuelLoadView`) |
| MLW, MZFW, limites por compartimento | 🔴 | aviso na folha de carga e no pouso (pouso acima do MLW → inspeção / `damage.*`) |
| CG longitudinal, lateral, vertical | ✅ | |
| Envelope de CG aprovado, CG em %MAC | ✅ | `mass.cg_pct_mac` (`MassModel`), envelope do pacote no gráfico da folha de carga (FUEL) |
| Momentos, tensor | ✅ | |
| CG movendo com o combustível | ✅ | |
| Transferência entre tanques, deslocamento de carga | 🔴 | transferência no doc 10 §3.7; carga solta ➖ |
| Limites estruturais de carga e manobra | ✅ | `damage.overstress` (viga), trem 25.473/25.493 |
| Efeitos no voo | ✅ | todos emergentes (trim × CG validado, `TakeoffTrimFollowsTheCg`); nenhum multiplicador artificial, como a lista exige |

## 8. Propulsão e sistemas de potência

### 8.1 Pistão

O R-4360 (componente `PistonComponent`, testado em `PistonEngineTests`; os pacotes P-3 e C-97 estão arquivados desde
2026-10-15) já tem:
- MAP;
- compressor de 2 velocidades;
- turbocompressor;
- mistura;
- aquecimento do carburador;
- magnetos.

| Item | Estado |
|---|---|
| Potência × RPM × MAP, mistura, superalimentação | ✅ (`PistonEngineTests`) |
| Temperaturas de óleo e cabeçote (CHT) | 🔴 |
| Detonação, pré-ignição | 🔴 |
| Partida a frio, aquecimento | 🔴 |
| Gelo de carburador | 🔴 (o aquecimento existe, o gelo não) |
| ADI, controle de boost real | 🟡 (doc 08 §6) |

Um motor de aviação geral (Lycoming O-320 / IO-360) entra junto com o pacote `ga-trainer`. Referência: o modelo
`FGPiston` do JSBSim e os dados de potência do fabricante.

### 8.2 Turbinas

Estado:
- ✅ N1/N2/EGT, limites, EEC *flat-rated*, aceleração e desaceleração, partida, *windmill*, reacendimento e reversor;
- ✅ apagamento por falta de combustível.

Faltam (doc 10 §3.8):
- 🔴 sangria e extração de potência (geradores, bombas);
- 🔴 *surge*/estol de compressor;
- 🔴 motor travado (*seize*), fogo;
- 🔴 óleo (pressão, temperatura), vibração;
- 🔴 ingestão de água/granizo/gelo/cinzas.

Referência a acrescentar: o **ICAO Aircraft Engine Emissions Databank** traz o fluxo de combustível do LEAP-1B em 4
regimes (7/30/85/100 %). É dado público e serve para validar o TSFC no solo.

### 8.3 Hélices

✅, melhor que o JSBSim:
- BEMT;
- governador;
- passo beta e reverso;
- embandeiramento;
- fator P azimutal;
- torque;
- giroscópico;
- esteira sobre as faixas.

Falta a caixa de redução com limite de torque (🟡: o limite existe no turboélice).

### 8.4 Sistemas de energia

| Item | Estado |
|---|---|
| Combustível: bombas, crossfeed, sucção, inanição | ✅ |
| Elétrico, baterias, geradores, APU | 🟡: rede do A320 importada do FG, alimentada em voo normal (P1.0, 2026-10-15); APU, carga e bateria físicas: P1.2/A3 |
| Hidráulico | 🔴 (P1) |
| Pneumático, pressurização, ar-condicionado | 🔴 |
| Extração de potência pelos acessórios | 🔴 |
| Degradação gradual do motor | 🔴 (margem de EGT, deterioração: entra com as panes) |

## 9. Superfícies e comandos

| Item | Estado | Observação |
|---|---|---|
| Aileron, profundor, leme, flaps, slats, spoilers, speedbrake, compensadores | ✅ | script `FlightControls.cs` do pacote |
| Limites de deflexão e taxa | ✅ | no script; atraso de dispositivo na aerodinâmica |
| Forças aerodinâmicas nas superfícies, autoridade × q | 🟡 / ✅ | autoridade emerge ✅; momento de charneira 🔴 |
| Folgas, atrito, histerese | 🔴 | blocos existem em `Sdk/Control` (`ControlBlockTests`), scripts ainda não usam (doc 09 F2) |
| Cabos, atuadores, servos; dependência hidráulica | 🔴 | doc 10 §2.6: taxa pela pressão hidráulica e pela carga |
| Fly-by-wire, leis de controle, proteções | ➖ no 737 / 🔴 genérico | o 737 é convencional com reforço hidráulico; um FBW (A320, 787) precisa de leis em dados (doc 10 §3.11, FCS em JSON) |
| *Feel* da coluna, EFS, limitador de leme | ✅ | `B737ColumnFeelTests` |
| Falhas, assimetria, travamento | 🔴 | §19 |
| Reversão de comando | 🔴 | precisa da torção (§1.1) |
| **737 MAX: STS, Mach trim, MCAS (lógica pós-2020), auto-slat** | 🔴 | doc 10 P1-9 |
| **Trim manual do estabilizador sob carga** (roda de trim, força na *jackscrew* × velocidade e profundor) | 🔴 | essencial para o procedimento de *runaway stabilizer*; momento de charneira do estabilizador × q |

## 10. Trem de pouso, pista e contato

É a área mais completa do simulador.

| Item | Estado | Observação |
|---|---|---|
| Geometria, amortecedor (gás politrópico, orifício, pino dosador) | ✅ | `B737GearTests`, testes de queda do nariz |
| Massa não suspensa | ✅ | `LandingGearComponent` |
| Rigidez e amortecimento do pneu (Hunt–Crossley) | ✅ | |
| Pressão e temperatura do pneu | 🟡 | calor do freio → *fuse plug* → pneu ✅; temperatura do pneu por rolamento 🔴 |
| Atrito longitudinal e lateral (escorregamento combinado, relaxação) | ✅ | `TyreModel` |
| Freios, anti-skid, autobrake, travamento de roda | ✅ | `BrakeModel`, `AntiSkid`; RTO |
| Frenagem diferencial, direção do nariz | ✅ | `GroundOperationsTests` (raios de curva do APD) |
| Shimmy | 🔴 | baixo peso no 737 (amortecedor de shimmy); importa em GA. Modelo: Pacejka/Somieski com relaxação já existente |
| Colapso e falha | ✅ | nariz 25.493, *crash*, *tail strike* |
| Vento cruzado no toque | ✅ | `CrosswindApproachTests` (carga lateral 191 kN contra limite 273 kN) |
| Bounce, porpoising | ✅ emergente | sem teste dedicado. Critério: "toque com 12 ft/s e nariz baixo reproduz o *porpoise* descrito no FCTM" |
| Aquaplanagem dinâmica / viscosa | ✅ / 🟡 | dinâmica (Horne, 9√p) ✅; viscosa e de borracha revertida 🟡 (só pelo RWYCC) |
| Água, neve, gelo, borracha | ✅ | RWYCC do RCAM, AC 25-32 |
| Aderência variável ao longo da pista | 🔴 | o RCAM reporta por terço da pista: `GroundSample.Rwycc` por terço |
| Declividade longitudinal e transversal | 🟡 | colocação no solo respeita a inclinação; o perfil real da pista vem da W3 (`AirportElevationModel`); calculadora ainda sem inclinação (doc 08 §7) |
| Irregularidades, emendas | ✅ | rugosidade de pista (World) |
| Grama e terra; superfícies deformáveis | 🟡 / 🔴 | `SurfaceType` com atrito e rolamento; afundamento em solo mole 🔴 |
| Drenagem (lâmina d'água por inclinação e *grooving*) | 🔴 | entra com o acúmulo do §5.2 |
| Integração com o planejamento | ✅ / 🟡 | calculadora de decolagem ✅ (V1/VR/V2, temperatura assumida); pouso (distância requerida pelo RWYCC, *landing performance assessment* do FAA SAFO 15009) 🔴 |

## 11. Terreno e superfície

| Item | Estado | Observação |
|---|---|---|
| DEM, montanhas, vales | ✅ | Copernicus GLO-30/90 + ETOPO, física = render (< 1 cm) |
| Costa, rios, lagos, oceano | ✅ | WorldCover/OSM, ondas de Tessendorf |
| Rugosidade aerodinâmica | 🟡 | `z₀` da camada limite vem do cenário; deveria vir do WorldCover sob o avião (tabela de Wieringa por classe) |
| Vegetação | 🔴 | 3D no render (doc 11 §7); na física, só via `z₀`; especificada na [W5](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md) |
| Cidades, prédios altos | ✅ | OSM 3D, `CityObstacles` |
| Uso do solo | ✅ | WorldCover 10 m |
| Albedo, absorção | 🟡 | usado no render; sem balanço de energia |
| Umidade do solo, temperatura da superfície, inércia térmica, evapotranspiração | 🔴 | bloco B2 (§30) |
| Brisas, bloqueio orográfico, relevo × turbulência | 🔴 | §3.2 |
| Relevo × visibilidade | ✅ | oclusão no render; névoa por altitude |

Resolução por fenômeno, como a lista pede:
- ondas de montanha: relevo filtrado a 1–2 km (o número de Scorer corta o resto);
- *ridge lift*: 90–250 m;
- prédios perto da pista: geometria OSM.

## 12. Radiação solar e ciclo ambiental

| Item | Estado | Observação |
|---|---|---|
| Hora local e UTC, data, estação, latitude | ✅ | |
| Posição do sol (com refração), duração do dia | ✅ | `SunPosition`, `SolarDay`, `CelestialTests` |
| Radiação direta e difusa | ✅ render | fotométrica (lux, cd/m²); a física não a usa |
| Sombreamento por nuvens | ✅ render / 🔴 física | cascatas de transmitância do sol por camada (N1 §3.1, 2026-10-16): qualquer elevação do sol, até ±400 km; a luz difusa debaixo das camadas pelo transporte em colunas (N1 §3.2) |
| Aquecimento e resfriamento do solo, terra × água | 🔴 | bloco B2: balanço de energia de superfície (força-restauração de Deardorff 1978) por classe do WorldCover |
| Ciclo diário da camada limite | 🔴 | crescimento da CLP convectiva (modelo de camada de mistura) de manhã; CLP estável e inversão de radiação à noite |
| Formação e dissipação de nevoeiro | 🔴 | hoje o nevoeiro é estático pelo *spread*; nevoeiro de radiação a partir do resfriamento noturno |
| Variação sazonal | 🟡 | neve e dados reais; sem vegetação sazonal |

## 13. Geometria e escala

| Item | Estado |
|---|---|
| Curvatura, rotação da Terra, geodésicas | ✅ (WGS-84, ECEF rotativo, horizonte de 400 km) |
| Gravidade por latitude e altitude | ✅ (J2) |
| Datum vertical | ✅ (EGM2008) |
| Altitude geométrica × geopotencial | ✅ |
| Projeções | ✅ (Mercator transversa) |
| Coriolis na dinâmica | ✅ |
| Coriolis na meteorologia | 🟡: giro de Ekman na camada limite; na escala sinótica virá pronto dos dados globais (§21), sem integrar equações de grande escala |
| Referencial magnético | ✅ (WMM2025) |

A recomendação da lista ("não confundir a física da aeronave com a da meteorologia de grande escala") já é a que o
projeto segue.

## 14. Visibilidade, iluminação e percepção

| Item | Estado | Observação |
|---|---|---|
| Visibilidade predominante, RVR | ✅ | Koschmieder, Allard; `RunwayLightsDisappearAtTheRvr` |
| Névoa, nevoeiro, chuva, neve | ✅ | cor da luz sob encoberto e chuva pela transmissão azulada das nuvens (Lee & Hernández-Andrés 2005: 6 535 K sob o St de SBGR contra 6 320–6 450 K medidos; deck da chuva 7 731 K nas fotos); nevoeiro de dia medido contra as fotos de `fog-airport` (N1 §6 item 12: cor 6 543 K contra 6 470–6 610 K, céu/nível 1,22 contra 1,23–1,29, o campo difuso P1 do meio) |
| Poeira, areia | 🔴 | METAR DU/SA/DS/SS: aerossol mineral (cor e espectro próprios) |
| Bruma, aerossóis | ✅ | Hänel |
| Visibilidade horizontal e vertical (oblíqua) | ✅ | meio integrado ao longo do raio |
| Contraste à distância, dispersão, absorção | ✅ | Rayleigh, Mie, ozônio, multiespalhamento |
| Sol, crepúsculo, noite | ✅ | escotópica, Purkinje |
| Ofuscamento | ✅ | CIE 146 |
| Reflexos, sombras | ✅ / 🟡 | CSM/PCSS (amostras por *Gather* bilinear, sem rotação nas penumbras estreitas: a cabine sem pontilhado, FECHA 4.11), IBL; SSR 🔴 (doc 11). Ray tracing ([R2](14-specs/R2-ray-tracing.md)): a base no fork do MonoGame está pronta (R2.0: compute, imagens e buffers de armazenamento, perfis SM 6.5; `--check-compute`); sombras, AO e reflexos por raio 🔴 (R2.1–R2.5) |
| Luzes de pista, taxiway, aproximação | ✅ | ICAO; degrau noturno do ALS em aberto (doc 08 §4) |
| Luzes locais (lâmpadas do avião, holofotes e luzes do pátio iluminando superfícies) | ✅ | *culling* por *tile* na GPU com fatias de profundidade (R-FIX item 2): todas as lâmpadas visíveis sombreadas onde alcançam, sem orçamento global; a cabine recebe só as luzes com mapa de sombra (pelas janelas) |
| Luzes de obstáculo (torres, prédios altos) | 🔴 | dados OSM (`man_made=mast`, altura) + ICAO Anexo 14 cap. 6; especificadas na [W5](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md) §3.3 |
| Dentro das nuvens | ✅ | |
| Bordas e grão das nuvens (sem degraus, sem atraso em movimento) | 🟡 | N1.1 (2026-10-16) reescreveu a marcha, o histórico e a composição (composição na profundidade de cada pixel, sem marcha de borda) e tirou o degrau do meio na profundidade TAA das nuvens: piscar no céu da prévia 775 → 17 ppm (critério 46), degraus −0,036 e largura 5,99 px contra a referência *supersampled* (−0,028; 5,99); em movimento, a cabine sobre Cu 1 342–1 460 ppm (`main` 1 495–1 497) com a marcha de 1 em 8 e os vizinhos de mesma profundidade; buracos pequenos do deck 141 níveis (referência 130, `main` 146); na órbita a 20°/s a mudança compensada pelo movimento 1 264–1 560 ppm contra 516–655 do `main` (FECHA 4.13). Antes: R-FIX item 4: medidos contra uma referência supersampled (`tools/parity/cloudedges.py`); em aberto a pré-filtragem que enche buracos pequenos do deck ([FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) 4.2) |
| Ilusões visuais | ✅ emergente | sairão certas se geometria (inclinação da pista), luz e visibilidade estiverem certas; não se simula a ilusão em si |
| Iluminação do cockpit | 🟡 | cabine 3D do A320 com as lâmpadas do painel; luz de fora só pelas janelas (mapa da cabine, R-FIX item 6) e luzes locais só com mapa de sombra; faltam *flood*, *dome* e a iluminação integral como luzes |
| Coerência clima × visual | ✅ | teste de RVR; mesmo `Visibility` |

## 15. Instrumentos, sensores e navegação

Quase tudo 🔴. É o maior bloco em falta para o "último elo".

### 15.1 Sensores

| Item | Estado | Proposta |
|---|---|---|
| Pitot-estático (3 sistemas no 737), erros de posição × α/β/Mach, atraso de linha, bloqueio, dreno | ✅ | `sensor.pitot_static` (A4): erro de posição [est] calibrado pela CS 25.1323/1325, linhas de Poiseuille, entupimentos (`PitotStaticTests`); aquecimento e gelo esperam a frente C |
| Altímetro com ajuste (QNH/QFE/STD) | 🟡 | ADR com o ajuste de cada lado, erro de frio da ICAO (`ColdTemperatureAltimeterError`); falta o botão na cabine |
| Velocímetro, variômetro (IVSI com aceleração vertical) | 🟡 | CAS e VS barométrica com o atraso do instrumento no ADR, VS inercial no IR (A4); IVSI e as telas: E3 |
| ADIRU/IRS (alinhamento, deriva ~1–2 NM/h, modo ATT) | ✅ | `sensor.inertial_unit` (A4): *strapdown* com erros de navegação, Schuler 84,3 min, deriva 0,8–1,1 NM/h no percentil 95, alinhamento por latitude, ATT; ADIRS do A320 e do 737 em scripts |
| Giroscópios e acelerômetros | ✅ | os do IRU (força específica com o braço de alavanca, erros de nível de navegação; A4) |
| Magnetômetro, bússola (erros de curva e aceleração) | ✅ | `sensor.standby_compass` (carta pendular: os erros emergem da inclinação magnética), `sensor.magnetometer` (A4, `CompassTests`) |
| Sensores de temperatura (TAT com recuperação), pressão | ✅ | `sensor.tat_probe` (r = 0,98, constante de tempo), pressões nos transdutores (A4); TAT em cristais de gelo: C |
| AoA (2 palhetas no 737 MAX; AOA DISAGREE) | ✅ | `sensor.aoa_vane` (A4): escoamento local, derrapagem, dinâmica; AOA DISAGREE do 737 e a votação de três do A320 (XL888T); os consumidores (*shaker*, proteções) ainda leem `airdata.alpha_deg` até a A3 fase 2 |
| Atraso, ruído, resolução, calibração, falhas, congelamento | ✅ | blocos `Sensor` com as panes da A1 e `ArincLink` (taxa do rótulo e atraso de transporte; números [est]) |

### 15.2 Navegação

| Item | Estado | Observação |
|---|---|---|
| GNSS (geometria dos satélites, RAIM, SBAS) | 🔴 | §29.14: interferência e *spoofing* |
| VOR, DME, NDB, ILS (LOC/GS, sinal com linha de visada pelo relevo real) | 🟡 | receptores e ambiente de rádio (A4): OurAirports `navaids.csv`, ILS sintetizado da pista, linha de visada e difração de Deygout no DSM (`NavRadioTests`); faltam o CIFP, os erros de ADF e de ILS da fase 2 e as telas |
| Navegação inercial | ✅ | IRS *strapdown* (A4) |
| Cartas, waypoints, rotas, procedimentos (SID/STAR/IAP) | 🔴 | dados ARINC 424: **FAA CIFP** (domínio público, EUA); Brasil: AIP do DECEA (verificar termos); não usar bases comerciais (Navigraph etc.) |
| Variação magnética | ✅ | WMM |
| QNH/QFE/STD, altitudes mínimas, restrições | 🟡 | ajustes do altímetro por lado (A4); altitudes mínimas e restrições: A5 |
| LNAV/VNAV, integridade dos dados | 🔴 | FMS (§29.10) |

### 15.3 Automação

Tudo 🔴. Doc 10 P1-7 descreve o AP e o A/T sobre os blocos de PID e filtros:
- piloto automático;
- diretor de voo;
- modos ALT, VS, LVL CHG, HDG, VOR/LOC, APP, LNAV, VNAV;
- autothrottle (N1, SPD, RETARD);
- captura de LOC/GS;
- lógica de engajamento e desconexão;
- resposta a dados inválidos.

Critério: MCP segura ±20 ft / ±1° / ±2 kt em turbulência leve; captura sem *overshoot* acima do publicado. Valores
FCOM para o *autoland* (CAT IIIa, desvio lateral no toque) ficam como fase 2.

## 16. Pressurização, fisiologia e cabine

Tudo 🔴. Prioridade média, depois do pneumático (o ar de sangria alimenta os *packs*). A pressurização é da A3 §4.3; hipóxia, TUC, máscaras como estado do tripulante, efeitos de G, névoa de despressurização e fumaça na cabine estão especificados na [E7](14-specs/E7-fisiologia-do-piloto.md). Lido no código (2026-10-15): a altitude de cabine do A320 (`systems.pressurization.cabinalt`) era escrita pelo Nasal e não tem escritor em C#, então fica em 0.

| Item | Modelo proposto | Referência |
|---|---|---|
| Altitude de cabine, taxa, válvula de saída, alívio | volume da cabine + vazão de entrada dos *packs* − saída pela *outflow valve* (controlador do 737: programação pela altitude de cruzeiro selecionada) | programação de ΔP do FCOM (737: 8,35 psi máximo) |
| Despressurização rápida e lenta | orifício equivalente (porta, janela, furo); névoa por expansão adiabática na cabine (visual) | tempo até a altitude de cabine × área do orifício |
| Oxigênio, máscaras automáticas a 14 000 ft de cabine | | FCOM |
| Hipóxia, TUC | tabela do FAA AC 61-107B (TUC × altitude); efeito no piloto do jogo: visão escurecendo/estreitando | [E7](14-specs/E7-fisiologia-do-piloto.md): TUC emergente (gás alveolar, Severinghaus, compartimento cerebral) calibrado na tabela |
| Temperatura, ventilação, umidade da cabine | 🟡 baixo valor de voo; entra com os *packs* | |
| Embaçamento e gelo no para-brisa, aquecimento | visual depois do Vulkan; aquecimento elétrico depende do elétrico | |
| Ruído e vibração | 🟡 som: §29.2 (E2); vibração 🔴 | |

## 17. Fenômenos elétricos e ópticos

| Item | Estado | Observação |
|---|---|---|
| Raios (visual) | 🟡 | taxa no meio volumétrico; falta o canal do raio e a iluminação da nuvem |
| Descarga no avião, EMI, estática, fogo de Santelmo | 🔴 | baixa prioridade; Santelmo é visual barato perto de Cb |
| Refração atmosférica | ✅ / 🔴 | dos astros ✅ (sol, Lua e estrelas por raio traçado na coluna do tempo na câmera, `AtmosphericRefraction`, R-FIX item 11: horizonte abaixo da horizontal em altitude, achatamento do sol baixo, inversões sobre água fria); do horizonte e do terreno distante 🔴 (o horizonte de 400 km já usa curvatura geométrica; refração padrão k ≈ 0,13 é uma linha; [E8](14-specs/E8-optica-atmosferica.md) §3.1, pelo mesmo traçador) |
| Miragens, distorção térmica (pista quente, exaustão) | 🔴 | doc 11 §9; [E8](14-specs/E8-optica-atmosferica.md) §3.2–3.3 |
| Halos | ✅ | 22° no Cs |
| Arco-íris, **glória** (vista de cima de nuvens de água, com a sombra do avião) | 🔴 | a glória é o que o piloto vê com frequência; Mie com distribuição de gotas do Sc/St; [E8](14-specs/E8-optica-atmosferica.md) §3.4–3.5 |
| Poeira e areia | 🔴 | §14 |
| Fumaça e cinzas vulcânicas; efeito nos motores | 🔴 | baixo; cinzas: erosão, perda de empuxo, EGT alta, apagamento (casos BA009/KLM867) |
| Clima espacial (GNSS) | 🔴 | §29.14 |
| Radiação em altitude | ➖ | sem efeito no voo |

## 18. Aeroportos e tráfego

| Item | Estado | Observação |
|---|---|---|
| Elevação, coordenadas | ✅ | OurAirports + EGM2008 |
| Pistas, taxiways, pátios | ✅ | OSM + `ApronInference` |
| Declividade, comprimento, largura | ✅ / 🟡 | `AirportScaleTests`; perfil longitudinal pelo DEM, não pelo AIP |
| Obstáculos, áreas de segurança | 🟡 | RESA e *strip* da Annex 14 na geometria; obstáculos fora do aeroporto 🔴 ([W5](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md) §3.1–3.2) |
| Sinalização horizontal e vertical | ✅ / 🟡 | doc 08 §5 (placas de saída e distância remanescente faltam; [W5](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md) §3.8) |
| Luzes | ✅ | |
| Frequências | ✅ dados | sem rádio |
| Auxílios à navegação | 🟡 | só o mobiliário |
| Procedimentos, cartas | 🔴 | §15.2 |
| Tráfego, esteira, separação | 🔴 | §29.16 |
| METAR, TAF | ✅ / 🟡 | METAR real com interpolação entre estações; TAF lido, **não vira linha do tempo** |
| Observado × previsto × simulado | 🟡 | entidades separadas no código (`RealWeather`, `WeatherScenario`); falta a linha do tempo do TAF e o "simulado diverge do previsto" |
| ATC | 🔴 | depois de navegação e tráfego; voz sintética local, sem serviço externo obrigatório |
| Operações em baixa visibilidade | 🟡 | RVR e luzes ✅; procedimentos e *autoland* 🔴 |
| VFR/IFR | 🔴 | regras e mínimos para o modo instrutor |

## 19. Falhas, danos e degradação

| Item | Estado |
|---|---|
| Motor: apagamento por combustível | ✅ |
| Motor: corte, fogo, travamento, perda parcial, *surge* | 🔴 |
| Elétrico, hidráulico, bombas, geradores | 🔴 |
| Vazamentos de combustível e fluidos | 🔴 |
| Sensores, pitot/estática bloqueados | ✅ (sondas, palhetas, TAT, ADR, IR, RA, rádios no catálogo de panes do A320 e do 737; gelo nas sondas: C) |
| Aquecimento e degelo | 🔴 |
| Atuadores e superfícies (travamento, *runaway*) | 🔴 |
| Pressurização | 🔴 |
| Fogo em compartimento | 🔴 |
| Dano estrutural | ✅ (latches de sobrecarga, colapso de trem, *tail strike*) |
| Fadiga | 🔴 (contador de ciclos ➖) |
| Pneus, freios | ✅ (*fuse plug* → pneu) |
| Trem travado | 🔴 |
| Redundância e efeitos em cascata | 🔴 |

Arquitetura proposta: as falhas são **estados dos componentes** (`FailureMode` nos blocos de atuador e sensor, e nos
componentes de motor, bomba e gerador), nunca efeitos aplicados por fora. Isso garante o que a lista exige: o pitot
bloqueado erra a leitura sem mudar a TAS.

Acionamento:
- menu do instrutor (§29.11);
- cenários JSON com gatilhos (doc 10 §3.1);
- falhas aleatórias por MTBF (opcional).

## 20. Interação entre sistemas

| Evento | Estado | Teste |
|---|---|---|
| Dia quente, aeroporto alto | ✅ | `EnvironmentEffectsTests`, matriz D6-38A004 |
| Altitude → pressão, densidade, desempenho, instrumentos | ✅ / 🔴 | desempenho ✅; instrumentos 🔴 (§15) |
| Rajada lateral → derrapagem, atitude, trajetória, cargas | ✅ | turbulência, `CrosswindApproachTests`, flexão da asa |
| Térmica intensa | 🔴 | §4 |
| Gelo na asa | 🔴 | §6 |
| CG deslocado | ✅ | trim × CG, período curto × CG |
| Chuva intensa → visibilidade, aderência | ✅ / 🟡 | visibilidade ✅; aderência pelo RWYCC do cenário, não pelo acúmulo |
| Perda de potência | ✅ | `B737EngineOutTests` |
| Pista contaminada | ✅ | `ContaminatedRunwayLengthensTheStop` |
| Falha de sensor → automação | 🔴 | §15, §19 |

Para os testes de integração faltantes, adotar o formato da tabela da lista. Cada linha vira um teste de ponta a ponta
no `SimHarness`: causa injetada no ambiente ou num componente, efeitos medidos no barramento.

## 21. Meteorologia em múltiplas escalas

Hoje:

| Escala | Estado |
|---|---|
| Global e sinótica | ✅: campo 4D (B1, 2026-10-14) |
| Mesoescala | 🔴 |
| Microescala | ✅: turbulência, rajadas, microburst, CAT |
| Aerodinâmica local | ✅: faixas, esteira da hélice, efeito solo |

**Proposta (bloco B1): um campo meteorológico 4D**, com a interface atual preservada.

- **Fonte global:**
  - **NOAA GFS 0,25°** (domínio público; NOMADS ou AWS Open Data; 3 h de passo; T, u, v, w, umidade, nuvens por
    nível);
  - ou o **ECMWF Open Data** (IFS 0,25°, CC BY 4.0).
  - O Open-Meteo continua como alternativa rápida. Atenção: a API gratuita dele é só para uso não comercial. O
    projeto é GPL e não comercial, mas os dados brutos do GFS não têm essa restrição.
  - Cache em `data/cache/weather`, com recorte da região do voo.
  - Modo sem rede: o último campo baixado, congelado, ou um cenário sintético (exigência da lista, §25).
- **Estrutura:**
  - `WeatherField`: grade lat/lon/nível de pressão/tempo, interpolação trilinear no espaço e linear no tempo;
  - `WeatherSnapshot` continua sendo a "fotografia" consumida pela física e pelo render. A coluna vira "a coluna do
    campo no ponto do avião", recalculada quando o avião anda mais que uma fração da célula, com transição suave
    (o `WeatherDirector` já faz isso).
- **Correção de superfície:**
  - os METARs ajustam a camada limite do campo perto das estações (análise por pesos de distância, como a interpolação
    atual);
  - o TAF entra como linha do tempo entre as horas do modelo.
- **Mesoescala sintética, por cima do campo:**
  - frentes, a partir de gradientes de θ_e do próprio campo;
  - brisas, a partir do contraste terra–água do bloco B2;
  - células convectivas, a partir de CAPE/CIN (bloco B4).
- **Memória:** uma região de 1 000 × 1 000 km × 30 níveis × 2 tempos × 6 variáveis em `float` ≈ 30 MB. Sem problema.

Critérios de aceite:
- coluna interpolada contra a sondagem real do mesmo horário (Wyoming) com |ΔT| ≤ 2 K e |Δvento| ≤ 5 m/s abaixo de
  FL300 (erro típico de análise);
- voo de 1 000 km sem descontinuidade de T, p ou vento acima do ruído da interpolação (teste de continuidade como
  `WeatherPhysicsTests.TransitionsAreContinuous`).

## 22. Modelos matemáticos e numéricos

| Item | Estado | Observação |
|---|---|---|
| Newton, Euler | ✅ | |
| Conservação de massa (combustível) | ✅ | |
| Conservação de energia | ✅ | auditoria exata da A0 (2026-10-14) |
| Equação de estado, ar úmido, adiabáticas | ✅ | |
| Navier–Stokes | ➖ | em tempo real não; CFD offline só para gerar tabelas, se faltar dado publicado |
| Turbulência | ✅ | Dryden com discretização exata |
| Calor e massa | 🟡 | freios, EGT; combustível e superfície 🔴 |
| Propulsão, contato, atrito, deformação | ✅ | |
| Sensores | ✅ | §15 (A4) |
| Integrador temporal, passo fixo | ✅ | RK4, 240 Hz |
| Subpassos para sistemas rápidos | 🟡 | forças do trem calculadas uma vez e mantidas nos estágios do RK. Critério: teste de convergência (240 × 480 × 960 Hz) no toque e na frenagem, diferença ≤ 1 % em carga e distância |
| Taxas por módulo (*rate groups*) | 🔴 | doc 10 §3.1 (L) |
| Interpolação de campos | ✅ | transições de clima |
| Resolução variável | ✅ | terreno CDLOD; campo 4D no B1 |
| Descontinuidades, limites físicos | ✅ | |
| Reprodutibilidade | ✅ | repetição bit a bit testada na A0 (`DeterminismTests`); desde a FECHA 1.6 (2026-10-16) também depois de um reset: o avião colocado de novo voa bit a bit como um novo (737 e A320) |

## 23. Arquitetura

A arquitetura proposta na lista coincide com a do projeto (`docs/ARCHITECTURE.md`, doc 09):

| Camada da lista | WingSim |
|---|---|
| Cenário e condições iniciais | menus (`Game/Menus`), `WeatherScenario`, folha de carga, `AircraftPlacement` |
| Motor ambiental | `WingSim.Environment` + `WingSim.World` |
| Motor físico | `WingSim.FlightDynamics` + `WingSim.Physics` |
| Sistemas e instrumentação | scripts do pacote + `Sdk/Control` (instrumentos 🔴) |
| Apresentação | `WingSim.Engine`/`Game` (áudio 🟡 E2; tráfego e ATC 🔴) |

Serviços transversais:

| Serviço | Estado | Observação |
|---|---|---|
| Tempo de simulação | ✅ | `FixedStepClock` |
| Unidades e referenciais | ✅ | `Core/Units`, convenções |
| Cenários | ✅ | menus ✅; cenários JSON (`ScenarioRunner`, A1), menu Cenários e "salvar como cenário" com reprodução bit a bit (FECHA 3.2, `InstructorScenarioTests`) |
| Dados de aeronaves | ✅ | pacotes |
| Telemetria | 🟡 | `--trace`; falta gravador CSV de variáveis do barramento |
| Replay | 🔴 | |
| Persistência e carregamento de estado (*save/load*) | 🔴 | |
| Diagnóstico de desempenho | ✅ GPU / 🟡 CPU | *benchmarks* de CPU adiados (doc 09 A4) |
| Testes automatizados e validação | ✅ | 1 498 testes (2026-10-15) |

## 24. Validação

| Nível da lista | Estado |
|---|---|
| 1. Componentes | ✅ (US-1976, WGS-84, Dryden, pneu, hélice NACA TR-640, motores) |
| 2. Integração | ✅ (ambiente → desempenho) |
| 3. Desempenho de voo | ✅ (D6-38A004, FCOM/FCTM, AFM) |
| 4. Meteorológico | 🟡 (atmosfera padrão, espectros; faltam sondagens reais, térmicas, ondas) |
| 5. Cenários extremos | 🟡 (estol, OEI, vento cruzado ✅; gelo, windshear com manobra de escape, *upset* 🔴) |
| Regressão | ✅ (suíte inteira a cada integração) |

O que a lista não traz e muda o nível: o **QTG** (§29.1).

## 25. Dados externos

| Categoria | Em uso | A acrescentar |
|---|---|---|
| Atmosfera padrão | US-1976 (= ISA até 32 km) | — |
| Meteorologia | aviationweather.gov (METAR/TAF), Open-Meteo | NOAA GFS / ECMWF Open Data (§21); REDEMET para METAR do Brasil, se o aviationweather.gov não cobrir alguma estação |
| Sondagens | — | Universidade de Wyoming / IGRA (NOAA, domínio público) para validação |
| Relevo | Copernicus GLO-30/90, ETOPO 2022, EGM2008 | — |
| Aeródromos | OurAirports, OSM | FAA CIFP / AIP do DECEA para procedimentos |
| Aerodinâmica | Boeing (APD, FCOM, FCTM), NASA, ESDU, JSBSim como comparação | dados de α alto da NASA |
| Motores | TCDS, FCOM | ICAO Engine Emissions Databank |
| Gelo e turbulência | MIL-HDBK-1797, ICAO EDR | 14 CFR 25 Ap. C/O, Part 33 Ap. D, NASA LEWICE, Bragg et al. |
| Pistas | AC 25-32, RCAM/GRF | — |
| Solo e energia | ESA WorldCover | MODIS albedo/umidade do solo (NASA, livre) para o B2 |

Política de licença: igual à atual (CREDITS.md, nada NC, nada sem permissão de redistribuição; dados baixados em tempo
de uso ficam em `data/cache`).

## 26. Requisitos não funcionais

| Item | Estado | Observação |
|---|---|---|
| Física determinística, independente do render | ✅ | |
| Sincronização clima, aeronave, sensores | ✅ | snapshot lido nas bordas do passo |
| Sem saltos de vento, T ou p | ✅ no tempo / 🔴 no espaço | o espaço só existe depois do B1 |
| Resolução por região | ✅ | |
| Memória dos campos 3D | — | B1 (~30 MB) |
| Carregamento progressivo | ✅ | |
| Precisão numérica | ✅ | `double` no estado, `float` só na borda do render |
| Logs de forças, momentos, ambiente | 🟡 | `AeroProbe`, `--trace`; falta o gravador |
| Repetir exatamente um cenário | ✅ | A0: repetição bit a bit (`DeterminismTests`); FECHA 1.6: também depois de um reset do mesmo avião |
| Múltiplas aeronaves | 🟡 | `AircraftEntity` por aeronave, mas os acompanhantes no pátio são estáticos (`--parked`); tráfego simulado 🔴 |
| Fidelidade por módulo | 🟡 | presets gráficos ✅; física sem níveis (desnecessário enquanto cabe no orçamento) |
| Custo computacional monitorado | ✅ GPU / 🟡 CPU | |
| Separação simulação × visual | ✅ | regra de dependências; `ArchitectureTests` |

## 27. Ordem de implementação da lista × onde estamos

| Fase da lista | Estado do WingSim |
|---|---|
| 1. Núcleo físico | ✅, validado acima do JSBSim nas partes que construiu |
| 2. Atmosfera e vento | ✅ na vertical; 🔴 na horizontal (B1) |
| 3. Meteorologia dinâmica | 🟡: nuvens, precipitação, cisalhamento ✅; térmicas, gelo, efeitos do terreno, ciclo de vida 🔴 |
| 4. Aeronave completa | 🔴 na maior parte (sistemas, instrumentos, falhas, automação) |
| 5. Validação profissional | 🟡 contínua; QTG 🔴 |

## 28. Formato das especificações

O formato que a lista propõe na §28 é bom e passa a ser o padrão para cada frente nova:
- entradas e saídas, com variáveis do barramento e unidades SI;
- modelo e equações, com referência;
- referenciais;
- dependências;
- resolução e frequência;
- fontes de dados e licença;
- limites de validade;
- critérios quantitativos de aceite;
- testes;
- prioridade e custo medido.

Os documentos 08 e 10 já seguem quase isso; falta tornar explícitos os limites de validade e a frequência.

---

## 29. O que falta na lista (acréscimos de um simulador profissional)

### 29.1 Padrão de qualificação: QTG (o "realismo" medido)

Simuladores profissionais são qualificados por normas com **testes objetivos e tolerâncias**:
- **ICAO Doc 9625**;
- **FAA 14 CFR Part 60**, Apêndice A (FFS de avião);
- **EASA CS-FSTD(A)**.

As tolerâncias valem contra dados de ensaio em voo. A tabela de testes do Apêndice A cobre:
- desempenho: decolagem, subida, cruzeiro, parada, motores;
- qualidades de voo: estática, dinâmica, curto período, fugoide, Dutch roll, espiral, efeito solo, vento cruzado,
  windshear;
- sistema de movimento;
- visual;
- som (espectros por terço de oitava);
- **atraso de transporte**: comando → resposta no visual ≤ 100 ms para FFS nível C/D.

Proposta: um `QtgHarness` nos testes que organiza os testes existentes e os novos pela numeração do Apêndice A. Cada
teste usa a tolerância da norma contra o dado publicado disponível. O pacote de dados de ensaio da Boeing é
proprietário; usamos FCOM, AFM, APD e literatura e registramos a fonte de cada valor. Muitos testes já existem
(decolagem, estol, modos dinâmicos, vento cruzado) e ganham a moldura. O atraso de transporte é novo: entrada
injetada → primeiro quadro com a mudança, medido no `CaptureController`.

### 29.2 Áudio físico

🟡 [E2](14-specs/E2-audio.md) implementada (2026-10-16): `WingSim.Audio` e a saída pelo FAudio da runtime própria.
- motores por N1/N2 com diretividade (fan para a frente, jato e núcleo para trás), Doppler exato pelo tempo retardado,
  partida, marcha lenta e reverso ✅ (EPNL dos três pontos de certificação contra o TCDS de ruído, ±3 EPNdB; marcha
  lenta no solo contra a ACRP 11-02);
- ruído aerodinâmico × q̄ e configuração (trem, flaps, *slats*, *spoilers*, camada limite, *buffet*) ✅;
- trem e flaps (atuação) ✅;
- chuva e granizo na fuselagem pelo clima no avião ✅; vento ✅;
- toque no solo, roletes, emendas da pista, guincho do pneu, freios ✅;
- propagação: ISO 9613-1, reflexão no solo por onda esférica, perda de transmissão da fuselagem ✅; descorrelação por
  turbulência 🔴;
- avisos: *stall* ✅, configuração de decolagem e fogo (737) ✅, *master caution* do A320 ligado à luz da FWC (espera a
  A6), GPWS, *overspeed* (CRC) e *callouts* 🔴 (A6; o gancho `DefineSound` está pronto);
- rádio 🔴 (T2).

Aceite pelo próprio QTG (níveis por terço de oitava em condições definidas): o `PartSixtySoundHarness` espera uma
gravação real; hoje os aceites são o EPNL de certificação, a marcha lenta medida em pista e o nível de cabine publicado.

### 29.3 Cockpit 3D e displays

PFD, ND, EICAS, MCP, overhead e iluminação do painel (doc 11 §5). A **lógica** dos displays (o que cada instrumento
mostra, a partir dos sensores do §15) pode ser escrita e testada sem GPU. O **desenho** fica para depois do Vulkan.

### 29.4 Avisos e alertas

- GPWS/EGPWS: modos 1–7 + *terrain awareness*, que usa o DEM que já temos;
- windshear reativo (o fator F já existe: `FFactorEstimator`) e preditivo (pelo radar, §29.5);
- TCAS (com tráfego);
- *overspeed*, configuração de pouso, *master caution*.

Critérios: envelopes publicados (TSO-C151, DO-161A para os modos do GPWS).

### 29.5 Radar meteorológico

Refletividade (dBZ) a partir da precipitação do **mesmo** campo das nuvens. Abrange:
- relação Z–R de Marshall–Palmer;
- atenuação por chuva;
- *tilt*/ganho;
- eco de solo pelo DEM;
- modo de turbulência (espalhamento Doppler).

É a forma mais direta de cumprir a regra "visual e físico com a mesma origem": o piloto desvia de um Cb pelo radar e
encontra a turbulência onde o radar mostrou.

### 29.6 Radioaltímetro, sondas e antenas

Leitura pelo terreno real sob a antena, com feixe (não um ponto). Dados prontos.

### 29.7 Percepção vestibular e *motion cueing*

Mesmo sem plataforma, o movimento da cabeça e da câmera sai da força específica no posto do piloto
(`motion.pilot.*` já existe): vibração da pista, *buffet*, flexão da fuselagem. Com plataforma, filtros de *washout*
clássicos.

Liga-se ao item pendente "câmera do cockpit tremendo na pista": o tremor deve ser o espectro físico, não ruído
inventado.

### 29.8 Entrada e *force feel*

- Manetes por motor (P0 do doc 10).
- Pedais com freio de pé.
- *Force feedback* com o gradiente do *feel* (o `FlightControls.cs` já calcula a força na coluna).
- *Head tracking* e VR mais tarde.

### 29.9 Visual de fenômenos físicos já simulados

Esteira de vórtices visível na umidade, *vapor* sobre os flaps (condensação por queda de pressão), distorção do ar
quente da exaustão. Render, depois do Vulkan.

### 29.10 FMS e navdata

FMC com base ARINC 424 (§15.2), rota, desempenho (VNAV, índice de custo), EFB de desempenho de pouso.

### 29.11 Estação do instrutor (IOS)

Num simulador profissional, o instrutor controla:
- congelar posição, altitude ou combustível;
- reposicionar (o menu de pausa já faz parte disso);
- falhas;
- clima em voo;
- cenários;
- *debrief* com gráficos.

No WingSim isso vira um menu, não opções de linha de comando (memória "build the spec"). Estado (FECHA 3.2, 2026-10-16):
congelamentos de posição, altitude e combustível ✅ (página Panes do menu de pausa, `sim.freeze.*`); falhas ✅ (A1);
clima em voo 🟡 (rajada e METAR como ações de cenário e da `InstructorStation`; no menu, pela página Tempo e clima);
cenários ✅ (menu Cenários: voar, salvar o voo); *debrief* 🔴 (A7).

### 29.12 Operações de solo e degelo

- *Pushback* (forças externas, doc 10 §3.13);
- APU e GPU;
- portas;
- calços;
- *cold & dark*;
- *jet blast* sobre objetos e veículos;
- **degelo com tempos de *holdover*** (§6).

### 29.13 Gravador de voo, *replay* e *debrief*

Gravação das variáveis do barramento a taxa fixa, usando a lista de parâmetros do FDR (14 CFR 121, Apêndice M) como
especificação mínima. *Replay* determinístico pela própria simulação (entradas gravadas), não por interpolação de
poses.

### 29.14 Ambiente de navegação degradado

- Interferência e *spoofing* de GNSS: tema atual na aviação (Oriente Médio, Báltico; EASA SIB 2022-02R3).
- Propagação de VOR/DME/ILS com sombra do relevo e *multipath*.
- Clima espacial degradando a precisão do GNSS.

### 29.15 Estrutura além da asa

- Flexão da fuselagem (vibração no cockpit em turbulência).
- Cargas de rajada (25.341) monitoradas.
- *Flutter* ➖.
- Cargas no trem já existem.

### 29.16 Tráfego e multiaeronave

- Aeronaves IA com o mesmo FDM simplificado ou por trajetória.
- Esteira de turbulência real entre elas (RECAT).
- Separação.
- Base para TCAS e ATC.
- *Multiplayer* mais tarde (L).

### 29.17 Choques com o ambiente

Colisão com pássaros (densidade por altitude e estação; ingestão no motor), FOD, granizo e raio com dano. Fazem parte
da injeção de panes.

### 29.18 Pouso na água

Hidrodinâmica de *ditching*: casco e flutuadores, para hidroaviões. L.

---

## 30. Plano: frentes, ordem e paralelismo

### 30.1 Restrições

- **Máquina:** um agente pesado por vez. O PC travou de novo em 2026-10-14 com a frente Vulkan rodando. Builds e
  testes sob `flock` com `-m:2`; nunca build e captura de GPU juntos.
- **Vulkan:** a migração mexe só em `Engine`, `Game` e `Shaders`. Nenhuma frente abaixo do `Engine` conflita com ela.
  As frentes visuais (cockpit, áudio, radar desenhado, gelo visual, vegetação) esperam a troca.
- **Escolhas anteriores do dono** para a física: manetes por motor + falhas, blocos de controle + hidráulico, piloto
  automático/autothrottle, *air data* + casos da NASA. Essa ordem é mantida.

### 30.2 Frentes

**Bloco A: aeronave completa (o último elo).** Em ordem:

| # | Frente | Conteúdo | Aceite principal |
|---|---|---|---|
| A0 | Correção do núcleo | casos NASA TM-2015-218675 1–3; teste de energia; convergência do passo; repetição bit a bit | tabelas publicadas; ±0,1 %; ≤ 1 % |
| A1 | Entrada e panes | manetes, reversores e alavancas por motor; `FailureMode` nos componentes; menu IOS de panes; cenários JSON | doc 10 §2.1, §3.1 |
| A2 | Sistemas 737 | hidráulico A/B/standby (taxas dos atuadores pela pressão), elétrico (barras, IDGs, APU, bateria), pneumático/sangria (carga no motor), anti-gelo, pressurização | FCOM: taxas com um sistema, autonomia da bateria, programação de cabine, incrementos de N1/EGT |
| A3 | Trims do 737 MAX | STS, Mach trim, MCAS pós-2020, 2 sensores de AoA, trim manual sob carga | FCOM / resumo FAA da recertificação |
| A4 | Sensores e instrumentos (lógica) | pitot-estático com erros, ADIRU, radioaltímetro, magnetômetro, ajuste do altímetro | erros de posição do AFM; pitot bloqueado = altímetro |
| A5 | Automação | AP/FD/A/T (MCP), depois FMS com navdata (CIFP) | ±20 ft / ±1° / ±2 kt; capturas |
| A6 | Avisos | GPWS/EGPWS com o DEM, windshear reativo, configuração, *overspeed* | TSO-C151 / DO-161A |
| A7 | Gravador, *replay*, *debrief* | gravação do barramento, *replay* determinístico | 5 min reproduzidos bit a bit |

**Bloco B: atmosfera 4D e efeitos locais.**

| # | Frente | Conteúdo | Aceite |
|---|---|---|---|
| B1 | Campo 4D | GFS/ECMWF, `WeatherField`, METAR como correção, TAF como linha do tempo, modo sem rede | sondagem real ±2 K / ±5 m/s; continuidade |
| B2 | Superfície e camada limite | balanço de energia por classe do WorldCover, CLP diurna, `z₀` do mapa, térmicas (Allen), nevoeiro de radiação, brisas | w*, z_i, base do Cu = LCL ao longo do dia |
| B3 | Relevo | ondas de montanha (Smith 1980), rotor, *ridge lift*, esteira de prédios perto da pista | caso publicado de onda (p. ex. T-REX, Sierra Nevada 2006) em comprimento de onda e w |
| B4 | Convecção organizada | CAPE/CIN, células com ciclo de vida, updraft/downdraft, microburst e frente de rajada ligados ao Cb, granizo, raios; a mesma célula para o render e para o radar | estrutura e velocidades na faixa de observações (NEXRAD/TDWR, literatura) |
| B5 | Vento no avião | amostragem por faixa (`IWindField.SampleBatch`), esteira de outras aeronaves | atraso Δx/V asa→cauda; resposta a 2 pontos |

**Bloco C: gelo** (§6), depois de A2 (anti-gelo) e B1 (LWC, temperatura).

**Bloco D: validação (QTG)**, contínua. Cada frente entrega os testes na numeração do Part 60 Apêndice A.

**Bloco E: apresentação, depois da troca para Vulkan:**
- cockpit 3D e displays (desenho da lógica do A4/A5);
- áudio;
- radar desenhado;
- gelo e para-brisa;
- vegetação (doc 11);
- glória e arco-íris;
- luzes de obstáculo.

### 30.3 O que corre agora, em paralelo com o Vulkan

Sem compilar nada, portanto sem carga na máquina:
1. **Especificações** no formato da §28 para A0–A3 e B1: variáveis do barramento, equações, dados, aceite. O código
   começa com elas prontas.
2. **Levantamento de dados e licenças**: CIFP, GFS, valores do FCOM para A2/A3, tabelas dos Apêndices C/O, casos de
   validação (sondagens, T-REX).

A implementação começa, uma frente por vez, quando a troca para Vulkan terminar:
- ordem: A0 → A1 → A2 → A3 → A4 → A5, com B1 intercalado depois de A2;
- B2–B5 e C em seguida;
- E depois da troca, conforme a lógica de A4/A5 fica pronta.

Se o dono quiser começar a implementação antes do fim do Vulkan, o mínimo seguro é uma frente de física com os builds
no mesmo lock (eles se revezam com os do Vulkan) e nada de captura de GPU. O risco é a máquina travar mais.

As especificações do item 1 estão em [14-specs/](14-specs/README.md): desde 2026-10-14 **toda frente planejada tem a
sua** (tabela do §30.5).

### 30.4 Decisão de 2026-10-14: o A320 vira o avião principal

O dono escolheu a **família A320 do FlightGear** (IDG/legoboyvdlp, GPL-2.0; A320-214 CFM, -232 IAE, A320neo -251N
LEAP-1A, -271N PW1100G) como avião principal no lugar do 737 MAX. Ela abre caminho para os outros aviões do FG
(MD-11, MD-80, 777).
- **Física continua do WingSim:**
  - `flight_model.json` próprio (faixas), validado contra dados públicos da Airbus e da EASA;
  - as tabelas aerodinâmicas do FG/JSBSim servem só de comparação.
- **Sistemas e cabine** rodam como scripts C# do pacote e no barramento:
  - o XML de sistemas do JSBSim é importado (A2);
  - o Nasal é reescrito em C# (nada roda Nasal);
  - a arte GPL (SVG, fontes, texturas, sons) é reaproveitada com créditos.
- **O que muda nas frentes da §30.2:**
  - A2 vira o importador de sistemas;
  - A3 vira FBW e sistemas do A320 (as leis C* e a reconfiguração substituem STS/MCAS);
  - a A5 ganha a especificação do FMGC;
  - entram S1 (estrutura) e E1–E4 (conversão de modelo e cabine, áudio, telas, HUD externo).
- As linhas específicas do 737 MAX nesta pesquisa (STS, MCAS, roda de trim, sistemas do 737) ficam como registro.
  Os dados levantados estão arquivados em [14-specs/README.md](14-specs/README.md#dados-do-737-max-arquivados).
  O pacote `b737-max8` continua no repositório e nos testes.

O que o pacote do FG traz (medido): ≈ 46 mil linhas de sistemas em XML do JSBSim, ≈ 36 mil linhas de Nasal, cabine 3D
separada do exterior (`Models/FlightDeck`, 1 444 objetos, ≈ 220 mil polígonos, 734 interações), 209 sons, cerca de
1 900 animações declarativas. A asa flexível não existe no FG: o rig e a viga entram pela conversão (E1) e pela S1.
A frente E entra depois da troca para Vulkan; o importador de sistemas, a lógica das telas e o modelo de voo do A320
não dependem do render.

### 30.5 Onde vive cada plano

Toda frente planejada tem uma especificação em [14-specs/](14-specs/README.md) (o índice de lá traz o estado de cada
uma: implementada, em andamento ou especificada).

| Frente | O quê | Especificação |
|---|---|---|
| A0 | correção do núcleo | [A0-nucleo.md](14-specs/A0-nucleo.md) |
| A1 | entrada por motor, panes, cenários, IOS de panes | [A1-entrada-e-panes.md](14-specs/A1-entrada-e-panes.md) |
| A2 | importador de sistemas JSBSim/FG | [A2-importador-sistemas-jsbsim.md](14-specs/A2-importador-sistemas-jsbsim.md) |
| A3 | FBW e sistemas do A320 | [A3-a320-fbw-e-sistemas.md](14-specs/A3-a320-fbw-e-sistemas.md) |
| A4 | sensores, instrumentos, navegação, GNSS | [A4-sensores-e-instrumentos.md](14-specs/A4-sensores-e-instrumentos.md) |
| A5 | piloto automático e FMGC | [A5-piloto-automatico-a320.md](14-specs/A5-piloto-automatico-a320.md) |
| A6 | avisos (GPWS/TAWS, windshear, TCAS, FWC) | [A6-avisos.md](14-specs/A6-avisos.md) |
| A7 | gravador, *replay*, estado, *debrief* | [A7-gravador-replay-debrief.md](14-specs/A7-gravador-replay-debrief.md) |
| A8 | envelope estendido, UPRT, extrapolação | [A8-envelope-estendido-uprt.md](14-specs/A8-envelope-estendido-uprt.md) |
| A9 | interações propulsivas-aerodinâmicas | [A9-interacoes-propulsivas.md](14-specs/A9-interacoes-propulsivas.md) |
| FDM-A320 | modelo de voo do A320 | implementado; matriz na [pesquisa 08 §12](08-lacunas-e-backlog.md) |
| S1 | asa flexível do A320 | [S1-estrutura-a320.md](14-specs/S1-estrutura-a320.md) |
| S2 | estrutura dinâmica | [S2-estrutura-dinamica.md](14-specs/S2-estrutura-dinamica.md) |
| FUEL / F1 | combustível por tanque (implementada) / combustível físico | [F1-combustivel-fisico.md](14-specs/F1-combustivel-fisico.md) |
| B1 | campo meteorológico 4D | [B1-campo-4d.md](14-specs/B1-campo-4d.md) |
| B2 | superfície, camada limite, térmicas | [B2-superficie-camada-limite-termicas.md](14-specs/B2-superficie-camada-limite-termicas.md) |
| B3 | escoamento sobre o relevo | [B3-escoamento-sobre-relevo.md](14-specs/B3-escoamento-sobre-relevo.md) |
| B4 | convecção e radar | [B4-conveccao-e-radar.md](14-specs/B4-conveccao-e-radar.md) |
| B5 | vento ao longo do avião, esteira | [B5-vento-no-aviao-e-esteira.md](14-specs/B5-vento-no-aviao-e-esteira.md) |
| C | gelo e contaminação | [C-gelo.md](14-specs/C-gelo.md) |
| D | QTG e validação | [D-qtg.md](14-specs/D-qtg.md) |
| E1 | conversão de modelo e cabine (fase 2: janelas) | [E1-conversao-modelo-cockpit.md](14-specs/E1-conversao-modelo-cockpit.md) |
| E2 | áudio | [E2-audio.md](14-specs/E2-audio.md) |
| E3 | telas | [E3-displays.md](14-specs/E3-displays.md) |
| E4 | HUD externo | [E4-hud-externo.md](14-specs/E4-hud-externo.md) |
| E5 | aurora e céu em altitude | [E5-aurora-e-ceu-em-altitude.md](14-specs/E5-aurora-e-ceu-em-altitude.md) |
| E6 | estímulos ao piloto | [E6-estimulos-ao-piloto.md](14-specs/E6-estimulos-ao-piloto.md) |
| R1 | helicóptero, tiltrotor, eVTOL | [R1-rotorcraft-tiltrotor-evtol.md](14-specs/R1-rotorcraft-tiltrotor-evtol.md) |
| T1 | tráfego IA, tráfego ao vivo, veículos de solo, *pushback* | [T1-trafego-ia-e-veiculos-de-solo.md](14-specs/T1-trafego-ia-e-veiculos-de-solo.md) |
| T2 | serviços de tráfego aéreo (ATC) | [T2-ats-controle-de-trafego.md](14-specs/T2-ats-controle-de-trafego.md) |
| Visual (pesquisa 11) | vegetação (W5), glória (E8), luzes de obstáculo (W5); o resto (adaptação local, GI, SSR, *motion blur*, estradas 3D…) | **[V1](14-specs/V1-paridade-visual.md)**, especificada 2026-10-16 (nuvens e meio: [N1](14-specs/N1-nuvens-e-meio-participante.md)) |
| FECHA | defeitos abertos das frentes dadas como concluídas (revisão de 2026-10-16) | [FECHA](14-specs/FECHA-defeitos-das-frentes-concluidas.md) |

---

## 31. Decisões do dono depois da análise (2026-10-14)

- **Asas rotativas entram no plano**: helicópteros, tiltrotores e eVTOL (antes registrados como fora de escopo); o dono
  fornecerá modelos livres. Especificação R1.
- **Tráfego IA, veículos de solo, *pushback* e ATC são requisitos ("SUMA importância")**: especificações T1 e T2.
- **Tráfego real ao vivo é recurso planejado**, com camada de fontes plugável; o dono confere as licenças dos provedores
  (OpenSky e outros) antes de ativar (T1 §4).
- **Tráfego barato na GPU**: orçamento de ≤ 1,0 ms e ≤ 150 *draws* para 100 aviões IA na GTX 1050 Ti (T1 §3).

## 32. Revisões externas (2026-10-14): o que já existe, o que entra e onde

O dono pediu a dois revisores externos (Grok e outro Claude) uma revisão da lista de 28 seções. A coordenação fez a
triagem dos pontos contra o código e esta pesquisa; os ✅ abaixo foram conferidos no código antes de escritos. A
triagem não separou os pontos por revisor: a coluna "Revisor" diz "externo" porque a origem de cada ponto não foi
registrada.

| Ponto | Revisor | Estado no WingSim (evidência) | Frente / especificação |
|---|---|---|---|
| Aeroelasticidade: viga modal carregada pelas faixas | externo | ✅ `Structures/StructureBeamComponent.cs` (forças normais das faixas), `B737WingFlexTests`, `A320/A320WingFlexTests` | — (torção → α: S2) |
| Torção elástica → α local, perda e reversão de aileron | externo | 🔴 a viga tem torção (`BeamSide.cs:173`) e o contrato de realimentação está desenhado (`StructureBeamComponent.cs:40-60`), mas `aeroFeedback` é recusado na carga (`:82-83`) | [S2](14-specs/S2-estrutura-dinamica.md) |
| Modos de flexão da fuselagem (vibração na cabine) | externo | 🔴 | S2 |
| Fator de carga local em qualquer estação | externo | 🟡 só no olho do piloto (`AirDataPublisher.cs:63-65`) | S2 |
| Cargas por estação e alívio ativo de carga (LAF do A320) | externo | 🟡 só o momento na raiz (`structure.*.root_moment_*`) | S2 |
| *Flutter*/divergência só como limite (VD/MD) | externo | 🔴 | S2 |
| Atitude por quaternion no ECEF | externo | ✅ `Physics/RigidBody/RigidBodyIntegrator.cs:68, 75` (quaternion combinado e normalizado), `RigidBodyState` | — |
| Precisão `double` e origem de render relativa à câmera | externo | ✅ convenção do `CLAUDE.md` ("Precision"; "Render space = ENU of an anchor, camera at the origin") | — |
| RK4 a 240 Hz com teste de convergência | externo | ✅ `FlightValidation/StepConvergenceTests` (toque: carga +0,06 %, n_z −0,07 %; frenagem: distância −0,04 %) | A0 |
| Histerese de estol de Goman–Khrabrov | externo | ✅ `Aerodynamics/AirfoilModel.cs:69, 118` | — |
| Atraso de *downwash* (Cmα̇) | externo | ✅ atraso de transporte na cauda (doc 10 §3.6; `DownwashDefinition` no `AeroSurfaceComponent`) | — |
| Derivadas de amortecimento emergentes e validadas | externo | ✅ `StabilityDerivativeTests`, `DynamicModesTests`, `B737HandlingQualityTests`, `A320HandlingQualityTests` | — |
| Respostas indiciais de Wagner/Küssner por faixa | externo | 🔴 | [B5](14-specs/B5-vento-no-aviao-e-esteira.md) |
| Espectros de von Kármán ao lado do Dryden | externo | 🟡 o σ pela EDR usa a escala de von Kármán (`TurbulenceIntensity.cs:137`); os filtros são de Dryden | B5 |
| Acoplamento giroscópico | externo | ✅ `IForceModel.InternalAngularMomentumBody` no integrador (`I ω̇ = M − ω × (Iω + h)`) | — |
| Esteira de hélice e fator P | externo | ✅ `PropellerComponent`, `PropellerSlipstream`, `PropellerPerformance` (fator P azimutal) | — |
| Relaxação do pneu, escorregamento combinado com RWYCC/GRF | externo | ✅ `GroundReactions/TyreModel.cs`, `SurfaceFriction.cs` (RCAM) | — |
| Aquaplanagem dinâmica (Horne) | externo | ✅ `TyreModel.cs`, `BrakeModel.cs` | — |
| Calor do freio e *fuse plugs* | externo | ✅ `BrakeModel.cs`, `LandingGearComponent.cs` | — |
| Dryden com discretização exata | externo | ✅ `Weather/Turbulence/DrydenTurbulence.cs` | — |
| EDR por gênero de nuvem | externo | ✅ `Weather/Turbulence/CloudTurbulence.cs:48-60` | — |
| Microburst de Oseguera–Bowles e fator F | externo | ✅ `Weather/Shear/OsegueraBowlesMicroburst.cs`, `FFactorEstimator.cs` | (ligar ao Cb: B4) |
| WMM2025 | externo | ✅ `Core/Geodesy/WorldMagneticModel.cs` | — |
| Geoide × elipsoide | externo | ✅ A0 (`IGroundProvider.GeoidUndulation`, `AltitudeMslUsesTheGeoid`) | — |
| TAT | externo | ✅ sonda com recuperação e atraso (`sensor.tat_probe`, A4); a `airdata.tat_c` do FDM continua ideal (recuperação 1) | — |
| V1/VR/V2, FLEX/*derate*, calculadora de decolagem | externo | ✅ `FlightDynamics/Performance/TakeoffPerformanceModel.cs`, `A320PerformanceTests.FlexTemperatureOnALongRunway`, `Performance/TakeoffPerformanceCalculatorTests` | — |
| VMCA e 2º segmento OEI | externo | ✅ `A320EngineOutTests.AirMinimumControlSpeed`, `SecondSegmentGradient`; `B737EngineOutTests` | — |
| RNG por contador reprodutível e repetição bit a bit | externo | ✅ `Environment/Stochastic/CounterRng.cs`, `DeterminismTests` | — |
| Panes pelo IOS | externo | ✅ A1 (`Game/Menus/FailuresPage`, `FailureScheduler`) | — |
| Combustível por tanque | externo | ✅ FUEL (2026-10-14): tanque a tanque no menu e no instrutor, *load sheet*, desbalanceamento físico | FUEL |
| Densidade × temperatura, *cold soak*, congelamento | externo | 🔴 | [F1](14-specs/F1-combustivel-fisico.md) |
| *Sloshing* (CG e inércia em manobra) | externo | 🔴 | F1 |
| Bombas descobertas em atitudes anormais; água no combustível | externo | 🔴 (só inanição por nível: `MassModel`) | F1 |
| Envelope estendido UPRT/estol completo; dados de α alto (NASA GTM) | externo | 🟡 pós-estol de placa plana (`AirfoilModel.cs:71, 283`) sem calibração de α alto | [A8](14-specs/A8-envelope-estendido-uprt.md) |
| Indicador de envelope validado no IOS | externo | 🔴 | A8 |
| Política explícita de extrapolação de tabelas e polares | externo | 🔴 | A8 |
| *Buffet* de Mach, *coffin corner*, *Mach tuck* | externo | 🟡 *Mach tuck* no `AirfoilModel` (`:37-44`); *buffet* de 1,3 g sem validação (doc 10 §3.6) | A8 |
| *Jet blast* e esteira de hélice sobre objetos e solo | externo | 🔴 | [A9](14-specs/A9-interacoes-propulsivas.md) |
| Efluxo do reverso sobre o leme | externo | 🔴 | A9 |
| Momento de arfagem da linha de tração | externo | ✅ emergente (empuxo na posição e na linha de cada motor, CODEMAP "Engines") | A9 (teste) |
| *Downwash* induzido pelo jato na empenagem (arrasto de ar pelo jato em TOGA) | externo | 🔴 candidato principal à rotação sozinha do NW985 que falta (FECHA 1.8: ΔCm ≈ 0,06–0,09 a 110 kt; Ricou–Spalding 5,4° no ar parado); entra com fonte de validação (túnel ou voo), no A320 e no 737 | A9 |
| *Downwash* da empenagem no efeito solo (imagem do sistema de vórtices) | externo | ✅ FECHA 1.8 (ESDU 72023, `groundImageFactor` 1 no A320): ponto neutro no solo 63,1 % MAC, atrás do trem principal | — |
| Distorção de entrada (vento cruzado, α alto); esteira de hélice com efeito solo | externo | 🔴 | A9 |
| Chuva forte (dados da NASA) | externo | 🔴 | [C](14-specs/C-gelo.md) |
| Insetos, sujeira, erosão do bordo de ataque | externo | 🔴 | C |
| Arrasto de lama/neve molhada na corrida (CS 25.1591) | externo | 🟡 atrito e aquaplanagem ✅; arrasto de deslocamento 🔴 | C |
| Latência de barramento (ARINC 429, AFDX) | externo | ✅ ARINC 429 (`Sdk/Control/ArincLink`: taxa do rótulo e atraso de transporte, números [est]); AFDX 🔴 | [A4](14-specs/A4-sensores-e-instrumentos.md) |
| Cadeias de pane correlacionadas (gelo no pitot + aquecimento → ADR → lei) | externo | 🔴 | A4 (teste de cenário), C, A3 |
| Erros de ADF (efeito noturno, refração costeira, trovoada) | externo | 🔴 | A4 |
| DME por distância oblíqua; *bends* e *multipath* do ILS | externo | 🟡 DME oblíquo ✅ (`DmeIsSlantRange`); *bends* e lóbulos 🔴 | A4 |
| Erro de altímetro em temperatura fria e tabelas de correção | externo | ✅ emerge da coluna no ADR (`ColdTemperatureAltimeterError`: 186 ft, tabela do PANS-OPS 190 ft) | — |
| EVS (infravermelho pela temperatura de superfície da B2) e SVS | externo | 🔴 depois | B2 + E3 (registrado) |
| *Transponder* e ADS-B com TCAS | externo | 🔴 | A4, A6, T1 |
| ARINC 424 e ciclo AIRAC de 28 dias (CIFP) | externo | 🔴 | A4, A5 |
| Estratégia de aviônica: simular, nunca emular (ARINC 610) | externo | ✅ decisão registrada | A4 §0 |
| *Motion cueing* (*washout*, coordenação de inclinação, 6 DOF) e *cue* vestibular na câmera | externo | 🔴 | [E6](14-specs/E6-estimulos-ao-piloto.md) |
| *G-seat* | externo | 🔴 | E6 |
| *Buffet* e vibração como saídas físicas | externo | 🔴 | E6 (+ S2, A8) |
| *Control loading* (*breakout*, gradiente, atrito, detentes, trim, charneira, *shaker*/*pusher*, *backdrive*, FFB) | externo | 🟡 sensação da coluna do 737 por script (`B737ColumnFeelTests`) | E6 (+ A3 §3.3) |
| Atraso de transporte de ponta a ponta por canal | externo | 🔴 | E6, [D](14-specs/D-qtg.md) §4: EASA (texto lido) 150 ms para FFS C/D e 300 ms para A/B; FAA 100/300 ms a confirmar (tabela em imagem no eCFR); meta do WingSim 100 ms |
| Roteiro de dados de validação (proveniência → teste) | externo | 🟡 etiquetas [pub]/[est]/[cal] nos pacotes, sem sistema | D §5 |
| Incerteza do dado-fonte por modelo | externo | 🔴 | D §5 |
| Comparação automática por *replay* de manobra de ensaio | externo | 🔴 | D §6 + A7 |
| Modelo de piloto (McRuer) para testes em malha fechada | externo | 🔴 (o `SimHarness` tem um AP simples) | D §6 |
| Modos mais rápidos que o tempo real e alta fidelidade offline | externo | 🟡 execuções *headless* existem (`SimHarness`, `SimulationSession.StepOnce`) | D §6 |
| SIL/HIL | externo | 🔴 (L) | D §6 |
| DAVE-ML (ANSI/AIAA S-119) | externo | 🔴 (L) | D §6 |
| *Pushback*, reboque, limites da roda do nariz | externo | 🔴 (forças externas: doc 10 §3.13) | [T1](14-specs/T1-trafego-ia-e-veiculos-de-solo.md) §7 |
| Cata-vento estacionado | externo | 🟡 emerge na corrida (`TakeoffRollTrackingTests`: com pedais neutros o nariz vai ao vento); estacionado sem teste | T1 (teste) |
| *Ground loop* de trem convencional | externo | 🔴 sem pacote de trem convencional para testar | pacote `ga-trainer` (pesquisa 13 §8.1) |
| Colisão com pássaros, FOD, fumaça na cabine | externo | 🔴 (ingestão pendente na A1) | A1 (pendências), pesquisa 13 §29.17 |
| *Ditching* | externo | 🔴 (L) | pesquisa 13 §29.18 |
| Efeito aerodinâmico do fluido de degelo na rotação | externo | 🔴 | C §7 |
| Helicópteros, tiltrotores, eVTOL | externo | 🔴 **no plano por decisão do dono (§31)** | [R1](14-specs/R1-rotorcraft-tiltrotor-evtol.md) |
| HLA/DIS (simulação distribuída) | externo | ➖ por ora (L) | — |
| OGC CDB | externo | ➖ temos formato próprio de tiles (`World/Terrain`) | — |
| Convenções de eixos | externo | ✅ documentadas no `CLAUDE.md`; corpo X à frente, Y à direita, Z para baixo = eixos do corpo da ISO 1151-1 e do ANSI/AIAA R-004-1992 | — |
| Propósito e régua de fidelidade | externo | ✅ escrito no §0: realismo de estudo, não certificado; FFS nível D como régua onde houver dado | §0, D |
| Tráfego IA, veículos de solo, *pushback*, ATC | dono | 🔴 requisito "SUMA importância" (§31) | T1, [T2](14-specs/T2-ats-controle-de-trafego.md) |

## 33. Cruzamento item a item: pendências × frentes (2026-10-15)

O dono lembrou que a parte de clima e física deste catálogo é muito maior que a lista de frentes B. Cada item 🔴/🟡
das §1–22 foi conferido contra as especificações da [pesquisa 14](14-specs/README.md). Fica assim:
- **Coberto:** o item já tem frente com especificação. A tabela abaixo dá a frente.
- **Sem dono:** o item ganha uma especificação nova (marcadas ★). Elas entram na ordem de execução do índice da
  pesquisa 14.

| Seção | Itens pendentes | Frente |
|---|---|---|
| §1.1 | estol dinâmico profundo, *upset*, *buffet* de Mach | A8 |
| §1.1 | **efeito de Reynolds nas polares** (C_L,max(Re), NACA TR-824), **vórtice do *chine* da nacele e interferência nacele–asa no estol**, validação do arrasto de onda (M 0,74–0,82) e do incremento do trem baixado | ★ **[A10 — aerodinâmica fina](14-specs/A10-aerodinamica-fina.md)** (especificada 2026-10-15) |
| §1.1 | momentos de charneira; torção → α local, reversão de aileron | A3 (atuadores), E6 (*feel*); S2 |
| §1.1, §3.3 | vórtices de ponta e esteira de outras aeronaves; turbulência ao longo do avião | B5 |
| §1.3 | IAS com erro de posição; altímetro com ajuste; energia/TECS | A4; A5 |
| §2, §3.1, §21 | mudanças bruscas entre massas de ar, gradiente horizontal | B1 ✅ (escala do modelo) |
| §2, §3.1, §21 | **frentes mais finas que a grade (~50 km), zona frontal com cisalhamento, nuvens e precipitação frontais, advecção sintética** (o B1 §4 empurrou isso para "B2–B4", que não o cobrem) | ★ **[B7 — frentes e mesoescala sintética](14-specs/B7-frentes-e-mesoescala.md)** (especificada 2026-10-15) |
| §3.1, §4, §11, §12 | variação diurna, balanço de energia de superfície, CLP diurna/noturna, térmicas, `z₀` do mapa, nevoeiro de radiação, brisas | B2 |
| §3.2, §5.1 | ondas de montanha, rotor, *ridge lift*, canalização, abrigo, esteira de prédios, lenticulares | B3 |
| §3.3, §4, §5.3 | CAPE/CIN, células com ciclo de vida, *downdraft* evaporativo, frente de rajada, microburst ligado ao Cb, granizo, raios (taxa e visual) | B4 |
| §5.1 | **nuvens vindas do próprio campo (GFS: cobertura e água de nuvem por nível)**, evolução temporal das camadas estratiformes, correção do METAR pelo relevo real, "observado × previsto × simulado" no HUD e no IOS, TAF de várias estações | ★ **[B1.1 — pendências do campo 4D](14-specs/B1.1-pendencias-do-campo-4d.md)** (especificada 2026-10-15) |
| §3.3 | **turbulência de céu claro e de onda de montanha em rota** (ex.: Andes, pergunta do dono de 2026-10-15). Hoje: EDR pelo Richardson **da coluna local** (`CloudTurbulence.ClearAirEdr`), que com o campo 4D já vê o cisalhamento real das correntes de jato; a 0,25° (~25 km) o GFS **não resolve** as ondas de montanha (λ 5–40 km) | onda, quebra, rotor e vento descendente: **B3** (teoria linear sobre o nosso DEM, zona de quebra EDR 0,4–0,7). Índices de CAT do campo 4D com os gradientes horizontais (Ellrod TI1/TI2, frontogênese, deformação; calibração em EDR no estilo do GTG, Sharman et al.) e, como fontes reais **abertas da API do aviationweather.gov, sem cadastro** (verificado em 2026-10-15):
- os **SIGMETs internacionais** (`/api/data/isigmet`), globais, com polígono, faixa de níveis e tipo. Às 06Z havia 28 de turbulência, entre eles o "SACF CORDOBA FIR SEV MTW OBS FL140–280", ondas de montanha severas na região dos Andes;
- os **PIREPs/AIREPs** (`/api/data/pirep` com `bbox`), relatos pontuais com intensidade.

Essas fontes ajustam e validam o EDR do modelo. A grade WAFS de EDR a 0,25° (CAT e MWT separadas, FL100–FL450) fica no WIFS, que **exige credenciais** (HTTP 401 sem login). Ela só entra se o dono obtiver acesso.

Destino: ★ **[B1.1](14-specs/B1.1-pendencias-do-campo-4d.md)** §3.6–3.7 |
| §5.1, §5.2, §6 | água super-resfriada, SLD, cristais de gelo, graupel; gelo inteiro; chuva forte na asa | C |
| §5.2, §10, §20 | **acúmulo de água e neve na pista ao longo do tempo, drenagem por inclinação e *grooving*, RWYCC por terço da pista, temperatura da superfície da pista e gelo, depósito de borracha, aquaplanagem viscosa e de borracha revertida, afundamento em solo mole, temperatura do pneu por rolamento, avaliação de desempenho de pouso (FAA SAFO 15009: distância pelo RWYCC)** | ★ **[W4 — superfície da pista](14-specs/W4-superficie-da-pista-e-do-mar.md)** (especificada 2026-10-15; "W1" no rascunho, renomeada porque W1–W3 já são frentes do mundo no WORLD_DATA) |
| §11, §29.18 | **estado do mar independente do vento local (marulho/*swell*), altura de onda para hidroaviões, *ditching*** | ★ **[W4](14-specs/W4-superficie-da-pista-e-do-mar.md)** §3.7–3.8 |
| §5.2, §8.2, §17 | **ingestão de água, granizo e cinzas**; **cinzas vulcânicas** (erosão, perda de empuxo, EGT, apagamento: BA009, KLM867); **poeira e areia** (aerossol mineral: cor, espectro, visibilidade do METAR DU/SA/DS/SS); **fumaça** | ★ **[B6 — aerossóis e partículas](14-specs/B6-aerossois-e-fenomenos-eletricos.md)** (especificada 2026-10-15) |
| §5.3, §17 | **descarga elétrica no avião, estática, EMI, fogo de Santelmo** (o B4 só gera a taxa e o visual dos raios) | ★ **[B6](14-specs/B6-aerossois-e-fenomenos-eletricos.md)** §3.4–3.5 |
| §7 | transferência entre tanques; fluidos | A3, F1 |
| §8.1 | CHT, detonação, partida a frio, gelo de carburador | ➖ até haver um pacote a pistão (os de pistão foram arquivados em 2026-10-15) |
| §8.2, §8.4, §19 | sangria e extração de potência | backlog 08 §15 → P1.2, A3 |
| §8.2, §8.4, §19 | ***surge*/estol de compressor, motor travado, fogo no motor (física), óleo (pressão, temperatura, consumo), vibração, degradação (margem de EGT, deterioração), ingestão de pássaros/FOD** | ★ **[M1 — turbofan completo](14-specs/M1-turbofan-completo.md)** (especificada 2026-10-15) |
| §8.4, §16 | elétrico, hidráulico, pneumático, pressurização física, ar-condicionado | A3, P1.2 |
| §9, §19 | folgas, atrito, histerese, atuadores, FBW, *runaway*, travamento | A3, A1, E6 |
| §10 | *shimmy* | ★ **[W4](14-specs/W4-superficie-da-pista-e-do-mar.md)** §3.5 |
| §11, §14, §18 | **vegetação 3D** (render e o seu `z₀`), **obstáculos fora dos aeroportos** (torres, mastros do OSM) e **luzes de obstáculo** (Anexo 14 cap. 6), **placas de saída e distância remanescente** | ★ **[W5 — obstáculos, vegetação e sinalização](14-specs/W5-obstaculos-vegetacao-e-sinalizacao.md)** (especificada 2026-10-15; "W2" no rascunho) |
| §14 | iluminação da cabine (*flood*, integral, painéis) | E3 (telas) + ★ **W5**? Não: entra na **P1.3** (cabine interativa: as luzes do painel são controles) |
| §16 | **hipóxia, TUC, máscaras de oxigênio, efeitos de G no piloto (*greyout*, G-LOC)**, temperatura e umidade da cabine | ★ **[E7 — fisiologia do piloto](14-specs/E7-fisiologia-do-piloto.md)** (especificada 2026-10-15; a pressurização em si é A3) |
| §17 | **refração terrestre (horizonte, *looming*), miragens, cintilação sobre pista quente e exaustão, glória, arco-íris** | ★ **[E8 — óptica atmosférica](14-specs/E8-optica-atmosferica.md)** (especificada 2026-10-15; a refração dos astros pelo campo 4D já está na R-FIX item 11) |
| §15 | sensores, navegação, GNSS, procedimentos | A4, A5 |
| §18 | tráfego, esteira, ATC, VFR/IFR, mínimos | T1, T2, B5 |
| §19 | panes de motor, sistemas, sensores, fogo em compartimento, trem travado, cascatas | A1 (contrato) + A3, A4, M1 |
| §20 | testes de integração ponta a ponta | em cada frente (aceite) |
| §22 | *rate groups* | P1 (ordem de passo com taxas) |

As especificações ★ seguem o formato da §28 e são escritas antes da implementação de cada uma. Em 2026-10-15 todas estão escritas: B1.1, W4, M1, A10, B7, B6, W5, E7 e E8 (W4 e W5 eram "W1" e "W2" no rascunho; renomeadas porque W1–W3 já são as frentes do relevo, da imagem e dos aeroportos no `docs/WORLD_DATA.md`).
