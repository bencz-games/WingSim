# 06 — JSBSim como referência para o FDM do WingSim

> Escopo: visão transversal (arquitetura, integração, motor turbofan, FCS, massa/combustível, dados do ar,
> validação, licenciamento). Aerodinâmica, dados do 737, clima/turbulência e trem/estrutura estão em outros
> relatórios desta série e só aparecem aqui quando cruzam esses temas.
>
> Caminhos `JSB:` são relativos a `references/jsbsim/` (clone local, ignorado pelo git em `.gitignore`).
> Caminhos `WS:` são relativos à raiz do WingSim. Os números de linha valem para o snapshot atual.

---

## 0. Resumo executivo

- O JSBSim é um FDM **maduro e bem validado**, mas com arquitetura dos anos 2000: unidades imperiais,
  integração explícita **multipasso com uma única avaliação de forças por frame** (120 Hz por padrão) e
  aerodinâmica por coeficientes. O WingSim já está à frente em fundamentos numéricos (SI, `double`, RK4 em
  ECEF rotativo a 240 Hz), em fidelidade aerodinâmica (faixas → asa flexível) e no barramento (handles
  inteiros, zero alocação).
- O que vale **adotar** do JSBSim é o "entorno" de um FDM de engenharia, que o WingSim ainda não tem:
  **trim** (`FGTrim`), **resolução de atrito estático por multiplicadores de Lagrange** (`FGAccelerations`),
  **biblioteca de blocos de controle** (`FGFilter`/`FGActuator`/`FGSensor`/`FGPID`/`FGKinemat`),
  **máquina de estados do motor** (partida, windmill, corte, starvation), **sistema de combustível com
  tanques** (inutilizável, dreno, temperatura, starvation), **dados do ar completos** (TAT, EAS, acelerações
  no posto do piloto, α̇/β̇) e uma **suíte de check cases** (NASA TM-2015-218675).
- Encontrei problemas concretos no WingSim, independentes do JSBSim:
  1. o turbofan calcula o Mach com a velocidade **em relação ao solo**, não em relação ao ar
     (`WS:src/WingSim.Aircraft/Propulsion/TurbofanComponent.cs:141`);
  2. o combustível pode acabar sem efeito nenhum, porque o retorno de `MassModel.Burn` é ignorado
     (`WS:src/WingSim.Aircraft/FlightModel/AircraftFlightModel.cs:153`);
  3. `MassModel.Rebuild` aloca (List + LINQ) no caminho quente (`WS:.../MassModel.cs:116-137`);
  4. o atrito regularizado com `tanh` faz o avião "escorregar" lentamente mesmo com freio de
     estacionamento (`WS:.../Gear/LandingGearComponent.cs:193-195`, `ContactPointsComponent.cs:94`);
  5. não há rotina de trim: `PlaceInAir` usa θ = α e N1 manual (`WS:src/WingSim.Simulation/AircraftEntity.cs:94-104`).
- **Licença:** o código do JSBSim é LGPL 2.1, e o XML do 737 declara **GPL**. Política recomendada:
  *clean-room*. Lemos e citamos, mas não copiamos nem traduzimos código ou tabelas. Os algoritmos são
  reimplementados a partir da literatura primária. Os dados do JSBSim servem só como **comparação de
  sanidade**, nunca como fonte de valores do pacote (seção 6).

---

## 1. Arquitetura do JSBSim mapeada contra o WingSim

### 1.1 Executivo (`FGFDMExec`) e ordem dos modelos

O `FGFDMExec` mantém um vetor de `FGModel`. A ordem do `enum eModels` é a ordem de execução
(`JSB:src/FGFDMExec.h:216-241`):

```
Propagate → Input → Inertial → Atmosphere → Winds → Systems(FCS) → MassBalance → Auxiliary →
Propulsion → Aerodynamics → GroundReactions → ExternalReactions → BuoyantForces → Aircraft →
Accelerations → Output
```

- `FGFDMExec::Run` (`JSB:src/FGFDMExec.cpp:406-428`) executa, nessa ordem, `LoadInputs(i)` e depois
  `Models[i]->Run(holding)`.
- `LoadInputs` (`JSB:src/FGFDMExec.cpp:434-597`) copia explicitamente as saídas de um modelo para a
  struct `in` do seguinte. Por exemplo, `Propagate->in.vUVWidot = Accelerations->GetUVWidot()` (`:437-440`).
  É uma "fiação" em C++, separada da property tree.
- **Consequência importante:** `Propagate` roda **primeiro**, com as derivadas calculadas por
  `Accelerations` no **fim do frame anterior**. O estado avança com as forças avaliadas no estado
  anterior: é um método explícito, com **uma avaliação de forças por passo**.
- Os requisitos de ordem estão documentados no próprio enum (`JSB:src/FGFDMExec.h:219-224`):
  - o FCS roda antes de MassBalance, porque pode mover massas pontuais;
  - MassBalance roda antes de qualquer modelo de força, porque os momentos usam o CG atualizado.
- O passo padrão é `dT = 1/120 s` (`JSB:src/FGFDMExec.cpp:101`).
- Cada modelo pode rodar em **taxa reduzida**. `FGModel::Run` usa `rate`/`exe_ctr` e executa 1 a cada N
  frames (`JSB:src/models/FGModel.cpp:101-111`). Quem integra recebe `dT*rate`, por exemplo
  `Propulsion->in.TotalDeltaT` (`JSB:src/FGFDMExec.cpp:508`).

**Mapeamento no WingSim.** `AircraftEntity.Step` (`WS:src/WingSim.Simulation/AircraftEntity.cs:48-57`):

```
Instance.Simulate(dt)            // scripts  ≈ Systems/FCS (lêem saídas do passo anterior, como no JSBSim)
FlightModel.BeginStep(...)       // ≈ Inertial + Atmosphere + Winds + MassBalance + PreStep (motores, atuadores)
RigidBodyIntegrator.Step(...)    // ≈ Aerodynamics + Propulsion + GroundReactions + Aircraft + Accelerations + Propagate,
                                 //   com 4 avaliações (RK4)
FlightModel.EndStep(...)         // ≈ consumo de combustível + PostStep + Auxiliary (dados do ar) + Output
```

| JSBSim | WingSim | Observação |
|---|---|---|
| `FGFDMExec` + `eModels` | `AircraftEntity.Step` + `AircraftFlightModel` | WS tem ordem fixa e implícita no código. JSB documenta a ordem como contrato. |
| `FGModel` (Aerodynamics, Propulsion, GroundReactions…) | `FlightComponent` (`aero.surface`, `propulsion.turbofan`, `gear.strut`…) | JSB tem **um modelo por domínio**, com N elementos dentro. WS tem **N componentes polimórficos**, criados pelo `ComponentRegistry`. O desenho do WS é mais extensível. |
| `in`/`LoadInputs` (fiação C++) | `StepContext`/`LoadContext` (`WS:.../FlightComponent.cs:10-57`) | Equivalentes. O WS passa o contexto por `ref struct`, sem cópias. |
| Property tree (`SGPropertyNode`, `FGPropertyManager::Tie`) | `VariableBus` (`WS:src/WingSim.Sdk/Variables/VariableBus.cs`) | Ver 1.2. |
| `FGFCS` (canais XML) | `AircraftScript` C# (`WS:data/aircraft/b737-max8/scripts/FlightControls.cs`) | Ver seção 3. |
| `FGModel::rate` / `execrate` de canal | — | WS roda tudo a 240 Hz. Ver P2. |
| `FGTrim`, `FGInitialCondition`, `FGLinearization` | — (só `SimHarness` com AP simples) | Lacuna principal: P0. |

### 1.2 Property tree × VariableBus

O JSBSim usa a property tree do SimGear:

- nós hierárquicos com nome em string (`velocities/vc-kts`);
- valores "amarrados" (*tied*) a ponteiros ou a pares getter/setter de objetos
  (`JSB:src/input_output/FGPropertyManager.h:215-300`);
- nas entradas de componentes, um prefixo `-` inverte o sinal (`JSB:src/math/FGPropertyValue.cpp:49-51, 91`);
- funções declarativas `<function>` com tabelas 1D/2D/3D (`FGFunction`, `FGTable`), usadas em
  aerodinâmica, motores e sistemas.

O `VariableBus` do WingSim faz uma troca deliberada:

- **Mais rápido e determinístico.** O nome vira handle na carga, e o valor fica num array SoA de `double`
  (`VariableBus.cs:81-87`). Não há getter virtual, alocação nem busca em dicionário.
