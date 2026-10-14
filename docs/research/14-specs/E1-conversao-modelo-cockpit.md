# E1 — Conversão de modelo e cabine: AC3D + XML do FlightGear → glTF, `animations.json` e cabine clicável

Frente do bloco E (apresentação, depois da troca para Vulkan). Começa pelo A320 da família do FlightGear e serve
depois a MD-11, MD-80 e 777. A ferramenta roda **no Blender headless**, com as convenções de `tools/blender/README.md`.
Incorpora as decisões de organização de modelo do dono de 2026-10-14 (§1) e o requisito de asa flexível (§5).

**Situação (2026-10-14): fase 1 implementada (conversor, formato, runtime, pacote); fase 2 e modelo de voo pendentes.**
Resultados medidos:
- **Conversor** (`tools/blender/fgconvert`, `tools/blender/a320`, `common/ac3d.py`): AC3D + XML do FG → `airframe.glb`
  (10,0 MB; 166 objetos AC, 46 565 superfícies, 154 nós), um glb por motor (CFM56 4,4 MB, V2500 5,1, LEAP-1A 2,7,
  PW1100G 2,0), `flightdeck.glb` (30,2 MB; 1 224 objetos, 219 956 superfícies, 862 nós, 439 mil triângulos), 54,5 MB de
  glb no total; `animations.json` (669 ligações), `cockpit.json` (598 controles, 314 anunciadores, 14 telas),
  `model/CONVERT.md` (o que ficou em repouso e por quê). Reconversão **byte a byte idêntica** (`sha256sum` de todos os glb,
  `animations.json`; a célula e os motores também depois da correção do `loc` dos objetos AC).
- **Escala** (`AircraftScaleTests`, pose de repouso do glb): envergadura 34,099 m (−0,00 %), comprimento 37,606 m
  (+0,10 %), bitola 7,588 m (−0,03 %), entre-eixos 12,525 m (−0,91 %); **altura 11,95–12,02 m contra 11,76 m (+1,6 %,
  dispensa conhecida**, backlog 08 §11). Olho = o da vista do FG (o DEP da Airbus fica pendente).
- **Formato e runtime**: `model.json` (partes, variantes, `attach` no bone da asa, `visible.cameraWithin`, lotes,
  `textureCompression: "bc"`), `cockpit.json` (§4.1, com `colour` nas lâmpadas), `visible`/`lookAt`/`part` nas animações,
  `ModelComposer`, lotes por material com paleta de nós em textura, `_LIGHTID` + buffer de 512 lâmpadas
  (`CockpitLamps`, `--lamp-test`), compressão BC1/BC3 na carga, cabine só a até 25 m.
- **Orçamentos** (GTX 1050 Ti, High, 1600×900, `--gpu-timing`): cabine **84 draws opacos + 10 de vidro por passe**
  (356 somando pré-passe, sombra e vetores) e **3,75 ms de GPU (opacos) + 0,94 ms (vidros) — acima de 1,5 ms**: custo por
  pixel do `Model.fx` sem early-Z (escreve `SV_Depth`), o mesmo do 737 (backlog 08 §11); exterior a 50 m **27 + 6 draws**
  (120 no total), 0,39 ms. Carga 2,9–3,1 s, **VRAM 233,6 MB** (texturas 190,8 MB, buffers 42,8 MB).
- **Testes**: `A320ModelTests` (partes e variantes, todo nó ligado existe e tem produtor, volumes de seleção com teto de
  110 sobreposições, light IDs únicos e presentes na geometria, *rig* = viga, olho), `ModelPartsTests` (look-at, duas
  barras, visibilidade, compressão BC), `AircraftScaleTests` (5 dimensões).
