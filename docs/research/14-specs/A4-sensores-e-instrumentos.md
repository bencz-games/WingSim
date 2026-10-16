# A4 — Sensores, instrumentos e navegação: pitot-estático, ADIRU, radioaltímetro, bússola, rádios, GNSS

Frente A4 da [pesquisa 13 §15 e §30.2](../13-requisitos-simulador-completo.md). Fecha o "último elo" da cadeia física:
movimento → **sensores** → sistemas, telas e automação. Contratos que esta frente cumpre:
- A3 §2.6: as leis do A320 leem `adr.N.*` e `ir.N.*`, nunca `airdata.*`/`motion.*`;
- A5: o FMGC usa só a A4 como fonte de dados de ar, inércia, rádio e GNSS;
- E3: as telas mostram valor, traços ou bandeira pela validade do `Sensor` (SSM do ARINC 429);
- A6: GPWS/EGPWS, windshear e TCAS consomem radioaltímetro, ADR, IR, ILS e GNSS daqui.

**Situação (2026-10-16): em andamento.** O trabalho pausado em 2026-10-14 (*branch* `worktree-agent-ac71a219284211941`)
entrou no `main` com a fase 1 da A3, revisado e completado no que a A3 precisa. Medido (`tests/WingSim.Tests/Sensors/`,
`A320/A320AdirsTests`):
- **Pitot-estático** (`FlightDynamics/Sensors/PitotStaticComponent`, `PneumaticLine`): pitot com a entrada bloqueada e o
  dreno aberto abaixo de 30 kt em 0,43 s; com o dreno bloqueado, uma subida de 5 000 ft leva a CAS indicada de 238 a
  378 kt (analítico 378,4); estática bloqueada: altímetro parado (0,06 ft), VSI 0,3 ft/min, CAS 141,1 kt contra o
  analítico 141,1; atraso de linha 19,7 ms ao nível do mar e 75,6 ms a FL390 contra Poiseuille 19,3 e 75,0.
- **ADR** (`Sdk/Avionics/AirDataComputer` sobre `Core/AirData/StandardAirData`): resíduo do erro de posição depois da SSEC
  ≤ 0,21 kt e ≤ 11 ft no A320 em três configurações (limite da CS 25.1323/1325: 5 kt ou 3 %; 30 ft/100 kt) e ASE de 21 ft
  a FL350 M0,78 (RVSM: 200 ft); no 737, ASE de 22 ft; correção de frio: 186 ft a 1 000 ft sobre campo a −30 °C (fórmula da
  ICAO 186, tabela do PANS-OPS 190); TAT a M0,78 na tropopausa igual a SAT(1 + 0,2·0,98·M²) a 0,01 K.
- **Palheta de α**: k_up·α + α₀ a 0,1°, separação de 2·k_β·β em derrapagem, ω_n 56,9 rad/s contra 57,0 do pacote.
- **IRS** (`InertialUnitComponent` + `Inertial/`): navegador perfeito sem erro em 1 h; período de Schuler 84,28 min,
  amplitude de velocidade 0,394 m/s (b·√(R/g) = 0,395); deriva no percentil 95 de 40 sementes: 0,82 NM/h parado e
  1,06 NM/h em cruzeiro (ARINC 704: 2 NM/h); erro de rumo do girocompasso = ε/(Ω cos φ) a 0,1 %; alinhamento em 600 s,
  1 274 s com o avião balançando, recomeço ao mover 1 m, sem alinhamento a 80° N; atitude válida 20 s depois do começo do
  alinhamento (o rumo só no fim); ATT a partir de OFF em voo: atitude a 0,1° depois de 30 s de ereção, rumo só depois de
  digitado; ATT por 30 min: atitude a 0,001°, rumo derivando pelo giro (0,466° contra b_z·t = 0,463°); tabela de
  declinação de 2025 lida em 2030 em Guarulhos difere do WMM em 0,31° (variação secular 0,28°).
- **Radioaltímetro**: erro sobre plano ≤ ARINC 707; ao lado de uma crista lê 209 m contra o retorno mais próximo de 204 m
  (a vertical: 298 m); A320 no solo −1,0/−1,2 ft; aproximação dentro de ±1,5 ft ou 2 % até o toque.
- **Bússola** de carta pendular: −25,8° ao passar pelo norte numa curva de 15° com inclinação magnética de 61° (carta
  pendular −25,4°); aceleração para leste mostra 79,7° (curva para o norte); no equador magnético −0,5°.
- **Rádio** (`World/Navigation`, `NavReceiverComponent`): DME a 6 000 ft = 0,985 NM; VOR atrás de um morro sem sinal
  (−13,3 dB), acima dele radial com 0,11° de erro; LOC 0,1550 DDM a 105 m na cabeceira; GS 0,0875 DDM a 0,12θ.
- **ADIRS do A320** (`scripts/ata34-navigation/`): em voo as três ADR e IR contra a verdade: CAS ≤ 0,52 kt, Mach
  ≤ 0,0011, α ≤ 0,05°, atitude ≤ 0,01°, rumo ≤ 0,03°, n_z ≤ 0,003 g (com a latência das palavras: 16 Hz + 30 ms no ADR,
  50 Hz + 20 ms no IR); pitot 1 bloqueado → ADR 1 rejeitado em 1,16 s, a CAS consolidada segue a verdade; dois ADR
  restantes discordando → ADR DISAGREE travado; XL888T: palhetas 1 e 2 congeladas, a 3 boa rejeitada quando o α real passa
  5° da congelada, α consolidado = o congelado; painel ADIRS: IR em OFF, NAV em voo (FAULT piscando, não alinha), ATT;
  perda da AC BUS 2: ADIRU 2 na bateria com ON BAT e desligado depois de 5 min; palavras certas já no primeiro passo
  depois de uma colocação (`OnPlaced`); 0 B alocados por passo com todos os sensores.
