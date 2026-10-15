# E4 — HUD da câmera externa (estilo MSFS), configurável por pacote e por script

Frente do bloco E. O dono quer, na câmera externa, um HUD como o do MSFS. A referência de imagem é esta:
- **canto inferior esquerdo:** fita de velocidade com TAS, mostradores de N1 por motor, barra de combustível, barra de
  AoA;
- **canto inferior direito:** *slider* de flaps, *slider* de trim, fita de altitude com o ajuste barométrico, fita de
  VS;
- **centro:** um *toast* de estado do piloto automático ("AP OFF").

Ele tem de ser personalizável por dados do pacote e por scripts C#:
- acrescentar e tirar instrumentos;
- gerar um mostrador por motor automaticamente (1, 2 ou 4 motores);
- instrumentos de helicóptero (rpm do rotor, torque, coletivo);
- instrumentos novos escritos por script.

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | O HUD é desenhado **no espaço da tela, depois do *tonemap*, na camada de UI**, por uma implementação de `ICanvas2D` sobre o `UiBatch` (SDF) | Legível e estável, sem passar pela exposição da cena; mesma API das telas da cabine (E3) |
| 2 | Os instrumentos são os **widgets compartilhados do `Sdk`** (E3 §2.2: fita, mostrador, barra, *slider*, anunciador, *toast*, campo de texto), com um estilo "HUD externo" | Uma biblioteca só; o PFD e o HUD não divergem |
| 3 | O *layout* vive em dados do pacote (`hud.json`), com âncoras, grupos e regras de responsividade. O jogo traz um *layout* padrão genérico, **gerado do avião** (um N1 por motor; rotor para helicóptero) | Funciona para qualquer pacote sem trabalho; o pacote ajusta |
| 4 | Scripts (`HudScript`) podem acrescentar, substituir ou esconder instrumentos e desenhar os seus | Instrumentos que nenhum dado descreve |
| 5 | Unidades vêm de Configurações → Unidades (`Engine/Settings/UnitSystem.cs`) pelo tipo de grandeza do vínculo; faixas de cor vêm dos **limites do pacote** (EGT, N1, VMO, flaps) | Nada de número mágico por avião no motor do jogo |
| 6 | O HUD de texto atual (`FlightDataHud`) vira um *preset* "Dados" do mesmo sistema; o bloco `hud` atual do pacote continua aceito (convertido em campos de texto) | Sem regressão |

## 1. O que existe

- `src/WingSim.Engine/UI/FlightDataHud.cs`:
  - leitura em texto que funciona para qualquer pacote (variáveis padrão + `CockpitLayout`: instrumentos de motor,
    nomes dos detentes de flap);
  - "Composing allocates nothing".
- `UI/DebugHud.cs`: diagnóstico.
- Bloco `hud` do pacote: `Packages/PackageDocuments.cs:150-168` (`HudItem`: `Label`, `Var` com `{n}` por motor,
  `Format`, `Unit`, `Scale`, `Total`). Padrão em `Input/CockpitLayout.cs:21-26` (`DefaultHud`: N1, THR, FF).
- Kit de UI SDF:
  - `UI/Rendering/UiBatch.cs` (quads com SDF, recorte, opacidade, deslocamento, contagem de chamadas e tempo);
  - `UI/Text/SdfFont*`;
  - `UI/Core/UiTheme.cs` (vidro escuro translúcido `GlassTint` (9,14,24) a 0,74; `Accent`, `Success`, `Warning`,
    `Danger`; texto);
  - `UI/Core/UiWidgets.cs` (painel, cartão, *slider*, barra de progresso…, para menus).
- Unidades: `Engine/Settings/UnitSystem.cs` (velocidade, altitude… por grandeza).
- Limites que já estão no barramento: `engines.N.egt_redline_c`, `engines.N.n1_limit_pct`, `n1_max_pct`,
  `egt_exceedance` (turbofan); pistão e turboélice têm os seus.

## 2. Arquitetura

```
hud.json (pacote) ─┐                       ┌─ HudScript(s) do pacote (Sdk): acrescentam/substituem widgets
padrão gerado ─────┼─► HudLayout (Engine) ─┤
Configurações ─────┘   (âncoras, escala)   └─► widgets do Sdk ─► ICanvas2D (UiBatch, espaço da tela, pós-tonemap)
                         ▲
                 barramento: snapshot por quadro (E3 §7) + validade + unidades
```

- `Sdk/Display/Hud/`: `HudScript : AircraftScript` com
  - `OnHudLoad(IHudBuilder hud)`: acrescenta, substitui ou remove por id;
  - `OnHudDraw(ICanvas2D c, in HudFrame f)`: instrumentos próprios.
  - `IHudBuilder` cria widgets com vínculo a variáveis e grandeza (`Quantity.Speed`, `Altitude`, `VerticalSpeed`,
    `Temperature`, `Mass`, `Pressure`, `Ratio`, `Angle`).
  - A conversão é feita por um `IUnitFormatter` do `Sdk`, implementado pelo `Engine` a partir do `UnitSystem`.