- **Fase 2 / outras frentes**: LODs e quantização, *picking* no runtime e ações C# (478 controles chamam Nasal), telas (E3),
  pinturas e materiais, cabine de passageiros e serviços, aerodinâmica e motores (A3), viga calibrada (S1). Lista medida no
  backlog 08 §11.

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | O modelo do pacote vira um **manifesto de partes** (`model.json`): célula externa, um motor por variante, cabine de comando, cabine de passageiros, efeitos e serviços; cada parte com *offsets*, escolha de variante e LOD por distância | Adotado do FG: composição modular, variantes ceo/neo × CFM/IAE/LEAP/PW sem duplicar a célula |
| 2 | A cabine de comando é um glTF próprio com LODs, desenhado só com a câmera dentro ou perto dela; o interior da célula externa fica oculto nesse caso | Adotado do FG; é o maior bloco de geometria (≈ 220 mil polígonos) |
| 3 | Os tipos de animação do FG são mapeados para `animations.json`, que ganha tipos de **interação** (pick, knob, slider) e de luz/spot | Declarativo, como no FG e no MSFS |
| 4 | Telas = superfícies de malha nomeadas, ligadas a *render targets* (E3) | Adotado do FG |
| 5 | Pinturas = troca de textura ou de material | Adotado do FG |
| 6 | **Não** copiar: materiais AC3D não PBR; um nó e uma chamada de desenho por objeto; variantes de malha para os ≈ 450 `select`; *picking* por triângulo | Ver §3: PBR com tangentes e texturas comprimidas; geometria estática fundida por material; instâncias; anunciadores por ID de luz no shader; volumes de *pick* gerados |
| 7 | Toda parte animada é dirigida por **variáveis do barramento vindas da física do WingSim**, nunca por *keyframes* gravados: `surfaces.*`, compressão e direção do trem, giro da roda pelo modelo de pneu, giro do fan pelo N1, translação do reversor, portas | A animação é consequência da simulação |
| 8 | O importador AC3D é **nosso** (Python, formato texto simples), sem o add-on externo do Blender | Controle e licença; o add-on antigo não acompanha o Blender 4.2+ |

## 1. Levantamento do A320 do FG (medido)

| Item | Valor |
|---|---|
| `Models/FlightDeck/res/fd_complete.ac` | 1 444 objetos, ≈ 220 mil polígonos, 24 texturas |
| `Models/Fuselage/res/A320-216.ac` | 174 objetos, ≈ 47 mil polígonos |
| `CFMLEAP1A.ac` (exemplo de motor) | 22 objetos, ≈ 13 mil polígonos |
| Texturas no pacote | 155, 85 MB |
| Tipos de animação no pacote | pick 497, select 452, translate 421, rotate 243, knob 101, material 55, spin 24, spot 23, locked-track 21, range só 2 |
| Só `a320.flightdeck.xml` (71 MB) | pick 482, select 402, translate 361, rotate 142, knob 101, material 33, spot 17; *bindings*: property-assign 837, **nasal 626**, set-tooltip 421, property-adjust 256, property-toggle 142, property-cycle 86; os `select` citam 659 objetos (≥ 152 com nome de lâmpada/anunciador; o resto exige inspeção) |
| Composição | a cabine é submodelo com *offsets* (`Models/A320-interior.xml:7-8`); variantes de motor em `.ac` separados, compostos por `Models/Fuselage/a320.cfm.xml`, `a320.cfm.leap.xml`, `a320.pw.xml`, `a320.v2500.xml`; pinturas em `Models/Liveries` |
| Instrumentos | `Models/Instruments/{PFD,ND,Upper-ECAM,Lower-ECAM,MCDU,DCDU,IESI,DRAIMS,BatteryVoltage}`: 43 SVG e o canvas em Nasal (E3) |
| Licença | GPL-2.0 (`README.copyright.md`); fontes de terceiros em `Fonts/` com licenças próprias (`Docs/THANKS.md`: `ECAMFontRegular.ttf` da FlyByWire Simulations sob GPL; `HoneywellMCDU*.ttf`, `Airbus7Seg.ttf`, `AirbusRMP.ttf` sem licença declarada → **verificar antes de distribuir**) |

O A320 do FG **não tem asa flexível**: "flex" no `A320-main.xml` é a temperatura FLEX de decolagem.

## 2. O que existe no WingSim

- Pipeline Blender (`tools/blender/common/*`):
  - normalização para o espaço do modelo (nariz na origem, −Y frente, +Z cima, −X asa direita);
  - partes e dobradiças (`hinges.py`, origem na dobradiça, X local ao longo dela, sinal = desdobramento natural);
  - rig da asa flexível e *skinning* (`rig.py`); PBR (`materials.py`);
  - exportação glTF (`export.py`);
  - verificação de reexportação (`glb_compare.py`); renders de conferência.
