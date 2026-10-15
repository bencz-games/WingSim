# T1 — Tráfego IA, tráfego real ao vivo, veículos de solo e *pushback*

**Decisão do dono (2026-10-14, "SUMA importância"):** tráfego aéreo IA, veículos de solo dos aeroportos, *pushback* e
controle de tráfego aéreo são requisitos. O ATC está na [T2](T2-ats-controle-de-trafego.md). Esta frente cobre os
aviões IA, o **tráfego real ao vivo** (recurso planejado, com camada de fontes plugável), os veículos de solo, o
*pushback* do usuário e o **render barato** do tráfego. A pesquisa 13 só os citava (§18, §29.16).

## 0. Decisões e incertezas

| # | Decisão | Por quê |
|---|---|---|
| 1 | Avião IA **não roda o FDM completo**: modelo de **massa pontual** (equações de energia total, polar de arrasto, empuxo e consumo por fase), derivado do `performance.json`/FDM dos nossos pacotes quando há o tipo, e de um modelo aberto (OpenAP) ou de ajustes nossos quando não há | 100 aviões a 240 Hz com o FDM completo não cabem; a massa pontual é o padrão de ATM (BADA, OpenAP) |
| 2 | **Nível de detalhe da simulação**: um IA perto do usuário (esteira relevante, mesma pista, tráfego próximo) **troca para o FDM completo** quando há pacote do tipo, com o estado casado por trimagem (`AircraftPlacement`) | Esteira, separação e o encontro precisam da física real onde o usuário pode senti-la |
| 3 | O **BADA da EUROCONTROL não é usável**: licença própria, sem redistribuição, incompatível com um projeto GPL | Registro explícito, para não voltar à discussão |
| 4 | **Tráfego real ao vivo** por uma camada `ILiveTrafficSource` com modelo de estado comum; cada provedor com licença e termos numa tabela (§5), **conferidos pelo dono**; nada é redistribuído no repositório nem nos *releases* sem licença que permita; modo offline = horários sintéticos | Recurso planejado; as licenças dos agregadores de ADS-B variam e mudam |
| 5 | **Render de tráfego com orçamento duro**: cadeias de LOD *low-poly* por tipo geradas no nosso pipeline Blender (decimação + mapas de normal e AO assados do modelo completo), *impostors* a distância, atlas por tipo, pinturas como troca de textura, instanciação por tipo e LOD, partes animadas só nos LODs próximos; **≤ 1,0 ms de GPU e ≤ 150 draw calls para 100 aviões IA** (GTX 1050 Ti, High, 1600×900, SBGR na hora de pico) | O dono quer tráfego denso sem "fritar" a GPU; o orçamento é medido, não estimado |
| 6 | **Veículos de solo** seguem a rede de vias de serviço do OSM (já extraída), com regras de prioridade (avião primeiro), param e liberam o envelope do *stand* quando o avião se move; coreografia de *turnaround* com tempos dos documentos de planejamento | Pátio vivo e coerente com o avião; tempos publicados (Airbus AC §5) |
| 7 | ***Pushback* do usuário** por força externa na roda do nariz (componente `external.force`, doc 10 §3.13), com o rebocador como veículo físico simples; nunca teletransporte roteirizado | A física do trem, do atrito e do ângulo de reboque decide; limites de ângulo e velocidade do AC |

Incertezas:
- licença do OpenAP: o GitHub (`junzis/openap`) mostra LGPL-3.0; um espelho antigo, GPL-3.0 [verificar o `LICENSE`];
  LGPL-3.0/GPL-3.0 com o WingSim GPL-2.0-or-later exige distribuir o conjunto sob GPL-3 — e o pacote do A320 do FG
  é GPL-2.0 (conferir se "-only"); alternativa segura: **ajustes nossos** a partir de dados públicos;
- o grafo de táxi ainda não existe como grafo: há caminhos de taxiway, *taxilanes*, *lead-ins*, pontos de espera e
  *stands* (`AirportFeatures`); a T1 constrói o grafo (§2.3);
- os termos de cada provedor de ADS-B (§5) mudam: o dono confere antes de ativar.

## 1. O que existe

