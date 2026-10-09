# 02 — Dados publicados do Boeing 737 MAX 8 e calibração do modelo WingSim

> Pesquisa de engenharia de desempenho para calibrar `data/aircraft/b737-max8/`. Onde não há dado público
> do MAX 8 usa-se o 737-800 (mesma asa básica, mesma fuselagem e empenagem) e isso fica indicado.
> Eixos do corpo: X para frente, Y para a direita, Z para baixo, em metros a partir da ponta do nariz.
> Ângulos em graus. **Nenhum arquivo do projeto foi alterado.** As correções propostas estão nas
> seções 5 e 6.

Legenda de confiança: **A** = documento oficial (Boeing/EASA/ICAO); **M** = derivado de documento oficial
ou de várias fontes secundárias que concordam; **B** = estimativa de engenharia ou fonte única não oficial.

---

## 0. Resumo executivo: maiores discrepâncias

| # | Problema | Impacto | Seção |
|---|----------|---------|-------|
| 1 | **Faltam ~25–30 % de sustentação com flap de decolagem.** O teste `TakeoffFlaps5` decola a **162 kt com 11,8° de pitch**. No avião real, com 66,7 t e flap 5, a decolagem é por volta de **150 kt com ~8,0°** (FCTM). A causa é que o Fowler é escalado linearmente com o ângulo (`fowlerExtension × δ/40`). No 737 a maior parte do recuo Fowler já acontece nos flaps 1–5. | Decolagem e tail strike | 3.3, 5.3 |
| 2 | **O ponto de contato da cauda está 0,26 m alto demais** (`tail` z=1,55). A malha 3D tem o ventre traseiro em z≈1,81 em x=−31. Do jeito atual, o tail strike com amortecedores estendidos ocorre a **12,2°**; o real é **11,0°** (FCTM, 737-800/MAX 8). Corrigir o ponto sem corrigir o item 1 faz o teste de decolagem bater a cauda. | Tail strike | 3.6, 5.5 |
| 3 | **`N1Rpm100 = 3894` é o valor do LEAP-1A.** O LEAP-1B tem **100 % N1 = 4397 rpm** e 100 % N2 = 17 167 rpm (EASA TCDS E.115). | Indicação e momento giroscópico | 3.5 |
| 4 | **TSFC estático ao nível do mar de 0,35 lb/lbf/h está ~20 % alto.** O ICAO EEDB dá **0,29** para o LEAP-1B28. Em cruzeiro, o TSFC do modelo (0,50) está ~6–8 % abaixo do esperado (0,53–0,55). | Consumo | 3.5, 5.4 |
| 5 | **O lapso de empuxo em altitude está ~10–16 % otimista.** Em FL350/M0,78 o modelo dá T/T0=0,232; um ciclo de alto BPR dá ~0,20. | Teto e razão de subida | 3.5 |
| 6 | **Painéis de spoiler trocados.** No 737NG/MAX o painel mais externo (#1/#12) e o mais interno (#6/#7) são *ground spoilers*; os flight spoilers são os #2–5/#8–11. O script trata o painel externo como flight spoiler. Além disso, `FlightDetentSpoiler = 33°` está alto: o real é **19,5°/24,5°** (pares interno/externo). | Rolagem e speedbrake | 3.2, 6 |
| 7 | **Estabilizador:** o real vai de **+4,2° LE up (0 un.) a −12,9° LE down (17 un.)**, ≈1°/unidade. O script usa 0,8°/un. com neutro em 4,0 (+3,2°…−10,4°). A taxa de 0,5°/s está alta: o main electric trim é **0,2 un./s com flaps recolhidos e 0,4 un./s com flaps estendidos**; o MCAS usa 0,27°/s. | Trim | 3.2, 6 |
| 8 | **Flaps:** a taxa constante de 2°/s leva UP→1 em 0,5 s. O real leva **~7–10 s** (limite do AMM: ≤14 s) e o curso completo 0→40 leva **~35–40 s**. | Configuração | 3.2, 6 |
| 9 | **Inércia em guinada e rolamento provavelmente baixa** (Izz 3,39e6, Ixx 0,91e6 kg·m² vazio). As estimativas independentes dão Ixx ≈ 0,9–1,45e6, Iyy ≈ 2,5–3,4e6 e Izz ≈ 3,2–4,3e6. | Dinâmica lateral | 3.4 |
| 10 | Pequenos ajustes geométricos: bitola **5,72 m** (y=±2,86, não ±2,82); motor em y=**4,82 m** segundo a Boeing (a malha tem 5,04–5,08); winglet da malha ~0,5 m mais alto que a APD. | Baixo | 3.1, 3.6 |

---

## 1. Fontes

| ID | Fonte | URL / caminho |
|----|-------|---------------|
| S1 | Boeing **D6-38A004 Rev K** (jul/2025), *737 MAX Airplane Characteristics for Airport Planning*. É o documento do MAX. O D6-58325-6 citado no pedido é o do 737-100…-500, e o do NG é o D6-58325-7. | https://www.boeing.com/content/dam/boeing/v2/airports/acaps/737MAX_RevK.pdf |
| S2 | Boeing D6-58325-7 Rev C (737NG ACAP) | https://www.boeing.com/content/dam/boeing/v2/airports/acaps/737NG_REV_C.pdf |
| S3 | **EASA TCDS IM.A.120** Issue 29 (Boeing 737), seção 8 (737-8/-9/-8200) | https://www.easa.europa.eu/en/downloads/7297/en |
| S4 | **EASA TCDS E.115** Issue 09 (CFM LEAP-1B) | https://www.easa.europa.eu/en/downloads/20810/en |
| S5 | **ICAO Aircraft Engine Emissions Databank** (EASA, 03/2026), UID 08P28CM143 (LEAP-1B28/28B1/28B2/28B3) | https://www.easa.europa.eu/en/downloads/131424/en |
| S6 | Boeing, *FAA Reference Code and Approach Speeds for Boeing Aircraft* (2016) | https://www.boeing.com/content/dam/boeing/v2/airports/faq/arcandapproachspeeds.pdf |
| S7 | Boeing 737 **FCTM** (FCT 737 (TM) Rev 15, jun/2016), cópia pública | https://aviationtricks.com/wp-content/uploads/2025/03/B737_FCTM-1.pdf |
| S8 | 737-800/CFM56-7B27 **QRH, cap. PI-QRH** (D6-27370-804), cópia pública | https://allafricanairways.com/wp-content/uploads/2023/07/737-800-Quick-Reference-Handbook-QRH-1.pdf |
| S9 | The Boeing 737 Technical Site, *Flight Controls* | http://www.b737.org.uk/flightcontrols.htm |
| S10 | idem, *Tailstrikes* (tabela do FCTM) | http://www.b737.org.uk/tailstrikes.htm |
| S11 | idem, *MCAS* | http://www.b737.org.uk/mcas.htm |
| S12 | idem, *Powerplant* | http://www.b737.org.uk/powerplant.htm |
| S13 | idem, *Limitations* | http://www.b737.org.uk/limitations.htm |
| S14 | Satcom Guru (P. Lemme), *Stabilizer Trim* | https://www.satcom.guru/2018/11/stabilizer-trim.html |
| S15 | 737 Solver, *Flight Controls* (taxas de trim) | https://737solver.com/flight-controls/ |
| S16 | Wolfram System Modeler, modelo `Boeing737800` (geometria, áreas e inércias) | https://reference.wolfram.com/system-modeler/libraries/Aircraft/Aircraft.Physical.FixedWing.Boeing737800.html |
| S17 | Aircraft Commerce nº 137 (2021), *737 MAX 8 & 9 fuel burn* | https://www.aircraft-commerce.com/wp-content/uploads/aircraft-commerce-docs/General%20Articles/2021/137_FLTOPS.pdf |
| S18 | JSBSim (LGPL 2.1), cópia local | `references/jsbsim/aircraft/737/737.xml`, `references/jsbsim/engine/CFM56.xml` |
| S19 | ProSim737 wiki (tempo de flap ~40 s) | https://wiki.prosim-ar.com/index.php/Known_Issues_737 |
| S20 | sjap.nl, *Trailing edge flaps operate slow* (limite do AMM UP→1 ≤ 14 s) | https://www.sjap.nl/?p=1694 |
| S21 | 14 CFR 33.73 (resposta de empuxo) e 25.119 | https://www.ecfr.gov/current/title-14/section-33.73 , https://www.ecfr.gov/current/title-14/section-25.119 |
| S22 | Roskam, *Airplane Design* Part V (raios de giração adimensionais) | livro |
| S23 | Wikipedia, *Boeing 737 MAX* (OEW 45 070 kg) | https://en.wikipedia.org/wiki/Boeing_737_MAX |
| S24 | Eurocontrol Aircraft Performance Database, B38M (V2 típico 145 kt) | https://contentzone.eurocontrol.int/aircraftperformance/details.aspx?ICAO=B38M |
| S25 | Medição da malha `model/model.glb` (Blender headless) e saída de `dotnet test` (B737FlightTests, HandlingDiagnostics) feitas nesta pesquisa | local |

---

## 2. Estado atual do modelo (medido)

Valores calculados a partir de `flight_model.json`, da malha e dos testes (S25):

| Item | Valor atual |
|------|-------------|
| Área geométrica da asa (seções, inclui a parte dentro da fuselagem) | 130,6 m² (2 × 65,3) |
| Envergadura das seções (até a raiz do winglet) | 33,8 m; o winglet não é superfície aerodinâmica |
| CMA da planta do modelo | 4,67 m, LE da CMA em x≈−17,45 |
| Enflechamento c/4 | 16° (raiz–kink, y 0–1,95), 33° (y 1,95–5,6), 26° (y 5,6–16,9) |
| Diedro | 1,5° (interno), 6,3° (externo) |
| Torção | +1° (raiz) → 0° (y=5,6) → −2° (ponta) |
| Estabilizador horizontal (exposto, de y=0,6) | 31,2 m², envergadura 14,34 m, c/4 da CMA em x≈−36,9 |
| Deriva (exposta) | 22,4 m², altura 6,6 m |
| CG vazio | x=−18,45 → **20 % CMA** (com LEMAC real −17,66, ver 3.1) |
| CG carregado padrão (66,7 t) | x≈−18,57 → **23 % CMA** |
| Malha: bitola principal | centros dos pares de rodas em y=±2,855 → 5,71 m |
| Malha: diâmetro das rodas | principal 1,14 m; nariz 0,72 m |
| Malha: plano de solo estático | z≈3,75–3,78 (pneus 3,98/3,91 menos a compressão do modelo 0,20/0,18) |
| Malha: ventre traseiro | z=1,81 em x=−31,0; z=1,87 em x=−30 |
| Malha: winglet | ponta superior z=−2,90 (6,65 m AGL); ponta inferior z=+0,17 (3,58 m AGL); |y| máx. 18,29 (envergadura 36,58 m) |
| Malha: entrada do motor | centro y≈5,08, z≈2,13; fundo da nacele z=3,25–3,34 (folga ≈0,45 m) |
| **Teste de cruzeiro** FL350 M0,78, 66,6 t | α=2,23°, N1 86,1 %, FF 2 023 kg/h (total), 19,8 kN por motor, trim 4,6 un., CL da asa 0,43 |
| **Teste de decolagem** flap 5, 66,7 t | VR (forçado 145 kt) a 904 m/25,9 s; **liftoff a 1 158 m, 162 kt, pitch 11,8°**, N1 98,6 %, 104,5 kN por motor |
| **Teste de estol** 66,7 t | flaps 0: IAS mínima nivelada 151 kt; alavanca 7 (flap 30): 120 kt |
| **Handling** a 250 kt | manche todo por 4 s: 29°/s de rolagem máxima; 30 % de manche: 8,7°/s de arfagem, nz 2,08; dutch roll: 2 cruzamentos de zero em 20 s |

---

## 3. Dados reais (com fontes)

### 3.1 Dimensões e geometria

| Parâmetro | Valor real | Conf. | Fonte |
|-----------|-----------|-------|-------|
| Envergadura com winglets AT | **35,92 m** (117 ft 10 in) | A | S1, S3 |
| Comprimento total | 39,52 m (129 ft 6 in, TCDS: 39,5 m de fuselagem) | A | S1, S3 |
| Altura (topo da deriva) | 12,29 m (TCDS); faixa de 11,86 a 12,45 m conforme o peso | A | S1, S3 |
| Largura / altura da fuselagem | 3,76 m / 4,01 m | A | S1 |
| Área de referência da asa | **127,0 m²** (MAX). No 737-800 é 124,6 m² | M | S16, S23 |
| Alongamento | 10,16 (35,92²/127); 9,0 com a envergadura sem winglet | M | derivado |
| CMA | **3,96 m** (155,81 in) | A | S3 |
| **LEMAC** (estação) | **x ≈ −17,66 m ± 0,10** a partir do nariz. Derivado da escala %CMA do gráfico 7.4.2 do S1: 0 % CMA = 86,97 % do peso no trem principal, 40 % = 97,17 %, com o nariz a 4,09 m e entre-eixos de 15,60 m. A mesma escala dá CMA = 3,98 m, o que confirma o método. | M | S1 (derivado) |
| Enflechamento c/4 | 25° | M | S16 |
| Diedro | 6° | M | S16 |
| Incidência / torção | Não publicadas. Estimativa: ~+1° na raiz e washout total de ~3–4°. O S16 usa um setting de 3°, mas não está claro em relação a qual referência. | B | S16 |
| Estabilizador horizontal | envergadura 14,35 m, área de referência **32,78 m²**, enflechamento c/4 ~30°, profundor 6,55 m² | A (envergadura) / M | S1, S16 |
| Deriva | área de referência **26,44 m²**, leme 5,22 m², altura ~7,2 m, enflechamento c/4 ~30–35° | M | S16 |
| Braço da EH (c/4 da CMA da asa → c/4 da CMA da EH) | ≈ 18,2 m (malha) | M | S25 |
| Ailerons | y 10,56–14,08 m, corda média ~0,45 m | M | S16, S25 |
| Motor (linha central) | **y = 4,82 m** do eixo; borda de ataque da nacele a 13,00 m do nariz | A | S1 |
| Nariz → trem do nariz | 4,09 m | A | S1 |
| Entre-eixos | **15,60 m** (trem principal a 19,69 m do nariz) | A | S1 |
| Bitola (centro dos pares) | **5,72 m**; largura externa dos pneus 7,00 m | A | S1 |
| Folgas ao solo (mín./máx.) | ventre 1,27/1,55; motor 0,43/0,56; ponta inferior do winglet 2,79/3,15; ponta superior 5,72/6,07; ponta do EH 4,78/5,36 m | A | S1 |

A malha bate com a APD em entre-eixos, bitola, ventre (1,55 m), folga do motor e altura da deriva. **Diverge no
winglet**: a malha fica ~0,45–0,6 m mais alta e ~0,33 m mais larga de cada lado. Pode ser diedro a mais ou
uma forma "em voo". Isso afeta pouco a aerodinâmica, porque o winglet não é modelado como superfície, mas
afeta o ponto de contato `wingtip` e o modo de flexão da asa.

### 3.2 Superfícies de controle e hipersustentadores

| Parâmetro | Valor real (737NG/MAX) | Conf. | Fonte |
|-----------|------------------------|-------|-------|
| Aileron | ~20° de deflexão máxima pelo piloto, alcançada com ~82° de volante; o piloto automático chega a ~4,5°. Divisão up/down não publicada: 20° up / 15° down é plausível. | M/B | S9 (AAIB 2/97) |
| Profundor | Não publicado. S16 usa ±22,5°; 22° up / 15–17° down é plausível. Fica rigged 4° para baixo com o estabilizador neutro (4 un.). | B | S14, S16 |
| Leme | ±26° (blowdown limita a deflexão em velocidade alta) | M/B | S9 |
| Rudder pressure reducer | Reduz a pressão do sistema A no PCU do leme (~3000 → ~1400 psi) em voo com flaps recolhidos. Na prática a deflexão máxima fica ∝ 1/q acima de ~170 kt (3000 psi) e ~120 kt (1400 psi). Estimativa. | B | S9 (rudder.htm, AD 97-05-10) |
| Yaw damper | Autoridade de **2° com flaps recolhidos e 3° com flaps estendidos** (NG) | M | S9 |
| Spoilers | 6 por asa. **#1 e #12 (mais externos) e #6 e #7 (mais internos, ao lado da fuselagem) são ground spoilers**; #2–5 e #8–11 são flight spoilers | M | S9 |
| Flight spoilers | Na detent FLIGHT: **19,5° / 24,5°** (pares #4,5,8,9 / #2,3,10,11). Na posição UP: 33° / 38°. Começam a subir com 5–8° de alavanca. | M | S9 |
| Ground spoilers | 52° / 60° | M | S9 |
| MAX | Spoilers fly-by-wire, com a mesma lógica geral. Landing Attitude Modifier (spoilers parciais com flaps 30/40). O comportamento exato não foi verificado. | B | S9 |
| Estabilizador | **0 un. = +4,2° LE up (nariz para baixo); 17 un. = −12,9° LE down (nariz para cima)**; ≈1°/unidade; neutro ≈4 un. | M | S14 |
| Faixa do trim elétrico | ~0,05–4 un. (limite nariz-baixo com flaps recolhidos) até ~14,5 un.; o volante manual cobre 0–17 | B | S14 |
| Taxa de trim | Main electric: **0,2 un./s com flaps recolhidos, 0,4 un./s com flaps estendidos**. Piloto automático: 0,09 / 0,27 un./s. MCAS: 0,27°/s até 2,5°, por ≤9,26 s. | M | S11, S15 |
| Detents de flap | 0, 1, 2, 5, 10, 15, 25, 30, 40. O número da detent ≈ deflexão do flap em graus. | M | S9 |
| Bordo de ataque | 4 Krueger (2 por asa, internos aos motores): **totalmente estendidos com qualquer flap ≠ UP**. 8 slats (4 por asa): **EXTEND com flaps 1–5, FULL EXTEND com flaps 10–40**. | M | S9 |
| Autoslat | Com flaps 1–5 os slats vão para FULL EXTEND perto do estol | M | S9 |
| Flap load relief | 40→30 a 163 kt; 30→25 a 176 kt | M | S9 |
| Tempo de flap | UP→1 ≈ 7–10 s (limite do AMM 11–14 s); 0→40 ≈ 35–40 s; flaps alternados até 15 ≈ 2 min | B | S19, S20, S8 |
| Tempo de LE e trem | Slats/Krueger ~2–4 s; trem ~7–10 s. Estimativa; o JSBSim usa 5 s. | B | S18 |

### 3.3 Pesos, combustível e CG

| Parâmetro | Valor | Conf. | Fonte |
|-----------|-------|-------|-------|
| MTW | 82 871 kg (182 700 lb). Opções mais leves: 72 529 e 81 782. | A | S1, S3 |
| MTOW | **82 644 kg** (182 200 lb). Opções: 72 302 e 81 555. | A | S1, S3 |
| MLW | 69 308 kg (opções: 68 174) | A | S1, S3 |
| MZFW | 65 952 kg (opções: 64 818) | A | S1, S3 |
| OEW | ~45 070 kg (S23). A Aircraft Commerce usa 44 679 kg (98 500 lb) para 160 assentos. | M | S17, S23 |
| Combustível utilizável | **25 817 L** = 20 730 kg a 0,803 kg/L | A | S1, S3 |
| Tanques | **asas: 4 819 L cada (≈3 870 kg)**; **central: 16 179 L (≈12 990 kg)** | A | S3 |
| Envelope de CG (digitalizado do gráfico 7.4.2 do S1; aproximado) | **Dianteiro:** ~6 % CMA até ~62 t; ~9 % a 71 t; ~11 % a 76 t; ~12,5 % a 80,5 t; ~15 % a 82,5 t. **Traseiro:** ~28 % a 46 t; ~30,5 % a 53 t; ~34 % a 62 t; ~35–36 % entre 66 e 71 t; ~32 % a 76 t; ~29–31 % a 79–82 t. A tabela de cargas dá 93,3 % no trem principal no CG mais traseiro com MTW (≈25 % CMA). | M | S1 |
| Carga estática do trem do nariz | 7 209 kg no CG mais dianteiro com MTW (8,7 %) | A | S1 |

### 3.4 Momentos de inércia (estimativas)

Não há dados oficiais. Comparação entre métodos, todos em kg·m² e para o avião **vazio**: o `MassModel`
soma combustível e carga paga como massas pontuais.

| Método | Ixx | Iyy | Izz | Ixz | Observação |
|--------|-----|-----|-----|-----|-----------|
| Atual (`emptyInertia`) | 0,91e6 | 2,54e6 | 3,39e6 | 5,0e4 | Equivale a Roskam com R̄x=0,25, R̄y=0,38, R̄z≈0,46 |
| Roskam Part V, 45,07 t, b=35,92, L=39,52 (R̄x 0,246; R̄y 0,38; R̄z 0,443) | 0,88e6 | 2,54e6 | 3,15e6 | — | S22 |
| Soma de componentes (asa ~7 t, motores e pilones 2×4,2 t a y=4,82, fuselagem e sistemas ~29,7 t) | ~0,6e6 | ~3,0e6 | ~3,5e6 | — | B |
| JSBSim 737 (737-300, 37,6 t): 0,762e6 / 2,00e6 / 2,57e6 / 1,08e4, escalado por massa×dimensão² | ~1,3e6 | ~3,3e6 | ~4,3e6 | — | S18 |
| Wolfram 737-800 "dry" de 58,1 t (1,87e6 / 3,39e6 / 5,10e6 / 1,49e5), escalado para 45 t | ~1,45e6 | ~2,63e6 | ~3,96e6 | ~1,2e5 | S16 |
| **Recomendado (vazio)** | **1,0e6** | **2,8e6** | **3,7e6** | **1,0e5** | Confiança B (±30 %) |

Em todos os métodos Izz ≈ Ixx + Iyy − pequeno e Ixz > 0 (eixo principal inclinado com o nariz para baixo, Z
para baixo). Com tanques de asa cheios (2×3,87 t a y≈5,5) o Ixx sobe cerca de 0,23e6.

### 3.5 Motor CFM LEAP-1B

| Parâmetro | Valor | Conf. | Fonte |
|-----------|-------|-------|-------|
| Empuxo de decolagem | 1B21 111,3 kN; 1B23 115,2; **1B25 119,2**; **1B27 124,7**; **1B28/28B1/28B2/28B3/BBJ1 130,4 kN** | A | S4 |
| Máximo contínuo | 1B25 115,5; 1B27 121,3; 1B28 127,6 kN | A | S4 |
| Motores elegíveis para o 737-8 | 1B25, 1B27, 1B28, 1B28B1, 1B28BBJ1 | A | S3 |
| Razão de bypass | 8,24 (1B28, EEDB 2024); "9:1" é o valor de marketing | A | S5, S12 |
| OPR | 42,0 (1B28) | A | S5 |
| Diâmetro do fan | 69,4 in (1,76 m), 18 pás de compósito | M | S12, S17 |
| Massa seca | ≤2 780 kg | A | S4 |
| **N1 100 %** | **4 397 rpm** (limite 4 586 = 104,3 %) | A | S4 |
| **N2 100 %** | **17 167 rpm** (limite 19 828–20 171 = 117,5 % indicado) | A | S4 |
| EGT máx. | Decolagem 1 038 °C indicado (1 060 °C real após o SB 72-0169); contínuo 1 013 °C indicado; partida 753 °C | A | S4 |
| Fuel flow ICAO (1B28, por motor) | T/O 100 %: 1,070 kg/s; C/O 85 %: 0,870; APP 30 %: 0,290; **idle 7 %: 0,100 kg/s (361 kg/h)** | A | S5 |
| **TSFC SL estático** (derivado do S5) | T/O 0,290; 85 %: 0,277; 30 %: 0,262; 7 %: 0,387 lb/lbf/h | A | S5 |
| TSFC de cruzeiro | ~0,53–0,55 lb/lbf/h (≈15 % melhor que o CFM56-7B, ~0,63) | B | S12 |
| Fuel flow real em ground idle | ~250–320 kg/h por motor. O valor ICAO "7 %" fica acima do idle real. | B | — |
| N1 em idle | Ground idle ~19–22 % (N2 ~58–62 %). Approach/flight idle é mais alto e agendado pelo FADEC (flaps, anti-ice). | B | — |
| Aceleração | **Flight idle → 95 % do empuxo de decolagem em ≤5 s** (14 CFR 33.73(b)); empuxo de arremetida disponível ≤8 s após mover as manetes (25.119); ground idle → decolagem ~7–9 s (típico) | A/B | S21 |
| Reverso | Cascata de luva transladante; máx. reverso ~75–85 % N1 (B); recolher para idle reverso a 60 kt | B | S12 |
| Inércia do rotor de baixa (fan+booster+LPT) | ~80–120 kg·m² (estimativa por componentes) | B | — |

### 3.6 Trem de pouso

| Parâmetro | Valor | Conf. | Fonte |
|-----------|-------|-------|-------|
| Pneus | Nariz **27×7.75R15 12PR, 185 psi (1,28 MPa)**; principal **H44.5×16.5R21 30PR, 207 psi (1,43 MPa)** no 737-8 | A | S1, S3 |
| Raio livre dos pneus | Nariz 0,343 m; principal 0,565 m. Raio carregado do principal ≈0,50 m (B). | A/B | S1 |
| Velocidade máxima dos pneus | 225/235 mph | A | S3 |
| Curso do amortecedor | Principal ~0,36 m (14 in, dado do 737-200); nariz ~0,3 m (B). Nenhum valor do NG/MAX foi encontrado. | B | busca (airliners.net) |
| Esterçamento | Máx. efetivo **78°** (raio da ponta da asa 22,3 m); pedais ±7° | A/M | S1 |
| Cargas | Por perna principal no CG traseiro com MTW: 38 672 kg; frenagem instantânea μ=0,8: 30 938 kg | A | S1 |
| Tail strike (decolagem, amortecedores estendidos) | **11,0°** (737-800 & MAX 8) | A | S7, S10 |
| Tail strike (pouso, amortecedores comprimidos) | **~9,2°** (lido do gráfico do FCTM) | M | S7 |

Verificação geométrica com a malha: o ventre em (x=−31,0; z=1,81) e o pneu principal estendido (x=−19,745;
z=3,98) dão atan(2,17/11,26) = **10,9°**, e comprimido 0,36 m dá **9,1°**. Os dois batem com o FCTM. O ponto
atual (z=1,55) dá 12,2° e 10,4°.

### 3.7 Velocidades

| Parâmetro | Valor | Conf. | Fonte |
|-----------|-------|-------|-------|
| VMO / MMO | 340 kt / 0,82 | M | S13, flashcards |
| Altitude máxima | 41 000 ft | A | S3 |
| Altitude máx. com flaps | 20 000 ft | M | S9 |
| Placas de flap | 1: 250, 2: 250, 5: 250, 10: 210, 15: 200, 25: 190, 30: 175, 40: 162 kt | M | S9 (F30/F40 estruturais), flashcards |
| Trem | VLO extensão 270 kt/0,82, retração 235 kt; VLE 320 kt/0,82 | M | flashcards |
| Velocidades de manobra | UP = Vref40+70; F1 +50; F5 +30; F10 +30; F15 +20; F25 +10 | M | S7, avsim |
| Vref de projeto (FAA AAC) | **737-8: 141 kt na MLW 69 308 kg (D-III)**; 737-800: 142 kt a 66 361 kg | A | S6 |
| V2 típico (B38M) | 145 kt | B | S24 |
| Turbulência | 280 kt / 0,76 | M | S13 |
| Fator de carga | Flaps recolhidos +2,5/−1,0 g; flaps estendidos +2,0/0 g | M | S13 |

**Tabela de Vref, VSR e manobra para o MAX 8** (confiança **M/B**). Derivada de Vref40 = 141 kt na MLW, com
Vref ∝ √W. Usa Vref30 ≈ Vref40+5 e Vref15 ≈ Vref40+17 (diferenças típicas do NG). VSR = Vref/1,23 para
flaps 30/40. Para os demais flaps, VSR ≈ (velocidade de manobra)/1,3 (≥40° de inclinação até o shaker).
Velocidades em KIAS ≈ KEAS em baixa altitude.

| Peso (t) | Vref40 | Vref30 | Vref15 | VSR UP | VSR F1 | VSR F5 | VSR F15 | VSR F30 | VSR F40 | V manobra UP |
|---------:|------:|------:|------:|------:|------:|------:|------:|------:|------:|-----:|
| 45 | 114 | 119 | 131 | 131 | 118 | 106 | 104 | 96 | 92 | 184 |
| 50 | 120 | 125 | 137 | 138 | 125 | 112 | 109 | 101 | 97 | 190 |
| 55 | 126 | 131 | 143 | 145 | 131 | 117 | 115 | 106 | 102 | 196 |
| 60 | 131 | 136 | 148 | 151 | 137 | 122 | 120 | 110 | 107 | 201 |
| 65 | 137 | 142 | 154 | 157 | 142 | 127 | 125 | 115 | 111 | 207 |
| 69,3 | 141 | 146 | 158 | 162 | 147 | 132 | 129 | 119 | 115 | 211 |
| 75 | 147 | 152 | 164 | 169 | 153 | 137 | 134 | 123 | 119 | 217 |
| 82,6 | 154 | 159 | 171 | 177 | 160 | 144 | 141 | 130 | 125 | 224 |

CLmax trimado implícito (S=127 m²): **UP ≈1,25; F1 ≈1,53; F5 ≈1,91; F15 ≈2,0; F30 ≈2,34; F40 ≈2,51**.

**V1/VR/V2 típicos com flap 5, SL ISA, empuxo pleno** (confiança B; regra do 737-800 "V2 ≈ peso(t) − 20 + 100",
V1 ≈ V2 − 10…13, VR ≈ V1 + 2…4):

| TOW (t) | V1 | VR | V2 |
|--------:|---:|---:|---:|
| 60 | 129 | 132 | 140 |
| 65 | 134 | 137 | 145 |
| 70 | 139 | 143 | 150 |
| 75 | 145 | 149 | 155 |
| 80 | 150 | 154 | 160 |

### 3.8 Desempenho e atitudes

| Parâmetro | Valor | Conf. | Fonte |
|-----------|-------|-------|-------|
| Comprimento de pista de decolagem FAR (1B28B1, SL, ISA, seca) | ~1 800 m a 77,6 t (código ICAO 3C/4C); **~2 050 m na MTOW de 82,6 t**; ~1 450 m a 66,7 t | M (lido do gráfico) | S1 3.3.13 e 3.3.33 |
| Pista de pouso, flaps 40, SL, seca, MLW | ~1 520 m (molhada ~1 600 m) | M | S1 3.4.6 |
| Rotação | 2–3°/s até a atitude de liftoff, em 3–4 s; 15–16° a 35 ft (V2+15) | A | S7 |
| **Atitude de liftoff** (737-800/MAX 8) | F1 8,5°; **F5 8,0°**; F10 7,6°; F15 7,3°; F25 7,0°; folga mínima da cauda 13–29 in | A | S7, S10 |
| CL necessário no liftoff com F5 (V_LOF ≈ V2−5) | ≈1,5–1,6 | M | derivado |
| Arremetida | rotação para 15° | A | S7 |
| Atitude de aproximação (glide 3°, Vref+5) | **F30: 2,4°** (tailskid de 1 posição) ou 3,6° (2 posições); **F40: 1,4°** ou 2,7° | A | S7 |
| Atitude no toque (Vref, 45–67 t) | F30 ≈4,7°; F40 ≈4,3°; Vref−5 ≈6°; Vref−10 ≈7,5–8° | A | S7 |
| Flare | inicia a ~20 ft; dura 4–8 s; flare prolongado soma +2–3° de pitch | A | S7 |
| Subida 280/0,76 com max climb (737-800, CFM56-7B27) | SL: 60 t 4 300 ft/min a 11°; 70 t 3 600 a 10°. 10 000 ft: 60 t 3 600. FL200: 60 t 2 600 a 6°. FL300: 60 t 1 400 a 3,5°. | A (737-800) | S8 |
| Cruzeiro 0,76/280 (737-800), pitch e N1 | FL350: 60 t 2,5° e 86 %; 70 t 3,0° e 89 %; 80 t 3,5° e 94 %. FL300: 60 t 2,0° e 83 %. FL400: 60 t 3,5° e 92 %. | A (737-800) | S8 |
| Espera (Vref40+70), 5 000–10 000 ft | pitch 5,0°; 60 t: N1 59–63 % | A (737-800) | S8 |
| Final 3°, Vref+10, trem baixado | F15: 2,0°; F30: 1,0°; F40: −0,5° (60 t) | A (737-800) | S8 |
| Área terminal, 5 000 ft | F1 (Vref40+50) 5,5°; F5 (+30) 6,0°; F15 trem baixado (+20) 6,0° (60 t) | A (737-800) | S8 |
| Fuel flow de cruzeiro do MAX 8 | ~2 000–2 300 kg/h no total (FL350–370, 60–70 t) | B | S17 (≈−13 % vs 737-800), busca |
| L/D de cruzeiro | ~17–18 (B); CL de cruzeiro 0,48–0,56 (60–70 t, M0,76–0,78, FL350) | B | derivado |

### 3.9 Handling

| Parâmetro | Valor | Conf. | Fonte |
|-----------|-------|-------|-------|
| Taxa de rolagem máxima (volante todo) | Não publicada. Estimativa: ~15–25°/s em velocidades de terminal. A certificação exige, em ordem de grandeza, 30° em ≤7 s na aproximação. | B | — |
| Inclinação | Normal ≤30°; AFDS 10–30° selecionável; alerta "BANK ANGLE" a 35°; ≤15° até V2+15 | M | S7 |
| Dutch roll | Amortecido positivamente sem yaw damper (o YD é de conforto) | M | S9 |
| Mach trim | ativo a partir de M0,615 | M | S9, S14 |
| MCAS | Somente com flaps recolhidos, piloto automático desligado e AoA alto; 0,27°/s; ≤2,5°; uma ativação por evento (pós-2020) | A/M | S11 |

---

## 4. Comparação parâmetro a parâmetro

⚠ = irreal ou incorreto; ~ = aceitável com ressalva; ✓ = ok.

### 4.1 `flight_model.json`

| Parâmetro | Atual | Real | Recomendado | Conf. | Fonte | |
|-----------|-------|------|-------------|-------|-------|--|
| `reference.wingArea` | 127,0 | 127,0 (MAX) | 127,0 | M | S16, S23 | ✓ |
| `reference.span` | 35,92 | 35,92 | 35,92 | A | S1 | ✓ |
| `reference.chord` | 3,96 | 3,96 | 3,96 | A | S3 | ✓ |
| LEMAC (não existe no JSON) | — | x≈−17,66 | adicionar para exibir %CMA (opcional; o formato precisaria suportar) | M | S1 | ~ |
| `mass.emptyMass` | 45 070 | 44 700–45 100 | 45 070 | M | S17, S23 | ✓ |
| `mass.emptyCg` x | −18,45 (20 % CMA) | OEW típico ~15–25 % CMA | manter | B | — | ✓ |
| `mass.emptyInertia` | [0,91; 2,54; 3,39; 0,05]e6 | ver 3.4 | [1,0; 2,8; 3,7; 0,10]e6 | B | S16, S18, S22 | ~ |
| tanque `left`/`right` capacity | 3 900 | 3 870 (4 819 L) | 3 870 | A | S3 | ~ |
| tanque `center` capacity | 13 000 | 12 990 (16 179 L) | 12 990 | A | S3 | ✓ |
| carga cabine/porão | 12 000 / 2 500 | MZFW−OEW ≤ 20 880 | ok (CG 23 %) | — | — | ✓ |
| asa: área geométrica | 130,6 | ref. 127 | ok (strip theory) | — | — | ✓ |
| asa `aspectRatio` | 9,6 (comentário: geométrico 8,7) | 10,16 com winglets (9,0 sem) | 9,6–10,0. Com e=0,82 dá e·AR=7,9 e L/D máx. ~18 com CD0 0,019; manter e calibrar pelo FF de cruzeiro | M | derivado | ~ |
| asa: diedro | 1,5° / 6,3° | 6° | ok; o winglet da malha está ~0,5 m alto | M | S16, S1 | ~ |
| asa: incidência | +1 / +1 / 0 / −2 | n/d | **−0,5° em todas as seções**: o cruzeiro em FL350 tem α=2,23° contra ~2,8° real (pitch do QRH) | B | S8 | ⚠ |
| asa `airfoil.clMax` + dispositivos | estol limpo 151 kt (66,7 t) | VSR UP ≈159 kt (66,7 t) | manter ou reduzir ~5 %; validar | B | 3.7 | ~ |
| flaps `fowlerExtension` / `maxDeflection` | 0,28/0,25, escalado linear até 40° | Fowler quase completo já no F15, ~60 % no F5 | **escala do Fowler: `maxDeflection: 15`** (interino) ou tabela por detent (requer código) | B | S7 (atitudes) | ⚠ |
| slat `clMax` | 0,70 / Krueger 0,45 | CLmax F5 1,91 vs UP 1,25 (Δ≈0,66 com flap) | ok, validar | B | 3.7 | ~ |
| spoilers (geometria) | 6 painéis por asa | 6 por asa | ok; corrigir o mapeamento no script | M | S9 | ✓ |
| EH: área e envergadura | 31,2 exposta, 14,34 | 32,78 ref., 14,35 | ok | M | S16 | ✓ |
| EH `incidence` (0–8 m) | só por dispositivo | +4,2…−12,9° | ver script | M | S14 | ~ |
| deriva: área | 22,4 exposta | 26,44 ref. (inclui parte embutida e dorsal) | ok; considerar AR efetivo 3,0 | M | S16 | ~ |
| fuselagem L / D | 39,5 / 3,76 | 39,47 / 3,76 (altura 4,01) | ok | A | S1 | ✓ |
| `propulsion.turbofan.position` y | ±5,03 | ±4,82 (APD); malha 5,04–5,08 | 4,82 se a malha for corrigida; senão manter coerência com o visual | A | S1 | ~ |
| `ratedThrust` | 130 400 | 130 410 (1B28) | 130 400 | A | S4 | ✓ |
| gear nariz `contact` x | −4,05 | −4,09 | manter −4,05 (coerente com a malha; diferença dentro da tolerância de ±6 in da APD) | A | S1 | ✓ |
| gear principal `contact` x | −19,745 | −19,69 | manter (malha) | A | S1 | ✓ |
| gear principal `contact` y | ±2,82 | ±2,86 | **±2,86** | A | S1, S25 | ~ |
| `tyreRadius` nariz/principal | 0,34 / 0,57 | 0,343 / 0,565 (livre) | 0,343 / 0,565 | A | S1 | ✓ |
| `stroke` principal/nariz | 0,36 / 0,30 | ~0,36 (737-200) / n/d | manter | B | — | ✓ |
| compressão estática principal | 0,20 (66,7 t), 0,24 na MTOW | n/d (típico 60–85 % do curso) | manter | B | — | ✓ |
| `tillerAngle` / `pedalAngle` | 78 / 7 | 78 / 7 | ✓ | A | S1 | ✓ |
| `contact.points.tail` | (−31,0; 0; **1,55**) | ventre real z≈1,81 → 11,0°/9,1° | **(−31,0; 0; 1,81)** | A | S7, S25 | ⚠ |
| `wingtip_L/R` | (−25,2; ±17,9; 0,0) | APD: ponta inferior do winglet a 2,79–3,15 m AGL | manter (coerente com a malha) | — | S1 | ~ |
| `nacelle_L/R` z | 3,34 | folga 0,43–0,56 → z≈3,22–3,35 | ✓ | A | S1 | ✓ |

### 4.2 `scripts/FlightControls.cs`

| Constante | Atual | Real | Recomendado | Conf. | Fonte | |
|-----------|-------|------|-------------|-------|-------|--|
| `AileronUp/Down` | 20 / 15 | ~20 máx. | 20 / 15 | M/B | S9 | ✓ |
| `AileronRate` | 60°/s | n/d | 40–60 | B | — | ✓ |
| `ElevatorUp/Down` | 22 / 15 | ~22 / 15–17 (n/d) | 22 / 16 | B | S16 | ~ |
| `RudderTravel` | 26 | 26 | 26 | M | S9 | ✓ |
| `RudderFullAuthorityKt` / `RudderMinTravel` | 135 kt / 4° | blowdown ∝1/q; ~170 kt (3000 psi) e ~120 kt (1400 psi) | 170 kt com flaps estendidos; 120 kt com flaps recolhidos e em voo | B | S9 | ~ |
| `YawDamperAuthority` | 3 | 2 (flaps recolhidos) / 3 (flaps estendidos) | conforme os flaps | M | S9 | ⚠ |
| `FlightSpoilerMax` | 38 | 33 / 38 (UP no solo) | 38 (painéis externos) e 33 (internos) | M | S9 | ~ |
| `FlightDetentSpoiler` | **33** | **19,5 / 24,5** | **22** (média) ou por painel | M | S9 | ⚠ |
| `GroundSpoilerMax` | 60 | 52 / 60 | 52 (interno #6/#7), 60 (externo #1/#12) | M | S9 | ~ |
| painéis flight/ground | `i<4` → L1–L4 flight (L1 é o mais externo) | **L1 ground, L2–L5 flight, L6 ground** | trocar a condição | M | S9 | ⚠ |
| `RollSpoilerDeadband` | 0,1 | spoilers sobem após ~10° de volante | ok | M | S9 | ✓ |
| `FlapRate` | 2°/s constante | UP→1 ~8 s; 0→40 ~35–40 s | tempo por segmento (ver 6) | B | S19, S20 | ⚠ |
| `SlatRate` / Krueger | 25 %/s / 50 %/s | ~2–4 s | ok | B | — | ✓ |
| slats por detent | 1–5 = 50 %, ≥10 = 100 % | idem; autoslat em 1–5 | ok, adicionar autoslat | M | S9 | ~ |
| Krueger | 100 % se flap ≠ 0 | idem | ✓ | M | S9 | ✓ |
| `StabRate` | **0,5°/s** | 0,2 (flaps recolhidos) / 0,4 (flaps estendidos) un./s; piloto automático 0,09/0,27 | conforme os flaps | M | S15 | ⚠ |
| mapeamento do estab. | −(u−4,0)·0,8 → +3,2…−10,4° | 0 un. = +4,2°, 17 un. = −12,9° | **−(u−4,2)·1,006** | M | S14 | ⚠ |
| `FlapDetents` | 0,1,2,5,10,15,25,30,40 | idem | ✓ | M | S9 | ✓ |
| flap load relief, MCAS | ausentes | 40→30 a 163 kt; 30→25 a 176 kt | adicionar (opcional) | M | S9, S11 | ~ |

### 4.3 `scripts/LandingGear.cs` e `WingFlexPlaceholder.cs`

| Constante | Atual | Real | Recomendado | Conf. | |
|-----------|-------|------|-------------|-------|--|
| `TransitTime` | 7 s | ~7–10 s | 7–8 s | B | ✓ |
| `MainRetractAngle` | 90° (para dentro) | ~90° | ✓ | M | ✓ |
| `NoseRetractAngle` | 105° (para frente) | ~100–110° | ✓ | B | ✓ |
| `SemiSpan` (flex) | 15 m | 16,9 − 1,95 = 14,95 m | ✓ | — | ✓ |
| `ModeHz` | 1,6 Hz | 1º modo de flexão de narrow-body: ~1,5–3 Hz (genérico) | manter | B | ~ |
| `TipPerG` | 0,6 m/g | n/d (~0,5–1 m/g é plausível) | manter | B | ~ |

### 4.4 `TurbofanComponent` (defaults) contra o LEAP-1B

| Parâmetro | Default | Real | Recomendado (no JSON do motor) | Conf. | |
|-----------|---------|------|--------------------------------|-------|--|
| `N1Rpm100` | **3 894** (LEAP-1A) | **4 397** | 4 397 | A | ⚠ |
| `MaxN1` | 101 | redline 104,3; N1 de decolagem 97–101 | 101 | M | ✓ |
| `IdleN1` | 22 | ~19–22 (ground idle) | 21 | B | ✓ |
| `IdleN1PerTenKm` | +8 | FADEC (approach idle mais alto) | manter e adicionar approach idle (código) | B | ~ |
| N2 = 51 + 0,47·N1 | 61 % no idle, 98 % no máximo | ~60 % / ~95–100 % de 17 167 rpm | ✓ | B | ✓ |
| `SpoolTauIdle` / `High` | 2,8 / 0,9 s → ground idle a 95 % em **5,3 s** | ground idle a decolagem ~7–9 s; flight idle a 95 % ≤5 s | 3,6 / 0,9 (≈7 s a partir do ground idle) | B/A | ⚠ |
| empuxo em idle | ~3 % (3,85 kN) | ~3–5 % | ✓ | B | ✓ |
| `DensityExponent`, `MachLinear`, `MachQuadratic` | 1,0 / 0,75 / 0,55 → T/T0 = 0,232 em FL350 M0,78 | ~0,20 (ciclo de alto BPR) | 1,16 / 1,08 / 1,06 (ajuste de Mattingly, erro RMS 3 %) | B | ⚠ |
| `TsfcBase` / `TsfcMach` | 0,35 / 0,29 → SL 0,35; cruzeiro 0,50 | SL 0,29; cruzeiro 0,53–0,55 | **0,29 / 0,42** (SL 0,29; FL350 M0,78 0,54) | A/B | ⚠ |
| `IdleFuelFlow` | 320 kg/h | ICAO 7 % = 361; ground idle real ~250–320 | 300 | B | ✓ |
| `ReverserEfficiency` / `MaxN1` | 0,40 / 82 | n/d (reverso líquido ~25–35 % do empuxo direto) | manter | B | ~ |
| `SpoolInertia` | 30 kg·m² | ~80–120 | 100 | B | ~ |
| EGT = OAT + 300 + 5,2·N1 | SL ISA a 100 %: 835 °C | redline 1 038 indicado; decolagem típica 850–950 °C | ok (adicionar margem por desgaste se quiser) | B | ✓ |

---

## 5. Snippets JSON propostos para `flight_model.json`

> Somente propostas: **o arquivo não foi editado.** Aplicar junto com a correção de sustentação dos flaps
> (5.3). Senão o teste `TakeoffFlaps5` passa a acusar tail strike (5.5). Depois de cada bloco, rodar
> `B737FlightTests` e `B737GroundTests` e comparar com as metas da seção 7.

### 5.1 Massa e inércia

```jsonc
"mass": {
  "emptyMass": 45070,                      // OEW típico 737-8 (S23; S17 usa 44 679)
  "emptyCg": [-18.45, 0, 0.6],             // 20 % CMA com LEMAC x=-17.66, CMA 3.96 (S1, derivado)
  // Inércia vazia: média ponderada Roskam / JSBSim escalado / Wolfram escalado (seção 3.4), ±30 %
  "emptyInertia": [1.0e6, 2.8e6, 3.7e6, 1.0e5],
  "payload": [
    { "name": "cabin", "mass": 12000, "position": [-18.8, 0, 0.2] },
    { "name": "cargo", "mass": 2500,  "position": [-17.0, 0, 1.2] }
  ],
  "tanks": [
    // EASA TCDS IM.A.120: central 16 179 L, asas 4 819 L cada; 0,803 kg/L (6,7 lb/USG)
    { "name": "center", "capacity": 12990, "initial": 0,    "position": [-17.6, 0, 1.6],    "priority": 0 },
    { "name": "left",   "capacity": 3870,  "initial": 3600, "position": [-19.5, -5.5, 1.0], "priority": 1 },
    { "name": "right",  "capacity": 3870,  "initial": 3600, "position": [-19.5, 5.5, 1.0],  "priority": 1 }
  ]
}
```

### 5.2 Asa: incidência

```jsonc
// Cruzeiro FL350/M0,78/66,6 t: modelo α=2,23°, real ~2,8° (QRH 737-800: 2,5° a 60 t, 3,0° a 70 t).
// Reduzir a calagem em 0,5° leva o pitch de cruzeiro para o real. Validar também a aproximação F30 (2,4°).
"sections": [
  { "le": [-13.6, 0.0, 1.50],    "chord": 7.60, "incidence": 0.5 },
  { "le": [-14.34, 1.95, 1.45],  "chord": 6.91, "incidence": 0.5 },
  { "le": [-17.46, 5.60, 1.05],  "chord": 3.95, "incidence": -0.5 },
  { "le": [-23.60, 16.9, -0.20], "chord": 1.60, "incidence": -2.5 }
]
```

### 5.3 Asa: flaps (Fowler) — a correção mais importante

No código atual a extensão Fowler é `fowlerExtension × clamp(δ/maxDeflection)`. No 737 os flaps 1–5 são
quase só translação para trás. Proposta **interina, sem mexer no código**: fazer o Fowler chegar ao máximo
no F15.

```jsonc
// Com maxDeflection=15: F1 ≈7 %, F5 ≈33 %, F10 ≈67 %, F15+ = 100 % do Fowler.
// Meta: liftoff com F5 a ~8° de pitch e V_LOF ≈ VR+5 kt (CL_ref ≈1,5) — FCTM.
{ "kind": "flap", "from": 1.86, "to": 5.03,  "var": "surfaces.flap.{side}.deg", "chordFraction": 0.30, "fowlerExtension": 0.28, "maxDeflection": 15 },
{ "kind": "flap", "from": 5.03, "to": 10.42, "var": "surfaces.flap.{side}.deg", "chordFraction": 0.30, "fowlerExtension": 0.25, "maxDeflection": 15 }
```

Proposta **definitiva** (precisa de suporte em `DeviceDefinition`/`AeroSurfaceComponent`): uma tabela
Fowler(δ) por detent. Os valores são estimativas a ajustar pelas atitudes do FCTM:

```jsonc
{ "kind": "flap", "from": 1.86, "to": 5.03, "var": "surfaces.flap.{side}.deg", "chordFraction": 0.30,
  "fowlerExtension": 0.28,
  // fração do Fowler máximo em função da deflexão (graus) — NOVO CAMPO, requer código
  "fowlerSchedule": [[0, 0.0], [1, 0.35], [2, 0.45], [5, 0.65], [10, 0.80], [15, 0.90], [25, 1.0], [40, 1.0]] }
```

### 5.4 Motores (todos os parâmetros explícitos no pacote)

```jsonc
{ "type": "propulsion.turbofan", "name": "engine1", "index": 1,
  "position": [-17.8, -5.03, 2.3],          // APD: y=4,82; manter 5,03 enquanto a malha estiver em ~5,05
  "direction": [1, 0, 0],
  "ratedThrust": 130400,                    // LEAP-1B28/28B1: 13 041 daN (EASA E.115)
  "n1Rpm100": 4397,                         // EASA E.115 (o default 3894 é do LEAP-1A)
  "idleN1": 21, "maxN1": 101,
  "spoolTauIdle": 3.6, "spoolTauHigh": 0.9, // ground idle → 95 % ≈7 s; 14 CFR 33.73: flight idle → 95 % ≤5 s
  "densityExponent": 1.16, "machLinear": 1.08, "machQuadratic": 1.06, // T/T0 ≈0,206 em FL350 M0,78
  "tsfcBase": 0.29, "tsfcMach": 0.42,       // SL estático 0,29 (ICAO EEDB); FL350 M0,78 ≈0,54
  "idleFuelFlow": 300,
  "spoolInertia": 100,
  "throttleVar": "controls.throttle.1", "reverserVar": "controls.reverser.1" }
// engine2 idêntico com y = +5.03 e index 2
```

Efeito esperado: em FL350/M0,78/66,6 t o fuel flow total passa de ~2 020 para ~2 150–2 200 kg/h, dentro da
faixa real de 2 000–2 300. O empuxo máximo de subida em FL350 cai ~11 %; verificar que FL410 a 60 t ainda é
atingível, como no QRH (60 t a FL400 com 92 % N1).

### 5.5 Trem e pontos de contato

```jsonc
{ "type": "gear.strut", "name": "main_L", "variables": "gear.main.L", "contact": [-19.745, -2.86, 3.98],
  /* demais campos inalterados */ "tyreRadius": 0.565 },
{ "type": "gear.strut", "name": "main_R", "variables": "gear.main.R", "contact": [-19.745, 2.86, 3.98],
  /* demais campos inalterados */ "tyreRadius": 0.565 },
{ "type": "gear.strut", "name": "nose", "variables": "gear.nose", "contact": [-4.05, 0, 3.91], // APD 4,09 ±0,15; manter a malha
  /* demais campos inalterados */ "tyreRadius": 0.343 },

// contact.points: ventre traseiro medido na malha (x=-31,0 → z=1,81).
// Tail strike resultante: 10,9° com amortecedores estendidos e 9,1° comprimidos (FCTM: 11,0° / ~9,2°).
{ "name": "tail", "position": [-31.0, 0, 1.81], "damageSpeed": 0.2, "crashSpeed": 6 }
```

---

## 6. Correções propostas para os scripts (C#, para referência)

```csharp
// FlightControls.cs — valores 737NG/MAX (S9, S14, S15)
private const double FlightDetentSpoiler = 22;      // 19,5° (pares internos) / 24,5° (externos) na FLIGHT DETENT
private const double YawDamperAuthorityUp = 2, YawDamperAuthorityDown = 3; // flaps recolhidos / estendidos
private const double StabRateFlapsUp = 0.2, StabRateFlapsDown = 0.4;     // un./s ≈ °/s (main electric)
private const double RudderFullAuthorityKtLow = 170, RudderFullAuthorityKtHigh = 120; // flaps estendidos / recolhidos em voo

// Estabilizador: 0 un. = +4,2° LE up, 17 un. = −12,9° (≈1,006°/un.)
Drive(_stab, -(Math.Clamp(_trim.Value, 0, 17) - 4.2) * (17.1 / 17.0), flapsUp ? StabRateFlapsUp : StabRateFlapsDown, dt);

// Spoilers: índice 0 = painel mais externo (#1/#12, ground), 1..4 = flight (#2-5/#8-11), 5 = interno (#6/#7, ground)
bool flight = i >= 1 && i <= 4;

// Flaps: tempo por segmento em vez de taxa angular constante (total ≈37 s; UP→1 ≈8 s)
private static readonly double[] FlapSegmentTime = [8, 3, 4, 4, 3, 5, 3, 7]; // 0→1, 1→2, 2→5, 5→10, 10→15, 15→25, 25→30, 30→40
```

Outras melhorias opcionais:

- **Autoslat:** slats a 100 % com flaps 1–5 perto do stick shaker.
- **Flap load relief:** 40→30 acima de 163 kt e 30→25 acima de 176 kt.
- **MCAS:** somente com flaps recolhidos, AoA alto e piloto automático desligado; 0,27°/s, ≤2,5°, uma ativação.
- **Approach idle** no `TurbofanComponent`, com flaps ≥15 ou trem baixado.

---

## 7. Metas de validação sugeridas (para `B737FlightTests`)

| Teste | Condição | Meta (fonte) | Modelo hoje |
|-------|----------|--------------|-------------|
| Liftoff com F5 | 66,7 t, SL ISA, rotação de 2–3°/s a partir de VR≈145 | pitch de liftoff **8,0° ±1**, V_LOF ≈150–153 kt, sem tail strike com `tail` z=1,81 (S7) | 11,8° a 162 kt ⚠ |
| Cruzeiro | FL350 M0,78, 66,6 t | pitch/α ≈2,7–2,9°; FF total 2 000–2 300 kg/h (S8, S17) | 2,23°, 2 023 kg/h |
| Aproximação F30 | 60 t, Vref30+5, 3° | pitch **2,4°** (S7) | não testado |
| Aproximação F40 | 60 t, Vref40+5 | pitch **1,4°** (S7) | não testado |
| Final 3° | Vref+10, trem baixado, 60 t | F15 2,0°; F30 1,0°; F40 −0,5° (S8) | não testado |
| Área terminal | 5 000 ft, 60 t | F1 (Vref40+50) 5,5°; F5 (+30) 6,0° (S8) | não testado |
| Espera | Vref40+70, 5–10 kft, 60 t | pitch 5,0° (S8) | não testado |
| Subida | 280 kt, SL, 60 t, max climb | ~4 300 ft/min, pitch 11° (S8, 737-800) | não testado |
| Estol | 1 g, 66,7 t | UP ~157–160 kt; F30 ~117 kt; F40 ~113 kt (3.7) | 151 / 120 |
| Tail strike geométrico | parado no solo | estendido 11,0°, comprimido ~9,2° (S7) | 12,2° / 10,4° ⚠ |
| Comprimento de pista FAR | 82,6 t, SL ISA | ~2 050 m (S1) | não testado |
| Spool | ground idle → TOGA | 95 % do empuxo em ~7 s; a partir de flight idle ≤5 s (S21) | 5,3 s |

---

## 8. Comparação com o JSBSim (`references/jsbsim`)

O `aircraft/737/737.xml` é um modelo Aeromatic de **737-300**, de 2006, e o `engine/CFM56.xml` é um turbofan
genérico. Servem como verificação de ordem de grandeza, não como referência do MAX.

| Item | JSBSim | Real 737-300 (JSBSim) / MAX 8 | WingSim | Observação |
|------|--------|-------------------------------|---------|------------|
| Asa: área e envergadura | 108,8 m², 28,86 m | 737-300: 105,4 m², 28,88 m / MAX: 127, 35,92 | 127, 35,92 | O JSBSim é 737-300; o WingSim está certo para o MAX |
| CMA | 3,75 m | 737-300: 3,42 m / MAX 3,96 | 3,96 | — |
| EH / EV | 32,3 m² (braço 14,6 m) / 27,6 m² (13,6 m) | 737-800/MAX: 32,78 / 26,44 | 31,2 exp. / 22,4 exp. (braço ~18,2) | O braço maior do -800/MAX é coerente com a fuselagem esticada |
| Massa vazia | 37,6 t | 737-300 OEW ~32,7 t / MAX 45 t | 45 070 | — |
| Inércia (kg·m²) | 7,62e5 / 2,00e6 / 2,57e6; Ixz 1,08e4 | — | 0,91e6 / 2,54e6 / 3,39e6 | Escalado para o MAX: ~1,3e6 / 3,3e6 / 4,3e6. Apoia subir Ixx e Izz. |
| Trem | entre-eixos 12,45 m, bitola 5,08 m, mola linear 1,31/1,75 MN/m | 737-300: 12,45 / 5,23; MAX 15,60 / 5,72 | polítropo, 15,7 / 5,64 | O WingSim é mais físico |
| Esterçamento | 35° | 78° | 78° | O JSBSim é irreal para táxi |
| Tanques | asas 4,63 t cada; central 6,8 t | 737-300 / MAX: 3,87 + 12,99 | ✓ | — |
| Superfícies | profundor ±17,2°, aileron ±20°, leme ±20° | NG: aileron ~20°, leme 26° | 22/15, 20/15, 26 | O WingSim está mais próximo |
| Flaps | 0→cheio em 22 s, sem distinção de slats | 0→40 ~35–40 s | 20 s | Os dois são rápidos; o JSBSim pelo menos usa tempo por segmento |
| Trem (tempo) | 5 s | ~7–10 s | 7 s | — |
| Aero (coef.) | CD0 0,021; K 0,043; CLα 4,35/rad; CLmax limpo 1,2 a 13°; ΔCL flaps cheios 0,9; CD de flaps 0,059; CD de trem 0,015; Cmα −0,6; Clp −0,4; Clβ −0,09 | CLmax UP ~1,25, F40 ~2,5 | strip theory | Os valores do JSBSim dão L/D máx. ≈16,8 e CLmax com flaps cheios ≈2,1 (baixo para o NG/MAX) |
| Motor: empuxo | 20 000 lbf (89 kN), BPR 5,9 | MAX: 29 317 lbf, BPR 8,2 | 130,4 kN | — |
| Motor: N1 idle | 30 % | ~20 % | 22 % | O idle do JSBSim é alto |
| Motor: TSFC | 0,657 constante | SL 0,29; cruzeiro 0,53–0,55 | 0,35 + 0,29·M | O TSFC do JSBSim é do CFM56-3 em cruzeiro, sem variação |
| Motor: lapso | MilThrust(M0,8, 30 kft) = 0,417; 40 kft = 0,275; o empuxo **sobe com o Mach** acima de M0,4 | Alto BPR: ~0,20 a FL350 M0,78 | 0,232 | A tabela Aeromatic é otimista para turbofan de alto BPR. O WingSim está mais perto, mas ainda alto. |
| Motor: empuxo em idle | 4,4 % a SL estático | ~3–5 % | ~3 % | ✓ |

Conclusão sobre o JSBSim: serve para conferir ordens de grandeza (inércias, tempos de atuação, estrutura
de tabelas de idle e lapso), mas **não deve calibrar o MAX 8**. Massas, geometria, motor, CLmax e
esterçamento dele são de um 737 Classic genérico.

---

## 9. Lacunas e incertezas

- **Não encontrados em fonte pública:** curso dos amortecedores do NG/MAX, compressão estática, divisão
  up/down de profundor e aileron, taxa de rolagem certificada, dados de dutch roll do MAX e tabela oficial
  de Vref do MAX. A tabela de Vref foi derivada de um único ponto oficial (141 kt na MLW, S6).
- O **envelope de CG** foi digitalizado de um gráfico de cargas de pavimento (S1), com erro de cerca de
  ±1 % CMA. A posição exata do LEMAC (±0,1 m) também depende dessa digitalização.
- **Malha 3D:** o winglet fica ~0,5 m mais alto e 0,33 m mais largo por lado que a APD, e o motor ~0,22 m
  mais externo. Vale corrigir na pipeline do Blender antes de afinar o diedro aerodinâmico.
- **Números do QRH e do FCTM** são do 737-800 com CFM56-7B27. Para o MAX, atitudes e velocidades devem
  diferir pouco (±0,5°, ±3 kt). Os valores de N1 **não** se aplicam ao LEAP-1B.
- O TSFC de cruzeiro do LEAP-1B (0,53–0,55) é uma estimativa; o EEDB só cobre o nível do mar.
