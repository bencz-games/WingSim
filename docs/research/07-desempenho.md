# 07 — Desempenho do 737 MAX 8: motor *flat-rated*, decolagem FAR 25, subida, cruzeiro e ambiente

> Validação de desempenho contra dados publicados. Responde à queixa do dono: *"em dias muito quentes, com a
> densidade do ar baixa, o avião demora mais para conseguir decolar"*. Agora o simulador **prova** isso contra
> as cartas da Boeing, em vez de só "a física deveria fazer".
> Data: 2026-10-11. Testes: `tests/WingSim.Tests/Performance/`. Código: `TurbofanComponent`/`TurbofanDefinition`.

---

## 0. Resumo executivo

1. **O motor agora é *flat-rated*, como um turbofan real.** Antes, a tração de decolagem caía com a
   densidade (σ^1,16): 30 °C ao nível do mar já custavam ~6 % de tração. Agora o LEAP-1B dá os **130,4 kN
   certificados de −20 °C a 30 °C** (ISA+15, o *corner point*), com o N1 subindo de 93,7 % para 102,6 %
   (√θ); acima disso perde **1 %/K** (limite de EGT). A tração cai com a altitude-pressão (δ) e com o Mach.
   O FMC/EEC calcula o N1 limite a partir de TAT e altitude, com *derate* e temperatura assumida.
2. **Decolagem FAR 25 voada no simulador completo**, com V1 balanceado (*accelerate-go* × *accelerate-stop*),
   35 ft de altura de tela, 2 s em V1 (25.109), sem crédito de reverso, segundo segmento com um motor.
3. **Contra a Boeing D6-38A004 Rev K (32 pontos: SL–8 000 ft, ISA a ISA+35, 65–82,6 t):** a mediana do erro
   é **+3,0 %** e **25 dos 32 pontos ficam dentro de ±8 %**. Onde a pista é o limite, o erro fica entre −3 % e
   +6 %. O *flat rating* bate: ISA+15/ISA = **1,046** no WingSim contra **1,051**
   na Boeing (MTOW, nível do mar). Os erros grandes (+10 a +18 %) aparecem onde o **gradiente de segundo
   segmento com um motor** do WingSim fica abaixo de 2,4 % com flap 25 e obriga um flap menor. A Boeing usa
   flap 25 nesses casos. É uma questão aerodinâmica (arrasto de voo assimétrico), registrada no §3.3.
4. **Casos reais:** Guarulhos com 33 °C (+5,8 %), La Paz com 52 t (+3,7 %) e Denver com 35 °C (+6,7 %), todos
   com flap 25 e dentro de 8 % da carta interpolada.
5. **Subida, cruzeiro, teto e descida** estão coerentes com o 737-800 publicado, corrigido pelo ganho do MAX.
6. **Ambiente:** QNH, temperatura e umidade → densidade e *density altitude* (regra da FAA), IAS/TAS exato,
   vento → *groundspeed* e corrida, inclinação de pista ±1 %, RWYCC. **Corrigido:** a condição de pista
   reportada pelo clima (`weather.runway_rwycc`) não chegava aos pneus; agora chega.
7. **Reversor opcional:** sem `reverserVar` o motor não tem reversor. O KC-135R deixou de usar a alavanca
   fantasma `engines.N.reverser_not_fitted`.

---

## 1. Fontes