- Aeroportos: `src/WingSim.World/Airports/AirportFeatures.cs:54, 142-183` (caminhos de taxiway por tipo — taxiway,
  *taxilane*, *lead-in* —, aprons, *stands*, pontos de espera, prédios), `AirportLayout`, `StandEnvelope` (envelope do
  avião estacionado e folga do Anexo 14), `RunwayLineUp`, vias de serviço (`PavementGeometry.cs:896-918`
  `AddServiceRoads`), pontes de embarque como mobiliário (`AirportFurniture.cs:82-100`), `AirportCatalog`
  (OurAirports: pistas, frequências, lista de *stands*).
- Acompanhantes estacionados estáticos: `Game/WingSimGame.Companions.cs:9-23` (`--parked`, carregados como o avião e
  desenhados parados).
- Avião por entidade: `Simulation/AircraftEntity.cs` (cada um com FDM), `AircraftPlacement` (colocação no solo e no ar
  por trimagem), `CgForNoseGearAt` (parar no ponto do *stand*).
- Render: `ModelRenderer` (lotes por material com paleta de nós, instâncias, `DrawCalls` por passe),
  `Lights/LightSpriteRenderer` (luzes do avião como *sprites* com ofuscamento CIE 146), `--gpu-timing`, captura com
  relatório de *draws*.
- Desempenho validado dos pacotes: `performance.json` (calculadora), testes de subida/cruzeiro/descida do 737 e do A320.
- Esteira (B5), *transponder*/ADS-B e TCAS (A4/A6), *jet blast* (A9), caminhões de degelo (C).

## 2. Aviões IA

### 2.1 Modelo de massa pontual

- Estado: posição (lat, lon, altitude), velocidade verdadeira, rumo, ângulo de trajetória, massa, configuração (flapes,
  trem, *spoilers*), fase.
- Dinâmica: (T − D)·V = m·g·dh/dt + m·V·dV/dt (energia total), D = ½ρV²S(C_D0,conf + k·C_L²), T pela fase (TOGA, CLB,
  idle), consumo pelo TSFC; curva com inclinação limitada (25–30° em rota, 15° em procedimentos) e taxa de rolamento;
  vento do campo (B1) somado.
- Parâmetros por tipo:
  - **pacote existente** (737, A320; os tipos arquivados na P1 voltam pelos pacotes da *tag*): polares e empuxo extraídos do FDM com o `AeroProbe` e o
    `performance.json` (ajuste automático, teste de coerência);
  - **sem pacote**: OpenAP [licença a confirmar] ou **ajustes nossos** por categoria (peso máximo, envergadura,
    motores), com as dimensões da FAA *Aircraft Characteristics Database* (domínio público) e os designadores ICAO
    (Doc 8643).
- Atualização a 10–20 Hz (não 240 Hz); interpolação para o render.

### 2.2 Nível de detalhe da simulação

| Distância/situação | Modelo |
|---|---|
| Longe (> 10 NM, ou fora da área do aeroporto do usuário) | massa pontual a 2–5 Hz |
| Área terminal | massa pontual a 10–20 Hz, gera esteira (B5) e ADS-B |
| Perto (mesma pista, < 3 NM na aproximação final/decolagem atrás ou à frente do usuário, ou < 2 envergaduras de esteira relevante) | **FDM completo** do pacote (`AircraftEntity`) com piloto automático (A5 genérico ou o `SimHarness`-AP), se houver pacote; senão continua massa pontual |
| No solo perto do usuário (< 300 m) | táxi cinemático no grafo com o trem físico opcional |

- Troca para FDM: o estado da massa pontual vira condição inicial (trimagem com `PlaceInAir`/`PlaceOnGround`), sem
  salto de posição (≤ 0,5 m) nem de velocidade (≤ 0,5 kt) — teste.
- No máximo 2–3 IAs com FDM completo ao mesmo tempo [medir CPU].

### 2.3 Fases, grafo de táxi e procedimentos

- **Grafo de táxi** construído na carga do aeroporto a partir dos caminhos do OSM: nós nas interseções e nos pontos
  de espera, arestas com comprimento, largura, tipo (taxiway, *taxilane*, *lead-in*), sentido (quando marcado),
  restrições de envergadura (letra de código pela largura e pelo Anexo 14) e nomes; *stands* ligados pelos *lead-ins*.