- **Custo** (todos os sensores do A320 num modelo só de sensores, i9-11900K a 4 núcleos): ≈ 20 µs por passo de 240 Hz;
  perto do chão os dois radioaltímetros fazem ≈ 25 consultas de chão por passo (60 Hz cada).

Pendências (com dono):
- **GNSS** (§6.3: almanaque, órbitas, RAIM/FDE, interferência, *spoofing*, hibridação GPIRS) e os testes
  `GnssRaimFlagsBadGeometry`, `JammerDropsTrackingByJs`, `SpooferPullsThePositionAndTheIrsNotices`: não começados.
- **CIFP** (ILS publicados dos EUA, procedimentos) e emissores de cenário (ação `emitter`): não começados; o ILS é
  sintetizado da pista.
- **Gelo e água nas sondas** (aquecimento `heatVar`, cristais de gelo, dreno cheio de chuva; TAT perto de 0 °C em
  cristais): esperam a frente C e a água de nuvem do campo; `IcedPitotChainRevertsTheLaw` espera também a A3 (lei
  alternada), a A5 (A/THR) e a A6 (avisos).
- **ADF**: efeito noturno, refração costeira, trovoada (`AdfPointsToLightning` espera os raios da B4); GS com lóbulos
  falsos e LOC com *bends* (fase 2 do §6.2).
- **Radioaltímetro**: sobre água calma o retorno só se perde além de 65–70° de inclinação (o aceite do §11 pede 40°): o
  diagrama gaussiano do feixe [est] deixa ganho demais fora do lóbulo principal para o retorno especular, que é muito
  forte; precisa do diagrama de uma antena de RA publicado. `RadioAltimeterUsesTheDeterministicGround` (com o
  `GlobalWorld` real) não foi escrito.
- IRS: referência TRUE acima de 73° N, entrada da posição inicial pelo MCDU, *fast realign*; o 737 sem modelo elétrico
  não perde o IRS por alimentação; a tabela de tempos de alinhamento do A320 é a do FlightGear [verificar no FCOM].
- Latência ARINC: taxas e atrasos dos rótulos são [est] (ARINC 429/704/706 não livres).
- Os ajustes do altímetro (`instruments.<lado>.baro_hpa`, `.baro_std`) não têm botões na cabine (P1.3); o HUD externo
  continua com `controls.altimeter_hpa`.

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | **A física da medição é componente C# do FDM** (genérica, configurada no `flight_model.json`): sondas e tomadas, linhas pneumáticas, palhetas de α, sonda de TAT, unidades inerciais, radioaltímetro, receptores de rádio e GNSS. **O processamento de aviônica é script do pacote** (ADR, IR, votação, monitores, SSM, *magvar* armazenado): ele muda de fabricante para fabricante | O erro de posição, o atraso de linha e o feixe do radioaltímetro dependem do escoamento e do terreno, que só o FDM conhece; a lógica (média de três ADR, rejeição, ALIGN) é do avião |
| 2 | Cada grandeza medida passa por um `Sdk/Control/Sensor` (A1 §3.2: atraso, ruído, quantização, faixa, panes, `Validity`); a física antes dele produz o **valor que o sensor de verdade veria** (pressão na tomada, ângulo da palheta, força específica no IRU) | Um pitot entupido erra a leitura sem tocar a TAS; o modo de pane é estado do componente (A1 decisão 4) |
| 3 | A IRS é uma **mecanização *strapdown* completa** (integração de giros e acelerômetros com erros de nível de navegação, sintonia de Schuler), não um "valor verdadeiro + deriva" | A deriva de ~1–2 NM/h, os erros de 84 min e o alinhamento que falha em latitude alta **emergem**; nenhuma tabela de deriva |
| 4 | O ambiente de rádio é um **contrato em `Core/Navigation`** (`IRadioEnvironment`: emissores, sinal no espaço, linha de visada), implementado pela `World` (auxílios do OurAirports e do CIFP, relevo do DEM, prédios) e pelos cenários (interferidores, *spoofers*) | O FDM não referencia a `World` (regra do `CLAUDE.md`), como o chão chega pelo `IGroundProvider`. `Core` não ganha dependência; nenhuma aresta nova no grafo |
| 5 | **Simular, nunca emular** (registro da decisão ARINC 610): o WingSim reproduz o comportamento funcional dos equipamentos a partir de documentos públicos; não roda software de aviônica real nem reimplementa binários | Licença (software de aviônica é proprietário) e escopo; o ARINC 610 trata do uso de aviônica real em simuladores, caminho que não seguimos |
| 6 | A latência do barramento de aviônica é modelada: cada saída de ADR/IR/RA sai em **taxa de rótulo ARINC 429** (amostra e retenção) com o atraso de transporte do equipamento | Laços de controle (A3/A5) e a QTG (D: atraso de transporte) precisam da latência real, não de zero |
| 7 | Dados de navegação: auxílios VOR/DME/NDB do **OurAirports `navaids.csv`** (domínio público); ILS (LOC/GS/DME) e procedimentos do **FAA CIFP** (domínio público, só EUA, ciclo AIRAC de 28 dias); fora dos EUA, ILS sintetizado da pista com frequência marcada como "não publicada" até haver fonte livre | O `navaids.csv` não traz ILS; o CIFP é a única base ARINC 424 livre que conhecemos; bases comerciais (Navigraph etc.) ficam fora |

Incertezas (detalhes no §9):
- os coeficientes de erro de posição (SSEC) do A320 não são públicos: modelo físico calibrado pelos limites de
  certificação (CS/14 CFR 25.1323, 25.1325) e por dados de *tower fly-by* publicados de transportes enflechados;
- o tempo de alinhamento do ADIRU do A320 por latitude (≈ 10 min a latitude média; mais longo perto de 70°) vem de
  material derivado do FCOM [verificar];
- os limiares de rejeição de ADR (votação) não são públicos com precisão; usamos a estrutura do relatório do BEA
  (D-AXLA) e marcamos os números [est].

## 1. O que existe