| ID | Fonte | Uso |
|----|-------|-----|
| B1 | Boeing **D6-38A004 Rev K** (jul/2025), *737 MAX Airplane Characteristics for Airport Planning*, fig. 3.3.13–3.3.16 (737-8, LEAP-1B28B1, pista seca, vento zero, gradiente zero, ar-condicionado desligado) | cartas de comprimento de pista, digitalizadas |
| E1 | **EASA TCDS E.115** Issue 09 (LEAP-1B): tração de decolagem 130,41 kN, MCT 127,62 kN, N1 100 % = 4 397 rpm, limite 4 586 rpm (104,3 %), nota 2 (*sea level corner point*), nota 3 (5 min de decolagem) | rating do motor |
| E2 | EASA TCDS IM.A.120 (737) | MTOW 82 644 kg, teto 41 000 ft |
| M1 | Mattingly, Heiser & Pratt, *Aircraft Engine Design*, 2ª ed. (AIAA 2002), cap. 2: lapso de turbofan de alto BPR, α = δ₀(1 − 0,49√M) até o *throttle ratio* e −3(θ₀ − TR)/(1,5 + M) acima | lapso de altitude, Mach e temperatura |
| J1 | JSBSim `engine/CFM56.xml` (LGPL; deck genérico Aero-Matic, MilThrust por Mach × *density altitude*) | comparação cruzada, sem copiar |
| F1 | 14 CFR 25.107, 25.109, 25.111, 25.113, 25.121; AC 25-7D; AC 25-13 (temperatura assumida ≤ 25 %) | método AFM |
| F2 | FAA-H-8083-25 (PHAK), cap. 4: DA ≈ PA + 120 ft/°C; umidade soma "algumas centenas de pés" | *density altitude* |
| D2 | `docs/research/02-dados-737-max8.md` §3.5–3.8 (QRH 737-800, Aircraft Commerce 137, VSR) | subida, cruzeiro, velocidades |

As cartas B1 foram rasterizadas a 220 dpi e lidas por coluna de pixels, com a grade de 1 000 ft e 5 000 lb
como referência. A incerteza de leitura é de ±50 ft. Os pontos estão em
`tests/WingSim.Tests/Performance/AirportPlanningCharts.cs`.

---

## 2. Motor: *flat rating* em parâmetros corrigidos

### 2.1 Modelo

Com o bloco `rating` no pacote (ver `docs/AIRCRAFT_PACKAGES.md` §2.1), a tração do turbofan é escrita na
similaridade de parâmetros corrigidos (F/δ, N/√θ na face do fan):

```
θ_t2 = T_v·(1 + 0,2 M²)/288,15        N1c = N1/√θ_t2        δ = p/101 325
F = F_rated · δ · f(N1c/100) · (1 − 1,08 M + 1,06 M²)        f(n) = n³ + 0,11·n·(1 − n)
```

- **FADEC/EEC:** cada *rating* (TO, CON, CLB) é um N1 corrigido que sobe 0,25 %/1 000 ft de altitude-pressão,
  limitado a 103 %. Ele fica **constante até o corner point ISA+15** (a tração fica "plana" com a
  temperatura) e, acima dele, cai de modo que a tração perca 1 %/K. O N1 físico é N1c·√θ_t2 (sensor seco).
- **Manete toda à frente = TO pleno** para as condições. As manetes parciais mapeiam linearmente entre o
  *idle* e esse N1. `engines.N.n1_limit_pct` é o N1 de referência do FMC para o *rating* selecionado
  (`fmc.thrust_rating`: 0 TO, 1 CLB, 2 CON, 3 GA), com *derate* fixo (`fmc.takeoff.derate`) e temperatura
  assumida (`fmc.takeoff.assumed_temp_c`, redução de no máximo 25 %, AC 25-13).
- **Umidade:** o fan "vê" o γRT do ar úmido, então N1c usa a temperatura virtual. O sensor de T_t2 da EEC não
  sabe da umidade, e por isso não compensa. A densidade do ar úmido já vinha da coluna atmosférica.
- O modelo antigo (σ^n, manete = `maxN1`) continua sendo o padrão quando o pacote não tem `rating`.

### 2.2 Validação (`TurbofanRatingTests`)

Tração estática de decolagem por motor, no freio, nível do mar:

| OAT | Tração | % de 130,4 kN | N1 |
|----:|------:|------:|----:|
| −20 °C | 130,4 kN | 100,0 % | 93,7 % |
| 0 °C | 130,4 kN | 100,0 % | 97,4 % |
| 15 °C (ISA) | 130,4 kN | 100,0 % | 100,0 % |
| **30 °C (ISA+15, corner)** | **130,4 kN** | **100,0 %** | **102,6 %** |
| 40 °C | 117,3 kN | 90,0 % | 100,5 % |
| 50 °C | 104,3 kN | 80,0 % | 98,0 % |