- Rotas por A* com custo de distância + curvas + restrições; reservas de trechos para evitar conflito (a T2 autoriza).
- Fases: *stand* → *pushback* (rebocador IA) → táxi → espera → alinhamento → decolagem → SID → subida → cruzeiro → STAR →
  aproximação → pouso → saída da pista (saída rápida pela velocidade) → táxi → *stand* (o `CgForNoseGearAt` para o
  nariz no ponto de parada).
- Pista em uso pelo vento (componente de cauda ≤ 5 kt, maior componente de proa, preferências do aeroporto quando
  conhecidas); procedimentos do CIFP (A5) nos EUA; fora deles, partidas retas, vetores da T2 e aproximações diretas.

### 2.4 Saídas para outras frentes

- Esteira (B5) com o peso e a envergadura do tipo; *transponder*/ADS-B (posição, altitude-pressão com quantização,
  código, identificação) para o TCAS (A6) e o ATC (T2); luzes (navegação, anticolisão, *strobe*, pouso, táxi,
  *logo*) pela fase, pelo `LightSpriteRenderer`; *jet blast* (A9).

## 3. Render do tráfego (orçamento duro)

- **Cadeia de LOD por tipo** gerada pelo pipeline Blender (`tools/blender`): LOD0 = o modelo completo do pacote (só
  perto), LOD1 ~ 10 mil triângulos, LOD2 ~ 2 mil, LOD3 ~ 300, por decimação guiada pelo erro na tela, com **normal e AO
  assados do modelo completo**; *impostor* octaédrico além de ~2 km [est] (8×8 vistas num atlas).
- **Atlas por tipo** (cor, normal, metal-rugosidade); **pinturas como troca de textura** (camada de um *texture array*
  ou atlas de pinturas), sem duplicar malha.
- **Instanciação por tipo e LOD**: um *draw* por (tipo, LOD, passe), dados por instância num *buffer* (matriz, pintura,
  estado das luzes, posição das superfícies nos LOD1).
- **Partes animadas** (trem, flapes, superfícies, fans girando, reverso) só em LOD0/LOD1 (< ~300 m [est]); acima,
  poses fixas por fase (trem embaixo/em cima).
- **Luzes** pelos *sprites* existentes, em lote.
- **Sombras**: só cascatas próximas e LOD ≤ 2.
- **Modelos genéricos** onde não há pacote: estreito, largo, regional a jato, turboélice, aviação geral, helicóptero
  (R1), escalados por dimensão do tipo (designador ICAO Doc 8643; envergadura, comprimento e altura da FAA *Aircraft
  Characteristics Database*), com a pintura genérica da empresa (cor dominante) ou branca.
- **Modelo completo do pacote** só para o avião do usuário e para um IA a curta distância (< 150 m e na vista [est]).
- **Orçamento e medição:** cena `--benchmark traffic-sbgr` (SBGR, hora de pico sintética com 100 aviões IA: 60 no
  solo — *stands*, táxi, fila — e 40 no ar na área terminal), três pontos de vista fixos (cabine na espera da 10L, vista
  da torre, órbita externa a 500 m), preset High, 1600×900, GTX 1050 Ti, `--gpu-timing` com 150 quadros de aquecimento;
  aceite: **seção "Traffic" ≤ 1,0 ms de GPU** (mediana; P95 ≤ 1,3 ms) e **≤ 150 draw calls** somando todos os passes em
  que o tráfego desenha (pré-passe, opacos, sombras, vetores de movimento), contados pelo `ModelRenderer.DrawCalls`;
  VRAM do tráfego registrada (meta ≤ 300 MB [est]).

## 4. Tráfego real ao vivo

### 4.1 Modelo de estado e interface

