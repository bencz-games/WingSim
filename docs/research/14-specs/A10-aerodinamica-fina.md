# A10 — Aerodinâmica fina: Reynolds nas polares, vórtice do *chine* da nacele e validação do arrasto de onda e do trem

Frente ★ A10 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15)
(§1.1 da pesquisa 13). O modelo de faixas (`AeroSurfaceComponent` + `AirfoilModel`) e os corpos (`AeroBodyComponent`)
já são calibrados para o A320 e o 737 nos pontos de ensaio.

A A10 acrescenta o que **muda com a condição de voo** e que a calibração num ponto esconde:
- o número de Reynolds no arrasto de perfil, no arrasto dos corpos e no C_L,max;
- o vórtice do *chine* da nacele e a interferência nacele–asa no estol;
- a validação independente do arrasto de onda (M 0,74–0,82) e do incremento de arrasto do trem baixado.

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Reynolds por faixa e por corpo:** Re = ρ·V·c/μ, com μ de Sutherland. A viscosidade já é calculada (`StandardAtmosphere`), mas nenhum código aerodinâmico a usa | Entre FL250 e FL390, a M 0,78, o Re da corda média do A320 cai cerca de 40 % [est pela atmosfera padrão]. O atrito de placa turbulenta sobe ~5 % e o arrasto de perfil sobe junto. Hoje o `cd0` é constante, calibrado num só ponto (FL350, M 0,78) |
| 2 | **Atrito pela placa plana turbulenta** de Prandtl–Schlichting, c_f = 0,455/(log₁₀ Re)^2,58, com o fator de forma fixo. O `cd0` do pacote vira o valor no **Re de referência declarado** pelo pacote, e só a razão c_f(Re)/c_f(Re_ref) entra | Método padrão de estimativa de arrasto (Raymer cap. 12; Torenbeek; DATCOM 4.1.5.1). Os testes de cruzeiro de hoje continuam exatos no ponto de calibração por construção |
| 3 | **C_L,max(Re):** acréscimo logarítmico até a saturação, pela família do aerofólio: dados de Abbott & von Doenhoff (*Theory of Wing Sections*, 1959; NACA TR-824) para seções da série 6. Para asas com hipersustentadores, a tendência de Rudolph (NASA CR-4746, 1996). O C_L,max do pacote vira o valor no Re do seu ensaio | O C_L,max sobe com Re até ~10–20 milhões e satura. A VS1g a 2 000 m e a 0 m difere por isso, além da densidade |
| 4 | **Vórtice do *chine* (*strake*) da nacele:** acima de um α de início e com os *slats* abertos, um vórtice concentrado nasce no *chine*, passa sobre o extradorso atrás e por dentro da nacele e **atrasa a separação** nas faixas que atravessa (ΔC_l,max local e Δα de estol). Sem o *chine* (pane, gelo), o estol começa na faixa do recorte do *slat* atrás do *pylon* | É o mecanismo descrito por Rudolph (NASA CR-4746, cap. sobre interferência da nacele), o motivo do *chine* do 737 (-300 em diante) e do A320 com CFM56. O recorte do *slat* já existe no pacote do A320 (*slats* de 2,15–5,39 m e 6,07–16,26 m, com a nacele em 5,62 m) |
| 5 | **Validação independente** do arrasto de onda e do trem, contra dados que não entraram na calibração. Se o modelo falhar, ajustam-se os parâmetros de seção (`kornFactor`, `thickness`) e o `dragArea` do trem, com a fonte nova | A calibração de hoje usa o alcance específico num Mach. A subida do arrasto entre M 0,74 e 0,82 e o trem não têm teste próprio |

Incertezas:
- **Re de referência de cada valor do pacote.** O A320 e o 737 precisam declarar em que condição cada `cd0` e cada
  `clMax` foram calibrados (os comentários do `flight_model.json` dizem o teste; o Re sai dele).
- **Magnitude do vórtice do *chine*.** Rudolph dá a ordem de grandeza (alguns % do C_L,max com *slats*)
  [verificar o número e a figura]. O ajuste fino vem da diferença de VS1g com e sem *chine* quando houver dado.
  Sem dado, fica a ordem de grandeza marcada [est].
