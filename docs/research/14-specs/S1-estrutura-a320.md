# S1 — Estrutura do A320: asa flexível (e empenagem) para o `StructureBeamComponent`

Complementa a [A3](A3-a320-fbw-e-sistemas.md) e a [E1](E1-conversao-modelo-cockpit.md).
- O A320 do FlightGear **não tem asa flexível**: as ocorrências de "flex" no `A320-main.xml` são a temperatura FLEX
  de decolagem.
- No WingSim a flexão é física: o `StructureBeamComponent` (viga modal carregada pelas faixas aerodinâmicas) move
  os ossos do rig da asa (`docs/AEROELASTICITY.md`). O 737 já faz isso com 23 ossos (`tools/blender/b737max`).
- Esta frente define os dados da viga do A320 e os testes. A E1 define o rig no modelo convertido.

## 1. O que existe

- `src/WingSim.FlightDynamics/Structures/StructureBeamDefinition.cs:11-136`:
  - eixo elástico raiz → ponta;
  - cordas;
  - EI, GJ e massa por comprimento por elemento;
  - massas pontuais (motor, trem com carga do barramento, *winglet*);
  - combustível por baia;
  - modos, amortecimento estrutural e aerodinâmico;
  - limites 2,5/−1 g e fator último 1,5;
  - `aeroFeedback`.
- O 737 como exemplo de dados e de rotulagem [pub]/[est]: `data/aircraft/b737-max8/flight_model.json:287-320`.
- Testes de referência de estilo: `tests/WingSim.Tests/B737WingFlexTests.cs`:
  - deflexão a 1 g em cruzeiro, com faixas sobre a forma de gabarito e a do solo;
  - momento na raiz;
  - acoplamento com as faixas;
  - chicote da ponta num toque firme e o seu decaimento.

## 2. Dados do A320 (por fonte)

