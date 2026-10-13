# Pacotes de aeronave

O núcleo do simulador **não conhece nenhuma aeronave**. Cada veículo (jato, monomotor, caça,
helicóptero, balão, planador) é um **pacote** autocontido, com dados, modelo 3D e scripts. Uma
aeronave nova não deve exigir mudar o código do simulador. No máximo, um tipo novo de *componente*
físico, como "rotor" ou "envelope de gás", que a partir daí serve para qualquer pacote.

## Referência: como os simuladores comerciais fazem

| Simulador | Física | Lógica / sistemas | Animação |
|-----------|--------|-------------------|----------|
| MSFS 2020/2024 | `flight_model.cfg`, `engines.cfg` (tabelas e coeficientes) | XML "ModelBehaviors", JS/HTML (painéis), WASM C++ | clips glTF dirigidos por SimVars (0–100%) |
| X-Plane | `.acf` (geometria e blade element, gerado pelo Plane Maker) | plugins C/C++/Lua lendo e escrevendo *datarefs* | `.obj` com animações ligadas a datarefs |
| JSBSim / FlightGear | XML de componentes (aero, propulsão, FCS) | sistemas em XML, Nasal | XML ligado à *property tree* |

O ponto em comum é um **barramento de variáveis** (SimVars, datarefs, property tree) que desacopla a
física, os sistemas, a animação, os instrumentos e o som. O WingSim adota o mesmo princípio.

## Estrutura de um pacote

```
data/aircraft/b737-max8/
├── package.json          manifesto: id, nome, categoria, fabricante, arquivos de entrada, partidas, cabine, câmeras, HUD (seção 8), dimensões publicadas (seção 10)
├── thumbnail.png         (opcional) miniatura 16:9 da tela de seleção
├── model/model.glb       malha com nós nomeados, armature (asa flexível) e clips de animação
├── model/materials.json  (opcional) texturas soltas e ajustes de material sobre o glb (seção 6)
├── flight_model.json     componentes físicos: massa, superfícies aero, motores, trem, estrutura
├── variables.json        variáveis próprias do pacote (além das padrão)
├── animations.json       ligação nó/clip ← expressão de variáveis
├── lights.json           (opcional) luzes externas: posição, cor, candelas, distribuição, flash (seção 7)
├── performance.json      (opcional) dados de desempenho de decolagem do "AFM" (seção 11)
├── scripts/*.cs          sistemas: flaps, hidráulica, elétrica, FBW, autopiloto…
├── sounds/  panels/  liveries/
└── CREDITS.md
```

## 1. Barramento de variáveis (`VariableBus`)

- Variáveis tipadas, com unidade e nome hierárquico: `controls.flaps.lever`, `surfaces.aileron.L.deg`,
  `engines[0].n1_pct`, `gear.nose.compression_m`.
- Os nomes são resolvidos para um **handle inteiro** uma única vez, na carga. Em runtime, ler ou
  escrever é um acesso a array (SoA de `double`), sem dicionário nem alocação.
- Cada variável tem um **dono** (componente ou script); os demais só leem. Isso torna o fluxo de
  dados explícito e permite paralelizar no futuro.
- Ferramenta de debug: inspetor ao vivo de variáveis (equivalente ao DataRefTool do X-Plane).

## 2. Componentes físicos (data-driven)

`flight_model.json` lista componentes. Cada `type` é registrado no `ComponentRegistry`:

| `type`                | Uso                                                        |
|-----------------------|------------------------------------------------------------|
| `aero.surface`        | asa, empenagem ou winglet por faixas, com superfícies de controle |
| `aero.body`           | fuselagem e naceles (arrasto cruzado, momento de Munk)     |
| `propulsion.turbofan` | N1/N2, tração vs Mach/altitude, EGT, consumo, reversor     |
| `propulsion.propeller` | hélice: mapas BEMT, governador, beta/reverso, embandeiramento, P-factor, esteira (seção 9) |
| `propulsion.turboshaft` | turboélice de eixo único (T56): ciclo Brayton calibrado, TIT, partida, NTS, autofeather |
| `propulsion.piston`   | motor a pistão sobrealimentado (R-4360): MAP, compressor de 2 velocidades, turbo, mistura, aquecimento do carburador |
| `gear.strut`          | trem de pouso: amortecedor, pneus, freios, direção, retração |
| `contact.points`      | pontos de colisão da célula (cauda, naceles, pontas de asa) e o relatório de toque |
| `structure.beam`      | asa flexível (modos de flexão e torção → bones)            |

Esses nove tipos são os registrados hoje (`ComponentRegistry` do FDM). Massa, CG e tanques não são componentes: ficam
no bloco `mass` do `flight_model.json` (`MassModel`). Tipos planejados, ainda **não implementados**:
`propulsion.turbojet` (pós-combustor), `rotor` (helicóptero), `buoyancy.envelope` (balões e dirigíveis), `float`
(flutuadores) e `aero.coefficients` (incrementos por tabela); ver `docs/research/10-jsbsim-parity.md`. O formato dos
demais arquivos do pacote (manifesto, variáveis, animações, luzes, desempenho) é lido pelo projeto `WingSim.Packages`.