- `Engine/UI/Hud/HudLayout`: resolve âncoras e grupos para retângulos em pixels, a cada mudança de resolução ou de
  escala de UI. Sem custo por quadro além do desenho.
- `Engine/UI/Hud/HudRenderer`: percorre a lista (vetor de structs) e chama o desenho de cada widget.
  - Alocação zero; *buffer* de comandos reutilizado.

## 3. *Layout*

### 3.1 `hud.json`

```jsonc
{
  "schema": "wingsim.hud/1",
  "style": "external",                           // paleta e tipografia do tema HUD externo
  "groups": [
    { "id": "left", "anchor": "bottom-left", "margin": [24, 24], "flow": "row", "gap": 12, "children": [
        { "id": "speed", "widget": "tape", "quantity": "speed", "var": "airdata.ias_kt", "unit": "kt",
          "secondary": { "label": "TAS", "var": "airdata.tas_kt" }, "range": 60, "major": 10, "minor": 5,
          "bands": [ { "from": "limits.vmo_kt", "to": 999, "color": "danger" } ],
          "size": [92, 260] },
        { "id": "engines", "widget": "repeat", "per": "engine", "flow": "column", "child":
            { "widget": "dial", "quantity": "ratio", "var": "engines.{n}.n1_pct", "min": 0, "max": 110,
              "bands": "engine.{n}.n1", "label": "N1 {n}", "readout": "0.0", "size": [96, 96] } },
        { "id": "fuel", "widget": "bar", "quantity": "mass", "var": "fuel.total_kg", "max": "fuel.capacity_kg",
          "label": "FUEL", "size": [20, 200] },
        { "id": "aoa", "widget": "bar", "quantity": "angle", "var": "airdata.alpha_deg", "min": -5, "max": 20,
          "bands": [ { "from": "warnings.stall_onset_deg", "to": 90, "color": "danger" } ], "label": "AoA" } ] },
    { "id": "right", "anchor": "bottom-right", "margin": [24, 24], "flow": "row", "gap": 12, "children": [
        { "id": "flaps", "widget": "slider", "var": "surfaces.flap.L.deg", "command": "controls.flaps.lever",
          "detents": "cockpit.flapDetents", "label": "FLAPS" },
        { "id": "trim", "widget": "slider", "var": "controls.stab_trim", "range": "cockpit.trimRange",
          "greenBand": "fmc.takeoff.stab_trim±0.5", "label": "TRIM" },
        { "id": "alt", "widget": "tape", "quantity": "altitude", "var": "airdata.altitude_ft",
          "footer": { "var": "instruments.capt.baro_hpa", "quantity": "pressure", "stdVar": "instruments.capt.baro_std" } },
        { "id": "vs", "widget": "tape", "quantity": "verticalSpeed", "var": "airdata.vs_fpm", "range": 4000 } ] },
    { "id": "center", "anchor": "center", "offset": [0, -0.25], "children": [
        { "id": "ap", "widget": "toast", "source": "autoflight.toast", "duration": 3 } ] }
  ],
  "responsive": [
    { "whenAspectBelow": 1.5, "do": { "left.flow": "column", "scale": 0.9 } },
    { "whenHeightBelowPx": 700, "do": { "hide": ["aoa"] } }
  ]
}
```

- Âncoras: 9 pontos da tela; `offset` em fração da tela; `margin` em pixels de UI (escalados pela escala de UI das
  Configurações).
- `flow` (linha/coluna), `gap`, `size` em pixels de UI.
- Grupos aninhados.
- `repeat` por motor (1–8), por tanque ou por rotor.
- Regras `responsive` por proporção de tela e altura.
- Variáveis ausentes no pacote escondem o widget (como o `FlightDataHud` faz hoje). Uma ausência em `hud.json` é
  aviso na carga, não erro.

### 3.2 Padrão gerado (sem `hud.json`)

O jogo monta um *layout* genérico a partir do que o pacote publica:

| Condição no barramento | Instrumentos |
|---|---|
| sempre | velocidade (IAS + TAS), altitude (com o ajuste barométrico, se houver), VS, *toast* de AP |
| `engines.N.n1_pct` (turbofan) | um mostrador de N1 por motor, com faixas do motor; EGT pequeno embaixo |
| `engines.N.torque_pct` / `prop_rpm` (turboélice) | torque e rpm da hélice por motor |
| `engines.N.map_inhg` / `rpm` (pistão) | MAP e rpm por motor |
| `rotor.*` (helicóptero, quando houver o componente de rotor) | rpm do rotor (Nr) com faixa verde/vermelha, torque, coletivo (`controls.collective`), Ng/Nf por motor |
| `fuel.total_kg` | barra de combustível |
| `airdata.alpha_deg` + aviso de estol | barra de AoA |
| `controls.flaps.lever` | *slider* de flaps com os detentes do `cockpit.flapDetents` |
| `controls.stab_trim` | *slider* de trim com a faixa verde de decolagem |
| `controls.throttle.N` | marcas da posição das manetes nos mostradores |

### 3.3 Faixas de cor a partir dos limites

