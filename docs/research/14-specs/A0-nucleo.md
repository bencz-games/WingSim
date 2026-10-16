# A0 — Correção do núcleo: casos NASA, auditoria de energia, convergência do passo e repetição bit a bit

Frente A0 do plano da [pesquisa 13 §30.2](../13-requisitos-simulador-completo.md). Formato da §28 daquele documento.
Prioridade **P0**: é a guarda de correção de tudo que vem depois (sistemas, FBW, replay). Não muda o comportamento do
simulador; acrescenta testes e três pontos de observação pequenos no núcleo.

**Situação (2026-10-14): implementada.** Resultados medidos:
- **Casos NASA 1–3** (`NasaEomCheckCaseTests`, 240 Hz): 301 amostras × 17 variáveis por caso, **0 fora** do envelope ±
  piso nos três; o maior excesso sobre o envelope é 0,065 piso (guinada do caso 3 aos 29,5 s). Caso 1: |ω| inercial
  < 1e-12 rad/s; caso 2: deriva de ½ωᵀIω 3,2e-14 e de |H| 1,6e-14 em 30 s; caso 3: energia de rotação cai a cada passo
  (1,1e-8 da inicial aos 30 s). A convenção das derivadas de amortecimento foi conferida no `brick_aero.dml` (Mod C:
  b para L e N, c̄ para M, V verdadeira com `minValue` 0,5 ft/s); as forças publicadas do caso 3 são nulas.
- **Energia** (`EnergyAuditTests`): tijolo, rotação 1,1e-13 de E_r(0) e translação 5,6e-12 da energia cinética (o
  critério único 1e-9·max(|W|, E_r(0)) foi separado por balanço: m·U ≈ 1,4e8 J carrega ~3e-8 J de arredondamento);
  737 planando 120 s com os motores cortados, |ΔE − W| = 8,3e-12 de |W| (956 MJ); corrida no solo de 100 kt com meio
  freio, 2,7e-11 de |W| (75 MJ).
- **Convergência** (`StepConvergenceTests`): toque (7,6 ft/s): carga do trem principal +0,06 %, n_z −0,07 %, curso
  +0,02 %; frenagem máxima de 130 kt: distância −0,04 %, tempo −0,02 %, temperatura +0,02 %; corrida até VR:
  −0,002 %. Ordem observada p ≈ 1,0–1,3: primeira ordem, como previsto (forças do trem mantidas no passo e a latência
  de um passo dos scripts), com erros absolutos < 0,1 % a 240 Hz.
- **Repetição** (`DeterminismTests`): voo de 3 min (turbulência moderada → severa, nuvens, transição de clima, corte e
  reacendimento de motor, asa flexível) bit a bit em duas execuções; dois aviões intercalados = um sozinho; chão
  determinístico (`GlobalWorld.DeterministicPhysics`). O reset é um avião novo bit a bit desde a
  [FECHA](FECHA-defeitos-das-frentes-concluidas.md) item 1.6 (2026-10-16; era 0,003 m em 60 s): `FlightComponent.Reset`
  em todo componente, `FlightDynamicsModel.Reset` antes do grafo e dos scripts; `ReplacingTheAircraftReproducesAFreshFlight`
  exige igualdade total no 737 e `ReplacingTheA320ReproducesAFreshFlight` no A320.
- **Correções do §2.3 e da pesquisa 08 §10:** `Wgs84.J2` do TR8350.2; altitude MSL pelo geoide na física.
- **Desvios:** o teste de repetição usa 3 min (não 5) e hash FNV-1a + splitmix64 (o XxHash64 exigiria um pacote);
  o caso 1 parte da taxa inercial exatamente nula com o ω_E do WingSim (a planilha usa 7,2921130e-5 rad/s).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Casos 1, 2 e 3 do NASA TM-2015-218675 entram como testes do kernel (`WingSim.Physics`), com forças do próprio teste; o caso 6 (esfera com arrasto) fica como extensão P1 | Os casos 1–3 isolam exatamente o que o `RigidBodyIntegrator` faz (gravidade J2, Terra girando, Euler); o 6 já testa o acoplamento com a atmosfera |
