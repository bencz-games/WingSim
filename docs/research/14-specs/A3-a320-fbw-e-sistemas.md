# A3 — A320: leis de controle *fly-by-wire* e arquitetura de sistemas

Substitui a antiga A3 (trims do 737 MAX) depois da decisão de 2026-10-14: o A320 da família do FlightGear é o avião
principal.
- Os dados do 737 MAX levantados antes da decisão ficam guardados no [README](README.md#dados-do-737-max-arquivados).
- A estrutura (asa flexível) do A320 está em [S1](S1-estrutura-a320.md).

Divisão de trabalho com as frentes vizinhas:
- [A2](A2-importador-sistemas-jsbsim.md) traz a lógica de sistemas do XML do FG;
- esta frente diz **o que o A320 precisa ter**, o que o XML do FG já dá, o que construímos e contra o quê validamos;
- sensores e instrumentos (ADIRU, sondas) são da A4, mas as leis dependem deles, então o contrato está aqui (§2.6).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | As leis de voo são **projetadas no FDM do WingSim** (C* em arfagem, taxa de rolamento com estabilidade espiral neutra, amortecedor de guinada), com a estrutura publicada pela Airbus; os ganhos do FG **não** são usados | Os ganhos do FG foram ajustados à aerodinâmica tabelada do JSBSim; no nosso modelo de faixas eles dão outra resposta. A estrutura (modos, limites, transições) é que é pública e certificada |
| 2 | A **reconfiguração** (lei normal → alternada → direta, ELAC/SEC/FAC, hidráulico, elétrico, ADR) vem da lógica do FG: XML importado pela A2 + `fbw.nas` reescrito em C#. É conferida contra o FCOM público e os relatórios de acidente | É lógica booleana extensa, já escrita e usada há anos; a nossa contribuição é a validação |
| 3 | Os atuadores das superfícies ganham **física**: taxa limitada pela vazão e pela pressão hidráulica, força limitada pela pressão × área, *blow-down* pelo momento de charneira, modo amortecido (servo em *damping*) | O FG modela taxa fixa; um realismo de estudo exige que a perda do azul e do verde mude a resposta |
| 4 | Hidráulico, elétrico e pneumático: a topologia e a lógica vêm do FG; o **balanço físico** (vazão × pressão, potência elétrica no eixo do motor, sangria no motor e na cabine) é nosso | Os efeitos cruzados (sangria muda N1/EGT, gerador carrega o N2, PTU drena o verde) só existem com o balanço |
| 5 | Validação em três níveis: (a) limites e números do FCOM/AFM público e do TCDS da EASA; (b) traços de acidentes e incidentes publicados (BEA, NTSB, KNKT); (c) critérios de qualidades de voo (C* de Tobie–Elliott–Malcom; MIL-HDBK-1797 para o que a Airbus não publica) | Não há dados de ensaio da Airbus públicos; cada valor fica com a fonte ou [est] |

Incertezas principais (detalhes no §8):
- os limiares de α (α prot, α max, α floor) por configuração são públicos só em material derivado do FCOM, com
  pequenas diferenças entre fontes;
- as vazões das bombas e as áreas dos atuadores não são públicas;
- os ganhos internos das leis não são públicos (projetamos os nossos com critério de resposta).

## 1. O que o FG já traz (levantamento em `assets/aircraft/FlightGear/A320-family`)

| Sistema | Arquivos | O que tem | O que falta para o padrão do WingSim |
|---|---|---|---|
| FBW | `Systems/a320-fbw.xml` (222 componentes), `a320-fbw-rules.xml`, `Nasal/Systems/fbw.nas` (330 linhas) | proteções de α (`alpha-prot-deg`, `alpha-max-deg`, linhas 82-200), sobrevelocidade (`:208`), limites de atitude e inclinação (`roll/max-rad*`, `:1058-1184`), mistura *stick*/computador, ganhos PID por eixo (canal "Gains", `:909-1000`), alimentação dos ELAC/SEC (`:490-606`); a **lei ativa** `/it-fbw/law` (0 normal, 1 alternada, 2 direta, 3 mecânica) e `/it-fbw/yaw-law` vêm do Nasal (`fbw.nas:35-43, 175-220`) | lei de arfagem C* verdadeira (o FG usa demanda de n_z/θ̇ com PID), auto-trim do THS com a física do macaco, modo *flare* e de solo conferidos, validação |
| Superfícies | `a320-fcs.xml` (124), `a320-spoilers.xml` (83) | comandos e taxas das superfícies, lógica dos spoilers (rolagem, freio aerodinâmico, solo) | atuador físico (pressão, carga, amortecimento) |
| Hidráulico | `a320-hydraulic.xml` (77; canais "Reservoir Quantity", "Sources", "Pressure Totals", "Power Transfer Unit", "Brakes"), `hydraulics.nas` (233) | verde/amarelo/azul, EDP, bombas elétricas, PTU, RAT, freios, quantidades | vazão consumida pelos atuadores, PTU como máquina (Δp, vazão, rendimento), carga no motor |
| Elétrico | `a320-electrical.xml` (217; fontes, relés AC/DC, TR, barras, emergência), `electrical.nas` (246) | topologia completa de barras e relés, lógica de emergência | carga real por barra, potência no eixo do motor e da APU, bateria com descarga |
| Pneumático, ar-condicionado | `a320-pneumatic.xml` (112), `a320-aircond.xml` (79), `pneumatics.nas` (224) | válvulas, BMC, pré-resfriador, crossbleed, packs | vazão de sangria tirada do motor (N1/EGT), modelo de cabine (pressurização física) |
| Motores (lógica) | `a320-cfm56-5b4-engine-fadec.xml`, `-leap-1a26-`, `-v2527-a5-`, `fadec-*.nas` | modos do FADEC, limites, reverso, A/THR (parte em Nasal) | o motor físico é o `TurbofanComponent` do WingSim; só a lógica é importada |
| APU | `a320-apu.xml` (12), `APU.nas` (364) | partida, porta, lógica | turbina da APU com sangria e gerador (componente) |
| Avisos | `a320-fwc.xml` (416), `a320-fwc-phases.xml`, `ECAM/*.nas` | FWC, fases de voo, mensagens | frente de alertas (A6) |

## 2. Leis de controle de voo

### 2.1 Arquitetura dos computadores (A320ceo/neo)

Fontes: FCOM público derivado (DSC-27), Favre (1994), Brière & Traverse (1993), Traverse, Lacaze & Souyris (2004).

| Computador | Quantidade | Função |
|---|---|---|
| ELAC (Elevator Aileron Computer) | 2 | profundor e aileron em lei normal; THS normal |
| SEC (Spoiler Elevator Computer) | 3 | spoilers; profundor e THS em reserva (SEC 1 e 2) |
| FAC (Flight Augmentation Computer) | 2 | amortecedor de guinada, trim e limitador do leme, velocidades características (VLS, VSW, Vα prot), detecção de windshear |
| FCDC | 2 | concentração de dados para ECAM/FWC |

- Cada computador tem canal de comando e de monitoração; a perda de um passa a função ao seguinte da hierarquia.
- O script `FlightControlComputers` (C#) mantém o estado de cada computador: alimentado (barra elétrica), sem pane
  (`failures.fctl.elac1` etc., contrato da A1), entradas válidas (ADR/IR).
- A partir desses estados ele escolhe a lei (§2.5).

### 2.2 Lei normal em arfagem (C*)

Estrutura (Favre 1994; FCOM DSC-27-20 [verificar]):
- O *sidestick* comanda **demanda de fator de carga** Δn_z, com realimentação de taxa de arfagem. Em baixa
  velocidade a resposta se aproxima de uma demanda de taxa de arfagem. É a combinação C*:

  C* = Δn_z + (V_co/g)·q,  V_co ≈ 122 m/s (400 ft/s, Tobie, Elliott & Malcom 1966).

- Faixa do comando: +2,5 g a −1 g limpo; +2,0 g a 0 g com slats/flaps estendidos (CS 25.337; FCOM).
- *Stick* neutro: mantém n_z = cos θ / cos φ (trajetória mantida), sem compensação de inclinação além de 33°.
- **Auto-trim** do THS:
  - descarrega o profundor continuamente;
  - congelado em α prot, com n_z < 0,5 g, acima de 33° de inclinação, em proteção de alta velocidade e abaixo de
    50 ft RA (modo *flare*) [verificar].
- Modos de transição:
  - *ground mode*: deflexão direta, ganho reduzido;
  - *flight mode*: transição em ~5 s após a decolagem;
  - *flare mode* a 50 ft RA: atitude memorizada; a 30 ft, comando de nariz para baixo de −2° em 8 s, para exigir o
    arredondamento [verificar].

Projeto no WingSim (script `NormalLawPitch`, blocos do `Sdk/Control`):
1. Prefiltro do comando: Δn_z,c = f(stick) com a não linearidade publicada (zona morta pequena, curva para os limites).
2. C* medido com n_z e q do IR (sensor A4, não o valor perfeito do FDM).
3. PI no erro de C* (`Pid` com anti-windup ligado à saturação do atuador) + *feedforward* do Δn_z,c → comando de
   profundor.
4. Auto-trim: integrador que move o THS na direção que zera o profundor médio, à taxa do macaco (§3.4).
5. Ganhos agendados por q̄ e configuração, projetados com o `AeroProbe` (doc 10 §3.14, linearização) para:
   - ω_sp ≈ 2–3 rad/s, ζ ≈ 0,7–0,9 [critério: MIL-HDBK-1797 nível 1, categoria C/B];
   - resposta de C* a degrau dentro do envelope de Tobie et al.

### 2.3 Lei normal em rolamento e guinada

- **Rolamento:** o *sidestick* comanda **taxa de rolamento**, máx. 15°/s.
  - Com *stick* neutro, a inclinação é mantida até 33°.
  - Além de 33° há estabilidade espiral positiva: a inclinação volta a 33° se o *stick* é solto.
  - Limite de 67°; 45° em proteção de α ou de alta velocidade.
- **Guinada:** coordenação de curva e amortecimento do *dutch roll* pelo FAC (no FAC via ELAC na lei normal); o
  pedal comanda o leme diretamente, somado ao amortecedor.
  - Limitador de curso do leme (RTL) por velocidade [tabela do FAC, verificar];
  - trim do leme.

### 2.4 Proteções

| Proteção | Comportamento publicado | Limiares [verificar no FCOM DSC-27-20] |
|---|---|---|
| Atitude de arfagem | limita θ | +30° (conf 0–3), reduzido a +25° em baixa velocidade; +25° (FULL) → +20°; −15° |
| Inclinação | limite e estabilidade espiral | 33° neutra; 67° máx.; 45° em proteções |
| Fator de carga | limite absoluto | +2,5/−1 g (limpo); +2/0 g (flaps) |
| Alto α | entre α prot e α max o *sidestick* comanda α (lei de α) em vez de C*; auto-trim congelado; com *stick* para trás total, α max | α prot e α max por configuração e Mach (calculados pelo FAC; o FG traz tabelas em `a320-fbw.xml:94-180`) |
| α floor | o A/THR comanda TOGA (A/THR "TOGA LK") independentemente da posição das manetes | ~9,5° (conf 0), 15° (1 e 2), 14° (3), 13° (FULL) [verificar]; inibido abaixo de 100 ft RA |
| Alta velocidade | acima de VMO+6 kt / MMO+0,01 o sistema soma ordem de nariz para cima; a autoridade de nariz para baixo do *stick* é reduzida; inclinação limitada a 45° | VMO 350 KCAS, MMO 0,82 (TCDS A.064) |
| Low energy (aviso "SPEED SPEED SPEED") | aviso | FAC |

### 2.5 Leis degradadas e reconfiguração

| Lei | Quando (resumo) | Arfagem | Rolamento | Proteções |
|---|---|---|---|---|
| Normal | tudo disponível | C* | taxa | todas |
| Alternada (ALT 1) | p. ex. dupla pane de ADR, dupla pane de hidráulico (verde+amarelo ou azul+verde), perda de ELAC sem SEC… | demanda de n_z (como a normal) | direta (ALT 2) ou normal limitada | estabilidade de baixa velocidade (comando nariz para baixo perto do estol, aviso de estol sonoro) e de alta velocidade; sem proteção de inclinação |
| Alternada (ALT 2) | casos com perda de rolamento normal | n_z | **direta** | idem, menos |
| Direta | p. ex. tripla pane de ADR, alternada com trem baixado (para o arredondamento), perda de computadores | deflexão ∝ *stick* (ganho por CG/conf) | direta | nenhuma; "USE MAN PITCH TRIM" |
| Reserva mecânica | perda de todos os computadores ou de toda a energia elétrica | THS pela roda de trim (cabo); leme pelos pedais | — | — |

A tabela completa de transições (cerca de 40 combinações de pane) está no FCOM (DSC-27-30). No WingSim:
- o script `FlightControlLaws` reescreve `fbw.nas:170-240` (`/it-fbw/law`) com a mesma lógica;
- um teste de tabela (§6) percorre cada combinação de pane do catálogo `failures.json` e confere a lei resultante
  contra a tabela do FCOM transcrita no teste, com a página citada.

### 2.6 Dados de ar e inércia que as leis consomem (contrato com a A4)

- 3 ADIRU (ADR + IR). As leis usam a média/votação das três:
  - um ADR que diverge é rejeitado;
  - dois que concordam errados vencem o certo. Esse é o caso XL888T, com α bloqueado por água congelada (BEA 2010).
- Saídas exigidas da A4, com `Validity` do `Sensor` (A1 §3.2):
  - `adr.N.cas_kt`, `adr.N.mach`, `adr.N.alpha_deg`, `adr.N.alt_ft` (altitude com o ajuste do lado; a de pressão é
    `adr.N.pressure_alt_ft`), `adr.N.valid`, `adr.N.alpha_valid`;
  - `ir.N.n_z`, `ir.N.q_dps`, `ir.N.theta_deg`, `ir.N.phi_deg`, `ir.N.p_dps`, `ir.N.r_dps`, `ir.N.valid` (atitude, taxas
    e fatores de carga; o rumo e a navegação têm `hdg_valid` e `nav_valid`);
  - `ra.N.height_ft`, `ra.N.valid` (modo *flare*).
- Entregue na fase 1 (2026-10-16, A4 integrada): `scripts/ata34-navigation/Adiru.cs` publica as palavras acima na
  taxa dos rótulos ARINC 429 e a consolidação dos usuários pelo `Sdk/Control/TriplexMonitor` (mediana de três, rejeição
  confirmada e travada, desacordo dos dois restantes): `adr.voted.cas_kt`, `.mach`, `.pressure_alt_ft`, `.alpha_deg`,
  `.speed_valid`, `.alt_valid`, `.alpha_valid` (0 consolidado, 1 uma fonte, 2 nenhuma ou desacordo), `adr.disagree`,
  `ir.voted.theta_deg`, `.phi_deg`, `.p_dps`, `.q_dps`, `.r_dps`, `.n_z`, `.n_y`, `.valid`, `ir.disagree`,
  `adr.N.rejected`, `ir.N.rejected`. Limiares [est] no script (`A320AdirsTests`).
- As leis **nunca** leem `airdata.*` ou `motion.*` (os valores perfeitos): só os sensores. Um teste de arquitetura
  dos scripts do pacote confere isso.

## 3. Superfícies e atuadores

### 3.1 Inventário (A320ceo; FCOM DSC-27-10 [verificar])

| Superfície | Atuadores | Hidráulico | Computador |
|---|---|---|---|
| Profundor E/D | 2 servos por lado (um ativo, outro em amortecimento) | E: verde + azul; D: amarelo + azul | ELAC 2/1, SEC 2/1 |
| THS | macaco de parafuso com 2 motores hidráulicos | verde + amarelo | ELAC 2 → ELAC 1 → SEC 1/2 (3 motores elétricos); roda de trim mecânica |
| Aileron E/D | 2 servos por lado | verde + azul | ELAC 1/2 |
| Spoilers 1–5 por asa | 1 servo cada | 1 e 5: verde; 2 e 4: amarelo; 3: azul [verificar] | SEC 3/1/2 |
| Leme | 3 servos | verde, azul, amarelo | FAC (amortecedor, trim, limitador); pedais mecânicos |
| Slats/flaps | PCU com 2 motores hidráulicos cada (SFCC 1/2) | slats: verde + azul; flaps: verde + amarelo | SFCC |

O `a320-fcs.xml` do FG traz a alocação usada pelo modelo dele. O importador a lê, e o teste do §6 compara com esta
tabela.

### 3.2 Modelo físico do servo (novo no `Sdk/Control`, `HydraulicActuator`)

- Vazão disponível na válvula: Q = K_v · x_v · √(max(0, P_s − P_r − F_L/A)), com x_v ∈ [−1, 1] a abertura comandada
  e F_L a carga (momento de charneira / braço).
- Velocidade da haste: v = Q/A, limitada pela vazão máxima da válvula.
- Força máxima: F_max = (P_s − P_r)·A. Acima dela a superfície **recua** (*blow-down*) até o momento de charneira
  igualar.
- Servo em amortecimento (o outro do par): força de amortecimento −c·v; sem pressão, os dois amortecem.
  - Sem servo ativo, a superfície fica em *zero hinge moment* (flutua: `ActuatorFailure.Floating`, A1 §3.2).
- Consumo: o atuador publica Q (para o balanço do hidráulico, §4.1).
- Parâmetros [est]: área, braço, K_v, c. Calibração em três passos:
  - taxa sem carga = taxa publicada ou a do FG;
  - *blow-down* do aileron a VMO coerente com a autoridade de rolamento publicada;
  - perda de um sistema não muda a taxa sem carga (cada servo é dimensionado para o todo).

### 3.3 Momento de charneira

- Novo no `AeroSurfaceComponent`: por superfície de controle, momento de charneira
  H = q̄·S_c·c_c·(C_h0 + C_hα·α + C_hδ·δ).
  - C_hα, C_hδ de ESDU/DATCOM para o perfil e a razão de corda [est].
  - Publicado em `aero.<surface>.<device>.hinge_nm`.
- A mesma soma de momentos dá a carga no macaco do THS (pivô no dado do pacote) e alimenta a roda de trim manual da
  reserva mecânica:
  - força no aro = atrito + k·|M_pivô| (método da [antiga A3 do 737](README.md#dados-do-737-max-arquivados));
  - as medidas de aro do 737 são referência de ordem de grandeza, não de valor.

### 3.4 THS

- Taxa do macaco (motores hidráulicos) por fonte: automática (ELAC) e pela roda.
  - Valores [verificar FCOM]; o FG tem a taxa em `a320-fcs.xml`.
- Faixa: +13,5° nariz para cima a −4° nariz para baixo [verificar, FCOM DSC-27-10].
- Ajuste de decolagem pelo CG (%MAC) na folha de carga: tabela do FCOM (FCOM PRO-NOR-SOP) e a da calculadora de
  decolagem do WingSim.

## 4. Sistemas de potência

### 4.1 Hidráulico

Topologia (FCOM DSC-29; ver `a320-hydraulic.xml`):
- **Verde:** EDP do motor 1.
- **Amarelo:** EDP do motor 2 + bomba elétrica + bomba manual (portas de carga).
- **Azul:** bomba elétrica + RAT.
- 3 000 psi nominal.
- PTU bidirecional verde ↔ amarelo:
  - ativa quando |Δp| > 500 psi [verificar];
  - inibida em partes do solo (primeiro motor, freios de estacionamento) conforme o FCOM;
  - o FG traz a lógica.
- Válvulas de prioridade cortam consumidores pesados com pressão baixa.

Modelo físico (componente C# `HydraulicSystem` em `FlightDynamics/Systems` ou script, ver §7):
- Cada bomba:
  - curva de pressão × vazão (pressão compensada: vazão máxima até a pressão de corte, depois rampa para zero);
  - EDP: vazão máx. ∝ N2 do motor [est: ~140 l/min ou 37 gpm a N2 de decolagem; verificar];
  - bomba elétrica: ~23 l/min (6,1 gpm) [verificar];
  - RAT: curva de potência × velocidade [est].
- Rede: um nó de pressão por sistema com acumulador: C·dP/dt = ΣQ_bombas − ΣQ_consumidores − Q_vazamento − Q_PTU.
  - Consumidores: atuadores (§3.2), freios, trem, reversores.
- Carga no motor: P_eixo = P·Q/η_bomba (η ≈ 0,85 [est]) → torque no N2 do `TurbofanComponent`.
  - Interface nova `IShaftLoad`: potência extraída por eixo, lida no `PreStep`.
- Quantidade do reservatório e vazamento (`failures.hydraulic.green.leak_lpm`).

### 4.2 Elétrico

Topologia (FCOM DSC-24; `a320-electrical.xml`):
- 2 IDG (90 kVA, 115/200 V, 400 Hz) [verificar];
- APU GEN 90 kVA; externa;
- gerador de emergência (CSM/G, ~5 kVA, acionado pelo azul via RAT) [verificar];
- inversor estático, 2 baterias de 23 Ah (24 V Ni-Cd) [verificar];
- TR 1, TR 2, ESS TR;
- barras: AC BUS 1/2, AC ESS (+ SHED), DC BUS 1/2, DC BAT, DC ESS (+ SHED), HOT BUS 1/2;
- corte das *galleys* com um gerador só.

Modelo:
- a lógica de relés vem do XML;
- carga de cada barra = soma dos consumidores ligados (tabela do pacote, [est] por equipamento; os grandes:
  bombas, aquecimentos, *galleys*, ventiladores);
- potência no eixo: P_IDG/η (η ≈ 0,75–0,8 [est]) → `IShaftLoad` no N2;
- bateria:
  - modelo de Shepherd (tensão × estado de carga × corrente) com 23 Ah;
  - aceite: autonomia da configuração "só bateria" coerente com o FCOM [verificar o tempo publicado];
  - o gerador de emergência exige RAT e velocidade.

### 4.3 Pneumático, ar-condicionado e pressurização

Topologia (FCOM DSC-36, -21):
- sangria de IP/HP do motor (CFM56-5B: estágios 5 e 9 [verificar]), válvula de HP fechando em potência alta;
- pré-resfriador com ar do fan; BMC 1/2; *crossbleed*; sangria da APU;
- 2 *packs* com fluxo LO/NORM/HI (~80/100/120 % [verificar]);
- 2 CPC; válvula de saída;
- válvulas de segurança a ~8,6 psi e −1 psi [verificar]; Δp máx. ~8,6 psi;
- altitude de cabine máx. normal 8 000 ft; aviso de altitude de cabine a 9 550 ft [verificar];
- anti-gelo de asa (slats 3–5) e de motor.

Modelo:
- **Sangria no motor:**
  - fração β = ṁ_sangria/ṁ_núcleo;
  - efeito no `TurbofanComponent`: limite de N1 reduzido e EGT aumentada para o mesmo N1, por coeficientes
    calibrados [est: ~0,5–1 % de N1 e 10–20 °C com *packs* + anti-gelo; tabela de correções de sangria do FCOM PER
    como alvo, verificar];
  - os modos do FADEC já têm `AntiIceVar` (`TurbofanDefinition.cs:196`); a sangria vira uma entrada contínua.
- **Cabine** (componente `CabinPressure`):
  - massa de ar m_c no volume V_c [est: ~140 m³ para cabine + porões; verificar no AC da Airbus];
  - dm_c/dt = ṁ_packs − ṁ_válvula(A_v, p_c, p_∞) − ṁ_vazamento;
  - vazão compressível por orifício (bloqueada para p_∞/p_c < 0,528);
  - p_c·V_c = m_c·R·T_c;
  - o controlador do CPC é um PI na taxa de altitude de cabine, com a programação de altitude-alvo pelo plano de voo
    e pela altitude de pouso (FCOM).
- Saídas:
  - `cabin.altitude_ft`, `cabin.rate_fpm`, `cabin.delta_p_psi`;
  - `cabin.outflow_valve_pct`, `cabin.temperature_c`;
  - despressurização por orifício equivalente (`failures.cabin.hole_m2`).

### 4.4 APU

- Componente de turbina simplificado (N, EGT, partida ~60 s [est]).
- Sangria limitada por altitude; gerador 90 kVA [verificar envelope].
- Fornece ar de partida aos motores: o `starterAirVar` do turbofan (`TurbofanDefinition.cs:188`) passa a ler a
  pressão do duto (`pneumatic.duct.L/R.psi`).

## 5. Entradas e saídas no barramento (principais)

| Família | Produtor | Unidade |
|---|---|---|
| `fctl.law`, `fctl.yaw_law`, `fctl.elac.N.ok`, `fctl.sec.N.ok`, `fctl.fac.N.ok` | `FlightControlComputers`/`FlightControlLaws` | enum/bool |
| `fctl.cstar_cmd`, `fctl.nz_cmd`, `fctl.alpha_prot_deg`, `fctl.alpha_max_deg`, `fctl.alpha_floor` | leis | g, °, bool |
| `surfaces.*` (como hoje) | atuadores | ° (convenção do `CLAUDE.md`) |
| `aero.<surface>.<device>.hinge_nm` | `AeroSurfaceComponent` | N·m |
| `hydraulic.<sys>.psi`, `.flow_lpm`, `.qty_l`, `hydraulic.ptu.active` | hidráulico | psi (indicação), l/min, l |
| `elec.<bus>.v`, `elec.<gen>.kva`, `elec.bat.N.soc` | elétrico | V, kVA, razão |
| `pneumatic.duct.L/R.psi`, `engines.N.bleed_kgps` | pneumático | psi, kg/s |
| `engines.N.shaft_load_kw` | soma das cargas no N2 | kW |
| `cabin.*` | cabine | ft, fpm, psi |

## 6. Testes e critérios de aceite

| Teste | Arquivo | Aceite (fonte) |
|---|---|---|
| `NormalLawHoldsFlightPathWithStickNeutral` | `A320/A320FbwTests.cs` | com *stick* neutro em curva de 30°, Δγ < 0,5° em 30 s; n_z = cos θ / cos φ ± 0,02 (FCOM) |
| `CStarStepResponseInsideTobieEnvelope` | idem | resposta de C* a degrau de 0,5 g dentro do envelope de Tobie et al. (1966) a 250 KCAS/FL100 e 320 KCAS/FL300 |
| `LoadFactorLimitsClean/Flaps` | idem | *stick* para trás total: n_z máx. 2,5 ± 0,05 limpo e 2,0 ± 0,05 com flaps; para frente: −1/0 g |
| `HighAlphaProtectionHoldsAlphaMax` | idem | *stick* para trás mantido, motores em marcha lenta: α estabiliza em α max ± 0,5°, sem estol (`aero.wing.stalled` < 0,1) |
| `AlphaFloorCommandsToga` | idem | ao cruzar o limiar da configuração, `fadec.athr.mode` = TOGA LK em < 0,5 s |
| `HighSpeedProtectionLimitsOverspeed` | idem | *stick* para frente mantido a partir de VMO: velocidade máxima < VMO + 16 kt [verificar o limite publicado] |
| `BankAngleProtection` | idem | *stick* lateral total: φ ≤ 67°; solto acima de 33°, volta a 33° |
| `RollRateDemand` | idem | *stick* lateral total: p = 15 ± 1 °/s em regime |
| `FlareModeLowersTheNose` | idem | sem comando abaixo de 30 ft RA: −2° de atitude em 8 s ± 10 % |
| `LawReconfigurationTable` | `A320/A320LawTests.cs` | para cada combinação de pane do catálogo (≈ 40), a lei resultante = tabela do FCOM transcrita no teste |
| `TwoFrozenAoaProbesDefeatTheHealthyOne` | idem | réplica do XL888T (BEA): sondas 1 e 2 congeladas, a 3 boa; a proteção de α não age; com velocidade baixa a lei degrada como no relatório |
| `SingleHydraulicLossKeepsUnloadedRates` | `A320/A320HydraulicTests.cs` | perda do verde: taxas sem carga iguais; *blow-down* do aileron a VMO maior que com dois sistemas |
| `PtuStartsAtDeltaP` | idem | EDP 2 desligada: PTU liga com Δp > 500 psi e o amarelo sobe a > 2 500 psi [verificar] |
| `RatPowersBlueAndEmergencyGenerator` | idem | perda de AC 1+2 acima de 100 kt: RAT desce em < 8 s [verificar], azul > 2 500 psi, AC ESS alimentada |
| `GeneratorLoadSlowsN2AtIdle` | `A320/A320PowerTests.cs` | com 90 kVA de carga, o N2 de marcha lenta cai ou o fluxo de combustível sobe pelo valor calculado da potência no eixo (±10 %) |
| `BleedRaisesEgtAndLowersN1Limit` | idem | *packs* + anti-gelo: ΔN1 de limite e ΔEGT dentro da faixa das correções de sangria do FCOM PER [verificar] |
| `CabinFollowsTheSchedule` | `A320/A320CabinTests.cs` | subida a FL390: cabine ≤ 8 000 ft, taxa ≤ 1 000 fpm [verificar a programação]; Δp ≤ 8,6 psi |
| `HoleDecompressionTimeScalesWithArea` | idem | tempo até 14 000 ft de cabine ∝ V_c/A_orifício (lei de orifício), dentro de 10 % da solução analítica |
| `LawsReadSensorsNotTruth` | `A320/A320PackageTests.cs` | nenhum script de `fctl` resolve `airdata.*` ou `motion.*` |

## 7. Dependências, frequência, custo, arquivos

- **Onde vivem:**
  - leis e lógica de computadores: scripts C# do pacote (`data/aircraft/a320-*/scripts/`), sobre os blocos do `Sdk`;
  - física de hidráulico, elétrico, pneumático e cabine: **componentes C#** novos em
    `src/WingSim.FlightDynamics/Systems/` (`HydraulicSystem`, `ElectricalSystem`, `PneumaticSystem`, `CabinPressure`,
    `ApuComponent`), registrados no `ComponentRegistry` (`ComponentRegistry.cs:14-28`). São genéricos e configurados
    pelo `flight_model.json`; servem a MD-11, 777 e outros;
  - a lógica de relés e válvulas fica no grafo importado (A2).
- **Frequência:**
  - leis a 240 Hz (o passo);
  - atuadores no passo;
  - balanço hidráulico a 240 Hz (a constante de tempo do acumulador é curta);
  - elétrico e cabine a 60 Hz (*rate group*);
  - lógica importada nas taxas da A2.
- **Custo esperado:**
  - leis + 30 atuadores: < 20 µs/passo;
  - sistemas físicos: < 15 µs/passo;
  - total < 1 % de um núcleo a 240 Hz.
- **Prioridade:** P1, logo depois da A2 e do pacote A320 voando (modelo de voo do A320 = frente própria, com o
  `flight_model.json` validado contra Airbus/EASA).
- **Arquivos:**
  - `Sdk/Control/HydraulicActuator.cs` (novo);
  - `FlightDynamics/Aerodynamics/AeroSurfaceComponent.cs` (momento de charneira);
  - `FlightDynamics/Propulsion/TurbofanComponent.cs` (`IShaftLoad`, sangria contínua);
  - `FlightDynamics/Systems/*` (novos);
  - pacote `data/aircraft/a320-*` (scripts `FlightControlComputers`, `FlightControlLaws`, `NormalLawPitch`,
    `NormalLawRoll`, `Fadec`, `Fire`, `Apu`; `failures.json`);
  - documentos: `AIRCRAFT_PACKAGES.md`, `CODEMAP.md`, READMEs, doc 10 §3.11-3.12.

## 8. Fontes e dados não públicos

Fontes:
- EASA TCDS A.064 (família A318/A319/A320/A321): modelos, motores, VMO/MMO, altitudes, limites de CG.
- Airbus, *A320 Aircraft Characteristics – Airport and Maintenance Planning* (público): dimensões, ver E1/S1.
- FCOM derivado público: as descrições DSC-21/24/27/29/36 circulam em material de treinamento. Usar como fonte de
  limiares, sempre marcados [verificar].
- Airbus *Flight Operations Briefing Notes* e revista *Safety First* (públicas): leis, proteções, reconfiguração.
- Favre, C., "Fly-by-wire for commercial aircraft: the Airbus experience", *Int. J. Control* 59(1), 1994.
- Brière, D.; Traverse, P., "AIRBUS A320/A330/A340 electrical flight controls: a family of fault-tolerant systems",
  FTCS-23, 1993.
- Traverse, P.; Lacaze, I.; Souyris, J., "Airbus fly-by-wire: a total approach to dependability", IFIP WCC 2004.
- Tobie, H. N.; Elliott, E. M.; Malcom, L. G., "A new longitudinal handling qualities criterion", NAECON 1966 (C*).
- MIL-HDBK-1797 (qualidades de voo, critérios de período curto).
- BEA, relatório final D-AXLA (A320, Perpignan, 27/11/2008): sondas de α congeladas, comportamento das proteções.
- NTSB AAR-10/03 (US Airways 1549): proteção de α e *phugoid damper* no pouso na água.
- KNKT, relatório final PK-AXC (QZ8501, 2014): limitador de curso do leme, reset de FAC, lei alternada.
- BEA, relatório final AF447 (A330, mesma família de leis): lei alternada com sondas de pitot congeladas.

Não encontrado publicamente (fica [est] com método de calibração):
- ganhos das leis;
- áreas, vazões e coeficientes dos servos;
- curvas das bombas;
- tabela de cargas elétricas por equipamento;
- volume exato da cabine pressurizada;
- coeficientes de correção de sangria por motor (há tabelas no FCOM PER, não públicas oficialmente).