- **Menos expressivo.**
  - Não há valores *derivados sob demanda*. O JSBSim expõe centenas de propriedades calculadas só
    quando lidas. No WS, tudo precisa ser publicado explicitamente.
  - A unidade é só um rótulo (`Register`, `:38-60`), sem conversão automática.
  - O "dono" é registrado, mas **não é verificado na escrita**: qualquer script escreve qualquer variável.
    A documentação promete o contrário (`WS:docs/AIRCRAFT_PACKAGES.md:39-40`).
  - Não há funções/tabelas declarativas para usar em JSON.

Recomendações (detalhes na seção 7):

1. Em builds Debug, gravar o dono de cada handle e acusar escrita por não-dono. O custo é zero em Release.
2. Criar uma pequena linguagem de **tabelas e expressões compiladas**: `Table1D/2D/3D` com interpolação
   linear e *clamp* nas bordas, como `FGTable`. Pacotes poderiam declarar, por exemplo,
   `"thrustTable": {"rows": "airdata.mach", "cols": "airdata.altitude_msl_m", ...}` sem escrever C#.
3. Manter **sem** os getters virtuais (*tied*). O modelo "publica no PostStep" é melhor para
   determinismo e para snapshots de render.

### 1.3 Integração das equações de movimento (`FGPropagate`)

O estado é integrado no referencial **inercial (ECI)** (`JSB:src/models/FGPropagate.cpp:226-229`):

| Estado | Integrador padrão | Linha |
|---|---|---|
| Atitude (quatérnion ECI→corpo) `qAttitudeECI` | **Euler retangular** (`eRectEuler`) + normalização | `:93`, `:226`, `:474` |
| Velocidade angular inercial `vPQRi` | **Euler retangular** | `:91`, `:227` |
| Posição inercial `vInertialPosition` | **Adams-Bashforth 3** | `:94`, `:228` |
| Velocidade inercial `vInertialVelocity` | **Adams-Bashforth 2** | `:92`, `:229` |

- **Opções disponíveis** (`JSB:src/models/FGPropagate.h:156-157`): `eNone`, `eRectEuler`, `eTrapezoidal`,
  `eAdamsBashforth2..5`, `eBuss1`, `eBuss2` e `eLocalLinearization`. Os coeficientes AB estão em
  `JSB:src/models/FGPropagate.cpp:338-394`.
- **Esquemas só para o quatérnion:**
  - **Buss 1ª ordem**, a exponencial exata para ω constante, `q·exp(½dtω)` (`:395-402`);
  - **Buss 2ª ordem aumentado** (`:404-413`);
  - **Linearização local de Barker** (`:415-466`).
- **Seleção em runtime:** pelas propriedades `simulation/integrator/{rate,position}/{rotational,translational}`
  (`:913-916`). Os scripts de órbita usam AB2/AB3, por exemplo `JSB:scripts/ball_orbit.xml:19-22`.
- **Histórico:** os integradores multipasso guardam as derivadas em `deque`s de 5 posições (`:96-99`).
  Após reset ou IC, `InitializeDerivatives` preenche o histórico com a derivada atual (`:188-194`), o que
  rebaixa o método a Euler nos primeiros passos.
- **Kernel físico** (Stevens & Lewis 2ª ed., eqs. 1.5-13/16):
  - rotação: `vPQRidot = J⁻¹(M − ωᵢ×Jωᵢ)` (`JSB:src/models/FGAccelerations.cpp:161`);
  - translação: `vUVWdot` com Coriolis e centrípeta (`:190-193`) e gravidade (`:202-203`).
  - O torque gravitacional é opcional (`:140-148`) e irrelevante para aeronaves.
- **Hold-down** ("preso ao solo", para partida de motores e testes): zera as acelerações no corpo
  (`FGAccelerations.cpp:154-159, 195-200`, `FGPropagate::SetHoldDown` em `FGPropagate.cpp:285-296`).

**Comparação com o WingSim** (`WS:src/WingSim.Physics/RigidBody/RigidBodyIntegrator.cs:28-75`):

O WingSim usa RK4 clássico **em ECEF rotativo**, com Coriolis, centrípeta e J2 (`:60-65`), Euler com momento
angular interno dos rotores (`:67-70`) e atitude relativa à Terra (`:73-74`). O quatérnion é normalizado
em cada estágio (`:52`).

| Critério | JSBSim | WingSim |
|---|---|---|
| Ordem | 1 (atitude/ω), 2 (v), 3 (r) | 4 em todos os estados |
| Avaliações de força/passo | 1 | 4 |
| Taxa típica | 120 Hz → 120 avaliações/s | 240 Hz → 960 avaliações/s |
| Autoinicialização | Não (histórico AB; reset rebaixa a ordem) | Sim (passo único, teleporte trivial) |
| Acoplamento entre estados | Fraco: cada estado com seu integrador, avanço sequencial | Consistente (todos no mesmo estágio) |
| Efeito giroscópico de rotores | Só em hélices/rotores | Genérico (`IForceModel.InternalAngularMomentumBody`) |

O WingSim é **mais preciso e mais limpo**. O custo é avaliar as faixas aerodinâmicas e o trem 4× por passo.
O contrato "efeitos colaterais só no primeiro estágio" (`WS:.../FlightComponent.cs:78-79`) funciona, mas
é frágil: um componente novo que acumule estado em `AddLoads` quebra o RK4 em silêncio.

- **Recomendação:** um teste genérico, rodando para todos os componentes registrados, que chame `AddLoads`
  duas vezes com o mesmo estado e `isFirstStage=false` e exija resultados idênticos.
- **Opcional:** os esquemas de Buss e de Barker (literatura pública: Buss 2000, *J. Graphics Tools*;
  Barker et al. 1973) não são necessários com RK4. Só passam a interessar se um dia o RK4 der lugar a um
  método mais barato, como um *split* rápido/lento.

### 1.4 Contato com o solo: rigidez e atrito

**Força normal: mola-amortecedor explícita.**

- `FGLGear::ComputeVerticalStrutForce` (`JSB:src/models/FGLGear.cpp:624-669`) usa mola linear
  `kSpring`, amortecimento linear ou quadrático com coeficientes separados para compressão e rebote
  (`:629-645`) e saturação em `maximumForce` (`:649-652`). Também aceita uma função arbitrária
  `<strut_force>` (`:626-627`).
- **Não há tratamento implícito de rigidez.** A estabilidade depende de `dt` pequeno em relação a
  `√(m/k)`. Com Euler/AB2 a 120 Hz, molas rígidas oscilam ou divergem, e por isso os modelos do
  JSBSim usam rigidezes modestas.
- **WingSim:** a mola é politrópica (`F = F_ext·(L/(L−s))ⁿ`), com amortecimento quadrático e linear
  (`WS:.../LandingGearComponent.cs:173-178`). Isso é **fisicamente superior**, e o
  RK4 a 240 Hz tolera melhor a rigidez crescente perto do fim de curso. O *bottoming* com 5e7 N/m
  (`:177`) é o ponto mais rígido: com massa efetiva de ~30 t, ω ≈ 41 rad/s, e ω·dt ≈ 0,17, ainda bem
  dentro da região de estabilidade do RK4 (|λdt| < 2,8).

**Atrito tangencial: restrição resolvida por multiplicadores de Lagrange (o grande diferencial).**

- `FGLGear::ComputeJacobian` (`JSB:src/models/FGLGear.cpp:687-753`) registra, para cada ponto em
  contato, multiplicadores com limites `[Min, Max] = ±μ·Fn`.
  - Pneus (BOGEY) recebem dois multiplicadores, rolagem e lateral. `Max` vem do coeficiente de freio e da
    curva lateral tipo Pacejka (`:606-612`, `:728-731`).
  - Estruturas paradas recebem atrito estático; estruturas deslizando, atrito dinâmico na direção da
    velocidade (`:692-713`).
- `FGAccelerations::CalculateFrictionForces` (`JSB:src/models/FGAccelerations.cpp:232-330`) monta
  `A = J·M⁻¹·Jᵀ`, de dimensão n×n com acoplamento translação+rotação (`:247-261`).
  - O RHS pede que **a velocidade relativa ao solo seja zerada em um passo**: `vdot += v/dt`, `wdot += ω/dt`
    (`:266-273`).
  - O sistema é resolvido por **Projected Gauss-Seidel**, com até 50 iterações, tolerância 1e-5 e
    *warm start* a partir do frame anterior (`:291-308`).
  - O resultado é somado às acelerações (`:312-329`). Referência: Catto, *Iterative Dynamics with Temporal
    Coherence* (GDC 2005).
- **Efeito:** o atrito estático é exato. Avião estacionado com freio em rampa ou com vento não se move,
  e as forças nunca injetam energia na transição aderente → deslizante.