| 2 | A referência é o **envelope** das simulações publicadas (mínimo/máximo por amostra), alargado por um piso absoluto, e não uma simulação escolhida | As seis ferramentas da NESC não coincidem entre si no tijolo que tomba (eixo intermediário, sensível); o envelope é a incerteza da própria referência |
| 3 | Só o envelope reduzido (CSV pequeno) é versionado; os ZIPs originais são baixados por uma ferramenta offline | Testes rodam sem rede; os dados são obra do governo dos EUA |
| 4 | A auditoria de energia usa a potência das cargas **nos quatro estágios do RK4**, com os pesos do método, através de um observador opcional no integrador | Só assim o balanço discreto é exato a O(Δt⁴) e a tolerância pode ser 1e-6, não 0,1 % |
| 5 | A convergência compara 240/480/960 Hz contra 960 Hz e estima a ordem observada | Uma ordem < 1 denuncia um acoplamento de primeira ordem escondido (forças mantidas no passo, derivadas por diferença) |
| 6 | A repetição bit a bit vale para o mesmo binário na mesma plataforma; entre x64 e ARM64 não é garantida | `Math.Sin/Exp/Pow` vêm da biblioteca C de cada plataforma |

Incertezas:
- a constante J2 do WingSim (`Wgs84.cs:47`, 1,08262668e-3) não é a do WGS-84 da NIMA TR8350.2
  (1,08262982131e-3, a mesma do arquivo `brick.xml` da NASA). A diferença muda a gravidade em ~5e-8 m/s², sem
  efeito mensurável nos casos, mas a constante deve ser corrigida (§2.3);
- a convenção das derivadas de amortecimento do caso 3 (qual comprimento de referência e qual velocidade adimensionaliza
  p, q, r) precisa ser confirmada no modelo DAVE-ML `Atmospheric_models.zip` antes de implementar (§2.4).

## 1. O que existe

- Kernel: `src/WingSim.Physics/RigidBody/RigidBodyIntegrator.cs:35-51` (RK4 com as quatro avaliações) e `:59-79`
  (equações: `F/m + g − 2Ω×v − Ω×(Ω×r)`, Euler `Iω̇ = M − ω×(Iω + h)`, atitude relativa ao ECEF pela taxa relativa à
  Terra; o quaternion é combinado linearmente e normalizado em `:49`).
- Estado: `RigidBodyState.cs` — `FromGeodetic` (`:64`) recebe a taxa angular **relativa à Terra** e soma a rotação da
  Terra, guardando a taxa inercial; `AngularVelocityRelativeToEarthBody` (`:29`).
- Gravidade: `src/WingSim.Core/Geodesy/Wgs84.cs:115` `GravitationEcef` (J2, sem centrífuga), `RotationRate` `:50`.
- Testes atuais do kernel: `tests/WingSim.Tests/RigidBodyTests.cs` — queda livre de 1 s e rolamento a taxa constante,
  sem referência externa.
- O passo do jogo: `Simulation/AircraftEntity.Step` (`AircraftEntity.cs:66-75`): scripts → `BeginStep` → RK4 com o
  `FlightDynamicsModel` como `IForceModel` → `EndStep`. O harness de testes fixa o passo em `SimHarness.Dt = 1/240`
  (`tests/WingSim.Tests/SimHarness.cs:15`, usado em 19 arquivos).
- Fontes de não determinismo conhecidas no código (levantadas para §5):
  - `Simulation/Weather/WeatherDirector.cs:118,142` usa `DateTime.UtcNow` para o tempo real das buscas de METAR;
  - `World/GlobalWorld.cs:49-81` responde com o tile mais fino **residente**, e a residência depende do tempo de
    carregamento em segundo plano. A altura do chão vista pela física depende, portanto, do relógio de parede;
  - `Parallel.For` em `PropellerPerformance.cs:57` e `CloudLayers.cs:499` (construção de tabelas, linha a linha
    independente: determinístico por construção, mas precisa ficar coberto pelo teste).

## 2. Casos de verificação da NASA (TM-2015-218675)

### 2.1 Fonte e licença