- Formato do pacote (`docs/AIRCRAFT_PACKAGES.md` §4-5):
  - `animations.json` com `rotate`, `translate`, `spin`, `clip`, `skeleton`;
  - um `model/model.glb` único; `materials.json`; `lights.json`.
- Runtime:
  - `Engine/Graphics/Models/GltfModelLoader`;
  - `Engine/Animation/PackageAnimator` (`Kind`, nó, `VarHandle`, escala, *offset*, eixo; `Apply` por quadro);
  - `Engine/Graphics/Lights/ExteriorLights`.
- Escala: `tests/WingSim.Tests/AircraftScaleTests.cs` (bloco `dimensions` obrigatório, ±1 %).

## 3. Organização do modelo no pacote

### 3.1 `model.json` (substitui o `model` único do `package.json`; o glb único continua aceito)

```jsonc
{
  "parts": [
    { "id": "airframe", "glb": "model/airframe.glb", "lod": [ { "glb": "model/airframe_lod1.glb", "beyondM": 150 },
                                                            { "glb": "model/airframe_lod2.glb", "beyondM": 600 } ] },
    { "id": "engine_L", "variant": "engine", "attach": { "node": "pylon_L", "offset": [0, 0, 0] } },
    { "id": "engine_R", "variant": "engine", "attach": { "node": "pylon_R" }, "mirror": true },
    { "id": "flightdeck", "glb": "model/flightdeck.glb", "offset": [0.0, -2.9, 0.4],
      "visible": "camera.in_cockpit_or_within_m(30)", "hides": ["airframe:interior_*"] },
    { "id": "cabin", "glb": "model/cabin.glb", "visible": "camera.inside_fuselage" },
    { "id": "services", "glb": "model/services.glb", "visible": "sim.on_ground_parked" }
  ],
  "variants": {
    "engine": { "cfm56":  "model/engine_cfm56.glb", "v2500": "model/engine_v2500.glb",
                "leap1a": "model/engine_leap1a.glb", "pw1100g": "model/engine_pw1100g.glb" }
  },
  "liveries": "liveries/*.json"     // cada pintura troca texturas ou parâmetros de material por nome
}
```

- A variante de aeronave (A320-214, -232, -251N, -271N) escolhe:
  - a variante de motor;
  - os componentes de motor do `flight_model.json`;
  - o FADEC importado (A2);
  - o som (E2).
- Num pacote único com `variants` no `package.json`, a carga compõe as partes.
- **LOD por distância** em cada parte (o FG quase não usa: `range` só 2 vezes).
  - Os LODs são gerados no Blender: decimação por erro na tela, mais a remoção de peças pequenas por tamanho
    angular.
  - Alvos:
    - célula externa: LOD0 ≤ 60 mil triângulos;
    - LOD1 ≈ 25 %;
    - LOD2 ≈ 6 %;
    - cabine: LOD0 completo; LOD1 (5–30 m, vista da janela por fora) só com painéis grandes e telas.

### 3.2 Geometria e materiais (o que **não** se copia do FG)

- **Materiais:**
  - AC3D (difuso/especular/emissivo/brilho) → glTF PBR metálico-rugoso pela classificação de papéis (como o
    estágio 4 do 737: pintura, metal, plástico do painel, vidro, borracha, tecido);
  - normais e tangentes geradas;
  - texturas convertidas para o formato comprimido do pipeline do Vulkan (BCn em KTX2 ou o equivalente que a frente
    Vulkan fixar), com mipmaps;
  - texturas de painel com o *gamma* e o *albedo* conferidos (painel cinza Airbus medido em foto de referência).
- **Malha:**
  - quantização (`KHR_mesh_quantization`: posições 16 bits por parte, normais e UV 8/16 bits); o loader ganha
    suporte;
  - a geometria **estática é fundida por material** em cada parte;
  - um nó separado só para o que se move (alavancas, botões giratórios, interruptores, *sidesticks*, pedais, roda de
    trim, telas).
- **Instâncias:** interruptores e botões repetidos (mesma malha) viram uma malha + uma lista de transformações por
  instância, desenhadas com instanciação.
