# E6 — Estímulos ao piloto: *motion cueing*, câmera vestibular, *G-seat*, *buffet* e vibração físicos, *control loading* e atraso de transporte

Frente do bloco E, do item 8 das revisões externas (pesquisa 13 §32) e das §29.7 e §29.8 da pesquisa 13. Tudo o que
o piloto **sente** sai das grandezas físicas que o FDM já calcula (força específica e taxas no posto, separação,
choque, trem, motores, momentos de charneira), nunca de ruído inventado — o mesmo princípio do pedido antigo "câmera do
cockpit tremendo na pista".

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | ***Washout* clássico** (Reid & Nahon 1985) com **coordenação de inclinação** (*tilt coordination*) limitada abaixo do limiar de percepção de rotação (~3°/s [est]), cinemática inversa de plataforma Stewart de 6 DOF, saída opcional por UDP com esquema próprio | O algoritmo de referência da indústria, parametrizável para qualquer plataforma; sem plataforma, nada roda |
| 2 | **Sem plataforma, a câmera recebe um *cue* vestibular**: modelo de órgãos otolíticos e canais semicirculares (Telban & Cardullo, NASA/CR-2005-213747) dirige um modelo de cabeça e pescoço (massa-mola-amortecedor) pela força específica e pelas taxas no posto do piloto | O piloto de mesa percebe aceleração pela câmera; a resposta tem a dinâmica do corpo, não a do avião |
| 3 | **Fontes físicas de vibração**: *buffet* de estol (separação de Goman–Khrabrov por faixa, energia de flutuação ∝ q̄·área separada), *buffet* de Mach (separação por choque, A8), flapes, freio aerodinâmico, trem (rugosidade da pista, rodas, amortecedor), motores (N1/N2 e desbalanceamento), modos da fuselagem (S2); cada uma com espectro (frequências e amplitudes) que vai à câmera, ao *force feedback*, ao som (E2, baixa frequência) e à plataforma | Mesma origem para todos os canais; a QTG 3.g pede os picos dentro de 1–2 Hz dos do avião |
| 4 | ***Control loading*** como modelo de dados por comando: *breakout*, gradiente, atrito, amortecimento, detentes, trim, massa; nos comandos reversíveis, força pelo **momento de charneira** (A3 §3.3); *stick shaker*/*pusher*; ***backdrive*** do piloto automático onde o avião o tem (Boeing sim; *sidestick* da Airbus não); saída para *joystick* com *force feedback* pelo SDL2 *haptic* do runtime | Os pacotes declaram o comportamento do comando real; o 737 já calcula a força na coluna (`FlightControls.cs`) |
| 5 | **Atraso de transporte** medido de ponta a ponta por canal (visual, instrumento, movimento, som), sincronizado; aceite pela D §4: ≤ 150 ms (texto verificado da EASA para FFS C/D), meta 100 ms | As revisões e a coordenação esperam 100 ms para C/D na FAA (tabela em imagem, a confirmar) |

Incertezas: a percepção vestibular tem limiares variáveis entre pessoas; os parâmetros do *washout* são de
sintonia (não há "valor certo"); as forças de comando do A320 (*sidestick*) só no FCOM derivado [verificar].

## 1. O que existe

- Força específica no olho do piloto: `FlightDynamics/Auxiliary/AirDataPublisher.cs:63-65` (`motion.pilot.nx|ny|load_factor`,
  com ω̇ × r e ω × (ω × r)); taxas `motion.p|q|r_dps`.
- Separação por faixa e fração estolada: `aero.<surface>.stalled` (`AeroSurfaceComponent.cs:336`).
- Trem: forças e cursos por perna (`gear.<strut>.*`), rugosidade de pista (`World`), toque (`TouchdownMonitor`).
- Motores: `engines.N.n1_pct`, `.vibration` (A1).
- Sensação da coluna do 737: script `FlightControls.cs` (gradiente, EFS), `B737ColumnFeelTests`.
- Entrada: `Engine/Input/FlightInput`, bindings e eixos (A1); o runtime nativo tem SDL2 (`monogame/runtime`), com a API
  de *haptics*.
- Captura assíncrona para medir atraso: `GraphicsDevice.BeginFrameCapture`/`TryPopFrame` (fork do MonoGame).

## 2. Modelo

### 2.1 Plataforma de movimento (opcional)

- Entradas: força específica e taxas no ponto de referência do piloto (S2 `motion.station.cockpit`).
- Canais: translacional (filtro passa-alta de 3ª ordem por eixo, Reid & Nahon), rotacional (passa-alta de 2ª ordem),
  coordenação de inclinação (passa-baixa da força específica sustentada → inclinação da cabine, limitada em taxa).
- Cinemática inversa da Stewart pelos pontos de fixação do arquivo da plataforma; saturação suave nos limites de curso.
- Saída: UDP com o esquema `wingsim.motion/1` (pose desejada, acelerações, vibração em banda); nenhum protocolo de
  terceiros embutido.

### 2.2 *Cue* vestibular na câmera

- Modelo de otólitos (força específica → sensação) e canais (taxas → sensação) com as constantes de Telban & Cardullo;
  o erro entre a sensação do avião e a da câmera parada vira um deslocamento e uma rotação da cabeça (pescoço
  massa-mola-amortecedor, frequência 1–3 Hz [est]), limitado e com retorno.
- Somado ao espectro de vibração (§2.4) no eixo vertical e lateral.
- Ajuste do usuário: ganho (0–100 %), e desligado em VR (enjoo).

### 2.3 *G-seat*

- Pressões no assento e no encosto por força específica sustentada (passa-baixa) e vibração; saída no mesmo UDP.

### 2.4 *Buffet* e vibração

| Fonte | Espectro [est, sintonizar contra a QTG 3.g quando houver dado] |
|---|---|
| *Buffet* de estol | banda 5–15 Hz, amplitude ∝ q̄·Σ(área separada) (Goman–Khrabrov) |
| *Buffet* de Mach | banda 10–20 Hz, amplitude pela separação por choque (A8) |
| Flapes, freio aerodinâmico, trem baixado | banda larga, amplitude ∝ q̄ e posição |
| Trem no solo | rugosidade da pista × velocidade (espectro espacial da pista → temporal), emendas, roda do nariz |
| Motores | 1× N1 e N2 (desbalanceamento) com amplitude por `engines.N.vibration` |
| Modos da fuselagem (S2) | as frequências modais |

- O espectro é **filtrado pelo caminho estrutural até o posto** (modos da S2) antes de ir aos canais.

### 2.5 *Control loading*

- Por comando (`cockpit.json`/`flight_model.json` do pacote): *breakout*, gradiente (função de q̄ quando o avião tem
  *feel* variável), atrito, amortecimento, detentes, trim (desloca a posição neutra), massa e batentes.
- Comandos reversíveis: força = momento de charneira (A3 §3.3) / braço + mola do *tab*; *blow-down* do leme e do
  aileron emerge.
- *Stick shaker* (frequência e amplitude do pacote), *stick pusher* (força e duração; EASA 2.a.10 ±10 % ou ±2,2 daN).
- *Backdrive*: o AP move a coluna/manetes do 737 (A5 e A1 `autothrottle: "driven"`); o *sidestick* do A320 não se move.
- *Force feedback*: efeitos de mola, amortecedor e periódico do SDL2 (`SDL_HapticEffect`) atualizados a 100–250 Hz numa
  thread de entrada; o *joystick* recebe a força calculada, saturada pela capacidade do aparelho.

### 2.6 Atraso de transporte

- Medido como na D §4 por canal; o movimento mede o instante em que a saída UDP muda; o som, o *buffer* do mixer (E2).
- Sincronização: todos os canais leem o mesmo estado interpolado do quadro (`SimulationSession.Alpha`).

## 3. Entradas e saídas, dependências, frequência

- **Barramento:** `cue.camera.*` (deslocamento e rotação da cabeça), `cue.vibration.*` (bandas), `controls.<axis>.force_n`
  (força calculada por comando), `cue.motion.*` (pose da plataforma).
- **Dependências:** `FlightDynamics` (fontes), `Sdk` (modelo de *control loading* reutilizável pelos scripts),
  `Engine` (câmera, SDL *haptics*, UDP), `Game` (configurações). Nenhuma aresta nova.
- **Frequência:** *cueing* e vibração no quadro (com o estado interpolado); *force feedback* a 100–250 Hz; UDP a 60–500 Hz
  conforme a plataforma.

## 4. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `WashoutFiltersMatchReidNahon` | `tests/WingSim.Tests/Cueing/WashoutTests.cs` | resposta em frequência dos filtros = a função de transferência projetada ±1 %; degrau de 0,2 g sustentado: a plataforma volta ao neutro e a inclinação coordenada chega ao ângulo arcsin(0,2) com taxa ≤ 3°/s |
| `StewartInverseKinematics` | idem | pose → comprimentos dos atuadores → pose (ida e volta) a 1e-9 m |
| `VestibularCueFollowsSpecificForce` | `Cueing/CameraCueTests.cs` | degrau de n_z de 0,3 g: a cabeça desce e volta com a dinâmica do pescoço configurada; zero cue com o avião parado |
| `BuffetFromSeparatedStrips` | `Cueing/VibrationTests.cs` | aproximação ao estol: amplitude cresce com a fração estolada e q̄; zero com escoamento colado |
| `RunwayRoughnessSpectrumScalesWithSpeed` | idem | frequência dominante ∝ velocidade sobre a pista de rugosidade conhecida |
| `ColumnForceFromHingeMoment` | `Cueing/ControlLoadingTests.cs` | comando reversível de teste: força = H/braço ±1 %; *blow-down* acima de uma q̄ |
| `StickPusherForce` | idem | força e duração do pacote; tolerância da EASA 2.a.10 |
| `AutopilotBackdrivesBoeingNotAirbus` | idem | 737 com AP: coluna segue o comando; A320: *sidestick* parado |
| `TransportDelayPerChannel` | captura (D §4) | visual e instrumento ≤ 150 ms (meta 100), movimento e som medidos e registrados |
| `CueingAllocatesNothing` | `AllocationAssert` | 0 B por quadro |

## 5. Prioridade, custo, arquivos

- **Prioridade:** P2 depois do Vulkan (câmera e FFB); o modelo de *control loading* e as fontes de vibração podem vir
  antes (CPU, testáveis).
- **Esforço:** *washout* e Stewart ~4 dias; *cue* vestibular ~3 dias; vibração ~4 dias; *control loading* e FFB
  ~5 dias; atraso ~2 dias (com a D).
- **CPU:** < 20 µs por quadro; FFB numa thread própria leve.

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Sdk/Control/ControlLoading.cs` (novo) | modelo de força por comando |
| `src/WingSim.FlightDynamics/` | fontes de vibração (`VibrationSources`) a partir dos componentes |
| `src/WingSim.Engine/Cueing/` (novo) | `ClassicalWashout`, `StewartPlatform`, `VestibularCameraCue`, `GSeat`, `MotionUdp`, `ForceFeedback` (SDL *haptics*) |
| `src/WingSim.Engine/Cameras` | cabeça e pescoço |
| `src/WingSim.Game` | configurações (ganhos, dispositivos), `--check-latency` (com a D) |
| pacotes | *control loading* por comando, *shaker*/*pusher* |
| documentos | CODEMAP (input, cameras, cueing), README do Engine, `AIRCRAFT_PACKAGES.md` |

## 6. Referências

- Reid, L. D.; Nahon, M. A., *Flight simulation motion-base drive algorithms*, UTIAS Report 296 (1985).
- Telban, R. J.; Cardullo, F. M., *Motion cueing algorithm development: human-centered linear and nonlinear approaches*,
  NASA/CR-2005-213747 (domínio público).
- EASA CS-FSTD(A) Issue 2, testes 2.a.10, 3.*, 4.a (D §3).
- ISO 2631-1 (vibração no corpo inteiro): não livre, citada.
