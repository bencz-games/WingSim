# Plano consolidado de realismo

Síntese dos relatórios `01`–`06` desta pasta. Cada frente tem **dono de arquivos** exclusivo, para
permitir implementação em paralelo, em branches separados, sem conflito. Integração e validação final:
sessão principal.

## Regras para todas as frentes

- Build com **warnings = erros** e `dotnet test` 100 % verdes antes de entregar.
- Os números vêm dos relatórios, com fonte. Estimativa sem fonte primária: marcar no código/JSON.
- JSBSim (`/home/bencz/programming/WingSim/references/jsbsim`): estudar e citar, **nunca copiar** código
  nem dados (o código é LGPL, o `737.xml` é GPL).
- Loop quente sem alocação; determinismo a 240 Hz; nada abaixo de `WingSim.Engine` referencia MonoGame.
- Mudar só os arquivos da própria frente. Se precisar de algo de outra frente, documentar no relatório
  final, sem implementar.

## Frentes

| Frente | Escopo (P0 → P1) | Arquivos do dono | Relatórios |
|---|---|---|---|
| **A. Aerodinâmica** | CLα do avião ~5,5/rad; Cmα −1,0…−1,6/rad (η_t, naceles, upwash); spoilers como ΔCL/ΔCD reais; leme sem saturar e VMCA ≤ ~110 kt; efeito solo picando para baixo; histerese de estol (Goman–Khrabrov); Clβ/Clp corretos; Mach tuck; liftoff F5 a ~8° (tirar o `Skip`) | `src/WingSim.Aircraft/Aerodynamics/**`, seções aero do `flight_model.json`, rudder/spoilers em `scripts/FlightControls.cs`, `tests/**/B737FlightTests.cs`, `AeroDiagnostics.cs`, `HandlingDiagnostics.cs` | 01, 02 |
| **B. Trem, pneus e solo** | Estado de deflexão do pneu (estática exata, sem creep); mola de pneu em série; inércia da roda com sub-passos implícitos; freio de carbono (torque, temperatura); anti-skid; autobrake (script); relatório de toque; dano por pouso duro (10/6/12 ft/s) | `src/WingSim.Aircraft/Gear/**`, `src/WingSim.World/**`, seções `gear.strut`/`contact.points` do JSON, script novo `AutoBrake.cs`, testes novos de solo | 04, 06 |
| **C. Atmosfera e clima** | Coluna atmosférica (T/Td, umidade, altitude-densidade, TAT); perfil de vento com camada-limite; Dryden MIL-SPEC com discretização exata e RNG determinístico; rajadas 1-cos; microburst (Oseguera–Bowles) com F-factor; snapshot de clima imutável; condição de pista (RWYCC) | `src/WingSim.Environment/**` (exceto `Celestial/`), injeção de rajada/turbulência no `AircraftFlightModel.cs` (CG + p,q,r), testes de ambiente | 03, 06 |
| **D. Pipeline visual HDR** | Render target half-float sem MSAA + FXAA; unidades físicas (pré-exposição); EV100 com adaptação; AgX/ACES e sRGB exato no pass final; bloom; lens flare com oclusão; sombra planar que só remove a luz direta; sol/lua corretos; estrelas reais com rotação sideral | `src/WingSim.Engine/Graphics/**` (exceto `Clouds/`), `Content/Shaders/Common.fxh`, `Model.fx`, `Sky.fx`, novos `Post*.fx`, `src/WingSim.Environment/Celestial/**`, partes de render do `WingSimGame.cs` | 05 |
| **E. Nuvens volumétricas** | Ruído 3D Perlin–Worley pré-gerado; mapa de clima; perfis por tipo (Cu, Sc, St, As, Ns, Cb) + cirrus 2D; Beer–Powder, HG + Draine; ¼ de resolução com reprojeção temporal; sombra de nuvem; API `CloudRenderer` autocontida | `src/WingSim.Engine/Graphics/Clouds/**`, `Content/Shaders/Clouds*.fx`, `src/WingSim.Environment/Weather/CloudLayers.cs` | 05, 03 |
| **F. Estrutura flexível** | Componente `structure.beam`: 10 elementos alinhados aos bones, massas (motor ~4,2 t/lado, combustível, trem), 4–6 modos, integração exata a 240 Hz, cargas das faixas + inércia; publica bend/twist; substitui o `WingFlexPlaceholder` (sem realimentação aero nesta etapa) | `src/WingSim.Aircraft/Structures/**`, seção `structure.beam` do JSON, remoção do placeholder (+ `package.json`), testes de viga | 04 |
| **G. Motor, combustível e trim** | Máquina de estados do turbofan (partida, ignição, relight, windmill, shutdown), approach idle, EGT, tanques com combustível não utilizável e alimentação por motor; rotina de **trim** para início em voo | `src/WingSim.Aircraft/Propulsion/**`, `FlightModel/MassModel.cs`, novo `FlightModel/TrimSolver.cs`, `src/WingSim.Simulation/AircraftEntity.cs` (PlaceInAir) | 02, 06 |

## Pendências de integração

- **F ↔ A:** ligar a viga às cargas reais das faixas com `beam.ResolveLoadSource(_components)` no
  construtor do `AircraftFlightModel` **depois** que a frente A corrigir a distribuição de sustentação. Hoje
  ~25 % da sustentação de cada lado cai dentro da fuselagem e a ponta fica com 0,32 m em vez de ~0,6 m.
  Os testes `BeamTests`/`B737WingFlexTests` precisam ser revalidados com as faixas reais.
- **A ↔ F:** realimentação aeroelástica (torção/plunge/inclinação nas faixas), conforme o contrato
  documentado em `StructureBeamComponent`, com compensação da torção de fabricação.
- **C ↔ G:** o solver de trim chama `BeginStep`; manter a turbulência desligada/congelada durante o trim.

## Ordem de integração

1. G e B (física de base, poucos pontos de contato) → 2. A (calibração usa o trim de G) →
3. C → 4. F → 5. D → 6. E (sobre o pipeline HDR de D) → depois: luzes noturnas (FAR 25.1385+),
autoslat, flap load relief, MCAS, aeroelasticidade com realimentação (F + A).