- **Anunciadores sem chamadas extras:**
  - cada lâmpada do painel recebe um **ID de luz por vértice** (atributo glTF `_LIGHTID`);
  - o shader de cabine lê, num pequeno *buffer* por quadro, o estado de cada ID: luminância em cd/m², cor, e o
    teste de lâmpadas;
  - o *buffer* é preenchido pelo motor a partir do barramento, por um mapa declarado no pacote
    (`cockpit.json` → `annunciators`);
  - os ≈ 450 `select` de lâmpada viram IDs. Só os `select` que trocam geometria de verdade ficam como visibilidade de
    nó (classificação no relatório do conversor).
- **Picking:**
  - nada de raio contra triângulo;
  - cada controle ganha um **volume de pick** simples (caixa ou cápsula orientada), gerado na importação a partir do
    contorno do objeto do `pick`, com folga de 3 mm;
  - o motor testa raio contra volumes (dezenas por quadro, O(n) com descarte por painel).

### 3.3 Orçamentos (medidos depois da troca para Vulkan)

| Situação | Orçamento |
|---|---|
| Vista da cabine, cabine inteira | **≤ 300 chamadas de desenho** e **≤ 1,5 ms de GPU** numa GTX 1050 Ti no preset High (1600×900) |
| Exterior a 50 m | **≤ 60 chamadas de desenho** |
| Carga | tempo de carga da aeronave e VRAM de cada parte registrados no relatório de captura (`--benchmark`); meta inicial: ≤ 8 s a frio no disco do dono, VRAM total ≤ 600 MB no High [est, ajustar com a medida] |

## 4. Animações: FG → `animations.json`

| FG | WingSim | Observações |
|---|---|---|
| `rotate` (centro, eixo, `factor`, `offset-deg`, `interpolation`) | `rotate` com eixo do nó e `scale`/`offset`/`table` | o conversor move a origem do nó para o centro de rotação e alinha X local ao eixo (convenção de dobradiça) |
| `translate` | `translate` | idem |
| `spin` | `spin` | rpm de variável física (N1, roda pelo `gear.*.wheel_speed_mps`) |
| `select` | anunciador por ID de luz (lâmpadas) ou `visible` (geometria) | §3.2 |
| `material` (emissão, difuso por propriedade) | anunciador/ID ou `material` (parâmetro de material por variável) | luz de painel e retroiluminação por barra elétrica (A3) |
| `textranslate` | `uvOffset` (tambores, contadores mecânicos) | novo tipo |
| `locked-track` | `lookAt` entre dois nós (braços de torque do trem) | novo tipo |
| `spot`, `light` | `lights.json` (já existe; tipos `spot`/`point`) | luzes de cabine e de leitura entram no mesmo sistema |
| `range` | LOD do §3.1 | — |
| `pick` (`property-assign`, `-toggle`, `-adjust`, `-cycle`) | `cockpit.json` → controle com `kind` e `var` | §4.1 |
| `knob`, `slider` | `cockpit.json` → `knob`/`slider` | arrastar e roda do mouse; passo, limites, *wrap* |
| `pick` com `nasal` (626 *bindings*) | `cockpit.json` → `action` que chama um método nomeado de um script C# do pacote | o conversor gera a lista de ações; a lógica é reescrita em C# (A2 §2.5) |
| `billboard`, `noshadow`, `scale`, `timed`, `flash`, `dist-scale` | tratados no render (efeitos) ou ignorados com aviso | relatório |

Propriedades do FG → barramento: o **mesmo** `import/fg-property-map.json` e as mesmas regras da A2 §3.4. Uma
propriedade animada sem produtor no WingSim é erro no relatório.

### 4.1 `cockpit.json` (esquema de interação; o formato do pacote ganha)