**WingSim:** usa atrito regularizado. Os pontos de contato usam `μ·Fn·tanh(v/0,2)`
(`WS:.../ContactPointsComponent.cs:94`); o pneu usa `tanh(vf/0,25)` mais o círculo de atrito
(`LandingGearComponent.cs:193-205`). Abaixo de ~0,2 m/s, isso vira um **amortecedor viscoso** de
coeficiente `μFn/0,25`, e o avião rasteja.

- **Estimativa:** freio aplicado (μ≈0,57) numa rampa de 1 %: `v ≈ 0,01·0,25/0,57 ≈ 4,4 mm/s ≈ 16 m/h`.
  Um empurrão de vento ou de motor em idle produz deriva contínua.
- **Recomendação P1:** manter a força normal como mola-amortecedor e resolver só o **atrito estático/de
  rolagem** com PGS, depois do cálculo das forças do primeiro estágio. A implementação deve ser própria, a
  partir do artigo de Catto.
  - Integração com o RK4: resolver os multiplicadores uma vez por passo, no estado inicial, e aplicá-los
    como força constante nos 4 estágios, como já fazemos com o vento.
  - Usar o modo "travado" apenas abaixo de um limiar de velocidade, por exemplo 0,05 m/s. Acima disso,
    manter o modelo de pneu atual, que é melhor que o do JSBSim para rolagem.

**Deslocamento do CG no solo.** `FGMassBalance::Run` (`JSB:src/models/FGMassBalance.cpp:208-218`)
calcula `ΔCG` a cada frame e, se houver WOW ou hold-down, chama `Propagate->NudgeBodyLocation`
(`FGPropagate.h:598`). Assim, a estrutura não "pula" quando combustível ou carga mudam o CG.

- No WingSim, o estado é a posição do CG. Mudar o CG pelo load sheet (`MassModel.SyncFromBus`) com o
  avião parado desloca instantaneamente todos os pontos de contato e gera um transiente nos amortecedores.
- **Recomendação P2:** compensar a posição do CG em `BeginStep` sempre que `Mass.Cg` mudar com WOW.

---

## 2. Motor: `FGTurbine` em detalhe e recomendações para o `TurbofanComponent`

### 2.1 Máquina de estados

`FGTurbine::Calculate` (`JSB:src/models/propulsion/FGTurbine.cpp:109-171`) escolhe uma **fase** e chama a
função correspondente.

| Fase | Entrada | Dinâmica | Linhas |
|---|---|---|---|
| `tpOff` | `Cutoff` sem starter | N1→q̄/10, N2→q̄/15 (**windmill**, rampa com `N/spindown`). FF→0. EGT→TAT. | `:175-196` |
| `tpSpinUp` | `Starter && Cutoff` | N2→`IgnitionN2` (25,18 %) e N1→`IgnitionN1` (5,21 %), com as taxas `n2spinup` e `n1spinup` | `:276-290` |
| `tpStart` | `(Starter ∨ q̄>30 psf) ∧ ¬Cutoff ∧ N2>15 %` | N2/N1→idle com `n2startrate`/`n1startrate`. FF = `IdleFF·N2/IdleN2`. EGT sobe. Partida abortada se q̄<30 sem starter. | `:146-147`, `:293-318` |
| `tpRun` | fim da partida | Ver 2.2 | `:199-273` |
| `tpStall` | flag `Stalled` | EGT = TAT+903. N cai. Sai com manete <1 %. | `:322-334` |
| `tpSeize` | flag `Seized` | N2=0. N1 windmill reduzido. | `:337-347` |
| `tpTrim` | `dt == 0` (trim) | Empuxo de regime **sem lag** | `:350-375` |

O starvation força `tpOff` (`:153`). O default de partida está em `:75-76`. A documentação do procedimento
(starter → 15 % N2 → cutoff off; partida em voo por windmill) está em `JSB:src/models/propulsion/FGTurbine.h:60-83`.

### 2.2 Regime (`Run`)

- **Rotação:** N2 e N1 são perseguidos **independentemente** com a função `Seek`, que é um **limitador de
  taxa** (dN/dt constante), não um atraso de primeira ordem (`:403-413`).
  - Alvo: `Idle + throttle·(Max−Idle)` (`:213-216`).
  - Taxas: funções opcionais `N1SpoolUp/Down`, `N2SpoolUp/Down`. Sem elas vale o default `FGSpoolUp`
    (`FGTurbine.h:326-340`):
    ```
    delay = factor · 90/(BPR+3)          [%/s]   (factor: 1,0 subida; 2,4 descida N1; 3,0 descida N2)
    taxa  = delay / (1 + 3(1−n)³ + (1−σ)),  n = min(1, N2norm+0,1)
    ```
    Isso reproduz a física certa: **aceleração lenta em baixa rotação** (pouco excesso de torque) e
    **mais lenta em altitude** (σ). Simulei para BPR 5,9 (CFM56): N2norm chega a 50 % em 3,9 s e a 90 %
    em 5,5 s ao nível do mar; em σ=0,31, a 50 % em 5,2 s e a 90 % em 8,0 s.
- **Empuxo:** `thrust = idle + (mil − idle)·N2norm²` (`:211-220`).
  - `idle` e `mil` vêm de **tabelas 2D, Mach × altitude-densidade**, normalizadas por `milthrust`.
  - O empuxo depende de **N2**, não de N1. É uma aproximação grosseira, porque o empuxo de um turbofan
    escala com o fan.
- **Consumo:**
  - `FF = thrust·TSFC` (`:227`), com `Seek` de 1000/10000 pph/s.
  - Piso: `IdleFF = MilThrust^0,2·107` (`:530`, "just an estimate").
  - TSFC simplificado (`FGTurbine.h:342-355`): `tsfc·√(T/389,7 °R)·(0,84 + (1−N2norm)²)`. Inclui a
    penalidade de potência parcial, que o WingSim não tem.
- **Bleed:** `thrust·(1 − BleedDemand)` (`:230`). O valor é escalar, lido do XML (`<bleed>`, `:442`), sem
  efeito no consumo nem na EGT.
- **EGT/óleo:** `EGT = TAT + 363,1 + 357,1·N2norm` (`:221`), `OilP = 0,62·N2` (`:222`). São puramente
  cosméticos.
- **EPR:** `1 + thrust/milthrust` (`:231`). Cosmético.
- **Pós-combustor:**
  - Três métodos (`augmethod` 0/1/2). O 2 expande a faixa da manete acima de 1,0 (`:117-121`, `:245-256`).
  - Tabela `AugThrust` e `ATSFC`.
  - Injeção de água com timer (`:258-268`).
- **Reversor:** fica **fora** do motor, no `FGThruster`: `F = cos(reverser_angle)·F` (`JSB:src/models/propulsion/FGThruster.h:60-88`).
  Um ângulo de ~120–135° dá empuxo negativo de 50–70 %. O comando vem de propriedade escrita pelo FCS.
- **Starvation:** `FGPropulsion::ConsumeFuel` (`JSB:src/models/FGPropulsion.cpp:167+`) monta a lista de
  alimentação por **prioridade** de tanque, respeitando `selected` e o combustível inutilizável. Sem
  tanque válido, `Starved=true`.
- **Trim/IC:** `InitRunning` e `GetSteadyState` (`FGPropulsion.cpp:265-335`) giram o motor até o empuxo
  estabilizar.

### 2.3 Dados `engine/CFM56.xml` (e `CFM56_5.xml`)

- O arquivo é **saída do gerador Aero-Matic v0.8** (comentário em `JSB:engine/CFM56.xml:1-12`), sem
  `<fileheader>` e sem licença declarada.
- Parâmetros: `milthrust` 20 000 lbf (89 kN), BPR 5,9, TSFC 0,657, bleed 0,04, idle N1/N2 30/60 %
  (`:15-24`). O `CFM56_5.xml` é idêntico, mas com 25 000 lbf.
- **A tabela `MilThrust` não é confiável para turbofan de alto BPR** (`:42-57`). Ao nível do mar ela dá
  1,00 → 0,93 (M0,2) → 0,92 (M0,4) → 1,02 (M0,8) → 1,12 (M1,0). Um fan de BPR 5–9 perde 30–45 % do
  empuxo líquido entre M0 e M0,8 ao nível do mar. A tabela segue o padrão de turbojato com ganho de ram.
- A tabela de idle tem empuxo **zero** acima de M0,6 até 20 000 ft (`:35-37`). Isso é plausível para
  empuxo líquido em idle de voo.
- **Conclusão:** essas tabelas **não servem para calibrar** o LEAP-1B. São no máximo ilustração do formato.
  O 737 do JSBSim (`JSB:aircraft/737/737.xml:124-155`) usa esse motor genérico.

