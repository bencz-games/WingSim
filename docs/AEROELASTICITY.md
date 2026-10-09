# Asa flexível: estrutura, física e rig

Objetivo: a asa do 737 deve fletir de verdade, e não por animação fake. Exemplos: ~0,6–0,9 m na ponta
em cruzeiro a 1 g, mais em curvas e rajadas, oscilação no toque do pouso e "relaxamento" com o tanque
de combustível cheio (alívio de flexão). E a deformação precisa realimentar a aerodinâmica.

## 1. Modelo estrutural: viga em balanço (Euler–Bernoulli + torção)

Cada semi-asa é uma viga engastada na fuselagem, ao longo do **eixo elástico** (~35–40% da corda),
discretizada em N estações (N ≈ 8–12, alinhadas com os bones).

Por estação `i`: rigidez à flexão `EI(y)`, rigidez torcional `GJ(y)`, massa estrutural `m(y)`,
inércia torcional e combustível do tanque daquela região. Massas concentradas: motor + nacele + pylon
(~4,2 t por lado no LEAP-1B, 2.780 kg só o motor seco) e trem principal (no 737 ele é preso à asa).

Graus de liberdade por nó: deflexão vertical `w`, inclinação `θ = dw/dy` e torção `φ`. Opcionalmente,
flexão no plano (lead-lag), que é pequena.

### Solução: superposição modal

- Na carga da aeronave (e quando a massa de combustível muda ≳ 2%), monta-se `K` e `M` (elementos de
  viga de Hermite + torção) e resolve-se o autoproblema `K φ = ω² M φ`. Mantêm-se os primeiros ~4
  modos de flexão e ~2 de torção. No 737, o 1º modo de flexão fica estimado em 2,4–2,9 Hz, conforme o combustível
  (ver `docs/research/04-estruturas-aeroelasticidade-trem.md`).
- A cada passo de física (240 Hz), integram-se só as coordenadas modais, que são baratas e estáveis:

  `q̈ₖ + 2 ζₖ ωₖ q̇ₖ + ωₖ² qₖ = φₖᵀ F(t)` (ζ ≈ 2–3%, integração semi-implícita)

- `F(t)` por estação inclui:
  - **sustentação/arrasto/momento** das faixas aerodinâmicas daquela estação;
  - **inércia**: `−m(y) · (fator de carga + aceleração angular × r)`, que é o que faz a asa "cair"
    no pouso e balançar na turbulência;
  - **motor**: peso e inércia, tração e o momento giroscópico do fan;
  - **trem principal**: força de contato do solo.

### Realimentação aerodinâmica (acoplamento aeroelástico)

A torção `φ(y)` soma-se à incidência local de cada faixa, e a inclinação `θ(y)` muda o diedro efetivo
e a direção da sustentação. Disso emergem:

- perda de eficiência do aileron em alta pressão dinâmica (início de reversão);
- redistribuição da carga para a raiz sob alto fator de carga;
- alívio de rajada.

Restrição de projeto: a frequência estrutural mais alta mantida precisa ser bem menor que a taxa de
física (240 Hz). Com ~6 modos abaixo de ~15 Hz, isso fica garantido.

## 2. Rig no Blender (bones)

Os bones são a interface entre a física e a malha: a física calcula a pose e o shader deforma a malha.

```
root (fuselagem, sem deformação)
├── wing_L_00 … wing_L_09   cadeia ao longo do eixo elástico, cada um até a próxima estação
│   ├── (filhos no bone da estação correspondente)
│   │   pylon_L1 → engine_L1 → fan_L1 (rotação N1)
│   │   aileron_L (dobradiça), spoiler_L1…L6, flap_L_in/out, slat_L1…L4, krueger_L
│   │   gear_main_L → strut_L (compressão) → wheel_L (rotação)
│   └── winglet_L (último bone)
├── wing_R_00 … (espelho)
├── stab (stabilizer trim) → elevator_L / elevator_R
├── rudder
├── gear_nose → strut_N → wheel_N (direção + rotação), portas do trem
```

- **Pesos de skin**: gerados por script, por interpolação linear da coordenada de envergadura entre
  as cabeças de bones vizinhos (no máximo 2 bones por vértice). A flexão fica suave sem pintura manual.
- **Superfícies móveis** (aileron, flap, spoiler…) são objetos rígidos parentados ao bone da estação,
  então acompanham a flexão e ainda giram na própria dobradiça.
- **Pose em runtime**: a partir de `w, θ, φ` em cada estação, calcula-se a rotação de cada bone e
  envia-se a paleta de matrizes ao shader de skinning (MonoGame, shader próprio, ≤ 64 bones por draw).

## 3. Divisão de trabalho

| Etapa                                | Onde                                          |
|--------------------------------------|-----------------------------------------------|
| limpeza, junção, nomes, materiais    | `tools/blender/clean_b737.py`                 |
| separar superfícies móveis           | `tools/blender/` (bisect por planos de dobradiça) |
| armature + pesos                     | `tools/blender/rig_wing.py`                   |
| exportar `.glb`                      | `tools/blender/export.py`                     |
| propriedades estruturais (EI, GJ, m) | `data/aircraft/b737-800/aircraft.json`        |
| solver modal                         | `WingSim.Aircraft/Structures/`                |
| skinning e pose                      | `WingSim.Engine/Graphics/Skinning/`           |