```jsonc
{
  "controls": [
    { "id": "eng1_master", "node": "eng1_master_sw", "kind": "toggle", "var": "controls.engine.1.master",
      "values": [0, 1], "guard": "eng1_master_guard", "pick": { "box": [0.03, 0.02, 0.04] },
      "anim": { "rotate": { "axis": "local_x", "degPerUnit": 30 } }, "sound": "switch_heavy" },
    { "id": "baro_knob_capt", "node": "efis_baro_capt", "kind": "knob", "var": "instruments.capt.baro_hpa",
      "step": 1, "min": 745, "max": 1100, "pull": "instruments.capt.baro_std", "pick": { "capsule": [0.012, 0.02] } },
    { "id": "mcdu1_key_A", "kind": "button", "action": "Mcdu1.Key('A')", "pick": { "box": [0.012, 0.01, 0.004] } },
    { "id": "thr_lever_1", "kind": "lever", "var": "controls.throttle.1", "detents": "cockpit.thrustLevers" }
  ],
  "annunciators": [
    { "lightId": 17, "var": "lights.ovhd.eng1_fault", "color": "amber", "cdm2": 300, "dimVar": "lights.ann_dim" }
  ],
  "displays": [
    { "surface": "pfd_capt_screen", "size": [768, 768], "hz": 30, "script": "Pfd", "unit": 1, "cdm2": 350,
      "brightnessVar": "controls.displays.pfd_capt.brightness" }
  ],
  "eyePoints": { "captain": [-2.0, -0.53, 1.1], "fo": [-2.0, 0.53, 1.1] }   // modelo, m; ver §6
}
```

`kind` ∈ `button` (momentâneo), `toggle` (n posições), `guarded`, `rotary` (detentes), `knob` (contínuo, com puxar e
empurrar), `slider`, `lever` (detentes do pacote), `wheel` (roda de trim). Cada um com som (E2) e tooltip.

Interação no jogo:
- o raio do mouse (ou do controle de VR depois) contra os volumes de pick;
- clique, arrastar e roda;
- realce opcional do volume;
- as escritas vão ao barramento no início do próximo passo, junto com a entrada (A1).

## 5. Asa flexível no A320 convertido

- O conversor **acrescenta** um rig de asa com `skin` à célula externa, com o `common/rig.py`:
  - ossos ao longo do eixo elástico do `structure.beam` do A320 (S1), um por estação;
  - a asa de baixa resolução é bissectada em cada estação para dobrar suave, como no KC-135R;
  - pesos de *skin* por distância ao longo do eixo.
- Peças que **montam no osso**:
  - motores, pilones e naceles (todas as variantes, no mesmo osso);
  - spoilers, ailerons, flaps e slats: a dobradiça segue o osso na sua estação;
  - luzes da asa: `lights.json` `node` = osso, já suportado;
  - *sharklet*/cerca de ponta.
- Empenagem horizontal: o mesmo, se a viga `htail` da S1 existir.
- `animations.json`: `{ "skeleton": "wing_L", "source": "structure.wing_L" }`, como no 737.
- Teste `RigFollowsTheBeam` (S1): ossos = nós da viga a 1 mm.

## 6. Exatidão geométrica

- Validação contra o documento público da Airbus *A320 Aircraft Characteristics – Airport and Maintenance Planning*
  (seção 2, dimensões gerais). Estende o `AircraftScaleTests` com o bloco `dimensions` do A320:
  - envergadura (34,10 m com *fences*; 35,80 m com *sharklets*);
  - comprimento total (≈ 37,57 m);
  - altura (≈ 11,76 m, conforme a configuração do documento);
  - **bitola do trem** (≈ 7,59 m) e **distância entre eixos** (≈ 12,64 m);
  - números [verificar na revisão do documento usada], todos com ±1 %.
- Ponto de olho:
  - `cameras.cockpitEye` e `cockpit.json` `eyePoints` contra a posição de olho de projeto da Airbus (figura de
    visibilidade da cabine do mesmo documento ou do FCOM);
  - ±2 cm em x/z, simetria lateral ±1 cm;
  - teste `EyePointMatchesTheDesignEyePosition`.
- O conversor imprime as dimensões medidas contra as publicadas, como o estágio 1 atual.

## 7. Ferramenta

`tools/blender/fgconvert/` (scripts Python rodando no Blender headless; nada de `bpy` fora do Blender):

| Estágio | Arquivo | Faz |
|---|---|---|
| 0 | `fg_xml.py` | lê o XML de modelo do FG (includes `<model><path>`, `<offsets>`, animações, efeitos) → árvore de partes + lista de animações em JSON intermediário |
| 1 | `ac3d.py` (em `common/`) | importa `.ac` (objetos, superfícies, materiais, UV, `crease`) para `bmesh`, com as transformações do FG; FG usa x para trás, y à direita, z para cima → convertido para o espaço do modelo do WingSim |
| 2 | `stage_parts.py` | nós móveis com dobradiça (das animações `rotate`/`translate`: centro e eixo), fusão estática por material, classificação de `select` (luz × geometria), IDs de luz, volumes de pick, instâncias |
| 3 | `stage_materials.py` | papéis PBR, texturas, compressão |
| 4 | `stage_rig.py` | rig de asa (§5) |
| 5 | `stage_lod_export.py` | LODs, exportação por parte, `model.json`, `animations.json`, `cockpit.json`, relatório `CONVERT.md` (contagens, desenhos estimados por vista, propriedades sem produtor, *bindings* Nasal pendentes) |