- Murri, Jackson, Shelton, *Check-Cases for Verification of 6-Degree-of-Freedom Flight Vehicle Simulations*,
  NASA/TM-2015-218675, Vol. I e II (NESC-RP-12-00770), jan. 2015.
- Dados: https://nescacademy.nasa.gov/flightsim/2015 — `Datasets/Atmos_01_DroppedSphere.zip`,
  `Atmos_02_TumblingBrickNoDamping.zip`, `Atmos_03_TumblingBrickDamping.zip`; modelos em DAVE-ML
  (`Models/Atmospheric_models.zip`); condições iniciais em `Scenarios/Initial_Conditions.xlsx`.
- Licença: obra do governo dos EUA (17 U.S.C. §105), domínio público nos EUA. O site não impõe termos. Pode ser
  redistribuída com atribuição no `CREDITS.md`.
- O JSBSim traz o caso 2 como roteiro (`references/jsbsim/check_cases/NASA_EOM_2015/scripts/Atmos_02.xml` e
  `aircraft/brick/brick.xml`), útil para confirmar constantes e unidades, não como dado.

### 2.2 Os três casos e o que cada um verifica no WingSim

Todos: WGS-84 girando, gravidade J2, US-1976 sem vento, 30 s, partida a 30 000 ft MSL em lat 0°, lon 0°, velocidade
NED nula, atitude nula com corpo X = norte, Y = leste, Z = baixo.

| Caso | Corpo | Taxas iniciais (°/s, rolamento/arfagem/guinada) | Verifica no WingSim |
|---|---|---|---|
| 1 Esfera sem arrasto | esfera, todos os coeficientes nulos | −0,004178073 / 0 / 0 | gravidade J2 + centrífuga + Coriolis (`Evaluate`, `:64-69`), conversões geodésicas, e o sinal de `FromGeodetic`: a taxa dada é relativa ao referencial local, e −0,004178073 °/s é exatamente −Ω_E em torno do norte no equador, de modo que **a taxa inercial resultante tem de ser zero** |
| 2 Tijolo tombando sem amortecimento | tijolo: m = 0,155404754 slug (2,26796 kg); Ixx/Iyy/Izz = 0,001894220 / 0,006211019 / 0,007194665 slug·ft² | 9,995821927 / 20 / 30 (= 10/20/30 inerciais) | Euler livre de torque, atitude no ECEF girante, normalização do quaternion; eixo intermediário (Iyy) torna o movimento sensível |
| 3 Tijolo com amortecimento | idem; S = 0,22222 ft², b = 0,33333 ft, c̄ = 0,66667 ft; Clp = Cmq = Cnr = −1, demais nulos | iguais ao caso 2 | acoplamento das cargas com a atmosfera (ρ do US-1976 ao longo da queda) e com a velocidade, que nasce de zero |

As taxas iniciais vêm da errata da NASA ("rates relative to the local frame"). Com velocidade nula, o referencial local
não gira em relação à Terra, então elas entram como `angularVelocityBody` de `RigidBodyState.FromGeodetic`, que já
espera a taxa relativa à Terra.

### 2.3 Constantes

| Constante | NASA (`brick.xml`) | WingSim | Efeito em 30 s |
|---|---|---|---|
| a | 20 925 646,9951 ft = 6 378 137,0 m | 6 378 137,0 | — |
| b | 20 855 487,2627 ft = 6 356 752,314 m | idem (de f) | — |
| ω_E | 7,29211302386770e-5 rad/s (como no arquivo; conferir na planilha) | 7,292115e-5 | δa ≈ 2Ω·δΩ·r ≈ 2e-8 m/s² → ~1e-5 m |
| J2 | 1,08262982e-3 | 1,08262668e-3 | δg ≈ 1,5·δJ2·g ≈ 5e-8 m/s² → ~2e-5 m |
| GM | 1,4076443e16 ft³/s² = 3,986004418e14 m³/s² | 3,986004418e14 | — |

Os efeitos ficam três ordens abaixo do piso de tolerância (§2.5). Mesmo assim, a frente corrige `Wgs84.J2` para o valor
da NIMA TR8350.2 (1,08262982131e-3) e cita a fonte no comentário. O teste registra a diferença de constantes no
relatório, para que uma divergência futura não seja confundida com erro de integração.