- **Dados de subida de arrasto.** Para o A320 e o 737 não há polar pública completa. Candidatos: Obert,
  *Aerodynamic Design of Transport Aircraft* (2009), curvas típicas; as tabelas de cruzeiro do FCOM (uso privado)
  [verificar]; o modelo do 737 do JSBSim, só como comparação.

## 1. O que existe (lido no código em 2026-10-15)

- **`AirfoilModel.Evaluate`:**
  - inclinação por DATCOM (Helmbold–Diederich) com Prandtl–Glauert no Mach normal;
  - C_L,max com fator de Mach (`ClMaxMach`), *flaps* (teoria do aerofólio fino), Fowler e *slats* (`LeadingEdgeClMax`);
  - joelho e estol suaves, placa plana separada, Goman–Khrabrov (atraso, histerese);
  - arrasto = perfil (`Cd0 + CdLift·cl²`) + induzido (efeito solo) + onda (Korn + lei de Lock) + *flap* + *spoiler*;
  - *Mach tuck* e perda transônica de inclinação;
  - **nenhum termo de Reynolds.**
- **`AeroSurfaceComponent`:**
  - faixas com teoria do enflechamento simples, Schrenk, *carry-over* do corpo (NACA TR-1307), *sidewash* do corpo,
    correção antissimétrica de linha sustentadora, *downwash* com atraso e imagem do solo, efetividade aeroelástica
    estática, *slipstream*, *buffet* de Mabey.
- **`AeroBodyComponent`:** arrasto axial e cruzado constantes, momento de Munk, força normal de anel da nacele com
  *carry-over*. **Sem vórtice de *chine*.**
- **Trem:** `LandingGearDefinition.DragArea` (área de placa plana × posição). A320: nariz 0,4 m², principais 1,1 m²
  cada [comentário do pacote].
- **Viscosidade:** `StandardAtmosphere` calcula μ por Sutherland em toda amostra (`AtmosphereSample.DynamicViscosity`);
  a pesquisa 13 marca "Viscosidade 🟡: sem uso aerodinâmico".

## 2. Fontes

| Fonte | Uso |
|---|---|
| Abbott & von Doenhoff 1959; NACA TR-824 (Abbott, von Doenhoff & Stivers 1945) | c_l,max × Re por seção |
| Rudolph, *High-Lift Systems on Commercial Subsonic Airliners*, NASA CR-4746 (1996) | *chine* da nacele, recorte do *slat*, tendência de Re em asas com hipersustentadores |
| DATCOM 4.1.5.1, Raymer cap. 12, Torenbeek | atrito, fator de forma, arrasto dos corpos |
| ESDU 79015 (pago, citado), Torenbeek cap. sobre trem; *Airplane Aerodynamics and Performance* (Roskam & Lan) | arrasto do trem |
| Obert 2009; Boeing D6-1420 *Jet Transport Performance Methods* [verificar a disponibilidade] | subida de arrasto com Mach e correção de Re no cruzeiro |
| A320 AC / FCOM (uso privado) e D6-38A004 (737) | conferência de VS1g e do cruzeiro em várias altitudes |

## 3. Modelo

### 3.1 Reynolds

- **Por faixa:** Re_i = ρ·|V_p|·c_i/μ, com a velocidade e a corda normais ao vão que a faixa já usa, e por corpo com o
  comprimento. É uma multiplicação por faixa e por passo.
- **Arrasto de perfil:** cd0_i(Re) = cd0·c_f(Re_i)/c_f(Re_ref). O `CdLift·cl²` fica como está: é a parte de pressão,
  que depende pouco de Re.
- **Transição:** asas de transporte são turbulentas quase desde o bordo de ataque no cruzeiro. A fórmula turbulenta
  vale para todo o envelope de um jato; o aviso de validade fica no §5.
- **Corpos:** `AxialDrag` vira o valor no Re_ref do corpo, com a mesma razão de c_f no comprimento.
- **C_L,max:** clmax(Re) = clmax_ref·[1 + k·log₁₀(Re/Re_ref)], limitado entre 0,9 e 1,08 do valor de referência
  [est; o k vem da família do aerofólio e dos dados de Abbott e Rudolph].
  - A faixa vai de ~3 a ~40 milhões; acima, satura.
  - Entra no `clMax` do `AirfoilModel` antes do fator de Mach.