- O `Sensor` com panes e validade: `src/WingSim.Sdk/Control/Sensor.cs:11-52` (`SensorFailure` 0–7, `SensorValidity`
  Normal/NCD/FW), `:61-184` (atraso, lag, ganho, viés, deriva, ruído determinístico, quantização, faixa), `:187-230`
  (estágio de pane depois da cadeia sã, que continua rodando para o reparo).
- Dados de ar perfeitos: `src/WingSim.FlightDynamics/Auxiliary/AirDataPublisher.cs:33-65` registra `airdata.*`,
  `attitude.*`, `motion.*`; `:100-101` altitude MSL pelo geoide e **altitude indicada pela pressão estática exata com
  `controls.altimeter_hpa`** (`:44`, um ajuste único para o avião); `motion.pilot.*` no olho do piloto (`:63-65`).
- Relações de ar: `src/WingSim.Environment/Atmosphere/AirDataRelations.cs:20` (TAT com fator de recuperação, padrão
  1), `:24` (pressão de impacto compressível), `:31` (CAS), `:38` (Mach pela CAS), `:46` (EAS);
  `AtmosphereModel.cs:66-69` (altitude-pressão, altitude indicada com Kollsman).
- TAT publicada com recuperação 1: `FlightDynamics/Atmosphere/AtmosphereCoupling.cs:100`.
- Campo magnético: `src/WingSim.Core/Geodesy/WorldMagneticModel.cs:23-58` (WMM2025, domínio público), `:111`
  declinação, `:10-19` inclinação e componente horizontal.
- Chão para o radioaltímetro: `Physics/Contact/IGroundProvider.Query` (altura acima do chão num ponto ECEF) e
  `GeoidUndulation`; `World/GlobalWorld.cs:72-122` (`Query`, `HeightAt`), modo `DeterministicPhysics` (`:55`) para
  o replay. O DEM é o Copernicus GLO-30, um **DSM**: copas e prédios já sobem a superfície (o radioaltímetro real
  também mede o topo das árvores).
- Auxílios: `World/Airports/Database/AirportDatabaseBuilder.cs:106-121, 186-215` já lê o `navaids.csv` do OurAirports,
  hoje só para a variação magnética por aeroporto. Antenas de ILS como mobiliário: `World/Airports/AirportFurniture.cs:28-73`
  (`LocalizerArray` 300 m além da cabeceira oposta, `GlideSlopeMast` a 250–450 m da cabeceira e 120–180 m do eixo).
- O A320 do FG (`assets/aircraft/FlightGear/A320-family`, GPL-2.0): `Systems/pitot-static.xml` (3 pitots, 3 estáticas
  com `tau` 0,7 s e `error-factor` de derrapagem 0,42–0,45), `Systems/a320-adr.xml` (1 120 linhas: canais "ADR Align
  Fault", "ADR Inputs", "ADR Computation", "ADR Output"), `Nasal/Systems/ADIRS/ADR.nas` (alinhamento por temporizador,
  409 linhas), `Systems/instrumentation.xml` (instrumentos genéricos do FG: altímetros com `tau` 0,1 s, ADF, TCAS,
  radar, radioaltímetros), `A320-main.xml:2173-2201` (radioaltímetro: antena a x −1 m, z 2,52 m; varredura ±30° em
  passos de 10°; alcance 1 525 m). Servem de topologia e de comparação, não de dado (a física é nossa).

## 2. Pitot-estático

### 2.1 Topologia (genérica; o A320 como exemplo)

A320 (FCOM DSC-34 [verificar]): 3 pitots (CAPT, F/O, STBY), 6 tomadas estáticas (2 CAPT, 2 F/O, 2 STBY, cada par
cruzado entre os lados da fuselagem), 3 palhetas de α, 2 sondas de TAT; 8 ADMs (*air data modules*) convertem a
pressão em ARINC 429 perto das sondas, de modo que as linhas pneumáticas do ADIRU são curtas; o ISIS tem linhas
próprias, mais longas. 737: 3 pitots, tomadas e alternadas, sem ADM.

Pacote (`flight_model.json`, componente `airdata.pitot_static`):

```jsonc
{ "type": "pitot_static",
  "probes": [ { "id": "pitot1", "position": [x, y, z], "axis": [1, 0, 0], "heatVar": "elec.probe_heat.1",
                "drainDiameterMm": 0.6 } ],
  "ports":  [ { "id": "static1a", "position": [x, -1.9, z], "normal": [0, -1, 0], "pairWith": "static1b" } ],
  "lines":  [ { "from": "pitot1", "to": "adm1.pt", "lengthM": 0.8, "diameterMm": 4, "volumeCm3": 15 } ],
  "positionError": { "table": "pec_a320.json" }     // Δp/q̄ por α, β, Mach, configuração (§2.3)
}
```

### 2.2 Pressões na sonda e na tomada

- Pitot: p_t,probe = p_∞ + q_c(M_local)·η(θ), com M_local do escoamento no ponto da sonda (velocidade do ar no corpo +
  ω × r, como a faixa aerodinâmica faz: `AeroSurfaceComponent.cs:443`) e η(θ) a recuperação angular de uma sonda de
  pitot (≈ 1 até 15–20° de ângulo de fluxo e queda acima: Gracey, NACA TR-1303, 1957).
- Estática: p_s,port = p_∞ + q̄·C_p(α, β, M, configuração), o **erro de posição**. A tomada cruzada mede a média do par,
  o que cancela o termo de primeira ordem em β; o resíduo é o que o FG chama de `error-factor`.
- Nada disso muda a física do voo: o componente lê o estado e escreve no barramento só pressões medidas.

### 2.3 Modelo do erro de posição

Sem os dados de SSEC da Airbus, usamos a forma física e calibramos:
- Δp_s/q_c = a₀ + a₁·C_L + a₂·M² + a₃·β² (+ incrementos de flape e trem), com C_L do próprio FDM (`aero.wing.cl`);
- o ADR aplica uma correção (SSEC) com a mesma forma e coeficientes ligeiramente diferentes [est]; o **resíduo** é o
  erro que o piloto vê. O *standby* não corrige (ou corrige menos, conforme o pacote);