### 2.4 Modelo de forças dos testes

Os casos usam um `IForceModel` próprio do teste, sem o FDM:
- casos 1 e 2: carga nula;
- caso 3: `DampingOnlyForceModel` com
  - L = q̄·S·b·Clp·p̂, M = q̄·S·c̄·Cmq·q̂, N = q̄·S·b·Cnr·r̂;
  - p̂ = p·b/(2V), q̂ = q·c̄/(2V), r̂ = r·b/(2V);
  - logo L = ¼·ρ·V·S·b²·Clp·p, regular quando V → 0;
  - ρ de `StandardAtmosphere` na altitude geométrica; V = |v_ECEF| (sem vento);
  - p, q, r = `AngularVelocityRelativeToEarthBody` (a NASA usa a taxa relativa à massa de ar).
- A convenção (b para L e N, c̄ para M; V verdadeira) é a usual dos modelos DAVE-ML da NESC. **Conferir** no arquivo
  do tijolo antes de fechar a implementação.

### 2.5 O que se compara e com que tolerância

Variáveis (nomes da especificação de saída da NESC, `flightsim/2015/output_specs`), convertidas para SI no gerador do
envelope:
- `gePosition_ft_X/Y/Z` (ECEF);
- `altitudeMsl_ft`, `latitude_deg`, `longitude_deg`;
- `feVelocity_ft_s_X/Y/Z` (velocidade relativa à Terra);
- `eulerAngle_deg_Yaw/Pitch/Roll`;
- `bodyAngularRateWrtEi_deg_s_Roll/Pitch/Yaw` (taxa inercial);
- `localGravity_ft_s2`;
- no caso 3, também `airDensity_slug_ft3` (confere a atmosfera).

Tolerância por amostra: **dentro de [mín − piso, máx + piso]** das simulações publicadas.

| Grandeza | Piso |
|---|---|
| Posição ECEF, altitude | 0,03 m |
| Latitude, longitude | 1e-7° |
| Velocidade | 1e-3 m/s |
| Ângulos de Euler | 0,01° |
| Taxas | 1e-3 °/s |
| Gravidade local | 1e-5 m/s² |
| Densidade | 1e-5 relativo |

Invariantes próprios, sem referência externa:
- caso 1: taxa inercial ≡ 0 durante os 30 s (|ω| < 1e-12 rad/s);
- caso 2: energia cinética de rotação ½ωᵀIω e |H| = |Iω| conservadas a 1e-9 relativo; o desvio do RK4 a 240 Hz
  com taxas de 10–30 °/s é ~ (ω·Δt)⁴ ≈ 2e-11 por passo;
- caso 3: a energia de rotação cai monotonamente.

A saída de 240 Hz é comparada nos instantes das amostras da referência. Múltiplos de 0,1 s caem exatamente em passos
(24 passos); outros instantes usam interpolação de Hermite com a derivada do próprio estado.

### 2.6 Dados versionados e ferramenta

- `tools/validation/nasa_eom/make_envelope.py`: baixa os três ZIPs para `data/cache/validation/nasa_eom/`, lê os CSV de
  cada simulação participante, reamostra em 10 Hz, converte para SI e escreve o envelope `t, var_min, var_max,
  var_median`. Roda uma vez, offline em relação aos testes.
- `tests/WingSim.Tests/Data/NasaEom2015/Atmos_0{1,2,3}_envelope.csv` (~300 linhas × ~20 variáveis × 3 colunas, < 100 kB
  cada) + `README.md` com a fonte, a data do download, as simulações incluídas e a licença.
- Entrada no `CREDITS.md` da raiz.

## 3. Auditoria de energia

### 3.1 Equações

No ECEF girante, sem forças externas, a integral de Jacobi conserva:

  E_t = ½·m·|v_e|² + m·Φ(r),  Φ = U(r) − ½·|Ω×r|²,

com U o potencial gravitacional, tal que g = −∇U:

  U = −μ/r + μ·J2·a²·(3z² − r²)/(2r⁵),

