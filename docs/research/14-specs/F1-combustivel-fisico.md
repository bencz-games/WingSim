# F1 — Combustível físico: densidade × temperatura, *cold soak* e congelamento, *sloshing*, bombas descobertas, água no combustível

Continuação da frente FUEL (em andamento: combustível por tanque, folha de carga por pacote, desequilíbrio lateral,
script do sistema do A320) e do [doc 10 §3.7](../10-jsbsim-parity.md). Nasce do item 2 das revisões externas
(pesquisa 13 §32). Hoje o combustível é **massa** por tanque, sem temperatura, sem volume e sem superfície livre.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Cada tanque ganha **temperatura, densidade e volume**: ρ(T) do tipo de combustível; abastecimento em volume (litros) a uma temperatura → massa; o indicador mede **volume/altura** (sondas capacitivas) e converte com um densitômetro/compensador, com erro próprio | O piloto vê kg calculados de volume medido; o erro de indicação com combustível frio ou quente é real |
| 2 | **Modelo térmico por tanque**: troca com a pele (temperatura de recuperação do ar), com o ar do porão e com o combustível que volta quente (recirculação do IDG/óleo, A3), mais o calor do combustível que entra no abastecimento | *Cold soak* em voo longo e o risco de congelamento emergem; a mesma temperatura alimenta a geada na asa (C) |
| 3 | ***Sloshing*** por **modelo mecânico equivalente** por tanque (pêndulo ou massa-mola do primeiro modo lateral e longitudinal, Abramson, NASA SP-106) com a massa de *slosh* e a massa fixa, frequências pela geometria do tanque e o nível, amortecimento pelos *baffles* | Barato (2 graus de liberdade por tanque), validado por fórmulas analíticas e ensaios publicados, e dá o efeito no CG e na inércia em manobra |
| 4 | **Superfície livre** pela direção da força específica: o tanque é um volume em tabela (fatias) do pacote; uma bomba fica **descoberta** quando o plano do líquido passa abaixo da entrada; as células coletoras com *baffles* e válvulas de retenção atrasam isso | Inanição em atitudes e acelerações anormais (g negativo, glissada longa, curva desequilibrada) com a geometria do pacote, não com uma regra |
| 5 | **Água no combustível** como contaminante por tanque: dissolvida (curva de solubilidade × temperatura) e livre (no fundo, drenada no *preflight*); cristais de gelo da água dissolvida em combustível frio acumulam no trocador combustível/óleo (FOHE) e restringem a vazão → *rollback* | Caso G-YMMM (777, Heathrow 2008, AAIB 1/2010): o fenômeno documentado; entra como cenário e como pane |

Incertezas:
- a geometria interna dos tanques do A320 (fatias, posições das bombas, células coletoras) não é pública; o pacote
  usa a do FG (`a320-fuel.xml`: capacidades, bombas) e uma geometria aproximada pela asa da S1 [est];
- os coeficientes de troca de calor pele–combustível [est], calibrados por tendência contra a literatura (Boeing,
  *Aero*, artigos de combustível frio em rotas polares) e os avisos de FUEL LO TEMP do FCOM [verificar].

## 1. O que existe

- `src/WingSim.FlightDynamics/MassBalance/MassModel.cs:8-37` (tanques, linhas de alimentação por motor, prioridade,
  *override*, *crossfeed*, alimentação por sucção, `Unusable`, inanição → `engines.N.fuel_feed = 0`), `:95` (CG em %MAC),
  `:98-113` (combustível total, utilizável, por tanque), `:160` (`Burn`), `:195` (`SetGrossMass`).
- O CG e a inércia mudam com a queima (ponto de reconstrução, A0/backlog 08 §10).
- O A320: script de sistema de combustível do pacote (frente FUEL; `systems/a320-fuel.json` do grafo importado).
- Temperatura do ar e de recuperação: `airdata.oat_c`, `airdata.tat_c` (`AtmosphereCoupling.cs:100`).
- Testes: `FuelSystemTests`.

## 2. Modelo

### 2.1 Tipo de combustível e densidade

| Combustível | ρ a 15 °C | Ponto de congelamento | Norma |
|---|---|---|---|
| Jet A | 775–840 kg/m³ (típico 800–810) | ≤ −40 °C | ASTM D1655 |
| Jet A-1 | 775–840 kg/m³ | ≤ −47 °C | ASTM D1655, DEF STAN 91-091 |
| Jet B / TS-1 | conforme norma [verificar] | ≤ −50 °C / −60 °C | ASTM D6615, GOST 10227 |
| Avgas 100LL | ~720 kg/m³ | ≤ −58 °C | ASTM D910 |