### 2.4 O `TurbofanComponent` atual

Arquivo: `WS:src/WingSim.Aircraft/Propulsion/TurbofanComponent.cs`.

- **N1 primário** com atraso de 1ª ordem e τ entre 2,8 s (idle) e 0,9 s (alto), 20 % mais rápido na
  desaceleração (`:133-137`).
  - Simulação: 15 % → 95 % do empuxo em 1,1 → 5,3 s, ou seja ~4,2 s. Atende a FAR/CS 33.73 / CS-E 745,
    que exige ≤ 5 s.
  - Porém a forma está errada: o 1º ordem acelera **mais** logo no início, quando o motor real acelera
    **menos**.
- **N2 algébrico:** `51 + 0,47·N1` (`:170`), sem dinâmica própria e sem partida.
- **Empuxo:** `σ^k·(1 − 0,75M + 0,55M²)·(n³ + 0,11n(1−n))` (`:143-145`). Não há *flat rating*: um dia
  quente sempre reduz empuxo. Não há tabelas.
- **Bug:** `mach = state.VelocityBody.Length / a` (`:141`) usa a velocidade **em relação à Terra**. Com
  50 kt de vento de proa em cruzeiro, o erro de Mach é ~0,08, e a lapse rate e o TSFC ficam errados.
  Deve usar a velocidade do ar, como `LoadContext.AirVelocityBody` faz para a aerodinâmica.
- **TSFC** `(0,35 + 0,29M)·√θ` (`:150`) não tem penalidade de potência parcial. O piso `IdleFuelFlow·δ`
  existe (`:152`).
- **Reversor** `1 − (1+η)·sleeve` (`:146`): o sinal é aplicado a todo o empuxo, sem mudar a direção.
  A taxa de transição é constante.
- **EGT** `OAT + 300 + 5,2·N1` (`:165`): cosmético, sem transientes.
- **Gaps:** não há estado desligado, partida, windmill, starvation, bleed, anti-ice, falha ou fogo.
- **Ponto forte:** o momento angular do spool já entra no acoplamento giroscópico (`:98-99`). O
  `FGTurbine` não tem isso.

### 2.5 Recomendações concretas para o `TurbofanComponent`

Em ordem de prioridade (a seção 7 consolida).

1. **(P0) Mach pelo ar.** Calcular `mach` com a velocidade do ar no corpo. Expor isso no `StepContext`
   (por exemplo `Step.AirVelocityBody` e `Step.Mach`, calculados em `BeginStep`), para que motores, trem
   e sistemas não recalculem cada um à sua maneira.
2. **(P0) Acoplamento com o combustível.**
   - `MassModel.Burn` deve receber a **demanda por motor** e devolver o atendido.
   - O motor com demanda não atendida vai para *flameout*, com fase `Off` e `engines.N.starved = 1`.
   - Hoje `EndStep` ignora o retorno (`AircraftFlightModel.cs:153`).
3. **(P1) Máquina de estados** inspirada nas fases do `FGTurbine`, mas com física melhor:
   - `Off/Windmill → Starter (spin-up) → LightOff → Accel-to-idle → Run`, mais `Shutdown`, `HungStart`,
     `Stall` e `Fire` (falhas via variáveis).
   - Entradas no bus: `engines.N.starter`, `engines.N.fuel_cutoff` (alavanca de partida),
     `engines.N.ignition`, `engines.N.bleed_demand`, `engines.N.anti_ice`.
   - A lógica do painel (starter switch, APU, pressão de duto) fica no script do pacote. O componente
     só modela o motor.
4. **(P1) Dinâmica de spool baseada em excesso de torque.**
   - **N2 é o estado primário**, governado por um **limitador de aceleração escalonado** dN2/dt =
     f(N2corr, σ). É a forma do `FGSpoolUp`, mas com a tabela no pacote.
   - O FADEC define o alvo de N1 pela manete via tabela `N1cmd(TLA, TAT, alt)`, incluindo idle de
     voo/aproximação e **flat rating**.
   - N1 segue N2 por um mapa de regime `N1ss(N2corr)` mais um atraso curto.
   - Teste de aceitação: de 15 % a 95 % do empuxo em ≤ 5 s ao nível do mar (CS-E 745), mais lento em
     altitude.
5. **(P1) Empuxo e consumo em parâmetros corrigidos**, com tabelas no pacote:
   - `F/δ₀ = f(N1/√θ₀, M)` e `Wf/(δ₀√θ₀) = g(F/δ₀, M)`, usando δ₀ e θ₀ **totais** (com recuperação de
     ram). Isso dá a lapse rate e a variação com temperatura de graça.
   - **Alternativa sem dados:** a correlação de lapse de Mattingly para turbofan de alto BPR (*Aircraft
     Engine Design*):
     ```
     α = δ₀(1 − 0,49√M)                     se θ₀ ≤ TR
     α = δ₀(1 − 0,49√M − 3(θ₀−TR)/(1,5+M))  se θ₀ > TR
     ```
     TR é a razão de *theta break*, isto é, o flat rating.
   - **Calibrar com fontes primárias:**
     - LEAP-1B: EASA TCDS E.110 para empuxo de decolagem e flat rating;
     - ICAO Aircraft Engine Emissions Databank (público) para fuel flow em 7/30/85/100 % ao nível do mar
       estático;
     - valores publicados de cruzeiro.
6. **(P1) Bleed e anti-ice como demanda física.**
   - `bleed_demand`, em kg/s ou fração do fluxo de núcleo, reduz o empuxo, aumenta o TSFC e a EGT, e
     eleva o idle mínimo (FADEC). O `FGTurbine` só multiplica o empuxo (`FGTurbine.cpp:230`); o efeito
     em consumo e EGT é o que um piloto percebe.
7. **(P1) EGT dinâmica.**
   - Primeira ordem sobre uma EGT de regime `f(N2corr, TAT, bleed)`.
   - Pico de partida (*light-off*) e margem de EGT para alertas no EICAS.
   - Óleo (pressão ∝ N2², temperatura com τ longo) como saídas de instrumento.
8. **(P2) Reversor.**
   - Usar empuxo reverso como fração do **fluxo de fan**: η·F_fan com η ≈ 0,35–0,45, dependente de N1,
     e componente vertical/lateral pela geometria da cascata.
   - Implementar o efeito de reingestão a baixa velocidade como um limite de N1 de reverso abaixo de
     ~60 kt.
   - O intertravamento (WOW, rádio-altímetro) fica no script.
9. **(P2) Windmill e partida em voo.**
   - N1 e N2 de windmill a partir de q̄ e Mach, com mapa no pacote. O `FGTurbine` usa q̄/10 e q̄/15
     (`:182-183`), uma heurística.
   - Envelope de partida *windmill* × *starter-assisted*.
10. **(P2) Trim do motor.** Criar `SetSteadyState(throttle)`, equivalente ao `tpTrim`
    (`FGTurbine.cpp:350-375`), para o trim e para o `PlaceInAir`. Substitui `SetN1`.
11. **Fora do escopo do 737**, mas pronto para `propulsion.turbojet`: o padrão de pós-combustor do
    `augmethod=2`, com manete acima de 1,0 = AB, tabela própria de empuxo e consumo, e transição por
    `Seek` (`:245-256`).

---

## 3. FCS do JSBSim e uma biblioteca equivalente em C#

### 3.1 Como o FCS do JSBSim funciona

- **Carga:** todos os `<system>`, depois `<autopilot>` e depois `<flight_control>` são carregados no
  **mesmo** `FGFCS` (`JSB:src/FGFDMExec.cpp:982-1015`). Os componentes formam canais, e cada canal é um
  vetor ordenado em ordem de XML (`JSB:src/models/FGFCS.cpp:538-607`).
- **`FGFCS::Run`** (`FGFCS.cpp:153-180`) executa os canais em ordem. Cada canal pode ter:
  - `execute="prop"`: o canal só roda se a propriedade for verdadeira;
  - `execrate=N`: 1 a cada N frames (`JSB:src/models/FGFCSChannel.h:118-138`).
- O **dt de cada componente é o dt do canal** (`GetDt()*ChannelRate`, `FGFCS.h:569`). Os coeficientes
  discretos são calculados com ele (`FGFCSComponent.cpp:59`).
- **Fiação:** entradas são propriedades com `-` opcional (inversão). Saídas criam nós
  (`FGFCSComponent.cpp:121-147`). Todo componente também publica `fcs/<nome>` (`:303-327`).
- **Base:**
  - `<delay>` em tempo ou frames, com ring buffer (`:149-169`, `:250-263`). Só atuador, sensor e switch
    chamam `Delay()`.
  - `<clipto>` normal ou **cíclico**, útil para proas (`:267-292`).

