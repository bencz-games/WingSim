# B5 — O vento ao longo do avião: amostragem por faixa, turbulência espacial (von Kármán), aerodinâmica não estacionária e esteira de outras aeronaves

Frente B5 da [pesquisa 13 §3.3 e §30.2](../13-requisitos-simulador-completo.md) e do [doc 10 §3.5](../10-jsbsim-parity.md).
Hoje o vento é amostrado **uma vez no CG** e mantido nos quatro estágios do RK4; a asa inteira e a empenagem veem o
mesmo vento, e o gradiente sobre o avião vem só das rajadas rotacionais de Dryden. Com os campos espaciais das
frentes B2–B4 (térmicas, ondas, células) e com a esteira de outras aeronaves, isso não basta: o vórtice de uma esteira
só rola o avião porque o escoamento muda ao longo da envergadura.

Incorpora dois pontos das revisões externas (pesquisa 13 §32): respostas indiciais de Wagner e Küssner por faixa e
espectros de von Kármán ao lado do Dryden.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Amostragem por ponto aerodinâmico**: no início do passo, cada faixa das superfícies, cada corpo (fuselagem, naceles) e cada entrada de motor ganha uma `WindQuery`; o campo suave é amostrado em lote (`IWindField.SampleBatch`) e a diferença W(ponto) − W(CG), em eixos do corpo, é guardada e subtraída da velocidade local do ar em cada estágio | É o desenho previsto no próprio contrato (`WindQuery.cs:41-46`); mantém o CG como referência do `AirData` e dos sensores |
| 2 | **Turbulência espacial congelada** (von Kármán, campo 3D sintético pelo tensor espectral de Mann 1998, hipótese de Taylor) amostrada nos mesmos pontos; com ela ativa, o **Dryden do avião é desligado (linear e rotacional)**, porque o campo já contém o gradiente | Um vórtice ou uma rajada que passa pela asa e depois pela cauda só é coerente com um campo no espaço; o Dryden pontual continua como modo barato e para o trim |
| 3 | **Aerodinâmica não estacionária na faixa**: função de Wagner (mudança de α) e de Küssner (penetração da rajada) por aproximação exponencial de dois termos (R. T. Jones), como dois estados por faixa, somados ao atraso de *downwash* e à separação de Goman–Khrabrov que já existem | A rajada não cria a sustentação instantaneamente; o pico de carga de rajada (25.341) e a resposta de alta frequência dependem disso |
| 4 | **Esteira de vórtices** de outras aeronaves como `WindFeature`: pares de vórtices de Burnham–Hallock gerados ao longo da trajetória do gerador, com circulação inicial pelo peso, descida, deriva com o vento, decaimento em duas fases (P2P de Holzäpfel 2003) e efeito solo | É o modelo de engenharia usado em estudos de separação (RECAT); a esteira de cada avião do tráfego (T1) e do próprio usuário |
| 5 | O teste de aceite da amostragem é o **atraso asa → cauda Δx/V** com a rajada espacial que já existe (`SpatialCosineGust`) | Critério do doc 10 §3.5 |

Incertezas:
- o custo da amostragem por faixa depende do número de faixas (737 ≈ 60–80 pontos); medir e, se preciso, amostrar a
  cada 2 passos e interpolar;
- o campo de turbulência congelado precisa de comprimento suficiente para não repetir (domínio periódico); usamos
  domínio de 4 × L_u em cada direção com recentragem suave;
- a decaída da esteira depende da EDR e da estratificação, que vêm do clima; a incerteza do P2P (bandas de 95 %) é
  publicada e vira a tolerância do teste.

## 1. O que existe

- Contrato: `src/WingSim.Environment/Weather/WindQuery.cs:16-21` (`WindQuery` com ECEF, MSL, AGL, tempo e NED),
  `:29-33` (`WindFeature` pura), `:47-54` (`IWindField.SampleBatch`, sem alocação) e a nota `:41-46` (amostragem por
  faixa; desligar as rajadas rotacionais de Dryden quando o campo espacial estiver ativo).
- Implementação: `WeatherSnapshot.cs:132-153` (`WindNed` soma perfil, features e correntes das nuvens; `SampleBatch`
  num laço).
- Amostra no CG: `FlightDynamics/Atmosphere/AtmosphereCoupling.cs:79-95` (`Sample`: vento total no CG,
  `GustRateBody`), aplicada em `FlightDynamicsModel.cs:148, 163` (velocidade do ar = inercial − vento).
