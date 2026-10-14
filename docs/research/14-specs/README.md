# 14 — Especificações de engenharia das primeiras frentes

As frentes do plano da [pesquisa 13 §30](../13-requisitos-simulador-completo.md), no formato da §28 daquele
documento: entradas e saídas no barramento (SI), modelo e equações com referência, referenciais, dependências (grafo
de projetos do `CLAUDE.md`), resolução e frequência, fontes e licenças, limites de validade, aceite quantitativo,
testes, prioridade e custo, e os arquivos que mudam.
- Escritas em 2026-10-14, em paralelo com a migração para Vulkan, sem compilar nada.
- A implementação começa quando a troca terminar, uma frente por vez (pesquisa 13 §30.3).
- Desde 2026-10-14 o avião principal é o **A320** da família do FlightGear (IDG/legoboyvdlp, GPL-2.0; variantes
  A320-214 CFM, -232 IAE, A320neo -251N LEAP-1A, -271N PW1100G):
  - a física é a do WingSim (`flight_model.json` próprio, validado contra Airbus/EASA);
  - sistemas e cabine rodam no barramento e em scripts C#;
  - nada roda Nasal;
  - a arte GPL (SVG, fontes, texturas, sons) é reaproveitada com créditos;
  - ver pesquisa 13 §30.4.

## Índice

| Documento | Frente | Conteúdo |
|---|---|---|
| [A0-nucleo.md](A0-nucleo.md) | A0 | casos NASA TM-2015-218675 1–3 no kernel RK4/ECEF; auditoria de energia exata; convergência 240/480/960 Hz no toque e na frenagem; repetição bit a bit e fontes de não determinismo |
| [A1-entrada-e-panes.md](A1-entrada-e-panes.md) | A1 | manetes, reversores e controles de partida por motor (2/3/4 motores; detentes do A320); contrato `failures.*`; panes nos blocos e componentes; agendador; cenários JSON; menu do instrutor |
| [A2-importador-sistemas-jsbsim.md](A2-importador-sistemas-jsbsim.md) | A2 | importador de `<system>`/`<flight_control>` do JSBSim e regras de propriedade do FG para um grafo do WingSim; levantamento do A320 (≈ 2 590 componentes, 719 regras); validação contra o JSBSim. **Implementada 2026-10-14**: 2 549/2 549 componentes e 713/717 regras do A320, bit a bit com o JSBSim |
| [A3-a320-fbw-e-sistemas.md](A3-a320-fbw-e-sistemas.md) | A3 | leis do A320 (C*, proteções, alternada, direta, reconfiguração), ELAC/SEC/FAC, atuadores físicos, hidráulico/elétrico/pneumático/cabine |
| [A5-piloto-automatico-a320.md](A5-piloto-automatico-a320.md) | A5 | FMGC: guiagem importada do FG, modos em C#, cadeia ADIRU → FMGC → lei normal, re-sintonia, *rate group* de 60 Hz, FMA, fases 1 e 2 |
| [S1-estrutura-a320.md](S1-estrutura-a320.md) | (A3/E1) | dados da asa flexível do A320 para o `StructureBeamComponent` e testes |
| [B1-campo-4d.md](B1-campo-4d.md) | B1 | campo 4D (GFS 0,25° / ECMWF), decodificador GRIB2 próprio, coluna no avião com gradientes, METAR e TAF, modo sem rede, validação IGRA; correção de MSL pelo geoide. **Implementada 2026-10-14** (§9) |
| [E1-conversao-modelo-cockpit.md](E1-conversao-modelo-cockpit.md) | E1 | AC3D + XML do FG → glTF por partes, `animations.json`, `cockpit.json` (interação, anunciadores, telas), orçamentos de desenho, rig de asa flexível, dimensões contra o AC da Airbus. **Fase 1 implementada 2026-10-14**: conversor reproduzível, pacote `a320-214` com partes, variantes de motor e cabine; dimensões a ±1 % exceto a altura (+1,6 %); GPU da cabine acima do orçamento (custo por pixel do `Model.fx`) |
| [E2-audio.md](E2-audio.md) | E2 | mixer próprio, propagação física (ISO 9613-1, Doppler, atraso), fontes da simulação, importador do som do FG, EPNL de certificação |
| [E3-displays.md](E3-displays.md) | E3 | telas de vidro: divisão Engine/Sdk/pacote, `ICanvas2D`, SVG retido, widgets compartilhados, composição emissiva física, orçamentos |
| [E4-hud-externo.md](E4-hud-externo.md) | E4 | HUD da câmera externa: *layout* em dados, padrão gerado do avião, *scripts*, faixas pelos limites, estilo |

Ainda sem especificação: A4 (sensores e instrumentos), A6 (avisos), A7 (gravador e *replay*), B2–B5, C (gelo), D (QTG)
e o modelo de voo do A320 (`flight_model.json`).
- A4 é pré-requisito da A3/A5 (o contrato está em A3 §2.6 e A1 §3.2).
- A7 se apoia em A0 §5 e A1 §4.2.

