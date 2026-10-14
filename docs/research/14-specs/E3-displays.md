# E3 — Telas de vidro (PFD, ND, ECAM, MCDU, ISIS) como scripts do pacote sobre uma API 2D do `Sdk`

Frente do bloco E (pesquisa 13 §29.3). Desenho dos displays depois da troca para Vulkan. A **lógica** (o que cada
tela mostra a partir dos sensores) pode ser escrita e testada antes, sem GPU. Os instrumentos do A320 do FG
(`Models/Instruments/*`: 43 SVG + canvas em Nasal) são reimplementados em C#; as artes (SVG, fontes, texturas) são
reutilizadas com créditos.

## 0. A divisão em três camadas (requisito de arquitetura)

| Camada | Responsabilidade | Não pode |
|---|---|---|
| **Engine** (genérico) | um *render target* por superfície de tela declarada pelo pacote, com resolução e taxa por tela (redesenha só na taxa da tela ou quando muda); *backend* 2D na GPU: caminhos vetoriais tesselados, traços e arcos, texto SDF das fontes do pacote, imagens, SVG tesselado ou rasterizado na carga, recortes retangulares e máscaras, pilha de transformações; cada tela em poucas chamadas de desenho; *buffer* de comandos reutilizado, **nada aloca por quadro**; composição da tela na malha da cabine como superfície emissiva com **luminância física** (cd/m² do LCD, variável do botão de brilho, queda com o ângulo de visão, reflexos no vidro pelo caminho normal de material); o HUD externo (E4) no espaço da tela depois do *tonemap*, na camada de UI | conhecer um avião, um instrumento ou uma cor da Airbus |
| **Sdk** (API dos scripts) | `DisplayScript` e `ICanvas2D`; documento SVG retido com elementos por id; **biblioteca de widgets compartilhada** (fita, mostrador, escada de arfagem, rosa da bússola, barra, *slider*, anunciador, *toast*, campo de texto), usada pelo PFD/ND **e** pelo HUD externo; vínculo com variáveis do barramento **incluindo a validade do sensor**, para que uma pane mostre tela apagada ou bandeiras (X vermelho, bandeira SPD/ALT) sem código especial | depender de MonoGame (o `Sdk` só depende do `Core`) |
| **Pacote** (C# + dados) | quais telas existem (nome da superfície na malha, resolução, taxa), os scripts que desenham PFD, ND, ECAM, MCDU, ISIS, as fontes e artes (SVG, fontes, texturas do FG, com créditos); ponteiros analógicos (aviação geral, instrumentos de reserva) são **animações 3D comuns** ligadas a variáveis, sem canvas | desenhar fora da sua superfície |

O display de guiagem colimado (HUD de cabine, opcional no A320 real) é prioridade baixa: fica anotado; usaria a
mesma API, com projeção colimada no combinador.

## 1. O que existe

- UI do jogo: `src/WingSim.Engine/UI/` com `Rendering/UiBatch.cs`:
  - quads com SDF, recortes (`PushClip`), opacidade, deslocamento;
  - `FillRect`, gradiente, raio de canto;
  - conta `DrawCalls` e `SubmitMilliseconds`.
- Texto: `UI/Text/SdfFont.cs`, `SdfFontSet.cs` (fontes SDF do jogo).
- HUD de texto: `UI/FlightDataHud.cs`, `UI/DebugHud.cs`.
- Pacote: `hud` (`Packages/PackageDocuments.cs:150-168`, `HudItem`).
- Nenhum *render target* de tela de cabine e nenhuma API 2D nos scripts.
- Cabine 3D: inexistente; nasce na E1 (`cockpit.json` → `displays`, superfícies nomeadas).
- FG (`assets/aircraft/FlightGear/A320-family`):
  - `Models/Instruments/PFD/PFD.nas` (91 kB) + `res/pfd.svg`;
  - `ND/canvas/{ND.nas, style.nas, framework/navdisplay.nas}` (~118 kB);
  - `Upper-ECAM/Upper-ECAM.nas` (41 kB);
  - `Lower-ECAM/Lower-ECAM-{elec,fuel,wheel,bleed,hyd,fctl,…}.nas` (~150 kB);
  - `MCDU/MCDU.nas` (235 kB) + `Nasal/MCDU/*`;
  - `IESI`, `DCDU`, `DRAIMS`;
  - `Nasal/Displays/DMC.nas` (comutação de fontes de dados das telas).
- Padrão de uso do canvas no `PFD.nas`: o SVG é carregado uma vez (`parsesvg`, 3×), os elementos são pegos por id
  (`getElementById`, mais a lista `update_items`, `PFD.nas:161, 1191`), e o laço só altera estado:
  `hide` 318, `show` 184, `setText` 85, `setColor` 58, `setTranslation` 48, `setVisible` 21, `setFontSize` 20,
  `setRotation` 11. Esse padrão **retido** guia a API do `Sdk`.

## 2. API do `Sdk` (`src/WingSim.Sdk/Display/`)

### 2.1 Tipos

```csharp
public abstract class DisplayScript : AircraftScript
{
    public virtual void OnDisplayLoad(IDisplayContext display) { }      // fontes, SVG, widgets
    public abstract void OnDraw(ICanvas2D canvas, in DisplayFrame frame); // na taxa da tela
}

public interface ICanvas2D   // grava comandos num buffer reutilizado; nunca aloca
{
    void Save(); void Restore();
    void Translate(float x, float y); void Rotate(float radians); void Scale(float sx, float sy);
    void ClipRect(in RectF r); void PushMask(PathId mask); void PopMask();
    PathBuilder Path();                                   // struct com buffer interno do canvas
    void Stroke(PathId p, Rgba color, float width, LineCap cap = LineCap.Butt, LineJoin join = LineJoin.Miter);
    void Fill(PathId p, Rgba color);
    void Line(float x0, float y0, float x1, float y1, Rgba c, float w);
    void Arc(float cx, float cy, float r, float a0, float a1, Rgba c, float w);
    void Text(FontId f, float size, ReadOnlySpan<char> s, float x, float y, TextAlign a, Rgba c);
    void Number(FontId f, float size, double v, ReadOnlySpan<char> format, float x, float y, TextAlign a, Rgba c);
    void Image(ImageId img, in RectF dst, Rgba tint);
    void Draw(SvgDocument doc);                           // o documento retido inteiro, com o estado dos elementos
    void Draw(SvgElement element);                        // um elemento (e filhos)
}
```

- **SVG retido:**
  - `SvgDocument` carregado no `OnDisplayLoad` (`display.LoadSvg("displays/pfd.svg")`);
  - analisador mínimo no `Sdk`: `g`, `path` (todos os comandos), `rect`, `circle`, `ellipse`, `line`,
    `polyline`, `polygon`, `text`/`tspan`, `transform`, `style` (`fill`, `stroke`, `stroke-width`, `font-*`),
    `clip-path`, `id`;
  - CSS e filtros: ignorados com aviso.
  - `SvgElement` é um *handle* (`struct`, índice) com `Visible`, `Translation`, `Rotation` (+ centro), `Scale`,
    `Color`, `FillColor`, `SetText(ReadOnlySpan<char>)`, `ClipRect`.
  - Escrever estado não aloca.
  - O Engine tessela cada elemento **uma vez** (geometria estática na GPU) e só atualiza transformações, cores e
    visibilidade por quadro (*buffer* de constantes por elemento).
- Fontes: TTF do pacote convertidas para atlas SDF/MSDF na carga (ou no *build* do pacote, com cache em `data/cache`).
  `FontId` resolvido no `OnDisplayLoad`.
- Formatação de números sem alocação: `ISpanFormattable.TryFormat` num `Span<char>` de pilha.

### 2.2 Widgets (`Sdk/Display/Widgets`)

Todos são `struct`/classes configuradas no `OnDisplayLoad`, desenham num `ICanvas2D` e leem `VarRef`s:

| Widget | Uso | Parâmetros principais |
|---|---|---|
| `Tape` | velocidade, altitude, VS | faixa visível, marcas maiores/menores, legenda a cada N, janela de leitura com tambor (dígitos rolando), bandas coloridas (VLS, VMAX, α prot), marcadores (alvo, *bugs*) |
| `Dial` | N1, EGT, ponteiros | arco, ângulos, bandas (verde/âmbar/vermelho do pacote), ponteiro, leitura digital, marca de comando |
| `Ladder` | horizonte artificial | graus por pixel, rolamento, recorte, marcas de inclinação, céu/terra |
| `CompassRose` | ND, HSI, rumo no PFD | arco ou rosa, rumo/trilha, alvo |
| `Bar` | AoA, combustível, posições | min/máx, bandas, marcador |
| `Slider` | flaps, trim | detentes rotulados, posição comandada × real |
| `Annunciator` | FMA, avisos | texto, caixa, cor por condição, piscar |
| `Toast` | mensagens temporárias (HUD externo) | duração, prioridade |
| `TextField` | leituras | formato, unidades (de Configurações → Unidades), alinhamento |
| `Flag` | X vermelho, SPD, ALT, ATT | ligado a uma variável de validade |

- **Validade:** cada vínculo de dado pode ter uma variável de validade (`<nome>.ssm`: 0 normal, 1 NCD, 2 falha, do
  `Sensor`, A1 §3.2). O widget decide sozinho entre valor, traços ou bandeira, conforme o estilo.
- **Energia:** cada tela declara `powerVar` (barra elétrica, A3 §4.2) e, se houver, `sourceVar` (a seleção da DMC).
  Sem energia, o Engine nem chama o script: tela preta, com o reflexo do vidro.

## 3. Engine (`src/WingSim.Engine/Graphics/Displays/`)

- `DisplaySurfaceSet`: lê o `cockpit.json` (`displays`: `surface`, `size`, `hz`, `script`, `cdm2`,
  `brightnessVar`, `powerVar`).
  - Um *render target* por tela (formato sRGB 8 bits + MSAA 4×, ou AA analítico nos traços SDF);
  - mipmaps gerados depois do desenho, para não cintilar à distância (regra de estabilidade temporal).
- Redesenho:
  - na taxa da tela (PFD/ND 30–60 Hz, ECAM 15–30 Hz, MCDU 10 Hz);
  - a tela pode pular o redesenho se nenhuma variável vinculada mudou e nenhum elemento SVG foi tocado (*dirty*
    por *hash* barato dos vínculos);
  - telas fora do campo de visão também redesenham na taxa, ou a imagem pularia ao olhar.
- *Backend* 2D:
  - traços expandidos na CPU com junções e capas, ou como *quads* com distância ao segmento no shader (AA
    analítico);
  - preenchimentos por triangulação (*ear clipping*) ou *stencil-then-cover* para formas complexas;
  - arcos com segmentos adaptados ao raio na tela;
  - texto SDF (reaproveita `SdfFont`);
  - imagens.
  - Tudo num *vertex buffer* dinâmico por tela, reutilizado, em ≤ 4 chamadas por tela (uma por textura/estado).
- Composição na cabine (material `display` no shader de cabine):
  - emissão L = L_max(cd/m²) × brilho × texel_linear × f(θ);
  - f(θ) = queda de luminância do LCD com o ângulo de visão, curva do pacote; padrão cos^1,5 [est, a medir];
  - L_max do pacote [est 350 cd/m² para as DU do A320, verificar];
  - o vidro por cima é uma camada especular do caminho PBR normal (reflexos do céu e do sol, IBL);
  - a exposição física já existente decide o que aparece de dia e de noite, sem ajuste à parte.
- Interação: o MCDU e o DCDU usam os volumes de pick da E1 (`cockpit.json` `action`).

## 4. Pacote A320: reimplementação dos displays do FG

| Tela | Fonte FG | Script C# | Dados de que depende |
|---|---|---|---|
| PFD (×2) | `PFD/PFD.nas` + `pfd.svg` | `Pfd` | ADR/IR (A4), FMA do FMGC (A5), leis/proteções (A3: VLS, α prot, α max, VMAX), radioaltímetro, ILS |
| ND (×2) | `ND/canvas/*` | `Nd` | IR, FMS (rota, A5), rádio (VOR/ADF/ILS), TCAS, radar meteorológico (pesquisa 13 §29.5), terreno (EGPWS, A6) |
| E/WD (ECAM superior) | `Upper-ECAM.nas` | `EcamUpper` | motores (N1, EGT, N2, FF), flaps/slats, combustível, mensagens do FWC (A6) |
| SD (ECAM inferior, 12 páginas) | `Lower-ECAM-*.nas` | `EcamLower` + uma classe por página | sistemas da A3 (ELEC, HYD, BLEED, PRESS, FUEL, F/CTL, WHEEL, DOOR, APU, COND, ENG, CRUISE/STATUS) |
| MCDU (×2) | `MCDU/MCDU.nas` + `Nasal/MCDU/*` | `Mcdu` | FMS (A5) |
| ISIS | `IESI/*` | `Isis` | sensores de reserva (ADR 3 / *standby*) |
| DCDU | `DCDU/*` | `Dcdu` | datalink (fora de escopo; tela em branco) |
| DMC | `Nasal/Displays/DMC.nas` | `DisplayManagement` | seleção EIS DMC, troca PFD/ND, ECAM/ND |

Tradução do canvas FG → `Sdk`:
- `getElementById(id)` → `SvgDocument.Element(id)` no carregamento;
- `hide/show/setVisible` → `Visible`;
- `setText(sprintf(...))` → `SetText` com `TryFormat`;
- `setColor`/`setColorFill` → `Color`/`FillColor`;
- `setTranslation`/`setRotation`/`setScale` → as propriedades do elemento;
- `set("clip", "rect(...)")` → `ClipRect`;
- `createChild("path")` com desenho por quadro → `canvas.Path()`;
- *listeners* e temporizadores → leitura de variáveis no `OnDraw` (ou no `OnSimulate` para lógica com estado);
- `props.globals.getNode(...)` → `VarRef` pelo mapa de propriedades da A2 §3.4.

As cores da Airbus (verde, âmbar, ciano, magenta, branco, vermelho, amarelo) ficam na paleta do pacote, medidas nas
fotos de referência (§5).

## 5. Aceite e testes

| Teste | Como | Aceite |
|---|---|---|
| `PfdLayoutMatchesReferencePhotos` | captura da tela PFD sozinha (render target salvo) em 3 situações (cruzeiro, aproximação ILS, decolagem); fotos de referência de A320 reais com licença livre (Wikimedia Commons), retificadas por homografia para o quadro da tela | centros da fita de velocidade, do horizonte, da fita de altitude, do VS e das caixas do FMA a ≤ 1 % da largura da tela; altura das letras ±5 % |
| `PfdNdColoursMatchReference` | cor média de cada classe de símbolo na captura × na foto (balanço de branco pelo branco da simbologia) | ΔE2000 ≤ 6 por cor [tolerância a reavaliar com a qualidade das fotos] |
| `NdLayoutMatchesReferencePhotos` | idem, ARC e ROSE NAV | idem |
| `SensorInvalidShowsFlagsNotValues` | ADR 1 inválido (`Sensor` `Invalid`) | PFD 1: bandeiras SPD/ALT vermelhas, fita sem números; PFD 2 normal |
| `UnpoweredDisplayIsBlack` | barra da tela sem energia | o script não é chamado; luminância emitida 0 |
| `DisplaysGpuBudget` (captura `--benchmark cockpit`) | 6 DUs do A320 | **≤ 0,3 ms de GPU** no total, GTX 1050 Ti |
| `DisplayScriptsCpuBudget` | tempo dos `OnDraw` + gravação de comandos | **≤ 0,2 ms de CPU** por quadro |
| `DisplaysAllocateNothing` | `AllocationAssert` em 100 quadros com todos os scripts | 0 bytes |
| `SvgParserSubset` | SVGs do FG (`pfd.svg` e os 42 outros) | todos carregam; elementos por id resolvidos; recursos sem suporte listados |
| `CanvasCommandsAreDeterministic` | mesmo estado → mesmo *buffer* de comandos | bytes iguais (testa sem GPU) |
| `NoDisplayFlickerAtDistance` (`--check-flicker` na vista de cabine) | estabilidade temporal | sem piora sobre a cena sem telas |

## 6. Prioridade, custo, dependências

- **Ordem:**
  1. `Sdk/Display` + widgets + testes *offline* (antes do Vulkan, sem GPU);
  2. Engine (*backend*, composição) depois do Vulkan;
  3. PFD e E/WD primeiro (dependem do que já existe: dados de ar e motores);
  4. ND e SD com as frentes de navegação e sistemas;
  5. MCDU com o FMS.
- **Esforço:**
  - API + SVG + widgets ~2 semanas;
  - Engine 2D ~2 semanas;
  - PFD ~1,5 semana; E/WD ~1 semana;
  - SD ~2–3 semanas; ND ~2 semanas (sem radar/terreno); MCDU ~3 semanas (com o FMS).
- **Dependências:**
  - `Sdk` não ganha dependência (só `Core`);
  - `Engine` implementa `ICanvas2D`;
  - E1 (superfícies, `cockpit.json`); A1 (validade do `Sensor`); A3/A4/A5/A6 (os dados).

## 7. Arquivos

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Sdk/Display/` (novo) | `DisplayScript`, `ICanvas2D`, `IDisplayContext`, `SvgDocument`/`SvgElement` + analisador, `Widgets/*`, `Rgba`, `RectF`, ids |
| `src/WingSim.Engine/Graphics/Displays/` (novo) | `DisplaySurfaceSet`, `Canvas2DRenderer` (*backend* GPU), tesselação, composição emissiva |
| `src/WingSim.Shaders/` | `Display2D.fx` (traços, preenchimentos, SDF), material de cabine com emissão de tela |
| `src/WingSim.Scripting` | hospedar `DisplayScript` (chamada na taxa da tela, no thread de render, com leitura do snapshot do barramento) |
| pacote A320 | `scripts/displays/*.cs`, `displays/*.svg`, `fonts/*`, paleta |
| documentos | `docs/AIRCRAFT_PACKAGES.md` (displays), `docs/CODEMAP.md` (Displays), README do `Sdk` e do `Engine`, `CREDITS.md` (SVG e fontes do FG, licenças das fontes) |

Ponto de atenção — threads: o `OnDraw` roda no quadro (render), não no passo. Ele lê um **snapshot** do barramento
(`VariableBus.CopyTo`, já existe) tirado no fim dos passos do quadro, para não ler meio passo. O snapshot é um
`double[]` pré-alocado.
