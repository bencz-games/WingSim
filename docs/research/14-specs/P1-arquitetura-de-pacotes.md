# P1 — Arquitetura de pacotes v2: sistemas em C#, cabine interativa, pinturas, variantes e tempo de carga

Pedido do dono em 2026-10-15, depois de voar o A320. Ele relatou o seguinte:
- o RAT fica estendido em voo;
- os *sidesticks* da cabine andam ao contrário do comando;
- "falta muita coisa da física/simulação" e voar está estranho;
- o painel tem sombras em ondas;
- os comandos da cabine não são clicáveis;
- não dá para trocar a pintura nem a variante;
- o avião leva cerca de 15 s para carregar;
- os "milhares de JSONs" são difíceis de lidar.

Ele pediu uma revisão da arquitetura de *scripts* e JSON. Pediu também, por enquanto, só dois aviões no repositório (A320
e 737 MAX), sem nada de avião fixo no código do simulador.

Esta frente decide a arquitetura e entrega a base. A lei de voo e os sistemas do A320 são construídos em cima dela
([A3](A3-a320-fbw-e-sistemas.md), [A5](A5-piloto-automatico-a320.md), [A6](A6-avisos.md)).

## 0. O que existe hoje (medido em `main` bb0d8b6)

| Item | Número | Fonte |
|---|---|---|
| JSON do pacote A320 | 51 arquivos, 2,1 MB; 28 deles (1,3 MB) são o grafo de sistemas importado do FG | `data/aircraft/a320-214/` |
| Grafo importado | 2 294 componentes JSBSim e 497 regras do FG, rodando bit a bit como o JSBSim | `systems/IMPORT.md` |
| Entradas do grafo sem produtor | **728**, das quais **426** eram escritas por Nasal no FG | `systems/IMPORT.md` |
| Nasal do A320 do FG | 137 arquivos, 59 085 linhas (ECAM, FMGC, MCDU, PFD/ND, elétrico, hidráulico, APU, FADEC) | `assets/aircraft/FlightGear/A320-family` |
| *Scripts* C# do A320 | 6 arquivos, 914 linhas | `scripts/*.cs` |
| Lei de voo do A320 | **lei direta temporária** (manche → superfície), sem C*, sem *auto-trim*, sem manter inclinação, sem proteções | `scripts/FlightControlLaw.cs` |
| Controles com volume de *pick* | 598 em `cockpit.json` (com rótulo); o *runtime* não usa | `Packages/Cockpit/CockpitDocument.cs` |
| Carga do modelo do A320 | 3,15 s (4 partes, 236,6 MB de GPU); texturas comprimidas em BC **na CPU a cada carga** | log `MODEL a320-214`, `GltfLoadOptions.CompressTextures` |
| Compilação dos *scripts* | Roslyn a cada carga, sem *cache* (otimização Release) | `Scripting/ScriptCompiler.cs` |

As duas causas visíveis do relatório do dono:
- **RAT:** a regra importada `systems/electrical/some-electric-thingie/rat-deploy` (`a320-electrical.json`) faz o
  seguinte:
  - estende o RAT quando DC HOT 1 ≥ 25 V, a velocidade passa de 100 kt, já se passaram 30 s e as barras AC1 e AC2
    estão abaixo de 1 V;
  - a saída alimenta a própria entrada (`default`), então o RAT fica travado estendido.

  As barras AC estão sem energia porque os geradores (IDG) dependem de entradas que o Nasal produzia. O defeito é o
  sistema elétrico incompleto, não a animação.
- **Voo estranho:** a lei direta temporária. O A320 real voa em lei normal, que inclui o seguinte:
  - C* em arfagem;
  - θ̇/n_z neutro em curva até 33°;
  - THS com compensação automática;
  - taxa de rolagem comandada com estabilidade espiral neutra;
  - *flare law*;
  - proteções.

  Sem isso o avião parece "solto", com muito trim e uma resposta de avião convencional sem compensador.