que é exatamente o potencial cujo gradiente dá `GravitationEcef` (`Wgs84.cs:115-125`). O termo de Coriolis não
realiza trabalho (v·(Ω×v) = 0). Logo dE_t/dt = F_ecef·v_e.

Rotação: E_r = ½·ωᵀ·I·ω com ω inercial no corpo. Pela equação de Euler do kernel,
dE_r/dt = ω·M − ω·(ω×(Iω + h)) = ω·M, porque ω·(ω×x) = 0. Isso vale com o momento angular interno h (fans
girando), mesmo variável.

Balanço: E(t₁) − E(t₀) = W = ∫(F·v + M·ω) dt.

No discreto, W é somado com os pesos do RK4: W_passo = Δt·Σₖ bₖ·(Fₖ·vₖ + Mₖ·ωₖ), com b = (1, 2, 2, 1)/6 e (Fₖ, Mₖ) as
cargas avaliadas no estado do estágio k. Exige massa e inércia constantes no intervalo. Por isso o teste de avião
corta o combustível dos motores: sem queima, `MassModel` não muda.

### 3.2 Pontos de observação no código (pequenos, sem custo quando nulos)

- `Core/Geodesy/Wgs84.GravitationalPotential(Vec3d ecef)` — novo, público, documentado, com teste de consistência:
  −∇U por diferenças centrais = `GravitationEcef` a 1e-9.
- `Physics/RigidBody/IIntegrationObserver` — novo:
  `void OnStage(int stage, double weight, in RigidBodyState state, in Wrench loads)`.
  Recebe o estado e as cargas de cada estágio, com o peso do RK4.
- `RigidBodyIntegrator.Step(..., IIntegrationObserver? observer = null)` chama o observador nos quatro estágios.
- `AircraftEntity.IntegrationObserver { get; set; }` repassa ao integrador.
- Sem alocação; um `if` por estágio quando nulo.

### 3.3 Testes

`tests/WingSim.Tests/EnergyAuditTests.cs`:
1. `TumblingBrickEnergyBalanceIsExact`: caso 3 da NASA. |ΔE − W| ≤ 1e-9·max(|W|, E_r(0)).
2. `GlideWithEnginesCutLosesExactlyTheWorkOfTheAirLoads`:
   - 737 MAX 8 (até o A320 ter pacote; depois os dois) a FL100, 250 KCAS, trimado, ar calmo;
   - `controls.engine.N.fuel_control = 0` nos dois motores (moinho de vento: arrasto, massa constante);
   - 120 s de mãos livres (o fugoide aparece, e é bom: troca energia potencial e cinética);
   - |ΔE − W| ≤ 1e-6·|W|;
   - a parcela das cargas aerodinâmicas e dos motores é registrada por componente (só para diagnóstico).
3. `GroundRollEnergyBalanceHoldsWithHeldGearForces`:
   - corrida no solo a 100 kt com motores cortados e freio parcial;
   - verifica que as forças do trem, mantidas nos quatro estágios (`LandingGearComponent.cs:137-143`), entram no
     balanço como qualquer outra;
   - tolerância 1e-6·|W|.

A meta "±0,1 %" da pesquisa 13 §22 vira 1e-6. O balanço é exato por construção; um desvio maior revela carga aplicada
fora do `IForceModel`, massa mudando no meio do passo ou estado alterado num estágio que não é o primeiro (proibido
por `FlightComponent.AddLoads`, `FlightComponent.cs` "Must not mutate state unless isFirstStage").

## 4. Convergência do passo (240 × 480 × 960 Hz)

### 4.1 O que muda para permitir o teste

- `SimHarness` ganha um construtor com `stepHz` (padrão 240) e a propriedade de instância `StepSeconds`. O `const Dt`
  continua, como 1/240, para os 19 arquivos que o usam.
- `LandingGearComponent.Substeps` (= 4, `LandingGearComponent.cs:147`) continua fixo por passo. A 960 Hz o subpasso
  interno vira 1/3840 s, o que é correto: o teste mede a convergência do conjunto.

### 4.2 Cenários e métricas