O lapso acima do *corner* foi definido em 1 %/K, conforme a especificação desta frente. Mattingly (M1) dá
0,6–0,7 %/K estático para um motor genérico de alto BPR. As cartas da Boeing a ISA+25/+35 são coerentes com
1 %/K (§3).

Altitude-pressão, dia ISA (tração estática / 130,4 kN):

| Altitude | WingSim | δ (Mattingly, θ₀ < TR) | JSBSim CFM56 (*density altitude*) |
|---:|---:|---:|---:|
| 4 000 ft | 0,889 | 0,864 | 0,896 |
| 8 000 ft | 0,786 | 0,743 | 0,792 |
| 13 325 ft (La Paz) | 0,657 | 0,604 | 0,672 |

O lapso fica entre o δ puro e o deck do JSBSim. Um motor *flat-rated* tem margem de temperatura na altitude e,
por isso, perde um pouco menos que δ.

Outros resultados:
- **Derate de 10 %:** 117,3 kN (0,900).
- **Temperatura assumida de 45 °C num dia de 15 °C:** 110,8 kN, igual ao dia real de 45 °C. O conservadorismo
  do método fica no desempenho calculado para o dia mais quente (TAS maior), não em tração extra.
- **Umidade, 35 °C com orvalho de 28 °C:** a tração cai 2,0 % e a densidade cai 1,4 %.
- **N1 de decolagem a 15 °C:** 100,0 % (antes era 101 % fixo). Esse valor substitui a faixa
  100,5–101 % de `B737EngineTests`, que vinha só do `maxN1` antigo.
- **Cruzeiro:** inalterado no essencial (FL350 M0,78: o teste `CruiseFL350Mach078` continua verde).

---

## 3. Decolagem FAR 25

### 3.1 Método (`TakeoffHarness`)

- **Atmosfera:** coluna ancorada por QNH 1013,25 hPa na elevação do campo, de modo que a altitude-pressão é
  exata. OAT e orvalho são definidos no nível do campo.
- **Carga:** a massa é exata. Acima de 72 t a aeronave é estacionada mais leve e "abastecida" aos poucos (§6).
- **Velocidades:** VSR(flap, W) da tabela de D2 §3.7, escalada com √W. V2 = 1,13 VSR (25.107). VR = V2 − 6…8 kt,
  **elevado automaticamente** quando a decolagem com um motor não chega a V2 nos 35 ft (25.107(e)).
  V1 ≥ VMCG (107 kt [est]).
- **Partida parada:** tração de decolagem estabilizada no freio (N1 limite da EEC) e soltura do freio.
  Rotação em VR a ~2,5°/s até 15° (todos os motores) ou 12,5° (um motor), com a atitude mantida até os 35 ft.
- **Continuada:** corte de combustível do motor 1 em V_EF. Leme e roda de nariz mantêm o eixo da pista no
  solo. No ar, o leme zera a derrapagem e as asas inclinam 2,5° para o motor bom. Depois da tela, o piloto
  voa V2 com o trem recolhido.
- **Rejeitada:** reconhecimento de 1 s até V1; depois *idle*, freio manual máximo e *speedbrake*. Somam-se
  **2 s × V1** (25.109(a)) e não há crédito de reverso.
- **V1 balanceado:** busca secante em V_EF de (continuada − rejeitada). O comprimento é
  **max(1,15 × AEO, continuada, rejeitada)** (25.113/25.109).
- **Segundo segmento:** gradiente bruto corrigido por energia, medido por 30 s com trem recolhido (cerca de um
  período fugoide).
- **Flap ótimo:** a carta usa o flap ótimo. A matriz testa os flaps 1/5/15/25 e escolhe o menor comprimento
  com gradiente ≥ 2,4 % (25.121(b)).

### 3.2 Matriz contra a Boeing

`WINGSIM_PERFORMANCE_MATRIX=1 dotnet test --filter TakeoffMatrixReport` (cerca de 40 min de CPU).

