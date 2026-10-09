# 04 — Estruturas flexíveis, aeroelasticidade, trem de pouso e dano (737 MAX 8)

Relatório de pesquisa para o WingSim. Escopo: substituir o `WingFlexPlaceholder` por um modelo estrutural
de verdade (`structure.beam`), fechar o laço aeroelástico com a teoria de faixas, refazer o trem de pouso
(óleo-pneumático, pneu, roda, freio, anti-skid, autobrake, direção) e estruturar colisão e dano.

**Legenda de confiança dos números:**
- **[pub]**: valor publicado (regulamento, TCDS, NASA/NACA, fabricante), com fonte na seção 8.
- **[est]**: estimativa de engenharia minha, com a derivação ou o modelo indicados. Para dados de projeto
  da Boeing (EI, GJ, frequências do GVT) não existe fonte pública. Os números [est] foram calibrados
  num modelo FE de 10 elementos que rodei (seção 1.3) e devem ser tratados como ±30%.
- **[verificar]**: valor amplamente citado no meio operacional (FCOM/FCTM) que não consegui confirmar em
  fonte aberta nesta pesquisa. Serve como default razoável, mas precisa de conferência.

---

## 0. Resumo executivo

1. **Asa:** viga Euler–Bernoulli + torção (10 elementos de Hermite, alinhados 1:1 com os 10 segmentos
   de bone), com motor, pylon e trem como massas concentradas com offset, e combustível distribuído.
   Redução modal (4 a 6 modos) integrada com **discretização exata ZOH** (*zero-order hold*, matriz de
   transição 2×2 por modo, incondicionalmente estável e sem alocação). Acoplamento **particionado
   escalonado** com o RK4 de 240 Hz: as cargas das faixas do passo anterior entram nos modos, e as
   deformações do passo atual entram nas faixas. Números-alvo [est]: 1º modo de flexão entre 2,2 e
   2,9 Hz (tanque cheio → vazio), deflexão de ponta de 0,6 a 0,9 m a 1 g e de 1,7 a 2,1 m a 2,5 g
   (relativas à forma no solo), e queda (droop) no solo de 5 a 10 cm.
2. **Duas correções à documentação atual:** o motor do MAX é o LEAP-1B, com **2.780 kg secos [pub]**
   (~3,9 a 4,4 t instalado com nacele, reversor e pylon [est]), e não os ~2,4 t do CFM56-7 citados em
   `AEROELASTICITY.md`. Além disso, "1–2 m na ponta em cruzeiro" está alto para um 737: a faixa correta
   é ~0,6 a 0,9 m.
3. **Realimentação aeroelástica:** incidência elástica na direção do escoamento
   `Δα = φ·cosΛ − w′·sinΛ` (o termo de enflechamento domina!), mais a velocidade de *plunge*
   `−ẇ/V`, que dá o amortecimento aerodinâmico de 4 a 8%, e a rotação da normal pela inclinação `w′`.
   A eficácia do aileron cai para ~0,5 em VMO e a reversão fica em ~550 a 600 KEAS [est], acima de
   1,15·VD, como a regra 25.629 exige. É preciso compensar a torção de gabarito (jig twist) para não
   desajustar os testes de voo.
4. **Trem (P0):** (a) trocar o atrito `tanh(v/0,25)` por um **estado de deflexão do pneu (bristle /
   comprimento de relaxação)**. Hoje a aeronave estacionada com freio "escorrega" devagar. O JSBSim
   resolve isso com multiplicadores de Lagrange (PGS). (b) Pôr uma **mola de pneu em série** com o
   amortecedor e massa não suspensa, o que elimina o pico de amortecimento no primeiro contato.
   (c) Dar **dinâmica de roda** (inércia, torque de freio, *spin-up*) com integração implícita.
   (d) Anti-skid e autobrake como controladores data-driven.
5. **Dano:** sobrecarga pelo **momento fletor na raiz** em relação ao envelope limite (e não só por nz),
   tail skid com cartucho esmagável, critérios de pouso duro de 10 ft/s e 6 ft/s (25.473 [pub]) e
   12 ft/s de reserva (25.723), e cargas de crash pela 25.561.

---

## 1. Modelo estrutural da asa

### 1.1 Geometria e o que é "a viga"

- Semi-asa estrutural: do lado da fuselagem (SOB, |y| = 1,95 m) até a raiz do winglet (|y| = 16,95 m),
  com L = 15 m. O caixão central (|y| < 1,95 m) é tratado como rígido e fica dentro do corpo rígido. As
  faixas aerodinâmicas com |y| < 1,95 m carregam direto o corpo.
- **Eixo elástico (EA):** entre a longarina dianteira (~15 a 17% da corda) e a traseira (~60 a 65%). Para
  o 737, use o EA a **~38% da corda estrutural** [est]. O EA é enflechado. O enflechamento de 1/4 de
  corda do 737 é de 25° [pub, dado amplamente publicado da família]. Os bones `wing_X_00…09` já
  correm ao longo dele, então **nó FE i = cabeça do bone i**. São 10 elementos de 1,5 m, e o winglet
  fica rígido no nó 10.
- Graus de liberdade por nó: `w` (flexão para fora do plano, positivo para cima), `θ = dw/ds` e `φ`
  (torção em torno do EA, positivo bordo de ataque para cima). São 33 GDL, e 30 depois de engastar a raiz.
  A flexão no plano (lead-lag) fica de fora: tem frequência alta (~8 a 12 Hz [est]) e efeito visual e
  de pilotagem desprezíveis.

### 1.2 Propriedades por estação (proposta calibrada [est])

Distribuições paramétricas, usando o afilamento da corda estrutural `t(η) = c(η)/c_raiz`, com c de
6,91 m na raiz a 1,60 m na ponta:

```
EI(η) = 4,0e8 · t^4,5   N·m²       GJ(η) = 3,0e8 · t^4,0   N·m²
m_estr(η) ∝ t^1,6  (3.600 kg por semi-asa fora do SOB: caixão, bordos, superfícies, sistemas)
m_comb(η) ∝ t^2,0  para η < 0,80 (tanque principal 3.900 kg/lado, conforme flight_model.json)
I_θ(η) = m(η) · (0,25·c)²  (inércia torcional por metro)
```

| elem | y_meio (m) | c (m) | EI (N·m²) | GJ (N·m²) | m_estr (kg/m) | m_comb cheio (kg/m) |
|-----:|-----:|-----:|-----:|-----:|-----:|-----:|
| 0 | 2,70 | 6,64 | 3,4e8 | 2,6e8 | 461 | 588 |
| 1 | 4,20 | 6,11 | 2,3e8 | 1,8e8 | 403 | 498 |
| 2 | 5,70 | 5,58 | 1,5e8 | 1,3e8 | 349 | 415 |
| 3 | 7,20 | 5,05 | 9,8e7 | 8,6e7 | 297 | 340 |
| 4 | 8,70 | 4,52 | 5,9e7 | 5,5e7 | 249 | 272 |
| 5 | 10,20 | 3,99 | 3,4e7 | 3,3e7 | 204 | 212 |
| 6 | 11,70 | 3,46 | 1,8e7 | 1,9e7 | 162 | 159 |
| 7 | 13,20 | 2,93 | 8,4e6 | 9,7e6 | 124 | 114 |
| 8 | 14,70 | 2,40 | 3,4e6 | 4,3e6 | 90 | 0 |
| 9 | 16,20 | 1,87 | 1,1e6 | 1,6e6 | 60 | 0 |

Massas concentradas:

| item | |y| (m) | offset ao EA | massa | observações |
|---|---|---|---|---|
| LEAP-1B seco | 5,03 | ~2,9 m à frente, ~1,5 m abaixo | **2.780 kg [pub]** | fan de 176 cm [pub] |
| nacele + reversor + pylon | 5,03 | idem | ~1.100 a 1.600 kg [est] | total de **~4,2 t** por lado no modelo |
| inércia de arfagem do motor em torno do ponto de fixação | | | I ≈ m·(0,7 m)² | define o modo "engine pitch" |
| trem principal (quando recolhido) | ~2,8 | atrás do EA | ~900 a 1.100 kg [est] | estendido, transmite a reação do solo para a asa perto da raiz |
| winglet split-tip | 16,95 | | ~100 a 150 kg [est] | rígido |

Verificação de ordem de grandeza (por que EI_raiz ≈ 4e8): o momento na raiz a 1 g no MTOW é
≈ 1,6 MN·m (sustentação de ~343 kN no centróide de Schrenk a ~6,3 m, menos o alívio de ~0,5 MN·m do
motor, do combustível e da estrutura). A 2,5 g, sem alívio, chega a ~4,1 MN·m. Com uma caixa de 0,65 m
de altura e tensão limite de ~300 MPa no extradorso (Al 7xxx), `I = M·(h/2)/σ ≈ 5e-3 m⁴`, o que dá
`EI ≈ 3,7e8 N·m²`. A fórmula de viga de "tensão uniforme" dá
`w_tip ≈ (ε/(h/2))·L²/2 ≈ 1,9 m` no limite, o que bate com o modelo FE abaixo.

### 1.3 Resultados do modelo FE de referência [est]

Rodei este modelo (Hermite + torção linear, massa consistente, motor como massa com offset e o
acoplamento flexão-torção pelo offset) para calibrar:

| caso | resultado |
|---|---|
| 1º modo de flexão (cantilever no SOB), tanque vazio / meio / cheio | **2,85 / 2,59 / 2,38 Hz** |
| 2º modo (flexão + arfagem do motor) | ~5,8 a 6,1 Hz |
| 2ª flexão | ~7,3 a 8,9 Hz |
| 1º modo dominado por torção | ~13 a 17 Hz |
| deflexão de ponta, MTOW 1 g (82,2 t, tanques de asa cheios) | **0,74 m** (inclinação na ponta 6°) |
| deflexão de ponta, MTOW 2,5 g | **1,86 m** |
| deflexão de ponta, 60 t 1 g, 1 t de combustível na asa | 0,54 m |
| droop no solo (a 70 t, reação do trem em y = 2,82), tanque vazio / cheio | **−55 / −93 mm** |