### 3.2 Componentes e matemática

| Componente | O que faz | Arquivo/linhas (`JSB:src/models/flight_control/`) |
|---|---|---|
| `FGFilter` | lag `C1/(s+C1)`, lead-lag, 2ª ordem genérica, washout `s/(s+C1)`. **Tustin sem prewarp**. Coeficientes dinâmicos se `C` for propriedade. | `FGFilter.cpp:112-150`, update `:165-190` |
| `FGActuator` | `fail_zero` → `fail_hardover` → (`fail_stuck` ? hold : **lag → rate limit (incr/decr) → deadband → hysteresis → bias → delay**) → clip. Flag `saturated`. | `FGActuator.cpp:145-194`, `:205-281` |
| `FGSensor` | lag → ruído (uniforme/gaussiano, absoluto/percentual) → drift → ganho → bias → delay → `fail_low/high` → **quantização** (bits, min/max) → clip. Semente de RNG por sensor. | `FGSensor.cpp:159-247` |
| `FGAccelerometer` / `FGGyro` / `FGMagnetometer` | Sensores de corpo com local e orientação. Acelerômetro com `a + ω̇×r + ω×(ω×r)`. | `FGAccelerometer.cpp:84-104`, `FGGyro.cpp:69-86` |
| `FGPID` | Integrador rect/trap/AB2/AB3. Anti-windup por **trigger** (≠0 congela, <0 zera). Derivada por diferença ou entrada `pvdot`. Forma paralela ou "standard". | `FGPID.cpp:154-212` |
| `FGGain` | `pure_gain`, `scheduled_gain` (tabela), `aerosurface_scale` (mapeamento assimétrico centrado em zero). | `FGGain.cpp:78-174` |
| `FGSummer`, `FGDeadBand`, `FGSwitch` | Soma com bias. Zona morta com ganho. Switch com testes lógicos em ordem, *first-match*. | `FGSummer.cpp:73-86`, `FGDeadBand.cpp:86-104`, `FGSwitch.cpp:138-170` |
| `FGKinemat` | Movimento **por tempo entre detentes** (flaps): taxa = ΔD/T por segmento, com sobra de dt passando ao próximo segmento. Instantâneo no trim. | `FGKinemat.cpp:94-155` |
| `FGDistributor` | Escreve conjuntos propriedade=valor por caso (lógica de estado). | `FGDistributor.cpp:104-119` |
| `FGAngles`, `FGWaypoint` | Ângulo assinado entre vetores. Rumo e distância geodésicos a um waypoint. | `FGAngles.cpp:147-169`, `FGWaypoint.cpp:169-214` |
| `FGFCSFunction` | Saída = função declarativa. | `FGFCSFunction.cpp:82-95` |

**Peculiaridades do JSBSim a não copiar:**

- o filtro sai com 0 no primeiro frame (estados inicializados com 0, `FGFilter.cpp:156-160`);
- o lag do sensor não é inicializado e o drift nunca é resetado;
- o atuador não reporta saturação quando o limite é exatamente 0;
- `fail_hardover` sem `clipto` vai a 0;
- a derivada do PID dá um *spike* no 1º frame e não é filtrada;
- `<delay>` é ignorado silenciosamente na maioria dos componentes.

### 3.3 O que uma biblioteca C# (`WingSim.Sdk.Control`) deve oferecer

O lugar é o `WingSim.Sdk`, porque scripts e componentes do `WingSim.Aircraft` precisam dela, e o `Sdk`
só depende de `Core`. Hoje `FlightControls.cs` reimplementa à mão o limitador de taxa (`Drive`) e um
washout (`:88`).

**Princípios:**

- `struct`s mutáveis com `Step(double u, double dt)` ou dt fixo pré-calculado. Zero alocação, sem
  interface virtual no caminho quente.
- Coeficientes **pré-calculados para o dt fixo** de 240 Hz, recalculados só quando um parâmetro muda
  (como os "dynamic filters").
- `Reset(double initialOutput)` explícito, **inicializando os estados no valor de regime**: u₋₁ = u₀ e
  y₋₁ = y_ss. Evita o transiente de partida do JSBSim e é essencial para o trim.
- Determinismo: RNG com semente por instância (xoshiro/PCG próprio), nunca `Random.Shared`.

**Blocos:**

1. **Filtros LTI:**
   - `FirstOrderLag`, `LeadLag`, `Washout`, `SecondOrder` (forma genérica e também `ωn, ζ`), `Integrator`;
   - discretização Tustin com **prewarp opcional** na frequência de interesse. Para filtros de notch e
     estrutura, o prewarp importa a 240 Hz.
2. **`RateLimiter`:** taxa assimétrica (subida/descida), limites variáveis em runtime (por exemplo,
   *blow-down* do leme por pressão dinâmica).
3. **`Actuator`:** composição fixa
   `lag → rate limit → deadband → hysteresis → bias → delay → clip` + `Saturated` + falhas
   (`Zero`, `Hardover(±)`, `Stuck`, `Slow(factor)`).
   - O WS pode ir além do `FGActuator`: incluir **limite de taxa dependente de carga e pressão
     hidráulica**, por exemplo `rate = rate₀·√(1 − M_hinge/M_stall)·√(p/p₀)`. É o que acopla o sistema
     hidráulico A/B do roadmap às superfícies.
4. **`Sensor`:**
   - lag, ruído (uniforme ou gaussiano; absoluto ou percentual), drift (resetável), bias, ganho,
     quantização (bits/faixa, arredondando em vez de truncar), atraso de transporte;
   - falhas `Low/High/Stuck`;
   - especializações: `Accelerometer(location, orientation)` usando as acelerações de posto (seção 4.4),
     `RateGyro`, `PitotStatic` (com erro de posição tabelado), `AoAVane`.
5. **`Pid`:**
   - paralelo e "ideal";
   - integrador trap/AB2;
   - **anti-windup por back-calculation** (melhor que o trigger do JSBSim), com congelamento e reset
     externos ainda disponíveis;
   - **derivada sobre a medida, filtrada** (filtro de 1ª ordem N/(s+N));
   - *bumpless transfer* via `Reset(output)` e limites de saída.
6. **`Kinematic`/`DetentSchedule`:** posição comandada por alavanca com tempos entre detentes, como os
   flaps do 737 (1→2→5→10…). Substitui o `FlapRate` constante de `FlightControls.cs:19`.
7. **Lógica:** `Hysteresis` (Schmitt trigger), `Latch`, `Debounce`/`Confirm(time)`, para alertas e
   transições de modo (WOW, *spoilers armed*), além de `Deadband` e `Switch`/`Select`.
8. **Escalonamento:**
   - `Table1D/2D/3D`, compartilhadas com o loader de tabelas da seção 1.2;
   - `ScheduledGain`;
   - `SurfaceScale` (o `aerosurface_scale`: mapeamento assimétrico de ±1 para graus).
9. **`TransportDelay`:** ring buffer de tamanho fixo alocado na carga. Disponível para **qualquer** bloco.
10. **Geometria de navegação:** `SignedAngle`, rumo e distância geodésicos (Vincenty/Karney via
    `WingSim.Core`), equivalentes a `FGAngles`/`FGWaypoint`, para o autopiloto e o FMC.
11. **Rate groups:** um helper `RateGroup(divisor)` no `AircraftScript`, ou um atributo, para rodar lógica
    lenta a 60/30/10 Hz com `dt` correto. É o equivalente ao `execrate`.

**Testes** (espelhando `JSB:tests/TestFilter.py`, `TestActuator.py`, `TestIntegrators.py`, `TestKinematic.py`):

- lag contra `1 − e^{−c(t + dt/2)}`; o deslocamento de dt/2 é a assinatura do Tustin;
- inclinação do rate limiter;
- saturação;
- clip cíclico;
- PID contra soluções analíticas para entrada senoidal;
- tempo entre detentes.

---

## 4. Massa, tanques, gravidade e dados do ar

### 4.1 `FGMassBalance`

Por frame (`JSB:src/models/FGMassBalance.cpp:181-256`):

- **Peso** = vazio + tanques + massas pontuais + gás (`:196-199`).
- **CG ponderado** (`:203-206`), com compensação de ΔCG no solo (`:208-218`, ver 1.4).
- **Inércia:**
  - base, mais Steiner do vazio, mais massas pontuais, mais tanques e gás (`:223-229`);
  - o termo de eixos paralelos está em `FGMassBalance.h:161-174`;
  - **inversa analítica** do tensor completo, com produtos Ixy/Ixz/Iyz (`:241-255`).
- **Massas pontuais com forma** (`tube`, `cylinder`, `sphere`, `ball`) somam inércia própria
  (`:280-310`).