## Grafo de projetos: arestas novas propostas

| Projeto novo | Depende de | Usado por | Frente |
|---|---|---|---|
| `WingSim.Systems` | `Core`, `Sdk` | `Simulation` | A2 |
| `WingSim.Audio` | `Core`, `Sdk`, `Packages` | `Engine` | E2 |

Cada uma entra na mesma *commit* que atualiza `ArchitectureTests`, o `docs/CODEMAP.md` e os READMEs.
Nada abaixo do `Engine` passa a referenciar MonoGame.

## Dados do 737 MAX (arquivados)

Levantados para a antiga A3 (trims do 737 MAX) antes da decisão pelo A320. Ficam aqui porque:
- o pacote `b737-max8` continua no repositório;
- servem de ordem de grandeza para a roda de trim do A320 (reserva mecânica).

**MCAS pós-2020** (FAA, *Summary of the FAA's Review of the Boeing 737 MAX*, 18/11/2020, §6.1, p. 22-29):
- taxa do estabilizador 0,27°/s (a mesma do *speed trim* com flaps baixados);
- comando máximo 2,5° de estabilizador em Mach baixo, menor em Mach alto;
- ativação exige a transição de AoA baixo → alto, com flaps recolhidos e voo manual;
- **uma ativação por evento** de AoA alto;
- não rearma pelo trim elétrico do piloto (a espera de 5 s foi eliminada);
- os comandos nariz para baixo somados não passam de um valor da tabela por evento;
- AoA: monitor de palhetas com limiar de 5,5°. Acima disso "por um tempo especificado", MCAS e *speed trim*
  desligados pelo resto do voo (SPEED TRIM FAIL, MASTER CAUTION, FLT CONT);
- seleção do valor do meio entre os dois AoA e a saída anterior (MVS), inicializada em 0;
- com um AoA "detectado falho", opera com o outro;
- limite máximo de comando:
  - desliga MCAS e STS se o estabilizador se afastar do valor da primeira ativação além de um limite que preserva a
    manobra só com a coluna;
  - a referência rearma após 1 min de AP ou 5 min de voo manual abaixo do limiar;
- monitor cruzado de trim entre FCCs (1 s acumulado);
- AOA DISAGREE no PFD: > 10° por > 10 s contínuos, sempre habilitado, mantido abaixo de 400 ft;
- AD da FAA 2020-24-02 (85 FR 74560): software do FCC, AFM, software do MDS, roteamento dos fios do trim, teste do
  sistema de AoA, voo de prontidão.

**Estabilizador do 737 NG/MAX** (EAIB, relatório interino do ET302, mar/2020, tabela 16, a partir do Boeing
D251A122):
- 0 unidade ≈ +4,0° (mecânico −0,71 u = 4,71°; neutro 0° = 4,00 u; limite elétrico ANU 14,00 u = −10°; mecânico
  ANU 16,40 u = −12,40°);
- limite elétrico AND com flaps recolhidos 3,85 u e com flaps baixados −0,45 u;
- o FCC move o estabilizador 3× mais rápido com flaps baixados.
- **Discrepância no pacote:** `FlightControls.cs:36-38` usa 0 u = +4,2° e 17,1°/17 u. O relatório dá 1°/u com
  4,0° em 0 u. Corrigir quando o pacote do 737 for revisado.

**Roda de trim manual:** ~15 voltas por unidade (EAIB, §1.16). Forças medidas no FCTR da Boeing (EAIB §1.16.2,
p. 81):

| Condição | Força |
|---|---|
| solo, 0 kt | 9,3 lbf |
| 12 000 ft, 250 kt, trimado | 15 lbf |
| 12 000 ft, 340 kt, trimado | 21 lbf |
| 15 000 ft, 340 kt, −1,5 u de desequilíbrio | 30–40 lbf (impossível com uma mão) |

Avaliação qualitativa no CAE nível D a 10 000 ft (tabelas 18–19):
- 2,5 u a 220 kt "mal se move";
- 250 e 300 kt "não se move";
- 4,5 u a 220 kt "move com alguma dificuldade".

Força do ET302 na coluna: 90–180 lbf.

**Sistemas do 737 NG/MAX** (`b737.org.uk`, material derivado do FCOM, para ordem de grandeza):
- hidráulico 3 000 psi (mín. 2 800, máx. 3 500); EDP 37 gpm (NG), EMDP 6 gpm, *standby* 3 gpm;
- reservatórios A 5,7 gal, B 8,2 gal;
- bateria principal 24 V Ni-Cd (36 Ah no texto do site, verificar para o NG/MAX), 30 min; com a auxiliar, 60 min;
- APU 131-9B 90 kVA até 31 000 ft, 66 kVA até 41 000 ft;
- programação de pressurização Δp 7,45/7,80/8,35 psi (≤ FL280, ≤ FL370, acima), cabine 8 000 ft;
- buzina de altitude de cabine a 10 000 ft; máscaras a 14 000 ft;
- alívio 8,95 psi (NG/MAX), −1,0 psi negativo.
