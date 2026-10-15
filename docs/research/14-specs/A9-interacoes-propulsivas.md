# A9 — Interações propulsivas-aerodinâmicas: *jet blast* e esteira de hélice no mundo, efluxo do reverso no leme, distorção de entrada

Frente nova, do item 5 das revisões externas (pesquisa 13 §32). Trata do escoamento dos motores **fora** do próprio
motor: sobre objetos, veículos e outros aviões, sobre a empenagem (reverso) e na entrada do motor (distorção).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | O **jato e a esteira de hélice** são um campo de velocidade e temperatura atrás de cada motor (jato turbulento axissimétrico com decaimento de núcleo e, perto do chão, jato de parede), uma `WindFeature` como as outras | Uma só forma para afetar outros aviões (T1), veículos (T1), objetos e o próprio vento sentido pelo avião de trás |
| 2 | **Efluxo do reverso** como jato dirigido para a frente e para fora pela geometria das cascatas/portas do pacote; quando volta sobre a deriva em baixa velocidade, as faixas do leme veem o escoamento perturbado (pressão dinâmica menor e ângulo mudado) → **perda de eficácia do leme no reverso** emerge | É o motivo dos procedimentos (reverso em idle abaixo de ~70 kt no A320 [verificar FCOM]) |
| 3 | **Momento de arfagem da linha de tração** já é emergente: cada motor aplica o empuxo na sua posição e direção (`TurbofanComponent`, `PropellerComponent`; CODEMAP "Engines, throttles and asymmetric thrust") — nada a fazer além de testar | — |
| 4 | **Distorção de entrada** em vento cruzado e α alto por um índice paramétrico (razão vento cruzado / velocidade na entrada, α da nacele) que reduz a margem de *surge*; acima do limiar dispara o modo *surge* da A1 | O fenômeno que justifica a "decolagem rolando" e os limites de vento cruzado de partida |
| 5 | **Esteira de hélice com efeito solo** (aviões a hélice e, na R1, rotores): a esteira defletida pelo chão muda a sustentação da asa banhada e o empuxo da hélice perto do solo | Completa o modelo de esteira sobre as faixas (`ActuatorDiscWake`) já existente |

Incertezas: coeficientes do jato de parede e da geometria do efluxo do reverso [est]; validação do *blast* pelos
gráficos públicos dos fabricantes (que são o caso de referência).

## 1. O que existe

- Empuxo na posição e na linha de cada motor: `FlightDynamics/Propulsion/TurbofanComponent.cs`, `PropellerComponent.cs`
  (CODEMAP: "each applies its thrust at its own position along its own line"); `B737EngineOutTests`, `A320EngineOutTests`.
- Esteira de hélice nas faixas: `PropellerSlipstream.cs`, `ActuatorDiscWake` (`AeroSurfaceComponent.cs:221, 304, 448`).
- Reversor: `TurbofanComponent` (empuxo reverso, `A320EngineTests.MaximumReverseThrust`).
- Panes de *surge* (A1 §3.3, pendente) e ingestão.
- Campo de vento por `WindFeature` (B5 amostra por ponto).

## 2. Modelo

### 2.1 Jato e esteira no mundo

- Jato turbulento: núcleo potencial de ~5–6 diâmetros, depois U_c/U_j ≈ K·D_e/x (K ≈ 6) e meia-largura crescendo
  linearmente; temperatura com decaimento análogo (Rajaratnam, *Turbulent Jets*, 1976); jato de dois fluxos pelo
  diâmetro equivalente do motor do pacote.
- Perto do chão: o jato toca o solo e vira **jato de parede** com decaimento próprio (Rajaratnam).
- Esteira de hélice: velocidade induzida do disco atuador (a mesma do `ActuatorDiscWake`) com contração e mistura.
- Efeitos:
  - outros aviões (T1) e o próprio avião atrás de outro no táxi: o campo entra no vento amostrado (B5);
  - veículos e objetos (T1): força de arrasto = ½ρ·U²·C_D·A sobre a caixa do objeto; tombamento e deslizamento
    contra o atrito (cones, bagagem, veículos leves);
  - visual: poeira, água, folhas (render, depois do Vulkan; mesmo campo).

### 2.2 Efluxo do reverso

- Direção e vazão do efluxo pelo pacote (cascatas: ângulo para a frente e setores bloqueados; portas pivotantes);
  fração de vazão reversa pela `reverser_pos`.
- O jato reverso vai para a frente e para fora; com velocidade baixa, ele se dobra e parte volta para trás pelo vento
  relativo, atingindo a fuselagem e a deriva (**reingestão** e **cegamento do leme**).