- Dryden: `Weather/Turbulence/DrydenTurbulence.cs:48-100` (discretização exata, linear + rotacional);
  `TurbulenceIntensity.cs:45` (`RotationalGusts`), `:137` (σ pela EDR com a escala de von Kármán de 762 m).
- Rajadas: `Weather/Gusts/DiscreteGusts.cs:11-60` (`CosineGustEvent`, temporal), `:78-95` (`SpatialCosineGust`,
  propagação no espaço: dá o atraso asa → cauda).
- Faixas: `FlightDynamics/Aerodynamics/AeroSurfaceComponent.cs:439-524` (passo 1 por faixa: velocidade local
  `ctx.AirVelocityBody + ω × r` em `:443`, esteira de hélice, separação), `_stripNormalForce`.

## 2. Modelo

### 2.1 Amostragem por ponto

1. No `BeginStep`, depois do `AtmosphereCoupling.Sample`, o FDM monta um vetor de `WindQuery` (pré-alocado) com os
   pontos registrados pelos componentes (`IWindSampled.WindPoints`: faixas no quarto de corda, centros de corpos,
   entradas de motor): posição ECEF = CG + R·r, MSL e AGL do CG mais o deslocamento vertical NED do ponto.
2. `SampleBatch` do campo suave (perfil + features: térmicas, ondas, células, esteiras) e, se ativa, da turbulência
   espacial (§2.2).
3. ΔW_i = R_ned→corpo·(W_i − W_cg) guardado por ponto; o CG continua usando o total (para o `AirData`).
4. Em cada estágio, a faixa usa v_local = v_ar,cg + ω × r − ΔW_i. O vento fica constante no passo, como hoje (doc 03
   §9.2 item 6).

O modo é por avião e por configuração (`windSampling: "cg" | "points"` no `flight_model.json`), padrão "points" quando
há campos espaciais ativos.

### 2.2 Turbulência espacial (von Kármán)

- Campo de velocidades 3D sintético (u, v, w) com o espectro de von Kármán e as escalas e intensidades do
  MIL-HDBK-1797 (as mesmas do `TurbulenceIntensity`: σ e L por altitude, EDR das nuvens), gerado por FFT com o tensor
  espectral isotrópico ou o de Mann (1998, *Probab. Eng. Mech.* 13) para a camada limite cisalhada.
- Grade de 64 × 32 × 16 [est] com espaçamento ~L/8, periódica, ancorada na massa de ar (deriva com o vento médio:
  hipótese de Taylor); dois campos em cruzamento suave para não repetir.
- Intensidade modulada no espaço pela EDR local (nuvens, CAT, rotor), ou seja σ(x) multiplica o campo normalizado.
- Com o campo ativo: `AircraftWindCoupling` não soma o Dryden e `GustRateBody` = 0.
- **Também no modo pontual**: opção de filtros que aproximam o von Kármán (as funções de transferência racionais do
  MIL-HDBK-1797, §B.3 [verificar seção]) ao lado do Dryden, escolhida no cenário (`turbulence.spectrum: "dryden" |
  "vonKarman"`).

### 2.3 Wagner e Küssner por faixa

- Coordenada adimensional s = 2·V·t/c por faixa (V local, c a corda da faixa).
- Mudança de α (circulatória): C_L,c(s) = 2π·[α_ef(0)·φ(s) + ∫ φ(s − σ)·dα_ef/dσ dσ], φ(s) ≈ 1 − 0,165·e^(−0,0455·s) −
  0,335·e^(−0,3·s) (Jones).
- Penetração de rajada: ψ(s) ≈ 1 − 0,5·e^(−0,13·s) − 0,5·e^(−s) (aproximação de Sears/Jones para Küssner).
- Forma de estado (Leishman, *Principles of Helicopter Aerodynamics*, cap. 8): dois estados por função e por faixa,
  integrados com a discretização exata no passo (o mesmo cuidado do Dryden).
- Composição com o que existe: o α efetivo que entra na polar e na separação de Goman–Khrabrov passa a ser o α
  filtrado pela resposta indicial; a parte da rajada (ΔW_i normal) passa por Küssner, a parte do movimento por Wagner.
  O atraso de *downwash* na cauda continua como está.
- Liga/desliga por superfície (`unsteady: true`); padrão ligado nas asas e empenagens.

### 2.4 Esteira de vórtices

- **Geração:** cada avião (usuário, tráfego T1) registra, a cada 0,5–1 s, um par de vórtices na posição da asa:
  circulação Γ₀ = M·g/(ρ·V·b₀), espaçamento b₀ = s·b com s = π/4 (carregamento elíptico; o pacote pode dar s da
  distribuição de carga calculada pelas faixas), raio de núcleo r_c ≈ 0,03–0,05·b [est].