- Modos livre-livre (simétricos, com a fuselagem participando) ficam ~10 a 20% acima dos valores
  cantilever. Os antissimétricos ficam perto deles, por causa da inércia de rolamento.
- **O placeholder atual usa 1,6 Hz**, o que provavelmente está baixo. Recomendo um alvo de **2,0 a
  3,0 Hz** para o 1º modo simétrico, dependendo do combustível. Não há GVT público do 737. A ordem de
  grandeza é coerente com narrowbodies e com a escala de bimotores widebody, que ficam em ~1 a 1,5 Hz
  com o dobro da envergadura.
- **O alívio de inércia é forte:** combustível e motor reduzem o momento na raiz em ~20 a 25% a 1 g. Por
  isso o caso crítico de flexão em voo costuma ser **MZFW com tanques de asa vazios** e não o MTOW. Isso
  precisa aparecer no modelo de dano (seção 5).

### 1.4 Amortecimento

| fonte | ζ do 1º modo de flexão |
|---|---|
| estrutural (metálica, juntas rebitadas) | 1 a 2% [est, valor clássico de literatura] |
| aerodinâmico, quase-estacionário (`c = ½ρV a ∫cφ²dy`) | ~4% em FL350 e M0,78; ~8% a 250 kt no nível do mar [est, calculado] |
| total em voo | **5 a 10%**; no solo, só ~1,5 a 2% (a asa "balança" mais no táxi e no toque) |

Esse amortecimento não deve ser constante: o termo aerodinâmico deve **emergir** da realimentação de
`ẇ` nas faixas (seção 2.1). O estrutural fica como `ζ_s` modal. O `Damping = 0,12` do placeholder é
plausível em voo e alto no solo.

### 1.5 Discretização e redução modal

1. **Montagem (ao carregar e quando a massa de combustível da asa varia > 2%):**
   - viga de Hermite cúbica (4×4 por elemento) e torção linear (2×2), com massa consistente;
   - massa concentrada com offset `d = (dx, dz)` ao EA, via transformação `T`:
     `w_massa = w + dx·φ` e `M += m·TᵀT`, mais a inércia própria;
   - `K u = ω² M u` resolvido com Cholesky de M + tridiagonalização de Householder + QL implícito
     (tred2/tql2) em buffers pré-alocados de 30×30. Custo < 1 ms, então pode rodar fora do loop quente
     ou em PreStep sem alocar;
   - guardar Φ (normalizada pela massa: `ΦᵀMΦ = I`), ω_k e os n primeiros modos. Recomendo **4 a 6
     modos, todos < 20 Hz**, de modo que `ω·dt ≤ 0,5` a 240 Hz.
2. **Correção estática residual (mode-acceleration):** a deformação estática dos modos descartados é
   `u_res = (K⁻¹ − Σ_k φ_kφ_kᵀ/ω_k²)·F`. Ela é pequena aqui, mas melhora twist e inclinação na ponta
   sem custo dinâmico. Fica em P1.
3. **Troca de base quando o combustível muda:** `u = Φ_old q` e `q_new = Φ_newᵀ M_new u`. Faça o mesmo
   com `q̇`. É contínuo e não gera transientes.

### 1.6 Integração em tempo real a 240 Hz

Por modo: `q̈ + 2ζω q̇ + ω² q = Q(t)` (com massa normalizada, Q é a força generalizada).

**Recomendado: discretização exata com retentor de ordem zero (ZOH).** Com Q constante no passo:

```
[q; q̇]_{n+1} = A·[q; q̇]_n + B·Q_n          (A 2×2 e B 2×1 pré-calculados por modo a partir de ω, ζ, dt)
A = e^{F·dt},  F = [[0, 1], [−ω², −2ζω]],  B = F⁻¹(A − I)·[0; 1]
```

- É exato para Q constante, incondicionalmente estável e sem dissipação numérica. Não depende de
  `ω·dt` (vale até para modos de 100 Hz). Custa 6 multiplicações por modo.
- Alternativas: Newmark de aceleração média (β = ¼, γ = ½), incondicionalmente estável para sistema
  linear, ou HHT-α (α ≈ −0,05) se quiser integrar a FE completa sem redução modal e amortecer numericamente
  os modos altos. Nesse caso, pré-fatorar `K + γ/(βdt)·C + 1/(βdt²)·M` (30×30) na montagem.
- **Não use Euler explícito/semi-implícito** para modos de torção (`ω·dt ≈ 0,4`): dá erro de fase e
  margem pequena.

**Esquema de acoplamento com o RK4 (particionado escalonado, CSS):**

```
PreStep(n):
   Q_n = Φᵀ · F_n            F_n = cargas das faixas (1º estágio do passo n−1) + trem + motor + inércia
   [q, q̇]_{n+1} = A[q, q̇]_n + B Q_n          (modos avançam)
   u = Φ q_{n+1};  u̇ = Φ q̇_{n+1}            (w, θ, φ por nó)
   escreve nas faixas da asa: Δα_i, ẇ_i, Δnormal_i  (spans pré-alocados, sem passar pelo barramento)
RK4 (4× AddLoads): aero usa a deformação fixa do passo → as cargas incluem os efeitos elásticos
PostStep(n): publica os bones, momentos na raiz e eventos de sobrecarga
```

- O atraso de 1 passo (4,17 ms) é ~4° de fase a 2,5 Hz e ~20° a 13 Hz (modo de torção). É aceitável
  porque o amortecimento aerodinâmico do termo `ẇ` entra com a velocidade do **mesmo** passo. O critério
  de estabilidade do termo explícito é `c_gen·dt/M_gen ≈ 0,006 ≪ 2`.
- Opção monolítica (P2): estender `RigidBodyIntegrator` com estados auxiliares genéricos
  (`IAuxiliaryState`: q, q̇ dos modos, deflexões de pneu e velocidade das rodas), integrados nos mesmos
  4 estágios. É mais "correto", mas muda o contrato de `IForceModel`. Só vale a pena se aparecerem
  artefatos.

### 1.7 Forma de referência (gabarito × solo × voo)

O `.glb` representa a forma **no solo** (0 g, conforme o placeholder). Defina a **forma de gabarito
(jig)** como a forma descarregada: `u_jig = 0`. A forma no solo vira `u_solo` (droop de −5 a −10 cm).
Os bones devem mostrar `u − u_solo,ref`, com `u_solo,ref` calculado no carregamento para a massa de
referência do modelo 3D. Assim, a malha não "pula" ao carregar.

---

## 2. Acoplamento aeroelástico

### 2.1 Do estrutural para as faixas

Para a faixa i com coordenada de envergadura s_i no EA, interpole `w, θ, φ` com as funções de forma de
Hermite (são as mesmas do elemento):

1. **Incidência elástica no sentido do escoamento** (asa enflechada, Λ = enflechamento do EA):
   `Δα_i = φ(s_i)·cosΛ − θ(s_i)·sinΛ`
   O segundo termo é o **"bending-torsion coupling" geométrico** de asas enflechadas: flexão para cima
   gera washout. No caso de 1 g no MTOW do modelo, a inclinação na ponta é de 6°, e `sin25°·6° ≈ 2,5°`
   de washout. Ele **domina** a perda de eficácia do aileron e o alívio passivo de cargas.
2. **Velocidade de plunge:** some à velocidade local da faixa `−ẇ_i·n̂_i` (velocidade da estrutura
   vista pelo ar). Isso gera o amortecimento aerodinâmico do modo e o alívio de rajada dinâmico.
   Velocidade de torção: o termo `φ̇·(x_EA − x_3/4c)` é pequeno e entra só em P2.
3. **Rotação da normal** (diedro elástico): gire `_up[i]` e `_span[i]` pela inclinação `θ` em torno do
   eixo da corda. Isso muda a direção da sustentação (cosseno de 6° = −0,5% de sustentação vertical
   na ponta), o efeito diedro (Clβ) e o braço de rolamento (pequeno).
4. **Translação** da faixa (posição para o momento `r × f`): w de 0,7 m na ponta muda pouco os
   momentos. Inclua só se for barato (é: `pos_i += w·n̂`).

**Hook proposto em `AeroSurfaceComponent`** (sem alocação, sem barramento):

```csharp
public interface IElasticSurface
{
    int StripCount { get; }
    ReadOnlySpan<double> StripSpanCoordinates { get; }   // já existe
    ReadOnlySpan<bool> StripIsLeft { get; }              // já existe
    ReadOnlySpan<Vec3d> StripForcesBody { get; }         // NOVO: f_i completo (1º estágio)
    ReadOnlySpan<double> StripPitchMoments { get; }      // NOVO: qa·c·Cm (em torno de c/4)
    ReadOnlySpan<Vec3d> StripQuarterChord { get; }       // NOVO: datum
    Span<double> ElasticIncidence { get; }               // escrito pela estrutura no PreStep
    Span<double> ElasticPlungeVelocity { get; }          // m/s ao longo de +up
    Span<double> ElasticSlope { get; }                   // rad, rotação da normal em torno da corda
}
```

Em `AddLoads`: `incidence = _incidence[i] + dev + _elasticIncidence[i]`,
`v += _up[i] * (-_elasticPlunge[i])` e `_up`/`_span` girados (pré-calcule sin e cos no PreStep).

### 2.2 Das faixas para a estrutura

- Carga nodal consistente: para a força normal `F_i` (projeção de `f_i` no eixo `up` local) e o
  torque em torno do EA `T_i = F_i·(x_c/4 − x_EA)·cosΛ + M_c/4,i` (com sinal de bordo de ataque para
  cima positivo), use `F_nodal = Nᵀ(s_i)·[F_i; T_i]` (Hermite para w/θ, linear para φ).