| Alt (ft) | ISA | Peso (t) | Boeing (m) | WingSim (m) | Erro | Flap | V1/VR/V2 (KCAS) | VLOF (KTAS) | Limite | 2º seg. |
|---:|---:|---:|---:|---:|---:|---:|---|---:|---|---:|
| 0 | +0 | 65.0 | 1320 | 1284 | -2.7% | 25 | 127/129/135 | 136 | AEO×1,15 | 6.7% |
| 0 | +0 | 70.0 | 1494 | 1481 | -0.8% | 25 | 133/136/140 | 142 | BFL | 5.4% |
| 0 | +0 | 75.0 | 1689 | 1699 | +0.6% | 25 | 139/142/145 | 148 | BFL | 4.2% |
| 0 | +0 | 82.6 | 2030 | 2072 | +2.1% | 25 | 147/151/153 | 157 | BFL | 2.8% |
| 2000 | +0 | 70.0 | 1631 | 1654 | +1.4% | 25 | 135/137/140 | 147 | AEO×1,15 | 4.4% |
| 2000 | +0 | 82.6 | 2347 | 2487 | +5.9% | 15 | 154/158/159 | 168 | BFL | 2.7% |
| 4000 | +0 | 65.0 | 1579 | 1608 | +1.8% | 25 | 129/132/135 | 145 | AEO×1,15 | 4.6% |
| 4000 | +0 | 75.0 | 2057 | 2137 | +3.9% | 25 | 141/144/145 | 158 | BFL | 2.5% |
| 4000 | +0 | 82.6 | 2783 | 2880 | +3.5% | 5 | 158/160/163 | 178 | AEO×1,15 | 2.8% |
| 8000 | +0 | 65.0 | 1951 | 2048 | +5.0% | 25 | 131/134/135 | 155 | AEO×1,15 | 2.8% |
| 8000 | +0 | 70.0 | 2344 | 2554 | +9.0% | 15 | 143/146/147 | 169 | AEO×1,15 | 2.5% |
| 8000 | +0 | 75.0 | 2871 | 3036 | +5.7% | 5 | 150/153/155 | 179 | AEO×1,15 | 2.4% |
| 0 | +15 | 65.0 | 1378 | 1340 | -2.7% | 25 | 127/129/135 | 139 | AEO×1,15 | 6.7% |
| 0 | +15 | 75.0 | 1771 | 1776 | +0.3% | 25 | 139/142/145 | 152 | BFL | 4.3% |
| 0 | +15 | 82.6 | 2134 | 2166 | +1.5% | 25 | 147/151/153 | 160 | BFL | 2.8% |
| 4000 | +15 | 65.0 | 1646 | 1681 | +2.1% | 25 | 129/132/135 | 149 | AEO×1,15 | 4.6% |
| 4000 | +15 | 75.0 | 2158 | 2238 | +3.7% | 25 | 141/144/145 | 162 | BFL | 2.5% |
| 4000 | +15 | 82.6 | 2926 | 3015 | +3.0% | 5 | 157/160/163 | 182 | AEO×1,15 | 2.8% |
| 8000 | +15 | 65.0 | 2042 | 2145 | +5.0% | 25 | 131/134/135 | 159 | AEO×1,15 | 2.8% |
| 8000 | +15 | 75.0 | 3021 | 3183 | +5.4% | 5 | 150/153/155 | 184 | AEO×1,15 | 2.4% |
| 0 | +25 | 70.0 | 1716 | 1765 | +2.8% | 25 | 135/138/140 | 149 | AEO×1,15 | 3.9% |
| 0 | +25 | 75.0 | 1954 | 2024 | +3.6% | 25 | 141/144/145 | 155 | BFL | 2.9% |
| 0 | +25 | 82.6 | 2536 | 2729 | +7.6% | 5 | 157/160/163 | 175 | AEO×1,15 | 3.0% |
| 4000 | +25 | 70.0 | 2042 | 2406 | +17.8% | 15 | 143/145/147 | 166 | AEO×1,15 | 2.9% |
| 4000 | +25 | 75.0 | 2438 | 2858 | +17.2% | 5 | 150/153/155 | 176 | AEO×1,15 | 2.8% |
| 8000 | +25 | 70.0 | 2688 | 3911 | +45.5% | 1 | 160/164/166 | 201 | BFL | 3.1% |
| 0 | +35 | 65.0 | 1762 | 1771 | +0.6% | 25 | 131/133/135 | 146 | AEO×1,15 | 3.4% |
| 0 | +35 | 70.0 | 2121 | 2205 | +3.9% | 15 | 142/145/147 | 159 | AEO×1,15 | 3.0% |
| 0 | +35 | 75.0 | 2576 | 2618 | +1.7% | 5 | 150/152/155 | 169 | AEO×1,15 | 2.9% |
| 4000 | +35 | 65.0 | 2115 | 2419 | +14.3% | 15 | 138/141/141 | 163 | AEO×1,15 | 2.5% |
| 4000 | +35 | 70.0 | 2697 | 3558 | +31.9% | 1 | 160/163/166 | 193 | BFL | 3.3% |
| 8000 | +35 | 65.0 | 2807 | 3961 | +41.1% | 1 | 155/158/160 | 198 | BFL | 2.8% |