- Fonte das faixas:
  - dos componentes (`TurbofanDefinition.cs:150-152`: `EgtStartLimit`, `EgtTakeoffLimit`, `EgtContinuousLimit`;
    `MaxN1`; publicados no barramento como `engines.N.egt_redline_c`, `n1_max_pct`);
  - de um bloco `limits` do pacote (`vmo_kt`, `mmo`, `vfe_kt` por detente, `vle_kt`, `vlo_kt`, `trim_takeoff_band`).
- Regras:
  - verde = operação normal;
  - âmbar = limite contínuo até o de decolagem, ou atenção;
  - vermelho = acima do limite.
  - A faixa acompanha a variável (o limite de EGT muda na partida).
- Cores do tema: `Success`, `Warning`, `Danger` do `UiTheme`, com contraste conferido (§5).

## 4. Estilo visual

- Painéis de vidro escuro translúcido (`UiTheme.GlassTint`, opacidade 0,74), cantos de 8–10 px, borda fina
  (`PanelBorder`).
- Tipografia SDF do jogo:
  - números tabulares (largura fixa) para não "dançar";
  - corpo mínimo de 13 px de UI a 1600×900 com escala 1,0.
- Fitas com recorte e máscara de gradiente nas pontas; janela de leitura com tambor de dígitos (o dígito rolando,
  como o PFD).
- Mostradores com arco, faixas, ponteiro e leitura digital.
- O *toast* do AP entra com fade de 150 ms, dura 3 s e tem cor pela gravidade:
  - "AP OFF" com o aviso em âmbar/vermelho, igual ao alarme de desconexão;
  - "AP1 ON" em verde.
- Sem *blur* caro; o fundo de vidro usa o *backdrop* que o `UiBatch` já tem.

## 5. Aceite e testes

| Teste | Aceite |
|---|---|
| `DefaultHudFromPackage` (`tests/WingSim.Tests/HudLayoutTests.cs`, sem GPU: o *layout* é cálculo) | 737/A320: 2 mostradores de N1; um pacote de teste de quadrimotor: 4; um de turboélice: torque+rpm ×4; pacote de teste de helicóptero: Nr, torque, coletivo |
| `HudJsonOverridesAndScriptsAddGauges` | `hud.json` esconde um padrão e acrescenta um; um `HudScript` de teste acrescenta um widget próprio e substitui o de AoA |
| `ResponsiveLayoutFitsCommonAspects` | 16:9, 16:10, 21:9, 4:3, 1280×720 até 3840×2160, escalas 0,8–1,5: nenhum widget fora da tela nem sobreposto |
| `UnitsFollowSettings` | velocidade em kt/km/h/mph, altitude em ft/m, pressão em hPa/inHg pelo `UnitSystem` |
| `BandsFollowPackageLimits` | EGT vermelho a partir de `egt_redline_c`; troca na partida (limite de partida) |
| `InvalidDataShowsDashes` | variável com validade NCD → traços, sem número velho |
| `HudContrastAndLegibility` (captura `--ui-screenshot hud` sobre céu claro, nuvem branca e noite) | contraste de luminância do texto contra o fundo de vidro ≥ 4,5:1 (WCAG 2.x) nas três cenas; altura de dígito ≥ 13 px a 1600×900 |
| `HudCost` (captura) | ≤ 0,15 ms de GPU e ≤ 0,1 ms de CPU por quadro (GTX 1050 Ti, 1600×900); ≤ 6 chamadas de desenho |
| `HudAllocatesNothing` (`AllocationAssert`) | 0 bytes por quadro |

## 6. Prioridade, custo, arquivos

- **Prioridade:** pode vir antes da cabine 3D, logo depois da troca para Vulkan e dos widgets do `Sdk` (E3 §2.2).
  É a primeira coisa visível da biblioteca compartilhada.
- **Esforço:**
  - *layout* + padrão gerado ~4 dias;
  - widgets no estilo externo ~4 dias (compartilhados com a E3);
  - `HudScript` ~2 dias;
  - testes ~2 dias.
- **Arquivos:**

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Sdk/Display/Hud/` (novo) | `HudScript`, `IHudBuilder`, `HudFrame`, `Quantity`, `IUnitFormatter` |
| `src/WingSim.Engine/UI/Hud/` (novo) | `HudLayout`, `HudRenderer`, `DefaultHudFactory`, implementação de `ICanvas2D` sobre o `UiBatch`, `UnitFormatter` |
| `src/WingSim.Engine/UI/FlightDataHud.cs` | vira o *preset* "Dados" |
| `src/WingSim.Packages/PackageDocuments.cs` | `hud.json` (`HudDocument`), bloco `limits`; o `HudItem` antigo é convertido |
| `src/WingSim.Game` | seletor de HUD (Externo, Dados, Desligado) e escala nas Configurações; tecla para alternar |
| pacotes | `hud.json` onde o padrão não basta (A320: FMA resumido no *toast*, N1 com a marca de comando do A/THR) |
| documentos | `docs/AIRCRAFT_PACKAGES.md` §8 (HUD), `docs/CODEMAP.md` (UI/HUD), README do Engine e do Sdk |