```csharp
// Simulation/Traffic/Live — esboço
public readonly record struct LiveTrafficState(
    uint Icao24, string? Callsign, string? IcaoType, double LatitudeDeg, double LongitudeDeg,
    double? BaroAltitudeFt, double? GeoAltitudeFt, double? GroundSpeedKt, double? TrackDeg, double? VerticalRateFpm,
    bool OnGround, ushort? Squawk, DateTime TimestampUtc, string Source);

public interface ILiveTrafficSource
{
    string Name { get; }
    LiveTrafficTerms Terms { get; }                 // licença, atribuição, limites, cache permitido
    Task<IReadOnlyList<LiveTrafficState>> PollAsync(GeoBox area, CancellationToken ct);
}
```

### 4.2 Provedores [todos: verificar com o dono]

| Provedor | Acesso | Termos (como lidos em 2026-10-14) | Observações |
|---|---|---|---|
| OpenSky Network | REST (`/api/states/all` com caixa), histórico por Trino (conta aprovada) | licença de dados: uso para **pesquisa e educação sem fins lucrativos**, avaliação interna comercial e governo; atribuição obrigatória; sem redistribuição; limites de crédito diários (anônimo menor, conta registrada maior) [verificar valores] | o mais usado; o dono confere se o uso num simulador GPL distribuído se enquadra |
| ADS-B Exchange | API (paga, via parceiros) | uso comercial exige autorização escrita; sem redistribuição; dados gratuitos limitados | — |
| adsb.lol | API pública | dados declarados sob licença aberta (ODbL [verificar]) | se ODbL, cache permitido com atribuição e compartilhamento pela mesma licença |
| airplanes.live | API pública | uso não comercial [verificar] | — |
| FlightAware AeroAPI | API comercial paga | termos comerciais restritivos | só se o usuário tiver conta |
| Receptor local (dump1090/readsb: JSON `aircraft.json`, SBS-1 na porta 30003, Beast) | rede local | **dados do próprio usuário**: sem questão de licença | caminho sempre disponível; exemplo de configuração no menu |
| Horários sintéticos (§6) | offline | nossos | sempre disponível (*fallback*) |

- Credenciais do usuário em `settings.json` (nunca no repositório); o menu mostra os termos e a atribuição do
  provedor ativo.
- **Cache** só na memória por padrão; em disco só se os termos permitirem (campo `Terms.DiskCacheAllowed`); nada no
  repositório nem nos *releases*.

### 4.3 Tratamento

- **Extrapolação** (*dead reckoning*) entre atualizações com curva e aceleração constantes; **suavização** por filtro
  α-β (ou Kalman de velocidade constante) para não "pular" na chegada de uma amostra atrasada; compensação de latência
  pelo carimbo de tempo.
- Altitude barométrica → geométrica pelo QNH local (B1); no solo, posição projetada no grafo de táxi (mais próximo
  compatível com o rumo).
- **Tipo**: o designador ICAO do provedor quando houver; senão, base de aeronaves por ICAO24 (licença a conferir:
  OpenSky *aircraft database*, `tar1090-db`) ou a categoria do emissor do ADS-B (A1–A7) → modelo genérico.
- **Transição para IA** perto do usuário (aeroporto do usuário, < 20 NM ou na mesma pista): o avião real vira IA a
  partir do último estado, com plano inferido (pista pela trajetória, *stand* pela empresa e pelo tipo), para obedecer à
  T2 e taxiar de forma realista; a partir daí **diverge da realidade** (documentado na interface).
- **Mistura** real + sintético: o real onde há cobertura; o sintético completa (aviação geral, aeroportos sem cobertura,
  ocupação dos *stands*); duplicatas removidas por código e posição.

## 5. Veículos de solo

| Veículo | Função | Modelo |
|---|---|---|
| Rebocador com barra / sem barra (*towbarless*) | *pushback*, reboque | veículo de bicicleta com tração limitada (força de barra), conectado à roda do nariz (§7) |
| Caminhão de combustível / *dispenser* de hidrante | abastecimento | estaciona na posição do AC (Airbus AC §5 [verificar], Boeing APD §5) |
| *Catering* (*highloader*) | portas de serviço | sobe à porta (animação) |
| Trator de bagagem + carretas, esteira (*belt loader*) | porões | trem de carretas com atraso de trajetória |
| Ônibus, *follow-me*, GPU, água/lavatório | serviços | — |
| Caminhão de degelo | C (degelo) | aplica fluido (tempo e *holdover*, C §7) |
| Ponte de embarque | mobiliário existente | acopla à porta (cinemática da ponte: rotunda, túnel telescópico, cabine) |