## 1. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | **A lógica de um avião de estudo é C#, por capítulo ATA, dentro do pacote** (`scripts/ata24-electrical/`, `ata29-hydraulic/`…). O grafo JSON importado do FG sai do *runtime* do A320 capítulo por capítulo, quando o C# equivalente passa nos testes. Até lá ele serve de oráculo (os traços JSBSim dos testes da A2) | O grafo é código de máquina em forma de dados: 1,3 MB que ninguém lê ou depura; os nomes do FG vazam para o barramento; e ele não fecha sem as 426 saídas do Nasal. Os sistemas de estudo (o FlyByWire A32NX em Rust, PMDG, Fenix) escrevem os sistemas por capítulo, em código, sobre um *framework* de elementos físicos |
| 2 | **O `WingSim.Systems` (grafo de dados) fica** como caminho de importação rápida de outros aviões do FG ("nível 1"). Um pacote declara um ou outro por capítulo, nunca os dois para a mesma saída | O dono quer expansão: importar um avião do FG em horas é útil. O nível de estudo é o C# |
| 3 | ***Framework* de sistemas físicos no SDK** (`WingSim.Sdk/Systems`): elétrico (fontes, contatores, barras, TR, bateria com carga, cargas em W, propagação de potencial), hidráulico (circuitos com volume de fluido, bombas EDP/elétrica com curva de deslocamento, PTU como máquina, RAT, acumuladores, válvulas de prioridade, atuadores que consomem vazão), pneumático (dutos com p e T, válvulas, pré-resfriador, sangria que volta ao motor) e nós térmicos | O que dá os efeitos cruzados da A3 §0 dec. 4 (sangria muda N1/EGT, gerador carrega o N2, PTU drena o verde). Referência a estudar e citar: o *crate* `systems` do FlyByWire A32NX (GPL-3.0) |
| 4 | **Variáveis tipadas, resolvidas na carga**: o pacote declara as suas variáveis em C# (`[Variable("elec.ac.1.v", "V")]` em campos de um tipo de estado), e um gerador de código do nosso `ScriptCompiler` produz o *binding* (índices do barramento). Nome desconhecido é erro de compilação do pacote, não exceção no voo. O `variables.json` deixa de existir para pacotes em C# | Hoje cada *script* faz `Context.GetVar("…")` com *strings*; um erro de digitação só aparece em execução. O barramento continua sendo a fronteira entre pacote, FDM, render, som e UI (MSFS SimVars, X-Plane datarefs) |
| 5 | ***Cache* do assembly do pacote**: um assembly por pacote, chave SHA-256 de fontes, `WingSim.Sdk` (MVID), versão do Roslyn e opções; gravado em `data/cache/packages/<id>/`. Compila só quando algo muda; o Roslyn é aquecido em segundo plano enquanto o menu está aberto | A compilação a frio do Roslyn custa segundos (JIT do próprio compilador). Com o *cache* a carga vira um `Assembly.Load` de milissegundos |
| 6 | **JSON só para dados**, todos com `schema` versionado e validado em teste: manifesto, modelo de voo, desempenho, folha de carga, animações e cabine (gerados do modelo), luzes, pinturas, variantes | Dados (tabelas, geometria, massas, curvas) são melhores em dados; lógica é melhor em código |
| 7 | **Cabine interativa** no *runtime*. O raio do mouse é testado contra os volumes de *pick* que já existem (598 controles). O *hover* mostra um *tooltip* com rótulo e estado ("ENG 1 MASTER — ON", "BARO 1013 hPa"), por perto do cursor e com atraso de 400 ms. Clique, arrasto e roda seguem o tipo do controle (botão, interruptor, interruptor com guarda, botão giratório, *push-pull*, alavanca com detentes, roda de trim). As ações são métodos C# do pacote (`[CockpitAction("Mcdu1.Key")]`) **Destaque do controle sob o mouse** (pedido do dono): o nó do controle (botão, alavanca do trem, manete, botão giratório) ganha uma borda brilhante. A malha do nó é desenhada numa máscara, e a borda dilatada é composta depois do *tonemap*, como UI: não entra na exposição nem no TAA. Fica ligada por padrão, com opção em Settings, e uma tecla mostra todos os controles clicáveis por um instante | Os 626 *bindings* Nasal da cabine do FG viram ações C#; os 421 *set-tooltip* do FG são a fonte dos textos. Zero alocação; 598 testes raio–caixa orientada custam micros |
| 8 | **Pinturas**: `liveries/<id>/livery.json` (operador, matrícula, ICAO, substituições de textura por material e parte) e as texturas. Escolhidas no menu do avião com miniatura | As pinturas do FG (CFM: AAL, AUA, DAL, SWR…; IAE; NEO) são GPL-2.0 e entram com crédito |
| 9 | **Variantes**: `variants` no `package.json`, uma camada de dados sobre a base (*JSON merge patch*): parte do motor, motor do FDM, massas e limites, desempenho. A320-214 (CFM56-5B4), -232 (V2527-A5), -251N (LEAP-1A26), -271N (PW1127G) | Os quatro modelos de motor já estão no pacote (`model/engine_*.glb`); o resto é dado de motor e de massa |
| 10 | **Tempo de carga** com metas e medição por fase (§4): miniatura no seletor em < 0,2 s; carga quente (*caches* cheios) < 3 s; fria < 8 s | O dono mediu cerca de 15 s; o modelo é 3,15 s, o resto não está medido |
| 11 | **Só dois aviões no `main`**: `a320-214` e `b737-max8`. `e2d`, `e3a`, `kc135r`, `p3c` e `ga-trainer` saem do repositório, preservados na *tag* `aircraft-archive-2026-10-15`. Um teste de arquitetura impede nome ou id de avião no código de `src/` | Pedido do dono, para os agentes trabalharem focados. O formato continua genérico |
| 12 | **Faltas no MonoGame** viram itens do *fork* `native/mgruntime`, cada um com um documento de *issue* em `native/mgruntime/issues/NNN-*.md` (sintoma, causa, correção, teste): saída de áudio pelo FAudio (E2: o `SoundEffectInstance` limita o *pitch* a ±1 oitava e não tem filtros), *cache* de *pipelines* Vulkan persistido, envio de texturas BC7/KTX2 | O dono autorizou trazer para o *fork* o que faltar |