- ρ(T) = ρ₁₅·[1 − β·(T − 15 °C)], β ≈ 9·10⁻⁴ K⁻¹ para querosene [est; tabelas ASTM D1250/API MPMS 11.1 para a
  forma exata; CRC *Handbook of Aviation Fuel Properties*, CRC Report 663 [verificar número], como fonte pública].
- A folha de carga ganha "combustível em litros a T °C" além de kg.

### 2.2 Temperatura por tanque

m·c_p·dT_f/dt = h_pele·A_molhada·(T_pele − T_f) + h_ar·A_seca·(T_ar,porão − T_f) + Q_recirculação + ṁ_entrada·c_p·(T_entrada − T_f)

- T_pele pela temperatura de recuperação local (TAT com fator ~0,9 sobre a asa [est]); a área molhada pelo nível e a
  geometria do tanque (§2.4).
- Recirculação: o combustível que resfria o óleo do IDG/motor volta aos tanques externos (A320 [verificar a lógica no
  FCOM DSC-28; o FG traz válvulas de recirculação em `a320-fuel.xml`]).
- Avisos: limite de temperatura mínima = ponto de congelamento + 3 °C (prática dos FCOM [verificar]); FUEL LO TEMP
  pela lógica do pacote; o combustível abaixo do ponto de névoa forma cristais (restrição de filtro) e abaixo do
  congelamento gela (bloqueio de bombas) [paramétrico].

### 2.3 *Sloshing*

- Por tanque e por direção (lateral ao longo da envergadura, longitudinal): massa de *slosh* m₁ presa a um pêndulo de
  comprimento L₁ (ou mola k₁) na altura h₁, e massa fixa m₀ = m − m₁ em h₀; ω₁² = (g/a)·ξ₁·tanh(ξ₁·h/a) para tanque
  retangular de comprimento 2a e nível h (ξ₁ = π/2), e a razão m₁/m e as alturas pelas fórmulas de Abramson
  (*The Dynamic Behavior of Liquids in Moving Containers*, NASA SP-106, 1966, cap. 6) [tanques irregulares da asa:
  aproximação pela caixa equivalente da fatia molhada].
- Excitação: força específica no centro do tanque (f_cg + ω̇×r + ω×(ω×r)); integração no `PreStep` do `MassModel`
  com subpassos (frequências de 0,2–2 Hz [est] são lentas para 240 Hz) e a força de reação somada no `AddLoads`
  (mantida nos estágios, como as forças do trem).
- Amortecimento ζ ≈ 0,5–3 % sem *baffles* e 5–20 % com *baffles* e nervuras [est; Abramson cap. 4].
- Efeito: o CG se move com a massa de *slosh* (atualizado a cada passo no `MassModel`); a inércia efetiva do líquido em
  rotação é menor que a de um sólido (fator do Abramson por geometria).

### 2.4 Geometria, superfície livre e bombas

- Tanque como fatias (tabela de áreas por altura no seu sistema local, ou uma malha convexa simplificada do pacote).
- A superfície livre é o plano perpendicular à força específica média filtrada (constante de tempo do primeiro modo de
  *slosh*), que corta o tanque no volume atual.
- Bomba com entrada na posição p: descoberta quando p está acima do plano; com célula coletora (volume V_c com válvulas
  de retenção que só deixam entrar), a bomba segue alimentando até V_c esvaziar.
- Bomba descoberta → pressão de alimentação cai → a linha alimenta por sucção (já existe) ou falha; o motor apaga pelo
  mecanismo atual (`engines.N.fuel_feed`).

### 2.5 Água

- Água dissolvida pela solubilidade (≈ 40–80 ppm a 20 °C, caindo com a temperatura [est, CRC Handbook]); o excesso
  ao esfriar vira gotas livres e, abaixo de 0 °C, cristais de gelo em suspensão.
- Cristais acumulam no FOHE/filtro numa taxa ∝ concentração × vazão; com combustível muito frio e aceleração de
  potência (aumento brusco de vazão), o gelo solta e restringe (o mecanismo do G-YMMM, AAIB *Report 1/2010*); pane do
  pacote/A1: `failures.fuel.<tank>.water_ppm`.

## 3. Entradas e saídas, dependências, frequência

- **Barramento:** `fuel.<tank>.temp_c`, `.density_kgm3`, `.volume_l`, `.kg_indicated` (pela sonda e o densitômetro),
  `.slosh_x_m`, `.slosh_y_m`, `.pump.<n>.uncovered`, `.water_ppm`; `fuel.type`; avisos do pacote.