- Rede: vias de serviço do OSM (`features.ServiceRoads`) + faixas de pátio inferidas na borda dos *stands*; regras:
  avião tem prioridade; parar nas travessias de taxiway; não entrar no envelope do *stand* com o farol anticolisão do
  avião ligado; velocidade de pátio (≤ 25 km/h [est]; ≤ 10 km/h perto do avião).
- **Coreografia de *turnaround*** por tipo: linha do tempo do AC da Airbus §5 (*terminal servicing*: A320 em ~35–45 min
  [verificar]) e do APD da Boeing; cada veículo chega, executa e sai na janela.
- ***Jet blast*** (A9) empurra veículos e objetos (cones, carretas vazias).

## 6. Fontes de tráfego sintético

- Horários gerados por tamanho do aeroporto (OurAirports `type`, `scheduled_service`, número de pistas), hora do dia
  (curva de demanda típica [est]) e rotas: **OpenFlights `routes.dat`** é ODbL e **parou em junho de 2014** (antigo,
  usar só como semente de pares de cidades); no Brasil, os dados abertos da ANAC (*Voo Regular Ativo* — VRA, *SIROS*)
  [verificar licença e formato] dão horários reais por aeroporto (SBGR, SBSP).
- Empresas e pinturas: genéricas por cor; marcas registradas não são reproduzidas sem licença (a regra de licenças do
  projeto e a de não imitar organizações reais em material publicado).

## 7. *Pushback* do usuário

- Menu (página *Pushback*) e *bindings*: tipo de rebocador, direção (cauda à esquerda/direita/reto), distância, ou
  **direção manual** pelo eixo de leme/teclado; parar, desconectar.
- Física: componente `external.force` (doc 10 §3.13, `FGExternalReactions` como referência) aplicado na roda do nariz:
  - rebocador com massa, tração máxima, atrito dos pneus e velocidade limitada (empurrar ~3–5 kt [verificar AMM/AC]);
  - barra como ligação mola-amortecedor (com barra) ou garra na roda (*towbarless*) que gira a roda;
  - **limite de ângulo de reboque** e de direção da roda do nariz do documento de planejamento (A320 AC §5 *towing*
    [verificar o ângulo]); excedido → aviso e pane `failures.gear.nose.tow_overangle` (dano no trem de nariz).
- O avião rola com o trem físico (pneus, freios: o freio de estacionamento aplicado arrasta o rebocador).
- Aceite: velocidades de reboque e raios de curva publicados (AC §4 *ground maneuvering* e §5 *towing*).

## 8. Entradas e saídas, dependências, frequência, custo

- **Barramento (usuário):** `pushback.state`, `pushback.tug_force_n`, `pushback.tow_angle_deg`, `controls.pushback_steer`.
- **Estado de tráfego:** fora do barramento do avião: `TrafficSystem` (Simulation) com a lista de entidades IA, lida
  pelo render (instâncias), pela T2 e pelo `ITrafficEnvironment` (A6).
- **Dependências:** `Simulation/Traffic` (IA, vivo, veículos, *pushback*), `World` (grafo, *stands*, vias), `FlightDynamics`
  (`external.force`), `Engine` (render instanciado, LOD, *impostors*), `tools/blender` (LODs e *impostors*). Nenhuma
  aresta nova (Simulation já referencia World e FlightDynamics).
- **Frequência:** IA a 2–20 Hz por nível; veículos a 10 Hz; vivo a cada 5–15 s (provedor); render por quadro.
- **CPU [est, medir]:** massa pontual ~2 µs/atualização → 100 aviões a 10 Hz ≈ 2 ms/s (0,2 % de um núcleo);
  grafo/A* sob demanda (< 1 ms por rota); veículos 200 × 10 Hz < 1 ms/s.

## 9. Critérios de aceite e testes