Licenças: a lógica do A320 do FG é GPL-2.0-*only*; o A32NX é GPL-3.0. Para uso privado as duas valem. Código derivado
das duas no mesmo pacote **não pode ser distribuído junto** (GPL-2.0-only e GPL-3.0 são incompatíveis). Cada arquivo
diz de onde vem (`CREDITS.md` do pacote), para que a decisão possa ser tomada se um dia algo sair da máquina do dono.

## 2. Organização de um pacote em C# (A320 como exemplo)

```
data/aircraft/a320-214/
  package.json            manifesto: id, variantes, partes do modelo, pinturas, lista de capítulos
  flight_model.json       aerodinâmica, massa, trem, motores (dados)
  performance.json, loadsheet…, animations.json, cockpit.json, lights.json   (dados; os dois do meio gerados)
  liveries/<id>/livery.json + texturas
  scripts/
    A320.csproj           só para o IDE (referência ao WingSim.Sdk); o jogo compila pelo ScriptCompiler
    Aircraft.cs           composição: instancia os capítulos e a ordem de passo
    ata21-aircond/  ata22-autoflight/  ata24-electrical/  ata26-fire/  ata27-flight-controls/
    ata28-fuel/  ata29-hydraulic/  ata30-ice-rain/  ata31-indicating/  ata32-landing-gear/
    ata34-navigation/  ata36-pneumatic/  ata49-apu/  ata7x-engines/
    cockpit/              ações dos controles ([CockpitAction])
```

- **Ordem de passo explícita** em `Aircraft.cs`, com taxas: 240 Hz para a lei de voo e os atuadores; 60 Hz para a
  autoflight (A5); 20 Hz para elétrico, hidráulico, pneumático e combustível, com um integrador estável. Isto troca a
  ordem implícita de "*scripts* na ordem dos arquivos".
- **Estado e reset:** todo capítulo implementa `IStateful` (A7: salvar/carregar e *replay*). Um reset devolve um avião
  novo.
- **Teste sem jogo:** cada capítulo é testável no `SimHarness`. Exemplos: "perda do verde → PTU", "perda de AC1+AC2
  acima de 100 kt → RAT em 8 s, EMER GEN" (FCOM DSC-24/29).

## 3. *Framework* de sistemas (`WingSim.Sdk/Systems`)

