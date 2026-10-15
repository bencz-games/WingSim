# E7 — Fisiologia do piloto: hipóxia e TUC emergentes, oxigênio e máscaras, efeitos de G (*greyout*, *blackout*, G-LOC), ambiente da cabine

Frente ★ E7 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15),
item §16 da pesquisa 13 ("hipóxia, TUC, máscaras de oxigênio, efeitos de G no piloto, temperatura e umidade da
cabine"). Ela simula **o corpo de cada piloto** a partir do que a física já calcula ou a A3 vai calcular: a pressão e
a composição do ar que ele respira, a força específica no posto dele. O que sai daí é o que o simulador pode mostrar
com honestidade:
- a **visão** (campo, contraste, cor, visão noturna);
- a **perda de consciência** (o jogador perde os comandos até acordar);
- os dados de fisiologia para o instrutor e o *debrief*.

A pressurização em si (altitude de cabine, válvula de saída, despressurização) é da [A3](A3-a320-fbw-e-sistemas.md)
§4.3; o *cue* vestibular e o *motion* são da [E6](E6-estimulos-ao-piloto.md).

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Hipóxia por fisiologia, não por tabela**: equação do gás alveolar (PAO₂ = FiO₂·(P_B − 47) − PACO₂/R, mmHg), lavagem do gás pulmonar pela ventilação alveolar, saturação arterial pela curva de dissociação de Severinghaus (1979), e um compartimento cerebral com a reserva de O₂ e o atraso de circulação. O **TUC sai do modelo** e é **calibrado** contra a tabela do FAA AC 61-107B | A tabela dá médias de repouso por altitude; ela não diz o que acontece numa subida lenta da cabine, com a máscara a 50 % ou numa despressurização a meio caminho. O modelo dá isso e reproduz a tabela no caso dela: TUC de 3–5 min a 25 000 ft, 30 s–1 min a 35 000 ft, 15–20 s a 40 000 ft, e cerca da metade após despressurização rápida (a lavagem do O₂ pulmonar explica a diferença) |
| 2 | **Efeitos só onde o simulador é honesto**: visão (estreitamento do campo, perda de contraste e de cor, perda da visão noturna a partir de ~5 000 ft de cabine), som abafado (pela E2) e, na **perda de consciência**, os comandos do jogador deixam de agir e a imagem escurece; o avião segue voando pelo que estiver ligado (piloto automático, lei de voo). O jogador volta quando o corpo do piloto volta | O jogador não fica hipóxico; prejudicar o raciocínio dele com "ruído nos comandos" seria inventado. A visão é o primeiro sintoma objetivo e o que os treinamentos de hipóxia mostram. Tudo desligável pelo instrutor ("efeitos no piloto": visão, incapacitação) |
| 3 | **Efeitos de G pela coluna hidrostática**: a pressão arterial no nível do olho é a do coração menos ρ·g·n_z·h (h ≈ 0,3 m coração–olho [est]); a retina falha quando ela cai abaixo da pressão intraocular (~20 mmHg [est]) → *greyout* e *blackout*; o cérebro falha cerca de 1 G depois (a margem olho–cérebro); o **barorreflexo** sobe a pressão com 6–10 s de atraso [est]; a **reserva de O₂ cerebral** dá alguns segundos antes da G-LOC | É o modelo clássico (Burton, Whinnery). Ele separa sozinho o início gradual (sintomas visuais avisam antes; tolerância relaxada média 4,79 ± 0,81 Gz, faixa 3,4–6,9, estudo espanhol em centrífuga) do início rápido (G-LOC sem aviso visual se ~1 G/s se sustenta por 3–5 s, ATSB). Num avião de linha isso só aparece em UPRT ([A8](A8-envelope-estendido-uprt.md)), mas o modelo vale para qualquer pacote |
| 4 | **Máscaras e oxigênio** como estado por tripulante: guardada, sendo colocada (5 s, máscara de colocação rápida, § 91.211), no rosto; regulador N (diluidor: fração de O₂ crescendo com a altitude de cabine), 100 %, EMERGÊNCIA (sobrepressão); consumo tirado da garrafa do pacote | O A320 já tem a garrafa e as vazões por máscara importadas do FG (`systems/a320-oxygen.json`: `systems.oxygen.cockpit_oxygen.mask_N_flow_rate`, `bottle_psi`). A fisiologia lê a FiO₂ que sai da máscara |
| 5 | **Neutro de avião**: o pacote declara num bloco `crew` (no `package.json` ou num `crew.json`) os postos (posição do olho, já usada pelas câmeras), as variáveis da altitude de cabine, da temperatura, da fumaça e de cada máscara (estado, regulador, vazão). O motor não conhece o A320 | Regra do CLAUDE.md: nada de avião no código do motor |
| 6 | **Hipóxia e G se somam**: a saturação arterial baixa encurta a reserva cerebral, então a hipóxia reduz a tolerância a G pelo mesmo compartimento | Mesmo corpo, mesmo O₂ |
| 7 | **Ambiente da cabine**: temperatura, umidade e **névoa de despressurização** (expansão adiabática do ar da cabine abaixo do ponto de orvalho, visível no cockpit), **fumaça** com densidade da fonte de fogo (A3, M1) como meio na cabine; conforto térmico (PMV/PPD, ISO 7730) só como informação ao instrutor | A névoa e a fumaça são o que o piloto vê; o conforto não tem efeito objetivo no voo (pesquisa 13 §16: "baixo valor de voo") |

Incertezas:
- **Tabela do TUC**: os valores vieram de uma reprodução da figura 2-3 do AC 61-107B; conferir no PDF da FAA (versão
  com a Mudança 1, que acrescentou um aviso sobre a largura das faixas). A calibração mira o centro de cada faixa.
- **Coeficientes de Severinghaus**: a forma S = 1 / (23 400 / (P³ + 150·P) + 1), P em mmHg, é a citada de memória;
  as fontes secundárias achadas divergem nos coeficientes. Conferir no artigo (*J. Appl. Physiol.* 46(3):599–602).
- **Parâmetros do corpo** (capacidade residual funcional, ventilação alveolar, resposta ventilatória à hipóxia,
  reserva cerebral, altura coração–olho, pressão intraocular, atraso do barorreflexo) variam entre pessoas. Proposta:
  um piloto padrão com valores de livro-texto [est] e uma "tolerância individual" de ±1 desvio padrão escolhida pelo
  instrutor.
- **Recuperação da G-LOC**: incapacitação absoluta e relativa somando ~20–30 s na literatura de centrífuga
  (Whinnery) [verificar números]; o teste aceita a faixa.
- **Visão noturna a 5 000 ft**: o AIM e os materiais de treino da FAA dizem que ela começa a cair por volta daí; a
  forma da queda da sensibilidade dos bastonetes com a PO₂ é [est].

## 1. O que existe (lido no código em 2026-10-15)

- **Altitude de cabine do A320:** a variável `systems.pressurization.cabinalt` existe, mas o `interface.json` do pacote a
  marca como escrita pelo Nasal (`pneumatics.nas`, `FMGC.nas`), com valor inicial 0; nenhum script C# do pacote a
  escreve (`data/aircraft/a320-214/scripts/`). Ou seja, **a cabine fica no nível do mar em qualquer altitude**. Quem
  passa a calculá-la é o `CabinPressure` da A3 §4.3 (`cabin.altitude_ft`, `failures.cabin.hole_m2`).
- **Oxigênio do A320:** `data/aircraft/a320-214/systems/a320-oxygen.json` (importado do FG): garrafa, válvula de
  alimentação, vazão das máscaras 1–4, pressão da garrafa.
- **Força específica no olho do piloto:** `FlightDynamics/Auxiliary/AirDataPublisher.cs:78-80`
  (`motion.pilot.nx`, `.ny`, `.load_factor`, com ω̇ × r e ω × (ω × r)).
- **Modelo do olho no pós-processamento:** `Shaders/Passes/PostFinal.fx:152-162` (deslocamento de Purkinje, luminância
  escotópica de Larson, perda de cor abaixo de ~0,1 cd/m²). A visão do piloto hipóxico entra no mesmo lugar.
- **Câmera do cockpit:** posição do olho pelo pacote (`cameras`); a E6 vai mexer a cabeça pelo vestibular.
- Não há fisiologia, máscara como estado do tripulante nem fumaça na cabine.

## 2. Fontes

| Fonte | Uso |
|---|---|
| FAA AC 61-107B (com a Mudança 1), figura 2-3 | TUC por altitude, em repouso e após despressurização (aceite) |
| Severinghaus 1979, *J. Appl. Physiol.* 46(3):599–602 | curva de dissociação da oxi-hemoglobina |
| Equação do gás alveolar (West, *Respiratory Physiology*) | PAO₂ pela FiO₂, P_B e PACO₂ |
| 14 CFR § 91.211, § 25.1447 (emenda de 2023: apresentação automática das máscaras) | máscara de colocação rápida em 5 s; máscaras dos passageiros (sistema da A3) |
| Estudo espanhol de tolerância a G (*Sanidad Militar* 68(3)), ATSB "G-induced loss of consciousness", Whinnery & Burton | tolerância relaxada, início rápido, recuperação |
| ISO 7730 (Fanger) | PMV/PPD para o instrutor |
| FAA AIM cap. 8, materiais de fisiologia da FAA (CAMI) | visão noturna e sintomas |

## 3. Modelo

### 3.1 Respiração e sangue (`PilotPhysiology`, por tripulante)

- **Gás inspirado:** P_B = pressão da cabine (A3); FiO₂ pela máscara: sem máscara 0,21; regulador N: a fração do
  diluidor pela altitude de cabine (tabela do pacote, do regulador real [verificar a curva do A320]); 100 %: 1,0;
  EMERGÊNCIA: 1,0 com sobrepressão de alguns mmHg [est]. Máscara mal colocada ou garrafa vazia: mistura com o ar.
- **Pulmão:** um compartimento alveolar de volume FRC ≈ 2,5 L [est] lavado pela ventilação alveolar V̇_A ≈ 4 L/min em
  repouso [est], que sobe com a hipóxia (resposta ventilatória hipóxica) e baixa a PACO₂ (hiperventilação).
  Na despressurização rápida a PAO₂ cai junto com P_B (e o O₂ pode sair do sangue para o alvéolo): isso encurta o TUC
  sem regra especial.
- **Sangue:** SaO₂ = Severinghaus(PaO₂), PaO₂ ≈ PAO₂ − gradiente A–a de ~5–10 mmHg [est]; conteúdo de O₂ pela
  hemoglobina (15 g/dL [est]).
- **Cérebro:** compartimento com atraso de circulação (~6–8 s [est]) e consumo fixo; o estado é a **saturação venosa
  cerebral** S_c. Os sintomas e a perda de consciência dependem de S_c (limiares calibrados pelo TUC).
- **Integração:** a 60 Hz no *rate group* da cabine (P1), com passo fixo e determinístico.

### 3.2 G no piloto

- **Pressão no olho e no cérebro:** P_olho = P_coração − ρ_sangue·g·n_z·h_olho; P_cérebro com h um pouco maior (a margem
  de ~1 G entre *blackout* e G-LOC); n_z é `motion.pilot.load_factor` (força específica no posto, inclui rotação).
- **Barorreflexo:** P_coração sobe para compensar a queda com um atraso de primeira ordem (6–10 s [est]); por isso o
  início gradual tolera mais que o rápido.
- **Visão:** o campo periférico cai primeiro (a pressão de perfusão da retina periférica é menor), depois a central
  (*blackout*); com P_cérebro abaixo do limite, a reserva cerebral (o mesmo compartimento S_c do §3.1) dá os segundos
  antes da G-LOC.
- **G negativo:** só desconforto e congestão; nenhum efeito visual inventado (o *redout* é contestado na literatura).
- **Recuperação:** incapacitação absoluta e relativa depois que n_z volta abaixo da tolerância relaxada (§0 incertezas).

### 3.3 O que o jogador vê, ouve e controla

- **Visão** (pós-processamento, no `PostFinal`, junto do modelo do olho):
  - raio do campo útil, com borda suave escurecendo (o *tunnel vision*);
  - contraste reduzido e cor dessaturada;
  - sensibilidade dos bastonetes reduzida (a adaptação escotópica que já existe recebe um fator de PO₂).
  Os parâmetros saem de S_c, PaO₂ e P_olho, não de "intensidade do efeito".
- **Som:** sinal para a E2 abafar e mostrar a respiração na máscara.
- **Incapacitação:** os eixos e botões do jogador no posto dele deixam de agir (a entrada fica em neutro). A imagem
  fecha. O tempo de simulação continua. No modo de dois postos, o outro posto (jogador ou futura tripulação de IA)
  continua.
- **Instrutor:** página "Physiology" no menu de pausa: SaO₂, S_c, FiO₂, máscara, tolerância a G, consciência por
  tripulante; falhas (máscara com defeito, garrafa vazia, regulador travado); chave dos efeitos (§0 decisão 2).

### 3.4 Máscaras

- Estado por tripulante: guardada → colocando (5 s, ou o tempo do pacote) → no rosto; o comando vem da cabine
  clicável (P1.3) ou de uma tecla.
- A vazão do pacote (A320: `mask_N_flow_rate`) e a FiO₂ da tabela do regulador são as entradas; a fisiologia devolve a
  ventilação, e o pacote tira o consumo da garrafa.
- Máscaras dos passageiros (apresentação automática pela altitude de cabine) são sistema do avião (A3); a E7 não as
  simula como corpos.

### 3.5 Ambiente da cabine

- **Névoa de despressurização:** quando a temperatura do ar da cabine, resfriado pela expansão adiabática do
  `CabinPressure`, passa abaixo do ponto de orvalho, a água condensada vira um meio no volume do cockpit (o mesmo meio
  participante do nevoeiro, com a extinção pela água líquida [est]) que some por mistura e evaporação.
- **Fumaça:** densidade óptica por compartimento vinda da fonte de fogo (A3, M1); extinção no cockpit; os óculos de
  proteção (estado de equipamento como a máscara) protegem os olhos, não a visibilidade.
- **Temperatura e umidade:** do ar-condicionado (A3); PMV/PPD ao instrutor.

## 4. Entradas e saídas, dependências, frequência

- **Entradas:** pressão, temperatura, umidade e fumaça da cabine (A3: `cabin.*`); estado e vazão das máscaras (pacote);
  `motion.pilot.load_factor` por posto; tempo de simulação.
- **Saídas** (por posto N): `crew.N.sao2`, `crew.N.brain_o2`, `crew.N.fio2`, `crew.N.field_deg`, `crew.N.conscious`,
  `crew.N.g_margin`, `crew.N.mask_state`; para o render, um bloco por quadro no *snapshot* (só o posto da câmera); para o
  áudio, abafamento e respiração.
- **Dependências:** A3 §4.3 (sem o `CabinPressure`, a cabine fica a 0 ft e nada acontece: a E7 só faz sentido junto ou
  depois); P1.3 (o clique na máscara); E2 (som); E6 (a cabeça do piloto, sem conflito: a E7 não mexe na câmera).
- **Onde mora:** `WingSim.Simulation/Crew` (o corpo não é o avião: fica fora da FDM e lê o barramento), e o efeito
  visual no `Engine`.
- **Frequência:** 60 Hz; o pós-processamento interpola.

## 5. Limites de validade

- Um piloto padrão em repouso, saudável, sem aclimatação; fadiga, álcool, monóxido de carbono e doença da
  descompressão ficam fora.
- O raciocínio do jogador não é afetado (decisão 2).
- A tolerância a G sem traje anti-G nem manobra de esforço (aviões de linha); um pacote militar declararia o traje.
- Fumaça sem toxicidade (só visibilidade).

## 6. Critérios de aceite e testes

| Teste | Onde | Critério |
|---|---|---|
| `AlveolarGasEquation` | `Simulation/Crew/PhysiologyTests.cs` | PAO₂ no nível do mar ≈ 100 mmHg com ar; a 8 000 ft de cabine ≈ 60–65 mmHg [verificar]; com 100 % de O₂ a 34 000 ft ≈ nível do mar |
| `SeveringhausCurve` | idem | SaO₂(PO₂) contra a tabela padrão de 37 °C e pH 7,4 dentro de 1 ponto percentual |
| `TucMatchesTheFaaTable` | idem | sem máscara, cabine levada em degrau a 25 000, 30 000, 35 000 e 40 000 ft após aclimatação no solo: tempo até a perda de função útil dentro da faixa do AC 61-107B; após despressurização rápida desde 8 000 ft, entre 40 % e 60 % do valor em repouso |
| `MaskRestoresConsciousness` | idem | a 35 000 ft de cabine com a máscara colocada em 5 s e regulador 100 %, nenhuma perda de consciência; colocada em 40 s, perde e recupera em tempo medido |
| `GreyoutBeforeGlocAtGradualOnset` | idem | rampa de 0,1 G/s: *greyout*, *blackout* e G-LOC nessa ordem; tolerância relaxada do piloto padrão entre 4,0 e 5,6 G |
| `RapidOnsetGlocWithoutWarning` | idem | degrau de 1 G/s até 7 G: G-LOC sem *blackout* antes, em 3–5 s |
| `HypoxiaLowersGTolerance` | idem | com SaO₂ de 85 %, a tolerância cai (valor medido gravado) |
| `IncapacitatedPilotHasNoControls` | `Simulation` | inconsciente, os comandos do posto não mudam as superfícies; o outro posto e o piloto automático seguem |
| `DecompressionFog` | `Simulation` + captura | despressurização rápida a 35 000 ft com a cabine a 22 °C e 15 % de umidade: a névoa aparece e some no tempo calculado |
| Captura | `tools/parity` | cena `hypoxia-cockpit` (A320, cabine a 25 000 ft sem máscara): o campo se fecha ao longo do tempo previsto; nenhuma métrica das outras cenas muda com a E7 desligada |

## 7. Prioridade e custo

| Fase | Conteúdo | Custo | Depende de |
|---|---|---|---|
| E7.1 | respiração, sangue, cérebro, máscaras, TUC calibrado, página do instrutor | ~4 dias | A3 §4.3 (`CabinPressure`) |
| E7.2 | G no piloto, interação com a hipóxia | ~2 dias | — |
| E7.3 | visão no pós-processamento, incapacitação, som (com a E2) | ~3 dias | E7.1 |
| E7.4 | névoa de despressurização e fumaça na cabine | ~3 dias | A3, M1 (fogo) |

## 8. Arquivos que mudam ou nascem

```
src/WingSim.Simulation/Crew/PilotPhysiology.cs       respiração, sangue, cérebro, G (novo)
src/WingSim.Simulation/Crew/CrewStation.cs           postos, máscaras, incapacitação (novo)
src/WingSim.Packages/CrewDefinition.cs               bloco `crew` do pacote (novo)
src/WingSim.Engine/UI/Pages/PhysiologyPage.cs        página do instrutor (novo)
src/WingSim.Engine/Graphics/Post/PostProcessor.cs    parâmetros da visão do posto da câmera
src/WingSim.Shaders/Passes/PostFinal.fx              campo, contraste, cor e bastonetes pela fisiologia
data/aircraft/a320-214/package.json (ou crew.json)   postos, variáveis da cabine e das máscaras
data/aircraft/b737-max8/package.json                 idem
tests/WingSim.Tests/Simulation/Crew/PhysiologyTests.cs (novo)
docs/CODEMAP.md, docs/AIRCRAFT_PACKAGES.md, READMEs do Simulation, Packages, Engine e Shaders
```