- **Pacote:** cada superfície e cada corpo declaram `reynoldsReference` (Re ou a condição: altitude, Mach, massa), com
  a fonte. Sem a declaração, o pacote não carrega se a superfície tiver `reynoldsEffects: true` (padrão: ligado). A
  regra é "dado explícito", como no resto do pacote.

### 3.2 Vórtice do *chine* e interferência nacele–asa

- **Geometria** (dado do pacote, no `aero.body` da nacele):
  - posição e orientação do *chine*;
  - faixas da asa que o vórtice atravessa (por geometria: a trajetória do vórtice sobe e segue o escoamento local do
    extradorso; aproximação em linha reta a partir do *chine*, com deriva pelo *sidewash* do corpo).
- **Intensidade:**
  - Γ ∝ V·h_chine·sin(α_local − α_início) acima de α_início;
  - só com *slats* abertos (com os *slats* fechados, o vórtice não se forma limpo e a nacele não é a primeira a
    estolar);
  - satura num α próximo do estol.
- **Efeito nas faixas atravessadas:** ΔC_l,max = K_v·Γ/(V·c) e um atraso na separação (o `alphaStall` sobe por
  Δα = ΔC_l,max/slope). K_v [est, Rudolph].
- **O recorte do *slat*** atrás do *pylon* (faixas sem `slat` no pacote) é a primeira região a estolar sem o vórtice;
  com ele, a primeira separação vai para outra parte da asa, como no avião real.
- **Pane:** `failures.aero.nacelle_chine.N` (perda do *chine*). O gelo no *chine* fica com a C.
- **Saída:** `aero.wing.stall_origin` (a faixa onde a separação começou), para os testes e a E3 (instrutor).

### 3.3 Arrasto de onda e do trem: validação

- **Onda:** com o modelo calibrado no cruzeiro, medir o C_D(M) a C_L constante entre M 0,70 e 0,84.
  - Comparar a subida de arrasto com as fontes do §2; o M_dd (ΔC_D = 0,002 sobre o mínimo) tem que bater.
  - Se não bater, ajustar `kornFactor` e `thickness` com a fonte nova, e repetir os testes de cruzeiro.
- **Trem:** ΔC_D do trem baixado contra ESDU 79015 / Torenbeek, na ordem de grandeza do tipo de trem.
  - O efeito no avião: o N1 de aproximação estabilizada com trem e *flaps* de pouso contra os dados de aproximação
    (FCOM, uso privado; o D6-38A004 tem o empuxo de aproximação do 737 [verificar]).
  - A interferência do trem com os *flaps* (o trem baixado muda o escoamento sob a asa) fica fora; é um aviso do §5.

## 4. Entradas e saídas, dependências, frequência

- **Entradas:** as de hoje; μ da atmosfera (já na `AtmosphereSample`).
- **Saídas novas:**
  - `aero.<surface>.reynolds_mac` (Re na corda média);
  - `aero.wing.stall_origin`;
  - `aero.nacelle.N.chine_vortex` (Γ normalizado), para a E3 e os testes.
- **Pacote:** `reynoldsReference` por superfície e corpo; `chine` na nacele; o aerofólio ganha `clMaxReynoldsSlope`
  (o k).
- **Dependências:** nenhuma aresta nova. Tudo em `FlightDynamics/Aerodynamics` e `Packages`.
- **Frequência:** por passo e por faixa, como hoje (custo: um logaritmo e uma divisão por faixa; cache de c_f por
  faixa atualizado a 10 Hz, porque o Re muda devagar).

## 5. Limites de validade

- Atrito turbulento: não modela a transição laminar. Para o A320 e o 737, a laminaridade é marginal; num pacote com
  asa laminar (planadores, aviação geral) entraria um modelo de transição (fora desta frente).
- O C_L,max(Re) logarítmico é uma tendência; perto de α alto e com hipersustentadores multielemento, o efeito de Re pode
  ser não monotônico (Rudolph). O limite de 0,9–1,08 evita extrapolação.
- O vórtice do *chine* em linha reta não sente a interação com o *slat* nem a esteira do *pylon*: dá a ordem de
  grandeza do ganho e a mudança do ponto de início do estol.