- calibração: o resíduo do sistema principal dentro de 25.1323(b) (erro do sistema ≤ 3 % ou 5 kt, o maior) e
  25.1325(e) (altímetro ±30 ft por 100 kt de CAS); o erro bruto de ordem de 0,01–0,03 q_c (faixa de transportes
  enflechados em DeAnda, *AFFTC Standard Airspeed Calibration Procedures*, AFFTC-TIH-81-5, 1981);
- RVSM: erro de sistema de altímetro (ASE) por avião ≤ 200 ft e média do grupo ≤ 80 ft (FAA AC 91-85B §4) como teto.

### 2.4 Linhas, dreno e bloqueios

- Linha pneumática como capacitância + resistência de Poiseuille: τ = 128·μ·L·V/(π·d⁴·p). Ex.: L = 5 m, d = 3 mm,
  V = 50 cm³: τ ≈ 0,02 s ao nível do mar e ≈ 0,11 s a FL390 (o atraso cresce com a altitude, como no avião).
- Dreno do pitot: orifício que liga a câmara à estática local, com vazão de orifício (bloqueada abaixo de
  p_s/p_t < 0,528). Por isso um pitot com a entrada bloqueada e o dreno aberto **cai para a pressão estática** (IAS
  → 0); com entrada e dreno bloqueados, a pressão fica presa e o velocímetro **vira altímetro** (IAS sobe na subida).
  Tomada estática bloqueada: pressão presa, altímetro parado, VSI zero, IAS baixa na subida e alta na descida.
- Causas de bloqueio (`failures.probe.<id>.*`, A1):
  - `inlet_blocked`, `drain_blocked`, `port_blocked` (insetos, fita, gelo);
  - gelo pela frente C: a sonda sem aquecimento (`heatVar` = 0 ou `failures.probe.<id>.heat`) acumula gelo e
    bloqueia a entrada pela taxa de acréscimo; **cristais de gelo** bloqueiam mesmo com aquecimento quando a água total
    excede a capacidade da resistência (AF447: BEA, relatório final, 2012, §1.16.3; 14 CFR 33 Ap. D);
  - água: chuva forte enche o dreno; o dreno escoa à taxa do orifício.

### 2.5 ADR (script do pacote)

- p_t e p_s do ADM → `Sensor` (atraso de 1–2 passos, quantização de 16 bits, ruído [est]) → CAS e Mach
  (`AirDataRelations.CalibratedAirspeed`/`MachFromCalibratedAirspeed`), altitude-pressão, altitude barométrica pelo
  ajuste do lado, VS barométrica (filtrada), SAT pela TAT e o Mach, TAS.
- Votação e monitores (estrutura do A320; números [est]):
  - comparação de CAS, Mach, α e altitude entre os três ADR; um que se afasta da mediana além do limiar por mais que
    o tempo de confirmação é rejeitado pelos usuários (leis, FMGC, FWC) e marcado `FailureWarning`;
  - dois iguais e errados vencem o certo (XL888T: α 1 e 2 congeladas; BEA D-AXLA 2010) — o teste `A320` da A3 cobre.
- Saídas: `adr.N.cas_kt`, `.mach`, `.alt_ft` (com o ajuste do lado), `.pressure_alt_ft`, `.vs_fpm`, `.tas_kt`,
  `.sat_c`, `.tat_c`, `.alpha_deg`, `.valid` (o `SensorValidity` agregado).

### 2.6 Ajuste do altímetro e erro de temperatura

- Por lado: `instruments.capt.baro_hpa`, `.baro_std` (o `cockpit.json` da E1 já usa esses nomes), F/O e *standby*;
  `controls.altimeter_hpa` (`AirDataPublisher.cs:44`) continua como padrão do HUD externo e dos pacotes sem cabine.
- QNH, QFE (o ajuste que dá zero no campo) e STD (1013,25 hPa) são só valores de ajuste: a conversão é a mesma
  (`AtmosphereModel.IndicatedAltitude`). O ATIS e o ATC da B1 (`weather.qnh_local_hpa`) dão o número.
- **Erro de temperatura fria emerge**: a altitude indicada usa a atmosfera-padrão entre o campo e o avião; a coluna
  real é mais fria (B1). O teste compara com a tabela de correção da ICAO (PANS-OPS, Doc 8168 Vol. I, Parte III,
  Seção 1, Cap. 4: a 1 000 ft acima de um campo a −30 °C, +190 ft; conferido: a tabela dá 190 ft, a antiga estimativa
  de ≈ 140 ft deste parágrafo estava errada) e com a fórmula aproximada da mesma seção,
  ΔH ≈ H·(15 − t₀)/(273 + t₀ − 0,5·L₀·H) (186 ft no mesmo caso).

## 3. Ângulo de ataque, TAT e outros sensores de ar

- **Palheta de α** (genérica): α_palheta = k_up·α_local + α₀ + (q·x_v − r·…)/V, com α_local do escoamento no ponto
  (velocidade do ar + ω × r) e k_up o *upwash* da fuselagem no local [est, 1,1–1,4 para palhetas laterais de nariz].
  A palheta lateral vê derrapagem: α_palheta += k_β·β·sin(posição na circunferência). Dinâmica de segunda ordem
  (massa e amortecimento aerodinâmico: ω_n ∝ √q̄, ≈ 10 Hz a 250 kt [est]; ζ ≈ 0,5).
  Panes: `frozen` (gelo ou água congelada no mancal: XL888T), `bias` (palheta danificada), `railed`.
- **TAT**: TAT_ind = SAT·(1 + 0,2·r·M²), r ≈ 0,98 (sonda do tipo Rosemount 102 [verificar]), constante de tempo ≈ 1 s;
  sonda molhada em nuvem lê perto do bulbo úmido; cristais de gelo levam a sonda a ≈ 0 °C (assinatura dos eventos de
  *rollback*, Mason, Strapp & Chow 2006). Hoje a TAT publicada usa r = 1 (`AtmosphereCoupling.cs:100`).