`tests/WingSim.Tests/FlightValidation/StepConvergenceTests.cs`, ar calmo, pista seca, `FlatAirportWorld`:

| Teste | Cenário | Métricas |
|---|---|---|
| `TouchdownLoadsConvergeWithTheStep` | aproximação estabilizada flaps 30 a 140 KCAS; na altura de 15 ft o harness fixa a coluna e a manete em marcha lenta; toque a ~6 ft/s | pico de carga por perna principal (`gear.main.L/R.load_n`), pico de n_z no CG, curso máximo do amortecedor, instante do primeiro WOW, pico de q após o toque |
| `MaxBrakingStopConvergesWithTheStep` | no solo a 130 kt, motores em marcha lenta, freio máximo com anti-skid, spoilers de solo | distância até 5 kt, tempo de parada, pico de temperatura do freio, número de ciclos do anti-skid |
| `TakeoffRollConvergesWithTheStep` (barato, completa o quadro) | decolagem TOGA até VR | distância até VR, tempo |

Critérios (referência = 960 Hz):
- |x₂₄₀ − x₉₆₀| ≤ 1 % de |x₉₆₀|, como pede a pesquisa 13 §22;
- |x₄₈₀ − x₉₆₀| ≤ 0,5 %;
- ordem observada p = log₂(|x₂₄₀ − x₄₈₀| / |x₄₈₀ − x₉₆₀|) registrada. Se p < 0,8, o teste não falha, mas o
  relatório aponta. Fontes prováveis de primeira ordem:
  - forças do trem mantidas no passo;
  - a derivada `_prevNormalVelocity` (`LandingGearComponent.cs:379`);
  - a latência de um passo entre scripts e FDM (scripts veem as saídas do passo anterior);
- o número de ciclos do anti-skid não precisa convergir (é um ciclo-limite discreto); a distância precisa.

Custo: ~60 s simulados × (240 + 480 + 960) passos/s ≈ 1,0 × 10⁵ passos do FDM do 737, ≈ 5–10 s de teste. Roda no conjunto
normal, com `MaxCpuCount=2`.

## 5. Repetição bit a bit

### 5.1 Requisito

O mesmo cenário, com as mesmas entradas, produz o mesmo estado, bit a bit, no mesmo binário e na mesma plataforma.
É a base do replay (A7) e da depuração de panes.

### 5.2 Testes

`tests/WingSim.Tests/DeterminismTests.cs`:
1. `SameFlightTwiceIsBitIdentical`:
   - 5 min simulados: partida a frio dos motores pulada, decolagem, subida, curva, corte de um motor aos 3 min,
     reacendimento;
   - turbulência moderada (Dryden + nuvens: `CounterRng` com semente) e uma transição de clima pelo
     `WeatherDirector` a tempo de simulação;
   - asa flexível ligada; entradas roteirizadas por tempo de simulação;
   - compara a cada 240 passos um hash (XxHash64) de `VariableBus.Values` + `RigidBodyState`, e no fim os valores
     com `BitConverter.DoubleToInt64Bits`.
2. `InterleavedAircraftDoNotShareState`: duas entidades com o mesmo cenário, passos alternados, contra uma sozinha.
   Pega estado estático mutável em scripts, componentes e caches.
3. `ReplacingTheAircraftReproducesAFreshFlight`: depois de um voo, `PlaceOnGround`/`Repair` e o mesmo cenário dão o
   mesmo traço que uma entidade nova.
   - Exceção documentada: temperaturas de freio e de motor, que são estado físico legítimo.
   - Se a regra de produto for "reset = avião novo", o teste exige igualdade total e a colocação zera esses estados.
4. `GroundQueriesDoNotDependOnTileResidency` (`World`): a física deve consultar uma superfície determinística.
   Proposta:
   - `GlobalWorld` ganha o modo `DeterministicPhysics`: a física usa sempre o nível de tile fixo carregado de forma
     síncrona em volta do avião (o nível máximo dentro de 3 km; mesmo tile = mesma resposta);
   - o render continua livre para usar o mais fino residente;
   - o teste carrega o mesmo ponto com e sem um tile fino residente e exige a mesma `GroundSample`.