- Arrasto do trem como placa plana: sem interferência com os *flaps* e sem dependência da abertura das portas.

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `FlatPlateFrictionMatchesPrandtlSchlichting` | `Aerodynamics/ReynoldsTests.cs` | c_f a 1e6, 1e7 e 1e8 = fórmula a 1e-9; μ de Sutherland = tabela do US-1976 a 0,1 % |
| `CalibrationPointIsUnchanged` | `A320*`, `B737*` | os testes de cruzeiro, decolagem, estol e pouso continuam dentro das tolerâncias de hoje (no Re de referência a mudança é zero por construção) |
| `ProfileDragRisesWithAltitude` | `A320/A320ClimbCruiseDescentTests.cs` | o arrasto de perfil a M 0,78 de FL290 a FL390 sobe na ordem da razão de c_f (≈ 4–6 % [est]); o alcance específico em várias altitudes contra a fonte do §2 [verificar] |
| `ClMaxGrowsWithReynoldsAndSaturates` | `Aerodynamics/ReynoldsTests.cs` | seção da série 6: c_l,max(Re) dentro da curva de Abbott & von Doenhoff a ±0,03 entre 3e6 e 9e6; saturação acima |
| `StallSpeedVersusAltitude` | `A320/A320FlightTests.cs` (junto do estol do A320 de hoje) | VS1g ao nível do mar e a 10 000 ft com a mesma massa: a diferença de EAS cai na direção certa (Re menor, C_L,max menor) e na ordem de 1 % [est] |
| `ChineVortexDelaysTheStallBehindTheNacelle` | `Aerodynamics/NacelleChineTests.cs` | com os *slats* abertos, o estol começa fora do recorte do *slat* com o *chine* e dentro dele sem o *chine*; o C_L,max do avião cai alguns % sem o *chine* (a ordem de Rudolph) |
| `DragRiseMatchesTheReference` | `Aerodynamics/WaveDragTests.cs` | C_D(M) a C_L de cruzeiro: o M_dd (ΔC_D = 0,002) a ±0,01 da fonte; a subida até M 0,82 na forma da fonte |
| `GearDragIncrement` | `A320/A320ApproachTests.cs` (novo) | ΔC_D do trem na ordem do ESDU 79015/Torenbeek; o N1 de aproximação estabilizada com trem e *flaps* FULL contra os dados [verificar a fonte] |
| `AeroStillAllocatesNothing` | `AllocationAssert` | 0 bytes por passo |

## 7. Prioridade e custo

- **Prioridade:** P3 no bloco 10, intercalada. Não bloqueia nada. Vem antes da D (QTG), que mede as polares em várias
  condições, e da S2 (torção → α local), que muda as mesmas faixas.
- **Esforço:**
  - Reynolds em faixas e corpos, com o Re de referência nos dois pacotes: 2 dias;
  - C_L,max(Re): 1 dia;
  - vórtice do *chine* e origem do estol: 3 dias;
  - validação de onda e trem (com a busca de dados): 3 dias;
  - recalibração e testes: 2 dias.
- **CPU:** + < 0,1 µs por faixa e passo (c_f em cache a 10 Hz).

## 8. Arquivos que mudam

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/Aerodynamics/AirfoilModel.cs` | c_f(Re), C_L,max(Re); `AirfoilDefinition.ClMaxReynoldsSlope` |
| `src/WingSim.FlightDynamics/Aerodynamics/AeroSurfaceComponent.cs` | Re por faixa; Δ de estol do vórtice; `stall_origin`; `reynoldsReference` |
| `src/WingSim.FlightDynamics/Aerodynamics/AeroBodyComponent.cs` | Re do corpo; geometria e intensidade do *chine*; a pane |
| `data/aircraft/a320-214/flight_model.json`, `data/aircraft/b737-max8/flight_model.json` | `reynoldsReference` por superfície e corpo; o *chine* das naceles; recalibração se a validação de onda ou de trem pedir, com a fonte |
| testes | §6 |
| documentos | `docs/CODEMAP.md` (aerodinâmica), README da FlightDynamics e dos pacotes, `docs/AIRCRAFT_PACKAGES.md` (campos novos), pesquisa 13 (§1.1, §2 viscosidade), pesquisa 01 se a calibração mudar |