| Teste | Arquivo | Aceite |
|---|---|---|
| `PointMassMatchesThePackagePerformance` | `tests/WingSim.Tests/Traffic/PointMassTests.cs` | A320 e 737 em massa pontual: razão de subida, velocidades e consumo de subida/cruzeiro/descida ±10 % dos testes validados dos pacotes |
| `HandoverToFullFdmIsSeamless` | `Traffic/LevelOfDetailTests.cs` | troca massa pontual → FDM: salto de posição ≤ 0,5 m, de velocidade ≤ 0,5 kt, de altitude ≤ 1 ft |
| `TaxiGraphConnectsStandsAndRunways` | `Traffic/TaxiGraphTests.cs` | SBGR e SBSP (OSM versionado): todo *stand* alcança toda cabeceira em uso; restrição de envergadura respeitada |
| `TaxiSpeedsAndSpacing` | idem | táxi reto 15–25 kt, curvas ≤ 10 kt [est, FAA AC 150/5300-13 e prática]; distância mínima entre aviões no táxi ≥ 50 m [est] |
| `RunwaySelectionByWind` | `Traffic/RunwayUseTests.cs` | vento de 10 kt de 090°: pistas 09; componente de cauda nunca > 5 kt |
| `TurnaroundTimeline` | `Traffic/GroundVehicleTests.cs` | A320 no *stand*: veículos chegam e saem na ordem e nos tempos do AC (±10 %); nenhum veículo no envelope com o anticolisão ligado |
| `VehiclesYieldToAircraft` | idem | travessia de taxiway: veículo para e espera o avião passar |
| `PushbackRespectsTowLimits` | `Traffic/PushbackTests.cs` | velocidade de empurrão ≤ limite; ângulo de reboque além do AC → aviso e pane; raio de curva com o ângulo máximo = AC §4 ±5 % |
| `LiveSourceDeadReckoningAndSmoothing` | `Traffic/LiveTrafficTests.cs` | gravação versionada de um receptor local: posição extrapolada entre amostras de 5 s com erro ≤ 50 m em reta; sem saltos > 10 m ao chegar amostra atrasada |
| `LiveToAiTransition` | idem | avião real a 15 NM do aeroporto do usuário vira IA com o plano inferido e pousa na pista coerente com a trajetória |
| `NothingCachedAgainstTerms` | idem | provedor com `DiskCacheAllowed = false`: nenhum arquivo escrito |
| `TrafficRenderBudget` | captura `--benchmark traffic-sbgr` | ≤ 1,0 ms GPU (mediana), P95 ≤ 1,3 ms, ≤ 150 *draws*, nos três pontos de vista |
| `TrafficAllocatesNothingPerFrame` | `AllocationAssert` | 0 B por quadro/passo em regime |

## 10. Fases (com a T2)

1. Veículos de solo e *pushback* do usuário.
2. Tráfego IA no solo e no circuito (sintético), render com orçamento.
3. (T2) ATIS, solo e torre.
4. (T2) Aproximação e saída com vetores e procedimentos; IA completo em rota.
5. (T2) Controle de área e tráfego ao vivo (com a liberação das licenças pelo dono).

## 11. Arquivos

| Arquivo | Mudança |
|---|---|
| `src/WingSim.Simulation/Traffic/` (novo) | `TrafficSystem`, `PointMassAircraft`, `AiPilot` (fases), `LevelOfDetail`, `TrafficSchedule`, `Live/ILiveTrafficSource` + provedores, `GroundVehicle`, `Turnaround`, `Pushback` |
| `src/WingSim.World/Airports/` | `TaxiGraph` (construção e A*), faixas de pátio, posições de serviço por *stand* |
| `src/WingSim.FlightDynamics/` | `ExternalForceComponent` (`external.force`) |
| `src/WingSim.Engine/Graphics/Traffic/` (novo) | render instanciado por tipo/LOD, *impostors*, atlas de pinturas, luzes em lote |
| `tools/blender/lod/` (novo) | cadeias de LOD com mapas assados, *impostors*, modelos genéricos por categoria |
| `data/traffic/` (novo) | tipos genéricos, dimensões (FAA ACD), curvas de demanda, coreografias de *turnaround* |
| documentos | CODEMAP (Traffic), READMEs, `CREDITS.md` (OpenFlights ODbL se usado, FAA ACD, provedores ativos), pesquisa 13 §18/§29.16 |
