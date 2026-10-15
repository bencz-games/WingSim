# M1 — Turbofan completo: ciclo por componentes, FADEC por vazão de combustível, *surge*, óleo, vibração, degradação, ingestão e fogo

Frente ★ M1 do cruzamento da [pesquisa 13 §33](../13-requisitos-simulador-completo.md#33-cruzamento-item-a-item-pendências--frentes-2026-10-15).
Ela troca o "deck" do `TurbofanComponent` (alvo de N1 com taxas, empuxo por parâmetros corrigidos, TSFC, EGT linear) por
um **modelo termodinâmico por componentes em tempo real**. A FADEC passa a comandar a **vazão de combustível**, e os
rotores aceleram pelo **balanço de potência dos eixos**.

O que hoje é número de pacote ou falha binária passa a sair da física:
- a sangria e a potência de eixo extraídas (backlog 08 §15);
- o *surge* e o estol de compressor;
- a partida quente e a partida "pendurada";
- o motor travado;
- o óleo;
- a vibração;
- a perda de margem de EGT com o uso;
- a ingestão de pássaros, granizo e água;
- o fogo no compartimento do motor.

O contrato de fora fica: variáveis `engines.N.*`, `IStartableEngine`, *ratings* e alavancas do Airbus, panes
`failures.engine.N.*`.

**Estado (2026-10-15): especificada.**

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Modelo de ciclo 0-D por componentes** (entrada, *fan* com divisão de *bypass*, *booster*, HPC, combustor, HPT, LPT, bocais de *bypass* e de núcleo), com mapas de compressor e turbina. A **dinâmica dos eixos** é I·ω·dω/dt = P_turbina − P_compressor − P_extraída − P_atrito. A solução de casamento é Newton com 5–6 incógnitas por passo, partindo do passo anterior | É a estrutura dos modelos dinâmicos de referência: NASA C-MAPSS40k e T-MATS, pyCycle (OpenMDAO), GSP do NLR; Walsh & Fletcher cap. 7; Saravanamuttoo cap. 9. A sangria, a potência de eixo, a degradação, a ingestão e a margem de *surge* saem do mesmo balanço, sem tabela própria. O JSBSim `FGTurbine` é um "deck" como o nosso: aqui ficamos acima dele |
| 2 | **FADEC como controlador de vazão de combustível** com seleção mín/máx de limitadores: governador de N1 (o alvo de hoje vira a referência), N2 máximo, EGT, P_s3 máxima e mínima, e os **cronogramas de aceleração e desaceleração em Wf/P_s3**, com as VBV e as VSV do HPC por cronograma | É a arquitetura de toda FADEC de turbofan civil (Jaw & Mattingly, *Aircraft Engine Controls*, 2009, cap. 4–6). A aceleração limitada por Wf/P3 é o que protege a margem de *surge*. O comportamento "lento ao sair do idle" passa a emergir, não a ser ajustado |
| 3 | **Mapas genéricos públicos escalados ao ponto de projeto** de cada motor: os do T-MATS e do pyCycle, origem C-MAPSS/NASA [verificar a licença de cada arquivo antes de copiar; o T-MATS e o pyCycle são publicados pela NASA como código aberto] | Os mapas reais do CFM56 e do LEAP são proprietários. A escala de mapas genéricos pelo ponto de projeto é a prática da área (Kurzke, *Propulsion and Power*, 2018) |
| 4 | **Calibração contra dados públicos:** ICAO EEDB (vazão nos 4 pontos LTO, BPR e OPR), TCDS (empuxo, N1/N2 a 100 %, limites de EGT), os testes de desempenho do A320 e do 737 que já passam (que não podem piorar), e a resposta de 14 CFR 33.73(b) | A régua do projeto: nada de "parece bom". O modelo de hoje é o padrão de comparação: a física nova reproduz o que ele já validou e acrescenta o resto |
| 5 | **Degradação como parâmetros de saúde** (Δη e Δvazão por componente), na forma do conjunto de dados C-MAPSS da NASA (Saxena et al. 2008). O pacote ou o instrutor dão a idade do motor (ciclos desde a revisão) | A margem de EGT na decolagem cai com o uso. É o principal indicador de saúde de motor das empresas aéreas |
| 6 | ***Surge*** pela margem do mapa do HPC e do *fan*. A instabilidade tem uma dinâmica reduzida de Moore–Greitzer (parâmetro B de Greitzer 1976): *surge* clássico em ciclos de alguns Hz, ou estol rotativo "travado" (*locked-in stall*), que pede o corte | O *surge* precisa de causa física: aceleração com margem gasta, distorção de entrada (A9), sangria, degradação, ingestão. A recuperação também: a FADEC corta o combustível e abre as VBV |
| 7 | **Óleo, vibração, ingestão e fogo** como subsistemas físicos ligados ao ciclo (§3.5–3.8). O fogo deixa de ser só a variável `failures.engine.N.fire`: vira uma fonte de calor numa zona ventilada, apagada por concentração de agente | Hoje "óleo" e "vibração" não existem no repositório (lido em 2026-10-15), e o fogo é um *bool* lido pelo script do pacote |
| 8 | **Uma só implementação.** O "deck" de hoje sai quando o ciclo passar nos aceites da §6. Não há chave "deck / ciclo" no jogo | Regra do dono: sem caminho paralelo nem *stub*. Enquanto a frente estiver aberta, o deck continua no `main` e o ciclo vive no *worktree* da frente |

Incertezas:
- **Ponto de projeto de cada motor:** BPR, OPR e vazão de massa do CFM56-5B4/3 e do LEAP-1B. O EEDB publica BPR e OPR
  [verificar os valores por UID]; a vazão vem de dados públicos do fabricante [verificar] ou fecha pelo empuxo.
- **Licença dos mapas** do T-MATS e do pyCycle, arquivo a arquivo.
- **Custo em tempo real:** estimativa de 10–20 µs por motor e passo (Newton com 5–6 incógnitas, 2–3 iterações, mapas
  bilineares) [est, medir]. Orçamento: 50 µs por motor.
- **Ingestão de pássaros:** a probabilidade por altitude e estação precisa de dados (a base da FAA de colisões com
  fauna é pública [verificar o acesso e os termos]).

## 1. O que existe (lido no código em 2026-10-15)

`FlightDynamics/Propulsion/TurbofanComponent.cs` (881 linhas) e `TurbofanDefinition.cs`:
- **Estados:** Off, Cranking, Starting, Running, Shutdown, FlameOut, Windmilling, Relight e Seized, com a lógica de
  partida (chave GND/OFF/CONT/FLT, ignição, *starter* com ar, *light-off* com N2 mínimo e atraso) e de reacendimento.
- **Rodando:** o alvo de N1 é o idle (solo, voo, aproximação) até o *rating*, e a taxa de aceleração é
  `SpoolAccelMax / (1 + …)` (forma do `FGSpoolUp` do JSBSim). N2 segue uma linha de operação linear em N1.
- **Empuxo:** F/δ = f(N1/√θ_t2)·(1 − a·M + b·M²), com *flat rating* e ponto de canto; reverso como fator.
- **Combustível:** TSFC = (base + Mach·M)·√θ, com correção de potência parcial (EEDB) e vazão mínima de idle.
- **EGT:** OAT + base + k·N1, de primeira ordem, com pico de partida; limites de partida, decolagem e contínuo.
- **Panes:** `flameout`, `seize` (rotores a zero com τ 0,4 s, arrasto ×2 do moinho), `fire` (só +80 °C na EGT; a
  detecção e as garrafas ficam no script do pacote) e `thrust_loss` (teto da faixa e EGT mais alta).
- **Reação giroscópica:** momento angular do *fan* e torque de reação −dh/dt.

Não existe:
- sangria nem potência de eixo (backlog 08 §15);
- *surge* nem estol;
- óleo (nenhuma variável no repositório);
- vibração;
- degradação;
- ingestão;
- calor de fogo;
- arrefecimento do núcleo depois do corte (partida com o motor quente);
- torque do *starter* (a partida é uma taxa fixa de N2).

O pacote do A320 documenta cada valor (TCDS E.003, EEDB 01P08CM105, estimativas marcadas). O do 737 também.

## 2. Fontes de dados e licenças

| Fonte | Uso | Licença |
|---|---|---|
| ICAO Engine Emissions Databank | vazão de combustível em 7/30/85/100 %, BPR, OPR | público (EASA/ICAO) |
| TCDS da EASA (E.003 CFM56-5B; o do LEAP-1B [verificar o número]) | empuxo, rotações, limites | público |
| NASA T-MATS (Chapman et al., NASA/TM-2014-216638), C-MAPSS40k (May et al., NASA/TM-2010-216831), pyCycle (Hendricks & Gray 2019) | estrutura do modelo, mapas genéricos, FADEC de referência | código aberto da NASA [verificar a licença de cada arquivo usado] |
| C-MAPSS *Turbofan Engine Degradation Simulation Data Set* (NASA Ames PCoE) | trajetórias de degradação | domínio público (NASA) |
| 14 CFR 33.65, 33.73, 33.76, 33.77, 33.78; AC 33.76; FAA AC 20-100 (certificação de extinção) | *surge*, resposta de potência, ingestão, fogo | domínio público |
| Greitzer 1976 (*J. Eng. Power* 98:190); Moore & Greitzer 1986 | dinâmica de *surge* | citados |
| Jaw & Mattingly 2009; Walsh & Fletcher 2004; Saravanamuttoo et al.; Kurzke 2018 | controle, desempenho, escala de mapas | citados |
| ESDU 81009 | moinho (rotação e arrasto) | pago: só citado; o valor de hoje [est] fica até haver dado público |
| FCOM do A320 (FlightGear e material público) | partida automática, tempos e EGT típicos, limites de óleo e vibração | uso privado [verificar a fonte de cada número] |

## 3. Modelo

### 3.1 Caminho do gás

Estações na numeração da SAE ARP755:
- 0: ambiente;
- 2: face do *fan*;
- 13: saída do *fan* no *bypass*;
- 25: saída do *booster*;
- 3: saída do HPC;
- 4: saída do combustor;
- 45: entre HPT e LPT;
- 5: saída da LPT;
- 18 e 8: bocais.

Componentes:
- **Entrada:** recuperação de pressão total pelo Mach e pela distorção (a A9 fornece o índice de distorção, DC60).
- **Compressores** (*fan* externo e interno, *booster*, HPC):
  - mapas (vazão corrigida, razão de pressões e eficiência pela rotação corrigida e pela linha β);
  - VBV e VSV pelo cronograma da FADEC (deslocam o mapa);
  - a **sangria** sai do HPC (portas de pressão intermediária e alta; a vazão vem dos sistemas da P1.2, backlog 08 §15).
- **Combustor:** eficiência de combustão pelo carregamento (cai em altitude e no idle alto) e perda de pressão; poder
  calorífico do combustível (da F1, 43,2 MJ/kg Jet A por padrão).
- **Turbinas:** mapas; resfriamento como fração da vazão do HPC que pula a HPT [est pelo ponto de projeto].
- **Bocais:** convergentes, com bloqueio sônico quando a razão de pressões o pede. O empuxo é a soma do momento e da
  pressão dos dois bocais menos o arrasto de captação.
- **Reverso:** a fração do *bypass* desviada pela cascata, com eficiência e reingestão (a A9 trata a reingestão).

Os eixos:

  I_LP·ω_LP·dω_LP/dt = P_LPT − P_fan − P_booster − P_atrito,LP
  I_HP·ω_HP·dω_HP/dt = P_HPT − P_HPC − P_eixo,extraída − P_atrito,HP

- P_eixo,extraída: geradores e bombas, da P1.2.
- **Volumes** (opcional, para *surge*): um plenum entre o HPC e o combustor, com a dinâmica de Greitzer (§3.4).
- **Solução:** a cada passo de 240 Hz:
  - as incógnitas são os β dos mapas e a razão de *bypass* (5–6);
  - os resíduos são a continuidade da vazão nas turbinas e nos bocais;
  - Newton com o jacobiano por diferenças, reaproveitado entre passos e reavaliado quando a convergência piora;
  - sem alocação.
- Os eixos são integrados com N1 e N2 como estados. Nada mais muda de lugar: o momento angular e o torque de reação de
  hoje continuam.
- **Abaixo do idle** (partida, moinho, desaceleração até zero) os mapas se estendem pela região de baixa rotação
  (Kurzke e Sexton: extrapolação de mapa para "sub-idle"). O *starter* entra como torque no eixo HP.

### 3.2 FADEC

- **Referência:** o N1 do *rating* e da alavanca, como hoje (`UpdateRating`, `LeverN1`). Esse código é mantido.
- **Laços** de Wf por PI:
  - governador de N1;
  - limitadores de N2 máximo, de EGT (a T4.5 medida) e de P_s3 máxima e mínima;
  - cronograma de **aceleração Wf/P_s3 (N2c)** e de desaceleração (antiapagamento);
  - seleção mín/máx clássica.
- **VBV e VSV** pelos cronogramas de N2c e N1c.
- **Idle** pelos mesmos modos de hoje (solo, voo, aproximação), mais a N2 mínima de idle para a sangria e o gelo (a
  FADEC sobe o idle quando a sangria pede).
- **Partida automática** do A320 (FCOM DSC-70-80): a sequência existe hoje como lógica de estado e passa a comandar
  válvulas e ignição. A FADEC aborta em *hot start* (EGT acima do limite de partida), *hung start* (N2 parado abaixo do
  idle por mais de X s) ou *no light-off* (sem subida de EGT em Y s), com os X e Y do FCOM [verificar].
- **Detecção de *surge*:** queda de P_s3 e desaceleração de N2. A recuperação corta o combustível ao mínimo, abre as
  VBV e religa a ignição.

### 3.3 Partida, moinho e reacendimento

- **Torque do *starter* de ar (ATS):** curva torque × rotação pela pressão do duto. A pressão vem do APU, da sangria
  cruzada ou do carro de solo, dos sistemas da P1.2. O corte é por N2.
- **Light-off:** pela razão combustível/ar na zona primária e pela ignição. Em altitude e com moinho fraco, o
  reacendimento cai fora do envelope por física, não por um teto de 9 144 m [o envelope do FCOM vira teste].
- **Partida a quente:** o núcleo esfria depois do corte (massa térmica de discos e carcaça, com convecção natural e
  forçada). Uma partida logo depois de cortar dá EGT de pico mais alta, e o "motoring" para esfriar (*dry cranking*)
  funciona.
- **Moinho:** o ponto de equilíbrio dos mapas na rotação em que a turbina e o *fan* se equilibram com o atrito. N1 e N2
  saem de Mach e altitude, no lugar de `windmillN1PerMach`. O arrasto do moinho sai do mesmo cálculo (ESDU 81009 como
  conferência).

### 3.4 *Surge* e estol

- **Margem de *surge*:** SM = (PR_surge − PR_op)/PR_op na rotação corrigida de cada compressor, publicada para os
  testes e para o instrutor.
- **O que a consome** sai do ciclo, sem ajuste à mão:
  - aceleração rápida (o Wf/P3 sobe a linha de operação);
  - degradação (§3.6);
  - distorção de entrada (A9: vento cruzado forte no solo, alfa alto, reingestão do reverso);
  - sangria baixa com VBV fechadas;
  - ingestão (§3.7);
  - gelo (C).
- **Dinâmica:** no limite, um modelo de Moore–Greitzer reduzido ao plenum do HPC com o parâmetro B do ponto de projeto.
  - B grande: *surge* em ciclos de 3–10 Hz [est pela geometria], com batidas, EGT subindo e chama possível na entrada e
    na saída (visual e som pela E2);
  - B pequeno ou degradação severa: estol rotativo travado, com N2 parado, EGT subindo e empuxo perdido, que só sai com
    o corte.
- **Pane `failures.engine.N.surge`** (nova): reduz a margem por um valor, sem forçar o evento. O evento sai da física.

### 3.5 Óleo (ATA 79)

- **Pressão:** bomba de deslocamento positivo por N2, com a viscosidade pela temperatura e o alívio. A queda acontece
  com a quantidade baixa (a bomba aspira ar) ou um vazamento.
- **Temperatura:** o calor dos mancais e da caixa de engrenagens (fração da potência dos eixos) entra; sai pelos
  trocadores de calor ar-óleo (ACOC) e óleo-combustível (FCOC). O FCOC aquece o combustível, que a F1 recebe.
- **Quantidade:**
  - consumo (dado do pacote, ~0,1–0,3 L/h [verificar por motor]);
  - "gulping": a queda indicada em potência alta, porque o óleo fica nos cárteres;
  - pane de vazamento.
- **Filtro:** o entupimento acende o aviso de ΔP (pane).
- **Consequências:**
  - pressão baixa por tempo dá desgaste do mancal, depois vibração (§3.6), depois **travamento por física**
    (atrito no eixo crescendo);
  - a pane `seize` de hoje continua como atalho do instrutor.
- **Bus:** `engines.N.oil_pressure_psi`, `.oil_temp_c`, `.oil_qty_qt`, `.oil_filter_clog`.

### 3.6 Vibração e degradação

**Vibração:**
- desbalanceamento por eixo: a amplitude é a resposta de um rotor de Jeffcott ao desbalanceamento m·e·ω², com a
  ressonância e o amortecimento dos mancais [est pelo pacote];
- fontes: perda ou dano de pá (§3.7), gelo no *fan* (C) e mancal gasto (§3.5);
- indicação nas unidades do A320 (VIB N1 e N2, 0–10; aviso acima de 6 [verificar]);
- a vibração do nariz e da cabine passa à E6.

**Degradação:**
- parâmetros de saúde Δη e ΔW por componente (*fan*, LPC, HPC, HPT, LPT);
- a trajetória com a idade segue a forma do C-MAPSS: HPC e HPT dominam;
- a lavagem do núcleo recupera parte (ação do instrutor);
- **margem de EGT** = limite de decolagem − EGT na decolagem plana a ISA+15 (definição das empresas), publicada;
- a EGT, a vazão e o N2 para o mesmo N1 sobem com a idade, como numa frota real.

### 3.7 Ingestão

**Pássaros** (14 CFR 33.76):
- massa e número (pequenos, médios, um grande de 1,8–3,6 kg);
- a energia de impacto no *fan* dá dano de pá: Δη e ΔW do *fan*, desbalanceamento;
- no núcleo, dano ao *booster* e ao HPC;
- o resultado pode ser *surge*, vibração, perda de empuxo e fogo;
- o caso do US1549 (dupla ingestão de gansos de ~3,6 kg; NTSB/AAR-10/03) é a validação qualitativa: perda de empuxo
  nos dois motores e N1 residual.

**Granizo e água** (33.77, 33.78):
- a água ingerida pela chuva forte (B4) e pelo *spray* da pista (W1) baixa a eficiência de combustão e a T4;
- acima da razão água/ar certificada, apagamento.

**Cinzas vulcânicas:** a frente B6 dá a concentração, e a M1 dá o efeito:
- vitrificação na HPT, que obstrui os bocais da turbina (ΔW da HPT);
- erosão do HPC (Δη);
- EGT subindo, *surge* e apagamento (BA009, KLM867).

**FOD na pista:** probabilidade baixa, por pane do instrutor.

**Pane** `failures.engine.N.ingestion` (enum: pássaro pequeno, médio, grande, granizo, FOD) com a energia; o efeito é
o desta seção.

### 3.8 Fogo no motor (ATA 26)

**Zona do motor** (núcleo e *fan*):
- volume ventilado pelo ar da nacele (vazão por q);
- fonte de calor: vazamento de combustível ou de óleo (pane), queimando com a ventilação disponível;
- os laços de detecção (fio sensor de temperatura, Kidde/Fenwal) acionam acima da temperatura do sensor;
- o script do pacote continua dono do aviso e das garrafas. Agora ele lê a temperatura do laço, não a pane.

**Extinção:**
- a garrafa descarrega o agente: Halon 1301 hoje, com os substitutos da FAA no futuro;
- a concentração cai pela ventilação;
- o fogo apaga se a concentração passar de 6 % em volume por 0,5 s em toda a zona (critério da FAA AC 20-100);
- **reignição** se houver combustível e uma superfície acima da temperatura de autoignição do querosene
  (~230 °C [verificar]).

**Por isso:** cortar o combustível (ENG MASTER OFF, o botão de fogo) e esperar a ventilação é o procedimento, e
funciona por física.

**A variável `failures.engine.N.fire`** passa a significar "vazamento com ignição" (a causa), não "fogo aceso" (o
efeito). As cenas e o IOS continuam compatíveis.

## 4. Entradas e saídas, referenciais, dependências, frequência

- **Entradas:**
  - as de hoje (alavancas, chaves, *ratings*, combustível);
  - novas: demanda de sangria por porta (kg/s), potência de eixo (W), pressão do duto do *starter*, índice de
    distorção (A9), água e gelo ingeridos (B4, W1, C), cinzas (B6), idade do motor, combustível (F1: temperatura,
    poder calorífico).
- **Saídas** (novas no barramento):
  - `engines.N.p3_psi`, `.t3_c`, `.t45_c` (a EGT passa a ser a T4.5 ou a T5 com o atraso do termopar, conforme o
    motor), `.wf_kgph`;
  - `.surge_margin_hpc`, `.surge_margin_fan`, `.vbv_pct`, `.vsv_deg`;
  - `.bleed_pressure_hp_kpa`, `.bleed_temp_hp_c`, e o mesmo para a porta IP;
  - `.oil_*`, `.vib_n1`, `.vib_n2`, `.egt_margin_c`, `.health_*` (instrutor);
  - `.fire_zone_temp_c`, `.agent_concentration`.
- **Referenciais:** eixos do motor = a direção de empuxo de hoje; nada novo.
- **Dependências** (sem aresta nova no grafo):
  - tudo em `FlightDynamics/Propulsion/Turbofan/`;
  - mapas e ponto de projeto como dados do pacote (`Packages`);
  - a sangria e a extração vêm dos sistemas da P1.2 pelo barramento;
  - a A9 dá a distorção; a F1 o combustível; B4, B6, C e W1 a ingestão;
  - a E2 recebe o som do *surge* e do moinho;
  - a E6 recebe a vibração.
- **Frequência:** o ciclo a 240 Hz (a física); o óleo, a degradação e o fogo a 10 Hz (*rate group* lento); a
  dinâmica de *surge* em subpassos quando ativa.

## 5. Limites de validade

- Os mapas são genéricos escalados. Fora da região calibrada (EEDB, cruzeiro, partida típica) os valores absolutos de
  EGT e vazão têm a incerteza dos mapas (±3–5 % [est]). A tendência fica certa: é o que importa para a sangria, a
  degradação e o *surge*.
- Modelo 0-D: sem distorção radial, sem tempo de transporte de gás, sem dinâmica térmica das pás (a folga da ponta da
  HPT muda a eficiência no transitório; fica como melhoria com dado).
- O *surge* por Moore–Greitzer reduzido dá a frequência e a forma, não a pressão em cada estágio.
- O fogo é uma zona bem misturada; não há propagação de chama.

## 6. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `CycleMatchesTheDesignPoint` | `Propulsion/TurbofanCycleTests.cs` | no ponto de projeto: empuxo, vazão de combustível, BPR e OPR do EEDB e do TCDS a 1 % |
| `EedbFuelFlowAtTheLtoPoints` | idem | A320 (CFM56-5B4/3) e 737 (LEAP-1B): vazão a 7/30/85/100 % do empuxo nominal a ±3 % do EEDB |
| `PerformanceTestsUnchanged` | `A320*`, `B737*`, `LandingDistanceTests`, `TakeoffPerformanceFitTests` | continuam dentro das tolerâncias atuais (decolagem, subida, cruzeiro com o alcance específico, pouso) |
| `PowerResponseMeets3373` | idem | de idle de voo a 95 % do empuxo de decolagem em ≤ 5 s ao nível do mar (14 CFR 33.73(b)); a forma lenta-depois-rápida aparece sem ajuste |
| `BleedAndShaftPowerCostEgtAndFuel` | idem | sangria de 1 kg/s no cruzeiro: a EGT sobe e a vazão aumenta na ordem do publicado para o motor [verificar a fonte; senão, a tendência e a ordem do pyCycle] |
| `AutoStartMatchesTheFcom` | `A320/A320EngineStartTests.cs` | partida no solo com APU: *light-off* em ~22 % N2, corte do *starter* em 50 %, idle em 40–60 s [verificar], EGT de pico abaixo de 725 °C; partida com o motor quente: pico mais alto, e *dry cranking* resolve |
| `HungAndHotStartsAreDetected` | idem | pressão de duto baixa → *hung start* detectado e abortado; combustível em excesso → *hot start* abortado |
| `WindmillAndRelightEnvelope` | `Propulsion/TurbofanCycleTests.cs` | N1 e N2 de moinho × Mach na ordem do ESDU 81009 [est]; o reacendimento acontece dentro do envelope do FCOM e falha fora dele, por física |
| `FastAccelerationWithLowMarginSurges` | `Propulsion/TurbofanSurgeTests.cs` | motor degradado e aceleração brusca com a VBV forçada fechada (pane): *surge* com ciclos de alguns Hz; a FADEC recupera em < 3 s [est]; com o motor novo e a FADEC normal, nunca há *surge* em nenhuma manobra da suíte |
| `LockedInStallNeedsShutdown` | idem | estol travado: N2 parado, EGT subindo; só sai com o corte |
| `OilPressureFollowsN2AndFailsSafe` | `Propulsion/OilSystemTests.cs` | pressão × N2 na faixa do FCOM [verificar]; vazamento → quantidade e pressão baixas → aviso → desgaste → vibração → travamento, nessa ordem e com tempos plausíveis |
| `EgtMarginErodesWithAge` | `Propulsion/DegradationTests.cs` | da idade 0 a uma revisão típica, a margem de EGT cai na faixa das frotas [verificar a fonte pública]; a vazão sobe junto |
| `BirdIngestionDamagesTheFan` | `Propulsion/IngestionTests.cs` | pássaro grande: vibração de N1, perda de empuxo e possível *surge*; dois motores com o caso do US1549: empuxo residual baixo nos dois |
| `FireGoesOutWithEnoughAgent` | `Propulsion/EngineFireTests.cs` | concentração ≥ 6 % por 0,5 s apaga; ventilação alta com o combustível ainda aberto dilui o agente e o fogo volta; cortar o combustível e disparar a garrafa apaga |
| `CycleAllocatesNothing` | `AllocationAssert` | 0 bytes por passo |
| `CycleCost` | `Propulsion/TurbofanCycleTests.cs` | ≤ 50 µs por motor e passo na máquina do dono (medido) |

## 7. Prioridade e custo

- **Prioridade:** P2, no bloco 10 da ordem, intercalada. Vem depois da P1.2: a sangria e a extração vêm dos sistemas
  dela. Antes da A9 (distorção) e da C (gelo), que a usam.
- **Esforço:**
  - caminho do gás, mapas e solução: 8 dias;
  - FADEC: 4 dias;
  - partida, moinho e sub-idle: 4 dias;
  - *surge*: 3 dias;
  - óleo: 2 dias;
  - vibração e degradação: 3 dias;
  - ingestão: 2 dias;
  - fogo: 3 dias;
  - calibração do A320 e do 737 contra a suíte de desempenho: 5 dias;
  - validação: 3 dias.
- **CPU:** ≤ 50 µs por motor e passo; o deck de hoje custa uma fração disso [est, medir antes]. Com dois motores, ~0,1 ms dos 4,2 ms de um passo de
  240 Hz.
- **Memória:** mapas de ~10 kB por componente.

## 8. Arquivos que mudam ou nascem

| Arquivo | Mudança |
|---|---|
| `src/WingSim.FlightDynamics/Propulsion/Turbofan/` (novo) | `GasPath`, `CompressorMap`, `TurbineMap`, `Combustor`, `Nozzle`, `ShaftDynamics`, `CycleSolver`, `Fadec`, `SurgeDynamics`, `OilSystem`, `RotorVibration`, `EngineHealth`, `Ingestion`, `FireZone` |
| `src/WingSim.FlightDynamics/Propulsion/TurbofanComponent.cs`, `TurbofanDefinition.cs` | o componente orquestra o ciclo; o deck sai; definição com ponto de projeto, mapas, FADEC, óleo, fogo |
| `src/WingSim.FlightDynamics/Propulsion/EngineFailures.cs` | `surge`, `ingestion`, `oil_leak`, `bearing`, `fuel_leak` (fogo como causa) |
| `data/aircraft/a320-214/flight_model.json`, `data/aircraft/b737-max8/flight_model.json`, `data/engines/maps/` (novo) | ponto de projeto, mapas escalados, cronogramas da FADEC, óleo, vibração e fogo com fonte; mapas genéricos com o CREDITS |
| `data/aircraft/b737-max8/scripts/EngineFire.cs` | a detecção lê a temperatura do laço, não a pane (o A320 ainda não tem script de fogo nem ECAM: entram com a A6 e a E3, sobre estas variáveis) |
| `tools/engines/` (novo) | escala dos mapas e calibração contra o EEDB |
| testes | §6 |
| documentos | `docs/CODEMAP.md`, README da FlightDynamics e dos pacotes, `docs/AIRCRAFT_PACKAGES.md` (seção do motor), `CREDITS.md` (mapas da NASA), pesquisa 13 (§8.2, §8.4, §19), backlog 08 §15 (sangria e eixo como entradas do ciclo) |