- **Perfil (Burnham & Hallock 1982):** v_θ(r) = Γ/(2π)·r/(r² + r_c²) para cada vórtice e sua imagem no solo.
- **Transporte:** descida mútua w₀ = Γ/(2π·b₀), deriva com o vento médio (incluindo o vento cruzado e o cisalhamento),
  efeito solo pelo método das imagens (afastamento lateral e *rebound*), estratificação desacelera a descida.
- **Decaimento:** modelo P2P (Holzäpfel 2003, *J. Aircraft* 40(2)): fase de difusão até T₂ (função da EDR
  normalizada ε* e da estratificação N*) e decaimento rápido depois; ε e N do clima no ponto (CloudTurbulence/Dryden,
  coluna).
- **Campo:** `WakeVortexField : WindFeature` com os segmentos de todos os geradores num índice espacial; somente os
  segmentos num raio de ~3 envergaduras são somados por ponto.
- **Categorias:** ICAO (L/M/H/J), RECAT-EU (A–F, EUROCONTROL 2015/2018) e FAA RECAT; as separações de distância e de
  tempo por par de categorias ficam num arquivo de dados (`data/atm/wake_separation.json`) para a T2 (ATC) e para os
  testes; categoria de cada pacote pelo MTOW e pela envergadura.
- **Visual:** a mesma esteira desenha a condensação na umidade alta e o *vortex* sobre a pista molhada (pesquisa 13
  §29.9, depois do Vulkan).

## 3. Entradas e saídas, referenciais, dependências, frequência

- **Barramento:** `weather.wind_sampling` (0 CG, 1 pontos), `weather.wake_rmc` (coeficiente de momento de rolamento
  induzido pela esteira no passo, diagnóstico), `weather.wake_nearest_m`; `aero.<surface>.unsteady_cl_lag` (diagnóstico).
- **Referenciais:** pontos em coordenadas do *datum* → corpo → ECEF; vento em NED; ΔW em corpo.
- **Dependências:** `Environment` (campo de turbulência, esteira, funções indiciais como utilitário puro em
  `Core`/`Environment`), `FlightDynamics` (pontos dos componentes, estados não estacionários nas faixas), `Simulation`
  (geradores: entidades do usuário e do tráfego). Nenhuma aresta nova.
- **Frequência:** amostragem no passo (240 Hz) ou a cada 2 passos com interpolação se o custo pedir; turbulência:
  geração do campo em fundo; esteira: segmentos novos a 1–2 Hz, avaliação no passo.

## 4. Dados e licenças

- MIL-HDBK-1797 e MIL-F-8785C (domínio público, EUA): espectros e escalas.
- RECAT-EU (EUROCONTROL, *European proposal for revised wake turbulence categorisation and separation minima on
  approach and departure*, 2015, e RECAT-EU-PWS 2018): público, citado; ICAO Doc 4444 (categorias e separações):
  não livre, citado.
- Medidas de esteira para validação: campanhas de lidar publicadas (Memphis/DFW pela NASA, WakeOP/WakeFRA pela DLR),
  em artigos (Holzäpfel 2003; Holzäpfel et al. 2003) — usamos os valores publicados, não os dados brutos.

## 5. Limites de validade

- Campo suave e turbulência amostrados em ~60–80 pontos: escalas menores que a faixa (1–2 m) não existem.
- Wagner/Küssner são de perfil fino incompressível; acima de M ~0,6 a resposta indicial muda (Leishman) — mantida com
  o aviso de envelope da A8.
