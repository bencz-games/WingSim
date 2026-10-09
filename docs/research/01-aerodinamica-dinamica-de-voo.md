# 01 — Aerodinâmica e dinâmica de voo: auditoria do modelo do 737 MAX 8

> Escopo: auditoria do modelo de voo do WingSim (aerodinâmica por faixas + corpo rígido 6-DOF) frente ao
> que um simulador "tipo Level D" de 737-800/MAX precisaria reproduzir. Inclui medições numéricas do modelo
> atual (derivadas de estabilidade, modos dinâmicos, varreduras de α/Mach/efeito solo), comparação com o
> modelo 737 do JSBSim (`references/jsbsim/aircraft/737/737.xml`) e um plano priorizado de implementação.
>
> Arquivos auditados: `src/WingSim.Aircraft/Aerodynamics/{AirfoilModel,AeroSurfaceComponent,AeroBodyComponent}.cs`,
> `src/WingSim.Aircraft/FlightModel/*.cs`, `src/WingSim.Aircraft/Propulsion/TurbofanComponent.cs`,
> `src/WingSim.Physics/RigidBody/*.cs`, `data/aircraft/b737-max8/flight_model.json`,
> `data/aircraft/b737-max8/scripts/FlightControls.cs`, `tests/WingSim.Tests/{B737FlightTests,HandlingDiagnostics}.cs`.
> Documentos irmãos: [02 — dados do 737 MAX 8](02-dados-737-max8.md) (massas, CG, inércias, velocidades),
> [03 — atmosfera/turbulência](03-atmosfera-clima-turbulencia.md),
> [06 — JSBSim como referência](06-jsbsim-referencia.md) (motor, FCS, massa, licenciamento).

---

## 0. Resumo executivo

O núcleo é sólido: corpo rígido em ECEF com RK4 a 240 Hz, faixas que veem `v + ω×r`, downwash com atraso
de transporte (que gera o Cmα̇ "de graça"), polar 360°, Korn + Lock para arrasto de onda, Munk na fuselagem.
Os modos dinâmicos existem e têm a forma certa. **Mas os números ainda não são os de um 737.** Medi o modelo
atual com um harness numérico (seção 1). Os achados mais importantes:

| # | Achado | Medido no WingSim | Alvo / referência | Impacto |
|---|--------|-------------------|-------------------|---------|
| 1 | Estabilidade longitudinal excessiva | Cmα = −3,0 /rad, margem estática ≈ 46 % c̄ (NP ≈ 64–70 % da MAC geométrica) a 250 KIAS | estimativa rígida de livro para a geometria do -800 ≈ −1,8 a −2,2; com η_t, naceles e aeroelasticidade ≈ −1,0 a −1,6; JSBSim 737: −0,6 | avião "pesado" de nariz, Cmδe e trim irreais, SP rápido demais (ωsp 2,6 rad/s) |
| 2 | Leme perde metade da eficácia em deflexão grande, e o curso é cortado acima de 135 KIAS | Cn(δr = 26°) ≈ 0,028, satura a partir de ~20°; VMC estimado 145–167 KIAS | §25.149: VMC ≤ 1,13·VSR; VMCA citado ≈ 108 KIAS (não verificado) exige Cn_max ≈ 0,06–0,07 | **falha de motor na decolagem incontrolável** até ~150–165 kt |
| 3 | Spoilers de rolagem quase inúteis em cruzeiro | spoilers somam só +10 % ao Cl do aileron a 250 kt (ΔCl 0,0037) | dados 2D de spoiler: Δcl quase independente de cl (deslocamento de α₀) | rolagem depende de aileron superestimado (Clδa 0,16 vs 0,10 no JSBSim); p máx. 29–34°/s |
| 4 | Efeito diedro alto | Clβ = −0,26 (CL 0,5) a −0,40 (flap 30) | JSBSim −0,09; faixa indicativa de transporte −0,10 a −0,20 | Dutch roll com φ/β alto, crosswind "rolando" demais |
| 5 | Sem histerese de estol, sem pré-estol não linear, sem CLmax(Mach) | separação é função pura de α (`AirfoilModel.cs:147-149`) | Goman–Khrabrov / tabelas com histerese; buffet boundary | sem aviso aerodinâmico, estol em altitude irrealista, recuperação "limpa" demais |
| 6 | Sem Mach tuck / Mach trim | dCm/dM a 1 g é **positivo** (estável) até M 0,90 | 737: tuck compensado pelo *Mach trim* (FCOM: a partir de M ≈ 0,615) | sem o fenômeno que o sistema real corrige |
| 7 | Efeito solo com sinal de Cm errado | ΔCm = +0,0045 (cabrar) a h/b ≈ 0,14 | transportes: picar no solo (redução de downwash na cauda) | arredondamento (flare) sem a necessidade de "puxar mais" |
| 8 | Inércias possivelmente baixas; CLmax limpo possivelmente alto | Iyy 2,56·10⁶, Izz 3,62·10⁶ kg·m² (em voo); CLmax limpo trimado ≈ 1,50 | doc 02: inércia vazia recomendada 1,0/2,8/3,7·10⁶ (±30 %); CLmax UP implícito ≈ 1,25 (baixa confiança) | períodos SP e Dutch roll curtos; VS limpo possivelmente ~8 % baixo |
| 9 | Propulsão só aplica tração no ponto do motor | `TurbofanComponent.cs` `AddLoads` | ram drag, força normal de entrada, incidência/toe-in do motor | VMCA, arremetida e estabilidade com potência |
| 10 | Sem momentos de articulação / sistema de *feel* | forças na coluna não existem | stick force per g, *feel computer*, blowdown | impossível validar testes de força do Part 60 |

Os resultados atuais dos testes (cruzeiro FL350 M0,78 α 2,2°, N1 86 %, 2023 kg/h; estol limpo 151 kt e
flap 30 120 kt a 66,7 t) passam porque **desempenho** (CL, CD de trimagem) está razoável. O que está fora é a
**qualidade de voo** (derivadas, controle e não linearidades), que ainda não tem nenhum teste com tolerância.

---

## 1. Metodologia

1. Leitura do código e do pacote (citações `arquivo:linha` abaixo referem-se ao estado atual do repositório).
2. **Harness de extração de derivadas** (programa de rascunho fora do repositório, que referencia os assemblies
   de `tests/WingSim.Tests/bin` e reutiliza `SimHarness`): trimar a aeronave com o autopiloto do harness, congelar
   o estado e avaliar `FlightComponent.AddLoads` com perturbações centradas em α, β, p, q, r e nas superfícies.
   - "Quase-estático": antes de cada avaliação, o downwash é convergido (`BeginStep` com dt grande), então
     Cmα inclui dε/dα. "Downwash congelado": sem reconvergir; a diferença dá o termo de atraso (≈ Cmα̇).
   - Tração excluída dos coeficientes (só componentes aerodinâmicos).
   - Referências: S = 127 m², b = 35,92 m, c̄ = 3,96 m (de `flight_model.json:5`).
3. **Identificação de modos no tempo**: doublets de leme (yaw damper on/off), pulso de profundor com comandos
   fixos, degrau de coluna, roda cheia, espiral solta; ajuste por decremento logarítmico.
4. Verificação cruzada por modelo linear (matriz 2×2 de período curto e 4×4 látero-direcional): os valores
   lineares (ωsp 2,67 rad/s, ζ 0,49; DR 1,52 rad/s, ζ 0,15) batem com a identificação no tempo
   (ωsp 2,61, ζ 0,46; DR 1,56, ζ 0,19), o que valida a extração.

Referência geométrica: o pacote usa S = 127 m² e c̄ = 3,96 m. Para o 737-800, Jenkinson [J1] dá 124,6 m² e
MAC 4,17 m. Para o MAX, o doc [02 — dados do 737 MAX 8](02-dados-737-max8.md) sustenta S = 127 m² e deriva
LEMAC x ≈ −17,66 m e CMA ≈ 3,98 m do gráfico de CG do ACAPS. Com isso, o CG de teste fica em ≈ 23 % CMA. As derivadas abaixo são adimensionalizadas com os valores do
pacote. Massa de teste: 66,7 t, CG em x = −18,57 m (≈ 23 % CMA pelo doc 02; ≈ 24 % da MAC geométrica de 4,67 m do
modelo, LEMAC geométrico em x = −17,45 m;
note que a corda de referência do pacote, 3,96 m, não é a MAC da geometria do modelo, que inclui a parte da asa
dentro da fuselagem).

> **Recomendação de processo (P0):** transformar esse harness num teste permanente
> (`tests/WingSim.Tests/StabilityDerivativeTests.cs`) que imprime e verifica as derivadas. Ver §6.

---

## 2. Avaliação do modelo atual

### 2.1 O que está fisicamente certo

- **Cinemática por faixa** (`AeroSurfaceComponent.cs:209-212`): cada faixa vê `v_ar + ω×r + downwash`. Por isso
  Clp, Cnr, Cmq, Clr, Cnp, guinada adversa, estol assimétrico e parafuso surgem da geometria. As derivadas
  de amortecimento medidas têm sinal e ordem de grandeza corretos.
- **Teoria de enflechamento simples** (`AeroSurfaceComponent.cs:214-223`): só a componente normal ao eixo da
  envergadura gera sustentação; o Mach normal entra em Prandtl–Glauert e Korn. É o padrão em código por faixas
  (X-Plane faz algo equivalente).
- **Downwash com atraso de transporte** (`AeroSurfaceComponent.cs:183-191`): ε = 2·CL_w/(π·AR) passando por um
  atraso de primeira ordem τ = l/V. É exatamente o modelo clássico que gera Cmα̇. Medido: o "congelado − quase-
  estático" dá ΔCmα = −1,69 /rad, o que equivale a Cmα̇ ≈ −1,69 · 2l/c̄ ≈ **−15 /rad**. O JSBSim 737 usa
  Cmα̇ = −16 (`737.xml:796-806`). Ótimo acerto.
- **Flaps de fenda/Fowler** com τ de Glauert, crescimento de corda e perda viscosa separada para superfícies
  "plain" (`AirfoilModel.cs:103-115`).
- **Polar 360°** com placa plana e centro de pressão móvel (`AirfoilModel.cs:139-144`): comportamento pós-estol
  limitado mas contínuo, sem buracos numéricos em α grande (importante para upset/parafuso).
- **Arrasto de onda** por Korn + lei de 4ª potência de Lock (`AirfoilModel.cs:173-182`): forma recomendada
  por Mason/Gur. Na varredura a CL de 1 g em FL350, CD mínimo em M 0,80 (0,0305), +3 counts em M 0,82,
  +16 counts em M 0,84, +160 counts em M 0,90. A divergência fica ~0,01–0,02 de Mach tarde demais, mas a
  forma é boa.
- **Fuselagem com momento de Munk** e arrasto de fluxo cruzado (`AeroBodyComponent.cs:74-77`). A contribuição
  medida (ΔCmα = +0,72 /rad) bate com a fórmula empírica de Gilruth/Multhopp
  (K_f·w_f²·L_f/(S·c̄) ≈ 0,0115·3,76²·39,5/(127·3,96) ≈ 0,73 /rad).
- **Efeito solo** por McCormick/Wieselsberger (φ = (16h/b)²/(1+(16h/b)²)) no arrasto induzido e no AR efetivo,
  e redução do downwash na cauda (`AeroSurfaceComponent.cs:171-181, 188`).
- **Padrão de estol**: com torção de −2° na ponta (`flight_model.json:39`), o estol limpo começa entre y ≈ 4 e
  10 m e a ponta (y ≈ 16 m) fica colada até α ≈ 18°. Com flap 30, a região flapeada estola primeiro (α ≈ 16°)
  e a região do aileron segura até 20–22°. Comportamento benigno e plausível.
- **Equações do corpo rígido** (`RigidBodyIntegrator.cs`): Euler completo com `ω × (Iω + h_rotor)`, gravidade J2,
  Coriolis e centrífuga, aerodinâmica com `ω` relativo à Terra. Correto para um simulador Level D.
- **Fugoide** emergente: T = 66,8 s, ζ = 0,035 a 250 KIAS/10 000 ft. A fórmula de Lanchester dá
  T ≈ π√2·V/g = 67 s e ζ ≈ 1/(√2·L/D) = 0,042 com L/D = 16,8. Coerente.

### 2.2 Derivadas medidas × JSBSim 737 × referência

Condição A: 250 KIAS, 10 000 ft, M 0,45, flaps 0, α 3,4°. Condição B: M 0,78, FL350, α 2,3°.
Condição C: 150 KIAS, flap 30, trem embaixo, α 4,2°. Derivadas por radiano; taxas adimensionais
(pb/2V, qc̄/2V, rb/2V). JSBSim: `references/jsbsim/aircraft/737/737.xml:440-880` (modelo de 737-300/400:
S = 108,8 m², b = 28,9 m, c̄ = 3,75 m; nível "Aeromatic", sem validação declarada, ver `737.xml:16-25`).