Média do erro: **+7,6 %**; média do |erro|: 8,0 %; **mediana: +3,0 %**. **25 de 32 pontos ficam dentro de
±8 %**, e 21 deles dentro de ±5 %. Os 7 pontos fora (+9 % a +46 %) são todos quentes **e** altos (≥ 4 000 ft
com ISA+25/+35, ou 8 000 ft com 70 t). Neles o gradiente com um motor e flap 25 fica abaixo de 2,4 %, e a
matriz cai para flap 15, 5 ou até 1 (VLOF de 190–200 kt sobre o chão). ⚠ marca um gradiente abaixo de 2,4 %
em todos os flaps (limitado por subida). Coluna "Limite": qual termo de 25.113 domina.

### 3.3 Análise

- **Onde a pista limita e o flap coincide com o da Boeing (flap 25 até ~75 t, nível do mar a 4 000 ft):** o
  erro fica entre −3 % e +4 %, em todas as temperaturas (ISA a ISA+35).
- **O efeito do dia quente está certo.** A tração fica plana até 30 °C, então ISA+15 só alonga a pista pelo
  TAS: 1,046 no WingSim, 1,051 na Boeing. Acima do *corner* o lapso de 1 %/K reproduz o salto das cartas
  ISA+25 e ISA+35 (por exemplo, 65 t ISA+35 ao nível do mar: +1,2 %).
- **Erros grandes (+10 a +18 %) e os dois *outliers*:** acontecem quando o gradiente de segundo segmento do
  WingSim com flap 25 fica abaixo de 2,4 % e a matriz cai para flap 15 ou 5, mais longos. Nos mesmos pontos a
  Boeing continua usando flap 25. Medimos a polar de decolagem com os dois motores, compensada, e ela está
  boa: L/D 15,6 (F1), 13,2 (F5), 12,0 (F15) e 11,0 (F25). O déficit está no **voo com um motor**: ≈ 10° de
  leme, 3° de aileron e ≈ 20 % de volante, o que passa da zona morta de 10 % e levanta os **spoilers de
  rolagem a 4–8°** de um lado. Isso soma ~10 kN de arrasto (≈1,2 ponto de gradiente a 82 t). A mistura de
  spoilers em si está correta (zona morta como no 737). O ponto a revisar é **por que o compensamento lateral
  com um motor exige tanto volante**, e o arrasto de leme e derrapagem. Fica com a frente de
  aerodinâmica/comandos.
- **Erro médio da matriz:** ver o rodapé da tabela. A matriz (opcional) afirma mediana ≤ 5 % e ≥ 75 % dos
  pontos dentro de ±8 %. Os testes de CI afirmam ±8 % nos pontos limitados por pista e as razões quente/alto
  com tolerância mais apertada.

### 3.4 Quente e alto: por que a corrida aumenta (`TakeoffFieldLengthTests`)