- **Inércia.** No referencial fixo na fuselagem (modos cantilever), a carga por massa é a força
  específica com sinal trocado no ponto: `p_i = −m_i·(f_cg + ω̇×r_i + ω×(ω×r_i))·n̂`, onde
  `f_cg = F_nãoGrav/M` já é calculado pelo `AircraftFlightModel` (`_lastSpecificForceBody`). Isso
  produz automaticamente:
  - o droop no solo e o "chicote" da asa no toque (a força do trem acelera a fuselagem e a asa fica
    para trás);
  - o alívio de inércia em manobra e a resposta assimétrica em rolamento rápido (`ω̇×r`);
  - a resposta à turbulência, junto com a aerodinâmica.
- **Motor:** peso e inércia (pelo mesmo `p`), mais empuxo e momento giroscópico do fan (o `h` já está
  em `TurbofanComponent.AngularMomentumBody`), aplicados no nó do pylon com o offset.
- **Trem principal:** a força de contato do `LandingGearComponent` do passo anterior entra no nó de
  y = 2,82 (interpolado).

### 2.3 Corpo rígido × elástico: eixos médios, quase-estático ou dinâmico

| abordagem | o que é | prós e contras para o WingSim |
|---|---|---|
| quase-estática (residualizada) | `u = (K − qA)⁻¹F` a cada passo | sem oscilações; diverge perto de q_div; perde o "balanço". Só para debug |
| **cantilever + inércia (fuselagem como referencial)** — **P0** | modos engastados no SOB; forçamento inercial explícito (seção 2.2) | simples, casa 1:1 com os bones (relativos à fuselagem). Pequeno erro: o CG verdadeiro desloca `Σm·w/M`, alguns cm |
| **eixos médios (Waszak & Schmidt; Milne)** — **P1** | modos **livre-livre** da asa + fuselagem como massa e inércia rígidas, sem os 6 modos de corpo rígido → `ΦᵀM·1 = 0` | as equações do corpo rígido ficam inalteradas (RK4 atual). A gravidade e as acelerações uniformes saem do forçamento por ortogonalidade. A deformação da fuselagem e do cockpit vem de `Σφ_k(fus)·q_k`. É o padrão da literatura de dinâmica de voo flexível |
| monolítico completo | rigid + modos no mesmo vetor de estado com acoplamento inercial | só se necessário (P2) |

**Por que os eixos médios valem a pena em P1:** num cantilever, o momento linear do modo
`L_k = Σ m_i φ_k,i ≠ 0`, então o acoplamento inercial com a fuselagem (fuselagem desce quando a asa
sobe) só aparece se você somar a reação `−Σ m_i ẅ_i` ao corpo rígido. O esquema escalonado é estável
(`L²/(M·M_k) < 1` sempre, porque a matriz de massa é positiva definida), mas introduz atraso. Com os
modos livre-livre, `L_k = 0` por construção: nada muda no integrador, e o *bounce* da cabine sai de
graça como saída cinemática (`a_piloto = a_rígido + Σ φ_k(piloto)·q̈_k`).

### 2.4 Eficácia do aileron, reversão e como evitar instabilidade

Resultado do modelo estático aeroelástico que rodei (mesmas EI/GJ, aileron em |y| de 10,55 a 14,10 m,
`C_Lδ` ≈ 2,2/rad, `C_Mδ` ≈ −0,45/rad, CA a 12% da corda à frente do EA, Λ = 25°) [est]:

| KEAS | q (kPa) | eficácia de rolamento do aileron (flexível/rígido) |
|---:|---:|---:|
| 250 | 10,1 | 0,66 |
| 300 | 14,6 | 0,55 |
| 340 (VMO [verificar]) | 18,7 | **0,47** |
| 400 (~VD [est]) | 25,9 | 0,34 |
| 460 (~1,15·VD) | 34,3 | 0,22 |
| **reversão** | ~58 | **~600 KEAS** (550 a 600 conforme GJ) |

- **Mecanismo:** o aileron para baixo gera momento de picar (nose-down) atrás do EA e torce a ponta.
  Além disso, a sustentação extra flete a asa, e o enflechamento converte a flexão em washout. As duas
  coisas reduzem a sustentação líquida da ponta. A 25.629 exige ausência de reversão até o envelope
  VD/MD ampliado em 15% de EAS [pub].
- **No 737,** o rolamento em alta velocidade depende muito dos **flight spoilers** (que acompanham o
  aileron após uma pequena deflexão do manche). Eles ficam mais perto do EA, torcem menos a asa e
  mantêm a eficácia. O 737 tem um único aileron externo por lado, sem lockout de alta velocidade como
  no 707/B-47 [verificar]. No simulador, isso tudo **emerge** se a realimentação da seção 2.1 estiver
  ligada, porque os spoilers já são dispositivos por faixa.
- **Divergência:** com enflechamento para trás, a divergência torcional é praticamente eliminada (o
  washout por flexão estabiliza). No modelo, q_div está muito acima do envelope. Mesmo assim, coloque
  um **guarda**: se `‖q‖` passar 5× o valor estático de 2,5 g, sature e sinalize `structure.wing.fault`.
- **Regras para não desestabilizar a teoria de faixas:**
  1. Realimente **só** estados estruturais integrados (q, q̇), nunca as cargas do mesmo estágio
     (evita laço algébrico).
  2. Strip theory quase-estacionária **não prevê flutter corretamente** (falta o atraso de Theodorsen
     ou Wagner). Não espere que o flutter emerja, e não o persiga. Trate-o como evento
     roteirizado acima de 1,15·VD (seção 5.4).
  3. Se for necessário (P2), aplique um atraso de Wagner por modo (aproximação de Jones, 2 estados) à
     sustentação elástica.
  4. Estol: a torção elástica muda o padrão de estol (o washout por flexão retarda o estol de ponta em
     g alto). Isso é desejável e emerge sozinho.

### 2.5 Alívio de cargas (load alleviation)

- **Passivo:** o washout por flexão desloca a carga para dentro e **para frente** (asa enflechada), o
  que reduz o momento na raiz em g alto. Efeito colateral importante: o centro de pressão anda para
  frente, o que **reduz a margem estática** em q alto (fenômeno clássico de asas enflechadas flexíveis).
  Isso vai mexer em trim e estabilidade nos `B737FlightTests`.
- **Ativo:** o MAX tem spoilers comandados eletricamente. Existem referências a uma função de
  alívio de manobra (MLA) com spoilers simétricos [verificar no FCOM]. Se implementar, faça como script
  do pacote (lógica do sistema), não no núcleo.
- **Compensação de gabarito (obrigatória ao ligar a realimentação):** as incidências do
  `flight_model.json` foram ajustadas para a asa rígida (≈ forma de voo). Na carga do pacote, calcule
  `Δα_elast(1 g, peso de cruzeiro de referência)` e **subtraia** das incidências (`incidence_jig =
  incidence_json − Δα_elast,ref`). Assim, o cruzeiro de referência fica idêntico e só os desvios
  (g, peso, combustível, rajada) mudam o voo.

### 2.6 Alívio de inércia por combustível e motores

O alívio emerge do termo inercial (seção 2.2). Dados de estado: `fuel.left.kg` e `fuel.right.kg` (o
`MassModel` já publica). Distribua o combustível pelas estações de forma proporcional a `t²` até
η = 0,8 (tanque principal). Assimetria de combustível causa flexão assimétrica, o que é correto.

---

## 3. Fuselagem e outros modos flexíveis: incluir ou não?

| modo (MAX 8) | frequência [est] | o que o piloto sente | recomendação |
|---|---|---|---|
| 1ª flexão vertical da fuselagem | ~4 a 6 Hz | "chacoalhar" no cockpit em pista irregular, no toque firme e em turbulência; a faixa de 4 a 8 Hz é a de maior sensibilidade humana vertical (ISO 2631) | **P1** como 1 modo (oscilador ZOH) excitado pelo trem, por rajadas e pelo momento de cauda; usado **só** para a câmera e o cueing, não para a física |
| 1ª flexão lateral da fuselagem | ~5 a 7 Hz | sacudida lateral em vento cruzado com rajadas e no taxi em curva | P2 (igual ao anterior) |
| motor/pylon (arfagem e lateral) | ~4 a 8 Hz | invisível no cockpit; visível da cabine | já sai do FE da asa (massa com offset) |
| flexão do estabilizador e da deriva | ~8 a 15 Hz | nada | não incluir |
| torção da fuselagem | ~8 a 12 Hz | nada | não incluir |
| *buffet* (alta Mach, pré-estol, speedbrake) | 5 a 15 Hz, aleatório | sim: é o principal aviso tátil | P1 como **excitação** do modo de fuselagem e da câmera, amplitude ∝ separação (já há `aero.wing.stalled`) |
| flexão da asa | 2 a 3 Hz | pouco no cockpit (só via eixos médios); muito visível da cabine | P0 (é o objetivo) |

O que pilotos de 737 relatam: o pouso firme dá um "tranco" curto seguido de uma vibração amortecida.
No táxi, as juntas de concreto dão um ritmo regular de pancadas, e as luzes de eixo de pista dão
"tunc-tunc" na roda do nariz. Na decolagem em pista irregular, o cockpit, longe do trem principal,
amplifica arfagem e flexão (o critério Boeing Bump usa ~0,4 g no cockpit). Em turbulência, o
movimento de baixa frequência é do corpo rígido, e a vibração de 3 a 6 Hz é estrutural.

---

## 4. Trem de pouso

### 4.1 Diagnóstico do código atual (`LandingGearComponent`)

