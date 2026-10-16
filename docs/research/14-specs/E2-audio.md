# E2 — Áudio: motor de áudio do WingSim e importador do som do FlightGear

Frente do bloco E (pesquisa 13 §29.2). Hoje o WingSim **não tem som algum** (doc 08 §1). O A320 do FG traz 119 MB de
áudio (209 WAV) e o XML de som. Esta frente define:
- o motor de áudio (mixer próprio, saída pela runtime nativa);
- o modelo físico das fontes;
- o importador do XML de som do FG;
- os aceites medidos.

## Estado (2026-10-16): implementada

O que entrou (detalhes no `src/WingSim.Audio/README.md`, no `docs/CODEMAP.md` "Sound" e no `docs/AIRCRAFT_PACKAGES.md` §17):
- `WingSim.Audio` (sem MonoGame): formato `wingsim.sounds/1`, modelo de fontes no barramento com a semântica do
  `SGXmlSound` do SimGear (conferida contra `simgear/sound/xmlsound.cxx`: produtos de volume e *pitch*, forma
  "subtract", corte em 1) e os acréscimos (eventos a uma taxa, regulares ou de Poisson; variável de parada; termos em dB;
  níveis calibrados em dB SPL; sinais sintetizados), tempo retardado e Doppler exato, ISO 9613-1, reflexão no solo por
  onda esférica (Delany–Bazley, Chien–Soroka, função de Faddeeva), parede dupla da fuselagem com aberturas, mixer sem
  alocação (0,29–0,31 ms por bloco de 10 ms com 128 vozes, medido com a máquina carregada; meta 0,3), gravador
  *offline*, FLAC/WAV, EPNL do Anexo 16.
- Saída pelo FAudio da runtime própria (`Engine/Audio/AudioOutput`, *fork* issue 009), Configurações → Som, mudo no
  menu e na pausa, `--audio-capture`, `--audio-listener`, `--cold-and-dark`, `--set-at`.
- Pacotes: A320-214 (CFM56-5B4) e 737 MAX 8 (LEAP-1B) com o mesmo modelo genérico; `fgimport sounds` e `convert`.
- Aceites medidos: EPNL lateral/sobrevoo/aproximação A320 94,0/88,0/95,3 contra 93,6/86,4/95,3 e 737 89,7/84,7/95,1
  contra 87,4/84,5/94,2 (TCDS de ruído da EASA, ±3); marcha lenta no solo a 45,7 m contra a diretividade medida em
  aviões CFM56 taxiando (ACRP 11-02 Task 8, Fig. 22): A320 média +0,4 dB, pior ângulo 1,7 dB; cabine em cruzeiro
  FL350 M0,78: A320 75,9 dB(A) (74–80 publicado), 737 76,7 dB(A) (737-300: 77,3); modelo de som e cena 0,065 ms por
  quadro no A320 (meta 0,1).
- **Dispositivo real (2026-10-16, depois do relato do dono: o jogo caía ao abrir o som):** as verificações anteriores eram
  todas *offline*; o caminho do dispositivo nunca tinha rodado. Causas e correções no `monogame/issues/010`: o backend
  ALSA do SDL2 escrevia o nome do dispositivo padrão por um ponteiro nulo que o FAudio passa (patch em
  `monogame/runtime/patches/sdl2`), o SDL2 era compilado só com ALSA (o `build.sh` agora exige e lista PipeWire,
  PulseAudio e ALSA) e o runtime não era religado. `--check-audio-device`: 10 s no driver padrão, PipeWire, PulseAudio e
  ALSA, 1000–1001 blocos, 0 *underruns*; 3 min em PipeWire e em ALSA, 18 001 blocos cada (100,0 % do tempo real),
  0 *underruns*, mixagem 0,21 ms por bloco em média (máximo 4,2 e 8,3 ms), quadro 17,1–17,2 ms em média. Quadros de
  ≈ 1 s com a janela visível (relato do coordenador, ALSA) não vinham do som: com PipeWire também (1 037,8 ms), a
  *thread* principal parada em `vkAcquireNextImageKHR` (`drmSyncobjTimelineWait`), a janela em estado normal mas sem
  foco, coberta por outras: o XWayland apresenta a 1 Hz uma janela que o compositor não desenha; com a janela à vista,
  17,0 ms. O `--check-audio-device` agora esconde a janela (salvo `--show-window`), mede o tempo em `Present` e falha
  acima de 50 ms por quadro, dizendo se a espera é na apresentação ou no jogo.