| Derivada | WingSim A | WingSim B | WingSim C | JSBSim 737 | Faixa indicativa de transporte a jato* | Avaliação |
|----------|-----------|-----------|-----------|------------|-----------------------------------|-----------|
| CLα | 6,55 | 8,11 | 6,74 | 4,35 (tabela) | 5,0–5,8 (baixo Mach) | ~10–15 % alto; JSBSim baixo demais |
| Cmα | **−3,04** | **−3,46** | **−2,61** | −0,6 | −0,5 a −1,6 | **~1,5–3× estável demais** |
| SM = −Cmα/CLα | **46 %** | **43 %** | **39 %** | 14 % | 5–25 % | ver §2.3.1 |
| Cmq | −52 | −66 | −49 | −27 | −20 a −35 | ~1,5–2× (cauda longa do -800 explica parte) |
| Cmα̇ (atraso do downwash) | ≈ −15 | ≈ −24 | ≈ −14 | −16 | −5 a −20 | ok |
| Cmδe | −2,70 | −2,70 | −2,67 | −1,2 | −1,2 a −1,8 | alto (consequência de V_H e de η_t = 1) |
| CLδe | 0,56 | 0,57 | 0,56 | 0,2 | 0,3–0,4 | alto |
| Cm_ih (estabilizador) | −4,68 | −5,97 | −4,34 | — | −2,5 a −4 | alto |
| CYβ | −0,74 | −0,88 | −0,87 | −1,0 | −0,7 a −1,0 | ok |
| Clβ | **−0,26** | **−0,32** | **−0,40** | −0,09 | −0,10 a −0,22 | **~2× alto** (§2.3.4) |
| Cnβ | 0,18 | 0,26 | 0,17 | 0,26 | 0,12–0,25 | ok |
| Clp | −0,63 | −0,80 | −0,64 | −0,4 | −0,3 a −0,5 | ~30–50 % alto |
| Cnp | +0,044 | +0,087 | +0,010 | 0 | −0,1 a +0,05 | ok/alto em cruzeiro |
| Clr | 0,16 | 0,19 | 0,26 | 0,09 | 0,1–0,3 | ok |
| Cnr | −0,26 | −0,32 | −0,26 | −0,35 | −0,25 a −0,35 | ok |
| Clδa (por superfície, antissimétrico) | 0,164 | 0,164 | 0,163 | 0,10 | 0,06–0,12 | ~1,5× alto (§2.3.3) |
| Cnδr (linear, δ≈0) | 0,131 | 0,135 | 0,129 | 0,20 | 0,10–0,15 | ok em δ pequeno; **ruim em δ grande** |
| Cn(δr máx.) | 0,028 (flap 5) | — | — | 0,07 (linear até 20°) | ≥ 0,06 | **P0** |

\* Faixa indicativa: estimativa do autor a partir da literatura de transportes (Roskam, *Airplane Flight
Dynamics* Part I, Apêndice B; Heffley & Jewell, NASA CR-2144 [H2], para 747/CV-880; 737 do JSBSim [JS]). **Não são
dados do 737 verificados.** Os valores tabelados de CR-2144 estão em imagens escaneadas e não foram transcritos aqui.
Heffley & Jewell lembram que derivadas identificadas em voo têm incerteza típica de 10–25 %. Use a coluna como
ordem de grandeza, não como tolerância de teste.

Modos medidos (250 KIAS, 10 000 ft, 66,7 t):

| Modo | WingSim | Linear com derivadas do JSBSim (mesma massa/inércia) |
|------|---------|-------------------------------------------------------|
| Período curto | ωn 2,61 rad/s, ζ 0,46, CAP 0,54 | ωn 1,25 rad/s, ζ 0,67, CAP 0,19 |
| Fugoide | T 66,8 s, ζ 0,035 | — |
| Dutch roll, YD off | T 4,1 s, ωn 1,56 rad/s, ζ 0,19 (FL350: ωn 1,76, ζ 0,125) | ωn 1,84, ζ 0,17 (FL350: 1,83 / 0,11) |
| Dutch roll, YD on | ωn 1,44, ζ 0,61 | — |
| Rolamento | τr ≈ 0,33 s; roda cheia: 30° em 1,46 s, p máx. 34,5°/s | τr 0,50 s |
| Espiral (YD on) | estável, 15° → 8,4° em 40 s (τ ≈ 46 s) | τ ≈ 200 s (quase neutra) |
| Roda cheia, flap 30, 140 KIAS | 30° em 2,30 s, p máx. 17,4°/s | — |
| Degrau de coluna (2,2° de profundor) | Δnz 0,38 g, ≈ 5,8° de profundor por g | — |

### 2.3 Problemas específicos (por arquivo e linha)

#### 2.3.1 Margem estática ~2× maior que a de um transporte (P0)

Decomposição de dCm/dα (condição A): asa −0,31; estabilizador −3,49; fuselagem +0,72; naceles +0,04;
deriva 0. Ou seja, o ponto neutro (manche fixo) está ≈ 1,8 m atrás do CG. A cauda está "certa" para a
geometria (a_t ≈ 4,3/rad, V_H ≈ 1,14 contra 1,10 do 737-800 em [J1], dε/dα ≈ 0,36–0,43).

Uma estimativa de livro para o **avião rígido** com a geometria do -800 (a_t 4,3, η_t 0,9, 1 − dε/dα ≈ 0,6–0,7,
S_h/S 0,26, l_h/c̄ 4,24, fuselagem +0,75, naceles +0,2, CG a ~25 % MAC) dá Cmα ≈ −1,8 a −2,2/rad. O modelo atual
(−3,0) está mais estável que isso. O avião real é ainda menos estável que o rígido, por causa dos efeitos abaixo.
Em resumo: o alvo plausível fica em −1,0 a −1,6/rad, e o −0,6 do JSBSim provavelmente é baixo demais para o -800.
Os efeitos que **tiram** estabilidade e faltam no modelo:

1. **Razão de pressão dinâmica na cauda η_t = 1** (implícito em `AeroSurfaceComponent.cs:226`). DATCOM e Roskam
   usam η_t ≈ 0,85–0,95 por causa da esteira da asa/fuselagem e da camada limite da fuselagem.
2. **dε/dα sem geometria**: ε = 2·CL/(π·AR) (`AeroSurfaceComponent.cs:188`) é a fórmula da asa elíptica no plano
   da esteira. O DATCOM 4.4.1 usa dε/dα = 4,44·[K_A·K_λ·K_H·√(cos Λc/4)]^1,19, que depende de AR, afilamento e
   da posição vertical e longitudinal da cauda. Com a geometria do -800, isso dá entre ~0,28 (cauda bem acima do
   plano da esteira) e ~0,45 (cauda próxima da esteira em α alto). O modelo usa 0,36–0,43. Não é aí que está o
   grosso do erro, mas o valor deve vir da geometria e variar com α (posição da esteira, §3.3). O AR usado também
   está errado: é 9,6, inflado pelos winglets (`flight_model.json:29`). Winglets reduzem o arrasto induzido, mas o
   downwash na cauda é o da envergadura geométrica.
3. **Fuselagem**: o Munk está certo, mas falta o *upwash* à frente da asa sobre a fuselagem (Multhopp), que
   aumenta a contribuição desestabilizadora. Também falta a mudança do centro aerodinâmico asa+corpo
   (carry-over de sustentação), e a raiz da asa dentro da fuselagem (`flight_model.json:36`, y = 0) é tratada
   como asa livre.
4. **Naceles**: o modelo de corpo esbelto (`AeroBodyComponent.cs:74-77`) dá só +0,04. Naceles de turbofan
   grandes, montadas à frente do bordo de ataque, funcionam como "asa anelar" e geram força normal
   C_Nα ≈ 2 na área frontal (e mais com o escoamento de entrada). No 737 MAX, a LEAP-1B maior e mais à frente
   é exatamente a causa do *pitch-up* em α alto que motivou o MCAS (§3.3, §3.16).
5. **Aeroelasticidade**: a flexão da fuselagem e do estabilizador reduz a eficácia da cauda em q alto (tipicamente
   10–20 % num transporte), e a flexão da asa enflechada lava as pontas e move o centro aerodinâmico para a
   frente. Está no roadmap (`structure.beam`).
6. **Inércia de arfagem** possivelmente baixa (§2.3.7). Não muda a margem, mas aumenta ωsp.

Consequências observáveis: ωsp 2,6 rad/s (JSBSim: 1,25), profundor ~5,8°/g, Cmδe −2,7. Para o piloto,
o 737 do WingSim "ganha nariz" rápido e trima com muita autoridade. Teste a acrescentar: estimar o ponto
neutro e verificar que o CG traseiro certificado (limite do AFM/W&B, tipicamente ~30–35 % MAC em transportes;
não verificado para o MAX) fica pelo menos 5 % c̄ à frente dele, e que Cmα fica em −1,0 a −1,6/rad (tolerância
larga: −0,6 a −2,0) no meio do envelope de CG.

#### 2.3.2 Leme: saturação viscosa exagerada e limitador de curso (P0)

- `AirfoilModel.cs:107-109`: para superfícies "plain", `viscousEff` cai linearmente de 0,95 (5°) a 0,45 (25°).
  Em δ = 26° sobra 0,475, contra K' ≈ 0,55–0,65 do DATCOM para c_f/c ≈ 0,3 (Fig. 6.1.1.1-40 do DATCOM;
  Roskam Part VI). Medido: Cn(δr) = 0,0107 a 5°, 0,0198 a 10°, 0,0254 a 15°, 0,0283 a 20°, **0,0279 a 26°**,
  ou seja, o leme não ganha nada entre 20° e 26°. A perda real que importa é outra: no GTM da NASA, a eficácia do
  leme cai ~66 % em α = 30° [N2]. Essa perda depende do estado de separação da deriva/fuselagem, e hoje não está
  modelada.
- `FlightControls.cs:86`: `travel = 26·min(1, (135/IAS)²)`. Em 160 KIAS sobram 18,5°. No teste dinâmico de
  motor inoperante (flap 5, 5° de inclinação para o motor bom), o leme saturou em 18,4° a 160 KIAS só para
  equilibrar. Isso não corresponde ao 737NG/MAX, cujo curso total é ±26° e cuja limitação em alta velocidade vem
  do *blowdown* hidráulico (momento de articulação × pressão do PCU) e do *rudder pressure reducer*, e não de uma
  lei 1/V² que já começa em 135 kt.
- Estimativa estática de VMCA do modelo: Cn_max ≈ 0,029, T ≈ 119 kN por motor, braço 5,03 m →
  V ≈ 86 m/s ≈ **167 KIAS** sem derrapagem (≈ 145 KIAS usando β favorável). A Boeing não publica o VMCA. O único
  valor encontrado (≈ 108 KIAS) vem de fonte secundária não verificada. Mas o §25.149 exige VMC ≤ 1,13·VSR, e o
  V2 com flap 5 do 737 a ~67 t fica perto de 145–150 kt. Com o modelo atual, o VMC fica no V2 ou acima dele.
  Hoje, uma falha de motor em V1 é incontrolável.

#### 2.3.3 Spoilers: modelo multiplicativo (P0/P1)

`AirfoilModel.cs:118`: `spoilerLift = 1 − 0,55·sin(δs)^1,3` multiplica todo o cl da faixa (`:151`). Isso torna
o efeito do spoiler proporcional ao cl local. Dados de spoiler (NACA TR-1180/DATCOM 6.1.1.1, ESDU 14004)
mostram que o spoiler age principalmente como **deslocamento de α₀** (Δcl aproximadamente constante na região
linear, encolhendo perto de CLmax). Consequências medidas:
- em cruzeiro (CL ≈ 0,5), os 4 spoilers de voo a 38° acrescentam só ΔCl = 0,0037 aos ailerons (0,0357);
- com speedbrake em FLIGHT DETENT e flap 30, ΔCD = **−0,002** (o arrasto *diminui*, porque o arrasto induzido cai
  mais do que o arrasto do spoiler sobe). No avião real o speedbrake sempre aumenta o arrasto de forma clara;
- para compensar, o aileron precisou ficar ~1,5× mais eficaz que o esperado (Clδa 0,164 vs ~0,10). Com a
  rolagem passando a depender quase só do aileron, a roda cheia a 250 kt dá 30° em 1,46 s e p máx. de 34°/s.
  Isso atende com folga o MIL-F-8785C (Classe III, Cat. B: 30° em 2,0 s), mas fica acima do que se espera de um
  737 (~15–25°/s, estimativa sem fonte pública). A distribuição entre aileron e spoiler está errada mesmo que o
  total pareça plausível;