| problema | efeito | correção |
|---|---|---|
| atrito `−μ·N·tanh(v/0,25)` | a aeronave estacionada com freio **desliza devagar** sob qualquer força tangencial (rampa de 1% → ~4 mm/s, ~16 m/h; marcha lenta dos motores também) | estado de deflexão do pneu (4.3), ou restrição PGS como no JSBSim (4.9) |
| sem mola de pneu (penetração = curso do amortecedor) | no 1º contato, o amortecedor vê toda a razão de descida de uma vez: `c·v² = 120.000·3² ≈ 1,1 MN` num único passo | massa não suspensa + mola de pneu em série (4.2); paliativo do JSBSim: limitar `ṡ ≤ s/dt` no passo de entrada |
| freio = `μ_freio` somado ao μ de rolamento | sem travamento, sem fade, sem energia, sem anti-skid, sem *spin-up* | dinâmica de roda + torque + térmica (4.4 a 4.6) |
| `wheel_rpm` cinemático | não há *spin-up*, *springback* nem aquaplanagem com a roda parando | estado ω por roda |
| uma "roda" por perna | não há arrasto diferencial (scrub) das rodas duplas | 2 rodas por perna (offset ±0,43 m [est]) |
| polytrópico com n fixo de 1,2 | no estático deveria ser ~isotérmico (n ≈ 1,0); no impacto, n ≈ 1,3 a 1,4 | n(t) com relaxação térmica (4.2) |

### 4.2 Amortecedor óleo-pneumático

Forças no amortecedor (curso s, velocidade ṡ, positivo comprimindo) (Milwitzky & Cook, NACA TR 1154;
Currey cap. 5):

```
Mola de ar:   F_a = p₀·A_a·(V₀ / (V₀ − A_a·s))^n − p_atm·A_a
Orifício:     F_h = ρ·A_h³ / (2·C_d²·A_n(s)²) · ṡ·|ṡ|        A_n(s) = A_orif − A_pino(s) (metering pin, tabela)
              rebound: coeficiente próprio (válvulas de recuo), tipicamente 2 a 4× o de compressão
Atrito:       F_f = μ_b·(|N_sup| + |N_inf|)·sgn(ṡ) + F_vedação·sgn(ṡ)
              N_sup/inf = reações nos mancais causadas pelas forças de arrasto e laterais × braços (binding)
Batente:      mola rígida + dissipação acima de s_max (bottoming), já existe
```

- **Câmara dupla (dual-chamber):** um segundo volume de gás com pressão inicial maior, que só começa a
  comprimir quando `p₁(s) > p₂,0`. Achata a curva de força no fim do curso. O 737 dá para modelar
  com câmara única. Deixe o modelo de dupla câmara como opção de dados (P2).
- **Tabela no lugar da fórmula:** como no `<strut_force>` do JSBSim, permita `springTable` (curso →
  força estática) e `orificeTable` (curso → A_n) no JSON, para quem tiver dados de OEM ou da Currey.
- **n variável:** estado `n_eff` que relaxa de 1,35 (compressão rápida) para 1,0 com τ ≈ 5 a 20 s
  [est]. Implementação simples: `p₀V₀^1` como referência isotérmica e o termo adiabático aplicado sobre
  o desvio de curso recente.
- **Atrito de vedação:** dá aderência (stiction) no táxi lento. O amortecedor "trava" em pequenas
  irregularidades e a cabine sente mais. Regularize com bristle (Dahl): estado z, `ż = ṡ − |ṡ|·z/z_max`
  e `F = k_z·z`. Assim não há chattering a 240 Hz.

**Números de referência para o principal do MAX 8** [est, consistentes com Currey]:

| parâmetro | valor |
|---|---|
| carga estática por perna (MTOW 82.191 kg [pub, TCDS EASA Vol. 6]; ~92% no principal) | ≈ 375 kN |
| curso total | 0,36 m (como no JSON) |
| razões de pressão estendido : estático : comprimido | ≈ 1 : 4 : 12 (regra prática da Currey) |
| comprimento de gás equivalente coerente com isso | ≈ 0,39 m; estático ≈ 0,295 m (82% do curso no MTOW) |
| F_estendido | ≈ 95 a 110 kN |
| eficiência do amortecedor η_s | 0,80 a 0,85; eficiência do pneu η_t ≈ 0,47 |
| energia a 10 ft/s no MLW (69.309 kg [pub]), sustentação = peso | ½·m·v² = 322 kJ, ~161 kJ por perna |
| força média por perna `E/(η_s·S + η_t·δ_t)` | ≈ 470 kN → fator de carga no CG ≈ 2,4 g (incluindo 1 g de sustentação) |
| amortecimento de compressão (pico de ~600 a 700 kN a ~3 m/s) | `c ≈ 7e4 N·s²/m²` (o JSON tem 1,2e5, o que está alto sem mola de pneu) |

> Atenção: mudar `gasLength`/`extendedForce` afeta `B737GroundTests.ParksInStaticEquilibrium` (a
> compressão estática precisa ficar perto de `modelCompression`). Ajuste os dois juntos e meça o curso
> estático real do modelo 3D.

**Massa não suspensa e pneu em série (P0):**
- Massa não suspensa por perna principal: ~400 a 600 kg (2 rodas, 2 pneus, 2 freios, eixo, truck
  inferior) [est].
- Mola vertical do pneu: H44.5x16.5-21 com ~205 psi [verificar, ACAP 737]. Deflexão nominal de ~32%
  da altura de seção (11,75 in = 0,298 m), ou ~0,095 m com a carga nominal de ~190 kN. Rigidez secante
  ≈ 2 MN/m por pneu, progressiva (Smiley & Horne trazem fórmulas empíricas de deflexão em função de
  pressão e geometria). O amortecimento do pneu é pequeno (ζ ~ 3 a 5%).
- Modo "wheel hop" ≈ `sqrt(4e6/500)` ≈ 89 rad/s ≈ 14 Hz, com `ω·dt = 0,37`. Integre dentro do
  componente com **4 subpassos** (960 Hz, semi-implícito), mantendo a cinemática do corpo rígido fixa no
  passo. A razão de massas (500 kg contra 80 t) torna o acoplamento explícito estável.

### 4.3 Pneu: modelo de tempo real

**Recomendação: modelo transiente de ponto de contato único (Pacejka, *Tire and Vehicle Dynamics*,
cap. 7), com estados de deflexão `u_x`, `u_y` por pneu e Magic Formula em regime.**

```
Velocidades de escorregamento no contato: v_sx = V_x − ω·R_e   v_sy = V_y
Deflexões (relaxação):   u̇_y = −v_sy − |V_x|·u_y/σ_y        u̇_x = −v_sx − |V_x|·u_x/σ_x
Escorregamentos "transientes": α' = atan(u_y/σ_y)   κ' = u_x/σ_x
Forças:  F_y = MF_y(α', F_z, μ)   F_x = MF_x(κ', F_z, μ)  + elipse de atrito combinado
Baixa velocidade: some amortecimento  −c_lowspeed·u̇ (que cai a zero acima de ~3 m/s) (Pacejka, §8.6)
```

- **Por que esse modelo:** a 0 m/s ele vira uma **mola lateral e longitudinal** (rigidez = C/σ). Isso
  é aderência física, sem creep e sem jitter. Com velocidade, vira um atraso de 1ª ordem com τ = σ/V
  (a 80 m/s e σ = 0,7 m, τ = 8,8 ms > dt). É contínuo, então funciona nos 4 estágios do RK4 (o estado
  u fica fixo no passo e avança no PreStep com a solução exata da EDO linear).
- **Magic Formula** `y = D·sin(C·atan(Bx − E(Bx − atan Bx)))`. O default do JSBSim para aeronaves é
  `B = 0,06/°, C = 2,8, D = μ_pico, E = 1,03`. A inclinação inicial `B·C·D ≈ 0,134·F_z/°` com μ = 0,8.
- **Valores para o pneu principal H44.5x16.5-21** [est, ordem de grandeza da NASA TP-1863 e da TR R-64
  para pneus tipo VII e H]:

| propriedade | valor |
|---|---|
| raio livre / raio de rolamento efetivo | 0,565 m / ≈ 0,54 m |
| rigidez de deriva (cornering) | 0,08 a 0,13·F_z por grau; pico de F_y entre 6° e 10° (seco) |
| μ de pico seco / molhado (pista ranhurada) | 0,7 a 0,8 / 0,4 a 0,6, caindo com a velocidade (Yager et al. 1990, 737/727) |
| escorregamento longitudinal no pico | κ ≈ 0,08 a 0,15 |
| comprimento de relaxação σ_y (lateral) | 0,5 a 1,0 m (~0,9 a 1,8 × raio); σ_x ≈ 0,3 a 0,6 m |
| resistência ao rolamento | 0,010 a 0,020 (seco); grama ×3 a 5 |
| aquaplanagem dinâmica (Horne) | `V_p ≈ 9·√p[psi]` kt → **~129 kt** a 205 psi (rolando); roda travada ≈ 7,7·√p ≈ 110 kt |
| velocidade nominal do pneu | 225 mph = 195 kt [verificar] |

- Pneu do nariz 27x7.75R15 (2 rodas): μ e forma similares, σ ~ 0,3 a 0,5 m [est].
- **Combinado:** elipse de atrito em `F_x/F_x,max` e `F_y/F_y,max`. A NASA (Tanner, 1972) mostra que a
  capacidade de curva **some** com escorregamentos de frenagem bem abaixo do travamento. O anti-skid
  (4.6) precisa preservar κ ≈ κ_pico.
- **Superfície molhada ou contaminada:** `μ(V) = μ_seco·f_superfície·(1 − (V/V_p)²)⁺` como forma
  simples. Acima de V_p, o μ cai a ~0,05 a 0,1 e a roda **perde rotação** (spin-down), um efeito que
  só existe com estado de roda.

### 4.4 Dinâmica da roda a 240 Hz

```
I_w·ω̇ = F_x·R_e − T_freio·sgn(ω) − T_mancal
I_w (roda + pneu + rotores de carbono) ≈ 30 a 45 kg·m² por roda principal [est]
```