| Domínio | Elementos | Modelo |
|---|---|---|
| Elétrico | `ElectricSource` (IDG, APU GEN, EXT PWR, EMER GEN, bateria, STAT INV), `Contactor`, `ElectricBus`, `TransformerRectifier`, `ElectricLoad` | Propagação de potencial pelos contatores fechados (quem alimenta cada barra, em ordem de prioridade); balanço de potência por fonte (W), que vira torque no eixo do gerador (N2 ou APU); bateria com estado de carga e tensão por resistência interna |
| Hidráulico | `HydraulicCircuit` (volume de fluido, reservatório pressurizado), `EngineDrivenPump`, `ElectricPump`, `PowerTransferUnit`, `RamAirTurbine`, `Accumulator`, `PriorityValve`, `HydraulicActuator` | p do circuito pela compressibilidade do fluido (módulo de massa) e pelo balanço de vazão; a bomba segue a curva vazão × pressão; a PTU acopla os dois circuitos por Δp; o atuador consome vazão = área × velocidade e limita a taxa |
| Pneumático | `PneumaticDuct` (p, T, massa), `Valve` (PRV, HPV, crossbleed), `Precooler`, `BleedPort` | Vazão por orifício compressível; a sangria extraída entra no motor (`TurbofanComponent`) como perda de trabalho |
| Térmico | `ThermalNode`, `ThermalLink` | Capacitância e condutância. Serve a combustível frio (F1), pele pela temperatura de recuperação (C, gelo), freios e pneus |

- Tudo em SI, zero alocação, *structs* e SoA onde houver muitos elementos.
- Cada elemento registra as suas panes no contrato `failures.*` (A1).

**Aquecimento da fuselagem pelo ar** (pergunta do dono): é a temperatura de recuperação. Ela vale
T_r = T·(1 + r·(γ − 1)/2·M²), com fator de recuperação r ≈ 0,89 numa camada limite turbulenta.
- Em FL370 a M 0,78 (T = 216,65 K), a TAT é 243 K (+26 K) e a pele fica em ≈ 240 K (+23 K).
- Isso não muda o voo, mas muda três coisas que um simulador de estudo mostra:
  1. a TAT que o FADEC e o ECAM usam (A4);
  2. a temperatura do combustível nas asas em voos longos, contra o limite de congelamento do Jet A-1 (F1);
  3. a formação de gelo, porque o gelo depende da pele, não do ar (C).
- O nó térmico da pele usa a T_r local. O `AirDataRelations` já calcula a TAT com r = 1 (sonda).

## 4. Tempo de carga

Primeiro medir, depois otimizar. Cada fase entra num `LoadProfile`: o console imprime a duração, e a tela de carga
mostra a fase em andamento.

Medido em 2026-10-15 (P1.0) com o `LoadProfile` (`Core/Diagnostics/LoadProfile.cs`): cada camada cronometra a sua fase
onde ela roda e o console imprime uma tabela `LOAD PROFILE` depois dos 5 primeiros quadros do voo. Máquina do dono
(i9-11900K limitado a 8 CPUs lógicas por `tools/heavy.sh`, GTX 1050 Ti), build Release, partida na pista em SBGR.
"Fria" = a primeira execução depois do build, "quente" = a segunda; o JIT é de cada processo, então o Roslyn e o
carregador também começam frios nas duas. Duas medidas por caso:
- `--fly` (síncrono: o mundo é construído antes, como numa troca de aeroporto);
- o caminho do dono pelo menu (`--ui-screenshot fly-during-preview`: o avião é escolhido no *setup* e o Fly é
  apertado 0,6 s depois, com a prévia ainda carregando; mesmo aeroporto, sem reconstruir o mundo).

Tempo de cada fase em segundos: tempo somado (texturas em paralelo somam várias *threads*) e, entre parênteses, a
janela de parede quando difere.