- **Volume de escuta:** a física fica igual (EPNL e dB(A) medidos sem ganho); a reprodução aplica um ganho de
  apresentação que põe a cabine do A320 em cruzeiro em −20 LUFS (ITU-R BS.1770-4, `Audio/Analysis/Loudness`, conferido
  com a EBU Tech 3341): cruzeiro −20,3 LUFS, marcha lenta na pista −34,8, decolagem em TOGA −19,0, fora a 120 m da pista
  −28,4 LUFS com pico −8,9 dBFS (sem clipar); antes, sem ganho, a cabine tocava entre −45 e −60 dBFS. Ajuste
  "Listening level" em Configurações → Som. Piso da cabine: a ventilação dos aviônicos (57 dB(A) [est], dentro do piso
  medido de 60–65 dB(A) de um avião energizado com os *packs*, Özcan & Nemlioğlu 2006) com as barras AC.
- **Zoom e órbita perto dos motores:** a velocidade do ouvinte vinha da diferença de posição da câmera; um passo da roda
  do mouse (10 % da distância num quadro: 6 m a 60 m) virava 360 m/s e dobrava o *pitch* de todo som por um quadro. Agora
  a câmera anda com o avião (sem Doppler de zoom ou órbita). A distância de referência de 30 m (o padrão do FlightGear)
  travava o nível perto dos motores: agora é o tamanho da fonte (entrada e bocais 3 m, jato 10 m, trem 3 m, flapes 8 m),
  com o nível recalculado por espalhamento esférico (igual além de 30 m: EPNL e cabine inalterados). Varredura de zoom
  300 → 15 m: inclinação 15–30 m −0,2 → −30 dB por década; 15 m: 90,0 → 100,7 dB(A). Um novo projeto do filtro de
  caminho entra num *crossfade* de um bloco (`PathFilterGlidesBetweenDesigns`: a troca seca dava 2,3× o salto de inclinação
  do *crossfade*). O degrau entre blocos de 10 ms fica em 1,9 dB de mediana parado ou em movimento: é a flutuação
  estatística do ruído de banda larga em 10 ms (BT ≈ 20), não um defeito; o critério de 0,5 dB só vale para tons.
- Pendente (backlog 08 §1): os avisos da FWC do A320 (CRC, *C-chord*, RETARD, *callouts*), o GPWS e as chamadas de
  cabine esperam a A6 e o Nasal reescrito (o mecanismo `DefineSound`/`sound.<name>.*` está pronto); a APU espera a
  P1.1; o ruído do ar-condicionado espera os *packs* do A320 (válvulas fechadas no grafo importado); a descorrelação
  por turbulência dos dois caminhos do solo; o jato em dois fluxos; saída 5.1; o `PartSixtySoundHarness` (§5.1) sem
  gravação real para comparar.

## 0. Decisões