- não há *reversão* em deflexão pequena (efeito real em spoilers sem fenda abaixo de ~5–10°), nem atraso
  (o spoiler leva ~0,1–0,3 s para "pegar"), nem o pico de guinada pró-verso, nem ΔCm.

Na mesma linha: o aileron em faixas não tem perda de borda/lifting-line (§2.3.5). O incremento do aileron fica
preso às faixas onde ele está, com a inclinação de asa finita global, o que superestima o Cl de superfícies
parciais perto da ponta.

#### 2.3.4 Efeito diedro (Clβ) ~2× alto (P1)

Clβ medido: −0,26 em CL 0,5; −0,40 com flap 30. Fontes no modelo: diedro geométrico de 6°, enflechamento via
teoria de enflechamento simples (com β, a semiasa a barlavento "perde enflechamento" e cada faixa vê
q_n ∝ cos²(Λ ∓ β)), a deriva acima do CG (Cl_δr = −0,033 indica braço vertical grande) e a componente de
fluxo cruzado na fuselagem. **Falta** a interferência asa-corpo de asa baixa: o fluxo cruzado em torno da fuselagem
cria *downwash* na semiasa a barlavento de uma asa baixa, o que **reduz** o efeito diedro
(DATCOM 5.2.2.1: ΔClβ = +1,2·√A·(z_w/b)·(2d/b), positivo para asa baixa). É exatamente por isso que o 737 tem
6° de diedro. Além disso, a teoria de enflechamento simples tende a superestimar ∂CL/∂β de asas de AR alto com
sweep moderado. Consequências: razão φ/β do Dutch roll alta (2,5 medido), espiral fortemente estável (τ ≈ 46 s
contra ~200 s com JSBSim), e pouso com vento cruzado exigindo muito aileron para manter asas niveladas.

#### 2.3.5 Distribuição de sustentação fixa (Schrenk) e ausência de lifting-line (P1)

`AeroSurfaceComponent.cs:360-375`: a distribuição de Schrenk multiplica a inclinação de cada faixa e é
calculada uma vez, na carga. Ela não muda com flap, aileron, Mach, β ou estol parcial. Então:
- o incremento de sustentação de um flap parcial não "vaza" para as faixas vizinhas, e não há o downwash induzido
  que reduz a eficácia de superfícies parciais (aileron, flap interno);
- a progressão do estol depende de `liftDist` fixo, não do carregamento real (que, com flaps baixados, se
  concentra no interior);
- a mesma inclinação finita global (Helmbold com AR 9,6, `AirfoilModel.cs:84-90`) entra em todas as faixas.

Solução de custo baixo (P1): um **método de Weissinger/VLM reduzido pré-computado** — uma matriz de influência
de ~30 painéis por semiasa (Γ = A⁻¹·α_local), invertida uma vez no `BuildStrips`. Em tempo real, o custo é um
produto matriz-vetor 60×60 por avaliação, ≈ 3,6 k multiplicações, irrelevante a 240 Hz × 4 estágios. Isso dá
distribuição de carga correta com deflexões assimétricas, Clp, Clδa e efeitos de β de forma consistente.
Alternativa: correção de AR por faixa (método de "strip com downwash induzido local" de Phillips & Snyder,
lifting-line numérico não linear), que também converge bem com uma iteração por passo usando o Γ do passo
anterior.

#### 2.3.6 Estol e pós-estol (P0/P1)

- `AirfoilModel.cs:121-136`: o cl é **linear até CLmax** e só arredonda depois do α de estol. Num 737 real a
  curva começa a amolecer bem antes (o "knee" aparece por volta de 70–80 % de CLmax). Medido: CL limpo de 1,40
  em 11°, 1,50 em 12°, pico de 1,505 em 13° e queda para 1,14 em 17°; com flap 30, pico de 2,53 em 16° e queda
  para 1,54 em 20° (−39 % em 4°), uma queda abrupta demais.
- `:147-149`: separação = `SmoothStep(α)`, sem estado. **Não há histerese**: ao baixar o nariz, o fluxo recola
  no mesmo α em que descolou. Em túnel, a recolagem de asas de transporte acontece 2–5° abaixo, e é isso que
  torna a recuperação de estol exigente.
- Cm em estol (varredura limpa com cauda trimada): o Cm fica cada vez mais negativo até α ≈ 17° e depois
  *aumenta* (dCm/dα > 0) entre 17° e 21°, uma região localmente instável que aparece por acaso, sem calibração.
  O comportamento real do 737NG é nariz para baixo no estol, com *pitch-up* moderado em α alto no MAX sem
  MCAS (§3.3, §3.16).
- **CLmax limpo provavelmente alto**: a varredura trimada dá 1,50, e o teste `StallSpeed` mede 151 kt a 66,7 t
  (CL ≈ 1,39 em voo dinâmico). O doc 02 deriva, das velocidades de manobra/Vref, CLmax trimado implícito
  (S = 127 m²) de UP ≈ 1,25, F1 ≈ 1,53, F5 ≈ 1,91, F15 ≈ 2,0, F30 ≈ 2,34 e F40 ≈ 2,51, com confiança média/baixa.
  Isso dá VSR limpo ≈ 159 kt a 66,7 t. Flap 30 está coerente (modelo 2,53 estático/120 kt; doc 02 ≈ 117 kt).
  Com a curva de joelho suave (P0-5), o CLmax limpo deve cair para ~1,25–1,35. A faixa do teste (135–160 kt) é larga
  demais para pegar isso.
- **CLmax não depende de Mach** (`AirfoilModel.cs:114`). Acima de M ≈ 0,3, CLmax cai e o limite passa a ser o
  buffet. Em FL350, a prática operacional é voar com ~1,3 g de margem até o buffet, enquanto o modelo aceita
  CL ≈ 1,5 com ondas de choque.
- `B737FlightTests.StallSpeed` mede a menor velocidade em voo nivelado com o autopiloto, sem controlar a taxa
  de desaceleração (§25.201 exige ≤ 1 kt/s) nem identificar o estol (picada, buffet, *stick shaker*).

#### 2.3.7 Massa e inércia (P1)

`flight_model.json:10`: `emptyInertia` = [910 000, 2 540 000, 3 390 000, 50 000]. Com payload e combustível,
o resultado é Ixx 1,13·10⁶, Iyy 2,56·10⁶, Izz 3,62·10⁶ kg·m². Estimativa de Roskam (Part V) com raios de
giração adimensionais de bimotores a jato (R̄x ≈ 0,25, R̄y ≈ 0,36–0,38, R̄z ≈ 0,45–0,46):
Ixx = m·b²·R̄x²/4 ≈ 1,35·10⁶; Iyy = m·L²·R̄y²/4 ≈ 3,4–3,8·10⁶; Izz = m·((b+L)/2)²·R̄z²/4 ≈ 4,8–5,0·10⁶.
Essa conta, com a massa total, é pessimista: a carga paga e o combustível ficam perto do CG e pesam menos do
que os R̄ supõem. O doc 02 (§3.4) compara cinco métodos para o avião **vazio** e recomenda 1,0/2,8/3,7·10⁶ kg·m²
(Ixz 1,0·10⁵, ±30 %), contra os atuais 0,91/2,54/3,39·10⁶. Conclusão: Iyy e Izz provavelmente estão 10–30 % baixos,
o que encurta o Dutch roll (4,1 s) e aumenta ωsp em ~5–15 %. Adote os valores do doc 02 e mantenha um teste de
sanidade dos raios de giração.

#### 2.3.8 Compressibilidade só no arrasto e na inclinação (P1)

- `AirfoilModel.cs:97-100`: Prandtl–Glauert no Mach normal, com limite em 0,88. Funciona até M_dd. Depois de
  M_dd não há queda de CLα, deslocamento do centro aerodinâmico para trás, nem perda de eficácia de profundor e
  aileron.
- Não há ΔCm(M). Na varredura a CL de 1 g, dCm/dM é positivo (estável) até M 0,90. O 737 real tem *tuck*
  (tendência de picar com o aumento de Mach), compensado pelo *Mach trim* do FCC a partir de M ≈ 0,615
  (FCOM 737NG, *Flight Controls*; documento não público, valor não verificado aqui).
  Mach tuck é um fenômeno de qualificação para treino (*Mach trim fail*).
- Não há fronteira de buffet, buffet como vibração (entrada para *motion cueing*/som) nem *shock stall*.

#### 2.3.9 Efeito solo: sinal de ΔCm (P1)

Varredura flap 30, 140 kt, α 6°, CG a h = 5 m: ΔCL +3,8 %, ΔCD −6,4 %, ΔCm **+0,0045** (cabrar). Num transporte
com cauda convencional, o efeito solo **pica** o avião (o downwash na cauda cai mais do que a sustentação da asa
sobe), e o piloto precisa de mais coluna no flare. A redução de ε na cauda usa φ calculado na altura da própria
cauda (`AeroSurfaceComponent.cs:188`), que é maior que a da asa, e o aumento de CL_w aumenta ε ao mesmo tempo.
O resultado líquido fica com o sinal errado. Use o modelo de imagem para o downwash na cauda (§3.10):
`ε_ge = ε_hs(Δx, z_t − z_w) − ε_hs(Δx, z_t + z_w + 2h_w)`, em que ε_hs(Δx, Δz) é o downwash de um vórtice-ferradura de
semienvergadura b'/2 = π·b/8 com a circulação da asa, avaliado na cauda. O segundo termo é a contribuição do vórtice
imagem abaixo do solo. Alternativa: tabelas de ESDU 72023. O JSBSim 737 usa fatores tabelados kCLge (até 1,203 em h/b = 0) e kCDge (até 0,048)
(`737.xml:452-492`), sem ΔCm.

#### 2.3.10 Propulsão-célula (P1)

`TurbofanComponent.cs:174-175`: só a força de tração ao longo de um eixo fixo, no ponto do motor. Faltam:
- **Arrasto de captura (*ram drag*) e força normal de entrada**: F_N = ṁ·V·sin(α_inlet), aplicada no bocal,
  à frente do CG. É desestabilizante em arfagem e guinada, e cresce com a potência em baixa velocidade
  (arremetida). A tração líquida deve ser separada em bruta (ao longo do eixo do motor) e de captura (ao
  longo do vento relativo). Com β, isso gera momento de guinada que entra no VMCA.
- **Momento de tração**: existe, porque o motor está em z = 2,3 m e o CG em z ≈ 0,6 m, o que dá um braço de
  ≈ 1,7 m e cabra com potência. Isso é real no 737 (mudança de potência → mudança de atitude, "pitch-power
  couple"). Confirmar o ângulo de incidência do motor (o 737 tem o eixo do motor inclinado ~2–3° para cima e
  convergência *toe-in*).