| Fase | A320 `--fly` fria / quente | A320 menu (2×) | 737 `--fly` fria / quente | 737 menu (2×) | Medida prevista |
|---|---|---|---|---|---|
| Mundo: aeroporto e terreno (CPU) | 1,40 / 1,16 | — | 1,35 / 1,17 | — | (fora do avião) |
| Mundo: instalação na GPU | 1,41 / 1,42 | — | 1,39 / 1,35 | — | idem |
| Leitura do pacote (JSON) | 0,066 / 0,063 | 0,11 / 0,08 | 0,058 / 0,055 | 0,09 / 0,09 | *parse* com `Utf8JsonReader`, documentos em paralelo |
| Modelo de voo (JSON e montagem) | 0,006 | 0,008 | 0,004 | 0,008 | — |
| Grafo de sistemas: leitura (28 JSON, 1,3 MB) | 0,085 | 0,10 / 0,13 | — | — | sai do A320 com a dec. 1 |
| Grafo: registro, *bind* e compilação | 0,047 / 0,040 | 0,053 / 0,060 | — | — | idem |
| Compilação dos *scripts* (Roslyn) | **1,22 / 1,19** | 0,54 / 0,56 | **1,14 / 1,15** | 0,69 / 0,70 | *cache* do assembly (dec. 5); aquecimento do Roslyn no menu |
| *Scripts* `OnLoad`, sistemas (IC) e `OnStart` | 0,023 | 0,024 | 0,007 | 0,008 | — |
| glTF: leitura | 0,46 (4 partes) | 0,48 / 0,50 | 0,23 | 0,26 / 0,24 | — |
| Texturas: decodificação PNG/JPEG | **5,34 / 6,04** | 6,57 / 8,38 | 2,92 / 2,48 | 4,59 / 4,83 | *cache* em disco das texturas prontas (BC7/BC1 com *mips*) |
| Texturas: *mipmaps* | 1,18 / 3,72 | 1,43 / 2,25 | 0,64 / 0,87 | 1,26 / 2,02 | idem |
| Texturas: compressão BC na CPU | **2,74 / 2,75** | 4,44 / 3,39 | — (737 sem BC) | — | idem |
| Modelo inteiro, janela de parede (texturas em paralelo) | **3,53 / 4,19** | 5,45 / 5,70 | 1,20 / 1,20 | 3,43 / 3,47 | idem; meta da dec. 10 |
| Envio à GPU (*thread* principal, 229 / 405 envios) | 0,11 / 0,10 | 0,05 / 0,08 | 0,15 / 0,16 | 0,20 / 0,20 | envio direto de BC7/KTX2 (dec. 12) |
| Geometria e *buffers* (com a espera dos envios) | 0,36 | 1,41 / 1,33 | 0,15 / 0,16 | 1,13 / 1,11 | — |
| Animação, luzes e lâmpadas da cabine | 0,027 / 0,025 | 0,024 | 0,015 | 0,021 | — |
| Colocação e *trim* inicial | 0,55 / 0,56 | 0,40 / 0,39 | 0,43 / 0,43 | 0,47 / 0,47 | medir |
| Primeiros 5 quadros (criação de *pipelines*) | 0,36 / 0,38 | 0,16 / 0,15 | 0,30 / 0,35 | 0,12 / 0,12 | `VkPipelineCache` persistido (dec. 12) |
| **Até o primeiro quadro interativo** | **8,93 / 9,29** | **7,35 / 7,64** | **6,23 / 6,03** | **5,40 / 5,42** | dec. 10: < 3 s quente, < 8 s fria |
| Seletor de avião | carrega o avião? | sim: a prévia é o avião inteiro (modelo, sistemas, *scripts*) | | | só miniatura e dados do manifesto; carga em segundo plano enquanto o voo é configurado |

Os três maiores custos (A320):
1. **Texturas na CPU a cada carga** — decodificar 33 imagens PNG/JPEG, gerar os *mips* e comprimir em BC1/BC3: 9 a 14 s
   de CPU somados, 3,5 s de parede no `--fly` e 5,5 s no menu (lá a CPU é dividida com o quadro do menu). É o dono da
   maior parte dos 15 s: um *cache* em disco das texturas já comprimidas (P1.5) tira quase tudo.
2. **Mundo (aeroporto, terreno e a sua instalação na GPU)**: 2,6–2,8 s, a cada troca de aeroporto e na partida.
3. **Compilação Roslyn dos *scripts***: 1,2 s com o Roslyn frio no processo, 0,55–0,7 s quando outra compilação já o
   aqueceu (o *cache* do assembly da dec. 5 tira tudo nas cargas seguintes).

Os 15 s do dono não se reproduziram por inteiro nesta medida (7,4 s pelo menu no mesmo aeroporto, 9,3 s com o mundo):
a diferença provável é a troca de aeroporto (mais 2,8 s, ou o download do OSM numa primeira visita) e o processo novo
(o Roslyn e o carregador frios). Nenhuma otimização entrou nesta fase: nenhuma era trivial com ganho grande; as três
estão nas fases P1.1 e P1.5.

Aceite: as metas da dec. 10 na máquina do dono e o perfil por fase no log.

## 5. Correções rápidas (primeira entrega)

1. **RAT:** as fontes de geração AC do A320 implementadas por completo no pacote, no formato da §2, conforme o FCOM
   DSC-24:
   - IDG 1 e 2 acionados pelo N2, com faixa de rotação, regulação de 400 Hz / 115 V e saída de linha por subvelocidade;
   - a lógica do GCU: botão GEN, desconexão do IDG (irreversível em voo, com a sua pane em `failures.*`), contator de
     linha e proteções;
   - APU GEN e EXT PWR com a prioridade entre fontes, se o grafo esperar essas entradas do Nasal.

   A topologia de barras e contatores continua a do grafo importado. O C# substitui por inteiro o que o Nasal produzia
   para as fontes. **Nada de *stub* ou produtor provisório** (regra do dono, 2026-10-15): se a implementação completa
   não couber na fase, a fase é reduzida e isso é relatado. Teste: voo de 10 min sem RAT; com os dois geradores
   desligados acima de 100 kt, RAT estendido e EMER GEN em linha.