Os componentes **leem e escrevem variáveis**. Um aileron, por exemplo, lê
`surfaces.aileron.L.deg` (escrita pelo sistema de comandos) e publica `aero.wing.L.lift_n`.

### 2.1 `propulsion.turbofan`: reversor e tração *flat-rated* (opcionais)

**Reversor:** sem `reverserVar` (ou com o valor vazio) o motor não tem reversor; `engines.N.reverser_pct`
fica em 0. Pacotes que usavam uma alavanca "fantasma" com `reverserEfficiency: 0` continuam funcionando.

Sem o bloco `rating`, o motor usa o modelo antigo: manete toda à frente = `maxN1`, e a tração cai com a
densidade (`σ^densityExponent`). Um dia quente custa tração imediatamente, o que **não** é o que um turbofan
moderno faz. Os pacotes antigos continuam funcionando sem mudança.

Com `"rating": { … }` (todos os campos são opcionais; `"rating": {}` já liga o modelo), o motor passa a ser
descrito em **parâmetros corrigidos** e a FADEC/EEC calcula o N1 como na aeronave real:

- tração = `ratedThrust` · δ · f(N1c) · (1 − `machLinear`·M + `machQuadratic`·M²), com N1c = N1/√θ_t2 e
  θ_t2 calculado com a temperatura virtual (a umidade reduz um pouco o N1 corrigido e a tração);
- manete toda à frente = tração de decolagem plena para as condições. O N1 corrigido de cada *rating* é
  constante até o *corner point* ISA + `flatRatedIsaDeviation` (tração "plana"); acima dele a tração cai
  `hotDayThrustLapse` por kelvin (limite de EGT). O N1 corrigido sobe `correctedN1PerKft` % por 1 000 ft de
  altitude-pressão (isso define o lapso de decolagem com δ) e é limitado a `maxCorrectedN1`; o N1 físico é
  limitado a `maxN1` (a *red line* do TCDS);
- `takeoffCorrectedN1`, `continuousCorrectedN1` e `climbCorrectedN1` são os N1 corrigidos dos *ratings* TO,
  CON (MCT) e CLB ao nível do mar; com 100 em TO, `ratedThrust` é a tração estática certificada;
- entradas opcionais no barramento: `ratingModeVar` (0 TO, 1 CLB, 2 CON, 3 GA; vazio = TO no solo, CLB no
  ar), `assumedTemperatureVar` (°C, método da temperatura assumida, redução limitada a
  `maxAssumedTemperatureReduction`, 25 % pela AC 25-13) e `derateVar` (fração de *derate* fixo);
- saídas: `engines.N.n1_limit_pct` (N1 de referência do *rating* selecionado, o que o FMC mostra),
  `engines.N.n1_max_pct` (N1 da manete toda à frente), `engines.N.n1_corrected_pct` e
  `engines.N.rating_mode`. Um *autothrottle* usa `TurbofanComponent.ThrottleForN1(n1)` para pôr a manete no
  N1 de referência.

| campo | padrão | significado |
|---|---|---|
| `flatRatedIsaDeviation` | 15 K | *corner point* (LEAP-1B, CFM56-7B: ISA+15 = 30 °C ao nível do mar) |
| `hotDayThrustLapse` | 0,01 /K | perda de tração acima do *corner* |
| `takeoffCorrectedN1` | 100 % | N1c de decolagem ao nível do mar |
| `continuousCorrectedN1` | 99 % | N1c de MCT |
| `climbCorrectedN1` | 96 % | N1c de CLB |
| `correctedN1PerKft` | 0,25 %/1000 ft | subida do N1c com a altitude-pressão |
| `maxCorrectedN1` | 103 % | limite aerodinâmico do fan (define a tração de CLB em cruzeiro: ≈ 0,20 T0 em FL350 M0,78) |
| `maxAssumedTemperatureReduction` | 0,25 | redução máxima por temperatura assumida |

Os valores do 737 MAX 8 e a validação contra a Boeing estão em `docs/research/07-desempenho.md`.

## 3. Scripts (C# por pacote)

- Os arquivos `scripts/*.cs` são compilados **na carga** com Roslyn, num `AssemblyLoadContext`
  coletável. Têm velocidade de JIT, debugger no Rider/VS e **hot-reload** durante o desenvolvimento.
- A API é estável, num assembly próprio: `WingSim.Sdk`.

  ```csharp
  using WingSim.Sdk.Scripting;

  public sealed class FlapSystem : AircraftScript
  {
      private VarRef _lever, _flapL, _flapR;

      // Declara e resolve variáveis; o barramento ainda aceita registros. O contexto é a propriedade Context.
      public override void OnLoad()
      {
          _lever = Context.GetVar("controls.flaps.lever");
          _flapL = Context.DefineVar("surfaces.flap.L.deg", "deg");
          _flapR = Context.DefineVar("surfaces.flap.R.deg", "deg");
      }

      // Passo fixo (240 Hz), determinístico, sem alocação.
      public override void OnSimulate(double dt) { ... }
  }
  ```
- Ciclo de vida (`WingSim.Sdk/Scripting/AircraftScript.cs`): `OnLoad` (registrar e resolver variáveis),
  `OnStart` (barramento congelado), `OnSimulate(dt)` (passo fixo, antes da física) e `OnFrame(dt)` (taxa de
  render: só efeitos visuais). Não há `OnEvent`: botões e comandos chegam como variáveis.