- **Convenção do sinal de Ixz:** atributo `negated_crossproduct_inertia` (`:113-127`). É uma fonte
  clássica de erro ao importar dados.

**WingSim** (`WS:src/WingSim.Aircraft/FlightModel/MassModel.cs`):

- O modelo é equivalente em essência: Steiner por item e `Ixz` com sinal negativo no tensor (`:127-132`).
- Diferenças:
  - não há inércia própria de tanques nem de massas;
  - `Rebuild` **aloca** (List, `Select`, `Sum`, `Aggregate`) e roda dentro de `Burn` a cada 5 kg
    (`:94-95`). Viola a regra de zero alocação no caminho quente; o fix é trivial, com acumuladores em
    loop;
  - só `cg_x` é publicado (`:112`);
  - não há verificação de envelope de CG/peso. Seria bom ter `mass.cg_pct_mac` e alertas.

### 4.2 `FGTank`

Características relevantes para um airliner:

- **Combustível inutilizável:** `unusable-volume`, e o dreno para no inutilizável
  (`JSB:src/models/propulsion/FGTank.cpp:103`, `:280-294`).
- **CG do tanque que migra para o dreno** conforme esvazia (`:266-269`):
  `xyz = dreno + (conteúdo/capacidade)·(xyz − dreno)`. É a forma mais simples de modelar o CG de um tanque
  de asa enflechada, que se move para fora e para trás conforme esvazia. O WS usa CG fixo por tanque.
- **Temperatura do combustível:** troca térmica com a TAT pela área molhada estimada (`:345-360`), com
  `Area = 40·(cap/1975)^(2/3)` (`:235`).
  - É simples, mas dá o que importa operacionalmente: o combustível esfria em cruzeiro longo, com limite
    de congelamento do Jet A de −40 °C.
- **Densidade por tipo de combustível** (`:435-443`): JET-A/A1 6,74 lb/gal ≈ 0,807 kg/L. Em SI, o WS deve
  ter densidade em função da temperatura.
- **Inércia do líquido:** modelo "bola de neve" `0,4·m·r²·fator` (`:426`). Grãos sólidos são para foguetes.
- **Prioridade/seleção:** `priority = 0` desliga o tanque. Há transferência, reabastecimento e despejo
  (`JSB:src/models/FGPropulsion.cpp:752-810`).
- **Não há *slosh*:** o JSBSim não modela dinâmica de combustível. Para o 737 o efeito é desprezível em
  voo normal, e não vale o custo.

**Recomendação P1 para `mass.tank`:**

- `unusable`, ponto de dreno e posição variável;
- temperatura do combustível, com alerta de *fuel temp*;
- densidade por temperatura;
- **alimentação por motor** (tanque ↔ motor, crossfeed controlado por script, bombas como variáveis);
- starvation.

O roadmap já cita "combustível com crossfeed". Com isso, o componente físico fica pronto para o script de
sistema.

### 4.3 `FGInertial` (gravidade)

- **Dois modelos:**
  - `gtStandard`, esférico GM/r² (`JSB:src/models/FGInertial.cpp:146-151, 194`);
  - `gtWGS84`, com J2 (`:152-153`, `:204-223`).
- **Constantes:** GM e J2 WGS-84 (`:60-64`). O planeta é configurável via `<planet>` (Lua e Marte nos
  testes).
- O WS implementa **a mesma formulação J2** em ECEF (`WS:src/WingSim.Core/Geodesy/Wgs84.cs:92-101`). Não
  há nada a adotar.
- **Teste sugerido:** comparar g na superfície com a fórmula de Somigliana (gravidade normal
  WGS-84), somando o termo centrífugo. Diferenças < 1e-4 m/s² são esperadas por ignorar J4+.

### 4.4 `FGAuxiliary` (dados do ar)

`FGAuxiliary::Run` (`JSB:src/models/FGAuxiliary.cpp:143-239`) calcula:

- **Velocidade aerodinâmica** com vento e turbulência rotacional: `vAeroPQR = PQR − TurbPQR` (`:157-158`).
  O WS ainda não tem p/q/r de turbulência, que é tema do relatório de clima.
- **α, β, α̇, β̇** (`:170-177`). α̇ é necessário para termos de *downwash lag* e é útil para o
  stick-shaker.
- **q̄, Mach, Mach por eixo e Reynolds** (`:182-192`).
- **γ, rumo de trajetória e velocidade no solo** (`:194-198`).
- **TAT** `T(1+0,2M²)` (`:200`), com recuperação ideal.
- **Pressão total:** isentrópica em M<1 e **Rayleigh pitot** em M≥1 (`:243-278`).
- **CAS** via impacto `qc → Mach no nível do mar` (`:302-306`), e a inversa `MachFromVcalibrated`
  (`:310-315`). **EAS** = `√(2q̄/ρ₀)` (`:207`).
- **Fatores de carga** `Nx, Ny, Nz` pela aceleração específica (`:213-217`).
- **Aceleração no posto do piloto:** `a_cg + ω̇×r + ω×(ω×r)` (`:218-219`), com `r` = olho do piloto
  (`Aircraft->GetXYZep()`, `FGFDMExec.cpp:477`). É a entrada para *motion cueing*, *head bob* e
  acelerômetros.
- **Altura sobre a envergadura** h/b, no CG e na MAC (`:230-233`), para efeito solo.

**WingSim** (`WS:src/WingSim.Aircraft/FlightModel/AircraftFlightModel.cs:161-203`):

- Já publica TAS, CAS (subsônico, `:169-171`), Mach, α, β, altitudes, VS, OAT, q̄, atitude, trajetória
  e Nz.

**O que falta:**

- **TAT/SAT** e **EAS**: necessários para EICAS, FMC, limites e o TAT do motor.
- **γ** e **energia total**: base para *flight path vector*, *speed trend* e autothrottle.
- **α̇, β̇** (por diferença filtrada ou de `VelocityBody` e da derivada do RK4).
- **Acelerações no posto do piloto e em pontos arbitrários.** É preciso guardar a **aceleração angular**
  do primeiro estágio, que hoje não é exposta, e o `r` do olho no `package.json`.
- **Nz/Ny/Nx do CG.** Hoje só Nz, e só do 1º estágio (`:197`). A média RK `(k1+2k2+2k3+k4)/6` seria
  consistente com o estado integrado.
- **Mach crítico e Vmo/Mmo.** É lógica de pacote, mas depende de CAS/Mach corretos.
- **CAS supersônico** (Rayleigh): só para pacotes futuros (caças). Para o 737, documentar que a
  fórmula de `:170-171` vale só para M<1.
- **Erro de posição estática** (*static source error*, tabela por configuração): é onde o "IAS" se separa
  do CAS, e deve ser feito via componente `sensor.pitot_static`. Hoje `airdata.ias_kt` é CAS.

---

## 5. Ativos de validação e o que reaproveitar conceitualmente

### 5.1 O que existe no JSBSim

- **`check_cases/NASA_EOM_2015/`** implementa **só um** caso do NASA TM-2015-218675, o "Atmos_02"
  (tijolo girando sem amortecimento, `JSB:check_cases/NASA_EOM_2015/scripts/Atmos_02.xml`), com o modelo
  `brick`:
  - planeta "NASA EOM Earth" com a, b, ω e J2 próprios (`JSB:aircraft/brick/brick.xml:4-9`);
  - IC a 30 000 ft com taxas 10/20/30 °/s (`aircraft/brick/reset_Atmos_02.xml`);
  - **não há** dados de referência da NASA no repositório, e nenhum teste automatizado roda o caso.
- **`check_cases/orbit/`:** bola em órbita por 3 h, com CSV de referência a cada 1000 s. É **o único**
  caso comparado automaticamente (`JSB:tests/RunCheckCases.py:42-55`, tolerância 1e-5).
- **`check_cases/notebooks/rotation/`:** compara os integradores com a **solução exata do corpo rígido
  livre** (funções elípticas de Jacobi; van Zon & Schofield 2006) para I = 10/20/26 e ω = (1, 15, 1) rad/s.
- **`check_cases/piston_takeoff/`:** decolagem de C172 com autopiloto e CSV de referência. Não é
  automatizado.
- **`check_cases/ground_tests/`:** quique e teste de *rate groups* (`TestChannelRate.py`).
- **`tests/`:** ~70 testes Python, mais 25 testes C++ (`tests/unit_tests`). Os mais relevantes:

| Teste | Técnica | Ideia a copiar |
|---|---|---|
| `TestPQRdot.py` | Bola girando sobre a Terra em rotação: `q = Ω·cos(p₀t)`, `r = −Ω·sin(p₀t)` a 2e-8 | Teste analítico do acoplamento com a rotação da Terra no **nosso ECEF** |
| `TestGndReactions.py` | Tripé em equilíbrio: ΣFz = W e compressão = W/(n·k) a 1e-6, CG centrado e excêntrico | Equilíbrio estático analítico do trem |
| `TestHoldDown.py` | Hold-down mantém raio e altitude (1e-9) | Útil quando tivermos hold-down |
| `CheckTrim.py` | Trim no solo converge (p, q, r, u, v, w < 1e-4 por 1 s); trim com proa 270° (bug #163); trim com atraso de atuador (#293) | Trim em várias proas e com dinâmica de atuador |
| `TestTurbine.py` + `N1SpoolUp.xml` | Repete a fórmula de spool em Python e compara **passo a passo** (7 casas). Injeta funções de spool customizadas. | "Modelo espelho" para validar a dinâmica do motor |
| `TestIntegrators.py`, `TestFilter.py`, `TestActuator.py` | Blocos contra soluções analíticas | Seção 3.3 |
| `TestStdAtmosphere.py`, `TestPressureAltitude.py`, `TestDensityAltitude.py` | ISA 1976 contra equações | Já temos `AtmosphereTests` |
| `TestPointMassInertia.py`, `TestFuelTanksInertia.py` | Inércia escalando com o conteúdo | Testes de `MassModel` |
| `CheckScripts.py` | Todo script roda 30 s com *trap* de exceção de ponto flutuante (SIGFPE) | "Todo pacote carrega e voa 30 s sem NaN" |
| `TestLinearization.py` | Só formatos das matrizes A e B (12×12, 12×4) | Fazer melhor: validar autovalores (modos) |

- **Fragilidade a evitar:** `isDataMatching` (`JSB:tests/JSBSim_utils.py:254-260`) devolve verdadeiro se
  houver **qualquer** valor não-NaN. Não verifica alinhamento de tempo nem forma. Nosso comparador de
  CSV deve verificar explicitamente o tempo, as colunas e o número de linhas.

### 5.2 Suíte de regressão proposta para o WingSim

Camadas, todas em `tests/WingSim.Tests`. O `RigidBodyIntegrator` já é desacoplado da aeronave via
`IForceModel`, o que torna os níveis 1 e 2 baratos.

**Nível 1 — Equações de movimento (check cases NASA TM-2015-218675, "Atmospheric" e "Orbital").**

Os cenários canônicos do TM, que devem ser conferidos contra a numeração exata do documento:

- esfera solta **sem arrasto**:
  - Terra esférica não rotativa;
  - Terra esférica rotativa;
  - elipsoide rotativo com J2;
- **tijolo tombando** sem amortecimento (o Atmos_02 do JSBSim) e com amortecimento aerodinâmico;
- esfera com **arrasto constante**: sem vento, com vento constante e com cisalhamento 2D;
- esfera lançada balisticamente para leste no equador e para norte no meridiano;
- casos de F-16 subsônico: trim em voo reto, mudança de altitude e de proa.

Implementação:

1. Forças simples, como `SphereForceModel(Cd, área)` e `BrickForceModel(damping)`, implementando
   `IForceModel`.
2. Constantes do planeta parametrizáveis. Hoje `Wgs84` é estático. Introduzir um `PlanetModel` só nos
   testes ou injetável no integrador, porque o TM usa constantes próprias, ver `brick.xml:4-9`.
3. Dados de referência: o TM publica trajetórias de 6 simuladores (dados da NESC, de domínio público
   dos EUA). Baixar e versionar os CSVs em `tests/WingSim.Tests/CheckCases/Data/` com o
   `CREDITS.md`/proveniência.
4. Tolerâncias: os simuladores do TM concordam entre si em ~1e-6 relativo para posição nos casos sem
   arrasto. Usar a **envoltória entre os simuladores** como tolerância.

**Invariantes analíticos, sem dados externos:**

- tijolo livre sem torque: energia de rotação e |H| inercial conservados (drift < 1e-9/s com RK4 a 240 Hz);
- solução exata de Jacobi para ω(t);
- o teste `TestPQRdot` no nosso ECEF;
- órbita circular: período e raio após N voltas.

**Nível 2 — Componentes isolados:**

- **trem:** equilíbrio estático (ΣFz = W ± 0,1 %, pitch de repouso dentro do medido);
- **motor:**
  - aceleração de 15 → 95 % em ≤ 5 s (CS-E 745);
  - fuel flow contra o ICAO Emissions Databank nos 4 pontos LTO;
  - lapse em cruzeiro;
- **FCS:** blocos contra soluções analíticas (seção 3.3);
- **massa:** CG e inércia contra cálculo independente; inércia e CG com tanques cheios e vazios.

**Nível 3 — Trim (depende de P0):**

- trim longitudinal (α, estabilizador, N1) em grade (peso × altitude × Mach × flaps);
- convergência em todas as proas (lição do bug #163 do JSBSim);
- resultados contra valores publicados (N1 de cruzeiro, α, ângulo de trim);
- trim no solo.

**Nível 4 — Manobras roteirizadas com *golden master*:**

- Decolagem, doublets nos 3 eixos, *rudder kick* (cf. `JSB:aircraft/737/rudder_kick_init.xml`, só como
  ideia de cenário), curva sustentada e pouso.
- Gravar CSV a 20 Hz e comparar com o golden por coluna, com tolerância declarada.
- Qualquer mudança intencional exige regenerar o golden com um comando explícito.
- Complementa (não substitui) os testes de envelope que já temos (`B737FlightTests`).

**Nível 5 — Robustez e determinismo:**

- **todo pacote** em `data/aircraft/*` carrega e voa 30 s com `double.IsFinite` em todas as variáveis do
  bus a cada passo (análogo ao `CheckScripts`);
- **duas execuções idênticas produzem bus bit-a-bit idêntico**. É a garantia de determinismo que o
  `CLAUDE.md` promete e que hoje não é testada.

**Nível 6 — Modos dinâmicos (P2):**

- linearização por diferenças finitas em torno do trim (equivalente ao `FGLinearization`);
- autovalores de período curto, fugóide, dutch roll, rolamento e espiral, contra faixas publicadas de
  airliners da classe (ou dados de *handling qualities*).

---

## 6. Licenciamento

> Esta seção é análise técnica, não parecer jurídico.

### 6.1 Fatos

- **Código:** LGPL 2.1 (`JSB:COPYING`; `JSB:README.md:239-245`). A interface MATLAB é BSD, o app Unreal é
  MIT, e os testes `.py` trazem cabeçalho GPLv3+.
- **Dados de aeronave:** `JSB:aircraft/737/737.xml:7-27` declara
  `<license licenseName="GPL (General Public License)">`, com autores Dave Culp/Aeromatic e a nota "not to
  be sold".
  - Só 15 dos ~318 XMLs de `aircraft/` e `engine/` declaram licença, todas GPL.
  - `engine/CFM56.xml` não declara nada, o que por padrão cai na licença do repositório (LGPL 2.1).
- **O WingSim ainda não tem `LICENSE`** na raiz. A licença do próprio projeto precisa ser decidida, e a
  política abaixo funciona para qualquer escolha, inclusive proprietária.
- `references/` já está no `.gitignore`, com o comentário "never part of this repository".

### 6.2 O que podemos fazer

1. **Ler, estudar e citar** o código e os XMLs, com caminho e linha em documentos de pesquisa como este.
   Citação curta para fins de análise é uso legítimo.
2. **Reimplementar algoritmos e ideias.** Ideias, métodos e equações não são protegidos por copyright:
   Stevens & Lewis, PGS de Catto, Buss, Tustin, forma da curva de spool. O caminho seguro é implementar a
   partir da **fonte primária** citada no próprio JSBSim, com estrutura, nomes e código nossos.
3. **Usar o JSBSim como oráculo externo**, executando a biblioteca/módulo Python inalterado numa
   ferramenta à parte para gerar curvas de comparação. A saída numérica de uma execução não é obra
   derivada do programa. Se essas saídas forem versionadas nos testes, registrar a proveniência.
4. **Linkar dinamicamente** uma biblioteca JSBSim *inalterada* (nativa via P/Invoke) se um dia isso for
   desejável, por exemplo um "modo JSBSim" opcional. É permitido pela LGPL §6, com obrigações:
   - aviso de uso e cópia da licença;
   - fornecer ou oferecer o fonte do JSBSim, incluindo qualquer modificação nossa;
   - permitir que o usuário substitua a biblioteca;
   - não proibir engenharia reversa para depurar essa substituição.

### 6.3 O que não podemos fazer sem assumir as obrigações da (L)GPL

1. **Copiar ou traduzir código** C++ → C#, mesmo "reescrevendo linha a linha". O resultado é *work based
   on the Library* (LGPL §2) e precisa ser distribuído sob LGPL 2.1+ (ou GPL, §3), com fonte.
   - Se isso entrar em `WingSim.Physics` ou `WingSim.Aircraft`, esses assemblies inteiros ficam sob LGPL.
   - A única forma "limpa" seria isolar num assembly separado `WingSim.Jsbsim.dll` sob LGPL, substituível.
     Não recomendo.
2. **Copiar os dados do `737.xml`** (tabelas de coeficientes, geometria, FCS) para
   `data/aircraft/b737-max8/`. O arquivo é **GPL**, que é mais restritivo que a LGPL: o arquivo derivado
   teria de ser GPL.
   - Em algumas jurisdições, números isolados (fatos) têm proteção fraca (EUA, *Feist*), mas a
     **seleção/organização de uma tabela** e o direito *sui generis* de bases de dados (UE) podem
     proteger. Não vale o risco.
   - O próprio arquivo admite ser "guesses" e "not validated": a qualidade técnica também não justifica.
3. **Copiar `engine/CFM56.xml`:** além da LGPL implícita, os dados são genéricos e fisicamente
   inadequados (seção 2.3).
4. **Usar o nome "JSBSim" em marketing** de forma que sugira endosso. Basta descrever: "inspirado em",
   "comparado com".

### 6.4 Política recomendada para este repositório

1. **Clean-room por padrão.**
   - Código do JSBSim (ou de qualquer FDM GPL/LGPL, inclusive FlightGear/YASim) **não entra** no
     repositório, nem copiado, nem traduzido, nem "adaptado".
   - Pode-se ler para entender. A implementação parte da referência primária, citada no XML doc
     comment, por exemplo `/// Catto (2005), Iterative Dynamics with Temporal Coherence`.
2. **`references/` continua fora do git.** Adicionar ao `CLAUDE.md`, seção "Assets and licences", uma linha:
   "third-party FDM sources in `references/` are read-only study material; never copy or translate code or
   data from them".
3. **Proveniência por valor nos pacotes.**
   - Cada número de `flight_model.json` que vem de fonte externa deve ter fonte rastreável, num
     `data/aircraft/<id>/SOURCES.md` ou em comentários no JSON, que o loader já aceita via
     `ReadCommentHandling.Skip`.
   - Fontes aceitáveis:
     - documentos públicos do fabricante (Boeing *Airplane Characteristics for Airport Planning*);
     - TCDS da EASA/FAA;
     - ICAO Emissions Databank;
     - relatórios NASA/NTRS (domínio público nos EUA);
     - livros-texto, com fatos e correlações, sem cópia de tabelas extensas.
4. **Dados do JSBSim só como sanidade.** Um teste pode afirmar "nosso empuxo de cruzeiro está na mesma
   ordem de grandeza do 737 do JSBSim" consultando o JSBSim externamente, mas **nunca** como alvo de
   calibração nem como dado versionado.
5. **Dados de check case da NASA podem ser versionados.** São obra do governo dos EUA. Registrar no
   `CREDITS.md`.
6. **Decidir a licença do WingSim** antes de aceitar contribuições externas. A política acima é
   compatível com qualquer escolha.

---

## 7. Lista priorizada de melhorias inspiradas no JSBSim

### P0 — corrigir ou criar agora (afetam a correção ou bloqueiam a validação)

1. **Mach do motor pela velocidade do ar.** Bug em `TurbofanComponent.cs:141`. Centralizar
   `AirVelocityBody`, `Mach` e `Qbar` no `StepContext`.
2. **Starvation:** consumir por motor, respeitar o retorno de `Burn` (`AircraftFlightModel.cs:153`) e
   apagar o motor sem combustível. Inspirado em `FGPropulsion::ConsumeFuel`.
3. **Trim** (`FlightModel.Trim(mode, target)`), inspirado em `FGTrim` (`JSB:src/initialization/FGTrim.h:67-95`,
   eixos em `FGTrim.cpp:837-884`):
   - **longitudinal:** ẇ→α, u̇→manete, q̇→estabilizador;
   - **completo:** acrescenta v̇→φ/β, ṗ→aileron, ṙ→leme;
   - **curva** e **no solo** (ẇ→altura, q̇→θ, ṗ→φ).
   - **Solver:** Newton com Jacobiano numérico, ou Nelder-Mead como no `FGSimplexTrim`, sobre as
     derivadas do **primeiro estágio** com dt=0. Os componentes precisam de `SetSteadyState`: motor em
     regime, atuadores na posição comandada, filtros inicializados.
   - Usar no `PlaceInAir` (hoje θ = α, `AircraftEntity.cs:101`), no `--start approach/cruise` e nos testes.
4. **Zero alocação no `MassModel.Rebuild`** (`MassModel.cs:116-137`): é uma regra do projeto violada.
5. **Teste genérico de "pureza" de `AddLoads`.** Duas chamadas com o mesmo estado e
   `isFirstStage=false` devem dar resultados idênticos, para todo tipo registrado. Protege o RK4.
6. **Check cases de EOM (nível 1 da seção 5.2):** pelo menos esfera no vácuo em Terra rotativa J2,
   tijolo tombando (invariantes + Jacobi) e `PQRdot` em ECEF.

### P1 — próxima fase de física e sistemas

7. **Atrito estático por multiplicadores de Lagrange (PGS)** para trem e pontos de contato, em baixa
   velocidade. Elimina a fluência com freio. Ver 1.4; base em `FGAccelerations.cpp:232-330`, reimplementado a
   partir de Catto.
8. **Biblioteca `WingSim.Sdk.Control`** (seção 3.3). Migrar `FlightControls.cs` para ela, com flaps por
   detentes e tempos e atuadores com limite de taxa dependente de hidráulica.
9. **Turbofan com máquina de estados e parâmetros corrigidos** (2.5, itens 3–7): partida, windmill, N2
   primário com aceleração escalonada, tabelas no pacote, bleed, EGT dinâmica e flat rating, calibrados
   com TCDS e o ICAO Databank.
10. **Dados do ar completos** (4.4): TAT/SAT, EAS, γ, α̇/β̇, Nx/Ny/Nz consistentes com o RK, **acelerações
    no posto do piloto** (com o ponto do olho no pacote) e sensor pitot-estático com erro de posição.
11. **Tanques:** inutilizável, ponto de dreno (CG que migra), temperatura e densidade, alimentação por
    motor com crossfeed, inércia própria. Publicar `cg_pct_mac`.
12. **Tabelas declarativas** `Table1D/2D/3D` com loader JSON, compartilhadas por motor, FCS e pacotes.
13. **Golden master de manobras** (nível 4) e **teste de determinismo bit-a-bit** (nível 5), mais "todo pacote
    voa 30 s sem NaN".

### P2 — refinamentos

14. **Rate groups** para scripts e componentes lentos (equivalente a `FGModel::rate` e `execrate`),
    com dt correto passado ao bloco.
15. **Compensação de ΔCG no solo** (equivalente a `NudgeBodyLocation`, `FGMassBalance.cpp:208-218`).
16. **Hold-down** (avião preso para testes de motor e partida), como `FGAccelerations.cpp:154-159, 195-200`.
17. **Verificação de dono na escrita do `VariableBus`** em Debug, e tabela de unidades canônicas com
    validação na carga.
18. **Linearização e análise modal** (equivalente ao `FGLinearization`), com testes de autovalores.
19. **Superfície de solo com velocidade** (navios, porta-aviões) no `IGroundProvider`, usada pelo
    PGS (`FGAccelerations.cpp:266-273` usa `TerrainVelocity`).
20. **Reversor com geometria de cascata** e limite de reingestão. Windmill por mapa. Pós-combustor
    para `propulsion.turbojet` (`augmethod=2`).
21. **Integradores de quatérnion de Buss/Barker:** só se o RK4 for substituído por um esquema mais barato.
    Hoje não há ganho.

### O que **não** adotar

- Unidades imperiais internas e conversões espalhadas.
- Aerodinâmica por coeficientes de estabilidade como modelo principal. A abordagem por faixas é a base
  da asa flexível.
- Integração multipasso com uma avaliação de forças por frame. O RK4 do WS é superior; o custo deve ser
  atacado otimizando as faixas (SIMD/SoA), não rebaixando o integrador.
- Getters virtuais *tied* na property tree, contrários ao modelo determinístico de publicação no PostStep.
- Fórmulas cosméticas tipo `EGT = TAT + 363 + 357·N2norm` e `IdleFF = F^0,2·107`
  (`FGTurbine.cpp:221, 530`). Se vamos modelar, que seja calibrado.