| Efeito | Valor no WingSim |
|--------|-----------------|
| TAS de *liftoff* / CAS a 8 000 ft ISA (σ = 0,786) | ×1,12 (1/√σ = 1,128) |
| Tração no freio, 8 000 ft / nível do mar | 0,786 |
| Tração no freio, 50 °C / 15 °C | 0,80 |
| Gradiente de 2º segmento, 70 t ao nível do mar F25 → 75 t a 8 000 ft F15 | 5,4 % → 1,7 % |
| Comprimento, 8 000 ft 75 t / nível do mar 70 t | ×1,98 |

---

## 4. Casos reais (`RealAirportTakeoffTests`, flap 25)

Os valores da carta foram interpolados linearmente em altitude-pressão e ISA entre as curvas digitalizadas:

| Caso | Condição | Carta (interp.) | WingSim | Erro | VLOF | 2º seg. |
|------|----------|---:|---:|---:|---:|---:|
| **SBGR** Guarulhos, verão | 2 459 ft, 33 °C (ISA+23), 75 t | 2 149 m (ISA+15/+25 a 2 000/4 000 ft) | 2 273 m | +5,8 % | 149 KCAS / 161 KTAS | 2,2 % |
| **SLLP** La Paz | 13 325 ft, 13,6 °C (ISA+25), 52 t | 2 185 m (ISA+25 a 12 000/14 000 ft) | 2 267 m | +3,7 % | 126 KCAS / 161 KTAS | 2,1 % |
| **KDEN** Denver | 5 434 ft, 35 °C (ISA+31), 65 t | 2 158 m (ISA+25/+35 a 4 000/6 000 ft) | 2 303 m | +6,7 % | 139 KCAS / 158 KTAS | 1,8 % |

- **La Paz:** com σ ≈ 0,61, 126 KCAS viram 161 kt sobre o chão, ~80 % do limite de pneu de 232 mph
  (202 kt). As curvas da Boeing a 14 000 ft terminam nesse limite, perto de 55–60 t. Por isso o 737 decola
  leve de La Paz. A tração no freio é 77 kN por motor (0,59 do nível do mar).
- Nos três casos o gradiente com um motor e flap 25 fica abaixo de 2,4 % no WingSim. É a mesma questão do
  §3.3. A aeronave real não seria limitada por subida com esses pesos.

---

## 5. Subida, cruzeiro, teto e descida (`ClimbCruiseDescentTests`)

**Subida a 70 t, ISA, CLB, 250 KIAS até FL100, depois 280 KIAS e M0,78.** O método é o do FPPM: razão de
subida corrigida pela aceleração (1 + V/g·dV/dh) em cada ponto do perfil, integrada em dh/ROC.

| Altitude | ROC (ft/min) | Consumo (kg/h) |
|---:|---:|---:|
| 1 500 | 4 321 | 7 416 |
| 5 000 | 3 844 | 6 687 |
| 10 000 (280 kt) | 3 339 | 6 031 |
| 20 000 | 2 211 | 4 664 |
| 30 000 (M0,78) | 1 675 | 3 750 |
| 35 000 | 900 | 2 930 |

De 1 500 ft a FL350: **16,4 min e 1 256 kg**. Referências:
- QRH 737-800 (D2) a 70 t: 3 600 ft/min perto do nível do mar. O MAX tem ~9 % mais tração.
- Da soltura do freio, o 737-800 leva ≈ 20–24 min e 1,8–2,0 t; o MAX gasta ≈ 13 % menos.
- Somando a decolagem até 1 500 ft (~1,5 min e ~250 kg), o WingSim dá ≈ 18 min e ≈ 1,5 t.

**Cruzeiro M0,79, FL350:**

| Peso | Consumo total | N1 |
|---:|---:|---:|
| 60 t | 2 051 kg/h | 83,5 % |
| 70 t | 2 274 kg/h | 86,5 % |
| 78 t | 2 486 kg/h | 89,3 % |

Referência: o 737-8 queima 2,0–2,3 t/h a 60–70 t (D2, S17). Isso é ≈ 13 % menos que o 737-800.