- Faixas da deriva e do leme amostram o campo (B5): q̄ local e ângulo de escoamento mudam → perda de força do leme;
  reingestão de gás quente → aumento de EGT e risco de *surge* (A1).

### 2.3 Distorção de entrada

- Índice DC = f(V_cruzado/V_entrada, α_nacele, β); margem de *surge* reduzida em proporção [est].
- Abaixo de 20–30 kt com vento cruzado forte e potência alta: distorção alta → possível *surge* (A1) ou flutuação de
  N1/EGT; acima, desaparece (a entrada "vê" o escoamento alinhado).

### 2.4 Esteira de hélice e efeito solo

- A esteira contraída pelo disco é defletida pelo plano de imagem do chão (método das imagens); a sustentação da asa
  banhada e o empuxo da hélice mudam perto do solo [est; mesma estrutura do efeito solo de rotor da R1].

## 3. Entradas e saídas, dependências, frequência

- **Barramento:** `engines.N.blast_ref_mps` (diagnóstico), `aero.<fin>.reverser_blanking` (fração de pressão dinâmica
  perdida), `engines.N.inlet_distortion`; o campo no `WeatherSnapshot`/mundo para a T1.
- **Dependências:** `FlightDynamics` (motores publicam fonte de jato; leme amostra), `Environment` (`JetBlastField`),
  `Simulation` (fontes de todas as entidades; objetos e veículos da T1). Nenhuma aresta nova.
- **Frequência:** campo de jato reconstruído a 10 Hz (a potência muda devagar); amostragem por passo.

## 4. Limites de validade

- Jato livre e de parede autossemelhantes; sem interação jato–jato complexa nem efeito de vento cruzado forte sobre o
  jato além da advecção.
- Reverso e distorção paramétricos, calibrados por tendência.

## 5. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `ThrustLinePitchIsEmergent` | `tests/WingSim.Tests/Propulsion/ThrustLineTests.cs` | motores sob a asa: aplicar TOGA em voo nivelado trimado dá momento de nariz para cima = T·Δz ±1 % (verificação do que já existe) |
| `JetBlastContoursMatchTheAirbusChart` | `Propulsion/JetBlastTests.cs` | A320, contornos de velocidade de 35/50/65 mph em idle, *breakaway* e decolagem: distâncias atrás do avião dentro de ±15 % dos gráficos do *A320 Aircraft Characteristics – Airport and Maintenance Planning*, seção de velocidades e temperaturas de exaustão (§6 [verificar seção na Rev. 44]) |
| `BlastMovesObjects` | idem | um carrinho de bagagem de massa conhecida a 50 m atrás em *breakaway*: força de arrasto pela fórmula e deslocamento quando excede o atrito |
| `ReverseBlanksTheRudderAtLowSpeed` | `Propulsion/ReverserTests.cs` | reverso máximo: momento de guinada disponível do leme cai abaixo de ~60 kt [est] e quase não muda acima de 100 kt |
| `CrosswindRaisesInletDistortion` | `Propulsion/InletDistortionTests.cs` | 30 kt de vento cruzado, TOGA parado: índice acima do limiar e *surge* possível; rolando a 40 kt: abaixo |
| `PropwashGroundEffect` | `Propulsion/PropwashTests.cs` | turboélice (o T56 do banco, `Fixtures/Propulsion`; o P-3C está na *tag* `aircraft-archive-2026-10-15`) perto do solo: tendência de sustentação/empuxo pela imagem (CT&M) |

## 6. Prioridade, custo, arquivos

- **Prioridade:** P2 (jato no mundo junto com a T1; reverso e distorção depois da B5).
- **Esforço:** jato e efeitos ~4 dias; reverso ~3 dias; distorção ~2 dias; esteira com solo ~2 dias; testes ~2 dias.
- **CPU:** campo de jato por ponto < 0,1 µs × fontes próximas; objetos da T1 por fonte com culling.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Environment/Weather/JetBlastField.cs` (novo) | jato livre/de parede, esteira de hélice, como `WindFeature` |
| `src/WingSim.FlightDynamics/Propulsion/TurbofanComponent.cs`, `PropellerComponent.cs` | fonte de jato publicada; efluxo do reverso; índice de distorção |
| `src/WingSim.FlightDynamics/Aerodynamics/AeroSurfaceComponent.cs` | amostra do efluxo nas faixas (via B5) |
| `src/WingSim.Simulation/` | fontes de todas as entidades; força sobre objetos da T1 |
| pacotes | geometria do reverso, diâmetros do jato |
| documentos | CODEMAP (engines), README do FlightDynamics, doc 10 §3.8 |
