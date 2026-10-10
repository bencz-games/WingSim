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
├── package.json          manifesto: id, nome, categoria, versão, créditos, arquivos de entrada
├── model/model.glb       malha com nós nomeados, armature (asa flexível) e clips de animação
├── model/materials.json  (opcional) texturas soltas e ajustes de material sobre o glb (seção 6)
├── flight_model.json     componentes físicos: massa, superfícies aero, motores, trem, estrutura
├── variables.json        variáveis próprias do pacote (além das padrão)
├── animations.json       ligação nó/clip ← expressão de variáveis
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
| `mass.point`, `mass.tank` | massas, combustível, carga (CG e inércia dinâmicos)    |
| `aero.surface`        | asa, empenagem ou winglet por faixas, com superfícies de controle |
| `aero.body`           | fuselagem e naceles (arrasto cruzado, momento de Munk)     |
| `propulsion.turbofan` | N1/N2, tração vs Mach/altitude, EGT, consumo, reversor     |
| `propulsion.piston` + `propulsion.propeller` | aviação geral                       |
| `propulsion.turbojet` | caças (pós-combustor)                                      |
| `rotor`               | helicóptero (BEMT, cíclico/coletivo, rotor de cauda)       |
| `buoyancy.envelope`   | balões e dirigíveis (volume, temperatura do gás, válvula, queimador) |
| `gear.strut`, `contact.point`, `float` | trem, pontos de colisão, flutuadores      |
| `structure.beam`      | asa flexível (modos de flexão e torção → bones)            |

Os componentes **leem e escrevem variáveis**. Um aileron, por exemplo, lê
`surfaces.aileron.L.deg` (escrita pelo sistema de comandos) e publica `aero.wing.L.lift_n`.

## 3. Scripts (C# por pacote)

- Os arquivos `scripts/*.cs` são compilados **na carga** com Roslyn, num `AssemblyLoadContext`
  coletável. Têm velocidade de JIT, debugger no Rider/VS e **hot-reload** durante o desenvolvimento.
- A API é estável, num assembly próprio: `WingSim.Sdk`.

  ```csharp
  public sealed class FlapSystem : AircraftScript
  {
      VarRef<double> _lever, _flapL, _flapR, _hydA;

      public override void OnLoad(IAircraftContext ctx)
      {
          _lever = ctx.GetVar("controls.flaps.lever");
          _flapL = ctx.GetVar("surfaces.flap.L.deg");
          ...
      }

      // Passo fixo (240 Hz), determinístico.
      public override void OnSimulate(double dt) { ... }
  }
  ```
- Ciclo de vida: `OnLoad`, `OnSimulate(dt)` (passo fixo, junto da física), `OnFrame(dt)` (taxa de
  render: só efeitos visuais) e `OnEvent(evt)` (botões, comandos).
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