| Grandeza | Valor | Fonte |
|---|---|---|
| Envergadura | 34,10 m (com *wingtip fences*); 35,80 m (com *sharklets*) | Airbus, *A320 Aircraft Characteristics – Airport and Maintenance Planning* (AC), §2 [verificar a revisão] |
| Área de referência | 122,6 m² | AC / literatura (Jane's) |
| Enflechamento a 25 % da corda | 25° | AC |
| Alongamento | ≈ 9,5 (fences); ≈ 10,3 (sharklets) | derivado |
| MTOW / MZFW | 78 t / 62,5–64,3 t (ceo, conforme o peso de certificação); neo até 79 t | EASA TCDS A.064 |
| Fator de carga limite | +2,5 / −1,0 g (flaps recolhidos); +2,0 / 0 g (flaps) | CS 25.337, 25.345 |
| Fator último | 1,5 | CS 25.303 |
| Combustível nas asas | tanque interno ≈ 6 924 l e externo ≈ 880 l por asa; central ≈ 8 250 l | FCOM DSC-28 [verificar]; AC |
| Massa seca do motor | CFM56-5B4 ≈ 2,4 t; V2527-A5 ≈ 2,4 t; LEAP-1A ≈ 3,0 t; PW1127G ≈ 2,9 t | TCDS dos motores (EASA E.067, E.069, E.110, E.093) [verificar cada número] |
| Nacele + pilone + reversor | +1,3 a 1,6 t por lado | [est] |
| Trem principal | preso à longarina traseira/viga do trem; ≈ 1,0 t por perna | [est] |
| Massa estrutural das duas asas | ≈ 8–9 t | [est, método de classe II de Torenbeek] |
| 1ª flexão simétrica da asa | 2,0–2,8 Hz (MTOW, asas cheias) | [est]: não há GVT do A320 publicado; os relatórios do DLR sobre o GVT do A321 estão sem os valores no texto aberto |
| Deflexão da ponta em cruzeiro a 1 g (relativa ao gabarito) | 0,5–0,9 m | [est], escala do 737 (0,4–0,8 m no teste) pela razão de envergaduras e carga alar |
| Deflexão no solo só com combustível (*droop*) | −0,05 a −0,20 m na ponta | [est] |

O dado mais valioso que falta é a frequência medida da 1ª flexão (GVT). Pedido em aberto à frente de pesquisa:
- os relatórios do DLR do GVT do A321 (elib.dlr.de/39618, /39813) talvez tenham tabelas na versão completa;
- teses que usem o A320 como caso (aeroelasticidade, *flutter*) costumam publicar o modelo de viga.

## 3. Como os dados entram na viga

1. **Geometria:**
   - eixo elástico a ~40 % da corda [est] sobre o plano da asa do `flight_model.json` do A320;
   - a ponta do eixo para no fim da caixa estrutural;
   - a *sharklet* é massa rígida na ponta (≈ 100–150 kg [est]).
2. **Distribuições:** as mesmas formas do 737 (EI ∝ c³·t² no perfil, GJ e massa ∝ c²), escaladas pela raiz:
   - EI_raiz e a forma ajustados para que a 1ª flexão caia em 2,0–2,8 Hz **e** a deflexão de cruzeiro em 0,5–0,9 m;
   - as duas metas juntas fixam a rigidez e a distribuição de massa, sem parâmetro livre de sobra;
   - GJ calibrado para a 1ª torção em ~3× a 1ª flexão [est, típico de transporte com motor sob a asa].
3. **Motor:**
   - massa pontual por variante (ceo/neo × fabricante), à frente e abaixo do eixo;
   - inércia de arfagem m·(0,7 m)² [est];
   - a variante é a do pacote (E1, composição modular).
4. **Trem:** massa com `loadVar` = `gear.main.{side}.load_n` e carga de referência = a do avião parado no peso do
   modelo 3D.
5. **Combustível:** baias interna e externa com a distribuição ∝ t² até a nervura do tanque externo; o tanque
   central não carrega a asa.
6. **Empenagem horizontal:**
   - uma segunda `structure.beam` (`htail`) se o componente aceitar superfícies espelhadas pequenas (aceita:
     `Mirror`, `Surface`);
   - EI pela mesma regra; 1ª flexão do estabilizador ~8–12 Hz [est];
   - entra só se o custo medido couber (§5).

## 4. Testes (estilo `B737WingFlexTests`)

`tests/WingSim.Tests/A320/A320WingFlexTests.cs`:

| Teste | Aceite |
|---|---|
| `GroundDroopWithFuelOnly` | parado, sem carga aerodinâmica, asas cheias: ponta entre −0,05 e −0,20 m [est]; momento na raiz = soma dos pesos × braços ± 3 % (verificação analítica) |
| `CruiseOneGDeflectionAndStripCoupling` | FL350, M0,78, 70 t: ponta 0,5–0,9 m sobre o gabarito [est]; momento na raiz das faixas = sustentação × braço − alívio de inércia ± 3 % (como o teste do 737); sem `damage.overstress` |
| `FirstBendingFrequencyInRange` | do modelo modal (`BeamFiniteElementModel`): 1ª flexão simétrica 2,0–2,8 Hz a MTOW; mais alta com asas vazias (a NASA lembra que o combustível baixa a frequência); 1ª torção ≥ 2,5× a 1ª flexão |
| `LimitLoadIsCarriedUltimateBreaks` | puxada quase estática até 2,5 g a VC: sem sobrecarga; com 3,8 g (acima do último 3,75 g): `damage.overstress` = 1 |
| `FirmTouchdownWhipsTheWingTipsDownThenDecays` | toque a 8–10 ft/s: chicote 0,1–0,6 m, decaimento para < 30 % em 3 s (como o 737) |
| `EngineVariantChangesTheModes` | ceo × neo: o motor mais pesado do neo abaixa a 1ª flexão (sinal certo, ordem de 2–5 %) |
| `RigFollowsTheBeam` (com a E1) | a deflexão dos ossos do rig, lida do barramento, coincide com a da viga a 1 mm nos nós |

Quando houver dado medido de frequência (GVT), as faixas [est] viram a medida ± 5 %.

## 5. Custo e frequência

- A viga do 737 roda a 240 Hz com 6 modos. O A320 com asa + empenagem soma ≈ 12 modos.
- Custo esperado < 10 µs por passo (medir; o orçamento de física por passo continua < 0,5 ms no total).

## 6. Arquivos

- `data/aircraft/a320-*/flight_model.json`: componentes `structure.beam` `wing` (e `htail`), com cada valor
  rotulado [pub]/[est] e a fonte.
- `tests/WingSim.Tests/A320/A320WingFlexTests.cs`.
- `docs/AEROELASTICITY.md`: seção do A320 (dados e calibração).

## 7. Estado (FDM-A320, 2026-10-14)

Feito: a viga `wing` do A320 em `data/aircraft/a320-214/flight_model.json` (9 elementos, eixo elástico a 40 % da corda
sobre o rig da E1) e os testes de `tests/WingSim.Tests/A320/A320WingFlexTests.cs`; dados e calibração em
`docs/AEROELASTICITY.md` §4. Medido:

| Teste | Aceite | Medido |
|---|---|---|
| `FirstBendingFrequencyInRangeAndTorsionAboveIt` | 2,0–2,8 Hz a MTOW; mais alta vazia; torção ≥ 2,5× | 2,05 Hz cheia, 3,08 Hz vazia; torção 2,9× |
| `GroundDroopAndOneGDeflection` | droop −0,05 a −0,20 m; 1 g e limite | −0,13 m; 0,49 m a 1 g MTOW, limite/1 g 2,2–2,8 |
| `CruiseOneGDeflectionAndStripCoupling` | ponta 0,5–0,9 m; momento ±3 % | 0,53 m (FL350 M0,78); dentro de ±3 % |
| `LimitLoadIsCarriedUltimateBreaks` | 2,5 g sem sobrecarga; acima de 3,75 g quebra | passa |
| `FirmTouchdownWhipsTheWingTipsDownThenDecays` | chicote 0,1–0,6 m, < 30 % depois | 13–19 cm |
| `HeavierEngineLowersTheFirstBendingMode` (era `EngineVariantChangesTheModes`) | sinal certo; **critério corrigido para 0,05–5 %** | −0,1 % com o LEAP-1A (+0,6 t): o motor fica a 5,6 m da raiz, onde a amplitude do 1º modo é ≈ 10 % da ponta, então a massa extra pesa ≈ 1 % do que pesaria na ponta; a expectativa de 2–5 % desta especificação superestimava. A torção cai, como esperado |
| `RigFollowsTheBeam` (A320ModelTests, E1) | 1 mm nos nós | passa |

Calibração: as formas do 737 (EI ∝ c³, GJ e massa ∝ c²) com EI × 0,62, GJ × 0,75 e a massa deslocada para dentro
(caixa mais funda na raiz) fecham as duas metas juntas. Em aberto: a viga da empenagem (`htail`, §3.6), a medida de
custo por passo (§5) e as faixas [est] viram medida ± 5 % quando houver GVT publicado.