`tools/blender/a320/build.sh` roda tudo para as quatro variantes. Os intermediários vão para
`assets/aircraft/a320/work/` (ignorados pelo git). `PREVIEW=1` gera os renders de conferência e `glb_compare.py`
garante que a reexportação mantém nós, rig e limites.

## 8. Testes e aceite

| Teste | Aceite |
|---|---|
| `A320DimensionsMatchAirbusAc` (`AircraftScaleTests`) | 5 dimensões ±1 % |
| `EyePointMatchesTheDesignEyePosition` | ±2 cm |
| `EveryAnimatedNodeHasABusProducer` | nenhuma variável de `animations.json`/`cockpit.json` sem produtor (carga do pacote) |
| `CockpitPickVolumesCoverEveryControl` | cada controle com volume; nenhum volume sobreposto além de 5 mm entre controles vizinhos |
| `AnnunciatorIdsAreUnique` | IDs únicos; cada ID com variável |
| `FlightdeckDrawCalls` (captura `--benchmark cockpit`) | ≤ 300 chamadas, ≤ 1,5 ms GPU (High, 1050 Ti) |
| `ExteriorDrawCallsAt50m` (captura) | ≤ 60 chamadas |
| `RigFollowsTheBeam` | S1 |
| `ConversionIsReproducible` (`glb_compare.py`) | duas conversões iguais em nós, rig e limites |

## 9. Prioridade, custo, arquivos

- **Prioridade:** a primeira frente visual do A320 depois da troca para Vulkan. O conversor de geometria pode
  começar antes (Blender headless, sem GPU do jogo), respeitando o lock de carga da máquina (`CLAUDE.md`).
- **Esforço:**
  - importador AC3D + XML ~1 semana;
  - partes, materiais, LOD ~2 semanas;
  - cabine (pick, IDs, `cockpit.json`) ~1,5 semana;
  - rig ~3 dias;
  - runtime (§10) ~2 semanas.
- **Custo de execução:** §3.3.

## 10. O que muda no formato e no runtime

| Onde | Mudança |
|---|---|
| `src/WingSim.Packages` | `ModelManifest` (`model.json`), `CockpitDocument` (`cockpit.json`: controles, anunciadores, telas, pontos de olho), variantes e pinturas; validação de variáveis na carga |
| `src/WingSim.Engine/Graphics/Models` | composição de partes com *offsets* e variantes; LOD por parte; quantização; instâncias; atributo `_LIGHTID` e *buffer* de anunciadores; visibilidade da cabine por câmera |
| `src/WingSim.Engine/Animation/PackageAnimator.cs` | tipos `uvOffset`, `lookAt`, `visible`, `material`; leitura de `cockpit.json` para animar controles |
| `src/WingSim.Engine/Input` | *picking* por volumes, arrastar/roda, ações nomeadas para scripts |
| `src/WingSim.Sdk/Scripting` | ações de cabine: um script pode expor métodos chamados pelo `cockpit.json` (`[CockpitAction]`) |
| `tools/blender/common/ac3d.py`, `tools/blender/fgconvert/`, `tools/blender/a320/` | novos |
| documentos | `docs/AIRCRAFT_PACKAGES.md` (§4 animações, novos `model.json`/`cockpit.json`), `tools/blender/README.md`, `docs/CODEMAP.md`, `CREDITS.md` (A320 do FG: GPL-2.0, autores; fontes) |

## 11. Fase 2: janelas da cabine e de passageiros vistas de fora

**Relato do dono (2026-10-14):** vistas de fora, as janelas do A320 são transparentes: atravessa-se a fuselagem com
o olhar. A fase 1 não cobre isso (os §3.1 e §3.2 só preveem a cabine de comando escondida por distância e um LOD1 de
"vista da janela por fora").

### 11.1 Causa (medida no código)