### 5.3 Fontes de variação a eliminar ou registrar

| Fonte | Tratamento |
|---|---|
| `DateTime.UtcNow` no `WeatherDirector` (buscas reais) | o replay grava os snapshots aplicados (`WeatherSnapshot.Version`, já previsto em `WeatherSnapshot.cs` "Replay") e desliga as buscas |
| Residência de tiles (`GlobalWorld`) | modo determinístico (§5.2, teste 4) |
| Entrada por quadro (`FlightInput.Update` escreve no barramento entre passos) | o gravador da A7 grava as escritas em `controls.*` com o índice do passo |
| `Parallel.For` em tabelas de carga | coberto pelo teste 1, que compara dois carregamentos |
| Plataforma (x64 × ARM64), versão do .NET | o arquivo de replay grava RID, versão do runtime e hash do binário; reprodução em outra plataforma é "aproximada" e avisada |
| Contração FMA pelo JIT | o RyuJIT não contrai `a*b + c` em FMA sem `Math.FusedMultiplyAdd` explícito; confirmar com um teste ARM64 no CI quando houver runner |

## 6. Entradas e saídas, referenciais, dependências, validade

- **Barramento:** nada novo. Os testes leem `gear.*`, `motion.*`, `airdata.*`.
- **Referenciais:** ECEF girante (estado), corpo FRD (cargas), NED (Euler), como em `CLAUDE.md`.
- **Dependências:**
  - `Core` ganha o potencial;
  - `Physics` ganha a interface do observador;
  - `Simulation` repassa;
  - `World` ganha o modo determinístico;
  - nenhuma aresta nova no grafo de projetos.
- **Resolução/frequência:** 240 Hz no jogo; os testes também exercitam 480 e 960.
- **Limites de validade:** os casos NASA cobrem o kernel abaixo de ~10 km e por 30 s. Não validam voo longo (deriva da
  normalização do quaternion em horas): para isso, um teste de órbita do JSBSim (`check_cases/orbit`) pode entrar
  depois, com prioridade baixa.

## 7. Critérios de aceite (resumo)

| Item | Aceite |
|---|---|
| NASA 1–3 | todas as variáveis dentro do envelope ± piso em 100 % das amostras; invariantes do §2.5 |
| Energia | |ΔE − W| ≤ 1e-9 (tijolo), ≤ 1e-6 (737 planando e rolando) |
| Convergência | ≤ 1 % (240 × 960) e ≤ 0,5 % (480 × 960) em todas as métricas contínuas |
| Repetição | hashes iguais a cada segundo e estado final idêntico bit a bit |

## 8. Prioridade e custo

- P0, primeira frente depois do Vulkan.
- Esforço: ~3–4 dias, dos quais 1 de ferramenta e dados NASA.
- CPU dos testes:
  - NASA ~0,1 s;
  - energia ~3 s;
  - convergência ~8 s;
  - determinismo ~15 s (2 × 5 min + intercalado).
- Custo no jogo: zero (observador nulo).

## 9. Arquivos que mudam

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Core/Geodesy/Wgs84.cs` | `J2` da NIMA TR8350.2; `GravitationalPotential` |
| `src/WingSim.Physics/RigidBody/RigidBodyIntegrator.cs` | `IIntegrationObserver` e parâmetro opcional |
| `src/WingSim.Simulation/AircraftEntity.cs` | `IntegrationObserver` |
| `src/WingSim.World/GlobalWorld.cs` | modo de física determinístico |
| `tests/WingSim.Tests/SimHarness.cs` | `stepHz` |
| novos testes | `NasaEomCheckCaseTests.cs`, `EnergyAuditTests.cs`, `FlightValidation/StepConvergenceTests.cs`, `DeterminismTests.cs`, `GeodesyTests` (potencial) |
| dados | `tests/WingSim.Tests/Data/NasaEom2015/*`, `tools/validation/nasa_eom/make_envelope.py` |
| documentos | `docs/CODEMAP.md` (observador, potencial), `src/WingSim.Physics/README.md`, `tests/WingSim.Tests/README.md`, `CREDITS.md`, doc 10 §3.2 (✅) |