| # | Decisão | Por quê |
|---|---|---|
| 1 | **Mixer próprio em C#** num projeto novo `WingSim.Audio` (sem MonoGame), saída por um único `DynamicSoundEffectInstance` (estéreo; 5.1 depois), alimentado por um *ring* de blocos pré-alocados; se a latência ou o formato não bastarem, saída direta pelo FAudio da runtime própria (`monogame/runtime`) | O `SoundEffectInstance` do MonoGame limita o *pitch* a ±1 oitava, não tem filtros por voz nem atraso de propagação, e cria uma voz nativa por som. O mixer próprio dá controle, determinismo, teste sem dispositivo e alocação zero |
| 2 | Fontes posicionadas no corpo do avião; escuta na câmera. Atenuação por distância, **absorção atmosférica ISO 9613-1** (com T, umidade e pressão do clima no ponto), **Doppler e atraso de propagação** pela velocidade do som local, diretividade por fonte | Físico e coerente com o resto do simulador (mesma atmosfera) |
| 3 | Cada som pertence a um espaço (`exterior`, `cockpit`, `cabin`); com a escuta dentro da cabine, os externos passam por um filtro de **perda de transmissão da fuselagem** e os internos não; fora, o inverso | Substitui os "volumes internos/externos" do FG por física |
| 4 | Os níveis vêm da simulação (N1, N2, empuxo, q̄, escorregamento do pneu, chuva…) por funções declaradas por som; amostras do FG são reutilizadas (GPL-2.0, com créditos) | A "animação sonora" segue a regra da E1: só variáveis da física |
| 5 | Importador `fgimport sounds`: XML de som do FG → `sounds.json` do pacote + lista de pendências | 209 WAV e centenas de regras não se escrevem à mão |
| 6 | Aceite: externo nos pontos de certificação de ruído (EPNL pelo Anexo 16 contra o TCDS de ruído da EASA); cabine em dB(A) e terços de oitava contra o publicado; método do 14 CFR Part 60 onde houver gravação | Os dados de som do Part 60 (gravações do fabricante) não são públicos; o ruído de certificação é |

## 1. O que existe

- Nenhum código de áudio em `src/` (nenhum uso de `Microsoft.Xna.Framework.Audio`).
- A runtime própria compila o FAudio estático (`monogame/runtime`, pesquisa 12 §234-235, §457), então o caminho do
  `SoundEffect`/`DynamicSoundEffectInstance` do MonoGame Native está disponível.
- Variáveis físicas que alimentam o som:
  - `engines.N.n1_pct/n2_pct/thrust_n/egt_c/reverser_pct/state/starter/ignition`;
  - `airdata.tas`, `airdata.qbar_pa`, `airdata.mach`;
  - `gear.*.wheel_speed_mps`, `.load_n`, `.wow`, deslizamento e travamento (`TyreModel`, `AntiSkid`);
  - toque (`ContactPointsComponent`/`TouchdownMonitor`: razão de afundamento);
  - `surfaces.*` (flaps, trem, spoilers: ruído aerodinâmico);
  - `weather.*` e o meio (chuva, granizo);
  - `aero.*.buffet`, `aero.speedbrake.buffet`;
  - `warnings.*`.
- FG (`assets/aircraft/FlightGear/A320-family`):
  - `Sounds/` com `A320-common-sound.xml`, `cfm56-sound.xml`, `leapx-sound.xml`, `v2500-sound.xml` e as pastas
    `Announce`, `Cockpit`, `Effects`, `GPWS`, `Hydraulic`, `SASA`;
  - `Systems/*-sound.xml` (regras de propriedade que preparam parâmetros de som);
  - `Systems/a320-audio.xml` (lógica de áudio de cabine).
  - Só o `cfm56-sound.xml`: 102 `<volume>`, 88 `<pitch>`, 172 `<condition>`, 102 `<position>`, 38 `<orientation>`,
    40 `<reference-dist>`, modos `looped` 88 e `once` 14.
- Créditos de terceiros no FG: `Docs/THANKS.md` cita, por exemplo, um som CC0 do Freesound. Cada WAV reutilizado
  precisa da sua origem no `CREDITS.md`; os sem origem clara ficam fora até verificar.

## 2. Arquitetura