- **Por que C# e não Lua:** mesma linguagem do motor, sem fronteira de interop, tipagem e
  ferramentas completas. O custo é não ter sandbox. Pacotes são código confiável, assim como plugins
  do X-Plane e WASM do MSFS.

## 4. Animação (declarativa)

`animations.json` liga o modelo às variáveis, sem código:

```jsonc
[
  // Rotação simples na dobradiça (o eixo vem da orientação do nó no glTF).
  { "node": "aileron_L", "rotate": { "axis": "local_x", "var": "surfaces.aileron.L.deg" } },

  // Clip glTF criado no Blender e "raspado" por variável (o padrão do MSFS):
  // movimento complexo (trilhos de flap, slats, retração do trem) é desenhado no Blender.
  { "clip": "flap_L", "time": "surfaces.flap.L.pct" },
  { "clip": "gear_main_L_retract", "time": "gear.main.L.position" },

  // Rotação contínua (fan com N1).
  { "node": "fan_L", "spin": { "axis": "local_y", "rpm": "engines[0].n1_rpm" } },

  // Translação (amortecedor do trem).
  { "node": "strut_lower_main_L", "translate": { "axis": "local_z", "var": "gear.main.L.compression_m" } },

  // Deformação da asa: bones dirigidos pelo componente structure.beam.
  { "skeleton": "wing_L", "source": "structure.wing_L" }
]
```

## 5. Convenções do modelo (glTF)

- Origem no nariz, sobre a linha de centro da fuselagem. Metros, escala real.
- No Blender: −Y = frente, +Z = cima, −X = asa direita. O exportador glTF converte para Y-up, +Z-frente.
- Nós móveis têm a **origem na dobradiça** e o **eixo X local ao longo da dobradiça**
  (de dentro para fora), então "girar N graus" é sempre `rotate local_x`.
- Nomes padronizados: `wing_L`, `slat_L1..4`, `krueger_L1..2`, `spoiler_L1..6`, `flap_L_in/out`,
  `aileron_L`, `elevator_L`, `rudder`, `stabilizer`, `fan_L`, `reverser_L`, `gear_nose`,
  `strut_lower_nose`, `wheel_nose_1`, `door_nose_L`…
- Peças de um lado só levam sufixo `_L`/`_R`. Nunca se usam "left"/"right" por extenso.

## 6. Materiais e texturas

O renderer lê o material **metallic-roughness do glTF 2.0** completo: baseColor, metallicRoughness
(G = rugosidade, B = metálico), normal (espaço tangente, convenção OpenGL), occlusion (R, só na luz
indireta) e emissive, com seus fatores, `alphaMode` (`MASK` recorta e projeta sombra recortada,
`BLEND` vai para o passe de vidro), `doubleSided`, os dois conjuntos de UV, `KHR_texture_transform`
e `KHR_materials_emissive_strength`. Sem `TANGENT`, as tangentes são geradas na carga (construção
MikkTSpace). As texturas embutidas são decodificadas e ganham mipmaps na CPU (cor média em luz
linear; o alfa do normal map guarda a variância das normais para o anti-aliasing especular).

Unidade do emissive: emissive 1 (fator × textura × strength) = **500 cd/m²**
(`GltfLoadOptions.EmissiveLuminance`), o brilho de uma janela iluminada ou de um display.
Luzes fortes usam `KHR_materials_emissive_strength` (ou `emissiveStrength` abaixo).

### `model/materials.json`: texturas soltas sem reexportar o glb

Como no MSFS, o modder pode trocar ou acrescentar texturas deixando arquivos PNG/JPEG ao lado do
modelo. O arquivo é opcional e vale para qualquer glb (inclusive no visualizador `--model`). Cada
chave é o **nome do material no glTF**; caminhos são relativos à pasta do `materials.json`.

```jsonc
{
  "materials": {
    "paint_ffffff": {
      // pasta + nome-base: resolve tex/fuselage_albedo.png, tex/fuselage_n.png, tex/fuselage_r.png …
      "textures": "tex/fuselage",
      // arquivos explícitos por slot têm prioridade sobre os resolvidos por sufixo
      "normal": "tex/fuselage_normal_baked.png",
      "normalConvention": "directx",          // "opengl" (padrão) ou "directx" (inverte o verde)
      "texCoord": 0,                           // conjunto de UV das texturas soltas (0 ou 1)
      "transform": { "offset": [0, 0], "scale": [1, 1], "rotation": 0 },  // graus
      // fatores (multiplicam a textura do slot)
      "baseColorFactor": [1, 1, 1, 1],
      "metallicFactor": 0, "roughnessFactor": 1,
      "emissiveFactor": [1, 1, 1], "emissiveStrength": 20,
      "normalScale": 1, "occlusionStrength": 1,
      "alphaMode": "MASK", "alphaCutoff": 0.5, "doubleSided": true,
      // relevo com parallax occlusion mapping; só quando há mapa de altura
      "parallax": { "scale": 0.01, "steps": 12 }
    }
  }
}
```

Sufixos reconhecidos (sem distinção de maiúsculas, `<base>_<sufixo>.png|jpg|jpeg`):