- Esteira: vórtices retilíneos por segmento; sem instabilidade de Crow nem anéis de vórtice (o decaimento rápido do P2P
  os representa em média).

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `TailMeetsTheGustLaterByDxOverV` | `tests/WingSim.Tests/FlightValidation/SpatialGustTests.cs` | `SpatialCosineGust` vertical: o pico de ΔC_L na cauda atrasa em relação à asa Δx/V ± 1 passo; a arfagem segue a análise de dois pontos (asa + cauda com o atraso) ±10 % (doc 10 §3.5) |
| `UniformWindGivesTheSameLoadsAsTheCgSample` | `Aero/WindSamplingTests.cs` | campo uniforme: cargas com pontos = com CG a 1e-12 relativo (regressão) |
| `VonKarmanFieldMatchesTheSpectrum` | `Weather/TurbulenceFieldTests.cs` | PSD de u, v, w amostrados ao longo de uma reta = espectro de von Kármán ±10 % na faixa 0,1/L–10/L; σ = alvo ±5 %; correlação lateral entre pontos separados pela envergadura = função de correlação teórica ±0,05 |
| `VonKarmanPointFiltersMatchTheHandbook` | `DrydenTurbulenceTests` | filtros racionais de von Kármán: PSD ±10 % do espectro exato |
| `NoDoubleCountingWhenTheFieldIsOn` | `Weather/TurbulenceFieldTests.cs` | campo ativo: Dryden linear e rotacional zerados; σ total de n_z em turbulência moderada = o do modo Dryden ±15 % (as duas representações do mesmo σ) |
| `WagnerAndKussnerStepResponses` | `Aero/UnsteadyAeroTests.cs` | degrau de α e degrau de rajada numa faixa isolada: C_L(s) = φ(s)/ψ(s) de Jones ±1 % |
| `SearsFrequencyResponse` | idem | rajada senoidal: amplitude e fase da sustentação = função de Sears (aproximação) ±5 % até k = 1 |
| `GustLoadAlleviationFactor` | `FlightValidation/GustLoadTests.cs` | avião rígido em mergulho puro, rajada 1 − cos de 25.341: n_z pico/n_z quase estático = fator K_g de Pratt (0,88μ/(5,3 + μ)) ±10 % |
| `WakeCirculationAndDescent` | `Weather/WakeVortexTests.cs` | Γ₀ = Mg/(ρVb₀) e w₀ = Γ₀/(2πb₀) a 1e-9; em ar calmo, a descida até T₂ e o decaimento dentro da banda de 95 % do P2P publicada para o mesmo ε* e N* |
| `WakeDriftsWithTheCrosswindAndRebounds` | idem | vento cruzado 3 m/s: o vórtice a barlavento fica perto da pista e o outro sai (*stalling vortex*); perto do solo, separação lateral cresce como o método das imagens |
| `WakeEncounterRollsTheFollower` | idem | A320 atrás de um avião pesado (A-F do RECAT) a 3, 4, 5 NM em ar calmo, mãos livres, cruzando o eixo do vórtice: o momento de rolamento induzido integrado nas faixas = o analítico da faixa por faixa ±10 %; inclinação máxima decresce com a distância; na separação RECAT do par, o RMC induzido fica abaixo da autoridade de rolamento do A320 [critério de risco: razão RMC_vórtice/RMC_controle < 0,5–0,7, est da literatura de RECAT] |
| `SamplingAllocatesNothing` | `AllocationAssert` | 0 B por passo com 80 pontos, campo de turbulência e 20 segmentos de esteira |

## 7. Prioridade, custo, arquivos

- **Prioridade:** P2; a amostragem por ponto e Wagner/Küssner podem vir cedo (são do FDM); o campo de turbulência
  depois da B2–B4; a esteira junto com o tráfego (T1).
- **Esforço:** amostragem por ponto ~3 dias; campo de von Kármán ~4 dias; filtros de von Kármán pontuais ~1 dia;
  Wagner/Küssner ~3 dias; esteira ~5 dias; testes ~3 dias.
- **CPU [est, medir]:** 80 pontos × (perfil + features ≈ 0,3 µs) ≈ 25 µs/passo; turbulência interpolada ≈ 5 µs;
  estados indiciais ≈ 2 µs; esteira ≈ 10 µs com 20 segmentos próximos. Total < 50 µs/passo (≈ 1 % de um núcleo).

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/Executive/FlightDynamicsModel.cs`, `StepContext` | montagem dos pontos, amostra em lote, ΔW por ponto |
| `src/WingSim.FlightDynamics/Aerodynamics/AeroSurfaceComponent.cs`, `AeroBodyComponent.cs` | `IWindSampled`; ΔW na velocidade local; estados de Wagner/Küssner |
| `src/WingSim.FlightDynamics/Atmosphere/AtmosphereCoupling.cs` | modo de amostragem; Dryden desligado com o campo |
| `src/WingSim.Environment/Weather/Turbulence/` | `TurbulenceField` (von Kármán/Mann por FFT), filtros de von Kármán no `DrydenTurbulence` (ou `VonKarmanTurbulence`) |
| `src/WingSim.Environment/Weather/Wake/` (novo) | `WakeVortexField`, `WakeGenerator`, `P2PDecay`, `WakeCategory` |
| `src/WingSim.Simulation/` | geradores de esteira por entidade |
| `data/atm/wake_separation.json` (novo) | separações ICAO/RECAT-EU por par |
| testes | §6 |
| documentos | CODEMAP (vento ao longo do avião, esteira), READMEs, doc 10 §3.5 (✅), pesquisa 13 §3.3 |