- A cabine de comando só é desenhada com a câmera a até 25 m (`data/aircraft/a320-214/model/model.json`,
  `"visible": { "cameraWithin": 25.0 }`; `Engine/Graphics/Models/ModelInstance.cs:105-118`, `UpdatePartVisibility`
  esconde a parte inteira além da distância). Além de 25 m, pelas janelas da cabine vê-se o que está atrás.
- O interior da fuselagem da célula é uma casca de face única: de dentro para fora a face é descartada, então pelas
  janelas de passageiros vê-se o céu ou o chão do outro lado.
- O vidro é *premultiplied* com opacidade mínima de 0,12 (`tools/blender/fgconvert/stage_materials.py:90-92`) e a
  cobertura cresce com Fresnel (`src/WingSim.Shaders/Passes/Model.fx:313-338`, `PS_Glass`): o próprio comentário do
  shader diz que `BaseColor.a` representa "o interior escuro não modelado atrás"; com 88 % de transmissão e nada
  atrás, a janela fica transparente.

### 11.2 Correção

| Item | Solução | Orçamento |
|---|---|---|
| Cabine de comando além de 25 m | **LODs da cabine em vez de esconder**: LOD1 (5–60 m) com painéis, telas apagadas/acesas, assentos e pilotos como volumes simples, só o que se vê pelas janelas; LOD2 (60–300 m) casca escura do *cockpit* com a silhueta do painel; além de 300 m, o LOD2 da célula (§3.1) com o vidro opaco escuro. O `visible.cameraWithin` vira `lod: [{ beyondM: 5 }, { beyondM: 60 }, { beyondM: 300 }]` no `model.json` | LOD1 ≤ 8 mil triângulos, LOD2 ≤ 500; ≤ 4 *draws* |
| Janelas de passageiros | **casca escura de cabine** atrás das janelas: um tubo interno de face dupla (ou de face voltada para fora) com material escuro de baixa refletância (albedo 0,05–0,1, rugoso) e, à noite, emissão de cabine iluminada pelo estado das luzes de cabine (`lights.cabin`, A3); opcional: cartão de interior com fileiras de assentos em paralaxe (*interior mapping*) na fase 3 | ≤ 1 *draw*, ≤ 2 mil triângulos |
| Vidro | **Fresnel físico** (n = 1,52; reflexão de ~4 % na normal, total no rasante) + transmissão pelo que está atrás (agora sempre há algo atrás); a opacidade mínima de 0,12 do conversor sai: a "escuridão do interior" passa a ser geometria, não opacidade | sem custo novo |
| Interior visto de perto (< 5 m, *walkaround*) | cabine completa (LOD0), como hoje | orçamento do §3.3 |

### 11.3 Aceite

| Teste | Aceite |
|---|---|
| `NoSeeThroughWindowsFromOutside` (captura, `tools/parity`) | vistas externas a 30, 60, 150 e 500 m, de lado, de frente e de 3/4 traseiro, dia e noite: nenhuma janela mostra céu ou chão do outro lado (máscara das janelas: luminância e cor iguais às da casca/painel esperados, sem pixels de céu; a comparação usa uma imagem com as janelas pintadas de opaco como referência de silhueta) |
| `CockpitLodTransitionsAreInvisible` | sem salto visível na troca de LOD (métrica de pipoco do `TemporalStability` abaixo do limiar) a 5, 60 e 300 m |
| `ExteriorGpuCost` | exterior a 50 m: ≤ 60 *draws* (orçamento do §3.3) e acréscimo de GPU ≤ 0,1 ms sobre a fase 1 (GTX 1050 Ti, High, 1600×900, `--gpu-timing`) |
| `GlassFresnel` | reflexão do vidro na normal 4 % ±0,5 % e > 50 % a 80° de incidência (teste de shader/matemática) |

### 11.4 Arquivos

`tools/blender/fgconvert/` (LODs da cabine, casca interna gerada da seção da fuselagem, opacidade do vidro),
`data/aircraft/a320-214/model/model.json` (LODs), `Engine/Graphics/Models/ModelComposer.cs`/`ModelInstance.cs` (LOD
por parte em vez de visibilidade por distância), `src/WingSim.Shaders/Passes/Model.fx` (`PS_Glass` com Fresnel e sem a
opacidade de interior), pesquisa 08 §11 (linha nova).