- **Moinho de vento e arrasto de motor parado**: durante esta auditoria foi acrescentado o *windmilling*
  (`TurbofanComponent.cs:133-140`: N1 ∝ Mach e arrasto ½ρV²·0,6 m²), mas só em *flame-out* por falta de
  combustível. Falta uma entrada de falha por motor (corte de combustível/*engine fire*), *spillage* e a
  sequência de *rundown*. O arrasto de motor parado de um turbofan grande é ≈ 0,5–1 % da tração de decolagem a V2
  e importa para o desempenho com um motor.
- **Efeitos de jato**: entranhamento e mudança de downwash na cauda pela esteira do jato (pequeno no 737, cuja
  cauda está acima do jato); influência do jato no flap (sopro) desprezível no 737.
- No início da auditoria, o Mach do motor e o atraso do downwash usavam `state.VelocityBody` (velocidade em relação
  ao solo). Isso já foi corrigido em paralelo: agora usam `StepContext.TrueAirspeed`
  (`AircraftFlightModel.cs:118`, `TurbofanComponent.cs:129`, `AeroSurfaceComponent.cs:186`). Manter um teste
  com vento forte que verifique que o equilíbrio em voo não depende do vento.

#### 2.3.11 Comandos de voo: sem momentos de articulação nem *feel* (P1)

`FlightControls.cs` mapeia coluna → ângulo de superfície diretamente, com limite de taxa. Para um 737 (comandos
hidráulicos irreversíveis com *feel* artificial):
- a força na coluna vem do *Elevator Feel Computer* (função de q e posição do estabilizador) + mola de
  centragem + amortecedor; o profundor do 737 também tem *balance tabs* e *blowdown* em q alto;
- aileron: unidade de *feel* com mola; os spoilers só começam a subir depois de um trecho inicial de roda
  (o script usa 10 %, `FlightControls.cs:18`);
- leme: *feel* por mola e *rudder pressure reducer*.
Sem modelo de hinge moment (C_h = C_h0 + C_hα·α + C_hδ·δ), o *blowdown* (limite de deflexão quando o momento
aerodinâmico excede a capacidade do PCU, P·A·braço) e a força por g não podem ser validados.

#### 2.3.12 Detalhes menores

- `AirfoilModel.cs:154-155`: o arrasto de perfil usa `clLinear` (não limitado). Após o estol, cdLift·clLinear²
  continua crescendo. É pequeno, mas incoerente.
- `AirfoilModel.cs:111-112`: o incremento de flap usa `finiteSlope` sem 1/β, mas α₀ é deslocado com `slope`
  (com 1/β). Com Mach, a eficácia do flap/aileron cai como 1/β sem querer. Em contrapartida, falta a queda real
  de eficácia por compressibilidade e aeroelasticidade.
- `AeroSurfaceComponent.cs:252`: o CL da superfície é a soma das forças normais, incluindo a componente de
  arrasto. Para o downwash, use a sustentação perpendicular ao vento.
- A asa inclui faixas dentro da fuselagem (y < 1,88 m), com perfil e arrasto completos, além do arrasto da
  própria fuselagem. É uma dupla contagem leve de atrito (≈ 3 % da área).
- Winglet (split scimitar do MAX) não é superfície: só infla o AR (9,6). Faltam a força lateral do winglet,
  ΔClβ, ΔCnβ e o efeito na distribuição de carga perto da ponta.
- `B737FlightTests.TakeoffFlaps5` verifica distância e taxa de subida, mas não a atitude em rotação/V2, nem a
  sensibilidade a *tail strike*.

---

## 3. Fenômenos que um modelo "tipo Level D" de 737 precisa capturar

Legenda do estado: ✅ presente e razoável · ⚠️ presente mas grosseiro/incorreto · ❌ ausente.

### 3.1 Curva de sustentação, estol e histerese — ⚠️

**Por que importa:** o FFS Level D é avaliado em aproximação ao estol (*stall warning*, *buffet*, *stick
shaker*) e, para FFS usados em treino de estol e UPRT (regra de *Extended Envelope and Adverse Weather Event
Training*, em vigor desde 2019), em **estol completo e recuperação**. O Part 60, Attachment 7, exige um modelo
válido até pelo menos 10° de α além da identificação do estol, com histerese, efeitos de Mach e de α̇, roll-off,
degradação látero-direcional e buffet [F3]. O piloto precisa sentir o amolecimento da
curva (mais coluna por grau de α), o buffet, a queda de asa e a recolagem atrasada.

**Como modelar (tempo real):**
1. Curva estática por faixa com joelho suave. Um padrão é o modelo de Kirchhoff/Helmholtz usado por Goman e
   Khrabrov e por Leishman–Beddoes:
   `cl = cl_α·(α − α₀)·((1 + √f)/2)²`, com ponto de separação `f(α) = 1/(1 + exp(σ₁·(α − α*)))`.
   Isso gera o amolecimento antes de CLmax naturalmente; σ₁ controla a abruptidade (calibrar por configuração:
   com slats o estol tende a ser mais suave) e α* fica perto do α de CLmax.
2. **Histerese de separação dinâmica (Goman–Khrabrov, 1994)**: um estado por faixa (ou por grupo de faixas)
   `τ₁·ḟ + f = f₀(α − τ₂·α̇)`, com τ₁ o tempo de relaxação e τ₂ o atraso da separação. Em perfil 2D,
   τ₁ ≈ 4 c/U [GK, Ayancik & Mulleners]; nas constantes default de Leishman–Beddoes, T_f ≈ 3 e T_p ≈ 1,7
   semicordas [LB]. Para uma asa 3D de transporte, comece com τ₁ ≈ 5–15 c/V e τ₂ ≈ 1–5 c/V, e **calibre** pelo laço
   de histerese desejado (recolagem 2–5° abaixo). Com α diminuindo, f recupera com τ₁, o que dá o laço de
   histerese. O programa de transporte genérico da NASA (GTM, modelos de 5,5 % e 3,5 %) registra histerese e efeitos
   não estacionários no estol, mas não publica constantes [N2]. Custo: uma EDO de 1ª ordem por faixa,
   integrada no `PreStep` (fora do RK4) ou como estado aumentado.
3. **CLmax(M)**: ΔCLmax ≈ −k·(M − 0,2) acima de M 0,2–0,3 (DATCOM 4.1.3.4 / fronteira de buffet). No 737,
   calibrar pela margem de buffet de 1,3 g usada na operação (as tabelas de buffet do FCOM/QRH não são públicas;
   ver §4.4). AC 25-7D §10 trata dos ensaios de buffet onset [F2].
4. Estol assimétrico e queda de asa: com histerese por faixa, a asa que estola primeiro (por β ou p) mantém o
   estol mais tempo → rolamento autossustentado e realista. Adicionar uma pequena perturbação determinística
   (semente fixa) da assimetria de α* esquerda/direita (±0,2–0,5°, a calibrar contra o limite de ~20° de
   rolagem do §25.203).

**Estado:** curva linear até CLmax, sem histerese, sem CLmax(M) (§2.3.6).

### 3.2 Pós-estol e α alto — ⚠️

**Por que importa:** recuperação de *upset*, picada e *deep stall*. O FFS só precisa ser "representativo"
além do envelope de dados de voo (o Part 60 aceita modelo de engenharia/túnel, com avaliação subjetiva de
piloto), mas sem buracos e com tendências corretas: perda de eficácia do aileron, autorrotação, aumento de CD
para ~1,2–1,6 em α 30–50°.

**Como modelar:** manter a placa plana atual (`AirfoilModel.cs:139-144`), mas: (a) usar CN90 de corpo inteiro
calibrado (asa com flap ≈ 1,8–2,0; já existe `Cd90`); (b) usar f do item 3.1 como peso da mistura (em vez de
SmoothStep); (c) eficácia de controle em função de f (aileron em região separada perde 50–80 %);
(d) fuselagem em fluxo cruzado com C_Dc(Re, M) e geração de vórtices de nariz (assimetria de guinada em
α > 30°) para parafuso.

**Estado:** placa plana contínua, sem calibração; perda de eficácia de controle não depende do estado de separação.

### 3.3 *Pitch break* — ⚠️/❌

**Por que importa:** é o "sinal" do estol para o piloto e define se a aeronave é recuperável sem automatismos.
O 737NG tem nariz para baixo moderado no estol. No MAX, as naceles LEAP-1B maiores e mais à frente geram
sustentação em α alto, reduzindo a estabilidade (Cmα menos negativo, chegando a perto de neutro) perto do
estol em configuração limpa. Isso afeta a curva força × α e motivou o MCAS. O resumo da FAA cita os §§25.143, 201, 203, 251 e 255 [F4],
que exigem força na coluna crescendo com α.

**Como modelar:** emerge de três termos: (1) separação na raiz × ponta (a sequência de estol desloca o
centro de pressão); (2) **downwash na cauda com posição da esteira** (quando a asa estola, ε cai; com a cauda no
plano da esteira, a cauda perde ou ganha eficácia); (3) força normal das naceles e da fuselagem. Para (2), o
downwash deve depender do CL efetivo *e* da posição vertical da cauda em relação à esteira:
z_wake(α) ≈ z_wake0 − l_t·sin(α − ε), com ε multiplicado por uma função de espessura da esteira
(η_t e ε caem quando a cauda entra na esteira separada). Calibrar ΔCm_nacelle(α) para reproduzir a "coluna leve" perto do estol
descrita no resumo da FAA sobre o MAX [F4]. O GTM mostra queda de estabilidade de arfagem em α ≈ 10–14° por estol
externo e downwash na cauda [N2].

**Estado:** Cm no estol emerge "por acaso"; ε é uniforme e não depende de α além de CL.

### 3.4 Aerodinâmica não estacionária — ⚠️

**Por que importa:** o amortecimento de arfagem (Cmq + Cmα̇) define o período curto. Em transportes, as
frequências reduzidas são baixas (k = ωc̄/2V ≈ 0,03 para o período curto a 250 kt), então efeitos de
Theodorsen/Wagner na asa são pequenos para a dinâmica de corpo rígido. Eles importam para turbulência (Küssner)
e para o acoplamento aeroelástico da asa flexível (flutter/LCO: k ≈ 0,1–0,5).

**Como modelar:**
- α̇ na cauda: **já existe** pelo atraso do downwash (✅, Cmα̇ ≈ −15).
- q: emerge da cinemática (✅).
- Wagner/Küssner por faixa, só se/quando a asa flexível for acoplada. Formas clássicas de livro (aproximação de Jones):
  `φ(s) ≈ 1 − 0,165·e^(−0,0455s) − 0,335·e^(−0,3s)` (s = 2Vt/c), com 2 estados por faixa. Para rajadas,
  Küssner `ψ(s) ≈ 1 − 0,5·e^(−0,13s) − 0,5·e^(−s)`.
- *Gust penetration*: amostrar a turbulência por faixa (posição ao longo da envergadura e da fuselagem). Com o
  campo de vento por ponto (doc 03), o strip model dá rolamento por rajada assimétrica e atraso
  asa → cauda naturalmente.

**Estado:** quase-estacionário com atraso de downwash. Suficiente para corpo rígido; faltam Wagner/Küssner para
a asa flexível e rajadas.

### 3.5 Downwash e sidewash — ⚠️

**Por que importa:** dε/dα responde por ~30–50 % da redução de estabilidade da cauda; o sidewash na deriva
(1 + dσ/dβ) muda Cnβ em ±20 %; ε(δ_flap) define a mudança de trim com flap (no 737, flaps baixados geram
picada significativa que o piloto compensa com trim).

**Como modelar:** ε(α, δf, h) com DATCOM 4.4.1 (fatores K_A, K_λ, K_H e efeito do flap parcial
Δε = f(ΔCL_flap, envergadura do flap)); η_t ≈ 0,9 tabelado; sidewash pela fórmula de DATCOM 5.2.1.1
`η_v(1 + dσ/dβ) = 0,724 + 3,06·(S_v/S)/(1 + cos Λ) + 0,4·z_w/d + 0,009·A`. No modelo por faixas, isso pode
ser um campo de velocidade induzida simples: ε por faixa da cauda em função da distância lateral à ponta do flap
(vórtice de borda do flap) e σ por faixa da deriva em função de β e da altura sobre a fuselagem. O gradiente básico
vem de dε/dα = 4,44·[K_A·K_λ·K_H·√(cos Λc/4)]^1,19 (DATCOM 4.4.1) [D1].

**Estado:** ε uniforme pela fórmula elíptica com AR inflado; sem η_t; sem sidewash.

### 3.6 Interferência asa-corpo e sustentação da fuselagem — ⚠️

**Por que importa:** afeta Cmα (upwash à frente da asa), Clβ (asa baixa), Cnβ e o CL total.

**Como modelar:** fatores de Pitts–Nielsen–Kaattari (K_W(B), K_B(W)) para carry-over; Multhopp para o upwash na
fuselagem dianteira (dε_u/dα por segmento); DATCOM 5.2.2.1 para ΔClβ de asa baixa; fuselagem com Cm0 (upsweep
traseiro) e ΔCmα. No código, isso entra como (a) multiplicador de α nas faixas de raiz (K_W(B) ≈ 1,1–1,2 para
d/b ≈ 0,1), (b) ΔClβ explícito num novo componente `aero.interference`, ou como parâmetro do `aero.surface`
(`wingBodyDihedralCorrection`).

**Estado:** só Munk e fluxo cruzado (§2.3.1, §2.3.4).

### 3.7 Dispositivos hipersustentadores — ⚠️

**Por que importa:** cada posição de flap tem seu ΔCL, ΔCD, ΔCm, ΔCLmax e α_stall, e isso dá as velocidades de
referência (VREF 30/40), a mudança de trim com flap, o *balloon* ao baixar flap e o desempenho de subida com
flap 1/5/15. No 737 MAX: slats em 3 posições (UP, EXTEND, FULL EXTEND), Krueger interno, flaps de fenda dupla
(interno) e simples/dupla no externo, com posições 1, 2, 5, 10, 15, 25, 30 e 40.

**Como modelar (por faixa):**
- **Fowler/fenda dupla**: Δα₀ = −τ·δ·η_viscous (já existe), crescimento de corda c'/c tabelado por posição
  (não linear: os flaps do 737 nas posições 1–5 são quase só translação; a deflexão angular cresce em 10–40).
  Hoje o crescimento é proporcional à deflexão (`AeroSurfaceComponent.cs:283`), o que erra flap 1–5. Use tabela
  `fowler(δ)` por dispositivo.
- **Slat/Krueger**: estender o α de estol (ordem de grandeza Δα_s ≈ 6–10° para slat completo; calibrar) **sem**
  mudar o cl em α baixo, com ΔCLmax ≈ 0,4–0,7 para slat e 0,3–0,45 para Krueger (valores do pacote atual; ver Rudolph,
  NASA CR-4746 [N1], para a descrição dos dispositivos do 737) (já existe ΔCLmax; falta separar α_stall e a pequena
  redução de cl em α baixo em EXTEND/FULL). Arrasto do slat aberto (ΔCD0 ≈ 0,003–0,006).
- **ΔCm**: picada por flap (ordem de grandeza −0,1 a −0,3 em c̄ para flap 30; calibrar); a mudança de downwash na cauda compensa parte.
  Calibrar pela mudança de trim publicada (unidades de stab vs flap) e pelo Vref.
- **ΔCD**: `cdFlap = 0,9·(c_f/c)^1,38·sin²δ` (`AirfoilModel.cs:157`) é a correlação de Young/Torenbeek para
  fenda simples. Bom ponto de partida; calibrar pela razão L/D com flap 5/15 (subida com um motor) e flap 30/40
  (gradiente de descida).

**Estado:** a física existe; a calibração por posição, não. Os testes de estol (151/120 kt) só cobrem flap 0 e 30.

### 3.8 Spoilers (voo e solo), *lift dump* — ⚠️

**Por que importa:** rolagem (spoilers 1–4 + aileron), speedbrake em descida (taxa de descida e buffet), e
*ground spoilers* no pouso: a perda de sustentação transfere peso para as rodas e a frenagem depende disso
(distância de pouso, RTO). Também há *pitch-up* característico ao abrir o speedbrake (ΔCm).

**Como modelar:** `Δcl_sp(δs, α) = −k_sp(δs)·g(α)`, com k_sp de dados 2D de spoiler (DATCOM 6.1.1.1; ordem de grandeza
Δcl ≈ −0,5 a −0,9 para spoiler de 10–15 % c a 40–60°, a confirmar) e g(α) → 0 perto de CLmax; ΔCD_sp(δs) não negativo; ΔCm_sp; atraso de 1ª ordem
(τ ≈ 0,1–0,2 s) e zona morta/reversão abaixo de ~5°. *Lift dump* total no solo: estimativa ΔCL ≈ −0,8 a −1,0 com flap 30.
O JSBSim 737 usa kCLsp (sustentação × 0,6 com spoiler de solo; `737.xml:504-512`) e CDsp = 0,04.

**Estado:** multiplicativo, sem ΔCm, com ΔCD líquido negativo em configuração de pouso (§2.3.3).

### 3.9 Compressibilidade — ⚠️

**Por que importa:** cruzeiro em M 0,78–0,79; Mmo = 0,82; *overspeed* até o M_D de projeto (acima de Mmo) em certificação e
em *upset*;
buffet de alta velocidade/alto CL (*coffin corner*); Mach tuck e Mach trim; perda de eficácia do aileron
(no 737, em parte por torção da asa).

**Como modelar:**
- Arrasto: Korn + Lock (✅). Calibrar κ_A e a constante de Lock para ΔCD = 20 counts no M_dd estimado
  (~0,79–0,80 em CL de cruzeiro; não há valor público).
- Sustentação: CLα(M) até M_dd; após M_dd, redução de CLα e de cl_max por choque (fórmula de buffet:
  CL_buffet(M) tabelado). Para o 737-800, calibrar pela margem operacional de 1,3 g em cruzeiro (as tabelas de buffet do fabricante
  não são públicas).
- Momento: Δx_ac(M) (centro aerodinâmico desloca de ~25 % para ~35–40 % c entre M_dd e M 0,9) →
  ΔCm(M, CL). Isso produz o tuck. O sistema *Mach trim* do 737 (script) compensa com profundor acima de
  M 0,615.
- Buffet: sinal de intensidade `buffet = clamp((CL − CL_buffet(M))/ΔCL, 0, 1)` publicado no bus para
  *motion cueing*, vibração do manche, som e visual.
- *Shock stall*: separação induzida por choque = usar f (§3.1) com α*(M) decrescendo acima de M_dd.

**Estado:** arrasto ✅; PG na inclinação ✅; resto ❌ (§2.3.8).

### 3.10 Efeito solo — ⚠️

**Por que importa:** flare, *float*, pouso e a rotação na decolagem. O Part 60 tem um teste objetivo
específico de efeito solo (Apêndice A, Tabela A2A, *ground effect*), com tolerâncias de profundor, estabilizador, ângulo de
arfagem, altura e potência.

**Como modelar:** ΔCL(h/b), ΔCD_i(h/b) (McCormick já existe), **ΔCm(h/b)** via redução de downwash na cauda
(vórtice-ferradura da asa mais sua imagem espelhada no solo; a imagem induz *upwash* na cauda, ver fórmula em
§2.3.9; ou tabelas de ESDU 72023), e α de estol ~1–2° menor no solo (tendência citada pela ESDU, a calibrar). Usar a altura de cada faixa (não só do centróide) para capturar inclinação lateral
perto do solo (ΔCl).

**Estado:** ΔCL e ΔCD presentes; ΔCm com sinal errado (§2.3.9); α de estol no solo não muda.

### 3.11 Interação propulsão-célula — ⚠️

**Por que importa:** mudança de atitude com potência (arremetida!), VMCA/VMCG, desempenho com um motor,
assimetria de reverso e arrasto do motor parado.

**Como modelar:** tração bruta no eixo do motor (com incidência e *toe-in* do pacote), arrasto de captura
ṁ·V ao longo do vento relativo, força normal de entrada N = ṁ·V·sin(α_e) no plano do bocal, arrasto de
moinho de vento `D_wm = ½ρV²·A_fan·C_D,wm` (C_D,wm ≈ 0,1–0,3 no fan), assimetria de reverso, e incremento
de downwash por jato (Δε ∝ C_T, pequeno no 737). Ver doc 06 §2.5 para a parte termodinâmica do motor.

**Estado:** só tração no ponto (✅ momento de tração), o resto ❌ (§2.3.10).

### 3.12 Momentos de articulação, *blowdown* e sensação — ❌

**Por que importa:** as forças de coluna/pedal/roda são critérios objetivos do Part 60 (estabilidade estática,
força por g, *breakout*) e definem a "pegada" do avião. O *blowdown* limita deflexões em alta velocidade
(leme, aileron).

**Como modelar:** `C_h = C_h0 + C_hα·α_s + C_hδ·δ` por superfície (DATCOM 6.1.3, Roskam Part VI);
H = q·S_c·c_c·C_h; PCU com força máxima P·A → δ_max(q) = posição onde H = F_max·braço; feel:
F_col = k_feel(q, stab)·δ_col + F_breakout·sign + c·δ̇_col (737: *Elevator Feel Computer* com pitot dedicado e
EFS em estol). No WingSim, isso é um novo componente `control.actuator` (doc 06 §3 propõe uma biblioteca FCS).

**Estado:** ausente; o curso é limitado por leis ad hoc (`FlightControls.cs:86`).

### 3.13 Trim, estabilidade e margens — ⚠️

Ver tabela de §2.2 e alvos de §4. Os números a perseguir para um 737 em meio de envelope (CG ≈ 20–25 % MAC):
SM manche fixo 10–25 %, Cmα −1,0 a −1,6 /rad, Cnβ 0,15–0,25, Clβ −0,1 a −0,2, Clp −0,35 a −0,5, Cnr −0,25 a −0,35,
Cmq −25 a −35. Estado: o modelo tem a forma certa, mas Cmα, Clβ, Clp, Clδa, Cmδe e Cn_δr(máx.) estão fora.

### 3.14 Vento cruzado e derrapagem — ⚠️

**Por que importa:** *decrab* no flare, *wing-low*, limite de vento cruzado demonstrado (o FCTM 737 cita valores
na faixa de 30–40 kt em pista seca, não verificado aqui), *weathervaning* no solo. O Part 60 exige o teste de
*crosswind landing* e o de *engine-out landing* [F3].

**Como modelar:** o modelo por faixas já tem β em todas as superfícies. Faltam: Clβ calibrado (§2.3.4),
CDβ (o JSBSim usa tabela até 0,05 em 15°, `737.xml:603-618`), forças laterais da fuselagem com C_Dc(Re),
vento por faixa (gradiente vertical de vento perto do solo) e acoplamento com o trem (doc de solo).

### 3.15 Assimetria de tração, VMCA/VMCG — ❌ (na prática)

**Por que importa:** V1 cut, *engine failure after V1*, *go-around* com um motor: são as manobras mais treinadas
em FFS. O Part 60 tem testes de VMCA/VMCG.

**Como modelar:** depende de Cn_δr(máx.) real (§2.3.2), *blowdown*, CYβ e Cnβ, arrasto do motor parado e ram
drag em β, e da sequência de perda de tração do motor (rundown do N1, doc 06). Teste: em V2 com flap 5, motor
crítico em idle/parado, deve ser possível manter rumo com ≤ 5° de inclinação e leme ≤ total; VMCG em solo com
desvio lateral ≤ 30 ft (§25.149).

**Estado:** leme sem autoridade (§2.3.2).

### 3.16 MCAS e sistemas que mascaram a aerodinâmica (MAX) — ❌

Não é aerodinâmica, mas o *pitch-up* do MAX em α alto (§3.3) só é treinável com o MCAS (estabilizador a 0,27°/s, autoridade dependente de Mach até 2,5° em Mach baixo, só com flaps recolhidos e em voo
manual, uma ativação por evento de α alto, monitor de discordância dos 2 sensores de AOA em 5,5° e seleção de valor
médio, conforme o resumo da FAA [F4]) e com o
*speed trim*, *Mach trim* e EFS. Sem o fenômeno aerodinâmico, o MCAS não tem o que corrigir. Implementar
como script do pacote (`scripts/StabilityAugmentation.cs`), usando α de **sensor** (com erro e falha
injetáveis), não o α verdadeiro.

### 3.17 Gelo, chuva e contaminação de asa — ❌

**Por que importa:** decolagem com gelo/geada (acidentes clássicos), estol de cauda por gelo (*tailplane
stall*: arremetida com flap 40 e picada abrupta), aumento de arrasto e redução de CLmax em gelo de *ridge*
ou rugoso; chuva forte reduz CLmax e aumenta arrasto.

**Como modelar (por faixa, parâmetro de severidade η_ice ∈ [0,1] por superfície):**
- Bragg, Broeren & Blumenthal (2005) [I1]: *ridges* de *runback* reduzem Clmax em 10–20 %; gelo intercíclico ~30 %
  (NLF-0414) a até 60 % (NACA 23012); gelo simulado em estudo antigo: −25 % de Clmax com +90 % de arrasto. Lynch
  et al. (via [I1], não verificado): ~−40 % de CLmax e α_stall até 6° menor em asas com gelo rugoso.
- Geada/neve (FAA AC 20-117 [F5]): rugosidade de "lixa" pode reduzir a sustentação em até 30 % e aumentar o
  arrasto em 40 %.
- Cauda: o mesmo modelo no estabilizador → CLmin da cauda sobe (menos negativo) → *tailplane stall* com flap
  baixado (downwash alto) em picada. Esse é o fenômeno da campanha NASA/FAA TIPS (Ratvasky/Van Zante) [I2].
- Efeito no estol: α* e CLmax por faixa escalados por (1 − k·η_ice). O aviso de estol, que usa α de sensor,
  **não** deve ser recalibrado pelo modelo de gelo: estolar antes do *stick shaker* com asa contaminada é justamente
  o que se treina. O §25.207 exige, em gelo, que uma recuperação iniciada 3 s depois do aviso ainda evite o estol [F1].
- Chuva forte (Bezos et al., NASA TP-3184 [I3]): perfil de transporte em configuração de pouso, LWC 36–46 g/m³,
  ΔCLmax −18 a −22 % e α_stall até 8° menor; Campbell & Bezos (TP-2932) relatam −27 % de sustentação e +39 % de
  arrasto perto de CLmax com hipersustentadores. Modelar como
  severidade η_rain derivada da taxa de precipitação do clima (doc 03).
- Acúmulo: dη/dt = f(LWC, MVD, TAS, T) com eficiência de coleta (modelo do doc 03). A proteção por superfície
  deve vir do pacote: o anti-gelo térmico da asa do 737 cobre só parte do bordo de ataque (confirmar quais slats no
  FCOM), e a empenagem não tem proteção.

**Estado:** ausente.

### 3.18 Outros a não esquecer

- **Aeroelasticidade estática** (q alto): eficácia do aileron e da cauda, Clp. Ver `AEROELASTICITY.md`. As cargas
  por faixa já existem, o que facilita.
- **Interferência do trem**: ΔCD_gear ≈ 0,015–0,02 (JSBSim 0,015) e ΔCm (o trem gera picada leve) com portas
  em trânsito. Hoje `dragArea` por perna (✅ arrasto, ❌ ΔCm de trânsito).
- **Efeito de Reynolds**: CLmax e cd0 escalam com Re (cuidado ao usar dados de túnel).
- **Sensores**: α/β de palheta com erro de posição; o *stick shaker* deve usar α de sensor (doc de sistemas).

---

## 4. Alvos de qualidade de voo para o 737-800/MAX

**Aviso sobre dados.** A Boeing não publica as derivadas, os modos dinâmicos, o VMCA nem a fronteira de buffet do
737NG/MAX. Os pacotes de dados de FFS reais vêm de ensaio em voo proprietário. Abaixo separo três tipos de alvo:
(R) **requisito** normativo com fonte primária; (Q) **critério de qualidade de voo** (MIL-F-8785C, que é a
referência usual para "o que é bom" em transporte, Classe III); (E) **estimativa de engenharia** para o 737,
marcada como não verificada. Os testes do WingSim devem usar (R)/(Q) como limites duros e (E) como faixas
"suaves", ajustáveis quando aparecerem dados melhores.

### 4.1 Geometria e massas de referência

| Grandeza | Valor | Tipo/fonte |
|----------|-------|------------|
| 737-800: S, b, MAC, AR, Λc/4, afilamento | 124,6 m², 34,30 m, 4,17 m, 9,44, 25°, 0,278 | Jenkinson, *Civil Jet Aircraft Design*, Data A, Table 2 [J1] |
| 737-800: S_h, S_v, braço da HT, braço da VT | 32,40 m², 23,13 m², 17,68 m, 17,7 m | [J1] → V_H = 32,4·17,68/(124,6·4,17) ≈ 1,10 |
| 737 MAX 8: MTOW / MLW / MZFW | 159 400–182 200 / 150 300–152 800 / 142 900–145 400 lb | Boeing ACAPS D6-38A004 Rev K [B2] |
| 737-800: MTOW / MLW / OEW | 155 500–174 200 / 144 000–146 300 / 91 300 lb | Boeing ACAPS D6-58325-6 [B1] |
| 737 MAX 8: S ≈ 127 m², c̄ = 3,96 m (usados no pacote) | — | **não verificado**. Comparar com 124,6 m²/4,17 m do -800 [J1]. Revisar `flight_model.json:5` |
| Mmo / Vmo (NG) | 0,82 / 340 kt | secundário (Wikipedia); a TCDS da EASA remete ao AFM [E1] |

O braço de cauda medido no modelo (≈ 17,5 m) e V_H ≈ 1,14 batem com [J1]. A cauda está com o tamanho certo; o
excesso de Cmα vem dos termos que faltam (§2.3.1).

### 4.2 Longitudinal

| Item | Alvo | Tipo/fonte | WingSim hoje |
|------|------|------------|--------------|
| Período curto, ζ (Cat. A/C, nível 1) | 0,35–1,30 | (Q) MIL-F-8785C Tab. IV [M1] | 0,46 ✅ |
| Período curto, ζ (Cat. B, nível 1) | 0,30–2,0 | (Q) [M1] | 0,46 ✅ |
| Período curto, ωn a 250 KIAS/10 000 ft | ~1,2–2,0 rad/s | (E) derivadas plausíveis de transporte; JSBSim 1,25 | 2,6 ⚠️ |
| CAP (Cat. C, nível 1) | ≈ 0,16–3,6 | (Q) [M1], figura (**não verificado**) | 0,54 ✅ |
| Fugoide | ζ ≥ 0,04 (nível 1); T ≈ π√2·V/g | (Q) [M1] 3.2.1.2 / Lanchester | T 66,8 s ✅, ζ 0,035 ⚠️ |
| Força por g | ≤ 120 lb/g (média, Δn 0,5 g) | (R) AC 25-7D §5.1.5 [F2] | sem *feel* ❌ |
| Estabilidade estática (força × velocidade) | gradiente ≥ 1 lb por 6 kt; retorno livre dentro de 10 % (7,5 % em cruzeiro) | (R) 14 CFR 25.173/175 [F1] | sem *feel* ❌ |
| Limites de força | coluna 75/50 lb (2 mãos/1 mão), roda 50/25, pedal 150; longo prazo 10/5/20 lb | (R) 25.143(d) [F1] | ❌ |
| Período curto | "fortemente amortecido", manche livre e fixo | (R) 25.181(a) [F1] | ✅ |
| Margem estática (meio do envelope) | ~10–25 % MAC; NP ≥ CG traseiro + ~5 % | (E) prática de projeto (Roskam/Torenbeek) | ~39–46 % ⚠️ |
| Mach tuck | tendência de picar acima de M ≈ 0,615, compensada pelo Mach trim | (E) FCOM 737NG, *Flight Controls* (não público) | ausente ❌ |
| MCAS (MAX) | coluna "fica leve" perto do estol e em g alto com flaps up; MCAS trima o estabilizador a 0,27°/s, até 2,5° em Mach baixo, uma ativação por evento | (R) FAA RTS Summary [F4] | ausente ❌ |

### 4.3 Látero-direcional

| Item | Alvo | Tipo/fonte | WingSim hoje |
|------|------|------------|--------------|
| Dutch roll, Classe III, nível 1, Cat. A | ζ ≥ 0,19; ζωn ≥ 0,35; ωn ≥ 0,4 rad/s | (Q) MIL-F-8785C Tab. VI [M1] | YD on: ζ 0,61 ✅ |
| Dutch roll, Cat. B (nível 1) / Cat. C | ζ ≥ 0,08, ζωn ≥ 0,15 / ζ ≥ 0,08, ζωn ≥ 0,10; ωn ≥ 0,4 | (Q) [M1] | YD off: ζ 0,19, ζωn 0,30 ✅ |
| Dutch roll | "positivamente amortecido", manche livre | (R) 25.181(b) [F1] | ✅ |
| Dutch roll, YD off, 737 | período ~5–8 s, ζ ~0,05–0,15 em altitude | (E) **não verificado**; tendência típica de transporte enflechado | T 4,1 s (10 kft), ωn 1,76 rad/s em FL350 ⚠️ curto |
| Modo de rolamento τr | ≤ 1,4 s (nível 1), ≤ 3,0 (nível 2) | (Q) [M1] Tab. VII | 0,33 s ✅ (rápido) |
| Tempo para 30° de inclinação, Classe III, nível 1 | Cat. A: 1,8/1,5/2,0 s (velocidade baixa/média/alta); Cat. B: 2,3/2,0/2,3 s; Cat. C: 2,5 s | (Q) [M1] Tab. IXf | 1,46 s (250 kt), 2,30 s (flap 30) ✅ |
| Roll rate máximo 737, roda cheia | ~15–25 °/s | (E) **não verificado** | 29–34 °/s ⚠️ alto |
| Rolagem com um motor inoperante em V2 | de 30° para 30° do outro lado em ≤ 11 s | (R) AC 25-7D §5.3.2.4 [F2] | não testado |
| VMCL | rolar 20° em ≤ 5 s | (R) 25.149(h)(3) [F1] | não testado |
| Espiral, tempo para dobrar | ≥ 20 s (nível 1, Classe III) | (Q) [M1] Tab. VIII (**valor de memória, tabela em imagem**) | estável ✅ |
| Rolamento-espiral acoplado | ζωn ≥ 0,5 / 0,3 / 0,15 (níveis 1/2/3), se existir | (Q) [M1] | não existe ✅ |
| VMC | ≤ 1,13·VSR; ≤ 5° de inclinação; ≤ 150 lb de pedal; ≤ 20° de mudança de rumo | (R) 25.149 [F1] | ~145–167 KIAS ❌ |
| VMCA 737 (valor) | ≈ 108 KIAS | (E) **não verificado** (glossário online) | — |
| VMCG | desvio lateral ≤ 30 ft, só leme | (R) 25.149(e) [F1] | não testado |
| Estabilidade direcional/lateral estática | de 1,13·VSR1 em diante; sem reversão de força no pedal até leme total/180 lb | (R) 25.177 [F1] | sem *feel* |

### 4.4 Estol

| Item | Alvo | Tipo/fonte | WingSim hoje |
|------|------|------------|--------------|
| Taxa de entrada | ≤ 1 kt/s (até 3 kt/s em curva) | (R) 25.201 [F1] | o teste não controla ❌ |
| Rolagem no estol nivelado | ≤ ~20° | (R) 25.203 [F1] | não testado |
| Aviso de estol | VSW ≥ VS + max(5 kt, 5 %), e ≥ VSR + max(3 kt, 3 %) | (R) 25.207 [F1] | sem aviso ❌ |
| CLmax trimado por flap (S = 127 m²) | UP ≈ 1,25; F1 ≈ 1,53; F5 ≈ 1,91; F15 ≈ 2,0; F30 ≈ 2,34; F40 ≈ 2,51 | (E) doc 02 (derivado de Vref/velocidades de manobra, confiança M/B); outra estimativa: F40 ≈ 2,4 com S = 124,6 m² a partir de VREF40 134 kt a 59 t | UP 1,50 ⚠️; F30 2,53 ~ok |
| VSR por peso e flap; V1/VR/V2 | tabelas do doc 02 §3 | (E) doc 02 | testes cobrem só UP e F30 |
| α de estol limpo / stick shaker (transporte genérico) | ≈ 12° / ≈ 11° | (E) NASA GTM [N2] | ≈ 13° ✅ |
| Envelope estendido (FFS de UPRT) | modelo válido ≥ 10° de α além da identificação do estol; histerese, efeitos de Mach e de α̇, roll-off, degradação látero-direcional e buffet | (R) Part 60, Attachment 7 [F3] | ❌ |
| Buffet de cruzeiro | margem de 1,3 g na altitude de cruzeiro | (E) prática operacional (FCOM/QRH, não público) | ausente ❌ |

### 4.5 Tolerâncias dos testes objetivos (Part 60, Apêndice A, Tabela A2A, nível C/D) [F3]

| Teste | Tolerância |
|-------|------------|
| 2.c.6 Força por g | ±5 lb ou ±10 % |
| 2.c.7 Estabilidade estática | ±5 lb ou ±10 % |
| 2.c.8 Estol | ±3 kt (aviso, buffet, estol); ±2° de inclinação |
| 2.c.9 Fugoide | ±10 % no período; ±10 % no tempo para ½/dobro ou ±0,02 em ζ |
| 2.c.10 Período curto | ±1,5° de arfagem ou ±2°/s; ±0,10 g |
| 2.d.1 VMCA | ±3 kt |
| 2.d.2 Taxa de rolamento | ±10 % ou ±2°/s |
| 2.d.4 Espiral | tendência correta; ±2° ou ±10 % de inclinação em 20 s |
| 2.d.6 Resposta ao leme | ±2°/s ou ±10 % |
| 2.d.7 Dutch roll (YD off) | ±0,5 s ou ±10 % no período; ±10 % no tempo para ½ ou ±0,02 em ζ; ±20 % ou ±1 s na fase φ–β |

Use essas tolerâncias nos testes de regressão do WingSim **contra uma curva de referência congelada**. Sem dados
de voo, a referência é o próprio modelo aprovado subjetivamente, numa versão "golden". Assim, toda mudança no modelo
que mexa na pilotagem aparece no CI.

---

## 5. Comparação com o 737 do JSBSim

Fonte: `references/jsbsim/aircraft/737/737.xml` (autores Dave Culp/Aeromatic, 2006; LGPL; a nota em
`737.xml:16-25` diz que o modelo foi feito com dados públicos e "palpites", validado no máximo "até parecer voar
certo"), `src/models/FGAerodynamics.cpp` e os arquivos de inicialização (`cruise_init.xml`: 30 000 ft, 750 ft/s;
`rudder_kick_init.xml`: 1 000 ft, 200 KCAS). Estudado, não copiado.

### 5.1 Arquitetura

| Aspecto | JSBSim 737 | WingSim |
|---------|------------|---------|
| Forma do modelo | derivadas globais (soma de produtos `q̄·S·coef(α, M, …)`), eixos de estabilidade; `FGAerodynamics::Run` soma funções por eixo DRAG/SIDE/LIFT/ROLL/PITCH/YAW | por faixas: forças locais somadas; derivadas emergem |
| Geometria | 737-300/400: S = 1171 ft² (108,8 m²), b = 94,7 ft (28,9 m), c̄ = 12,31 ft (3,75 m), cauda S_h = 348 ft², l_h = 48 ft (14,6 m) | 737 MAX 8: S = 127 m², b = 35,9 m, l_h ≈ 17,5 m |
| CL(α) | tabela 4 pontos: 0,2 em α 0; 1,2 em 0,23 rad (13,2°); 0,2 em 0,46 rad; slope ≈ 4,35/rad | polar por faixa; CLα 6,5; CLmax 1,50 em 13° |
| Estol/histerese | **não usa**. O motor tem `stall_hyst` (histerese por α_max/α_min, `FGAerodynamics.cpp:170-176`) e `impending_stall`, mas o 737.xml não define `<hysteresis_limits>` | sem histerese |
| Flap | ΔCL = 0,9·flap_norm, ΔCD = 0,059·flap_norm; **sem ΔCm**, sem ΔCLmax/α_stall por posição | física por faixa (Δα₀, Fowler, slat) |
| Spoilers | kCLsb (×0,85 em 10 % do curso), kCLsp (×0,6); CDsb 0,02; CDsp 0,04 | multiplicativo por faixa (§2.3.3) |
| Mach | CD_mach = 0 até M 0,79, 0,023 em M 1,1; Clδa e Cmδe decrescem linearmente com M até M 2; sem ΔCm(M) | Korn+Lock; PG; sem ΔCm(M) |
| Efeito solo | kCLge (×1,203 em h/b = 0; ×1,073 em 0,2) e kCDge (×0,048 em 0; ×0,709 em 0,2) aplicados a CL e CDi; sem ΔCm | McCormick; ΔCm com sinal errado |
| Amortecimentos | Clp −0,4; Cnr −0,35; Clr 0,09; Cmq −27; Cmα̇ −16 (constantes) | emergentes (ver §2.2) |
| Lateral-direcional | Clβ −0,09 (constante, sem dependência de CL); Cnβ 0,26; CYβ −1 | emergentes, Clβ depende de CL |
| Controles | Cmδe −1,2→−0,3 (M 0→2); CLδe 0,2; Clδa 0,1→0,033; Cnδr −0,20 (sinal JSBSim); Cldr 0,01; curso ±0,3 rad (prof.), ±0,35 rad (aileron/leme) | por faixa; leme satura (§2.3.2) |
| Yaw damper | ganho unitário de r (rad/s) em `fcs/yaw-damper`, liga acima de M 0,11, sem washout | ganho 0,8°/(°/s) com washout 3 s, autoridade 3° |
| Inércia | Ixx 562 000, Iyy 1,473·10⁶, Izz 1,894·10⁶ slug·ft² (0,76/2,00/2,57·10⁶ kg·m²) para ~83 000 lb vazio | 1,13/2,56/3,62·10⁶ kg·m² a 66,7 t |

### 5.2 Consequências numéricas

Modelo linear com as derivadas do JSBSim e a massa/inércia do WingSim (250 KIAS, 10 000 ft): período curto
ωn 1,25 rad/s, ζ 0,67, CAP 0,19 (o WingSim dá 2,6 rad/s, CAP 0,54); Dutch roll 1,84 rad/s, ζ 0,17 (WingSim
1,56 / 0,19); rolamento τr 0,50 s (WingSim 0,33 s); espiral τ ≈ 200 s (WingSim 46 s).

Leitura correta dessa comparação:
1. **O JSBSim 737 não é um gabarito.** É um modelo de nível Aeromatic: derivadas constantes, sem histerese,
   sem flap ΔCm, sem efeito solo em Cm, sem Mach tuck, e de um 737 "Classic" menor. Ele serve como **verificação
   de ordem de grandeza**. Nesse papel, ele aponta os mesmos três desvios que a análise física (§2.3): Cmα
   (−0,6 contra −3,0), Clβ (−0,09 contra −0,26) e Clp (−0,4 contra −0,63).
2. O Cmα de −0,6 do JSBSim corresponde a SM ≈ 14 %. É plausível para um transporte genérico, mas provavelmente
   baixo para a cauda grande do -800 (V_H ≈ 1,10; §2.3.1). O WingSim
   deve chegar a algo entre −1,0 e −1,6 (aceitando −0,6 a −2,0) depois das correções de η_t, dε/dα, interferência e naceles (§6 P0-2).
3. Onde o WingSim é **melhor** que o JSBSim 737: Clβ e Cnp variando com CL/flap, Cmα̇ fisicamente derivado,
   efeitos de flap/slat por faixa, estol assimétrico, arrasto de onda dependente de CL, cargas por faixa para a asa
   flexível.
4. O que vale adotar do JSBSim (conceito, não código): (a) a separação explícita de `Cmα̇` e `Cmq` como funções
   auditáveis, útil como camada de **correção** por cima das faixas (§6 P0-1); (b) `stall_hyst` +
   `impending_stall` como variáveis de saída para avisos e cueing; (c) tabelas `kCLge`/`kCDge` como forma de
   calibração; (d) arquivos de inicialização + scripts (`737_cruise.xml`, `rudder_kick_init.xml`) como casos de
   regressão reprodutíveis, como propõe o doc 06 §5.2.

### 5.3 Proposta de teste cruzado

Rodar o JSBSim (`JSBSim --script=scripts/737_cruise.xml`) e o WingSim no mesmo caso escalado
(mesma q̄, CL e geometria adimensional) e comparar respostas normalizadas: q/δe, p/δa, β/δr. Diferenças acima de
fator 2 devem ser explicadas por geometria (-300 × MAX 8) ou por um efeito físico documentado. É uma rede de
segurança barata contra erros de sinal e de eixo.

---

## 6. Plano de implementação priorizado

Princípio: **manter a arquitetura por faixas** (é a melhor base para asa flexível, estol assimétrico e turbulência
distribuída) e acrescentar (1) correções físicas que faltam, (2) uma **camada de calibração** data-driven por
cima, e (3) testes objetivos ao estilo do Part 60 com tolerâncias. Sem dados proprietários de Boeing, o alvo
realista é "Level D-like": tendências e números dentro das faixas publicadas, com testes que travam regressões.

### P0 — corrigir agora (bloqueiam treino básico: V1 cut, estabilidade, rolagem)

**P0-1. Infraestrutura de identificação e testes de qualidade de voo**
- Novo `tests/WingSim.Tests/StabilityDerivativeTests.cs`: extrai CLα, Cmα, Cmq, Cmα̇ (congelado × quase-estático),
  CYβ, Clβ, Cnβ, Clp, Cnr, Clr, Cnp, Cmδe, Clδa, Cnδr(δ) em 3 condições (A/B/C de §2.2), com tolerâncias de §4.
  Expor no `AeroSurfaceComponent` um método `internal` `ConvergeDownwash()` (em vez de chamar `BeginStep` com
  dt = 1000, como fiz no harness) e `InternalsVisibleTo` para os testes.
- Novo `tests/WingSim.Tests/B737HandlingQualityTests.cs` com os testes dinâmicos de §4 (período curto, fugoide,
  Dutch roll com e sem YD, rolamento 30°, espiral, degrau de coluna) e asserts com tolerância. Os testes
  existentes em `HandlingDiagnostics.cs` viram asserts.
- Componente opcional `aero.correction` (novo `FlightComponent`, registrado em `ComponentRegistry.cs`) com
  incrementos tabelados por eixo (ΔCm(α, M, δf), ΔClβ(α, δf), ΔCn, ΔCL(h/b)…), aplicados no ponto de
  referência aerodinâmico. É a "camada de ajuste" que todo FFS tem (*tuning tables*). As tabelas usam
  `WingSim.Core` (tabelas 1D/2D já existentes) e são carregadas do JSON.

**P0-2. Estabilidade longitudinal (Cmα)**
- `AeroSurfaceDefinition`: novos campos `DynamicPressureRatio` (η_t, default 1; cauda do 737: 0,90) e, em
  `DownwashDefinition`, `Gradient` (dε/dα explícito, opcional) ou cálculo DATCOM (K_A, K_λ, K_H) a partir da
  geometria das duas superfícies e do AR **geométrico** (não o `aspectRatio` inflado pelo winglet).
- `AeroSurfaceComponent.AddLoads`: `qa *= _def.DynamicPressureRatio`.
- `AeroBodyDefinition`: `UpwashFactor` (Multhopp) para a fuselagem à frente da asa; naceles com
  `NormalForceSlope` (ring-wing) além do Munk.
- Meta: Cmα entre −1,0 e −1,6 /rad (tolerância −0,6 a −2,0) no meio do envelope de CG, NP ≥ CG traseiro + 5 % c̄, ωsp 1,2–2,0 rad/s
  a 250 KIAS/10 000 ft, ζsp 0,5–0,8. Validar que cruzeiro, estol e decolagem continuam verdes (o trim vai mudar).

**P0-3. Leme e VMCA**
- `AirfoilModel.Evaluate` (`:107-109`): substituir a rampa linear por tabela K'(δ, c_f/c) do DATCOM
  (Fig. 6.1.1.1-40 / Roskam VI Fig. 8.13): ~1,0 até 10°, 0,8 em 15°, 0,68 em 20°, 0,58 em 25°, 0,5 em 30°
  para c_f/c = 0,3. Permitir override por dispositivo (`DeviceDefinition.Effectiveness` como tabela).
- `FlightControls.cs:86`: trocar a lei (135/IAS)² por *blowdown* físico. Em P0, aproximar com
  `δmax = min(26°, δ_bd(q))`, onde δ_bd é o ângulo em que |C_h·q·S_r·c_r| = F_PCU·braço. Calibrar para
  ~26° até ~160–180 KIAS e ~8–10° em VMO (valores a confirmar). Em P1, usar o modelo de momento de articulação de
  §3.12.
- Testes: `Vmca_Flaps5_BelowRegulatoryLimit` (motor 1 em corte, motor 2 em TOGA, ≤ 5° de inclinação, rumo mantido
  com ≤ 20° de variação; VMC ≤ 1,13·VSR(flap 5) do próprio modelo e ≤ ~115 KIAS) e `Vmcg_DeviationUnder30ft`.
  O motor "parado" usa o *windmilling* que já existe (`TurbofanComponent.cs:133-140`), com uma entrada de corte
  por motor.

**P0-4. Spoilers por deslocamento de α₀**
- `AirfoilModel.cs:118,151`: trocar o fator multiplicativo por `Δcl_sp = −k(δs)·g(sep)`, com
  k(δs) tabelado (0 até 3–5° de zona morta, ~0,25 em 10°, ~0,55 em 30°, ~0,7 em 45–60°, para spoiler de ~12 % c)
  e g = 1 − sep. ΔCD_sp ≥ 0 independente da redução de induzido (somar após o induzido), ΔCm_sp (cabrar leve,
  calibrável), e atraso de 1ª ordem τ ≈ 0,15 s no `AeroSurfaceComponent.PreStep`.
- Recalibrar o aileron: com spoilers efetivos, reduzir Clδa para ~0,10 (efeito lifting-line de P1-1, ou
  provisoriamente um `Effectiveness` < 1 no dispositivo).
- Meta: roda cheia a 250 KIAS: p_max ~15–25 °/s (estimativa) e 30° em ≤ 2,0 s (MIL-F-8785C, Classe III,
  Cat. B, velocidade média); flap 30, 140 KIAS: 30° em ≤ 2,5 s (Cat. C). Com um motor inoperante em V2: de 30° para
  30° do outro lado em ≤ 11 s (AC 25-7D).
  Speedbrake FLIGHT DETENT em cruzeiro: ΔCD ≈ +0,015 a +0,025; com flap 30 também positivo.

**P0-5. Estol: joelho suave + histerese (Goman–Khrabrov)**
- `AirfoilModel.Evaluate`: aceitar `separation` f ∈ [0,1] como entrada (estado da faixa) em vez de computá-lo de α.
  Curva de Kirchhoff para cl e um termo de cm por posição do ponto de separação.
- `AeroSurfaceComponent`: arrays `_sepState[]` e `_sepTarget[]`; em `PreStep`, integrar
  `ḟ = (f₀(α_strip − τ₂·α̇_strip) − f)/τ₁` com τ₁ = k₁·c/V, τ₂ = k₂·c/V (k₁ ≈ 5–15, k₂ ≈ 1–5, a calibrar), α da faixa
  avaliado no estado inicial do passo (alocação zero; o mesmo padrão do downwash).
- CLmax(M): `AirfoilDefinition.ClMaxMachTable` (1D), calibrada pela margem de buffet.
- Saídas no bus: `aero.wing.separation` (média ponderada), `aero.stall_warning` (α_sensor ≥ α_shaker(flap, M)),
  `aero.buffet` (intensidade).
- Reescrever `StallSpeed` para desaceleração de 1 kt/s, medindo V_S1g (fator de carga 1) e CLmax, e
  identificando o estol por picada/queda de nz. Novo teste de histerese: subir α até 20° e voltar; CL na volta
  em 14° deve ficar ≥ 15 % abaixo do da ida.

### P1 — próxima fase de física

**P1-1. Lifting-line/VLM reduzido** (`AeroSurfaceComponent.BuildStrips`): matriz de influência de Weissinger
pré-invertida, aplicada por avaliação (ou iteração única com Γ do passo anterior). Remove a necessidade de
Schrenk (`:360-375`) e do Helmbold global (`AirfoilModel.cs:84-90`), corrige Clδa, Clp e cargas assimétricas.
Teste: CLα da asa isolada dentro de ±5 % da fórmula DATCOM/Helmbold-Diederich; Clp dentro de ±10 % de DATCOM.

**P1-2. Interferência asa-corpo** (`aero.interference` ou campos no `aero.surface`): ΔClβ de asa baixa
(DATCOM 5.2.2.1), K_W(B)/K_B(W), Cm0 da fuselagem. Meta: Clβ −0,10 a −0,20 em CL 0,5; φ/β do Dutch roll
1,5–2,5; espiral quase neutra (tempo para dobrar > 20 s ou estável).

**P1-3. Compressibilidade completa**: tabela Δx_ac(M) por superfície (ou ΔCm(M, CL) em `aero.correction`),
CLα pós-M_dd, perda de eficácia de controle com M e q, buffet boundary; script `MachTrim` no pacote
(atuador de profundor acima de M 0,615). Testes: dCm/dM a 1 g negativo (tuck) acima de M ≈ 0,7 com Mach trim
desligado e ~neutro com ele ligado; buffet a 1,3 g na altitude de cruzeiro ótima.

**P1-4. Efeito solo**: downwash por imagem na cauda (ESDU 72023 ou fórmula de imagem do vórtice-ferradura),
altura por faixa, α_stall reduzido no solo. Teste ao estilo Part 60: ΔCm de picada, mais profundor no flare
(Δδe ≈ 2–4° entre 1 b e o toque, a confirmar com dados), ΔCL(h/b) ≈ +5–10 % e ΔCD_i ≈ −30–50 % em h/b ≈ 0,1.

**P1-5. Momentos de articulação e *feel*** (novo componente `control.surface`): C_h por superfície, PCU com
força máxima e taxa, *blowdown* emergente, *Elevator Feel Computer*, mola/atrito/breakout. Teste: força por g,
estabilidade estática (força na coluna × velocidade, gradiente estável, §25.173/175), forças de *breakout*.

**P1-6. Inércias e massa**: revisar `emptyInertia` (`flight_model.json:10`) para os valores recomendados no doc 02
(1,0/2,8/3,7·10⁶ kg·m², Ixz 1,0·10⁵) e, se possível, usar dados de W&B. Teste de sanidade: R̄x, R̄y, R̄z dentro das faixas de Roskam Part V.

**P1-7. Propulsão-célula**: separar tração bruta/arrasto de captura, força normal de entrada, incidência e
toe-in do motor no pacote (`TurbofanDefinition.Direction` já permite), falha por motor (corte de combustível
individual) com rundown e windmilling, assimetria de reverso. Teste: mudança de atitude com TOGA em arremetida,
desvio de rumo com um reverso.

**P1-8. Flap e slat calibrados por posição**: tabela de Fowler e deflexão por detent (1, 2, 5, 10, 15, 25, 30, 40);
Δα_stall do slat separado de ΔCLmax; ΔCm por flap com a mudança de trim. Testes: Vs1g e Vref por flap
(UP, 1, 5, 15, 30, 40) contra a tabela de VSR do doc 02 §3 (tolerância ±5 kt enquanto a fonte for de baixa
confiança; ±3 kt, como no Part 60, quando houver dados de FCOM/QRH), mudança de trim com flap.

### P2 — refinamentos e envelope estendido

- **Pós-estol e UPRT**: calibração de CN90, eficácia de controle em fluxo separado, assimetria determinística
  de estol, vórtices de nariz em α > 30°; verificação qualitativa com pilotos (o Part 60 aceita isso para o
  envelope estendido).
- **Gelo/chuva/contaminação** (§3.17): severidade por superfície vinda do clima (doc 03), escalando α*, CLmax,
  Cd0 e CLmin da cauda. Teste: estol de cauda com flap 40 e gelo na cauda em *pushover*.
- **Aerodinâmica não estacionária** (Wagner/Küssner) por faixa, quando a asa flexível for acoplada
  (`AEROELASTICITY.md`).
- **MCAS/speed trim/EFS** como scripts do pacote, usando α de sensor; injeção de falhas de AOA.
- **Winglet como superfície** (split scimitar), interferência do trem em trânsito, efeito de Reynolds.
- **Teste cruzado com o JSBSim** (§5.3).

### Ordem sugerida e esforço

| Item | Esforço | Depende de | Risco para testes existentes |
|------|---------|------------|------------------------------|
| P0-1 testes/correção | 2–3 d | — | nenhum |
| P0-2 Cmα | 2–4 d | P0-1 | alto (retrimar cruzeiro/decolagem) |
| P0-3 leme/VMCA | 1–2 d | P0-1 | baixo |
| P0-4 spoilers | 2 d | P0-1 | médio (pouso/RTO, rolagem) |
| P0-5 estol/histerese | 3–5 d | P0-1 | médio (StallSpeed) |
| P1-1 lifting-line | 4–6 d | P0-1 | alto (recalibrar tudo) — fazer **antes** de afinar números finos |
| P1-2…P1-8 | 1–4 d cada | P0, P1-1 | médio |

Recomendo fazer P1-1 logo depois de P0-1/P0-3, porque ele muda Clp, Clδa e CLα de uma vez. Calibrar Cmα, Clβ
e aileron antes do lifting-line seria trabalho jogado fora.

---

## 7. Referências

Normas e documentos oficiais
- [F1] 14 CFR Part 25: §25.143, 25.147, 25.149, 25.173, 25.175, 25.177, 25.181, 25.201, 25.203, 25.207 (eCFR).
  Exemplo: https://www.ecfr.gov/current/title-14/chapter-I/subchapter-C/part-25/subpart-B/section-25.181
  (trocar o número da seção).
- [F2] FAA AC 25-7D, *Flight Test Guide for Certification of Transport Category Airplanes* (2018):
  https://www.faa.gov/documentLibrary/media/Advisory_Circular/AC_25-7D.pdf
- [F3] 14 CFR Part 60 (FSTD), Apêndice A (FFS), Tabela A2A e Attachment 7 (estol/envelope estendido).
  eCFR: https://www.ecfr.gov/current/title-14/chapter-I/subchapter-D/part-60. Texto das tolerâncias:
  73 FR 26490 (09/05/2008), https://www.federalregister.gov/documents/full_text/html/2008/05/09/08-1183.html.
  FAA AC 120-40B (qualificação de simuladores de avião) é o documento histórico que o Part 60 substituiu.
- [F4] FAA, *Summary of the FAA's Review of the Boeing 737 MAX* (nov. 2020), MCAS:
  https://www.faa.gov/sites/faa.gov/files/2022-08/737_RTS_Summary.pdf
- [F5] FAA AC 20-117, *Hazards Following Ground Deicing and Ground Operations in Conditions Conducive to Aircraft
  Icing*: https://www.faa.gov/documentLibrary/media/Advisory_Circular/AC_20-117.pdf
- [E1] EASA TCDS IM.A.120 (Boeing 737): https://www.easa.europa.eu/en/downloads/7297/en
- [M1] MIL-F-8785C, *Flying Qualities of Piloted Airplanes* (1980): https://everyspec.com/MIL-SPECS/MIL-SPECS-MIL-F/MIL-F-8785C_5295/
  Guia de uso (AFWAL-TR-81-3109): https://apps.dtic.mil/sti/pdfs/ADA119421.pdf

Dados de aeronave
- [B1] Boeing, *737 Airplane Characteristics for Airport Planning* D6-58325-6 (NG):
  https://archive.aoe.vt.edu/mason/Mason_f/B737.pdf
- [B2] Boeing, *737 MAX ACAPS* D6-38A004 Rev K (2025):
  https://www.boeing.com/content/dam/boeing/v2/airports/acaps/737MAX_RevK.pdf
- [J1] Jenkinson, Simpkin & Rhodes, *Civil Jet Aircraft Design*, Data A, Table 2:
  https://booksite.elsevier.com/9780340741528/appendices/data-a/table-2/table.htm
- [JS] JSBSim 737 (Culp/Aeromatic): `references/jsbsim/aircraft/737/737.xml`;
  https://github.com/JSBSim-Team/jsbsim/blob/master/aircraft/737/737.xml. Motor: `src/models/FGAerodynamics.cpp`.
- [H1] Hanke & Nordwall, *The Simulation of a Jumbo Jet Transport Aircraft* (747), NASA CR-114494:
  https://ntrs.nasa.gov/citations/19730001300 (vol. I: CR-1756, https://ntrs.nasa.gov/citations/19710009764).
  Modelo de referência de como um pacote de dados de FFS de transporte é estruturado.
- [H2] Heffley & Jewell, *Aircraft Handling Qualities Data*, NASA CR-2144 (1972), CV-880M e 747:
  https://www.robertheffley.com/docs/Data/NASA%20CR-2144--Heffley--Aircraft%20Handling%20Qualities%20Data.pdf
- [H3] McNeill, *Handling-qualities factors of three jet transports*, NASA TN D-4832:
  https://ntrs.nasa.gov/api/citations/19690001164/downloads/19690001164.pdf

Estol, α alto e modelagem não linear
- [N2] Foster, Cunningham, Fremaux, Shah, Stewart, Rivers, Wilborn & Gato, *Dynamics Modeling and Simulation of
  Large Transport Airplanes in Upset Conditions*, AIAA 2005-5933 (NASA GTM):
  https://ntrs.nasa.gov/api/citations/20050214373/downloads/20050214373.pdf
- [N3] Cunningham et al., *Preliminary Test Results for Subscale Flight Research* (GTM, 2008):
  https://ntrs.nasa.gov/api/citations/20080034480/downloads/20080034480.pdf
- [N4] Murch & Foster, modelagem pós-estol/parafuso do GTM: https://corpora.tika.apache.org/base/docs/govdocs1/504/504493.pdf
- [GK] Goman, M. & Khrabrov, A., *State-space representation of aerodynamic characteristics of an aircraft at
  high angles of attack*, J. Aircraft 31(5), 1994, doi:10.2514/3.46593. Aplicação moderna e constantes de tempo:
  Ayancik & Mulleners, J. Fluid Mech. (2022), https://arxiv.org/pdf/2110.08516
- [LB] Leishman–Beddoes (implementação aberta e constantes default): OpenFAST AeroDyn UA,
  https://openfast.readthedocs.io/en/v4.0.5/source/user/aerodyn/theory_ua.html
- [N1] Rudolph, *High-Lift Systems on Commercial Subsonic Airliners*, NASA CR-4746 (1996) — flaps e Krueger do 737:
  https://ntrs.nasa.gov/api/citations/19960052267/downloads/19960052267.pdf

Métodos (estabilidade, compressibilidade, efeito solo)
- [D1] USAF Stability and Control DATCOM / Digital DATCOM: https://apps.dtic.mil/sti/pdfs/ADA086557.pdf,
  https://apps.dtic.mil/sti/pdfs/ADA086558.pdf. Seções usadas: 4.1.3.4 (CLmax), 4.4.1 (downwash),
  5.2.1.1 (sidewash), 5.2.2.1 (Clβ asa-corpo), 6.1.1.1 (flaps plain/spoilers), 6.1.3 (momento de articulação).
- [MA] Mason, *Configuration Aerodynamics*, cap. 7 (Korn/Lock): https://archive.aoe.vt.edu/mason/Mason_f/ConfigAeroTransonics.pdf
- Roskam, J., *Airplane Flight Dynamics and Automatic Flight Controls* Part I (Apêndice B: dados de transportes) e
  *Airplane Design* Parts V (pesos e inércias, raios de giração) e VI (componentes aerodinâmicos, articulação).
- Etkin & Reid, *Dynamics of Flight: Stability and Control* (3ª ed.) — downwash, Cmα̇, modos.
- Stevens, Lewis & Johnson, *Aircraft Control and Simulation* (3ª ed.) — modelagem de simulação, trim, linearização.
- McCormick, *Aerodynamics, Aeronautics and Flight Mechanics* — fator de efeito solo φ = (16h/b)²/(1+(16h/b)²).
- ESDU 72023, *Aerodynamic and propulsive derivatives in ground effect* (pago; citado pelo método).

Gelo, chuva e contaminação
- [I1] Bragg, Broeren & Blumenthal, *Iced-airfoil aerodynamics*, Prog. Aerosp. Sci. 41 (2005):
  https://www.flightopsresearch.org/data/files/icedairfoilaerodynamics.pdf
- [I2] Ratvasky, Van Zante & Sim, *NASA/FAA Tailplane Icing Program: Flight Test Report*, NASA/TP-2000-209908:
  https://ntrs.nasa.gov/citations/20000025766
- [I3] Bezos, Dunham, Gentry & Melson, *Wind Tunnel Aerodynamic Characteristics of a Transport-Type Airfoil in a
  Simulated Heavy Rain Environment*, NASA TP-3184: https://ntrs.nasa.gov/api/citations/19920022288/downloads/19920022288.pdf
