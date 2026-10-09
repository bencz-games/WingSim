# WingSim — Arquitetura

Simulador de voo realista em .NET 10 + MonoGame (DesktopGL: Linux / Windows / macOS).

## Princípios

1. **Física em `double`, render em `float`.** Toda a simulação usa SI e precisão dupla em coordenadas
   ECEF (WGS-84). O render converte para coordenadas relativas à câmera só no final.
2. **Camadas com dependência em um único sentido.** Física não conhece MonoGame. MonoGame não decide física.
3. **Dados, não código.** Aeronaves, aeroportos e clima vêm de arquivos JSON. O código implementa modelos genéricos.
4. **Passo fixo e determinístico.** A física roda a 240 Hz; o render interpola entre dois estados.
5. **Zero alocação no loop quente.** Structs, `Span<T>`, layout SoA e `Vector<T>` (SIMD portátil AVX2/NEON).

## Projetos

```
WingSim.Core         Matemática double (Vec3d, Quatd, Mat3d), WGS-84, unidades e tabelas. Sem dependências.
WingSim.Physics      Corpo rígido 6-DOF em ECEF rotativo (RK4, J2, Coriolis), contato e contratos de solo.
WingSim.Environment  Atmosfera US-1976, ISA±ΔT/QNH, vento em camadas, turbulência Dryden, sol e clima.
WingSim.World        Terreno (procedural → DEM real), aeroportos/pistas, IGroundProvider.
WingSim.Aircraft     Aeronave data-driven: aerodinâmica por elementos de pá, propulsão, trem de pouso,
                     comandos, massa/CG/combustível, estrutura elástica (asa flexível), sistemas.
WingSim.Simulation   Orquestração: mundo, entidades, relógio de passo fixo, snapshots para o render.
WingSim.Engine       MonoGame: render (log-depth, HDR), streaming de terreno, céu, malhas glTF com skin,
                     input, câmeras e HUD.
WingSim.Game         Executável: ciclo de vida do MonoGame, conteúdo (shaders, fontes).
tests/WingSim.Tests  Validação numérica (atmosfera, geodésia, integrador e, depois, performance da aeronave).
```

Dependências: `Core ← Physics ← {Environment, World} ← Aircraft ← Simulation ← Engine ← Game`.

## Referenciais

| Referencial  | Eixos                      | Uso                                             |
|--------------|----------------------------|-------------------------------------------------|
| ECEF         | WGS-84                     | estado do corpo rígido (posição/velocidade)     |
| NED local    | Norte, Leste, Baixo        | Euler, vento, instrumentos                      |
| Corpo        | X frente, Y asa dir., Z baixo | forças e momentos, geometria da aeronave     |
| Render (ARS) | ENU de uma âncora, Y-up    | MonoGame; câmera sempre na origem               |

Convenção de quaternions: `qAToB.Rotate(vA) == vB`, compostos como `qAToC = qBToC * qAToB`.

## Loop de simulação

```
Update(dtReal):
  input → comandos do piloto
  acumulador += dtReal * timeScale
  enquanto acumulador >= 1/240:
      atuadores (limite de taxa), vento/turbulência
      RK4 do corpo rígido (aero + propulsão + trem + estrutura)
      estados internos: rotores (N1/N2), estrutura elástica, combustível/CG
  alpha = acumulador / dt  → render interpola estado anterior/atual
```

## Modelo de voo

**Aerodinâmica por elementos (blade element / strip theory).** Cada superfície (asa, estabilizador,
deriva, winglet) é dividida em faixas ao longo da envergadura. Cada faixa calcula a velocidade local
(`v + ω×r + vento + downwash + jato do motor`), α local, Mach e Reynolds, e consulta a polar 360° do
perfil, corrigida por flap, slat ou spoiler. Assim, amortecimento, efeito diedro, guinada adversa,
estol assimétrico e parafuso **emergem da geometria**, sem derivadas de estabilidade fixas.

Essa escolha também é o que torna a asa flexível possível: a carga já é calculada faixa por faixa ao
longo da envergadura, que é exatamente a entrada que o modelo estrutural precisa.

## Pacotes de aeronave

O simulador não tem nenhuma aeronave hard-coded. Cada veículo é um pacote com dados, modelo,
animações e scripts C#, ligados por um barramento de variáveis. Ver [AIRCRAFT_PACKAGES.md](AIRCRAFT_PACKAGES.md).
Aeronave principal: **Boeing 737 MAX 8** (modelo de SAIMON584Models, CC-BY-4.0, ver `CREDITS.md`).

## Validação

O modelo de voo é validado por testes que "voam" a aeronave com um piloto automático simples e
comparam com dados reais (`tests/WingSim.Tests/B737FlightTests.cs`): decolagem, cruzeiro, estol, e
equilíbrio no solo. Qualquer mudança em `flight_model.json` ou nos componentes precisa manter esses
testes verdes.

Próximas fases: ver [ROADMAP.md](ROADMAP.md).

## Asa flexível (aeroelasticidade)

Ver [AEROELASTICITY.md](AEROELASTICITY.md).

## Pipeline de assets

```
assets/aircraft/<id>/source/*.blend   arte original (não vai para o jogo)
tools/blender/<id>/build.sh           pipeline por scripts (limpeza → peças → rig → glb), reproduzível
data/aircraft/<id>/model.glb          malha final: nós nomeados, armature com skin
data/aircraft/<id>/aircraft.json      definição física (geometria aero, massa, motores, trem, estrutura)
```

O runtime carrega `.glb` diretamente (SharpGLTF), sem passar pelo MGCB. Assim, nós nomeados, skins e
hot-reload continuam funcionando. Os shaders (`.fx`) e as fontes continuam no MGCB.