| Sufixo | Slot | Espaço |
|--------|------|--------|
| `_albedo` `_basecolor` `_color` `_diff` | base color | sRGB |
| `_n` `_normal` `_normalgl` | normal (OpenGL, +Y para cima) | linear |
| `_normaldx` | normal DirectX (o verde é invertido na carga) | linear |
| `_r` `_rough` `_roughness` | rugosidade | linear |
| `_m` `_metal` `_metallic` | metálico | linear |
| `_ao` `_occlusion` | oclusão ambiente | linear |
| `_orm` `_arm` | empacotado: R = AO, G = rugosidade, B = metálico | linear |
| `_e` `_emissive` | emissive | sRGB |
| `_h` `_height` `_disp` `_displacement` | altura (branco = alto) para parallax | linear |
| `_opacity` `_alpha` | opacidade (vai para o alfa da base color) | linear |

Regras:

- **Uma textura solta define o valor do slot:** o fator glTF correspondente volta a 1 (como os
  exportadores escrevem para slots com textura), a menos que o `materials.json` defina o fator.
  O emissive solto passa a fator 1, então brilha mesmo se o glb tinha emissive preto.
- **AO, rugosidade e metálico separados viram uma textura ORM** na carga (um único acesso no shader).
  Cada mapa substitui um canal (R, G, B) da base: o `_orm` solto, senão a textura metallicRoughness do
  glb. Mapas em cinza usam o canal R; tamanhos diferentes são reamostrados para o da base.
  Quando há AO solto ou `_orm`, essa mesma textura vira a de oclusão.
- **`_opacity`** substitui o alfa da base color e transforma um material `OPAQUE` em `MASK`.
- **`normalConvention: "directx"` sem `normal` solto** inverte o verde do normal map embutido no glb,
  para corrigir assets cuja tangente e normal map discordam.
- **Parallax** (`_h` + `"parallax"`): `scale` é a profundidade do relevo em unidades de UV do conjunto
  usado; o efeito some suavemente em ângulos rasantes e com a distância (sem buracos na silhueta).
  Em aeronave normalmente basta o normal map; o relevo serve sobretudo para superfícies de solo.
  Função reutilizável: `ParallaxOcclusionUv` em `Content/Shaders/Material.fxh`.
- Nomes de material inexistentes e arquivos ausentes geram aviso no console, sem interromper a carga.

Cena de teste: `python3 -I tools/materials/make_pom_demo.py` gera um piso de pavers com
`_albedo/_h/_n/_r/_ao` e `materials.json`; veja com
`dotnet run --project src/WingSim.Game -- --model assets/test/pom-demo/work/scene.glb --orbit 150,35,7`.

## 7. Luzes externas (`lights.json`)

Opcional, declarado no manifesto (`"lights": "lights.json"`). Cada luz é uma fonte fotométrica: o
renderer desenha a própria lâmpada (um sprite HDR com o brilho físico I·T/d², que vira ofuscamento no
bloom) e a usa para iluminar a fuselagem, as asas e a pista (orçamento de 12 luzes em `ShadeSurface`,
as mais importantes do quadro). Nada disso é específico do 737: é só dado.

```jsonc
{
  "lights": [
    {
      "name": "nav.red",              // único
      "type": "point",                // point (tabelas), spot (feixe) ou flash (pontual piscante)
      "var": "lights.nav",            // variável que liga: 0 desligada, 1 intensidade total (entre = dimmer)
      "position": [16.90, 23.23, 0.24], // espaço do modelo, eixos do Blender: +X asa esquerda, +Y para trás, +Z para cima (m)
      "direction": [0, -1, 0],        // eixo óptico (az/el 0 das tabelas); padrão: para frente
      "up": [0, 0, 1],                // "cima" do referencial da luz; padrão: +Z
      "node": "wing_L_11",            // (opcional) nó/bone que a luz acompanha: trem, flape, asa flexível
      "color": "aviation-red",        // aviation-red | aviation-green | aviation-white | white
      "cct": 5000,                    // (white/aviation-white) temperatura de cor, K
      "chromaticity": [0.70, 0.299],  // (opcional) xy CIE 1931, sobrepõe "color"
      "intensity": 80,                // candelas de pico (pico instantâneo para flash)
      "radius": 0.03,                 // raio da lente, m: tamanho aparente de perto e luminância
      // Distribuição tabelada (point/flash): [ângulo °, fator], linear entre pontos, 0 fora da tabela.
      "horizontal": [[-110, 0.12], [-10, 0.75], [0, 1], [10, 0.12]], // azimute, positivo à direita da luz
      "vertical": [[-90, 0.08], [0, 1], [90, 0.08]],                 // elevação, positiva para cima
      // ou um feixe simétrico (spot): núcleo + espalhamento, cortado pela carcaça
      "beam": { "fwhm": 11, "spill": 0.01, "spillFwhm": 30, "cutoff": 60 },
      // flash: pulsos por minuto, duração (s), quantidade por ciclo, intervalo, fase (fração do ciclo), rampa
      "flash": { "perMinute": 50, "pulse": 0.08, "count": 1, "gap": 0.1, "phase": 0, "rise": 0.005 },
      // lente que brilha: pela chave wingsim_light do material (extras do glTF) ou pelo nome do material
      "lens": { "light": "nav_left", "node": "wing_L" },
      // "sombra" barata: superfícies atrás deste plano não recebem a luz (a superfície onde a lâmpada
      // está montada, a asa que ela ilumina por cima); a câmera atrás dele não vê a lâmpada
      "shadowPlane": { "point": [0, 38, 0], "normal": [1, 0, 0] }
    }
  ]
}
```