- **Rigidez:** sem relaxação, a constante de tempo é `τ = I·V/(C_κ·R²)` ≈ 2 ms a 70 m/s (menor em baixa
  velocidade). Isso fica **abaixo de dt = 4,17 ms**: Euler explícito diverge. Com a deflexão `u_x`, o
  sistema vira um oscilador "torção do pneu × inércia da roda" de ~40 Hz (`ω·dt ≈ 1,1`).
- **Solução:** dentro do componente, 4 subpassos (960 Hz) com **Euler implícito linearizado** de ω e u_x,
  resolvido como 2×2 fechado:
  `[I/h + ...] Δω = ...`. O freio entra como **atrito de Coulomb com teste de travamento**: se
  `|F_x·R + I·ω/h| ≤ T_freio`, então ω = 0 (roda travada) e o torque de freio é a reação (não usar
  `tanh` aqui).
- **Spin-up no toque:** a 70 m/s, `ω_alvo` ≈ 130 rad/s. Com μ ≈ 0,6 e F_z subindo, o tempo de spin-up
  é `I·ω/(μ·F_z·R)` ≈ **0,05 a 0,15 s** [est]. O pico de arrasto chega a ~0,4 a 0,8·F_z. A perna
  flete para trás e depois volta (**springback**, modo longitudinal da perna de ~10 a 20 Hz). A
  25.473(c) exige considerar *spin-up* e *springback* [pub]. Para o sim, modele o pico de arrasto e
  publique `gear.X.spinup_drag_n` para áudio e animação. O modo de springback pode ser um oscilador
  visual (P1).
- **Retração:** o 737 freia automaticamente as rodas principais na retração; as rodas do nariz param
  por contato com *snubbers* no compartimento [verificar]. Hoje existe um decaimento exponencial de 8 s,
  que pode virar uma rampa de ~2 s quando `gear.position` < 1.

### 4.5 Freios de carbono: torque, temperatura e fade

```
P_freio: atuador hidráulico de 1ª ordem, τ ≈ 0,05 a 0,08 s, limitado em taxa; P_max ≈ 3000 psi (20,7 MPa) [verificar]
T_freio = K_b · P · μ_b(T_hs, ω) / μ_ref        K_b tal que T(3000 psi, μ_ref) ≈ 50 a 60 kN·m por roda [est]
(a 70 t e 0,5 g de desaceleração: 343 kN / 4 rodas · 0,55 m ≈ 47 kN·m por freio)
Energia: dE/dt = T·|ω|  →  m_hs·c_p(T)·Ṫ_hs = T·|ω| − h·(T_hs − T_amb)
Roda (fusíveis): 2ª capacitância com atraso: T_roda segue T_hs com τ ≈ 10 a 30 min
```

| item | valor [est, salvo indicação] |
|---|---|
| massa do dissipador de calor (heat sink) de carbono por roda | 60 a 90 kg |
| c_p do carbono | ~0,7 kJ/kg·K a 20 °C, subindo a ~1,6 a 1,8 kJ/kg·K a 800 °C |
| μ_b(T) | ~0,2 a frio (e menor ainda frio e úmido: "morning sickness"), 0,3 a 0,4 entre 200 e 700 °C, **fade** acima de ~900 a 1.000 °C (as patentes citam discos chegando a ~1.100 °C) |
| resfriamento | τ ≈ 60 a 90 min no solo, parado; mais rápido em voo com o trem baixado |
| fusíveis do pneu | derretem com a roda a ~177 a 199 °C (350 a 390 °F) → o pneu desinfla **minutos depois** de um RTO pesado |
| RTO no MTOW a partir de ~150 kt | ½·82.191·77² ≈ 244 MJ; ~80 a 90% vai para os freios → ~50 MJ por freio → ΔT_hs ≈ 450 a 550 K |
| BTMS do 737 | indicação de 0 a 9,9 por freio; alerta acima de ~5 [verificar] |
| desgaste de carbono | depende do **número de aplicações**, não da energia (patentes Boeing). Útil para P2/manutenção |

### 4.6 Anti-skid (por roda)

Controlador por roda, com as funções clássicas do 737 [verificar detalhes]:
1. **Modulação por escorregamento:** referência de velocidade = velocidade no solo da IRS (ou roda livre
   do nariz). `κ = 1 − ω·R_e/V`. Mira `κ* ≈ 0,10` (seco) e `κ* ≈ 0,06` (molhado). Use PI na pressão
   com **alívio rápido** se a desaceleração da roda passar de um limiar (ex.: > 2 a 3× a desaceleração
   do avião). É o "PBM" (pressure bias modulation) clássico.
2. **Proteção contra roda travada:** se uma roda ficar < 30 a 50% da roda par (interna/externa) acima de
   ~25 kt, libera a pressão daquela roda.
3. **Proteção no toque:** pressão inibida até o *spin-up* (> ~60 kt de roda) ou ~3 s após ar→solo.
4. **Proteção contra aquaplanagem:** compara com a velocidade de referência da IRS. Sem isso, rodas
   paradas na água ficam "travadas".
5. Anti-skid inoperante: freio direto, com travamento possível e estouro de pneu (dano, seção 5).

Validação: NASA TN (Tanner 1972, ciclos de frenagem; Horne et al. 1976, derrapagem com roda travada):
o anti-skid normal só funciona se a tração permitir aceleração de spin-up alta, e em pista muito
escorregadia o travamento é possível.

### 4.7 Autobrake (737)

Malha de desaceleração longitudinal (IRS) → pressão medida. É um PI com rampa de entrada de ~1 a 2 s e
conta a desaceleração total (reversores e spoilers ajudam e o freio alivia).

| posição | alvo de desaceleração | condições |
|---|---|---|
| 1 | 4 ft/s² (1,2 m/s²) [verificar] | aterragem: aplica após manetes em idle e spin-up das rodas |
| 2 | 5 ft/s² (1,5 m/s²) [verificar] | |
| 3 | 7,2 ft/s² (2,2 m/s²) [verificar] | |
| MAX | ~14 ft/s² (4,3 m/s²) acima de ~80 kt, ~12 ft/s² abaixo [verificar] | |
| RTO | **pressão máxima** (sem controle de desaceleração), arma no solo e atua com manetes em idle e GS > ~90 kt (NG) [verificar; algumas fontes dizem 85 kt] | a Wikipedia e as patentes confirmam: "RTO = frenagem máxima" |

Desarme: pedal de freio acima de um limiar, manetes avançadas, alavanca de speedbrake recolhida depois de
ter armado, falha do anti-skid. Implementação: componente genérico `brake.autobrake` com a tabela de
níveis no JSON do pacote. A lógica de painel (seletor, luz AUTO BRAKE DISARM) fica no script do pacote.

### 4.8 Direção da roda do nariz, castering e shimmy

- **737:** tiller ±78°, pedais ±7° (JSON já tem) [pub em várias fontes operacionais; verificar]. O
  737.xml do JSBSim usa 35°, o que está errado para o tiller. Atuador hidráulico: taxa ~20 a 30°/s
  [est], limitado em torque. Com o tiller em velocidade alta, o pneu satura e a aeronave "ara". Isso
  emerge do modelo de pneu.
- **Castering** (hidráulica desligada ou pino de reboque instalado): estado dinâmico
  `I_s·ψ̈ = −F_y·t_mec − M_z(pneu) − c_s·ψ̇ − M_atrito`, com trilha mecânica t_mec ~0,05 a 0,15 m [est].
  Ao estender a perna no ar, cames de centragem zeram ψ (o código atual faz isso por suposição).
- **Shimmy:** é uma instabilidade torção × lateral da perna com o pneu (relaxação). É a razão de existir
  do comprimento de relaxação nos modelos (Pacejka; Besselink/Ran: precisa de σ não constante em
  grande amplitude). O atuador de direção funciona como amortecedor de shimmy. **Recomendação: não
  simular o shimmy fisicamente** (o modo de 15 a 25 Hz exigiria subpassos e um modelo torcional
  detalhado). Em P2, coloque-o como **falha** (`failures.nosegear.shimmy_damper`): vibração lateral
  roteirizada de 15 a 25 Hz com amplitude ∝ V, transmitida para a câmera e o áudio.

### 4.9 O que adotar do JSBSim (`references/jsbsim`, LGPL: estudar, não copiar)

Revisei `src/models/FGLGear.cpp/.h`, `FGGroundReactions.cpp`, `FGAccelerations.cpp`, `FGSurface.cpp`
e o `<ground_reactions>` de `aircraft/737/737.xml`.