- **Acelerômetros e girômetros de controle** (os do IR, §4) e o **sensor de derrapagem** do FAC (pelo n_y lateral).

## 4. ADIRU / IRS

### 4.1 Mecanização

- O IRU fica num ponto do pacote (`position`), com desalinhamento de montagem [est, 0,05°].
- Sinais verdadeiros: força específica no IRU (como `motion.pilot.*`: f = f_cg + ω̇ × r + ω × (ω × r)) e ω inercial no
  corpo, do estado do RK4.
- Erros (nível de navegação, ARINC 704 [verificar números]): viés de giro 0,003–0,01 °/h, passeio aleatório angular
  0,001–0,003 °/√h, fator de escala 1–5 ppm, viés de acelerômetro 20–50 µg, desalinhamento 5–20 µrad; tudo
  determinístico pela semente do avião (`CounterRng`).
- Mecanização *strapdown* em NED com Terra elipsoidal e girante (Titterton & Weston, *Strapdown Inertial Navigation
  Technology*, 2ª ed., 2004, cap. 3): atitude por quaternion, velocidade com Coriolis e transporte, posição; o canal
  vertical é amortecido pela altitude barométrica (laço de terceira ordem). A 100 Hz em `double`.
- O resultado emerge: oscilação de Schuler (84,4 min), deriva de posição de ~0,5–2 NM/h (a especificação ARINC 704 é
  2 NM/h a 95 %), erro de rumo pela deriva do giro vertical.

### 4.2 Alinhamento e modos

- **Alinhamento** por girocompasso com o avião parado: nivelamento pelos acelerômetros e rumo pela componente
  horizontal da rotação da Terra. A precisão de rumo é σ_ψ ≈ ε_giro/(Ω·cos φ); acima de ~78° de latitude não alinha
  (FCOM/AMM do A320: alinhamento em ~10 min a latitude média, mais longo em latitude alta [verificar a tabela]).
- Movimento durante o alinhamento (rajadas, carga) aumenta o tempo; mover o avião reinicia ("ALIGN FAULT", canal do
  `a320-adr.xml`); posição inicial pelo MCDU (A5) comparada com a última armazenada.
- Modos: OFF, ALIGN, NAV, **ATT** (perda da referência de navegação: só atitude, rumo a inserir manualmente e que
  deriva livremente), *fast realign* em trânsito.
- **Magnético**: o IR calcula rumo verdadeiro; o magnético sai de uma **tabela de declinação armazenada** com a
  época da base (não de um magnetômetro). O pacote declara a época da tabela; o teste mostra a diferença real entre a
  tabela velha e o WMM2025 (o motivo da revisão periódica das tabelas). Acima de 73°N/60°S [verificar] o avião
  pede referência TRUE.
- **Hibridação** GPIRS (A320 com GPS): filtro de Kalman de posição e velocidade com o GNSS (§6) quando o RAIM vale.
- Saídas (contrato A3 §2.6): `ir.N.theta_deg`, `.phi_deg`, `.hdg_true_deg`, `.hdg_mag_deg`, `.p_dps`, `.q_dps`,
  `.r_dps`, `.n_x`, `.n_y`, `.n_z`, `.lat_deg`, `.lon_deg`, `.gs_kt`, `.track_deg`, `.vs_fpm` (inercial), `.wind_*`
  (com o ADR), `.mode`, `.align_remaining_s`, `.valid`.

### 4.3 Bússola de reserva e magnetômetro