Regras e unidades:

- **Cores aeronáuticas** (FAR 25.1397 / SAE AS8037): vermelho, verde e branco são regiões do
  diagrama CIE; os presets ficam dentro delas (testado). Vermelho e verde aeronáuticos estão fora do
  gamut sRGB e são recortados mantendo a luminância.
- **Intensidade e distribuição:** luzes de posição e anticolisão seguem os mínimos da FAR 25.1391/1393
  (40/30/5 cd por setor, fatores verticais), os limites de sobreposição da 25.1389(b)(3) e a 25.1401
  (anticolisão: 40–100 flashes/min, intensidade efetiva ≥ 400 cd em 360° até ±75°, Blondel–Rey
  Ie = ∫I dt / (0,2 + t₂ − t₁)). `tests/WingSim.Tests/ExteriorLightTests.cs` verifica o pacote do 737
  contra essas tabelas; um pacote novo pode copiar o teste. Pouso, táxi, turnoff, logo e asa usam dados
  de lâmpadas reais (pouso LED ≈ 400 kcd com feixe de 11°).
- **Flash:** o nível é a média exata do pulso no intervalo do quadro, então um flash de xenônio de 1 ms
  aparece num quadro com toda a energia, a qualquer taxa de quadros.
- **Interlocks** ficam em scripts: o 737 alimenta a luz de táxi por `lights.taxi.lamp`
  (`scripts/ExteriorLights.cs`: interruptor E trem do nariz baixado e travado).
- **Lentes com `wingsim_light`:** materiais do glb com a chave `wingsim_light` nos extras (o pipeline do
  Blender marca `nav_left`, `nav_right`, `nav_tail`, `beacon`) têm o emissive *controlado pelas luzes*:
  o brilho autorado (emissive do material) vira o aspecto "ligada" e é multiplicado pelo interruptor e
  pelo flash; com a luz desligada a lente fica apagada. Lentes referenciadas por `material` (sem a chave)
  somam o brilho ao emissive próprio. Em ambos os casos soma-se a luminância da lâmpada vista da câmera,
  I(θ) / (π r²). `node` restringe a um nó (o mesmo material nas duas pontas de asa); sem `node`, vale para
  todos os nós que usam o material.
- **Interruptores padrão** (`WingSim.Simulation.ExteriorLightSwitches`): `lights.nav`, `lights.strobe`,
  `lights.beacon`, `lights.landing.L/R`, `lights.turnoff.L/R`, `lights.taxi`, `lights.logo`,
  `lights.wing`. O pacote declara os que tem em `variables.json`; o teclado (L pouso, Shift+L todas,
  N navegação, Shift+N strobe, K beacon, J táxi, U turnoff, O logo, I asa) e os presets de início
  (pista/aproximação: tudo de decolagem ligado; cruzeiro: navegação, strobe e beacon) ignoram os
  ausentes.
- Nós, materiais de lente e variáveis inexistentes: as variáveis são validadas na carga (erro); nós e
  lentes ausentes geram aviso no console.

Para conferir: `--time 23:00 --orbit 30,10,40`; `--set lights.landing.L=0,...` liga/desliga;
`--lights-clock 0.03` fixa o instante do flash numa captura (`--date 2026-10-10` = lua nova);
`--lighting nolocal` desliga a iluminação local (só os sprites).

## 8. Cabine, câmeras, HUD e partidas (`package.json`)

O motor não conhece nenhum tipo de aeronave: o teclado/joystick (`FlightInput`), o HUD de texto
(`FlightDataHud`) e as câmeras leem do manifesto o que muda de um tipo para outro. Todas as seções são
opcionais; sem elas valem os padrões abaixo. Campos desconhecidos são erro de carga (como no resto do
manifesto), assim como valores inválidos (`AircraftPackage.ValidateManifest`).