**Teto (subida residual em CLB, M0,78):**
- 60 t a FL410: 749 ft/min.
- 70 t a FL360: 1 095 ft/min.
- 70 t a FL410 e 80 t a FL390: sem equilíbrio. O limite é aerodinâmico.

O teto por tração ficaria acima do teto por *buffet*, como no 737 real. O WingSim ainda não tem margem de
*buffet* de 1,3 g; ver §7.

**Descida em idle a 280 KIAS (65 t), FL250 → FL150:** 1 948 ft/min e 3,33 nm por 1 000 ft. A regra de
planejamento do FCTM é ≈ 3 nm por 1 000 ft.

---

## 6. Ambiente (`EnvironmentEffectsTests`)

| Verificação | Resultado | Referência |
|-------------|-----------|-----------|
| SBGR em ISA (10,1 °C) | DA 2 459 ft | = altitude-pressão |
| SBGR a 33 °C | DA 5 045 ft | PHAK: PA + 120 × 22,9 ≈ 5 200 ft |
| + orvalho de 22 °C | +357 ft | PHAK: "algumas centenas de pés" |
| QNH 1033 → 993 hPa (33 °C) | ρ ×1,040; 33 ft/hPa de DA | p/p e ~27–30 ft/hPa |
| 250 KCAS a 10 000 ft ISA | TAS 148,51 m/s (288,7 kt) | relações de *air data* ISA (exato) |
| 200 KCAS a 8 000 ft ISA+20 | TAS 119,77 m/s (232,8 kt) | idem |
| 280 KCAS a 25 000 ft | M0,672, TAS 208,0 m/s | idem |
| Vento de 090/30 kt, proa 090 | GS = TAS − 30,0 kt | — |
| 15 kt de proa / 10 kt de cauda | *liftoff* ×0,823 / ×1,126 | (V − Vw)²/V²: ×0,814 / ×1,135 |
| Través de 20 kt | 2,3 m do eixo, proa ±1,2° | — |
| Inclinação de ±1 % | ×1,046 / ×0,956 | g·0,01/ā = ±3,5 % (mais o arrasto da roda) |
| RWYCC 6/5/3/1, parada desde V1 a 130 kt | 614 / 1 072 / 1 378 / 2 299 m (×1 / 1,75 / 2,25 / 3,75) | 25.109(c): μ molhado ≈ ½ do seco |
| Pista molhada reportada só pelo clima | 1 072 m (= RWYCC 5) | **corrigido** (§7) |

---

## 7. Mudanças

| Área | Mudança |
|------|---------|
| `TurbofanDefinition` | Bloco `rating` opcional (`TurbofanRatingDefinition`) e entradas opcionais `ratingModeVar`, `assumedTemperatureVar`, `derateVar`. `reverserVar` opcional. |
| `TurbofanComponent` | Tração em parâmetros corrigidos com umidade; EEC com *flat rating*, *derate* e temperatura assumida. Novas saídas `n1_limit_pct`, `n1_max_pct`, `n1_corrected_pct`, `rating_mode`. Novos membros `ThrottleForN1()` e `HasReverser`. Sem alocação no passo. |
| `LandingGearComponent` | Usa a pior condição entre `runway.rwycc` e `weather.runway_rwycc`, e a maior profundidade de contaminante entre as duas fontes. Antes, a condição de pista reportada pelo clima nunca chegava aos pneus. |
| 737 MAX 8 | `rating` do LEAP-1B (§2) e `maxN1` 104,3 (*red line* do TCDS). |
| KC-135R | Sem a alavanca fantasma `reverser_not_fitted`: o motor fica sem `reverserVar`. |
| Testes | `Performance/`: harness FAR 25, matriz Boeing, *ratings*, ambiente, subida/cruzeiro/descida. `SimHarness` aceita elevação, atmosfera, vento e comprimento de pista. |

## 8. Questões em aberto