```
Simulation (passo fixo) ──bus──► SoundModel (thread principal, por quadro)
                                   │  avalia sounds.json: condições, volume, pitch, posição → bloco de parâmetros
                                   ▼  (troca sem trava: buffer triplo de structs)
                                 Mixer (thread de áudio, blocos de 10 ms)
                                   │  vozes: amostragem, reamostragem (Doppler, pitch), filtros, atraso, pan
                                   ▼
                                 AudioOutput (Engine: DynamicSoundEffectInstance ou FAudio direto)
```

- `WingSim.Audio` (novo; depende de `Core`, `Sdk`, `Packages`; referenciado por `Engine`). Contém:
  - `SoundDocument` (`sounds.json`), `SoundModel` (avaliação), `Mixer`, `Voice`, DSP (biquads, filtro de absorção,
    linha de atraso, reamostrador), `ThirdOctaveAnalyzer` (para testes), decodificador WAV/Ogg (Vorbis só se houver
    licença compatível: NVorbis é MIT; senão só WAV/FLAC).
  - Sem MonoGame: tudo testável sem dispositivo. Aresta nova no grafo (CODEMAP, `ArchitectureTests`).
- `Engine/Audio/AudioOutput`: o único ponto com MonoGame;
  - pede blocos ao mixer no evento `BufferNeeded`;
  - 3 blocos de 480 quadros a 48 kHz: latência ≈ 30 ms;
  - converte float → PCM 16 bits num *buffer* reutilizado.
- Alocação zero por quadro e por bloco:
  - vozes pré-alocadas (128);
  - amostras decodificadas na carga em `float[]` (ou `short[]` para economizar);
  - *loops* longos (> 20 s) lidos do disco em *ring* por uma thread de E/S.
- Determinismo: o mixer recebe parâmetros com o carimbo do passo de simulação. Um modo *offline* renderiza áudio a
  partir de um traço gravado (testes, *replay* da A7).

## 3. Modelo físico

### 3.1 Propagação

- Posição da fonte:
  - no corpo (espaço do modelo do pacote → corpo pelo mapeamento do `CLAUDE.md`) → mundo pela pose do avião
    interpolada;
  - a escuta é a câmera (orientação para o pan).
- Atenuação geométrica: 20·log₁₀(r/r_ref), com r_ref por fonte (o `reference-dist` do FG), sem atenuar dentro de
  r_ref, e corte em `max-dist`.
- Absorção atmosférica ISO 9613-1:
  - α(f; T, RH, p) em dB/m;
  - aplicada como banco de filtros de baixa ordem cuja resposta segue α·r nos terços de oitava de 63 Hz a 16 kHz;
  - aproximação: biquad *shelf* + passa-baixas de 1ª ordem ajustados por mínimos quadrados a cada 100 ms; erro
    ≤ 1 dB até 8 kHz para r ≤ 3 km (teste).
- **Atraso de propagação e Doppler:**
  - a voz lê a fonte no tempo retardado t − r/c, com c = velocidade do som do ar no ponto médio
    (`AtmosphereSample.SpeedOfSound`);
  - a taxa de leitura é (1 − ṙ/c)⁻¹ aplicada ao *pitch*, onde ṙ é a taxa de variação da distância (fonte e escuta
    móveis);
  - os parâmetros (nível, *pitch*) também são lidos no tempo retardado, de um histórico curto por fonte (2 s a
    20 Hz).
  - Resultado: numa passagem a 300 m, o som chega ~0,9 s depois, com a mudança de tom certa.