```jsonc
"cockpit": {
  "engines": 4,                    // manetes: controls.throttle.N / controls.reverser.N, N = 1..engines
  "flapDetents": ["UP","1","2","5","10","15","25","30","40"],  // nomes; índice = posição de controls.flaps.lever
  "speedbrake": true,              // tem alavanca de speedbrake (controls.speedbrake.lever)
  "speedbrakeArm": true,           // (opcional) detent ARMED (lever = −1): os scripts levantam a alavanca no toque
  "trimUnit": "u",                 // rótulo ao lado de controls.stab_trim no HUD
  "trimRange": [0, 17],            // (extra, opcional) batentes do compensador nas teclas Home/End
  "trimRate": 0.3,                 // (extra, opcional) velocidade do compensador, unidades/s
  "rudderTrimRange": 16,           // (opcional) trim de leme ±16 unidades (controls.rudder_trim); Ctrl+Z/Ctrl+X, Ctrl+C centra
  "rudderTrimRate": 2.0            // (opcional) unidades/s com a tecla segurada
},
"dimensions": {                    // dimensões publicadas, m (obrigatório para os testes de escala, seção 10)
  "span": 35.92, "length": 39.52, "height": 12.29,
  "source": "Boeing D6-38A004"
},
"cameras": {
  "cockpitEye": [-3.3, -0.55, -0.6],  // olho do piloto, eixos do corpo (X frente, Y direita, Z baixo) a partir do nariz, m
  "chaseDistance": 60, "tailDistance": 45,   // (opcionais) os pacotes incluídos deixam as distâncias para a lei de enquadramento
  "orbitDistance": 70
},
"hud": [                           // instrumentos de motor do HUD, um valor por motor ({n} = 1..engines)
  { "label": "N1",  "var": "engines.{n}.n1_pct",   "format": "0.0", "unit": "%" },
  { "label": "THR", "var": "engines.{n}.thrust_n", "format": "0.0", "unit": "kN", "scale": 0.001, "total": true },
  { "label": "FF",  "var": "engines.{n}.ff_kgph",  "format": "0",   "unit": "kg/h", "total": true }
],
"startConditions": {               // condições das partidas em voo (R / Shift+R / --start)
  "approach": { "distanceNm": 10, "glidePathDeg": 3, "kcas": 145 },
  "cruise":   { "altitudeFt": 35000, "mach": 0.78 }   // ou "kcas" (turbo-hélices); mach tem prioridade
}
```

Padrões e regras:

- **`cockpit.engines`** ausente: conta `controls.throttle.1`, `.2`… existentes no barramento. As teclas
  de potência movem todas as manetes juntas; F2 (segurar) comanda todos os reversores que existirem
  (pacotes sem reverso simplesmente não declaram `controls.reverser.N`).
- **`flapDetents`** ausente: alavanca de duas posições (`UP`, `DOWN`). 1/2 ou F6/F7 movem um detent,
  F5 recolhe, F8 vai ao último (`detents − 1`). O HUD mostra o nome do detent e, se existirem,
  `surfaces.flap.L.deg` e `surfaces.slat.L.pct`.
- **`speedbrake`** ausente: verdadeiro se `controls.speedbrake.lever` existir. Cada toque move um detent, como a
  alavanca real: B (ou `/`) para fora, DOWN (0) → ARMED (−1, só com `speedbrakeArm`) → FLIGHT DETENT (1,0) → UP (1,2);
  Shift+B (Shift+/) para dentro. O HUD mostra o detent e o ângulo dos painéis (`surfaces.speedbrake.deg`, se o pacote
  publicar) e um aviso âmbar SPEEDBRAKES EXTENDED em voo;
  o speedbrake automático é do pacote (737: `FlightControls.cs`, FCOM 9.10: ARMED + manetes em idle + trem
  principal no solo → UP; RTO acima de 60 kt com reversos → UP; manete avançada → DOWN).
- **`trimRange`** ausente: sem batente na entrada (os scripts do pacote limitam a superfície);
  `trimRate` padrão 0,3 unidade/s.
- **Câmeras:** distâncias ausentes seguem um *raio de enquadramento* F calculado a partir do raio da esfera
  envolvente do modelo (`R`): perseguição 2,0 F, cauda 1,75 F, órbita 2,2 F (a prévia do menu usa 1,2 × a
  órbita). Do avião de referência para cima (R ≥ 27 m, um 737) F é fixo em 27 m, ou seja, a distância não
  muda e um avião maior **ocupa mais a tela**; só um avião muito grande (R > 36 m) afasta a câmera, com
  F = 0,75 R, para caber no quadro. Abaixo da referência F = √(R · 27 m): um monomotor fica mais perto, mas
  continua visivelmente menor que um jato. Distâncias proporcionais ao tamanho (a regra antiga, e os valores
  que os pacotes declaravam) mostravam todos os aviões do mesmo tamanho: o KC-135 (39,9 m de envergadura)
  saía 3 % *menor* que o 737 na prévia do menu. O teste `ExternalViewsDoNotNormaliseAircraftSize` garante
  que um avião maior nunca aparece menor. Um pacote ainda pode declarar distâncias próprias. O zoom mínimo
  escala com `R`. Sem `cockpitEye`, o olho fica a 8,4 % do comprimento atrás do nariz — só um paliativo:
  todo pacote deve declarar o seu.
- **`dimensions`**: envergadura (ponto mais largo, com winglets), comprimento e altura no solo publicados, em
  metros, e a fonte. Ver a seção 10.
- **`hud`** ausente: N1 por motor, empuxo total e fluxo de combustível total (o que um
  `propulsion.turbofan` publica). Itens cujas variáveis não existem são omitidos; um turbo-hélice
  declara p. ex. `{ "label": "TQ", "var": "engines.{n}.torque_pct", "format": "0", "unit": "%" }` e
  `{ "label": "RPM", "var": "engines.{n}.rpm", "format": "0" }`. `format` é um formato numérico .NET
  (cultura invariante), `scale` multiplica o valor, `total` soma os motores. Cada valor ocupa 5 colunas.