| item do JSBSim | como funciona | adotar? |
|---|---|---|
| **Atrito como restrição (PGS, Catto 2005)**: `FGAccelerations::CalculateFrictionForces` | Cada contato registra multiplicadores de Lagrange (rolamento e lateral para pneus; "dinâmico" ao longo de v para STRUCTURE em movimento), com limites `[−μN, +μN]`. O sistema monta `J·M⁻¹·Jᵀ` e um RHS que **zera a velocidade tangencial em um passo** (`v/dt`). Resolve com Gauss-Seidel projetado (até 50 iterações, *warm start* com o λ anterior) e soma as forças às derivadas. É por isso que não há jitter nem creep parado | **Sim, para contatos de estrutura** (fuselagem arrastando, tail skid, nacele) e como alternativa ao bristle. No nosso RK4: resolva uma vez no 1º estágio com dt = 1/240 e mantenha λ constante nos 4 estágios. Para pneus, prefira o bristle (4.3), que é físico e dá relaxação |
| Limitar a velocidade de compressão no passo de entrada: `ṡ ≤ s/dt` | evita o pico de amortecimento quando o contato começa no meio do passo | **Sim, P0, trivial** (paliativo até haver mola de pneu) |
| Compressão ao longo do eixo da perna (`mTGear`, `LGearProj`) com perna orientável (pitch/roll/yaw) | perna inclinada; a força é projetada de volta na normal do solo | Sim (P1): campo `strutAxis` no JSON |
| `<strut_force>` como função (tabela) | curva de mola arbitrária | Sim: `springTable` e `orificeTable` |
| Magic Formula lateral (`B=0,06, C=2,8, D=μ_s, E=1,03`, escorregamento em graus) e tabela `CORNERING_COEFF` opcional | lateral só; longitudinal = μ_rolamento + `brake·(μ_s − μ_r)` | **Adotar os defaults da MF e o override por tabela.** **Não** adotar o freio: ele supõe anti-skid perfeito (não trava, não tem fade nem energia) |
| `FGSurface`: `staticFFactor`, `rollingFFactor`, `maximumForce` (solo mole: limita a força e "afunda"), `bumpiness`, `isSolid` (líquido → sem compressão de perna) | propriedades por superfície vindas do terreno | **Sim:** trocar o `switch SurfaceType` por `SurfaceProperties` data-driven no `IGroundProvider` (μ, rolamento, rugosidade, resistência, sólido) |
| `GetBumpHeight`: soma de senos fixa (amplitude 0,4 ft × bumpiness) | "rugosidade" de brinquedo | Não. Usar PSD de pista (4.11) |
| Castering cinemático: ângulo = direção da velocidade | sem dinâmica | Só como fallback; preferir o modelo dinâmico (4.8) |
| Spin-down sem WOW de 13 ft/s² linear | placeholder | Não; temos inércia e freio na retração |
| `CrashDetect`: sink rate > 44 ft/s, força > 1e8 lbf | sinal de fora-dos-limites, não um critério de dano | Não |
| Relatórios: sink rate no 1º contato, distância de pouso e decolagem | útil | **Sim:** `touchdown.sink_rate_fpm`, `touchdown.nz`, `touchdown.distance_m`, `landing.rollout_m` |
| `737.xml` | molas **lineares** de 120.000 lbf/ft (1,75 MN/m) nos principais e 90.000 no nariz, amortecimento linear, `max_steer` de 35°, bitola de ±100 in (2,54 m, contra ~2,86 m reais) | **Não usar como fonte de dados.** O nosso JSON é mais fiel |

### 4.10 Toque, pouso duro e limites

| critério | valor |
|---|---|
| razão de descida limite de projeto | **10 ft/s (3,05 m/s) no peso de pouso de projeto; 6 ft/s (1,83 m/s) no peso de decolagem de projeto** [pub, 14 CFR 25.473 / CS 25.473] |
| reserva de energia (ensaio de queda) | 12 ft/s no peso de pouso sem colapso [pub, 25.723(b)] |
| μ pneu-solo nos casos de carga | ≤ 0,8 [pub, 25.473(e)] |
| pouso "normal" | 1 a 3 ft/s; "firme" 4 a 6 ft/s |
| relato de pouso duro (inspeção) | relato da tripulação ou nz registrado no CG da ordem de 1,8 a 2,2 g (varia por modelo e peso; AMM 05-51) [verificar] |
| saída sugerida | `touchdown.sink_rate_fpm`; evento `damage.hard_landing` acima de 600 ft/min (10 ft/s) ou de nz_pico > 2,0 g; `damage.severe_hard_landing` acima de 12 ft/s |
| colapso da perna | força vertical > ~1,5 × limite (ultimate) com o batente atingido, ou carga lateral > limite (pouso com deriva forte) |

### 4.11 Rugosidade de pista

- **Perfil estocástico:** PSD de deslocamento `S(Ω) = S₀·(Ω/Ω₀)^−2` (Ω = número de onda), com
  `S₀` escolhido por IRI de 1 a 2 m/km (boa), 3 a 4 (ruim). Gere determinístico por pista (semente =
  identificador da pista), como soma de ~64 senoides com fases aleatórias ou ruído filtrado ao longo da
  distância no eixo e em offset lateral, e consulte via `IGroundProvider` (altura + normal).
- **Filtro de envolvimento do pneu:** comprimentos de onda menores que a pegada (~0,4 a 0,6 m) são
  filtrados (média móvel na pegada).
- **Eventos discretos:** juntas de concreto a cada 5 a 7,5 m (ritmo de pancadas no táxi), **luzes de
  eixo** de pista e de taxiway (saliência de ~6 mm a cada 15 m na pista [est]) só para o pneu do nariz
  centrado, e lombadas tipo "Boeing bump".
- **Validação:** o índice Boeing Bump (BBI) e a aceleração vertical do cockpit (ProFAA simula 737-800).
  O critério de ~0,4 g no cockpit é citado pela literatura do AC 150/5380-9.

---

## 5. Colisão e dano

### 5.1 Geometria de contato além de pontos

- **Primitivas convexas por peça**, definidas no pacote (JSON), não por malha:
  - fuselagem: 3 a 5 **cápsulas** (nariz, cabine, cone de cauda inclinado com o ponto do tail skid);
  - asa: casco convexo por segmento de bone (prisma trapezoidal fino, 10 por lado), **deformado pela
    flexão** (os vértices seguem w e φ do nó). A ponta da asa no solo depende da flexão: a 1 g
    contra 0 g muda a folga em ~0,7 m;
  - naceles: cilindros/cápsulas (folga mínima do LEAP-1B ~17 in ≈ 0,43 m [verificar]; vem do trem do
    nariz alongado no MAX);
  - estabilizador e deriva: prismas.
- **Contra o terreno** (heightfield): para cada primitiva, teste os vértices e o ponto de suporte na
  direção `−n` do solo (função suporte de GJK), mais **amostragem de arestas**. Para cápsula, basta o
  segmento: ponto de menor altura.
- **Contra objetos** (prédios, postes, outras aeronaves): GJK/EPA entre convexos, com *broadphase* AABB
  por peça.
- **CCD a 240 Hz:** a 100 m/s, o deslocamento por passo é de 0,42 m. Isso basta para o solo (penetração
  vira força), mas não para objetos finos (poste de 0,3 m, cerca de ILS). Use **varredura** do segmento
  da ponta da asa ou da nacele entre `x_n` e `x_{n+1}` (*swept capsule*) contra os objetos, com
  *conservative advancement* para o tempo de impacto. Só para os pontos extremos (pontas de asa e de
  estabilizador, naceles, nariz e cauda).
- **Resposta:** pequenas penetrações → mola-amortecedor como hoje (`2e6 N/m` dá ω ≈ 5 rad/s com
  82 t: estável). Atrito por PGS (4.9). Impactos violentos → impulso + evento de dano. Não tente fazer
  a mola segurar 80 t a 20 m/s.

### 5.2 Limiares estruturais

| evento | critério sugerido |
|---|---|
| **tail strike** | o tail skid do 737-800/-8 tem cartucho esmagável [verificar]. Contato do skid com velocidade normal < ~0,5 m/s é um "skid strike" (a inspeção cobre o cartucho). Acima disso, ou contato da fuselagem fora do skid → `damage.tail_strike` (estrutural). Ângulo de arfagem no contato com as pernas estendidas ≈ 11° no -800 [verificar; o JSON + a geometria do modelo devem reproduzir isso, e é um bom teste] |
| **nacelle strike** | contato da primitiva da nacele: qualquer contato = dano (pod scrape); > ~2 m/s normal = falha do motor (fogo/perda) |
| **wingtip/winglet strike** | contato = dano; considere a flexão (5.1) |
| **sobrecarga (overstress)** | por **momento fletor na raiz** `r = M_raiz / M_lim`, onde `M_lim` = máximo de `M_raiz` no envelope de 2,5 g (MTOW com combustível cheio e MZFW com asa vazia), calculado na carga do pacote. r > 1 → `damage.overstress` (inspeção); r > 1,5 (ultimate) → falha da asa (perda da semi-asa, ou pelo menos sustentação zerada fora da estação de falha). Use também nz: +2,5/−1,0 g sem flap, +2,0/0 g com flap [pub, 25.337, 25.345]. **Usar M_raiz, e não só nz, capta rolamentos com g alto e rajadas assimétricas** |
| **excesso de velocidade** | VMO 340 KIAS / MMO 0,82 [verificar no TCDS EASA IM.A.120 Vol. 6]; VD ≈ 400 KIAS e MD ≈ 0,89 [est]. Acima de VMO: clacker. Acima de VD: dano provável (painéis, superfícies) |
| **flutter** | a certificação garante liberdade até o envelope VD/MD + 15% EAS [pub, 25.629]. No sim, acima de `1,15·VD` (EAS) ou `MD + 0,05`, injete amortecimento negativo num modo acoplado flexão-torção (ζ_eff = ζ₀ − k·(V/V_F − 1)), com crescimento rápido até a falha estrutural em 1 a 3 s. Flutter de superfície de controle (aileron sem hidráulica ou com atuador falho) acima de ~VMO, como falha opcional (P2) |
| **trem** | seção 4.10; carga lateral excessiva (pouso com deriva > ~10 a 15° a 140 kt) → colapso |
| **pneu** | travado > ~0,5 a 1 s acima de ~30 kt → *flat spot* → estouro; fusível térmico após freada pesada; acima da velocidade nominal → risco de estouro |

### 5.3 Critérios de crash

- **Pouso de emergência (sobrevivência)**, fatores de carga inerciais de projeto [pub, 25.561]: para
  cima 3,0 g, para frente 9,0 g, lateral 3,0 g (estrutura) / 4,0 g (fixação de assentos), para baixo
  6,0 g, para trás 1,5 g. Proposta para o sim:
  - `crashed` se a desaceleração no CG passar de 9 g para frente ou 6 g vertical (média de 50 ms);
  - ou se a velocidade vertical no contato de fuselagem passar de ~6 a 8 m/s (o valor atual de 4 a 6 m/s
    por ponto está razoável);
  - ou com a perda de uma semi-asa ou da empenagem (5.2).
- Separe **"dano"** (a aeronave continua simulando, com efeitos) de **"crash"** (fim de sessão). Hoje o
  `ContactPointsComponent` já tem as duas latches; mantenha a interface de variáveis
  (`damage.<parte>`, `damage.crashed`).