- Reflexão no solo (Lloyd's mirror): uma imagem da fonte abaixo do chão, com fase e o coeficiente de reflexão do
  terreno (asfalto ≈ rígido, grama ≈ Delany–Bazley simplificado). Só para fontes externas com a escuta fora do
  avião; P2.

### 3.2 Fontes

| Fonte | Variáveis | Modelo |
|---|---|---|
| Motor: fan e *buzzsaw* | N1, Mach da ponta da pá | tom de passagem de pá BPF = N1_rpm/60 × número de pás (CFM56-5B: 36 pás [verificar TCDS]; LEAP-1A: 18) com harmônicas; acima do Mach de ponta sônico, tons de múltiplos do rotor (*buzzsaw*); diretividade dianteira (lóbulo da entrada) |
| Motor: jato | velocidade do jato ~ empuxo/ṁ | ruído de jato ∝ V_j⁸ (Lighthill), diretividade traseira (pico 140–150° do eixo de entrada) |
| Motor: núcleo, combustão | N2, fluxo de combustível | *loops* do FG cruzados por N2 |
| Partida, ignição | `engines.N.starter`, `ignition` | eventos e *loops* do FG |
| Reverso | `reverser_pct` | amostras + nível ∝ empuxo reverso |
| Aerodinâmico (fuselagem, para-brisa) | q̄, Mach | nível de cabine ≈ 50·log₁₀(V) + C (camada limite turbulenta; calibração por dB(A) publicado em cruzeiro) |
| Trem e flaps estendidos | posição × V | dipolo ∝ V⁶ (Lighthill/Curle), espectro de banda larga com pico por tamanho |
| Spoilers / *buffet* | `surfaces.speedbrake.deg`, `aero.*.buffet` | banda baixa modulada |
| Rodagem | velocidade da roda, rugosidade da pista (World), juntas | ruído de rolamento + impulsos nas juntas pela distância percorrida |
| Toque | razão de afundamento, carga | impulso com energia ∝ (V_s)² e carga pico |
| Pneu (chiado) | escorregamento do `TyreModel` | ativa acima do escorregamento limiar, nível ∝ escorregamento × carga |
| Chuva e granizo | taxa de precipitação do meio, V | impactos estocásticos (taxa ∝ intensidade × V) com semente determinística |
| Sistemas | `hydraulic.ptu.active` ("latido" do PTU do A320), bombas, APU, *packs*, ventiladores de aviônicos | amostras do FG ligadas às variáveis de A3 |
| Cabine | cliques de interruptor (`cockpit.json` `sound`), avisos do FWC (A6), GPWS | amostras; avisos como espaço `cockpit` sem atenuação |

### 3.3 Espaços e perda de transmissão

- Com a escuta no espaço `cockpit` (câmera dentro do volume da cabine do pacote, `cockpit.json`):
  - fontes `exterior` passam pelo filtro TL(f) da fuselagem: lei de massa ≈ 20·log₁₀(f·m_s) − 47 dB, com m_s a
    massa superficial da parede [est ~ 10–15 kg/m² com isolamento], limitada por frequências de coincidência;
  - mais a abertura (janela, porta aberta) que reduz a TL;
  - tudo em terços de oitava.
- Espaço `cabin` (câmera na cabine de passageiros) do mesmo modo, com outra TL e as fontes `cabin`.
- Escuta fora: as fontes `cockpit` não tocam, exceto as que o pacote marcar como audíveis por fora (porta aberta).

## 4. `sounds.json` do pacote e importador do FG

### 4.1 Formato

```jsonc
{
  "sounds": [
    { "name": "eng1_fan", "file": "sounds/cfm56/fan.wav", "mode": "loop", "space": "exterior",
      "position": [-11.0, -5.75, 1.8], "directivity": { "axis": [1, 0, 0], "table": "fan_inlet" },
      "refDistanceM": 30, "maxDistanceM": 6000,
      "when": "engines.1.n1_pct > 5",
      "volume": [ { "var": "engines.1.n1_pct", "table": [[5, 0.0], [20, 0.4], [80, 0.9], [100, 1.0]] } ],
      "pitch":  [ { "var": "engines.1.n1_pct", "factor": 0.01, "offset": 0.2 } ] },
    { "name": "ptu_bark", "file": "sounds/hyd/ptu.wav", "mode": "loop", "space": "cockpit",
      "when": "hydraulic.ptu.active >= 0.5", "volume": [ { "value": 0.8 } ] }
  ],
  "directivity": { "fan_inlet": [[0, 0], [30, -1], [60, -4], [90, -9], [120, -15], [180, -20]] }  // dB × ângulo
}
```

- `when`: condição na mesma gramática compilada da A2 (switch/test). Os nomes já vêm resolvidos para *handles* na
  carga.
- `volume`/`pitch`: lista de termos multiplicados; cada termo é `value`, ou `var` com `factor`/`offset`/`type`
  (`lin`, `log`, `ln`, `sqrt`, `inv`, `abs`)/`min`/`max`, ou `table`. É a semântica do FG
  (`$FG_ROOT/Docs/README.xmlsound` [conferir se *pitch* também multiplica]).
- `mode`: `loop`, `once` (na borda de subida de `when`), `inTransit` (toca enquanto a variável muda, como o
  *in-transit* do FG, para atuadores).
- Ganchos de script: `Sdk/Audio/ISoundControl` (por *handle*: `Play`, `Stop`, `SetParam(i, v)`) para sons cuja
  lógica é procedural (anúncios do FWC com fila e prioridade). Sem alocação.

### 4.2 Importador

`tools/fgimport sounds <arquivo de som do FG>`:
- lê `<fx>` e cada `<sound>`: `name`, `path`, `mode`, `condition`, `volume`/`pitch` (`property`, `factor`, `offset`,
  `type`, `min`, `max`, `expression`), `position` (FG: x para trás, y à direita, z para cima → espaço do modelo do
  WingSim), `orientation` (`inner-angle`, `outer-angle`, `outer-gain` → `directivity` de cone), `reference-dist`,
  `max-dist`, `type`;
- mapeia propriedades pelo mesmo `import/fg-property-map.json` da A2 §3.4;
- substitui as propriedades de volume interno/externo do FG (`/sim/sound/internal-custom` etc.) pelo `space`;
- copia os WAV usados para `data/aircraft/<id>/sounds/`, com hash, e escreve a lista de créditos;
- `SOUNDS-IMPORT.md`: sons importados, propriedades sem produtor, expressões sem equivalente, WAVs sem origem;
- as regras de `Systems/*-sound.xml` (property-rules) são importadas pela A2 como grafo; os sons leem as saídas
  delas.

## 5. Aceite e testes

### 5.1 Referências

- **Ruído externo de certificação:**
  - EASA TCDS-N do A320 (níveis EPNdB por variante e peso, nos pontos de aproximação, sobrevoo e lateral do ICAO
    Anexo 16 Vol. I, cap. 3/4) [verificar o documento e a tabela por variante];
  - o teste voa o perfil de certificação no `SimHarness`, renderiza o áudio *offline* no microfone de 1,2 m,
    calcula os terços de oitava a cada 0,5 s e o **EPNL** pelo procedimento do Anexo 16, Apêndice 2 (PNL, correção de
    tom, duração);
  - aceite: |ΔEPNL| ≤ 3 EPNdB em cada ponto (a incerteza de um modelo de fonte semiempírico; refinável).
- **Cabine:**
  - nível em cruzeiro (FL350, M0,78) na posição do piloto: [est 75–80 dB(A)], fonte a buscar em literatura de ruído
    de cabine de comando do A320 (estudos de exposição ocupacional publicados);
  - espectro em terços de oitava se encontrado.
- **Método do Part 60:**
  - 14 CFR Part 60, Apêndice A, teste de som da Tabela A1A e Anexo 3: comparação por terço de oitava de 50 Hz a
    16 kHz em condições definidas (pronto para partida, marcha lenta, corrida de decolagem, subida, cruzeiro,
    speedbrake, aproximação, pouso) com tolerância média de ±5 dB por banda [verificar valores];
  - o `PartSixtySoundHarness` existe para quando houver gravação (feita pelo dono num voo real, com cuidado, ou de
    fonte com licença).

### 5.2 Testes (sem dispositivo de áudio)

| Teste | Arquivo | Aceite |
|---|---|---|
| `DopplerAndDelayAreExact` | `tests/WingSim.Tests/Audio/PropagationTests.cs` | fonte senoidal passando a 100 m/s a 300 m: frequência recebida = f·c/(c − v·cos θ) a 0,1 %; chegada com atraso r/c ± 1 amostra |
| `AtmosphericAbsorptionFollowsIso9613` | idem | atenuação por terço de oitava a 1 km, 15 °C, 70 % UR: ≤ 1 dB de diferença até 8 kHz contra a tabela da ISO 9613-1 |
| `InverseDistanceLaw` | idem | −6,0 ± 0,1 dB por dobro de distância fora de r_ref |
| `FuselageTransmissionLossApplied` | `Audio/SpaceTests.cs` | escuta na cabine: fonte externa com o TL(f) do pacote ± 0,5 dB |
| `FgSoundImportSemantics` | `Audio/FgSoundImportTests.cs` | XML mínimo com `volume`/`pitch` multiplicados, `type log`, `min/max`, condição → mesmos valores que a fórmula do FG |
| `MixerAllocatesNothing` | `Audio/MixerTests.cs` (`AllocationAssert`) | 0 bytes por bloco e por atualização de parâmetros com 128 vozes |
| `MixerCpuBudget` | idem (benchmark, sem falhar no CI lento) | ≤ 0,3 ms por bloco de 10 ms com 128 vozes num núcleo do PC do dono |
| `CertificationNoiseEpnl` | `Audio/CertificationNoiseTests.cs` | §5.1, por ponto e variante disponível |
| `OfflineRenderIsDeterministic` | `Audio/MixerTests.cs` | o mesmo traço gera o mesmo PCM, bit a bit |

## 6. Prioridade, custo, dependências

- **Prioridade:** depois da troca para Vulkan, em paralelo com a E1. O núcleo (`WingSim.Audio`, testes *offline*)
  pode ser escrito antes, porque não usa GPU.
- **Esforço:**
  - mixer + DSP + saída ~2 semanas;
  - modelo de fontes ~1,5 semana;
  - importador FG ~1 semana;
  - EPNL e testes de aceite ~1 semana.
- **CPU:**
  - mixer < 0,3 ms a cada 10 ms em thread própria (< 3 % de um núcleo);
  - `SoundModel` < 0,1 ms por quadro na thread principal.
- **Memória:** amostras do A320 em PCM 16 bits ≈ 120 MB se tudo for carregado; *loops* longos em *streaming* → meta
  ≤ 64 MB residentes.
- **Dependências:** `WingSim.Audio` ← `Core`, `Sdk`, `Systems` (o *bytecode* das expressões dos termos), `Packages`;
  `Engine` → `WingSim.Audio`. Nada abaixo de `Engine`
  usa MonoGame.

## 7. Arquivos

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Audio/` (novo) | mixer, vozes, DSP, `SoundDocument`, `SoundModel`, análise em terços de oitava, EPNL (para testes) |
| `src/WingSim.Engine/Audio/AudioOutput.cs` (novo) | saída MonoGame/FAudio, ciclo de vida, dispositivo |
| `src/WingSim.Sdk/Audio/ISoundControl.cs` (novo) | gancho de scripts |
| `src/WingSim.Packages/` | `sounds.json` no manifesto |
| `src/WingSim.Game/` | volume mestre/categorias nas Configurações; mudo na pausa |
| `tools/fgimport` | `sounds` |
| documentos | `docs/AIRCRAFT_PACKAGES.md` (som), `docs/CODEMAP.md` (Audio), README do projeto, `ArchitectureTests`, `CREDITS.md` (WAV do FG e terceiros) |