- Bússola magnética de cabine como **carta pendular**: o conjunto ímã-carta flutua num líquido e se inclina com a força
  específica aparente (não com a vertical verdadeira); o torque magnético é o do campo do WMM projetado no plano da
  carta inclinada. Daí **emergem** o erro de curva (ao norte/sul) e o erro de aceleração (leste/oeste), proporcionais à
  inclinação magnética local (FAA, *Pilot's Handbook of Aeronautical Knowledge*, FAA-H-8083-25C, cap. 8).
- Dinâmica: segunda ordem com amortecimento viscoso [est: período 2–4 s, ζ 0,3–0,6].
- Desvio da instalação: coeficientes A–E (série de Fourier do rumo) do pacote, cartão de desvio.
- Magnetômetro (*flux valve*) para aviões que o têm (737 NG/MAX: não; aviação geral com HSI escravo: sim): mede o
  campo no corpo, com ferro duro e mole [est] e a precessão do giro direcional escravizado.

## 5. Radioaltímetro

- FMCW de 4,3 GHz (ARINC 707): a leitura é a **menor distância de retorno dentro do feixe**, não a altura sob o CG.
- Antena na barriga (`position` do pacote; A320 do FG: x −1 m, z 2,52 m). Feixe de ±20–30° [est; o FG usa ±30°].
- Algoritmo, a 60 Hz (*rate group*, A3 §7): pontos de chão numa grade polar sob a antena (centro + 3 anéis × 12
  azimutes, raio = h·tan(meio-ângulo)), altura de cada um por `IGroundProvider.Query`, distância oblíqua de cada ponto
  à antena, ponderada pelo ganho da antena (cos^n do ângulo fora do eixo) e pela refletividade da superfície (água
  calma reflete especular: com inclinação grande o retorno some → perda do sinal sobre o mar em curva, efeito real).
- Erros: ±1,5 ft ou ±2 % [verificar ARINC 707]; faixa 0–2 500 ft indicada (FCOM; acima disso NCD); a 14 CFR 121
  Ap. M item 26 dá a precisão de gravação (±2 ft ou ±3 % abaixo de 500 ft, ±5 % acima), que serve de teto.
- Sobre prédios e árvores lê o topo (o DSM e os prédios OSM de `CityObstacles` perto de aeroportos; L).
- Saídas: `ra.N.height_ft`, `.valid`. Consumidores: leis (modo *flare*, A3), autoland (A5), GPWS (A6), avisos de
  altitude.

## 6. Navegação por rádio e GNSS

### 6.1 Ambiente de rádio (`Core/Navigation/IRadioEnvironment`, implementado na `World`)

- Emissores: VOR, VOR-DME, VORTAC, DME, TACAN (só a parte DME), NDB do `navaids.csv`; LOC, GS, DME do ILS do CIFP (EUA)
  ou sintetizados da pista (frequência "não publicada", fora dos EUA); marcadores; interferidores e *spoofers* dos
  cenários (A1 §4.2: ação `"emitter"`).
- Para um receptor (posição ECEF, frequência), o ambiente devolve, por emissor sintonizado:
  - linha de visada pelo DEM (amostragem do perfil a cada 500 m–2 km, com o raio de Terra efetivo k = 4/3) e perda de
    difração por gume de faca (ITU-R P.526, método de Deygout com até 3 gumes);
  - potência recebida (EIRP, perda de espaço livre, difração) contra o volume de serviço publicado (FAA AIM 1-1-8:
    VOR H/L/T) e o limiar do receptor;
  - geometria (azimute, elevação, distância oblíqua).
- Cache por emissor e por célula: o perfil é recalculado só quando o avião anda > 1 km ou a cada 1 s.

### 6.2 Receptores (componentes C#)

| Receptor | Modelo | Erros e efeitos | Referências |
|---|---|---|---|
| VOR | radial = azimute magnético do emissor (declinação do próprio VOR, `slaved_variation_deg` do `navaids.csv`) | erro de sinal no espaço ±1,4° [ICAO Anexo 10 Vol. I, 3.3.3 verificar]; cone de silêncio; bandeira abaixo do limiar | ICAO Anexo 10 |
| DME | **distância oblíqua** 3D (não a horizontal: a 6 000 ft sobre o emissor lê ~1 NM) | ±0,2 NM [verificar DME/N]; busca e travamento ~1–2 s | ICAO Anexo 10 |
| LOC | DDM pela posição angular: 0,155 DDM em ±105 m (350 ft) na cabeceira (setor de 210 m), linear até o setor e saturando | *bends* de curso por *multipath* (fase 2: ruído espacial de baixa frequência dentro dos limites do Anexo 10 para a categoria); setor traseiro invertido | Anexo 10 3.1.3 |
| GS | DDM pelo ângulo de elevação: 0,0875 DDM a ±0,12θ; **lóbulos falsos** a ~2θ e ~3θ por um modelo de imagem do mastro sobre o chão (fase 2) | perda abaixo do horizonte local; sensibilidade ao relevo à frente da antena | Anexo 10 3.1.5 |
| Marcadores | cone vertical de 75 MHz | — | — |
| ADF/NDB | marcação relativa ao emissor | **efeito noturno** (onda celeste no crepúsculo: oscilação da agulha com amplitude crescente com a distância [est]), **refração costeira** (desvio ao cruzar a costa em ângulo raso), **trovoada** (a agulha aponta para descargas: eventos de raio da B4), erro de inclinação em curva | FAA-H-8083-15B *Instrument Flying Handbook*, cap. 9 |
| GNSS | §6.3 | §6.3 | — |

### 6.3 GNSS

- Constelação GPS (e Galileo, depois) a partir do **almanaque YUMA** (NAVCEN da Guarda Costeira dos EUA, domínio
  público) baixado para `data/cache/gnss` e congelado no replay; posição dos satélites pelas equações orbitais do
  IS-GPS-200 (domínio público).
- Satélites visíveis acima da máscara (5°) e **sem obstrução pelo relevo** (montanhas mascaram satélites baixos em vales);
  DOP pela geometria; erro de pseudodistância (ionosfera dependente do índice Kp da E5, troposfera, relógio, multipercurso)
  → posição por mínimos quadrados.
- **RAIM/FDE**: HPL contra HAL (2 NM rota, 1 NM terminal, 0,3 NM aproximação de não precisão: TSO-C129a/C145 [verificar]);
  "GPS PRIMARY LOST" quando não vale.
- **Interferência**: C/N0 efetivo = [1/(C/N0) + (J/S)/(Q·R_c)]⁻¹ (Betz, *Engineering Satellite-Based Navigation and
  Timing*, 2016), R_c = 1,023 Mchip/s, Q ≈ 1; perda de rastreio abaixo de ~28 dB-Hz [est]. Potência do interferidor
  pela distância e pela linha de visada do §6.1.
- ***Spoofing***: emissor com posição falsa; o receptor migra para o sinal falso quando ele chega com > 3 dB acima e
  com transição suave [est]; o RAIM pode não detectar; consequências emergem nos consumidores (FMGC, hibridação do IR,
  EGPWS com posição falsa dando alertas de terreno inexistentes: casos descritos pela EASA, SIB 2022-02R3 e revisões).
- Saídas: `gnss.N.lat_deg`, `.lon_deg`, `.alt_m`, `.gs_kt`, `.hpl_m`, `.sats`, `.cn0_dbhz`, `.mode`, `.valid`.

## 7. Barramento de aviônica (latência)

- Cada script de aviônica publica no passo, mas o **consumidor** lê por um `ArincLink` (Sdk): amostra e retém na taxa
  do rótulo, com atraso de transporte do equipamento. Exemplos [verificar ARINC 429/706/704]: atitude e taxas do IR a
  50 Hz; CAS, Mach e altitude do ADR a 16–32 Hz; radioaltímetro a 16–32 Hz.
- O teste de latência da D mede o atraso total: entrada → lei → superfície → movimento → IR → PFD.

## 8. Entradas e saídas, referenciais, dependências, frequência

- **Barramento:** novas famílias `pitot.*`/`static.*` (pressões medidas, Pa), `aoa.N.*`, `tat.N.*`, `iru.N.*` (sinais
  crus), `adr.N.*`, `ir.N.*`, `ra.N.*`, `nav.N.*` (VOR/ILS/DME/ADF por receptor), `gnss.N.*`, `compass.standby_deg`,
  `instruments.<lado>.baro_hpa|baro_std`; panes `failures.probe.*`, `failures.adr.N`, `failures.ir.N`,
  `failures.ra.N`, `failures.nav.N`, `failures.gnss.N` (A1). Unidades SI no componente; aviação só nos nomes de
  saída de aviônica, como o resto do barramento (`_kt`, `_ft`).
- **Referenciais:** probes e IRU em coordenadas do *datum* do pacote, corpo FRD; mecanização inercial em NED; rádio em
  ECEF/ENU do emissor; rumos magnéticos pelo WMM (ambiente) ou pela tabela armazenada (aviônica).
- **Dependências:** `Core/Navigation` (contrato, almanaque, órbitas) ← `World/Navigation` (navaids, CIFP, linha de
  visada), `FlightDynamics/Sensors` (componentes), `Sdk/Control` (`ArincLink`), scripts do pacote; `Simulation` liga o
  ambiente de rádio ao FDM. Nenhuma aresta nova.
- **Frequência:** pressões, palhetas e IRU no passo (240 Hz, a física é barata); mecanização inercial a 100 Hz;
  radioaltímetro, rádios e GNSS a 10–60 Hz (*rate group*); linha de visada a ≤ 1 Hz.

## 9. Fontes e licenças

| Fonte | Licença | Uso |
|---|---|---|
| OurAirports `navaids.csv` (https://ourairports.com/data/) | domínio público | VOR/DME/NDB/TACAN |
| FAA CIFP (https://www.faa.gov/air_traffic/flight_info/aeronav/digital_products/cifp/) | domínio público (EUA) | ILS, procedimentos; ciclo AIRAC de 28 dias |
| YUMA almanac (https://www.navcen.uscg.gov/) e IS-GPS-200 | domínio público | GNSS |
| WMM2025 (já em uso) | domínio público | campo magnético |
| ICAO Anexo 10, PANS-OPS Doc 8168; ARINC 429/704/706/707 | **não livres** (consulta, citação de valores) | tolerâncias de sinal e de equipamento [verificar] |
| 14 CFR 25.1323/1325, AC 91-85B, FAA-H-8083-15B/-25C | domínio público | limites de erro, comportamento |
| BEA D-AXLA (2010), BEA AF447 (2012) | públicos | cadeias de pane |
| FlightGear A320 (`pitot-static.xml`, `a320-adr.xml`, `ADR.nas`) | GPL-2.0 | topologia, comparação |

Não encontrado publicamente: SSEC do A320/737; constantes de tempo das sondas e ADMs; limiares de votação dos ADR;
especificação exata do feixe do radioaltímetro do A320.

## 10. Limites de validade

- O erro de posição é calibrado, não medido no avião: fora de α > 15° e β > 10° o modelo é extrapolado (marcado no
  indicador de envelope da A8).
- O GS e o LOC da fase 1 são ideais dentro do setor; *bends* e lóbulos falsos são fase 2.
- A propagação de rádio é por linha de visada + difração; sem refração anômala nem dutos.
- O GNSS não modela cintilação por pixel nem portadoras múltiplas; a degradação ionosférica é pelo Kp.

## 11. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `BlockedPitotWithDrainOpenReadsZero` | `tests/WingSim.Tests/Sensors/PitotStaticTests.cs` | entrada bloqueada a 250 kt: CAS < 30 kt em 30 s; a TAS da física não muda (1e-9) |
| `BlockedPitotAndDrainActsAsAltimeter` | idem | subida de 5 000 ft com pitot e dreno bloqueados: CAS indicada sobe ΔCAS = valor analítico pela pressão presa (±2 %) |
| `BlockedStaticFreezesAltimeterAndVsi` | idem | altímetro constante (±1 ft), VSI 0, CAS lê baixa na subida pelo valor analítico (±2 %) |
| `LineLagGrowsWithAltitude` | idem | τ medido por degrau = Poiseuille (±10 %) ao nível do mar e a FL390 |
| `PositionErrorWithinCertificationLimits` | `Sensors/AirDataCalibrationTests.cs` | *tower fly-by* simulado de VS a VMO em 3 configurações: resíduo do ADR principal ≤ 3 % ou 5 kt; altímetro ≤ ±30 ft por 100 kt CAS (25.1323/1325); ASE ≤ 200 ft em RVSM |
| `ColdTemperatureAltimeterError` | idem | campo a −30 °C, ISA−45: erro a 1 000 ft acima do campo = tabela da ICAO ±10 ft |
| `TatRecoveryFactor` | idem | M 0,78, SAT −56,5 °C: TAT = SAT(1 + 0,2·0,98·M²) ± 0,1 K |
| `AoaVaneSeesUpwashAndSideslip` | `Sensors/AoaVaneTests.cs` | palheta lê k_up·α + α₀ (±0,1°); com β = 5°, as palhetas esquerda e direita divergem pelo valor de k_β; dinâmica de segunda ordem com ω_n do pacote (±10 %) |
| `InsDriftIsNavigationGrade` | `Sensors/InertialTests.cs` | 5 h parado e 5 h em rota: erro radial de posição ≤ 2 NM/h (95 % de 40 sementes: o custo de 100 no conjunto de testes não se justificou); oscilação de Schuler com período 84,4 ± 0,5 min (`AccelerometerBiasGivesTheSchulerOscillation`) |
| `AlignmentNeedsAStationaryAircraft` | idem | parado: NAV em t_align do pacote ± 5 %; rajada de 30 kt durante o alinhamento aumenta o tempo; deslocamento de 1 m reinicia; a 80° de latitude não alinha |
| `AttModeHoldsAttitudeAndDriftsHeading` | idem | em ATT, atitude ±0,5° em 30 min; rumo deriva pela taxa do giro configurado |
| `StoredMagvarTableDiffersFromWmm` | `Sensors/InertialUnitTests.cs` | tabela de época 2025,0 lida em 2030,0 (o WMM2025 vale de 2025 a 2030; uma tabela de 2015 exigiria o WMM2015) num ponto de referência: diferença = a das duas épocas do WMM (±0,1°) |
| `CompassTurningAndAccelerationErrors` | `Sensors/CompassTests.cs` | curva coordenada de 15° passando pelo norte no hemisfério norte (inclinação 60°): a bússola fica para trás pelo valor da carta pendular; aceleração para leste mostra desvio para o norte; nenhum erro com inclinação 0 |
| `RadioAltimeterReadsTheNearestReturn` | `Sensors/RadioAltimeterTests.cs` | sobre uma crista sintética ao lado: lê a distância oblíqua mínima dentro do feixe, não a vertical; em curva de 40° sobre água calma perde o sinal (NCD); erro ≤ ±1,5 ft ou 2 % sobre plano |
| `RadioAltimeterUsesTheDeterministicGround` | idem | mesma leitura com e sem tiles finos residentes (`DeterministicPhysics`) |
| `DmeIsSlantRange` | `Sensors/NavRadioTests.cs` | 6 000 ft sobre o DME: 0,99 NM ± 0,02 |
| `VorShadowedByTerrain` | idem | VOR atrás de um morro do DEM de teste: bandeira; acima da linha de visada: radial ±1,4° |
| `IlsDeviationsMatchAnnex10` | idem | 0,155 DDM a 105 m do eixo na cabeceira; GS 0,0875 DDM a 0,12θ; DDM linear no setor (±2 %) |
| `AdfPointsToLightning` | idem | descarga da B4 a 20 km com o NDB a 60 km: a agulha desvia na direção da descarga pelo modelo |
| `GnssRaimFlagsBadGeometry` | `Sensors/GnssTests.cs` | almanaque versionado, vale com 4 satélites visíveis: HPL > HAL e `GPS PRIMARY LOST`; em céu aberto, erro horizontal 95 % ≤ 10 m |
| `JammerDropsTrackingByJs` | idem | interferidor de 10 W a 50 km: C/N0 efetivo pela fórmula (±1 dB) e perda de rastreio abaixo do limiar |
| `SpooferPullsThePositionAndTheIrsNotices` | idem | *spoofer* com deriva de 50 m/s: posição GNSS segue o falso; a hibridação do IR rejeita quando o resíduo passa do limiar; EGPWS (A6) recebe a posição falsa |
| `IcedPitotChainRevertsTheLaw` | `A320/A320SensorChainTests.cs` | **cadeia correlacionada** (cenário JSON): cristais de gelo (C) com aquecimento falho nas sondas 1 e 2 → CAS cai, ADR em desacordo → lei alternada (A3), A/THR desliga (A5), aviso (A6), na ordem e com os tempos do relatório AF447 (±20 %) |
| `SensorsAllocateNothing` | `A320/A320AdirsTests.cs` (`AllocationAssert`) | 0 B por passo com todos os sensores e a aviônica do ADIRS |

## 12. Prioridade, custo, arquivos

- **Prioridade:** P1, pré-requisito da A3 (leis) e da A5 (FMGC). Ordem interna: pitot-estático + ADR, IRS (atitude e
  taxas, depois navegação), radioaltímetro, palhetas e TAT, ajuste do altímetro; depois rádios e GNSS (com A5 fase 2).
- **Esforço:** pitot-estático e ADR ~5 dias; IRS ~5 dias; radioaltímetro ~2 dias; bússola ~1 dia; ambiente de rádio e
  receptores ~6 dias; GNSS ~5 dias; testes ~4 dias.
- **CPU** (estimativa, a medir): pressões/palhetas/TAT < 3 µs/passo; mecanização inercial 3 IRU a 100 Hz < 5 µs/passo
  médio; radioaltímetro 37 consultas de chão × 2 a 60 Hz ≈ 20 µs/passo médio; rádios e GNSS < 10 µs/passo médio; linha
  de visada < 1 ms por recálculo a ≤ 1 Hz.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Core/Navigation/` (novo) | `IRadioEnvironment`, `NavSignal`, `GnssAlmanac`, `GnssOrbit` |
| `src/WingSim.World/Navigation/` (novo) | `NavaidDatabase` (do `navaids.csv`, reaproveitando `CsvReader`), `CifpReader` (ARINC 424, só ILS e marcadores na fase 1), `RadioEnvironment` (linha de visada pelo DEM), `SyntheticIls` |
| `src/WingSim.FlightDynamics/Sensors/` (novo) | `PitotStaticComponent`, `AoaVaneComponent`, `TatProbeComponent`, `InertialUnitComponent` (+ `StrapdownNavigator`), `RadioAltimeterComponent`, `NavReceiverComponent`, `GnssReceiverComponent`, `StandbyCompassComponent`; registro no `ComponentRegistry` |
| `src/WingSim.Sdk/Control/` | `ArincLink` (amostra e retenção por rótulo) |
| `src/WingSim.Environment/Atmosphere/AirDataRelations.cs` | inversões (CAS → q_c, p_s → altitude) já existentes; nada novo além de documentação |
| `src/WingSim.Simulation/` | ligação do `IRadioEnvironment`; emissores de cenário (`ScenarioDocument`: ação `emitter`) |
| pacotes | `flight_model.json` (componentes de sensor), scripts `Adr.cs`, `Ir.cs`, `Adiru.cs`, `Isis.cs`; `failures.json` (sondas, ADR, IR, RA, rádios, GNSS) |
| testes | §11; dados versionados: almanaque YUMA, recorte do CIFP, DEM sintético de teste |
| documentos | `docs/CODEMAP.md` (Sensors, Navigation), READMEs de Core/World/FlightDynamics/Sdk, `docs/AIRCRAFT_PACKAGES.md` (componentes de sensor), `CREDITS.md` (OurAirports, CIFP, NAVCEN), pesquisa 08 (lacunas) e 10 (§3.3) |