---

## 6. Plano de implementação priorizado

### P0: base física correta e sem artefatos (próximo trabalho)

**P0.1 Pneus e trem sem creep nem pico** (`WingSim.Aircraft/Gear/`):

```csharp
/// Single-contact-point transient tyre: contact-patch deflection state gives true stiction at rest
/// and a relaxation-length lag at speed (Pacejka ch. 7). Allocation-free struct.
public struct TyreState { public double Ux, Uy, Omega; }

public sealed class TyreDefinition
{
    public double Radius { get; set; } = 0.565, RollingRadius { get; set; } = 0.54;
    public double VerticalStiffness { get; set; } = 2.0e6;     // N/m (secant at rated load)
    public double RelaxationLateral { get; set; } = 0.7, RelaxationLongitudinal { get; set; } = 0.4;
    public double[] MagicLateral { get; set; } = [0.06, 2.8, 0.8, 1.03];   // B(1/deg), C, D, E
    public double[] MagicLongitudinal { get; set; } = [12, 1.65, 0.8, 0.5]; // over slip ratio κ
    public double Inertia { get; set; } = 35;                   // kg·m², wheel+tyre+rotors
    public double RatedPressurePsi { get; set; } = 205;         // hydroplaning 9·√p
}

public static class TyreModel
{
    /// Advances Ux/Uy/Omega with implicit sub-steps; returns ground-plane forces (forward, side).
    public static (double Fx, double Fy) Step(ref TyreState s, in TyreDefinition d, double fz,
        double vx, double vy, double brakeTorque, double mu, double dt, int substeps);
}
```

- `LandingGearComponent`: massa não suspensa + pneu em série (subpassos), limite `ṡ ≤ s/dt` no
  passo de entrada, N rodas por perna (`wheels: [{ "y": -0.43 }, { "y": 0.43 }]`), estados de pneu,
  torque de freio por pressão.
- Forças tangenciais calculadas **no PreStep** (estados avançados com a cinemática do início do passo)
  e **mantidas constantes** nos 4 estágios do RK4. A força vertical continua por estágio (depende da
  posição).
- Testes (`tests/WingSim.Tests/GearTests.cs`):
  1. **Estacionado numa rampa de 1%** com freio de estacionamento e idle por 120 s → |v| < 1 mm/s
     e deslocamento < 5 cm (hoje falha: pega o creep).
  2. **Ensaio de queda virtual 25.723:** perna isolada com massa de MLW/2, sustentação = peso,
     10 ft/s → sem bottoming, eficiência medida (∫F ds / (F_max·s_max)) entre 0,75 e 0,9, pico de
     nz no CG de 2,0 a 2,6 g. A 12 ft/s → bottoming permitido e sem colapso.
  3. **Spin-up:** toque a 140 kt → roda sincroniza em 0,05 a 0,2 s e o pico de F_x/F_z fica entre
     0,3 e 0,8.
  4. **Estabilidade numérica:** 10 min de táxi a 5 kt em S → sem oscilação de ω > 1 rad/s RMS, sem NaN.
  5. `B737GroundTests` continua verde.

**P0.2 Freio, anti-skid e autobrake** (componentes genéricos, níveis no JSON do pacote):
`brake.system` (pressão, térmica, μ_b(T), fusível), `brake.antiskid` (por roda, κ*, proteções),
`brake.autobrake` (tabela de níveis → desaceleração alvo; RTO = P_max).
Testes:
- Desaceleração medida em cada nível dentro de ±0,5 ft/s² do alvo (MLW, seco, sem reversor).
- Pista molhada (μ 0,3) com anti-skid: nenhuma roda trava (κ < 0,3) e a distância fica até 10% acima
  do ideal limitado por μ.
- RTO no MTOW a 150 kt: parada, T_hs > 500 °C e fusíveis derretendo depois de 10 a 40 min simulados.
- Aquaplanagem: na água com 10 mm, acima de 9·√p kt a roda sem freio perde ≥ 50% da rotação.

**P0.3 `structure.beam`** (`WingSim.Aircraft/Structures/`), substituindo o `WingFlexPlaceholder`:

```csharp
public sealed class StructureBeamDefinition
{
    public string Type { get; set; } = "";               // "structure.beam"
    public string Name { get; set; } = "wing";
    public string Surface { get; set; } = "wing";        // aero.surface coupled to
    public bool Mirror { get; set; } = true;
    public double ElasticAxisChordFraction { get; set; } = 0.38;
    public double[] Stations { get; set; } = [];         // |y| of nodes, root (SOB) → tip, = bone heads
    public double[] BendingStiffness { get; set; } = []; // EI per element, N·m²
    public double[] TorsionStiffness { get; set; } = []; // GJ per element
    public double[] MassPerLength { get; set; } = [];
    public double[] TorsionInertiaPerLength { get; set; } = [];
    public List<PointMassDefinition> PointMasses { get; set; } = []; // engine+pylon, gear, winglet
    public List<FuelBayDefinition> Fuel { get; set; } = [];          // tank name, from, to, exponent
    public int Modes { get; set; } = 5;
    public double StructuralDamping { get; set; } = 0.015;
    public bool AeroFeedback { get; set; } = false;      // P0: off until flight tests are retuned
    public string BonePrefix { get; set; } = "structure.wing.{side}";
}

internal sealed class BeamFiniteElementModel   // pure math, no MonoGame, preallocated arrays
{
    public void Assemble(ReadOnlySpan<double> fuelPerElement);          // K, M (30×30)
    public void SolveModes(int count);                                   // Cholesky + tred2/tql2
    public void Interpolate(double s, ReadOnlySpan<double> u, out double w, out double slope, out double twist);
}

internal struct ModalOscillator   // exact ZOH: x_{n+1} = A x_n + B Q
{
    public double Q, QDot, A11, A12, A21, A22, B1, B2;
    public void Configure(double omega, double zeta, double dt);
    public void Step(double generalizedForce);
}

public sealed class StructureBeamComponent : FlightComponent
{
    // Bind: bone vars structure.wing.{L|R}.bend.NN/twist.NN, structure.wing.{side}.root_moment_nm,
    //       structure.wing.{side}.tip_deflection_m, damage.overstress
    // PreStep: rebuild modes if wing fuel changed > 2 %; Q = Φᵀ(F_strips + F_inertia + F_engine + F_gear);
    //          advance oscillators; write Δα, ẇ, slope into IElasticSurface spans (if AeroFeedback)
    // AddLoads: nothing (P0, mean-axes-like approximation)
    // PostStep: publish bones (θ_{i+1} − θ_i, φ_{i+1} − φ_i relative to the ground reference shape)
}
```

- Cargas das faixas: `AeroSurfaceComponent` passa a expor `StripForcesBody`, `StripPitchMoments` e
  os spans elásticos (`IElasticSurface`). A resolução da referência é feita como
  `ResolveDownwashSource` (no construtor do `AircraftFlightModel`).
- Testes (`tests/WingSim.Tests/BeamTests.cs`):
  1. Cantilever uniforme: ponta estática `qL⁴/(8EI)` (erro < 0,5%); frequências de flexão
     `(1,875; 4,694; 7,855)²·√(EI/mL⁴)/2π` (erro < 1% nas 2 primeiras com 10 elementos); torção
     `(π/2)·√(GJ/(I_θL²))/2π`.
  2. **Asa de Goland** (EI = 9,77e6, GJ = 0,987e6, m = 35,71 kg/m, L = 6,096 m, EA a 33% e CG a 43%):
     frequências de referência da literatura ~7,66 Hz (flexão) e ~15,2 Hz (torção) [verificar contra
     o exemplo BYU/Aeroelasticity.jl].
  3. ZOH: ζ = 0 → energia conservada em 1e6 passos (deriva < 1e-9); ζ = 0,05 → decremento logarítmico
     medido = 2πζ/√(1−ζ²) ± 1%.
  4. 737: f₁ entre 2,0 e 3,0 Hz; ponta a 1 g no MTOW entre 0,6 e 0,9 m; a 2,5 g entre 1,5 e 2,2 m;
     droop no solo com tanque cheio > vazio, ambos entre 3 e 15 cm.
  5. Ortogonalidade (P1, eixos médios): forçamento por gravidade uniforme → Q < 1e-9.
  6. Sem alocação: o `AllocationTests` do projeto (ou `GC.GetAllocatedBytesForCurrentThread`) com
     1.000 passos = 0 bytes.

**P0.4 Dano básico:** `damage.overstress` (M_raiz/M_lim e nz), `damage.hard_landing` com sink rate
no 1º contato, tail skid com cartucho (`contact.points` ganha `kind: "tailskid"`, com
`crushForce` e `crushStroke`).

### P1: realimentação, conforto e sistemas

1. `AeroFeedback = true` por padrão: compensação de gabarito, retuning de `B737FlightTests` e testes
   novos: eficácia do aileron com a q (taxa de rolamento a 250 contra 340 KIAS cai ~25 a 35%); a
   flexibilidade não pode mudar o α de trim em cruzeiro mais de 0,1° (graças ao gabarito).
2. Modos livre-livre em **eixos médios** (simétricos + antissimétricos) e aceleração elástica no assento
   do piloto → câmera e cueing.
3. Modo de 1ª flexão vertical da fuselagem (~5 Hz), excitado pelo trem, por rajada e por buffet → só
   para câmera e cueing.
4. Rugosidade de pista com PSD, juntas e luzes de eixo; `SurfaceProperties` data-driven (estilo
   `FGSurface`).
5. Atrito de vedação e de mancais da perna (bristle), n polytrópico variável, perna orientável.
6. Castering dinâmico, atuador de direção com limite de torque, tabelas de tiller e pedal.
7. Contaminação de pista (água, neve, gelo) com μ(V), aquaplanagem e spin-down.
8. Térmica completa do freio (roda com fusível, BTMS, desgaste por aplicação).
9. Springback e arrasto de spin-up como oscilador visual e sonoro da perna.