- **Avisos do HUD:** `warnings.stall`, `warnings.takeoff_config(_reason)` e `damage.*` (bool) aparecem
  se o pacote os publicar. O aviso de freio de estacionamento usa N1 > 40 % ou, sem N1, manete > 20 %.
- **`startConditions`** ausente: valores acima (perfil de um jato comercial). Tipos lentos ou de teto
  baixo (E-2D, P-3) **devem** declará-las, senão o trim de cruzeiro não converge. A partida no solo usa a
  geometria do próprio trem (`gear.strut` → `contact`; sem trem, os `contact.points`) e `startStates`
  continua definindo a configuração da cabine em cada partida. O trim usa o estabilizador se o pacote
  publicar `surfaces.stabilizer.deg`, senão o profundor — segurado pelo compensador do pacote
  (`controls.stab_trim`, mãos livres) quando os scripts o ligam ao profundor (compensadores de tab, P-3C/E-2D),
  senão pelo manche.

Seleção de aeronave: no **menu** (tela de configuração do voo → Aeronave, ou Esc → Trocar aeronave em voo).
A lista mostra todos os pacotes em `data/aircraft/`, validados como o simulador os carrega: um pacote inválido
aparece com o erro e não pode ser escolhido. Para cada pacote a tela mostra nome, fabricante, categoria,
versão, a linha de créditos (autor e licença lidos do `CREDITS.md`), a miniatura, a descrição e o editor de
carga: combustível em % da capacidade (os tanques enchem na ordem inversa de consumo, como em
`MassModel.SetGrossMass`) e a massa de cada estação de `mass.payload`, com ZFW, combustível, peso bruto e CG.
Campos opcionais do manifesto para essa tela:

```jsonc
"manufacturer": "Boeing",
"description": "Uma ou duas frases para a tela de seleção.",
"thumbnail": "thumbnail.png"     // 16:9; sem ela, o simulador captura a prévia e guarda no cache do usuário
```

A troca carrega o pacote numa thread, atrás da tela de carregamento, e descarta a aeronave anterior (scripts,
modelo e texturas). Se o pacote falhar, o erro aparece no menu e a aeronave atual continua. As opções
`--aircraft <id>`/`--fly` e `--list-aircraft` continuam para automação e testes.

## 9. Hélices, turboélices e motores a pistão

Um motor de hélice são **dois componentes**: o motor (`propulsion.turboshaft` ou `propulsion.piston`) e a hélice
(`propulsion.propeller`), ligados só pelo barramento (`PropellerShaft`, para o motor N):

| Variável | Quem escreve | Significado |
|---|---|---|
| `engines.N.shaft_torque_nm` | motor | torque entregue ao eixo da hélice (após a redução) |
| `engines.N.drive_inertia` | motor | inércia do rotor do motor refletida no eixo da hélice |
| `engines.N.prop_mode` | motor | 0 governando, 1 beta (ângulo comandado), 2 embandeirar |
| `engines.N.prop_rpm_cmd`, `prop_beta_cmd` | motor | rpm governada; ângulo de pá no beta |
| `engines.N.hold_steady` | motor | trim: ponto de operação permanente |
| `engines.N.prop_rpm`, `prop_torque_nm`, `prop_thrust_n` | hélice | rotação do eixo, torque aerodinâmico, tração |

O motor vem **antes** da sua hélice em `flight_model.json`. A hélice integra a rotação do eixo, move as pás
(governador PI com amortecimento, batente de passo mínimo em voo, beta/reverso no solo, bomba de
embandeiramento) e aplica tração, força normal e deslocamento do centro de tração (P-factor), a reação de torque
e o momento giroscópico. Os mapas C_T*/C_Q* (ângulo de avanço × ângulo de pá × Mach de ponta) são gerados na carga
por elementos de pá/momento a partir da geometria (`blade`: corda ou fator de atividade, torção, espessura,
perfil); validação contra a NACA TR-640 em `tests/WingSim.Tests/PropellerTests.cs`.

A esteira (disco atuador: desenvolvimento, contração, rotação e mistura) é a única ligação com a aerodinâmica:
cada faixa de `aero.surface` soma `ISlipstreamSource.SlipstreamVelocity` à sua velocidade, então asa e cauda atrás
do disco veem mais pressão dinâmica e o giro da esteira. `slipstreamEfficiency` corrige o jato finito (≈0,7).

Turboélice (manetes): `throttleVar` 0..1 = faixa de voo (marcha lenta de voo → decolagem); `reverserVar` 0..1 =
faixa de solo (marcha lenta de solo → reverso máximo, só no solo com a manete na marcha lenta; marcha lenta no
solo é a de solo). `conditionVar` 0 EMBANDEIRAR, 1 CORTE, 2 RUN, 3 PARTIDA EM VOO. Saídas por motor: `shp`,
`eshp`, `torque_pct`, `tit_c`, `rpm_pct`, `ff_kgph`, `pla_deg`, `nts`, `decoupled`, `state` (mesma numeração do
turbofan). Pistão: `throttleVar`, `mixtureVar`, `propLeverVar`, `blowerVar`, `carbHeatVar`, `magnetoVar`,
`starterVar`; saídas `bhp`, `map_inhg`, `bsfc`, `cht_c`, `equivalence_ratio`. Os motores implementam
`IStartableEngine` (partida com motores ligados / cold and dark) e `ITrimmablePropulsion`.