2. ***Sidesticks* e controles:** auditoria de sentido de todos os controles animados da cabine (manches, pedais,
   manetes, *speedbrake*, flape, trim). Um teste projeta o deslocamento do topo do nó animado nos eixos do corpo e
   confere: rolagem à direita → +Y; cabrar → −X (manche para trás); pedal direito → pedal direito à frente. Vale também
   para o 737.
3. **Arquivamento** dos cinco pacotes (dec. 11). Os testes que usavam esses pacotes passam para o 737 ou o A320 ou saem,
   e cada caso fica justificado no commit.
4. **`LoadProfile`** (§4) ligado, com o primeiro perfil medido no documento.

## 6. Fases

| Fase | Entrega | Aceite |
|---|---|---|
| P1.0 | §5 inteira | testes novos; voo no jogo com capturas do RAT recolhido e dos *sidesticks* nos dois sentidos |
| P1.1 | *cache* do assembly, gerador de *binding* tipado, `IStateful`, ordem de passo com taxas, migração dos 6 *scripts* do A320 e dos 8 do 737 | testes verdes; carga quente medida; nenhum `GetVar("…")` com *string* nos pacotes |
| P1.2 | *framework* de sistemas (§3) com testes contra números publicados (curvas de bomba, compressibilidade do fluido, descarga de bateria) | testes unitários por elemento |
| P1.3 | cabine interativa (dec. 7), com o destaque por borda do controle sob o mouse | clique, arrasto, roda, *tooltip* e borda em capturas do jogo (alavanca do trem recolhendo o trem; botões do overhead; MCDU); 60 fps com o *hover* ativo; borda estável (sem cintilar) com a câmera parada e em movimento |
| P1.4 | pinturas e variantes (dec. 8 e 9) | menu com miniaturas; as quatro variantes voam com o motor certo; capturas |
| P1.5 | *caches* de textura e de *pipelines* | metas da dec. 10 |

Depois da P1.1, a A3 constrói a lei normal (C*, *auto-trim*, *flare*, proteções) e os capítulos 24, 29, 36 e 49 do A320
sobre o *framework*. A A5 e a A6 vêm em seguida.

## 7. Testes novos

| Teste | O que garante |
|---|---|
| `NoAircraftNamesInEngineCode` | nenhum id ou nome de avião em `src/` (fora de `tests/`) |
| `PackageAssemblyCacheHitsWhenUnchanged` | segunda carga sem compilação; uma mudança em qualquer fonte recompila |
| `UnknownVariableIsACompileError` | nome errado falha na compilação do pacote, com o arquivo e a linha |
| `CockpitControlsMoveWithTheInput` | sentido de cada controle animado (§5.2) |
| `EveryCockpitControlHasAnActionOrVariable` | nenhum volume de *pick* sem efeito |
| `LiveryTexturesResolve` / `VariantsLoadAndFly` | cada pintura e cada variante carregam e voam no `SimHarness` |
| `RatStowedInNormalFlight` / `RatDeploysOnDualAcLoss` | §5.1 |

## 8. Arquivos

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Scripting/ScriptCompiler.cs`, novo `PackageAssemblyCache.cs`, novo gerador de *binding* | dec. 4 e 5 |
| `src/WingSim.Sdk/Systems/` (novo) | dec. 3 |
| `src/WingSim.Sdk/Scripting/` | atributos `[Variable]`, `[CockpitAction]`, `IStateful`, taxas |
| `src/WingSim.Packages/` | `liveries`, `variants`, esquemas |
| `src/WingSim.Engine/Input/CockpitPicking.cs`, `Engine/UI/` (*tooltip*) | dec. 7 |
| `src/WingSim.Game/WingSimGame.Session.cs` | `LoadProfile`, carga em segundo plano |
| `data/aircraft/a320-214/`, `b737-max8/` | migração; pinturas; variantes |
| `docs/AIRCRAFT_PACKAGES.md`, `docs/CODEMAP.md`, READMEs | no mesmo commit de cada fase |