### P2: refinamentos e eventos raros

1. Colisão por cascos convexos com CCD contra objetos (prédios, postes, outros tráfegos).
2. Flutter roteirizado (> 1,15·VD) e flutter de superfície de controle como falha; deformação
   permanente entre limite e ultimate; quebra da asa.
3. Shimmy como falha; câmara dupla; desgaste de pneu; estouro de pneu com assimetria.
4. Integrador monolítico com estados auxiliares, se o esquema particionado mostrar artefatos.
5. Atraso de Wagner por modo; GLA/MLA por script do pacote.

### Ordem sugerida dentro do P0

P0.1 (corrige um bug visível hoje, o creep) → P0.3 em modo só visual (`AeroFeedback = false`,
substitui o placeholder sem risco para os testes de voo) → P0.2 → P0.4. Ligar a realimentação (P1.1)
só depois que P0.3 passar nos testes de viga.

---

## 7. Nota sobre conformidade com as convenções do repositório

- Tudo o que for específico do 737 (EI, GJ, massas, tabelas de autobrake, dados de pneu) vai para
  `data/aircraft/b737-max8/flight_model.json`. Os componentes (`structure.beam`, `brake.*`, pneu)
  são genéricos e registrados no `ComponentRegistry`.
- Loop quente sem alocação: matrizes FE e modais em `double[]` planos pré-alocados; a reconstrução
  modal pela variação de combustível reaproveita os buffers.
- Determinismo: subpassos internos fixos (4 por passo), sem dependência do tempo de render.
- SI em todo lugar. O JSON pode usar psi e ft/s² só com conversão explícita em `Units` (ou já em SI).

---

## 8. Fontes

Regulamentação e dados de tipo:
- 14 CFR 25.473, condições de pouso (10 ft/s, 6 ft/s, spin-up/springback, μ ≤ 0,8): https://www.law.cornell.edu/cfr/text/14/25.473
- 14 CFR 25.337, fatores de carga de manobra (2,5 g / −1,0 g): https://www.law.cornell.edu/cfr/text/14/25.337
- 14 CFR 25.629, estabilidade aeroelástica (VD/MD + 15%, reversão, divergência): https://www.law.cornell.edu/cfr/text/14/25.629
- 14 CFR 25.305, resistência e deformação: https://www.govinfo.gov/content/pkg/CFR-2010-title14-vol1/pdf/CFR-2010-title14-vol1-sec25-305.pdf
- 14 CFR Part 25 Subpart C (25.345 flaps, 25.479/481 atitudes de pouso, 25.561 pouso de emergência): https://law.cornell.edu/cfr/text/14/part-25/subpart-C
- 14 CFR 25.733, pneus: https://www.law.cornell.edu/cfr/text/14/25.733
- 14 CFR 25.1505, VMO/MMO: https://www.law.cornell.edu/cfr/text/14/25.1505
- EASA CS-25 Easy Access Rules: https://www.easa.europa.eu/en/document-library/easy-access-rules/online-publications/easy-access-rules-large-aeroplanes-cs-25
- EASA TCDS IM.A.120 Boeing 737 (Vol. 6 = 737 MAX; MTOW e limites): https://www.easa.europa.eu/en/document-library/type-certificates/aircraft-cs-25-cs-22-cs-23-cs-vla-cs-lsa/easaima120-boeing-737
- EASA TCDS E.115 CFM LEAP-1B: https://www.easa.europa.eu/en/downloads/20810/en
- CFM LEAP (LEAP-1B: 2.780 kg secos, fan de 176 cm, empuxos): https://en.wikipedia.org/wiki/CFM_International_LEAP

Pneus, frenagem e trem (NASA/NACA):
- Smiley & Horne, *Mechanical properties of pneumatic tires with special reference to modern aircraft tires* (NACA TN-4110 / NASA TR R-64): https://ntrs.nasa.gov/citations/19930084870
- Tanner, Stubbs & McCarty, NASA TP-1863 (propriedades estáticas e de rolamento com deriva, relaxação, pneus tipo VII): https://ntrs.nasa.gov/citations/19810015936
- Daugherty & Stubbs, NASA TP-2481 (forças de curva na bequilha inclinada/castering): https://ntrs.nasa.gov/api/citations/19860002055/downloads/19860002055.pdf
- Horne & Dreher, NASA TN D-2056, aquaplanagem (V_p ≈ 9√p): https://ntrs.nasa.gov/citations/19640000612
- Equivalente métrico da fórmula de aquaplanagem (6,36√P rolando, 5,43√P travado): https://www.mdpi.com/2076-3417/11/22/10566
- Yager, Vogler & Baldasare (1990), frenagem de B-737/B-727 em pista seca, molhada, com neve e com gelo: https://ntrs.nasa.gov/citations/19900006586
- Tanner (1972), pneu sob frenagem cíclica e sistema anti-skid: https://ntrs.nasa.gov/citations/19720016364
- Horne, McCarty & Tanner (1976), derrapagens com roda travada e anti-skid: https://ntrs.nasa.gov/citations/19760019083
- Milwitzky & Cook, NACA Report 1154, *Analysis of landing-gear behavior*: https://ntrs.nasa.gov/citations/19930092181
- Relatório NACA sobre μ durante o spin-up (Langley landing loads track) (listado na busca, não lido na íntegra): https://ntrs.nasa.gov/api/citations/19930087609/downloads/19930087609.pdf
- Definição de spin-up/spring-back (patente; o spin-up dura "cerca de meio segundo" no exemplo dela): https://data.epo.org/gpi/EP1451065B1
- Shimmy em rodas rolantes (NASA): https://ntrs.nasa.gov/api/citations/19720005342/downloads/19720005342.pdf
- Bifurcação de shimmy, pressão do pneu e relaxação não constante (Besselink, Ran, Pacejka): https://www.cambridge.org/core/product/1E5DF9BF420C838E25205737E3B0203A/core-reader
- Pacejka, *Tire and Vehicle Dynamics* (Magic Formula, modelo transiente, MF-Swift): https://shop.elsevier.com/books/tire-and-vehicle-dynamics/pacejka/978-0-08-097016-5
- Comprimento de relaxação: https://en.wikipedia.org/wiki/Relaxation_length
- Freios de carbono, desgaste por número de aplicações (patente Boeing): https://patents.google.com/patent/US9815443
- Estimativa de temperatura de freio e turnaround (patente): https://patents.justia.com/patent/20210107441
- Autobrake (RTO = frenagem máxima, níveis): https://en.wikipedia.org/wiki/Autobrake
- Livro-texto de referência (sem URL aberta): N. S. Currey, *Aircraft Landing Gear Design: Principles and Practices*, AIAA, 1988 (cap. 5, amortecedores; razões de pressão 1:4:12; eficiências).

Aeroelasticidade e dinâmica de voo flexível:
- Wright & Cooper, *Introduction to Aircraft Aeroelasticity and Loads* (Wiley), resenha no Aeronautical Journal: https://resolve.cambridge.org/core/journals/aeronautical-journal/article/introduction-to-aircraft-aeroelasticity-and-loads-j-r-wright-and-j-e-cooper-john-wiley-and-sons-the-atrium-southern-gate-chichester-west-sussex-po19-8sq-2007-499pp-illustrated-9000-isbn-9780470858400/7483408001063E2D64FAC80F18C90615
- Reversão de comandos (B-47 etc.): https://en.wikipedia.org/wiki/Control_reversal
- Keyes, Seiler & Schmidt, *Newtonian development of the mean-axis reference frame* (Milne, Waszak & Schmidt): https://dept.aem.umn.edu/~SeilerControl/Papers/2018/KeyesEtAl_18JA_NewtonianDevelopmentOfTheMeanAxisReferenceFrame.pdf
- Revisão do modelo Waszak–Schmidt (MDPI Aerospace): https://www.mdpi.com/2226-4310/6/2/24
- Benchmark da asa de Goland (EI, GJ, m): https://flow.byu.edu/Aeroelasticity.jl/dev/examples/goland-stability
- Asas de alto alongamento, viga flexão-torção e frequências (figuras de asas de transporte): https://www.researchgate.net/publication/273181781_Aeroelastic_Stability_Analysis_of_High_Aspect_Ratio_Aircraft_Wings

Pista, rugosidade e tail strike:
- Transport Canada CI 302-023 (cita FAA AC 150/5380-9 e Boeing D6-81746): https://tc.canada.ca/fr/aviation/centre-reference/circulaires-information/circulaire-information-ci-ndeg-302-023
- BBI, IRI e aceleração no cockpit (limite de 0,4 g; ProFAA): https://doaj.org/article/74980630c43d4d6eabd965c078eba0d1
- Rugosidade de múltiplos eventos em aeroportos (FAA/ProFAA): https://rosap.ntl.bts.gov/view/dot/76957
- Sistema de prevenção de tail strike da Boeing (taxa de fechamento do tail skid): https://patents.google.com/patent/US6761336
- Aviso de tail strike com parâmetros do 737-800 (margem de 3°, 4,5°/s; patente): https://patents.justia.com/patent/20020066829

Código de referência (local, LGPL 2.1, só estudado):
- `references/jsbsim/src/models/FGLGear.cpp/.h`, `FGGroundReactions.cpp`, `FGAccelerations.cpp`
  (PGS segundo E. Catto, *Iterative Dynamics with Temporal Coherence*, 2005), `FGSurface.cpp`,
  `aircraft/737/737.xml`.

Modelo próprio: os números [est] das seções 1.3 e 2.4 vêm de um FE de viga Hermite + torção com 10
elementos e de uma solução estática aeroelástica (`(K − qA)u = qF_δ`) com as distribuições da
seção 1.2. Rodei os scripts no scratchpad da sessão; dá para reproduzi-los a partir das fórmulas aqui.