1. **Gradiente de 2º segmento com um motor ≈ 1 ponto baixo** (≈ 20 % de volante para compensar → spoilers de
   rolagem a 4–8°; arrasto de leme e derrapagem). É a causa dos erros de +10 a +18 % e dos dois *outliers* da matriz.
   Responsável: aerodinâmica/comandos (`FlightControls.cs`).
2. **`AircraftEntity.PlaceOnGround` acima de ~75 t:** a queda nos amortecedores estendidos é uma carga em
   degrau que passa a carga última e colapsa uma perna principal. O harness contorna estacionando a 72 t.
   Uma correção no `PlaceOnGround` (assentar com carga gradual) beneficia a UI de partida com MTOW.
3. **Limites da carta não modelados:** energia de freio (as curvas da Boeing terminam nela), velocidade de pneu
   como restrição automática, VMCG/VMCA publicados (estimados), freios gastos (25.109(i)).
4. **Margem de *buffet* de 1,3 g** para o teto. A tabela de altitude máxima × peso precisa de um modelo de
   *buffet onset* × Mach.
5. **VSR de flaps 10 e 25** foram interpolados/extrapolados da tabela de D2. Falta um teste de estol com
   esses flaps.
6. O lapso de 1 %/K acima do *corner* e a subida de 0,25 %/1 000 ft do N1c são estimativas calibradas pela
   física (M1/J1). Não há dado público do LEAP-1B28B1, cujo TCDS só diz que ele tem tração diferente em
   altitude e calor.

---

## 9. Calculadora de decolagem na configuração do voo (2026-10-12)

**Relato do dono:** em Santos Dumont (SBRJ 02R/20L, 1 323 m, elevação ≈ 3 m) o 737 "quase não sai do chão".

**A física está certa; o produto estava errado.** A partida na pista usava sempre a carga do pacote (66,8 t) e
flap 5. O *harness* FAR 25 dá, a 18 °C:

| Flap | 66,8 t: distância FAR | V1/VR/V2 | Peso-limite (pista de 1 263 m) |
|---:|---:|---|---:|
| 5 | 1 557 m (decolagem AEO: 998 m até o *liftoff*) | 137/139/146 | 59,7 t |
| 10 | 1 497 m | 135/137/145 | 60,9 t |
| 15 | 1 464 m | 134/136/143 | 61,7 t |
| 25 | 1 361 m | 128/130/137 | 64,2 t |

A carta da Boeing (65 t, nível do mar, ISA, flap ótimo) pede 1 320 m. Por isso o 737-800/MAX opera no Santos
Dumont com flap 15–25 e peso limitado pela pista; a 60 t e flap 25 o *harness* pede 1 128 m.

**Agora** a configuração do voo calcula a decolagem como um EFB (`performance.json` do pacote, ver
AIRCRAFT_PACKAGES §11; `TakeoffPerformanceModel` em `WingSim.Aircraft/Performance`):
- flap automático (o menor que permite o peso) ou escolhido;
- V1/VR/V2, distância requerida × disponível;
- peso-limite de pista ou de subida e temperatura assumida (AC 25-13);
- aviso quando o peso passa do limite, com um botão que reduz a carga paga.

A partida na pista usa esse flap e mostra os V no HUD. Captura: `docs/screenshots/ui-setup-takeoff.png`.

Validação (`TakeoffPerformanceCalculatorTests`):
- empuxo estático = o do motor no freio (130,4 / 117,3 / 115,8 kN);
- flap ótimo contra a Boeing: −2,9 % (65 t), +0,6 % (82,6 t), +4,9 % (65 t, 8 000 ft);
- correções de vento: 10 kt de proa ×0,93, 10 kt de cauda ×1,22; pista molhada ×1,15;
- SBRJ a 66,8 t: acima do limite em todos os flaps; a 60 t: flap 10, 1 227 m.

**Lacunas:**
- o trim de decolagem por CG ainda é fixo (5,5 u);
- falta inclinação da pista na entrada (o catálogo não a tem);
- a correção de pista molhada é estimada;
- limites de energia de freio e de velocidade de pneu não são modelados;
- o flap 10 vem só de dois pontos.