- **Dependências:** só `FlightDynamics` (`MassModel`) + scripts e grafo do sistema de combustível do pacote (A2/A3:
  recirculação, válvulas). A temperatura da pele alimenta a geada da C. Nenhuma aresta nova.
- **Frequência:** *slosh* no passo (com subpassos se o pacote pedir); temperatura a 1 Hz; superfície livre no passo.

## 4. Limites de validade

- Primeiro modo de *slosh* apenas; tanques de forma irregular aproximados por caixas por fatia; sem *slosh* não linear
  (quebra de onda) — limitado por saturação da amplitude.
- Modelo térmico concentrado (uma temperatura por tanque, sem estratificação).

## 5. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `DensityFollowsTemperature` | `tests/WingSim.Tests/Fuel/FuelPhysicsTests.cs` | ρ(T) da tabela do tipo ±0,2 %; abastecer 10 000 l a 30 °C dá menos kg que a 0 °C pela razão das densidades |
| `IndicatedFuelErrorWithCompensator` | idem | com densitômetro falho (valor fixo de 15 °C), o erro de indicação em kg = (ρ_real − ρ_ref)·V ±0,1 % |
| `ColdSoakOnALongPolarFlight` | idem | 10 h a FL370 com SAT −65 °C, M 0,84: temperatura do tanque externo cai com a constante de tempo do modelo e chega perto do limite em tempo coerente com os relatos públicos de rotas polares (tendência) ; aviso a ponto de congelamento + 3 °C |
| `SloshFrequencyMatchesAbramson` | `Fuel/SloshTests.cs` | tanque retangular de teste: ω₁ e m₁/m pelas fórmulas do NASA SP-106 ±2 %; decaimento com o ζ configurado |
| `SloshMovesTheCg` | idem | degrau de aceleração lateral de 0,2 g: o CG lateral oscila com ω₁ e assenta no valor da superfície livre inclinada ±1 % |
| `NegativeGUncoversThePump` | `Fuel/FreeSurfaceTests.cs` | −0,5 g por 10 s com tanque a 30 %: bomba descoberta depois do esvaziamento da célula coletora (tempo = V_c/vazão ±5 %); motor apaga se não houver outra alimentação; com mais combustível, não |
| `WaterIceRestrictsTheFlow` | `Fuel/WaterInFuelTests.cs` | cenário no estilo G-YMMM (combustível frio, água dissolvida, aceleração na aproximação): vazão máxima restrita e N1 sem resposta, recuperando com o aquecimento |
| `FuelPhysicsAllocatesNothing` | `AllocationAssert` | 0 B por passo |

## 6. Prioridade, custo, arquivos

- **Prioridade:** P2 depois do término da FUEL; o *slosh* e as bombas descobertas antes da A8 (manobras extremas).
- **Esforço:** densidade/volume/indicação ~2 dias; térmico ~3 dias; *slosh* ~4 dias; superfície livre e bombas
  ~4 dias; água ~2 dias; testes ~3 dias.
- **CPU:** *slosh* 2 DOF × 5 tanques < 2 µs/passo; superfície livre < 2 µs/passo.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/MassBalance/MassModel.cs` | estado térmico, volume, densidade, *slosh*, superfície livre, bombas e células coletoras, água |
| `src/WingSim.FlightDynamics/MassBalance/FuelProperties.cs` (novo) | tipos, ρ(T), solubilidade |
| `src/WingSim.FlightDynamics/MassBalance/TankGeometry.cs` (novo) | fatias, nível, superfície livre |
| `src/WingSim.Packages` | folha de carga em litros e temperatura |
| pacotes | tipo de combustível, geometria dos tanques, bombas e coletores, recirculação |
| documentos | CODEMAP (fuel), README do FlightDynamics, `AIRCRAFT_PACKAGES.md`, doc 10 §3.7 (linhas novas: densidade × temperatura, *slosh*, bombas descobertas, água) |

## 7. Referências

- Abramson, H. N. (ed.), *The Dynamic Behavior of Liquids in Moving Containers*, NASA SP-106, 1966 (domínio público).
- ASTM D1655, D910; DEF STAN 91-091; API MPMS 11.1/ASTM D1250 (não livres: citados).
- CRC, *Handbook of Aviation Fuel Properties* [verificar edição e disponibilidade].
- AAIB, *Report on the accident to Boeing 777-236ER, G-YMMM, at London Heathrow Airport on 17 January 2008*, Aircraft
  Accident Report 1/2010 (público).