## 10. Escala: dimensões publicadas (`dimensions`)

Todo pacote declara as dimensões publicadas do tipo, em metros, com a fonte:

```jsonc
"dimensions": { "span": 39.88, "length": 41.53, "height": 12.70,
  "source": "USAF fact sheet KC-135 Stratotanker: 130 ft 10 in, 136 ft 3 in, 41 ft 8 in" }
```

- `span`: envergadura no ponto mais largo, com winglets e tanques de ponta; `length`: do nariz ao ponto mais à
  ré (cone de cauda, boom, leme); `height`: altura **no solo**, com amortecedores e pneus na compressão estática,
  como os fabricantes publicam. Valores fora de 0–200 m (0–50 m na altura) são erro de carga: pegam um modelo ou
  um bloco escrito em centímetros.
- `tests/WingSim.Tests/AircraftScaleTests.cs` mede o modelo **como ele é desenhado**: a pose de repouso do glb
  pela mesma classe que o carregador usa (`GltfRestPose`: transformações dos nós, *skinning* de bind e todas as
  instâncias de cada malha), levada aos eixos do corpo por `Frames.ModelToBody`, sem nenhuma escala no caminho.
  Envergadura e comprimento têm de ficar a ±1 % dos publicados. A altura é medida com o avião apoiado no próprio
  trem depois do assentamento da física, da carga padrão (mais baixo) ao peso vazio operacional (mais alto); a
  altura publicada tem de cair nessa faixa, ±1 % (a ficha raramente diz o peso e o CG dela, e o trem cede
  0,2–0,4 m entre os dois).
- O mesmo arquivo confere a física contra o desenho: o contato do trem mais baixo (`contact` z − `modelCompression`)
  a 3 cm das rodas desenhadas, a envergadura de referência aerodinâmica (`reference.span`) a ±1 % da publicada, o
  CG e o olho do piloto dentro da fuselagem; e que as câmeras externas não normalizam o tamanho (seção 8).
- Desvios conhecidos e explicados ficam numa lista no teste (`KnownDeviations`) e em
  `docs/research/08-lacunas-e-backlog.md`; a dispensa expira sozinha: quando o modelo é corrigido, o teste falha
  até a entrada ser removida.
- Para ver: `--orbit -16,89.9,1500 --fov 4` dá uma vista de cima quase ortográfica com escala conhecida,
  `px/m = altura da imagem / (2 · d · tan(fov/2))` no chão (`d` = distância da câmera ao chão).

## 11. Desempenho de decolagem (`performance.json`)

O "AFM" da aeronave simulada, usado pela página de desempenho de decolagem da configuração do voo (Aeronave →
Take-off performance, só na partida na pista) como um EFB: para a pista escolhida (distância disponível a
partir do ponto de alinhamento, 60 m do fim), altitude-pressão (elevação + QNH), OAT, componente de vento,
RWYCC e o peso da carga, ele dá por posição de flap a distância FAR requerida, o gradiente de 2º segmento
com um motor, os pesos-limite de pista e de subida, V1/VR/V2 e a temperatura assumida possível. "Auto"
escolhe o menor flap que permite o peso; acima do limite aparece o aviso e um botão que reduz a carga paga.
Na partida, o flap escolhido (`state` do flap) e os *bugs* `fmc.takeoff.v1_kt/vr_kt/v2_kt` vão para o
barramento (o HUD os mostra).

```jsonc
"takeoff": {
  "referenceMass": 82644, "maximumMass": 82644,   // kg: VSR ∝ √(W/ref); MTOW estrutural
  "v2OverVsr": 1.13, "vmcg": 107, "vmca": 108,    // 25.107; V1 ≥ VMCG, V2 ≥ 1,1 VMCA
  "rotationSpread": [[60000, 8], [80000, 6]],     // V2 − VR (kt) × massa
  "minimumSecondSegmentGradient": 0.024,          // 25.121(b), bimotor
  "headwindFactor": 0.5, "tailwindFactor": 1.5,   // 25.105(d)
  "uphillPerPercent": 0.046, "downhillPerPercent": 0.044, "wetFactor": 1.15, "maxThrustReduction": 0.25,
  "flaps": [ { "name": "5", "vsr": 144, "fieldLengthK": 2181.6, "fieldLengthC": 111.6, "climbA": 0.4355,
               "climbB": 0.0964, "v1BelowVr": 2, "state": { "controls.flaps.lever": 3, "surfaces.flap.L.deg": 5, … } } ]
}
```

Modelos por flap: distância = C + K·(W/W_ref)²/(σ·T/T_ref) e gradiente = A·T/W − B, com T o empuxo estático de
decolagem **dos próprios motores do pacote** (`TurbofanComponent.StaticTakeoffThrust`: *flat rating*, lapso
quente, altitude). O 737 MAX 8 tem os coeficientes ajustados às decolagens FAR 25 do próprio simulador
(`TakeoffHarness`), todos os 41 pontos dentro de ±1,6 % (`TakeoffPerformanceFitTests`). Pistas contaminadas
(RWYCC ≤ 4) não têm dados: a página avisa. Sem `performance.json` a página diz que a aeronave não tem dados.
