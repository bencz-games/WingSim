# 12. Backend do MonoGame: 3.8.6, Vulkan e a reescrita dos shaders em SM 6.0 (frente MG, 2026-10-13)

Estudo pedido pelo dono ("migrar para o MonoGame mais novo, usar o que há de mais novo e otimizado") e decisões já
tomadas por ele durante o estudo:
- **só Vulkan** (sem DX12 nem WindowsDX);
- **reescrita nativa dos shaders em SM 6.0**, sem camada de compatibilidade;
- **DesktopGL congelado** até a paridade, depois apagado;
- **aceite:** cada imagem igual à captura atual ou melhor, com o "melhor" medido.

> **Revisão de 2026-10-16 (decisão do dono):** a comparação com o DesktopGL foi o critério da migração e está
> **aposentada**. As capturas e os binários de referência do GL foram apagados. A régua do visual é o MSFS 2024 como
> mínimo, medida contra fotografias reais (CLAUDE.md). Os números "GL × Vulkan" abaixo são o registro da migração, não
> critério de aceite de nada.

Este documento traz:
- os fatos verificados (código-fonte do MonoGame na tag `v3.8.6`, pacotes NuGet, issues);
- o protótipo medido nesta máquina (GTX 1050 Ti, driver 580.178.04, Fedora 44);
- o desenho da migração e o plano com esforço.

## 1. Resumo

1. **Fase 1 feita** (commit `bcd87b8`): DesktopGL 3.8.4.1 → **3.8.6**.
   - Só a troca de versão. Nenhuma quebra, nenhum aviso.
   - O teste que lê o MGFX passou a entender o formato 11.
   - GPU, cintilação, fantasmas, véu e cor noturna dentro do ruído entre execuções (§2).
2. **O MonoGame 3.8.6 tem Vulkan pronto para uso**, com runtimes nativos oficiais no NuGet para Linux, Windows e macOS:
   - `MonoGame.Framework.Native` + `MonoGame.Runtime.{Linux,Windows,Mac}.Vulkan`;
   - o de macOS é universal e traz o MoltenVK linkado estaticamente.
3. **Shaders no Vulkan:**
   - HLSL compilado pelo **DXC nativo** (sem Wine) para SPIR-V, perfil **exatamente `vs_6_0`/`ps_6_0`**;
   - **um cbuffer por estágio**, de até 64 KB (4096 `float4` na GTX 1050 Ti);
   - indexação dinâmica, inteiros, VTF, `Texture3D` com mips e `Texture2DArray`.
   - **Não há compute nem buffers estruturados** no sistema de efeitos.
4. **Protótipo, medido sob o lock de GPU** (§6):
   - a mesma marcha de nuvens custa **129,5 ms no Vulkan contra 278 ms no DesktopGL** (2,15×), com a mesma imagem;
   - o custo de CPU por draw com troca de constante cai de 0,8–1,0 para 0,65 µs;
   - um compute shader roda no `VkDevice` do próprio MonoGame e a imagem dele é amostrada pelo MonoGame;
   - o runtime nativo **compila desta máquina em ~2 min** e aceitou dois patches de 20 linhas, entre eles timestamps
     de GPU dentro do command buffer do quadro, que conferem com o método de intervalo de quadro a 0,1 %.
5. **Recomendação:**
   - Vulkan como backend único, DesktopGL congelado como referência de paridade e depois apagado;
   - um fork mínimo do runtime nativo (patches enviados também ao upstream);
   - uma biblioteca de shaders SM6 escrita do zero, mantendo os algoritmos validados;
   - **esforço estimado: 30–35 dias-agente** (§10).
   - O macOS fica como "melhor esforço": o runtime existe, mas o caminho do MoltenVK tem um bug aberto que nos afeta
     (§7).

## 2. Fase 1: DesktopGL 3.8.6 (feita)

- **Mudança:**
  - `Directory.Packages.props` (DesktopGL e Content.Builder.Task) e `.config/dotnet-tools.json` (`dotnet-mgcb*`) em
    3.8.6;
  - `EffectConstantBufferTests` lê o cabeçalho de shader do MGFX 11 (o 3.8.5 acrescentou o arquivo-fonte e o ponto de
    entrada de cada shader).
  - Build da solução: 0 avisos. Testes: 1173/1173.
- **Medições** (GTX 1050 Ti, 1600×900, High, `flock wingsim-gpu.lock`; duas execuções de cada lado):

| Captura | 3.8.4.1 | 3.8.6 |
|---|---|---|
| `--benchmark clear`, GPU do quadro | 13,41 / 13,02 ms | 13,26 / 13,47 ms |
| `--benchmark fog`, GPU do quadro | 16,06 / 16,10 ms | 16,60 / 16,12 ms |
| início à noite (`--benchmark clear --time 21:00`) | 21,34 ms | 21,45 ms |
| `--check-flicker 200` (início, 60 quadros) | 47 ppm | 45 ppm |
| `--check-ghosts 50` (E-3A rolando, `--no-hud`) | média 2,0, máx. 8 | média 1,8, máx. 8 |
| `--check-haze` (P-3C) | 0,6 % | 0,6 % |
| `--check-night-colour 4000` (São Paulo, 5000 ft, 21 h) | 3200 / 3118 / 3114 K | 3079 / 3070 / 3161 K |

- **GLSL gerado pelo MGCB:** idêntico ao anterior, exceto as quebras de linha e o arredondamento de 1/128 (0,007813 →
  0,007812). **O MojoShader continua escrevendo literais com seis casas.**
- **Capturas do início:** diferem do 3.8.4.1 em média 1,1 nível (p99 = 4, ruído no grão do pavimento). Entre duas
  execuções da mesma versão a diferença é 0,3 (p99 = 2). As capturas foram inspecionadas: início de dia e de noite, e o
  menu.
- **O `--check-ghosts` precisa de `--no-hud`:** o HUD sobre o céu contava como 210 mil "fantasmas" por quadro.
- **Notas de versão que nos afetam (lidas no código):**
  - *Mask DesktopGL MRT outputs* (#9509): com MRT ligado, um shader de uma saída só deixa de transmitir `gl_FragColor`
    a todos os alvos. Custa um `glDrawBuffers` por troca de programa.
  - *Scissor durante o clear* (#9501): não usamos scissor.
  - *Retenção de RT após dispose* (#9488): sem efeito visível.
  - **As sobrecargas `SetData(Span)` de Texture2D/VertexBuffer (#9481, #9359) existem só no Native.** No DesktopGL
    não há o que adotar.
  - `Texture2D.SetData` do GL **continua com `glFinish`**, e `Texture3D` do GL **continua sem mips**.
  - O MSAA do GL continua com renderbuffer RGBA8.
  - Nenhum contorno pôde ser removido.
- **Efeitos compilados:** dobraram de tamanho (2,8 → 5,5 MB), quase só bytes zero do novo formato. Não medi impacto
  de carga; isso some com o Vulkan.

## 3. O que o MonoGame 3.8.6 oferece

| Pacote | Plataformas | Gráficos | Shaders |
|---|---|---|---|
| `MonoGame.Framework.DesktopGL` | Linux, Windows, macOS | OpenGL (SDL2), compat. | fxc **SM3** (Wine no Linux) → MojoShader → GLSL |
| `MonoGame.Framework.WindowsDX` | Windows | D3D11 | fxc SM4/5 |
| `MonoGame.Framework.Native` + `MonoGame.Runtime.*.Vulkan` | linux-x64/arm64, win-x64/arm64, osx universal (MoltenVK estático) | **Vulkan** (volk + VMA, SDL2 estático) | **DXC 1.9 → SPIR-V 1.0, `vs_6_0`/`ps_6_0`** |
| `MonoGame.Framework.Native` + `MonoGame.Runtime.Windows.DX12` | Windows | D3D12 | DXC → DXIL |
| `MonoGame.Framework.Native` + `MonoGame.Runtime.*.DesktopGL4` | os três | OpenGL 4 nativo | **o mesmo GLSL do MojoShader** (`OpenGLShaderProfile = 0`): nenhum ganho de modelo de shader |

- O `MonoGame.Framework.Native` é só o `MonoGame.Framework.dll` (netstandard2.1). O runtime nativo
  (`libmgruntime.so` / `mgruntime.dll` / `libmgruntime.dylib`) vem num pacote `MonoGame.Runtime.*` por SO. Os
  templates `DesktopVK` do MonoGame referenciam os três.
- O runtime de Linux depende só da libc (o Vulkan é carregado pelo volk).
- O `dotnet-mgcb` 3.8.6 traz o `dxc` nativo para linux-x64/arm64, osx e windows. **O perfil Vulkan não usa Wine.**
- **Alternativas consideradas e descartadas:**
  - *MonoGame.Framework.Compute.DesktopGL* 3.8.3 (fork de terceiros com compute e tessellation em GL 4.3): parado no
    3.8.3; o macOS fica em GL 4.1 e não tem compute.
  - *ShadowDusk* (0.21, compilador HLSL → GLSL do MojoShader sem Wine): mantém o runtime GL e os seus limites.

## 4. O caminho de shader no Vulkan (lido em `Tools/MonoGame.Effect.Compiler`, `native/monogame/vulkan`)

- **Compilação:**
  - O `VulkanShaderProfile` exige exatamente `vs_6_0`/`ps_6_0` e define `SM6` e `VULKAN`.
  - O DXC roda com `-spirv -fvk-use-dx-layout -fvk-invert-y -fvk-use-dx-position-w` (convenções D3D: as nossas).
  - Os registradores `t`/`s` são deslocados 32 posições.
  - O pixel shader fica no descriptor set 1.
  - Não há Wine, e os literais vão em binário: **acaba o truncamento em seis casas**.
- **Constantes:**
  - **Um cbuffer por estágio.** Um segundo dá erro de compilação (#9083, aberto).
  - Os uniforms globais vão para `$Globals`.
  - Os membros aparecem como `EffectParameter` pelo nome, inclusive arrays: `Lights[1024]` medido no protótipo.
  - Offsets vindos da reflexão SPIR-V.
  - **Atenção:** o compilador nativo **descarta inicializadores de uniform** (#9471). Hoje não temos nenhum (verificado).
- **Recursos:**
  - `Texture2D/3D/Cube/Texture2DArray<float4>` e `SamplerState`, com `sampler_state { … }` como no FX.
  - **No máximo 16 texturas por estágio** (valor fixo no runtime).
  - **Registradores explícitos são obrigatórios**: sem `register(tN)`/`register(sN)`, o `EffectPass.Apply` estoura a
    tabela de slots (`IndexOutOfRangeException`, visto no protótipo).
  - `SV_VertexID` funciona, mas o MGCB o declara como atributo `TEXCOORD` (aviso; inofensivo se o vertex buffer tiver
    `TEXCOORD0`).
- **Ausente no sistema de efeitos:**
  - compute shader, UAV e buffers estruturados;
  - consultas de timestamp;
  - criação de recursos fora da thread principal (#9002, adiado para 3.8.7).
- **Runtime:**
  - **Uniforms:** anel de 32 MB por quadro. O cbuffer inteiro sobe quando um parâmetro muda. Estourar o anel é um
    `assert(0)`, que some no Release.
  - **`Texture.SetData` assíncrono:** staging + fence, sem a CPU esperar. Acaba o `glFinish`, que custava +4,4 ms por
    upload. **Cuidado:** o upload é submetido antes do command buffer do quadro, então atualizar no meio do quadro uma
    textura já usada nesse quadro muda o que os draws anteriores leem.
  - Instância Vulkan 1.0 (#9588).
  - **Recursos do dispositivo que o runtime não liga:** `independentBlend`, que o vidro sobre o MRT usa
    (`ModelRenderer.GlassBlend`); patch no §8.
  - `MaxMultiSampleCount` fixo em 4.
  - Expõe `GetNativeHandles()` (instance, physical device, device, queue) e `RenderTarget2D.FromNativeHandle`.
- **Maturidade:**
  - A issue "[DesktopVK] Road to release" (#8944) segue aberta, com 5 itens: #9002–#9006 (recursos criados em
    threads, crash ao descarregar, avisos de validação, glitch do primeiro present mode).
  - O 3.8.6 corrigiu a sincronização de render target (#9484) e o laço de recriação do swapchain (#9445).
  - Há 58 issues abertas com "vulkan".
  - **No protótipo: nenhum erro das camadas de validação** fora os objetos do próprio protótipo não liberados ao sair.

## 5. Contornos atuais e o que acontece com eles

| Contorno de hoje (SM3/MojoShader/GL) | Onde | No Vulkan/SM6 |
|---|---|---|
| 224 registradores de constante; escalares empacotados; cores em textura de paleta | Terrain.fx, GroundCommon.fxh, TerrainMaterial.fxh, Common.fxh | **some**: um cbuffer de até 4096 `float4` |
| Variantes de técnica só para caber (layered/procedural/debug; `MAX_LOCAL_LIGHTS 10` no pavimento; só 2 sombras de luz local por falta de 7 registradores) | Terrain*, Pavement.fx, Model.fx | **some**; ficam variantes só por custo |
| Literais com mais de seis casas viram uniform (`TerrainCurvature`, Rayleigh, `log2(1e-6)`) | Common.fxh, SceneUniforms, PostExposure | **some** (SPIR-V binário) |
| Matriz com coluna otimizada sobrescreve o uniform seguinte; nada de matriz no PS; `PrevClipX/Y/W` | Lighting.fxh, Clouds.fx, `EffectConstantBufferTests` | **some** (offsets da reflexão); o teste vira teste de layout |
| Sem VTF: quad do brilho dimensionado na CPU, altura da curvatura na CPU | Lights.fx, Ground.fx, Terrain | **some** |
| Arrays com endereço relativo se sobrepõem (paleta de bones única, quatro conjuntos de luzes nomeados, laço desenrolado com saída dinâmica) | Model.fx, Atmosphere.fx, Lighting.fxh | **some** (indexação dinâmica real) |
| `tex2Dlod` → `texture2D` com derivadas implícitas; `tex2Dgrad` com gradiente analítico dentro de branches | TerrainLayers, GroundFootprint | **some** (`SampleLevel`/`SampleGrad` exatos); o gradiente analítico pode ficar por qualidade |
| Laço de no máximo 255 iterações (`aL`), sem `nointerpolation`, hash de janela arredondado | Clouds.fx, City.fx | **some** |
| `SetData` com `glFinish` (+4,4 ms por upload); slot de textura "esquecido" após `SetData` | TerrainLayerTextures | **some** (cuidado com o hazard no meio do quadro, §4) |
| `Texture3D` sem mips | CloudRenderer | **some** |
| MRT sem máscara de escrita por alvo (vidro com blend Zero/One no alvo 1) | ModelRenderer | **some** com o patch `independentBlend` |
| MSAA só RGBA8 | HdrTargets | a verificar (#9356 corrige MSAA em RT no Vulkan) |
| 16 samplers por shader | TerrainLayers, Clouds | **continua 16 texturas por estágio**; `Texture2DArray` alivia (camadas de terreno num array) |
| Profundidade não amostrável (profundidade linear em R32F) | HdrTargets, Lighting | continua (o Native não expõe amostragem do depth) |
| Sem render para mips (atlas octaédrico) | Ibl | continua (não verificado no Native) |
| Compilação de shader pelo Wine | MGCB | **some** (DXC nativo) |
| Timestamps de GPU via `SDL_GL_GetProcAddress` | GpuProfiler | **patch do runtime** (§8) |

## 6. Protótipo (scratchpad, fora do repositório)

**Montagem:** dois executáveis finos com o mesmo código C# ligado (`ProtoGL.csproj` → DesktopGL 3.8.6;
`ProtoVK.csproj` → Native + Runtime.Linux.Vulkan 3.8.6). Rodam:
- uma versão reduzida do `MarchLayer` do Clouds.fx:
  - uma camada de Cu em cascas esféricas;
  - forma Perlin-Worley 128³ + detalhe 32³ + mapa de clima;
  - fase de dois lóbulos, Beer-pó e cone de 6 amostras de sol;
  - 96 passos adaptativos, alvo de 1600×900 RGBA16F;
- no Vulkan, mais duas verificações SM6 e um compute shader.

Todas as execuções foram feitas sob `flock wingsim-gpu.lock`.

**Tempo de GPU da marcha:** inclinação entre 1 e K passes por quadro, sem vsync. Duas execuções alternadas por backend.

| | DesktopGL (ps_3_0 → MojoShader) | Vulkan (ps_6_0 → DXC) |
|---|---|---|
| marcha 1600×900 | 277,4 / 278,5 ms | 129,6 / 129,3 ms |
| timestamps no command buffer do MonoGame (runtime com patch) | — | 129,43 / 129,55 / 129,76 ms |
| CPU por `SetValue + Apply + Draw` (5000 draws por quadro, troca do cbuffer a cada um) | 0,99 / 0,82 µs (quadro de 6,2 / 5,3 ms) | 0,64 / 0,67 µs (quadro de 3,4 ms) |

- **A imagem é a mesma:**
  - diferença média de 0,016 na transmitância;
  - o resto é o ruído do jitter por pixel (hash com `sin`, que tem precisão diferente nos dois caminhos);
  - comparação em `march.f32`, lado a lado inspecionado.
- **O ganho de 2,15× vale para este shader de laço pesado.** É o tipo das nossas passadas caras (nuvens, terreno,
  iluminação), mas não garante o mesmo em todas as passadas; a paridade por passada (§9) mede cada uma.
- **SM6:**
  - um laço de 1000 luzes sobre `Lights[1024]` num cbuffer de 16 KB: GPU 0,65878 = CPU 0,65878;
  - VTF no vertex shader: 1,2500 esperado e lido;
  - `uint` e `SV_VertexID` corretos.
- **Compute** (Silk.NET.Vulkan sobre o `VkDevice`/`VkQueue` de `GetNativeHandles()`):
  - storage image 1600×900 RGBA8 em 0,063 ms por dispatch (timestamps próprios);
  - embrulhada com `RenderTarget2D.FromNativeHandle`, desenhada pelo `SpriteBatch` e lida de volta: 0 pixels
    errados em 41 280.
  - Serve para trabalho fora do quadro (bakes, geração de ruído, pré-filtro de IBL), com submissão e fence próprias.
  - **Compute dentro do quadro** (dependências com os passes do MonoGame) precisa de API no runtime (§8).
- **Camadas de validação** (`VK_LAYER_KHRONOS_validation`): nenhum erro durante a execução.

## 7. Vulkan único ou vários backends: Vulkan único

- **A favor:**
  - Um só alvo de shader (SPIR-V). O MoltenVK traduz para Metal em tempo de execução.
  - Runtimes oficiais para os três SOs, x64 e arm64.
  - O DXC roda nativo nos três.
  - Um só conjunto de capturas de paridade, um só caminho de timing.
  - NVIDIA e AMD têm Vulkan de primeira classe no Windows e no Linux, então o DX12 não traz ganho para o nosso público.
  - O WindowsDX (D3D11) não tem compute nos efeitos e só existe no Windows.
- **macOS (desejável, não obrigatório):**
  - O runtime de Mac é universal (x86_64 + arm64) e traz o MoltenVK.
  - **Bug aberto que nos afeta:** #9459, render target com `PreserveContents` perde dados fora da área desenhada no
    Mac/Vulkan (M1/M3). O HDR, o TAA e os históricos de nuvem dependem disso.
  - Sem Mac aqui, não há como validar.
  - Proposta: o macOS fica em "melhor esforço" até alguém testar num Apple Silicon; o código não ganha nada específico
    de Mac.
- **Riscos do Vulkan único:**
  - Backend jovem: issues #9002–#9006, Depth24Stencil8 sem suporte em parte da AMD (#8944, comentário de 2026-07-25),
    instância 1.0.
  - Mitigações:
    - o fork mínimo do runtime (§8) corrige o que nos bloquear;
    - patches enviados ao upstream;
    - as camadas de validação nas execuções de depuração;
    - o DesktopGL congelado (uma tag) como referência até a paridade.

## 8. O runtime nativo: oficial com fork mínimo

- **Build desta máquina** (medido, tudo a `-j 2`, ~2 min):
  - submódulos `sdl2/sdl`, `faudio`, `volk`, `vma`, `vulkan-headers` e `external/stb`;
  - SDL2 e FAudio estáticos via cmake (55 s);
  - efeitos padrão compilados para Vulkan com `dotnet-mgfxc` 3.8.6 (3 s);
  - `VULKAN_SDK=/usr premake5 --mg-arch=x64 gmake` e `make config=release desktopvk` (≈10 s incremental).
  - Resultado: `libmgruntime.so` de 3,5 MB, que substitui o do pacote e roda o protótipo inteiro.
- **Windows e macOS:** o premake gera vs2022 e Xcode/gmake; o Mac precisa do Vulkan SDK (MoltenVK xcframework). Não dá
  para gerar a partir do Linux de forma suportada. O caminho é CI (GitHub Actions: windows-2022 e macos-14), com os
  artefatos versionados.
- **Até o primeiro patch obrigatório** no Windows ou no Mac, vale o pacote oficial nesses SOs.
- **Patches aplicados e testados no protótipo** (20 linhas em `vulkan/MGG_Vulkan.cpp`):
  1. ligar `independentBlend` quando o dispositivo tiver (vidro sobre o MRT);
  2. `MGG_GraphicsDevice_WriteTimestamp(device, queryPool, index)`, que grava `vkCmdWriteTimestamp` no command buffer
     do quadro. O pool é criado e zerado pelo C# no mesmo device e na mesma fila, com submissão própria antes do
     quadro. Confere com o intervalo de quadro a 0,1 %.
- **Patches previstos:**
  - compute dentro do quadro: dispatch com bindings no command buffer do quadro e barreiras com os passes;
  - instância 1.1+ (#9588);
  - zerar consultas fora do render pass;
  - talvez criação de recursos em threads (#9002) se o streaming precisar.
- Cada patch vai também como PR ao MonoGame. O fork é um diff pequeno sobre a tag, aplicado por script.

## 9. Desenho da migração

### 9.1 Projetos

```
src/WingSim.Engine            DesktopGL, congelado (sem mudanças de renderização até ser apagado)
src/WingSim.Game              DesktopGL, congelado
src/WingSim.Shaders/          nova biblioteca SM6 (.hlsli + .fx), compilada só para DesktopVK
src/WingSim.Engine.Vulkan/    csproj que liga ../WingSim.Engine/**/*.cs, referencia MonoGame.Framework.Native,
                              define WINGSIM_VULKAN; arquivos novos ou trocados ficam aqui
src/WingSim.Game.Vulkan/      csproj que liga ../WingSim.Game/**/*.cs, Content.mgcb /platform:DesktopVK apontando
                              para src/WingSim.Shaders, MonoGame.Runtime.{Linux,Windows,Mac}.Vulkan
native/mgruntime/             o diff do fork e o script de build (Linux local, CI para Windows/macOS)
```

- O padrão "um csproj fino por backend com os mesmos fontes" é o dos templates do MonoGame. Ele mantém obj/ separados
  e não faz o Engine multi-alvo.
- O código C# que difere por backend fica atrás de pouquíssimas interfaces:
  - `IGpuTimer`: GL `glQueryCounter` / Vulkan timestamps do patch;
  - o read-back das capturas: `CaptureController.ReadOutput`, o único ponto, depois da fase D do ARCH;
  - o compute.
- Os passes C# que mudam de forma com a reescrita (constantes, arrays de texturas) ganham versões em
  `WingSim.Engine.Vulkan/`, que substituem o arquivo ligado. Nada de `#if` espalhado.
- **Os arquivos ligados são só da transição.** Na troca (marco final) não sobra nenhum projeto de fontes ligadas
  (`Compile Include="../WingSim.Game/**/*.cs" LinkBase=...`):
  - `WingSim.Engine` e `WingSim.Game` passam a ser os próprios projetos Vulkan: referenciam
    `MonoGame.Framework.Native`, são donos dos arquivos reais e do `Content.mgcb` do SM6;
  - os projetos `*.Vulkan` e os arquivos `*.OpenGL.cs` são apagados, junto com as referências aos pacotes do
    DesktopGL, o `Content/Shaders` antigo, `src/WingSim.Shaders/Placeholders` e as formas antigas de parâmetro no C#
    compartilhado (os `?.SetValue` duplicados);
  - a referência DesktopGL congelada fica só como a tag git e os binários capturados em `data/cache/parity`;
  - CLAUDE.md, CODEMAP, ARCHITECTURE e os README no mesmo commit.

### 9.2 Biblioteca de shaders SM6 (sem camada de compatibilidade)

- **Layout:**
  - `Core/`: `Frame.hlsli` (o bloco por quadro, idêntico em todos os efeitos), `Math`, `Color` (Oklab, fotometria),
    `Depth` (log-depth, profundidade linear), `Noise` (hash inteiro PCG), `Finite`.
  - `Atmosphere/`: tabelas do céu e perspectiva aérea.
  - `Lighting/`: CSM/PCSS, SH, GGX pré-filtrado, luzes locais, sombras de luz local.
  - `Materials/`.
  - `Passes/*.fx`: um efeito por família de passada.
- **Convenções:**
  - Tipos explícitos: `Texture2D<float4>`, `Texture3D<float4>`, `Texture2DArray<float4>`, `SamplerState`.
  - **Registradores explícitos** `register(tN)`/`register(sN)` em todo recurso.
  - Saídas `SV_Target0..n`, `SV_Position`.
  - `nointerpolation` para IDs por primitiva; aritmética `uint` e de bits; structs de entrada e saída.
  - Literais com a precisão real.
- **O único cbuffer de cada estágio** é organizado por frequência de atualização:
  - primeiro o bloco do quadro (mesmos offsets em todos os efeitos, pronto para virar um cbuffer separado quando o
    #9083 chegar);
  - depois o da passada;
  - por último o do draw, curto: o MonoGame sobe o buffer inteiro quando algo muda.
  - Um teste de layout lê a reflexão e confere os offsets do bloco do quadro em todos os efeitos.
- **Recursos que passam a ser usados:**
  - arrays de luzes e de camadas no cbuffer;
  - `Texture2DArray` para as camadas de terreno;
  - `Texture3D` com mips para o ruído das nuvens;
  - VTF para alturas e tamanho de sprites;
  - indexação dinâmica.
- **Nada de** `tex2D`/`sampler2D`, `VS_SHADERMODEL`, `#if OPENGL`, empacotamento de escalares ou variantes por falta
  de registrador.
- **Os algoritmos validados ficam:** fotometria, céu, PCSS, GTAO, TAA, nuvens. Muda a estrutura.

### 9.3 Validação por shader (regra do dono: igual ou melhor, sem regressão)

1. **Referência:**
   - tag `desktopgl-final` com o build atual;
   - um script roda todas as capturas, que ficam fora do repositório:
     - benchmark clear/fog/noite;
     - flicker, ghosts (com `--no-hud`), haze, night-colour e exposure;
     - desde 2026-10-15 (pesquisa 14 P1 dec. 11: E-3A e P-3C arquivados na *tag* `aircraft-archive-2026-10-15`) as
       cenas `ghosts` e `haze` de `tools/parity/capture.sh` voam o 737 MAX 8, e toda cena sem `--aircraft` o nomeia
       (o simulador não tem mais tipo padrão). Linha de base nova, build Vulkan do commit da migração, GTX 1050 Ti:
       `ghosts` (737 rolando contra o céu limpo, `--orbit 200,-12,70`, 54 quadros) média 0,0, máx. 0 pixel fantasma
       por quadro (o E-3A, 44 m de envergadura, dava média 1,8–1,9, máx. 7–8); `haze` 0,2 % (0,568 acima / 0,570
       abaixo do olho; o P-3C dava 0,6 %). O 737 ocupa menos céu que o E-3A no mesmo enquadramento: a sensibilidade
       do `--check-ghosts` a um TAA com rastros não foi remedida com ele;
     - ColorChecker (`--scene colorchecker`, ΔE00);
     - menus.
2. **Ruído de base:** duas execuções da referência. Hoje, no início: média 0,3 nível, p99 = 2. Uma diferença dentro
   dele é "igual".
3. **Para cada passada portada:**
   - as mesmas linhas de comando no build Vulkan;
   - `imgdiff` (média, p99, % > 8 níveis, mapa de diferença) e recortes inspecionados;
   - as métricas de verificação;
   - o tempo de GPU por seção (timestamps do patch contra `--gpu-timing` do GL).
4. **Melhoria intencional** (os itens do RQ abaixo): antes e depois medidos na métrica que ela mira, e nenhuma outra
   piora.

### 9.4 Itens da frente RQ que entram na reescrita (docs/research/08 §9)

- **TAA** (`PostTemporal`):
  - o caminho com TAA sai ~2× mais escuro e com matiz oliva à noite com a mesma exposição; suspeita na reconstrução
    do quadro corrente. Teste: pixel de céu uniforme, HDR antes e depois do resolve;
  - as lentes das lâmpadas somem: emissivos misturados em espaço linear ou lentes desenhadas depois do TAA sem jitter;
  - nuvens com vetor de movimento próprio (vento + câmera) e caixa estrita; o piso de variância só onde a reprojeção é
    exata.
- **Exposição:** o fotômetro já lê antes do resolve (6cfdf85); a reescrita mantém isso.
- **Nuvens:**
  - deriva integrada por quadro e compartilhada com a física (`CloudLayers.LocalCoverage`), no lugar de
    câmera − vento·t, que salta quando o vento muda;
  - iluminação da base vista de lado (luz do chão e do céu, perspectiva aérea na distância) e resolução da marcha;
  - auditoria Nubis contra fotos de referência.
  - As texturas 3D com mips e as constantes sem limite tiram as restrições que moldaram o Clouds.fx atual.

## 10. Plano e esforço (dias-agente, estimativa)

| # | Passo | Esforço |
|---|---|---|
| 0 | Referência DesktopGL: tag, script de capturas completo, ruído de base | 0,5 |
| 1 | Fork do runtime: script de build Linux, patches (independentBlend, timestamps), CI Windows/macOS | 1,5 + 1 |
| 2 | Projetos `.Vulkan`, `IGpuTimer`, read-back, Content do SM6, solução e testes compilando; abre no menu (Ui, UiBlur portados) | 1,5 |
| 3 | `Core/`, `Atmosphere/`, `Lighting/` da biblioteca | 2 |
| 4 | Pós: Bloom, Resample, Exposure, Final, LensFlare, SMAA, **TAA redesenhado** | 3 |
| 5 | Sky, Celestial, Atmosphere | 1,5 |
| 6 | Model (skin, vidro, motion), Ibl, Ao, sombras | 3,5 |
| 7 | Terrain (camadas em `Texture2DArray`, VTF), Ground, GroundCover, OceanWaves | 4 |
| 8 | Pavement, AirportLights, Lights | 2,5 |
| 9 | City | 1 |
| 10 | Clouds (deriva, motion vectors, base, Nubis), Precipitation, Trails | 5 |
| 11 | Varredura final de paridade (todas as métricas, GPU por seção), troca do padrão; `WingSim.Engine`/`WingSim.Game` viram os projetos Vulkan com os arquivos reais (sem fontes ligadas), apagando `*.Vulkan`, `*.OpenGL.cs`, pacotes e shaders do DesktopGL; documentação | 2,5 |
|  | **Total** | **≈ 30–35** |

- **Ordem:** 0 → 1 → 2 → 3, depois 4 e 5 (para ver imagem), 6–9, 10, 11.
- Cada passada é comparada contra a referência antes da seguinte.
- O jogo Vulkan fica utilizável já no passo 5, com partes ainda faltando.
- Enquanto a migração corre, ninguém mexe nos shaders GL (congelados); trabalho visual novo entra direto na biblioteca
  SM6.
- **Itens da varredura final (passo 11), pedidos do dono sobre antialiasing:**
  - **Modo "qualidade máxima":** TAA + supersampling (escala de render 1,5 e 2,0), o equivalente ao DLAA. Entra na
    matriz de paridade com o erro contra uma referência supersampled 4×4 e o tempo de GPU. Vira a referência de
    qualidade para hardware classe RTX.
  - **MSAA no Vulkan:**
    - o MonoGame Native aceita alvos HDR multisample (`HalfVector4`) com o nosso MRT (cor + profundidade linear +
      movimento) e o resolve?
    - custo em 2× e 4× na GTX 1050 Ti;
    - qualidade das bordas contra a referência 4×4, e a combinação MSAA 4× + TAA leve.

    Se ganhar algo medido, vira opção nos Settings; se não, documentar por quê (aliasing de shader, reconstrução
    temporal das nuvens e do meio, banda).
- **Depois da troca: upscalers da indústria** (pedido do dono; não começa antes do passo 11), nesta ordem:
  1. **FSR 1** (AMD FidelityFX Super Resolution 1: EASU + RCAS, licença MIT, pixel shaders, qualquer GPU) como opção
     de upscale na cadeia de pós do Vulkan, comparado ao nosso TAAU na mesma escala de render: erro contra a
     referência 4×4 e tempo de GPU.
  2. **FSR 2/3** (upscaler temporal, MIT) por compute despachado fora do sistema de efeitos, como no protótipo
     (`FromNativeHandle`), alimentado pela nossa profundidade e pelos vetores de movimento. Mesmas métricas, e tem
     de passar `--check-flicker` e `--check-ghosts`.
  3. **DLSS/DLAA** (NVIDIA NGX/Streamline) e **XeSS**: só com hardware RTX/Arc disponível e depois de uma análise das
     licenças dos SDKs contra a GPL-2.0-or-later. Se forem incompatíveis, viram um plugin opcional instalado à parte,
     que nunca entra no repositório.

  Nos Settings, uma escolha "Upscaler" (TAAU / FSR 1 / FSR 2-3 / DLSS onde houver), com detecção automática do que o
  dispositivo suporta.

## 11. Fontes

- MonoGame `v3.8.6` (c610a529):
  - `Tools/MonoGame.Effect.Compiler/Effect/ShaderProfile.Vulkan.cs`
  - `native/monogame/premake5.lua` e `native/monogame/vulkan/MGG_Vulkan.cpp`: caps, features, uniforms, `SetData`
    e `WrapNativeHandle`
  - `MonoGame.Framework/Platform/Native/*`
  - `Platform/Graphics/GraphicsDevice.OpenGL.cs` e `Shader.OpenGL.cs`: MRT masking e clear
  - notas de versão 3.8.5, 3.8.5.1 e 3.8.6
- Issues: #8944, #9002, #9083, #9217, #9421, #9459, #9471, #9472, #9588.
- NuGet: `MonoGame.Runtime.{Linux,Windows,Mac}.Vulkan` 3.8.6 (conteúdo inspecionado) e `dotnet-mgcb` 3.8.6 (dxc
  nativo).
- Limites da GTX 1050 Ti por `vulkaninfo`: `maxUniformBufferRange` 65536, `independentBlend` true.

## 12. Andamento

### Marco 1: referência, fork do runtime, projetos (2026-10-13)

- **Referência DesktopGL:**
  - tag `desktopgl-reference` (fa7a60d);
  - binários e 23 capturas em `data/cache/parity/desktopgl-reference*` do checkout principal (`tools/parity`);
  - ruído entre execuções do mesmo build: média 0,66 nível, p99 = 2.
- **Fork do runtime** (`native/mgruntime`): o build a partir do código leva ~2 min na primeira vez. O patch tem quatro
  mudanças, todas por erros reais vistos ao rodar o jogo:
  1. `independentBlend` (VUID-...-00605, também com o runtime oficial);
  2. **render targets mantêm o conteúdo entre quadros.** O runtime abria todo alvo com `LOAD_OP_DONT_CARE` no
     primeiro uso de cada quadro, qualquer que fosse o `RenderTargetUsage`. Os históricos de TAA, nuvens e IBL ficam
     indefinidos; é a causa provável do #9459 no Mac;
  3. render targets criados no layout de leitura. Amostrar um alvo ainda nunca desenhado dava 20 erros
     VUID-vkCmdDraw-None-09600 por execução, também no runtime oficial;
  4. timestamps de GPU.
- **Não enviar ao MonoGame:** o CONTRIBUTING.md proíbe contribuições feitas com IA generativa. Os textos em
  `native/mgruntime/upstream/` são material para o dono abrir issues com as próprias palavras.
- **Leitura de capturas:** o `GetBackBufferData` do Vulkan submete o quadro com os semáforos do swapchain que o Present
  usa de novo (erros de validação). No Vulkan, toda captura passa por um alvo fora da tela.
- **Projetos `WingSim.Engine.Vulkan` e `WingSim.Game.Vulkan`:**
  - compilam todo o código do Engine e do Game sem nenhuma mudança além do `GpuTimestamps`: a API do MonoGame Native
    cobre tudo o que usamos;
  - os 25 efeitos ainda são *placeholders* gerados do DesktopGL (mesmos parâmetros e técnicas, não desenham nada);
  - o jogo inteiro roda no Vulkan: menus, sessão, todas as passadas e `--benchmark`, com **zero erros das camadas de
    validação** e timestamps de GPU em todas as seções.
  - CPU de submissão do quadro do benchmark: 1,12 ms no Vulkan contra 4,69 ms no GL. Os shaders são os
    placeholders, então isto é só o custo da API.
- **Próximo marco:** a biblioteca `Core/` e as passadas de pós e de céu.

### Runtime autocontido no repositório (2026-10-13)

Regra do dono: nada de que o projeto precisa pode viver só fora dele.

- O fonte do runtime está em `native/mgruntime/src/`: o `native/monogame` do MonoGame v3.8.6 com as mudanças do
  WingSim já aplicadas, só a parte Vulkan.
- Também estão no repositório:
  - os efeitos padrão já compilados para Vulkan;
  - volk, VMA, os cabeçalhos C do Vulkan e stb (≈ 2,4 MB, com as licenças).
- SDL2 e FAudio são baixados pelo `build.sh` nos commits fixados em `externals.txt`.
- A biblioteca construída para linux-x64 está versionada em `native/mgruntime/bin/linux-x64/` (3,4 MB). Um clone novo
  roda o jogo Vulkan só com `dotnet build src/WingSim.Game.Vulkan`.
- Windows e macOS: a CI (ainda não executada) produz as bibliotecas para versionar do mesmo jeito.
- `monogame-v3.8.6.patch` fica como registro do que difere do upstream.

### Marco 2: biblioteca Core, pós e céu (2026-10-13)

- **Reescritos em SM 6.0** (`src/WingSim.Shaders`):
  - `Core/`: comum, tela cheia, cor, bloco do quadro;
  - `Atmosphere/`: tabelas do céu, perspectiva aérea, sombra das nuvens;
  - os efeitos `Ui`, `UiBlur`, `Sky`, `Celestial`, `PostBloom`, `PostResample`, `PostExposure`, `PostTemporal`,
    `PostLensFlare`, `PostSmaa` e `PostFinal`.
- **O que sumiu:**
  - o empacotamento de `AerialHaze`, agora quatro escalares;
  - os três vetores do balanço de branco, agora um `float3x3`;
  - as três colunas da reprojeção do TAA, agora uma matriz;
  - os literais que viravam uniforms (Rayleigh, `log2(1e-6)`);
  - os modos por comparação de float, agora `uint` + `switch` + `nointerpolation`.
- **Layouts de constantes conferidos numa sonda:** `float4x4` e `float3x3` com `mul(v, M)` na semântica do XNA,
  arrays, `int` e `bool`, todos exatos.
- **Paridade do céu e do pós** (cenas do benchmark com exposição fixa, quarto de cima da imagem, onde só há céu,
  porque a geometria ainda é placeholder):

| Cena | DesktopGL → Vulkan, diferença média (níveis de 8 bits) | p99 | máx. |
|---|---|---|---|
| dia, TAA | 0,53 | 2 | 3 |
| dia, sem AA / SMAA / FXAA | 0,46 / 0,46 / 0,09 | 2 / 2 / 1 | 2 |
| entardecer 18:30 | 0,61 | 2 | 2 |
| noite 21:00, SMAA | 0,93 | 5 | 9 |

  O resto é o dither de ±1 LSB. O menu (UI, vidro, fontes SDF) roda sem erro de validação; inspecionado.
- **Melhoria medida: o TAA à noite** (achado 9.1, causa 2, do RQ).
  - O resolve do DesktopGL limitava cada canal a 0,999 no espaço comprimido c/(1+Y). Ali a luminância é menor que 1,
    mas um canal saturado não: o céu laranja de São Paulo tem o vermelho várias vezes acima da luminância.
  - O corte tirava o vermelho e, pelo `Expand`, a luminância junto. Por isso o TAA saía ~2× mais escuro e oliva com
    a mesma exposição.
  - A guarda agora limita a luminância. Céu da noite (EV −2 fixo, média sRGB do quarto de cima):

| | GL TAA | GL SMAA | Vulkan TAA | Vulkan SMAA |
|---|---|---|---|---|
| R, G, B | 89, 66, 26 | 143, 85, 21 | 142, 84, 21 | 143, 85, 21 |

  O TAA agora iguala o SMAA. De dia nada muda (0,53 nível).
- **Erros encontrados e corrigidos:**
  - no Vulkan, um sampler num registrador diferente do da sua textura não amostra: o SMAA saía preto (regra
    registrada no README da biblioteca);
  - os dados do runtime: fonte versionado com o patch (seção anterior).
- **Tempo de GPU:** ainda não é comparável. Com a geometria em placeholder a GPU fica quase ociosa e a GTX 1050 Ti
  baixa o clock (P8, 139 MHz em repouso), e os timestamps de cada passada incham (o mesmo runtime deu 2,3 e 3,9 ms de
  quadro em sessões diferentes). A comparação por seção será feita com a cena completa, com a GPU carregada como no
  DesktopGL.
- **A exposição automática** só pode ser comparada com a cena inteira: o fotômetro vê o chão. O caminho com EV fixo
  confere.
- **Pendente para os marcos seguintes:** as lentes das lâmpadas sob o TAA (causa 3, com AirportLights e Lights) e a
  paridade de tempo de GPU.

### Marco 3: modelos e iluminação (2026-10-13)

- **Reescritos em SM 6.0:**
  - `Lighting/`: BRDF (GGX, Smith, Schlick, anti-aliasing especular), sombras do sol (CSM com PCSS), IBL (SH L2 +
    especular pré-filtrado), GTAO, luzes locais. Um passe iluminado só chama `ShadeSurface`;
  - `Materials/`: o material glTF metallic-roughness e o parallax occlusion mapping;
  - os efeitos `Model` (aeronave, prédios, mobiliário: iluminado, vidro, pré-passe, sombra, vetores de movimento),
    `Ibl` (mapa de ambiente + pré-filtro GGX) e `Ao` (GTAO + blur).
- **O que sumiu:**
  - as linhas `ScreenRowX/Y/W`, agora uma matriz `ScreenViewProj`;
  - as bases `FocusU/V/Z` e `ViewU/V/Z[i]` das cascatas, agora `CsmFocusTransform` e o array `CsmViewTransform[3]`;
  - os 9 + 9 coeficientes SH numerados, agora dois arrays `float4[9]`;
  - o empacotamento em colunas da paleta anterior (`MotionBones`), agora `Bones` + `PreviousBones`;
  - os `UvU0…5`/`UvV0…5` numerados, agora dois arrays.
  O C# compartilhado põe as formas novas com `?.SetValue` ao lado das antigas (`LightingUniforms`, `ModelRenderer`).
- **Dois erros do MonoGame achados e contornados (regras no README da biblioteca):**
  - **locais de atributo:** o input layout do Vulkan dá ao i-ésimo atributo refletido o local i. Uma entrada que o
    vertex shader não lê some da reflexão, mas guarda seu local no SPIR-V. As entradas seguintes caem nos dados errados
    (`VUID-VkGraphicsPipelineCreateInfo-Input-07904`, 20 por execução). Os passes de sombra e de movimento leem só
    posição + UV e ganharam estruturas próprias;
  - **arrays por elemento:** `Elements[i].SetValue` não move a chave de estado do parâmetro pai, então o cbuffer nunca
    recebe o valor. As transformações de UV ficavam em zero e toda textura era lida em UV 0: o E-3A saía sem pintura.
    Agora o array é escrito inteiro.
- **Paridade das aeronaves** (exposição fixa, recorte da aeronave; o chão ainda é placeholder):

| Cena | DesktopGL → Vulkan, diferença média (níveis de 8 bits) | Média GL → Vulkan (R, G, B) |
|---|---|---|
| 737 de perto, dia (`--orbit 210,8,45`, EV 15) | 1,08 / 0,99 / 1,06 | 211,1 / 214,2 / 218,3 → 211,2 / 214,3 / 218,2 |
| E-3A em voo (`--orbit 200,-12,60`) | 1,02 / 1,03 / 1,13 | 178,3 / 181,9 / 184,7 → 178,3 / 181,8 / 184,7 |
| 737 à noite, SMAA (EV 2), faixa da fuselagem | — | 40,3 / 19,7 / 2,4 → 42,8 / 20,8 / 1,7 |

  - De dia a diferença é de ~1 nível, sem viés. Pintura, vidro da cabine, sombras próprias e AO conferem nos recortes.
  - À noite a fuselagem sai ~6 % mais clara no vermelho. O GTAO do DesktopGL vê o chão logo abaixo da aeronave, e o do
    Vulkan ainda não tem chão. Será medido de novo com o terreno.
  - À noite com TAA o Vulkan sai mais claro em tudo: é a correção do TAA do marco 2. Com SMAA o céu é idêntico
    (31,0 / 14,4 / 1,7 nos dois).
- **TAA com a aeronave em movimento** (E-3A rolando, 80 quadros, `--check-ghosts 50`): fantasmas média 1,8 / máx. 8 nos
  dois. Estabilidade temporal: |Δ| médio 0,644 → 0,624, p99,9 18 → 18, > 8 níveis 0,244 % → 0,242 %.
- **Validação:** zero erros com a camada de validação (737 de dia e de noite com TAA, E-3A, menu com a aeronave).
- **Pendente:** as lentes das lâmpadas (`Lights`, com o marco das luzes); o tempo de GPU e a exposição automática com a
  cena inteira.

### Runtime: entradas do vertex shader por semântica (2026-10-13)

- O primeiro erro do marco 3 está no runtime nativo, que dava ao i-ésimo atributo o local i. O fork agora lê do SPIR-V
  o local e a semântica de cada entrada e casa os elementos por semântica (mudança 5 em `native/mgruntime/README.md`).
- **Teste:** os passes de sombra e de movimento voltaram, temporariamente, à estrutura completa, com entradas não
  lidas. Resultado: zero erros de validação, e a imagem igual à das estruturas exatas (diferença média 0,33 nível,
  p99 2, o ruído do TAA entre execuções).
- As estruturas exatas ficam: o runtime oficial, que ainda serve Windows e macOS, não tem a correção.
- Notas para o dono abrir issues: `native/mgruntime/upstream/04-vertex-input-locations.md` (runtime) e
  `05-effect-array-elements.md` (o C# do MonoGame; contornado no WingSim, sem fork do C#).

### Marco 4: terreno, pavimento, luzes do aeroporto, sprites, cidade (2026-10-13)

- **Reescritos em SM 6.0:**
  - `Ground/`: ruído, primitivas de marcação filtradas, tiling estocástico, pegadas, mapa do aeroporto, saída opaca;
    cobertura do solo (`LandCover`) e detalhe fotográfico (`GrassDetail`), comuns ao chão plano e ao terreno;
  - `Terrain/`: haze na Terra curva, rejeição pelo pré-passe, iluminação completa ou distante, material procedural e o
    material em camadas (imagem, classe, água, luzes noturnas);
  - os efeitos `Terrain`, `Ground`, `OceanWaves`, `Pavement`, `AirportLights`, `Lights` e `City`; `Core/Hash`,
    `Atmosphere/Transmittance` e `Lighting/Glare`.
- **O que sumiu:**
  - a paleta e os parâmetros por quadro das camadas lidos de textura (`TerrainParam`, texels 16+), agora arrays de
    constantes (`LandPalette`, `TerrainLayerParams`), e a tabela de componentes das ondas, agora `WaveComponents[256]`;
  - `TerrainParams`, `PavementLighting.a`, `CityParams` empacotados, agora escalares com nome;
  - as linhas `TileToCamera{X,Y,Z}` e `PlanToRender{X,Y,Z}`, agora matrizes;
  - o uniform `Unity` do pavimento (contorno do MojoShader) e as seis cópias do pixel shader em camadas por `#include`:
    agora uma função com argumentos literais por técnica;
  - os varyings por tile do terreno passam como `nointerpolation`, e o cbuffer grande do pixel não muda entre tiles;
  - os sprites leem a exposição adaptada no vertex shader (VTF), uma vez por sprite.
- **Fica para a troca (marco final), medido como desnecessário agora:** `Texture2DArray` nas camadas do terreno e VTF
  das alturas do chão plano. Cada pixel shader cabe em 16 texturas (procedural e em camadas dividem os registradores
  0–4), e as duas mudanças exigem mudar a criação das texturas no C# compartilhado com o DesktopGL.
- **Erros achados:**
  - **Normais da cidade no DesktopGL.** O MonoGame GL só normaliza um elemento `Color` de uso `Color`. A normal da
    cidade (`Color` com uso `Normal`) chegava em 0–255, e `x · 2 − 1` a puxava para (1, 1, 1): as paredes inclinavam
    para cima e recebiam sol de mais (creme ao meio-dia com o sol a 75°). O Vulkan normaliza, e as paredes ficam
    verticais. Prova: o Vulkan com a decodificação errada do GL reproduz a captura do GL (diferença média 8,24 → 1,13).
    É uma melhoria; a referência fica como está.
  - `Short2`/`Short4` chegam ao Vulkan como inteiros (`VUID-…-Input-08733`): entradas `int2`/`int4` (regra no README).
- **Paridade** (exposição fixa onde indicado; nuvens e meio atmosférico ainda placeholders, marco 5):

| Cena | Diferença média (níveis) | Observação |
|---|---|---|
| benchmark, dia | 0,93 (p99 9) | igual |
| 737 de perto, dia, EV 15 | 1,04 | concreto 184,4/180,4/172,4 → 184,4/180,5/172,8; asfalto e grama dentro de 1 nível |
| costa de Santos, 15 h, sem nuvens | 1,75 | água, ondas e areia iguais |
| São Paulo, 12 h, sem nuvens | 3,61 | paredes mais escuras: a correção das normais acima |
| noite na cidade, SMAA | 8,9 | chão escuro mais escuro no Vulkan: falta o meio atmosférico (`Atmosphere.fx`, placeholder) que a luz da cidade acende; sem as camadas (sem luz de cidade) a diferença é 0,40, e com `debug-haze` 0,24 |
| neblina (`--benchmark fog`) | — | meio atmosférico e nuvens são placeholders |

- **Luzes do aeroporto sob o TAA** (RQ 9.1, causa 3). `--benchmark clear --time 21:00`, pixels de chão acima de 0,25 de
  luminância linear (energia somada, picos):

| | GL TAA | Vulkan TAA (marco 3) | Vulkan TAA (agora) | GL SMAA | Vulkan SMAA |
|---|---|---|---|---|---|
| energia | 51 | 6590 | 7509 | 11337 | 10390 |
| picos | 4 | 1461 | 1624 | 2132 | 2048 |
| pico mediano | — | 0,60 | 0,60 | 0,83 | 0,81 |

  - As lentes não somem mais. A guarda de luminância do marco 2 trouxe a maior parte; a reconstrução do quadro corrente
    em HDR linear (antes no espaço comprimido, que levava qualquer lâmpada de um pixel a Y ≈ 1,5) somou 14 %.
  - O que falta é a nitidez: o filtro de reconstrução do TAA espalha um núcleo de σ = 0,65 px e baixa o pico (0,60
    contra 0,81). Desenhar as lâmpadas sem jitter não mudou nada (medido: a perda está no filtro, não no jitter).
  - O passo que resolve é desenhar as luzes do aeroporto depois do TAA, como os sprites do avião. Hoje elas vão antes
    das nuvens para que as nuvens as atenuem; depois do TAA precisam da transmitância das nuvens e do meio no centro de
    cada lâmpada. Isso entra no marco 5, com a reescrita do `Clouds` e do `Atmosphere`.
- **Estabilidade temporal** (`--check-flicker 200`, início): GL 46 ppm, Vulkan 56 ppm. A diferença está numa linha
  só: uma borda clara de um pixel sob o terminal, ao longe (linha 302 da captura: 410 mudanças no GL, 1115 no Vulkan).
  Já estava lá antes da cidade e não depende do TAA (igual com e sem a reconstrução linear). Suspeita: a saia do
  pavimento (subpixel, testada contra a profundidade logarítmica) ou o formato do depth/stencil. **Aberto**, a resolver
  antes da varredura final. Fantasmas: média 1,6, máx. 9 (GL 1,7 / 8); estabilidade 0,644 nos dois.
- **Validação:** zero erros (benchmark, 737 de perto, noite, cidade de dia e de noite, costa, menu).
- **O DesktopGL atual** (C# compartilhado com as formas novas) contra a referência: 0,34 de dia, 0,06 à noite.

### Runtime: caches por id e leitura de alvos (mudanças 6 e 7, 2026-10-13)

- **Auditoria dos caches de estado** (pedido do dono). Confirmado no código e num repro:
  - os caches de blend, depth-stencil, rasterizer, render pass e pipeline procuravam só por um valor FNV-1a de 32 bits,
    e o pipeline usava ponteiros na chave. Estados comuns colidem: `DestinationColor/Zero` e
    `Zero/InverseSourceAlpha` (RGB) dão `0x880212a5`, e o segundo desenhava como multiplicação;
  - um input layout destruído deixava seus pipelines no cache, achados de novo por um layout novo no mesmo endereço;
  - um estado destruído enquanto atual continuava apontado pelo device (escrita em memória liberada).
- **Correção (mudança 6):** ids de 64 bits que nunca se repetem, chave de pipeline por ids comparada inteira, caches de
  estado que comparam a descrição, estado destruído retirado do estado atual.
- **Achado no caminho (mudança 7):** `GetData` de um alvo só desenhado (não amostrado) no quadro devolvia o quadro
  anterior.
- **Repro** (`native/mgruntime/repro/StateCacheRepro`, camada de validação): o runtime oficial falha na colisão e lê o
  quadro anterior; com só a correção da leitura, falha só a colisão; com as duas, 0 falhas em 1500 quadros de estados
  aleatórios descartados enquanto atuais, sem erro de validação.
- WingSim não muda: benchmark 1,04 nível contra o GL, cintilação e fantasmas iguais (56 ppm, a regressão aberta do marco 4
  segue).
- Notas para o dono: `native/mgruntime/upstream/06-state-caches.md` e `07-target-readback.md`.

### Runtime: viewport escolhido depois de `SetRenderTarget` (mudança 8, 2026-10-13)

- **Achado no porte das nuvens:** o render pass começa só no próximo draw (`MGVK_UpdateRenderPass`), e ali o runtime
  repunha viewport e scissor no alvo inteiro. Um viewport escolhido entre `SetRenderTarget` e o draw (a ordem normal do
  XNA) se perdia.
- O mapa de sombra das nuvens é feito em quatro faixas, uma por quadro. Cada faixa cobria o mapa inteiro, e a última
  sobrescrevia as outras. As profundidades de entrada iam a 8,7–19 km, além do chão (5,4 km): a sombra das nuvens sumia.
  Leitura do mapa por `GetData`: GL e Vulkan com uma faixa iguais (frente no centro 4,27 km); Vulkan com quatro faixas
  12,4 km.
- **Correção:** `SetViewport`/`SetScissorRectangle` marcam o valor como escolhido, `SetRenderTargets` limpa a marca, e
  o render pass só aplica o alvo inteiro onde nada foi escolhido.
- Efeito, nuvens SM 6.0 contra a referência GL (diferença média em níveis de 8 bits; EV100 medido):

  | cena | antes | depois | EV100 GL → VK antes → depois |
  |---|---|---|---|
  | overcast | 52,7 | 2,45 | 13,46 → 15,47 → 13,46 |
  | rain | 54,8 | 0,74 | 13,06 → 15,40 → 13,06 |
  | bench-fog | 35,9 | 3,60 | 13,38 → 14,64 → 13,39 |
  | scattered-approach | 38,4 | 2,59 | 13,58 → 14,98 → 13,58 |
  | broken-cruise | 2,39 | 1,56 | 15,59 → 15,59 → 15,59 |

- Nota para o dono: `native/mgruntime/upstream/08-viewport-after-set-render-targets.md`. O patch agora é regenerado por
  `native/mgruntime/regenpatch.sh`.

### Runtime: buffer de constantes cheio e cache de descriptor sets (mudanças 9 e 10, 2026-10-13)

- **Mudança 9, achada pela captura ColorChecker:** cada draw acrescenta suas constantes ao buffer de uniformes do
  quadro (32 MB), que só recomeça no `Present`. A captura renderiza a cena 8 vezes por transformação de tela antes de
  um `Present`. O buffer estourava, e em release as constantes não eram escritas (VUID
  `vkCmdBindDescriptorSets-pDescriptorSets-01979`, 20 por execução). Toda medição saía preta: ΔE00 médio 47,6 contra
  1,16 no GL. Agora, com menos de 1 MB livre, os comandos já gravados são submetidos e o buffer recomeça.
  Resultado: ΔE00 1,19 (GL 1,16), as outras cinco transformações iguais ao GL em ±0,03, zero erros de validação.
- **Mudança 10, achada lendo o mesmo caminho:** o cache de descriptor sets procurava só pelo hash FNV-1a de 32 bits
  dos ids de textura e sampler, o mesmo defeito dos caches de estado (mudança 6). Uma colisão ligava as texturas de
  outro draw. Cada set agora guarda a chave inteira, comparada na busca.
- **Repro** (`native/mgruntime/repro/StateCacheRepro`): ganhou o alvo em faixas (mudança 8) e 80 000 draws antes de um
  `Present` (mudança 9). O runtime anterior falha nos dois (as faixas saem todas da cor da última; cor errada depois do
  estouro). Com o fork, 0 falhas em 1500 quadros.
- Notas para o dono: `native/mgruntime/upstream/09-uniform-buffer-overflow.md` e `10-descriptor-set-cache.md`.

### Runtime: constantes do pixel shader (mudança 11) e marco 5 em andamento (2026-10-13)

- **Mudança 11, achada na noite da cidade:** `SetConstantBuffer` marca um bit por estágio, e `UpdateDescriptors`
  testava esse bit contra a máscara de slots do shader, que só coincide no vertex shader. Constantes novas só do pixel
  shader eram ignoradas quando nenhuma textura e nenhuma constante do vertex shader mudavam junto: o draw lia as do
  draw anterior.
  - Efeito medido: o pré-filtro GGX do IBL desenhava todo nível com a rugosidade do primeiro (lido do alvo: 0,25,
    0,25, 0,25, 0,25 em vez de 0,25, 0,5, 0,75, 1,0). À noite os reflexos rugosos perdiam o brilho da cidade e o chão
    saía 25 % mais escuro (o "chão escuro mais escuro no Vulkan" do marco 4).
  - Repro: teste 5 do `StateCacheRepro` (`Content/PixelConstants.fx`). Nota: `upstream/11-pixel-shader-constants.md`.
- **Nuvens SM 6.0** (`Passes/Clouds.fx`): porte fiel, com as camadas indexadas em arrays (o `SELECT` do ps_3_0 saiu),
  a matriz do clip anterior inteira e os grupos de texturas de march e de reconstrução sobrepostos nos registradores
  0–4 (a profundidade da reconstrução fica no 13, porque o `EdgeMarch` lê os dois grupos).
- **Deriva integrada** das camadas, compartilhada pela física e pelo render (`CloudLayers.FieldOffset`,
  `ContinueDrift`; research 08 §9.3).
- Captura completa contra a referência GL depois das mudanças 8–11 (diferença média em níveis de 8 bits; ruído da
  referência contra ela mesma: 0,66 / 0,70):

  | cena | antes (só o porte) | agora | checagens |
  |---|---|---|---|
  | bench-fog | 35,9 | 0,98 | EV100 13,38 → 13,38 |
  | overcast | 52,7 | 1,47 | EV100 13,46 → 13,45 |
  | rain | 54,8 | 0,58 | |
  | scattered-approach | 38,4 | 2,37 | as bordas das nuvens (amostras do march) e os prédios da cidade (normais corretas no Vulkan, marco 4) |
  | broken-cruise | 2,39 | 1,80 | |
  | night-smaa | 1,43 | 0,89 | |
  | colorchecker | 47,6 ΔE00 | 1,16 ΔE00 (GL 1,16) | as seis transformações iguais em ±0,03 |
  | ui-aircraft / ui-pause | 2,36 / 3,69 | 0,74 / 0,66 | |
  | ghosts | | média 1,9 (GL 1,8), máx. 7 (GL 9) | |
  | flicker | | 54 ppm (GL 47) | **regressão aberta** |

  `night`, `aircraft-night-close` e `night-colour` com TAA seguem a correção do TAA do marco 2 (com SMAA: 0,89 e
  3037 K contra 3042 K). GPU das nuvens: +0,2 a +0,27 ms contra o GL (2,14 contra 1,86 ms no scattered-approach), para
  a varredura final.

### Regressão de cintilação do marco 4 (linha 302): causa e correção (2026-10-13)

- **Onde:** toda a diferença de `--check-flicker` estava na linha 302, a aresta do telhado do terminal a ~1 km (1160
  contra 367 mudanças > 8 níveis); no resto da imagem o Vulkan cintilava menos que o GL.
- **Causa:** a filtragem anisotrópica do driver da NVIDIA difere entre OpenGL e Vulkan com os mesmos estados (16×,
  trilinear). Medido com o GL e o Vulkan deste checkout:

  | texturas dos modelos | GL | Vulkan |
  |---|---|---|
  | anisotrópica 16× | 44 ppm | 54 ppm |
  | trilinear | 56 ppm | 56 ppm (imagens idênticas na linha) |

  Contra uma referência supersampleada 4× sem AA, o Vulkan fica mais perto (|Δ| médio na fachada 7,45 contra 8,6 do GL):
  não é um erro do porte. A linha é um detalhe subpixel; as amostras com jitter dela se repetem a cada 8 quadros, e o
  histórico exponencial (α = 0,04 em repouso) guarda uma ondulação de α × a dispersão delas: 106–118 no Vulkan,
  124–132 no GL.
- **Correção** (`PostTemporal.fx`, `FarRestScale`): pixels estáticos, reprojetados exatamente, em repouso e a mais de
  ~500 m usam metade do peso do quadro corrente (50 quadros de memória em vez de 25). Ali a luz muda devagar (a sombra
  de uma nuvem anda uma fração de pixel por quadro), e desoclusão e objetos em movimento continuam tomando o quadro atual.
- **Resultado:** cintilação 54 → 43–44 ppm (GL 47); fantasmas média 1,6–1,9 (GL 1,8, ruído entre execuções), máx. 7–8
  (GL 9); imagens: bench-clear 1,14, aircraft-close 0,88, scattered-approach 2,39 (sem mudança); GPU igual.

### Luzes do aeroporto depois do TAA (2026-10-13)

- Com TAA, os sprites das luzes do aeroporto são desenhados depois do resolve, sem jitter, como as lâmpadas da
  aeronave: o filtro de reconstrução não amolece mais os núcleos. Como as nuvens e o meio meteorológico são compostos
  antes do resolve, o shader aplica as transmitâncias deles (`Atmosphere/CloudTransmittance.hlsli`: segmento próximo
  σ̄ e nuvens distantes só quando estão na frente da luz; `Atmosphere/Medium.hlsli`: a forma fechada do nevoeiro e da
  precipitação, a mesma da física). A oclusão usa uma cópia da profundidade opaca (a profundidade linear já tem a das
  nuvens para o TAA). Sem TAA, e no DesktopGL, nada muda.
- Medido contra o SMAA da mesma build (luzes achadas no SMAA; pico no 3×3, energia no 9×9 acima da borda):

  | cena | pico mediano | energia | antes (TAA no Vulkan) | DesktopGL TAA |
  |---|---|---|---|---|
  | noite (`night`) | 1,04 | 0,90 | 0,76 / 0,65 | 0,02 / 0,02 |
  | noite com nevoeiro (`--benchmark fog --time 21:00`) | 1,05 | 1,03 | | 0,03 / 0,05 |
  | noite, overcast | 1,04 | 0,91 | | 0,02 / 0,02 |

  A energia que falta (≈ 10 %) é a do bloom: as luzes depois do resolve ficam fora dele, como as da aeronave (elas
  trazem o próprio halo CIE 146). Camada de validação: zero erros (aproximação noturna com nuvens quebradas).

### Vetores de movimento das nuvens (2026-10-13)

- As nuvens escrevem o próprio movimento no alvo de movimento do TAA onde a profundidade delas fica na frente da cena:
  o ponto na profundidade de TAA, recuado pela câmera e pela deriva integrada do vento (`Clouds.fx` `MotionVectors`,
  antes da fusão de profundidade). Antes o resolve as reprojetava como mundo estático e as arrastava com o vento.
- A reprojeção delas é exata, então o resolve mantém para elas a caixa larga dos pixels parados (y marcado com +16,
  `CloudMotionTag`), sem o teste de profundidade e sem o histórico de objeto em movimento. Com a caixa estrita dos
  objetos em movimento, o ruído da reconstrução das nuvens passava perto do horizonte (66 → 78 ppm).
- Medido (vento forte, nuvens espalhadas, câmera parada): |TAA − SMAA| no céu 1,24 → 0,82 (menos arrasto), cintilação
  66 → 42 ppm. Captura padrão: flicker 43 ppm (GL 47), fantasmas média 1,5 / máx. 6 (GL 1,8 / 9), broken-cruise
  > 8 níveis 2,2 → 1,2 %; demais cenas iguais. Camada de validação: zero erros.

### Runtime: redimensionamento no meio do quadro (mudança 12, 2026-10-13)

- A janela maior que a área útil (1920×1048 numa tela de 1080 linhas, 6400×3600) é redimensionada pelo gerenciador
  de janelas enquanto o quadro grava. A reconstrução do swapchain recomeçava o command buffer com um render pass ainda
  marcado como aberto e sem conjunto de alvos, e o `Clear` seguinte caía (segfault; validação:
  `VUID-vkCmdEndRenderPass-renderpass`). Era o "crash com `--size 6400x3600`" anotado no marco 4.
- Agora os comandos gravados são submetidos antes (esperando a imagem do swapchain, se adquirida) e os alvos são
  religados. Os dois tamanhos rodam sem queda e sem erro de validação. Nota: `upstream/12-resize-mid-frame.md`.

### Auditoria do visual das nuvens: energia do espalhamento múltiplo (2026-10-13)

- **Medida física em vez de "parece certo"** (`tools/parity/cloudstats.py`, visão de medição: πL/E por pixel). Um
  deck uniforme de estratocúmulo (1500–2500 m, 8/8, τ ≈ 30, sol 60° acima) visto de cima e de baixo deve refletir
  R ≈ (1 − g)τ/(2 + (1 − g)τ) ≈ 0,70 e transmitir ≈ 0,25–0,30 (dois fluxos, g = 0,85), com R + T ≈ 1 para um
  espalhador conservativo (albedo de topo de Sc medido por satélite: 0,6–0,75).
- **Achado:** com `ScatteringScale` = 2 o deck refletia 0,37 e transmitia 0,18: 45 % da energia sumia. É a queixa do
  dono ("nuvens cinzas, chapadas, de algodão"): sem a luz do sol espalhada muitas vezes, o termo ambiente azul do céu
  dominava a cor (b/r 1,42 nos cúmulos contra ≈ 1,0–1,15 de uma nuvem branca), e as faces ao sol ficavam só 1,5× mais
  claras que o céu.
- **Correção:** `ScatteringScale` = 4 (calibrado nesse deck): topo 0,68, base 0,28, soma 0,95; cúmulos espalhados ao
  meio-dia vistos do chão: faces ao sol 2,2× o céu (era 1,55), contraste p95/p5 2,1 (era 1,7), cor b/r 1,31 (era 1,42).
  É uma mudança de aparência deliberada contra a referência GL (broken-cruise 22,7 níveis, overcast 6,3, rain 8,8,
  scattered 6,1): as nuvens de cima ficam brancas como em foto de cruzeiro, em vez de pardas.
- **Bordas escuras e linha tracejada sob as nuvens distantes (research 08 §9.3): causa achada e corrigida.** A linha
  escura (mínimo/céu abaixo 0,83 na mediana das colunas, 25 % mais escura que o céu e que a nuvem) persistia com a
  radiância da nuvem trocada pela da névoa, e sumia sem a composição: não era iluminação. Lendo a reconstrução, a cor e
  a transmitância saíam deslocadas uma linha: o recorte do histórico prendia a cor (YCoCg) e a transmitância em caixas
  separadas, a cor encaixava nas amostras novas e a transmitância (caixa mais larga) ficava para trás, e rgb / (1 − T)
  caía muito abaixo da radiância da nuvem. Agora um recorte só em 4D (rumo ao centro, pelo eixo mais violado): a linha
  vai a 0,98 e as bordas escuras dos cúmulos somem. A névoa sobre as nuvens também passa a usar a extinção do ar da
  cena (aerossol + Rayleigh por canal, `Transmittance.hlsli`). Cintilação 42 ppm, fantasmas 1,8 / 9 (GL 1,8 / 9).
- **Pendente na auditoria:** nuvens moles demais nas bordas (pouca erosão de detalhe à distância), a cor ainda azulada
  dos cúmulos distantes (b/r 1,29) e fotos de referência com EXIF para comparar com o mesmo EV.

### Luzes do aeroporto depois do TAA: fotômetro e bloom (2026-10-13)

- Fora da cena, as luzes do aeroporto saíam do fotômetro e do bloom: à noite o fotômetro media 1 EV a menos
  (night 2,38 → 1,41, dusk 2,87 → 2,30). Agora elas entram nos dois como quando faziam parte da cena: desenhadas no
  quadro resolvido antes do bloom, e somadas ao quadro com jitter (que o resolve já leu) para o fotômetro, que continua
  lendo esse quadro porque o resolve tiraria a energia das lâmpadas emissivas da cidade (ler o quadro resolvido levava
  night-colour de EV −6,33 a −4,63).
- Resultado: EV igual à referência em todas as cenas (night 2,38, dusk 2,87, aircraft-night-close 1,94, night-colour
  −6,33); núcleos das luzes contra o SMAA: energia 0,95, pico mediano 1,00.
- Observação para investigar: desenhar as luzes duas vezes na mesma passada deixava a segunda chamada sem a oclusão de
  duas luzes atrás da asa; a ordem atual põe a cópia do fotômetro em segundo (a imagem é idêntica à de uma chamada só,
  |Δ| 0,013), e a causa fica anotada.

### Nuvens antes da troca: anéis, elipses escuras e ladrilhamento (2026-10-14)

Os três defeitos das capturas do coordenador (Release, 1600×900, `--no-hud`; cruzeiro `--start cruise --weather
scattered`, chão `--airport SBGR --runway 10L --weather scattered --orbit 160,8,60`).

- **Anéis e crateras nos topos (c9ccc5a).** Eram cascas da grade de passos: a primeira amostra de nuvem depois de um
  passo vazio caía em qualquer ponto até dois passos (100–200 m) abaixo da superfície, e a luz dela fixava o brilho do
  topo; onde essa profundidade muda, as isodistâncias desenham anéis em cada domo. Com a profundidade óptica da luz
  constante os anéis sumiam (não eram erosão, pó, a amostra de 3 km nem a LOD). Correção: bissecção do passo vazio
  para achar a superfície, primeira amostra a no máximo 2/σmax abaixo dela, distâncias das amostras de luz deslizando
  com o ruído azul por pixel. Linhas finas escuras no interior dos topos (DoG σ 1,5/4 px, p99 nos pixels de nuvem
  clara, linhas 560–900 do cruzeiro): 2,13 → 1,68. Custo: 3,52 → 3,87 ms. Refinar com passos finos (+1,7 ms) ou ler o
  volume de 128³ na luz custava mais e ganhava pouco.
- **Elipses escuras no céu (vista do chão): a mesma causa.** A captura do coordenador se reproduz bit a bit com o
  shader do 91e1a5e: as "lentes" cinzentas são os mesmos anéis na base plana de um cúmulo vista quase de lado, que a
  perspectiva achata em elipses. Com a correção acima o mesmo campo não tem elipse: o perfil vertical na elipse central
  (colunas 800–880, linhas 185–230) passa de um vale de 16 níveis (146 → 130 → 146) a uma rampa monótona (132 → 138);
  curvatura máxima 2,8 → 1,1.
- **Ladrilhamento (cruzeiro: linhas e colunas de nuvens iguais rumo ao horizonte).** A fatia horizontal do volume de
  forma se repetia exatamente: a vertical vai para a diagonal (1,1,1) da rede (`ShapeRotation`, contra os terraços), e
  o plano perpendicular contém os vetores (1,−1,0) e (0,1,−1), uma rede triangular de √2 ladrilhos (6,4 km no Cu).
  Nenhuma rotação resolve: para qualquer vertical existe um vetor da rede de até 4,5 ladrilhos a menos de 0,05
  ladrilho do plano (busca numérica), e a deformação por ruído suave só entorta a rede. Correção (Heitz & Neyret 2018;
  Mikkelsen 2022): uma grade triangular de um ladrilho, cada vértice com a sua cópia do volume num deslocamento
  aleatório (que também anda pela diagonal, isto é, por outras fatias: nuvens diferentes, não as mesmas deslocadas),
  mistura com pesos baricêntricos^16 (uma cópia em ~83 % da área) que preserva média e variância
  (`CloudNoise.BlendBase`, `BaseCloudMean`); a amostra de luz lê as cópias do ponto que ela ilumina. Medidas:
  - autocorrelação de uma vista de cima do campo (`tools/parity/tiling.py`, 60 000 ft, fov 100): pico 0,43 no
    período da rede → 0,046, o piso de ruído;
  - fração coberta preservada: 0,757 → 0,751 na mesma vista; erro de cobertura onde as cópias se sobrepõem ≤ 0,008
    (uma média simples erraria até 0,09; teste `CloudTests.BlendedCopiesKeepTheCalibratedCoverage`);
  - custo (GPU das nuvens): cruzeiro espalhado 3,88 → 5,17 ms, broken-cruise 3,47 → 5,62 ms (quadro 11,1 → 13,3 ms),
    scattered-approach 2,50 → 3,32 ms (quadro 14,4 → 15,2 ms, abaixo de 16,7). A montagem da grade custa ≈ 0,35–0,9
    ms; o resto é a segunda leitura do volume nas zonas de mistura, que diverge em quase toda warp longe da câmera.
    Medido sem ganho que valesse costuras mais duras: pesos^32 (−0,1 ms), corte 0,08 (−0,1), grade de dois ladrilhos
    (−0,15), cópias menores no volume de 32³ (−0,08); pular a segunda cópia onde a primeira já prova ar limpo deu −0,7
    ms e ficou.

### Fotos de referência das nuvens (2026-10-14)

Sem fotos locais com EXIF, as referências vêm de acervos públicos (baixadas só para comparar, fora do repositório).
São diapositivos e fotos com exposição e balanço de branco desconhecidos: só razões dentro da mesma imagem valem
(cor b/r em luz linear e contraste entre percentis dos pixels de nuvem), nunca o nível absoluto.

| Foto | Fonte e licença | Para que serve |
|---|---|---|
| Fair weather cumulus, Coconut Creek, Flórida (R. F. Kresge, dez. 1977) | NOAA Photo Library, [Commons `Cumulus1 - NOAA.jpg`](https://commons.wikimedia.org/wiki/File:Cumulus1_-_NOAA.jpg), domínio público | Cu humilis vistos do chão: bases planas, topos pequenos, espaçamento irregular |
| Cúmulos sobre o mar, Havaí | NOAA, [Commons `Cumulus13 - NOAA.jpg`](https://commons.wikimedia.org/wiki/File:Cumulus13_-_NOAA.jpg), domínio público | campo de Cu rumo ao horizonte: compressão perspectiva sem rede regular |
| Fair weather cumulus bands, Everest, Kansas (S. Corfidi, 10/06/1986) | NOAA/NWS/SPC, [Commons `Wea03320`](https://commons.wikimedia.org/wiki/File:Wea03320_-_Flickr_-_NOAA_Photo_Library.jpg), domínio público | Cu mediocris: couve-flor nos topos, bases escuras e planas na mesma altura |
| Cumulus clouds as seen from an airplane (Jakec, 18/06/2014, 10–11 km) | [Commons](https://commons.wikimedia.org/wiki/File:Cumulus_clouds_as_seen_from_an_airplane.JPG), CC BY-SA 3.0 (só comparação, não redistribuído) | a vista de cruzeiro: topos em domo, campo sem repetição, névoa no horizonte |
| ISS007-E-10773 (Expedição 7, 23/07/2003) | NASA JSC, [Commons](https://commons.wikimedia.org/wiki/File:ISS007-E-10773_-_View_of_clouds.jpg), domínio público | torres vistas de cima: sombras próprias nos topos |

Comparação indicativa (luz linear, pixels de nuvem = acima do 40º percentil de luminância):
- cruzeiro (foto da Jakec, terço inferior, contra `--start cruise --weather scattered`, linhas 560–900): cor b/r 0,97
  na foto, 0,93 no Vulkan; contraste p95/p5 1,59 contra 1,42 e p95/p50 1,28 contra 1,17. A cor confere; os topos
  ainda são mais lisos que na foto (menos relevo de couve-flor entre luz e sombra): é o item em aberto da erosão de
  detalhe à distância. Nenhuma das fotos mostra anéis, lentes escuras ou repetição, os três defeitos corrigidos acima.
- Cu mediocris do chão (foto do Corfidi contra a vista do chão do SBGR): contraste p95/p5 4,1 contra 2,2. A foto tem
  bases muito mais escuras que o céu ao lado; parte é o filme (curva de contraste alta), parte é a base clara demais
  já anotada (ambiente da base `SkyAmbient·0,3 + GroundAmbient·0,6`, research 08 §9.3).

Varredura de paridade depois das três correções (77050c6, contra a referência GL): EV igual em todas as cenas,
ColorChecker 1,16 ΔE00 (GL 1,16), cintilação 43 ppm (GL 47), fantasmas 1,8 / 9 (GL 1,8 / 9), névoa 0,5 % (GL 0,5).
**Bloqueio da troca:** o tempo de GPU das nuvens passou o do GL nas cenas com nuvem (seção Clouds: scattered-approach
+1,45 ms, broken-cruise +3,0 ms, overcast +1,06, bench-fog +0,9; quadro: scattered-approach 13,45 → 15,21 ms,
broken-cruise 9,95 → 13,21 ms; nas demais o quadro do Vulkan é 1,6 a 10,9 ms mais rápido). Antes desta sessão as
nuvens já custavam +0,4 ms no broken-cruise; a correção dos anéis somou ≈ 0,5 ms e o ladrilhamento ≈ 2 ms. Pela regra
do §9.3 (nenhuma outra métrica piora) a troca espera a otimização da marcha das nuvens ou a aceitação do custo pelo
dono (o quadro do scattered-approach, 15,2 ms, cabe nos 16,7 ms da meta de 60 fps na GTX 1050 Ti). Também anotado:
com TAA, o night-colour mede 2653 K no Vulkan contra 3171 K no GL (com SMAA 3014 contra 3036 K). É a correção do
canal saturado do TAA no marco 2 (o TAA do GL cortava o vermelho), e não vem das nuvens (sem nuvens: 2613 contra
3232 K), do TAA longe em repouso (desligado: 2761 K) nem das luzes depois do TAA (de volta dentro dele: 2660 K). O TAA
do Vulkan ainda sai 360 K mais quente que o SMAA: fica para investigar.

### Nuvens: custo de GPU no nível do GL (2026-10-14)

Decisão do coordenador: otimizar a marcha antes da troca. Alvo: a seção Clouds ≤ GL + 0,2 ms em cada cena com nuvem,
mantendo a autocorrelação do ladrilhamento ≤ 0,06, sem anéis nem elipses, cintilação e fantasmas iguais ou melhores.
Para saber onde ia o tempo, a seção Clouds ganhou subseções no `--gpu-timing` (`CloudShadowMap`, `CloudNear`,
`CloudMarch`, `CloudReconstruction`, `CloudEnvironment`, `CloudComposite`, `CloudDepthMerge`, `CloudNearBlur`,
`CloudNearTemporal`). Cada passo foi medido no broken-cruise (marcha de 3,86 ms no início):

- **As sondas da superfície (correção dos anéis) custavam 1,7 ms.** A bissecção avaliava três densidades completas
  (cobertura, curl, grade do ladrilhamento) e recomeçava a amostra. Agora a amostra fica onde está e só a luz é lida
  logo abaixo da superfície. Três sondas independentes (uma latência) leem a cópia dominante do ladrilhamento da
  própria amostra, só na primeira entrada com T > 0,5 e a menos de 15 km. Marcha 3,86 → 2,26 ms, sem anéis nem elipses.
- **O segmento próximo é pulado quando nenhum raio da vista chega a uma camada em 600 m** (cruzeiro, deck alto sobre a
  pista): −0,55 ms. Quando chega, só as linhas da tela que podem chegar são desenhadas (tesoura, com os alvos limpos
  como ar limpo): bench-fog 0,65 → 0,37 ms, night-colour 0,61 → 0,32 ms.
- **Ladrilhamento sem desvio.** Os desvios por cópia custavam mais que a leitura, porque mantinham vivos os
  registradores de três cópias. Agora são duas cópias, com pesos (b − b_min)^16 contínuos, e as duas sempre lidas;
  onde a menor não pesa, todos os pixels leem o mesmo texel (acerto de cache). Marcha −0,25 ms.
  - Descartado: um volume com mips, uma leitura trilinear por cópia, ficou mais lento (marcha +0,7 ms, mapa de sombra
    ×4).
  - Descartado: a luz de longe pelo mapa de sombra de Beer. Sem ganho, porque o mapa (50 km) não cobre as nuvens do
    horizonte.
- **Leituras mais baratas na marcha** (juntas, −0,3 ms):
  - o campo de grande escala é lido uma vez por raio;
  - os limiares de cobertura viraram constantes, sem textura;
  - a luz usa três, duas ou uma amostras de cone, e a última cobre o alcance das quatro antigas;
  - a amostra a 3 km usa a cobertura do ponto iluminado (as células têm ≈ 5 km).
- **Composição:**
  - a marcha das bordas e os vetores de movimento das nuvens entram na passada de composição (MRT com mistura
    independente: a cor sobre a cena, o movimento onde alfa = 1);
  - as quatro profundidades vêm de um `GatherGreen`;
  - a fusão de profundidade descarta os pixels sem nuvem;
  - o desfoque do segmento próximo usa cinco amostras lineares por eixo (Rákos 2010).
  - Resultado: composição 0,72 → 0,40 ms.
- **Outros cortes:** à noite (o sol não ilumina nenhuma altitude da tabela) não há marcha de luz (night-colour, marcha
  −0,14 ms). O mapa de sombra é refeito em oito quadros em vez de quatro: 133 ms de idade, metade do custo.
- **Calibração do deck refeita.** Iluminar cada entrada logo abaixo da superfície (sem as cascas) escureceu a base do
  deck de Sc de 0,27 para 0,14, e o topo foi a 0,70. Já era assim desde c9ccc5a: a calibração de `ScatteringScale` = 4
  dependia da amostra funda.
  - A oitava mais funda passa a difundir como a transmitância de dois fluxos, 1/(1 + kτ) com k = ¾(1 − g) ≈ 0,14
    (Bohren 1987), em vez de e^(−b²τ).
  - Com `ScatteringScale` = 3,7: topo 0,675, base 0,283, soma 0,958 (alvo 0,68 / 0,28).

GPU da seção Clouds (ms; GTX 1050 Ti, 1600×900, `tools/parity/capture.sh`, Release):

| Cena | GL | Vulkan antes | Vulkan agora | Δ contra GL | quadro GL → Vulkan |
|---|---|---|---|---|---|
| bench-fog | 1,608 | 2,541 | 1,725 | +0,12 | 16,14 → 12,68 |
| bench-fog-2 | 1,671 | 2,519 | 1,721 | +0,05 | 16,63 → 12,67 |
| broken-cruise | 2,593 | 5,602 | 2,625 | +0,03 | 9,95 → 10,27 |
| overcast | 1,668 | 2,725 | 1,331 | −0,34 | 16,25 → 12,04 |
| rain | 1,486 | 2,133 | 1,132 | −0,35 | 16,19 → 12,14 |
| scattered-approach | 1,864 | 3,344 | 1,463 | −0,40 | 13,45 → 12,72 |
| night-colour | 2,007 | 3,452 | 1,936 | −0,07 | 14,41 → 15,66 |

- Repetições da mesma build variam ±0,1 ms (o night-colour, com o avião sobre a cidade, ±0,2).
- O quadro do night-colour oscila entre 14,4 e 15,7 ms entre execuções sem mudar a seção Clouds: fica para a
  varredura.
- Medidas de imagem:
  - ladrilhamento: pico de autocorrelação 0,044 (vista de cima, `tools/parity/tiling.py`);
  - anéis e elipses: ausentes nas vistas do coordenador;
  - cintilação: 43 ppm (GL 47); com cúmulos espalhados, 51 ppm (GL 54);
  - fantasmas: 1,9 / 7 (GL 1,8 / 9);
  - EV e ColorChecker iguais à referência;
  - deck: 0,675 / 0,283;
  - contraste dentro das nuvens no cruzeiro: p95/p5 1,39 (antes 1,42; a foto de referência dá 1,59). O relevo dos
    topos fica com o item aberto da erosão de detalhe.

### Troca para o Vulkan (§9.1, 2026-10-14)

- **Projetos:** `WingSim.Engine` e `WingSim.Game` passaram a ser os projetos Vulkan, com os arquivos reais.
  - `MonoGame.Framework.Native`; no Game, `MonoGame.Runtime.{Linux,Windows,Mac}.Vulkan` e o conteúdo DesktopVK com a
    biblioteca SM 6.0.
  - O Game copia o fork do runtime (`native/mgruntime/bin/<rid>`) por cima da biblioteca do pacote.
- **Apagados:**
  - os projetos de fontes ligadas `WingSim.Engine.Vulkan` e `WingSim.Game.Vulkan`;
  - os arquivos `*.OpenGL.cs` (`GpuTimestamps.Vulkan.cs` virou `GpuTimestamps.cs`) e o pacote DesktopGL;
  - os 37 shaders SM3 de `src/WingSim.Game/Content/Shaders`;
  - `src/WingSim.Shaders/Placeholders` e `tools/shaders` (as ferramentas dos placeholders);
  - o teste dos literais do MojoShader.
- **As formas antigas de parâmetro no C# compartilhado também saíram.** Eram as colunas, vetores numerados e texturas
  que só os shaders SM3 liam:
  - `PlanToRender{X,Y,Z}`, `TileToCamera{X,Y,Z}`, `PrevClip{X,Y,W}`, `ScreenRow*`, `CsmFocus{U,V,Z}`, `CsmView*N` e
    `IblSh*N`;
  - `WhiteBalance{R,G,B}`, `AerialHaze`, `PavementLighting`, `CityParams`, `TerrainParams`, `MotionBones` e `UvU/UvVN`;
  - `Light{N}*` dos feixes, `LightCount` e `MarchShapeOffset`/`LayerShapeOffset`;
  - as texturas `PaletteTexture`, `ComponentTexture` e `CoverageLutTexture`, com os uploads delas, inclusive o anel de
    três paletas do terreno e a limpeza dos 16 slots de textura a cada quadro, um contorno do DesktopGL.
  - Nenhum `p["…"]` do C# procura um nome que nenhum shader declara (varredura dos nomes contra
    `src/WingSim.Shaders`).
- **Testes:** os testes que leem fontes de shader passam a ler `src/WingSim.Shaders` (`ShaderSources`). O de
  interpolantes aceita membros `nointerpolation`.
- **Fica como referência:** a tag `desktopgl-reference` e as capturas e binários de `data/cache/parity`. Toda mudança
  de render continua medida contra eles (`tools/parity`).
- CLAUDE.md, CODEMAP, ARCHITECTURE, os README do Engine, Game e Shaders, `native/mgruntime/README.md`,
  `tools/parity` e `ArchitectureTests` foram atualizados no mesmo trabalho.
- **Varredura depois da troca (binário de `src/WingSim.Game`):** as diferenças contra a referência são as mesmas de
  antes da troca, isto é, as mudanças deliberadas já medidas (aparência das nuvens, cor da noite com TAA). Valores:
  - EV igual em todas as cenas; ColorChecker 1,16 ΔE00 (GL 1,16);
  - cintilação 43 ppm (GL 47); fantasmas 1,8 / 9 (GL 1,8 / 9); névoa 0,5 %;
  - seção Clouds entre −0,37 e +0,13 ms do GL;
  - quadro mais rápido que o GL em todas as cenas, menos broken-cruise (+0,3 ms) e night-colour (+0,7 ms; a oscilação
    entre execuções desta cena é o item (d) da varredura final).

### Varredura final, itens (a)–(f) (2026-10-14)

Binário Release de `src/WingSim.Game`, GTX 1050 Ti, 1600×900. "Antes" é o main `fe8b010` (a troca); "GL" é a referência
congelada (`data/cache/parity`).

**(a) Faixas residuais nos topos próximos (08 §9.5).**
- **Causa:** é o empilhamento da erosão iluminada, não o march. Com luz constante a RMS das faixas cai para 0,77; sem
  erosão, para 0,85.
- **Descartados:** a bissecção, a caixa de clipe, o acúmulo do jitter, a quantização de 8 bits e o tamanho do volume de
  detalhe.
- **Correção (bee0d0c):** a erosão é mais fraca na base plana do Cu, com reforço −0,3 no lugar de +0,6.

| Métrica (vista do solo em SBGR, linhas 0–260, faixa de 3–8 px) | Antes | Depois | GL |
|---|---|---|---|
| RMS da banda (níveis) | 1,20 | **0,99** | 1,06 |

No recorte 2× ainda se veem ondulações fracas nas partes mais claras. O critério de RMS está cumprido; o visual, quase.

**(b) Topos de Cu achatados e base clara demais.**
- **d433d5b:** menos céu na base do Cu (ambiente 0,3 → 0,2).
- **2ff1ce3:** luz do sol de longo alcance pelo mapa de sombra Beer além do cone de luz. Onde o mapa esmaece, volta à
  amostra de 3 km (`ShadowMapOpticalDepth`).

| Métrica | Antes | Depois | Referência |
|---|---|---|---|
| Contraste dentro da nuvem, cruzeiro (p95/p5) | 1,39 | **1,59** | foto 1,55 |
| Base/céu, vista do solo | 1,12 | **0,99** | foto Corfidi 0,62–0,88 |
| Base do deck de Sc (πL/E) | 0,283 | **0,255** | dois fluxos 0,25–0,30 |
| Topo do deck de Sc | 0,675 | 0,675 | — |

A base continua um pouco mais clara que a foto.

**(c) Cor da noite com TAA, 2653 K contra 3014 K do SMAA.** Só análise; nenhuma mudança de código.
- **Causa principal: o recorte do display.**
  - O SMAA mantém as lâmpadas como pontos nítidos estourados em branco: 2668 pixels quase brancos, contra 327 com TAA.
  - O TAA espalha a energia delas na própria tonalidade.
  - Sem os pixels saturados, a diferença cai para 2741 K contra 2926 K (≈ 185 K).
- **A compressão do TAA explica ≈ 80 K.** Baixá-la (K = 4) ganha +80 K, mas a cintilação de dia sobe de 43 para 50 ppm:
  rejeitado.
- **Desligar o clipe não muda nada.**
- **Ressalva do item (d):** os 2653 K são de um estado transitório da exposição.
  - Em regime (`--frames 400`) os dois builds convergem para EV100 0,24–0,33.
  - Nesse regime os valores são GL TAA 2590 K, GL SMAA 2820 K, Vulkan TAA 3710 K e Vulkan SMAA 2699 K.
  - Com mediana 4–7 de código e 110–190 mil pixels "iluminados", essa medida é dominada por poucos pixels e não serve
    para comparar.

**(d) Oscilação do tempo de quadro em night-colour.**
- **Causa:** o relógio da GPU.
  - Segundo o trace do `nvidia-smi`, a GTX 1050 Ti fica em 139–949 MHz enquanto o terreno carrega.
  - Ela precisa de ≈ 1,5 s de carga para chegar ao boost de 1,75 GHz.
  - A captura de 8 quadros cronometrava a subida.
- **Correção (4d0799a):** com `--gpu-timing` a captura segura 150 quadros de aquecimento depois que o terreno assenta
  (`GpuWarmupFrames`). Também entram as seções de GPU `Buildings` e `AirportLights`.

| night-colour, 7 execuções | Antes | Depois |
|---|---|---|
| Quadro de GPU (ms) | 14,3–15,7 | **14,19–14,78** (média ≈ 14,45) |

O que resta de dispersão está nas seções limitadas por ALU (AO, Sky); Post e TAA, limitados por memória, ficam
constantes.

**Efeito colateral, medido depois do commit e corrigido na documentação:**
- Os quadros segurados também dão tempo para chegar o conteúdo que continua carregando depois que as malhas do terreno
  assentam. O snap da exposição no primeiro quadro contado passa a medir a cena completa.
- Em night-colour a exposição vai de EV100 −6,3 (transitório de um snap sobre cena incompleta, igual no GL) para 0,2,
  o valor de regime dos dois builds.
- Por isso essa cena não se compara mais imagem a imagem com o conjunto de referência; compara-se em regime
  (`tools/parity/README.md`).
- Todas as outras cenas da varredura mantêm o EV.

**(e) Caminho de qualidade máxima, MSAA e FSR 1.**

*Matriz de AA* (vista aa-close: `--benchmark clear --camera orbit --orbit 210,8,45 --frames 60`). O erro nas bordas é
o erro médio nos 10 % de pixels de maior gradiente, contra a referência 4×4 (`--render-scale 4 --aa off`).

| Modo | Erro nas bordas | Quadro de GPU |
|---|---|---|
| TAA 200 % ("DLAA") | **4,40** | 32,8 ms |
| TAA 150 % | 5,09 | 22,6 ms |
| TAA 100 % | 5,15 | 11,6 ms |
| SMAA 100 % | 5,21 | 10,6 ms |
| sem AA | 5,49 | 10,0 ms |
| TAA 75 % (TAAU) | 6,48 | 8,4 ms |

- O supersampling já existia. Acima de 1, `PostSettings.RenderScale` faz o TAA resolver no tamanho de render e o
  `HdrResampler` filtrar para baixo; vai até 200 % nos Settings e 400 % na linha de comando.
- 200 % é a referência de qualidade para hardware classe RTX. Na 1050 Ti custa o triplo do quadro.

*MSAA no Vulkan: não adotado.*
- O fork do runtime aceita alvos multisample (`msImage` + `resolve_view`, `caps.MaxMultiSampleCount = 4`,
  `native/mgruntime/src/vulkan/MGG_Vulkan.cpp`).
- Mas o render pass resolve só o primeiro anexo (`firstTarget->resolve_view`, linha 3485), com filtro de caixa.
- Nossa cena escreve cor, profundidade linear e movimento em MRT, e GTAO, nuvens e TAA leem profundidade por pixel.
  Profundidade e movimento não podem ser resolvidos por média.
- O resolve de caixa em HDR traz de volta o aliasing das bordas claras que um resolve tonemapeado evita.
- O MSAA não trata o aliasing de shading (especular) nem o de alpha-test: o TAA continua necessário.
- **Memória:** cor, depth-stencil, profundidade linear e movimento somam 20 B por amostra. Em 1600×900 4× seriam
  ≈ 115 MB de alvos de cena, contra ≈ 29 MB hoje, sem contar a banda.
- Adotar exigiria um resolve por anexo no runtime e um resolve próprio (tonemapeado para a cor, mín./amostra 0 para a
  profundidade). Nada medido indica ganho sobre TAA + supersampling.

*FSR 1 (AMD FidelityFX Super Resolution 1, MIT).*
- **Implementação:** `src/WingSim.Shaders/Passes/PostFsr.fx` porta os caminhos EASU e RCAS de 32 bits de `ffx_fsr1.h`.
  - Usa o tonemap reversível c/(1+max) da AMD, porque a cena é HDR linear.
  - Recíprocos exatos, protegidos onde o original contava com o resultado finito do truque de bits para 0.
- **Pipeline:** `FsrUpscaler` roda no lugar do resample (passo 8) abaixo da escala 1.
  - O TAA, se ativo, resolve no tamanho de render.
  - O tonemap pula o próprio CAS (`PostProcessor.SceneSharpened`).
- **RCAS:** 2 stops. Os 0,2 da AMD, ajustados para nitidez percebida, ficaram mais longe da referência.
- **Configuração:** Settings → Gráficos → "Upscaler" (Auto / TAAU / FSR 1), `--upscaler auto|taau|fsr1`, rótulo no HUD.
  Créditos em `CREDITS.md` e `src/WingSim.Shaders/CREDITS.md`.

Matriz de upscalers (mesma vista). O erro é o do solo, sem as linhas de céu, cujo ruído de quadro a quadro
(±0,45 nível) mascarava a média.

| Escala | Modo | Erro médio | Erro nas bordas | Quadro de GPU |
|---|---|---|---|---|
| 75 % | TAA + TAAU | **3,22** | **7,51** | 8,37 ms |
| 75 % | TAA + FSR 1 | 3,56 | 9,34 | 8,72 ms |
| 75 % | SMAA + Catmull-Rom | 3,59 | 9,94 | 8,27 ms |
| 75 % | SMAA + FSR 1 | **3,41** | **9,25** | 8,49 ms |
| 67 % | TAA + TAAU | **3,33** | **8,33** | 7,72 ms |
| 67 % | TAA + FSR 1 | 3,66 | 10,03 | 7,85 ms |
| 67 % | SMAA + Catmull-Rom | 3,73 | 10,57 | 7,15 ms |
| 67 % | SMAA + FSR 1 | **3,63** | **9,94** | 7,67 ms |

- O FSR 1 custa 0,93 ms em 1600×900 nos dois passes. Com TAA, o resolve no tamanho de render economiza 0,3–0,5 ms.
- **Auto:** TAAU com TAA (as amostras temporais ganham de qualquer reconstrução espacial) e FSR 1 sem TAA (ganha do
  Catmull-Rom nas duas métricas, por +0,2–0,5 ms).
- O padrão do usuário (TAA, 90 %) continua no TAAU, sem mudança de imagem.
- FSR 2/3, DLSS e XeSS seguem como os passos seguintes desta seção (§10).

**(f) CI do runtime Vulkan (a34dbf9).**

| `.github/workflows/mgruntime.yml` | Antes | Depois |
|---|---|---|
| Disparo | só `workflow_dispatch` | `push` em `native/mgruntime/**` e no próprio arquivo, mais `workflow_dispatch` |

Os caminhos dos artefatos batem com a saída do premake. Falta confirmar na aba Actions depois do próximo push (aqui não
há `gh`).

**Varredura de paridade completa depois dos itens** (Release, `tools/parity/capture.sh` + `compare.py` contra o GL):

| Métrica | GL | Vulkan |
|---|---|---|
| Cintilação | 47 ppm | 43 ppm |
| Fantasmas, média / máx. | 1,8 / 9 | 1,6 / 8 |
| Névoa | 0,5 % | 0,5 % |
| ColorChecker (ΔE00) | 1,16 | 1,16 |

- EV igual em todas as cenas, menos night-colour (ver item d).
- **Seção Clouds:** de −0,38 a +0,17 ms do GL.
- **Ladrilhamento vertical:** 0,041 (limite 0,06).
- **Quadro de GPU:** mais rápido que o GL em todas as cenas, menos broken-cruise (+0,4 ms). Nesta varredura
  night-colour ficou igual ao GL (−0,05 ms).
- **Testes:** 1187 aprovados.

### Corridas entre quadros em voo (vídeo do dono, 2026-10-14)

**Sintomas.** O vídeo do dono (tela de configuração do voo, preview do A320 em SBGL, 1920×1024, 53 quadros) mostrava
três defeitos:
1. quadros inteiramente pretos, incluindo a UI (2 de 53);
2. o pavimento escurecendo em quadros isolados (média da região 92 → 55 em 5 quadros);
3. a faixa superior alternando entre dois brilhos em cerca de 40 % dos quadros.

Segundo o dono, a cintilação começa quando a câmera se aproxima do avião.

**Por que as capturas não pegavam.**
- Toda captura (`--screenshot`, `--dump-frames`, `--check-flicker`) lê o quadro com `GetData`, que submete o quadro e
  espera por ele.
- Nunca há dois quadros em voo, e as corridas entre CPU e GPU somem.
- **Hipótese confirmada:** com a leitura assíncrona (abaixo), o mesmo cenário falha; com leitura síncrona, passa.

**Medição sem sincronizar.**
- O runtime ganhou uma captura assíncrona (mudança 17, `MGG_FrameCapture_*`). Cada `Present` copia a imagem
  apresentada, reduzida a ½, para um buffer do slot do quadro, dentro do próprio command buffer.
- A cópia é lida quando o runtime já esperou a fence do slot. A leitura não acrescenta sincronização.
- **`--check-glitches N`** roda o jogo como em uso normal (back buffer, vsync, 3 imagens de swapchain em FIFO) e avalia
  os quadros com `FrameGlitchCheck`:
  - falha em quadros pretos ou não desenhados;
  - falha em blocos (16 × 9) que saltam mais de 8 níveis e voltam em até 4 quadros.
- `--glitch-zoom` reproduz o zoom do dono com uma varredura de distância roteirizada. Teclado e mouse ficam ignorados,
  porque a janela abre na área de trabalho do dono e o ponteiro dele contaminou as primeiras medições.

**Causas** (runtime, `native/mgruntime`, mudanças 14–16, notas em `upstream/13`–`15`):
1. **Buffers reaproveitados cedo demais.**
   - Um vertex buffer descartado (`SetDataOptions.Discard`, usado pela UI e pelos sprites a cada flush) voltava à
     lista livre dois `Present` depois.
   - Com 3 imagens de swapchain, o quadro que o usava ainda podia estar na GPU.
   - `SetData` sem `Discard` escrevia a memória mapeada que a GPU estava lendo.
2. **Uploads de textura fora de ordem.**
   - `Texture.SetData` era submetido na hora, à frente do quadro inteiro em gravação.
   - Todos os draws do quadro viam o último upload.
   - O A320 reescreve texturas pequenas por instância e parte a cada pose (paletas dos nós em lote do E1) e a tabela
     de lâmpadas. Isso explica por que só o A320 cintila: o 737 passa limpo antes e depois.
3. **Flush no meio do quadro sem esperar a imagem da swapchain.**
   - A submissão antecipada (read-back, buffer de uniformes cheio) não esperava o semáforo de aquisição.
   - O caminho de redimensionamento esperava o semáforo pela segunda vez: `VUID-vkQueueSubmit-pWaitSemaphores-03238`.
   - É o candidato para os quadros pretos, que não reproduzi (ver abaixo).
4. **Shader.** Em `Clouds.fx` o ruído curl e o histórico dividiam o registrador t2, e um dos dois ficava sem binding
   (`VUID-VkDescriptorSetLayoutCreateInfo-binding-00279`, os 4 avisos antigos). O curl foi para t3.

**Antes/depois sem sincronizar** (Release, GTX 1050 Ti, SMAA, Ultra, 600 quadros por cena; "topo" = linhas 0–1 dos
blocos, "solo" = linhas 5–8):

| Cena | Antes: quadros com excursão (topo / solo), máx. | Depois |
|---|---|---|
| Setup, A320, zoom 60 → 12 m | 9 (9 / 0), 45 níveis | **0** |
| Setup, A320, zoom 60 → 6 m | 143 (131 / 79), 85 níveis | 18 (3 / 2), 16 níveis* |
| Setup, configurações do dono, zoom 60 → 8 m | 20 em 115 quadros (0 / 20), 24 níveis (17 %; limite de tempo) | 2 em 600 (0 / 2), 20 níveis* (0,3 %) |
| Setup, 737, zoom 60 → 12 m | 0 | 0 |
| Em voo, A320, cabine | 0 | 0 |
| Quadros pretos ou não desenhados | 0 em todas | 0 em todas |
| Validação Khronos (com validação de sincronização) | 6 erros (03238 ×2, 00279 ×4) | **0** |

\* Os resíduos marcados não são corridas, segundo os recortes:
- perto de 6–8 m, as letras da fuselagem e a borda da asa atravessam um bloco em menos de 4 quadros;
- na volta da varredura de zoom, o conteúdo retorna ao estado anterior.

Por isso as cenas de regressão param em 12 m.

**Limites e honestidade.**
- **Quadros pretos:** não reproduzi nenhum, nem antes nem depois, em todas as execuções. A correção 3 é a causa
  plausível, mas não está demonstrada.
- **Validação de sincronização:** ativada por variável de ambiente e por arquivo de settings, não acusou nenhum hazard
  nem antes. As corridas eram de memória do host e de ordem de submissão, que o syncval não rastreia.

**Verificação permanente.** `tools/parity/glitches.sh` roda três cenas e falha em quadro preto ou excursão:
- zoom no A320;
- zoom no 737;
- cabine do A320 em voo.

### Vídeo do dono: cabine do A320 sobre São Paulo (2026-10-14)

**Cena e medida.**
- O vídeo tem 21 s, com SMAA e VSync, e mostra a subida da cabine do A320 saindo de SBGR.
- A cena reproduzida tem `--position -23.47,-46.56,3300,75 --camera cockpit --head 0,-26,0.8`, 250 KCAS e preset High,
  em 1920×1002.
- **Métrica de piscar:** pixels que mudam mais de 16 níveis de luma e voltam no quadro seguinte, em ppm de
  pixel-quadros, em 60 quadros.

| Região (SMAA) | Antes | Depois | TAA |
|---|---|---|---|
| Cidade pelo para-brisa | 5505 | **3108** | 10 |
| Painel sob os displays | 1545 | **195** | 0–1 |
| Console lateral esquerdo | 230 | **124** | 1 |
| Quadro inteiro | 1756 | **1012** | 3 |

**Causas.**
1. **Acne de sombra no painel:** a cascata de foco não tinha normal offset suficiente.
   - O painel do A320 do FG tem camadas coplanares (rótulos, molduras) milímetros à frente da superfície.
   - O mapa segue o avião sem snap, então o hachurado da acne deslizava a cada mudança de atitude.
   - Sem TAA, isso piscava; com TAA, era borrado.
   - **Correção:** offset de 3 texels.
   - **Descartado com medida:** PCF bilinear e um viés de inclinação maior não mudaram nada. Sem sombras, 96 ppm.
2. **Dither da troca de nível da cidade, novo a cada quadro.** Ele foi feito para o TAA calcular a média.
   - **Correção:** sem TAA, cada prédio troca de nível inteiro, numa profundidade própria dentro da faixa (semente do
     prédio, limiares complementares), uma vez só.
   - `RenderContext.TemporalAntiAliasing` informa os passes.
3. **O resto da cidade é aliasing geométrico:** casas sub-pixel em movimento. Só um filtro temporal resolve isso
   (TAA: 10 ppm).

**TAA ou SMAA.**
- Com o TAA, o quadro custa o mesmo (21,3 ms contra 21,5 ms com SMAA nesta vista) e quase nada pisca.
- O TAA continua o padrão. O texto do item "Anti-aliasing" nos Settings agora recomenda o TAA e diz o que o SMAA/FXAA
  não resolvem.
- Os presets não mudam o AA, para não desfazer a escolha do usuário.

**Desempenho na vista da cabine sobre a cidade** (TAA, escala 1, 1920×1002, `--gpu-timing`, 60 quadros):

| Seção | ms | Observação |
|---|---|---|
| Quadro | 24,0 → **22,6** | |
| Avião (opacos) | 8,63 → **7,11** | descarte antecipado pelo pré-passe |
| AO + pré-passes (terreno 1,27, cidade 1,47) | 4,16 | |
| Terreno | 2,70 | |
| Cidade | 1,64 | |
| Sombras | 1,47 | |
| TAA + pós | 2,0 | |
| Céu | 0,67 | |

- **O avião é limitado por pixel:** cai de 8,63 para 2,67 ms em escala 0,5.
- **O PCSS custa 2,2 ms** dele: 6,45 ms sem sombras.
- **O resto não depende de IBL nem de luzes locais.** A malha da cabine é densa: 33,5 MB de buffers e 863 nós. A
  hipótese é sobre-sombreamento por quads em triângulos pequenos (não medido diretamente).
- **Descarte antecipado (`ModelHiddenByPrepass`):** o `PS_Lit` escreve `SV_Depth` e perde o early-Z. Agora ele descarta,
  antes da iluminação, o fragmento que está 3 % + 3 cm atrás das quatro amostras do pré-passe de meia resolução (o do
  GTAO, que já inclui o avião). Ganho: −1,5 ms.
- **Profundidade conservadora não serve com profundidade log.** A corda da interpolação fica acima do log, e a tangente
  é frouxa demais perto da câmera.

**O que impede os 60 fps (16,7 ms):** faltam cerca de 6 ms.
- Candidatos: o custo por pixel da cabine (decimar ou dar LOD à malha no conversor, ou usar 8 taps de PCSS na cabine);
  os pré-passes de terreno e cidade atrás do painel; o GTAO.
- Ficaram no backlog 08 §11 com estes números.

**Janelas de automação.**
- `--hidden-window`, o padrão para `--screenshot`, `--dump-frames` e `--ui-screenshot`, mantém a janela escondida
  (runtime, mudança 18). `--show-window` mostra.
- Os scripts de `tools/parity` usam as duas travas.

### Para-brisa: o vidro gravava vetores de movimento (relato do dono, 2026-10-15)

- **Sintoma:** de dentro da cabine do A320, tudo o que se via pelo para-brisa ficava borrado e quadriculado sempre que
  o avião se movia.
- **Causa:** `ModelRenderer.DrawMotionVectors` desenhava também as primitivas transparentes (o vidro), e isso vinha
  desde a introdução do TAA (7f4bd2c).
  - Vista da cabine, a janela não se move em relação à câmera. O TAA lia "movimento zero" nos pixels do vidro e
    reprojetava a paisagem como se estivesse parada, misturando o histórico da paisagem que passava.
  - Com o 737 isso não aparecia, porque a cabine não era vista por dentro. A cabine transparente do A320 (E1 fase 2)
    tornou o defeito visível.
- **Correção:** o vidro não grava movimento. O pixel de uma janela mostra sobretudo a cena atrás dela, e o
  movimento dessa cena é o que vale para o TAA. De quebra, saiu um `Concat` de LINQ do mesmo passe (alocação por
  quadro).
- **Medida (cenas novas `cockpit-roll` e `cockpit-roll-smaa` do `tools/parity/capture.sh`):** a região do para-brisa
  com TAA foi comparada ao mesmo quadro sem histórico (SMAA).

  | | PSNR | Erro médio |
  |---|---|---|
  | Antes | 26,8 dB | 6,0 níveis |
  | Depois | 33,7 dB | 2,9 níveis |

### Luzes que piscam atrás de silhuetas (relato do dono, 2026-10-15)

- **Sintoma:** com o A320 parado à noite, as luzes da pista atrás da deriva piscavam quadro a quadro; luzes distantes
  piscavam; a luz branca de cauda sumia de algumas posições de câmera.
- **Medida antes** (SBGR 22:00, `--orbit 90,3,45`, strobe e beacon desligados, avião assentado `--sim-seconds 60`, vista
  de medição `--exposure 4`, `tools/parity/lampstab.py`): 93 lâmpadas, 39 variando mais de 2 % de um quadro ao outro, pior
  125 %, p95 91 %. `--check-flicker` noturno: 2722 ppm (15592 com os strobes, cujos clarões são mudança legítima).
- **Causa:** as lâmpadas são desenhadas depois do resolve, sem jitter, mas a oclusão lia **uma** amostra da profundidade
  rasterizada **com** jitter (`Lights.fx` `LensVisible`, `AirportLights.fx` no centro da luz). Uma lâmpada menor que um
  pixel ao lado de uma silhueta (deriva, asa, pilone) caía no oclusor em parte dos 8 offsets de Halton e fora dele no
  resto: piscava com o período do jitter. Duas causas somavam: a amostra não estava registrada com o jitter (meio pixel de
  erro médio) e, no horizonte, o chão visto rasante cobre centenas de metros por pixel: a amostra meio pixel abaixo de uma
  luz de pista a 2 km fica muito mais perto que a luz e a "escondia". O halo de cada sprite seguia a mesma amostra (5
  taps) e acendia/apagava inteiro. Também: os sprites da aeronave usavam o tamanho de render como `ScreenSize` ao desenhar
  na saída do TAAU (escala < 1).
- **Correção (histórico de oclusão por lâmpada, `Lights/LampVisibility`, `Lighting/LampVisibility.hlsli`):**
  - a cada quadro uma técnica `Visibility` (em `Lights.fx` e `AirportLights.fx`) mede S, a fração da imagem nítida da
    lâmpada que a profundidade deste quadro deixa visível: teste registrado com o jitter (q·escala + jitter), bilinear
    entre as 4 amostras, e uma amostra só oclui se a superfície dela, estendida pela própria inclinação de profundidade
    até a linha de visada da luz, continuar na frente (a inclinação é a menor diferença unilateral, e zero num mínimo
    local: uma haste ou borda de asa de 1–2 px);
  - um texel RGBA32F por lâmpada guarda os últimos 8 valores (um ciclo do jitter) e o quadro que o escreveu; as lâmpadas
    são desenhadas com a média. Numa vista parada as 8 amostras são as mesmas a cada ciclo: a média é exatamente
    constante, e uma borda que cruza uma lâmpada a apaga ao longo de ~1 px de deslocamento;
  - uma lâmpada maior que um pixel mantém a forma da oclusão (teste por pixel), renormalizada para a média;
  - slots: os sprites da aeronave pelo índice da lâmpada no pacote (um strobe que acende não desloca os outros); cada
    aeroporto reserva uma faixa (`LampSlotAllocator`, `AirportGpu.EnsureLampSlots`), liberada quando ele sai;
  - as luzes do aeroporto passam a ser desenhadas depois do resolve também sem TAA (o caminho com jitter dentro da cena
    saiu); `RenderContext.LightsAfterResolve` e `IResolvedLightSource.CanDrawResolved` saíram com ele.
  - **Achado do runtime:** uma textura lida só com `Load` fica sem binding no MonoGame (ele liga texturas pelos samplers):
    o histórico lido assim saía vazio. Regra nova no README dos shaders: ler sempre por um sampler (ponto).
- **Medida depois:** `lampstab.py` na mesma cena: 95 lâmpadas, 5 acima de 2 % (pior 7,2 %, p95 1,9 %, mediana 0,34 %);
  as 5 são o entorno de lâmpadas sobre a fuselagem iluminada (a vista de exibição soma a cena). Na camada das lâmpadas
  (novo `--check-lamps`, a imagem HDR depois menos antes das lâmpadas): 171 lâmpadas, pior 0,05 %. `--check-flicker`
  noturno 2722 → 44–46 ppm (limite 200).
  - Sem assentar o avião, a asa ainda oscila (modo de flexão ~2 Hz depois de pousar no trem): as luzes atrás da ponta
    da asa variam até 20–30 % por quadro com SMAA também, isto é, é a asa que se move, não o teste. A cena de regressão
    assenta 60 s.
- **Verificação permanente:** `--check-lamps PCT` (`Engine/Graphics/LampStabilityCheck`, código de saída 8) com
  `--still-lights` (relógios de piscar parados: clarão não é piscar); cena de paridade `lamps`; testes
  `LampVisibilityTests` (faixas de slots, anel = um ciclo de jitter, nenhum `Load` no shader, a verificação pega uma
  lâmpada que pisca e aceita um fade).
- **Custo (GTX 1050 Ti, 1600×900):** seção `LampVisibility` 0,20 ms (5339 luzes de SBGR + os sprites); quadro night
  10,61 → 10,76 ms, night-smaa 10,34 → 10,55, aircraft-night-close 9,58 → 9,68. Imagens iguais fora das lâmpadas (|Δ|
  médio 0,54–0,64, no ruído).

### Auditoria Vulkan 2026-10-15 (frente R-FIX, fase A)

Pedido do dono depois dos relatos de hoje: medir se a migração deixou regressões além das relatadas, antes de seguir com
os itens. Três frentes: A1 (conjunto de paridade inteiro), A2 (cenas de estresse novas, com o GL como verdade) e A3
(revisão de cada convenção da API que o porte tocou).

**Método da A1 (três capturas do mesmo conjunto, mesma máquina, mesmo cenário de hoje).** O conjunto de referência foi
capturado em 13/10 com o cenário e os dados daquele dia; comparar com ele mistura código e dados. Por isso:
- **GL agora:** os binários de referência (`desktopgl-reference-bin`) com os pacotes da *tag* `desktopgl-reference` e o
  cenário de hoje (o `data/world` do *checkout* principal ligado por *symlink*, como o `capture.sh` já fazia para o GL);
- **troca (fe8b010):** a mesma coisa com o *build* do commit da troca para o Vulkan;
- **Vulkan agora:** o `HEAD` deste trabalho.

GL agora contra a referência de 13/10: igual (céu da noite 15,6/9,1/1,7 nos dois, `night`), isto é, o cenário não
mudou o que o GL mostra.

| Cena | troca → agora: \|Δ\| médio, % > 8 | Atribuição |
|---|---|---|
| bench-clear, flicker, ghosts, dusk, night, aircraft-close, aircraft-night-close | 0,3–0,8, ≤ 0,4 % | ruído (piso 0,56) |
| haze | 2,5, 2,3 % | só o texto do HUD (a cena mostra o HUD) |
| night-smaa | 1,6, 1,8 % | as lâmpadas depois do resolve também sem TAA (item 1 desta frente) |
| bench-fog, rain | 3,4 e 2,7, ≤ 5 % | nuvens: bee0d0c, d433d5b, 2ff1ce3 (documentados acima) |
| overcast, scattered-approach, broken-cruise | 5,5 / 4,1 / 7,6, 10–14 % | os mesmos commits das nuvens |
| night-colour | — | exposição em regime contra o transitório (item d da varredura final) |

GL agora → Vulkan agora: as diferenças grandes são as conhecidas:
- **night (37 % > 8):** o TAA do GL perdia a energia das luzes do aeroporto (núcleos a 0,02, "Luzes do aeroporto depois do
  TAA"). Com SMAA os dois são iguais, inclusive o céu da noite (30,5/14,1/1,0 nos dois): o céu laranja do Vulkan com TAA
  é o *bloom* das luzes, que o GL não tinha.
- **cloud scenes:** a aparência das nuvens, mudança deliberada medida.
- **bench-fog:** EV 13,38 → 13,64 (+0,26 EV, imagem mais escura). Vem da leitura incidente (12,58 → 13,00), isto é, da
  transmissão do mapa de sombra das nuvens sobre o medidor, não da composição. É a calibração nova das nuvens (o *deck*
  passa mais luz difusa); fica anotado no item 4 desta frente.

Nenhuma regressão sem causa conhecida no conjunto de paridade. As regressões estão nas cenas que o conjunto não tinha
(A2, abaixo).

#### Cortina hachurada ao lado de morros (item 10)

- **Sintoma (relato e captura do dono):** perto do Rio, um "lençol" translúcido de linhas finas entre a silhueta de um
  morro e o chão; aparece quando o avião passa perto de montanhas; o dono também o viu na cabine.
- **Reprodução (cena A2 `terrain-pass`):** 737 a 900 ft passando pelos morros do Rio às 17h30 (`--position
  -22.953,-43.196,900,270 --orbit 160,4,70`). Ao lado da silhueta, sobre o mar, uma treliça de linhas; os prédios ao longe
  arrastam um borrão horizontal. Medida (`tools/parity/hatch.py`, energia de alternância entre linhas na caixa
  1240,385–1420,440): **TAA 1,96, SMAA 0,82, GL 1,45**. Sem nuvens 0,97: as nuvens pioram, mas o defeito é do TAA (o GL
  também o tinha).
- **Causa (PostTemporal.fx):** o tratamento de repouso dos pixels parados (caixa de variância larga e sem os limites da
  vizinhança, piso de σ longe, peso do quadro corrente pela metade, `missedThin`) supõe que "o mundo estático não descobre
  nada abaixo de um pixel por quadro". Com a câmera em translação isso é falso: o morro desliza sobre o mar por paralaxe
  a frações de pixel por quadro; cada pixel de mar descoberto herda no histórico a cor do morro, e a caixa larga a deixa
  ficar por dezenas de quadros (a memória de 50 quadros dos pixels longe), um rastro translúcido; o jitter faz dele uma
  treliça. Desligando só o `missedThin` nada muda (1,98); desligando o repouso, 0,94.
- **Correção: confiança do histórico.** Dois alvos RGBA8 em pingue-pongue guardam, por pixel, os quadros desde a última
  perturbação (0 … 1 = 8 quadros, um ciclo do jitter). Perturbação: a vizinhança em X cruza uma borda de profundidade do
  mundo estático cujos dois lados se movem um relativo ao outro mais de 0,05 px/quadro (paralaxe), ou um pixel de nuvem
  recebe histórico de objeto em movimento. O tratamento de repouso só vale com a confiança cheia; o resto usa a caixa
  estrita. Cuidados medidos:
  - zerar a confiança em toda desoclusão (não só na paralaxe) fazia cintilar as feições finas paradas: 46 → 91 ppm;
  - a deriva das nuvens pelo vento (≤ 0,1 px/quadro) e o tremor do avião parado no trem contavam como paralaxe: 64 ppm. As
    nuvens contam como mundo estático na conta da paralaxe (a câmera é que descobre algo atrás delas), e objetos em
    movimento ficam de fora (o histórico deles já tem caixa estrita e o rastro rejeitado);
  - a confiança em R16F custava 0,36 ms (o mesmo em uma leitura à posição do pixel); em RGBA8, 0,12 ms.
- **Medida depois:** `terrain-pass` 1,96 → 0,90–1,01 (SMAA 0,82); o borrão dos prédios some (inspecionado em recortes 3×); cintilação 46 → 46 ppm; `lamps` 0,05 → 0,09 % e 45 → 46 ppm; fantasmas
  0/0; TaaResolve 0,71 → 0,83 ms (quadro +0,11 a +0,18 ms).
- **Regressão achada depois do *merge*: luzes da cidade vistas do alto.** A cena `night-colour` (São Paulo de 5 km às
  21h, 8 quadros) perdeu os núcleos claros das luzes: solo aceso 204 533 → 194 468 px, 2873 → 2429 K, código mediano
  7 → 5, com a mesma exposição (EV100 0,21). Bisseção na mesma cena: início 204 555 px/2870 K/7, item 1 204 603/2872/7,
  *merge* do item 1 204 501/2873/7, confiança 194 469/2429/5: é a confiança. Causa: a confiança começava em 0 depois de
  um corte de câmera e só enchia em 8 quadros; até lá o tratamento de repouso ficava desligado e as lâmpadas
  subpixel perdiam a cobertura acumulada pela caixa larga, perda que a memória longa do repouso carregava por dezenas de
  quadros (com 60 quadros ainda 186 817 px/2734 K, contra 189 065–189 262/2778–2780 no início). Correção: o histórico que
  um corte reconstrói só do quadro corrente não guarda nada de outra superfície e recebe confiança cheia na hora; o
  histórico reprojetado de fora da tela continua contando como perturbado (dar-lhe confiança cheia também subiu os
  fantasmas da nuvem de 74,8 de média em cinco corridas para 77,1 em duas). Depois: `night-colour` 204 403 px/2870 K/7
  (60 quadros: 188 974–188 984/2774/6), cintilação 47 → 44 ppm, `lamps` 0,04 % e 47 ppm, `terrain-pass` 0,91 (SMAA
  0,84), `ghosts-cloud` 74,3 de média (cinco corridas 73,8–75,6, contra 73,6–75,7 antes) e máximo 152–219 (antes
  153–180, o máximo por quadro varia assim entre corridas iguais), `ghosts-fog` 0,7 de média e máximo 6;
  TaaResolve igual (0,90 ms).
- **Fantasma das nuvens (item 3):** a mesma correção rejeita o histórico de objeto em movimento nos pixels de nuvem. As
  cenas novas `ghosts-cloud` (737 rolando sob uma base de Sc, câmera orbitando a 45°/s) e `ghosts-fog` (737 no nevoeiro da
  pista, órbita a 60°/s), com `--ghost-background` (o critério do fantasma aplicado à base da nuvem e ao nevoeiro, não só
  ao céu), não mostram rastro nem antes nem depois: a contagem da nuvem (78,6 → 80,5 de média) é o grão da própria nuvem
  (item 4), e o nevoeiro dá 0,5–1,9. O fantasma em bloco do relato não foi reproduzido nessas quatro variantes (aparece
  "quando o avião passa na frente de nevoeiro ou nuvem"); fica aberto com o vídeo do dono.

#### A2: cenas de estresse (GL agora contra Vulkan agora)

Doze cenas novas, cada uma nos dois *builds* (mesmo cenário): morros do Rio (externa a 500 e 900 ft, Pão de Açúcar),
horizonte do mar com morros à frente (18h), alvorada (05h40) e crepúsculo sobre o mar, cabine perto dos morros, dentro
de nuvem (externa e cabine), nevoeiro, chuva.

| Achado | GL | Vulkan | Destino |
|---|---|---|---|
| Cortina hachurada ao lado da silhueta dos morros, prédios arrastados | sim (1,45) | sim (1,96) | corrigido (confiança do TAA, acima) |
| Faixa na altura do horizonte cortando os morros que sobem acima dele (perfil vertical num morro: degrau de 106 → 84 no GL, 96 → 73 no Vulkan exatamente na linha do horizonte) | sim | sim | item 9 |
| Coluna de reflexo do sol no mar ao nascer | larga e texturizada | fraca e estreita | **regressão**, item 11 |
| Linhas finas e claras no mar aberto ao nascer, retas, em fronteiras de *tiles* de superfície (somem com `--layers off`; não são as saias da malha: sem as saias continuam) | fracas, interrompidas | contínuas | item 9/11 |
| Nevoeiro, chuva, dentro da nuvem, cabine | iguais | iguais | — |

#### A3: convenções da API

| Convenção ou passada | Evidência | Estado |
|---|---|---|
| Profundidade de recorte [0, 1] e matrizes | matrizes do XNA já em [0, 1]; o *runtime* passa `minDepth`/`maxDepth`; `TerrainFrustum` supõe z ∈ [0, 1]; imagens iguais ao GL no conjunto | ok |
| Profundidade logarítmica por pixel | todo passo opaco escreve `SV_Depth = LogDepth(w)` (Model aceso e pré-passe, terreno e chão `MakeGroundOutput`, pavimento, cidade); os *casters* escrevem z ortográfico; a cortina não era de profundidade (saias e pré-passe desligados não a mudam) | ok |
| Formato e precisão | D24S8 na cena: Δw/w ≈ ln2·log₂(1 + far)·2⁻²⁴ ≈ 7·10⁻⁷ | ok |
| *Depth bias*, *depth clamp*, comparação | nenhum *bias* de rasterização (os desvios estão nos shaders); `DepthClipEnable` padrão (sem *clamp*); `LessEqual` | ok |
| Inversão de Y, *viewport*, ordem dos vértices e *culling* | nada espelhado nem cortado no conjunto; HUD e silhuetas nos mesmos pixels do GL | ok |
| Meio texel e centro do pixel | o atlas das lâmpadas escreve e lê texel a texel exato; a cópia de profundidade do `HdrResampler` é exata | ok |
| `Load` contra `Sample` | **achado:** uma textura só lida por `Load` fica sem *binding* (o MonoGame liga texturas pelos *samplers*); o único outro `Load` (espelho molhado) usa a mesma textura também por `SampleLevel` | corrigido (regra no README dos shaders) |
| Estados de amostragem | `MipFilter = None` vira mip ponto/linear com toda a faixa de LOD (como o D3D11 do MonoGame); todas essas texturas da cena são sem mips; anisotropia e LOD bias passam direto; nenhum *sampler* de comparação | ok |
| sRGB e formatos | `Color` UNORM com codificação no shader; ColorChecker 1,16 ΔE00 nos dois | ok |
| Formatos dos alvos | HalfVector4 na cena, Single na profundidade; **R16F (`HalfSingle`) ficou lento**: ler um alvo R16F no resolve custou 0,2 ms a 1600×900 (RGBA8, 0,04 ms) | anotado |
| Mistura com MRT | `independentBlend` do *fork*; composição das nuvens em MRT validada pelos fantasmas e pela cintilação | ok |
| Interpolação, precisão | `nointerpolation` nos IDs; nenhum `centroid` (sem MSAA); nenhum `min16float` | ok |
| NaN/Inf | `Finite` nos históricos do TAA e das nuvens | item 8 em aberto |
| Testes antecipados | nenhum `[earlydepthstencil]`; rejeição pelo pré-passe de meia resolução (terreno, cidade, avião): sem ela a cortina não muda (2,07 → 1,96) | ok para o terreno; cabine no item 5/8 |
| Sincronização | `--check-glitches` (research 12, corridas entre quadros) | ok |

#### Luzes locais: *culling* por *tile* (item 2)

**Causa.** O sombreamento avaliava um orçamento global de 12 luzes locais por quadro, escolhidas por fluxo/(d² + 40²).
No A320 estacionado à noite em SBGR os holofotes do pátio, as luzes do aeroporto perto do avião e o rebatimento das
poças ocupavam o orçamento, e as 2 luzes do logotipo (com navegação, *strobes* e beacon) ficavam de fora; um *strobe*
que piscava tirava outra da lista. Medida na deriva (cena `local-lights`, caixa da deriva, últimos 50 quadros com a
exposição assentada): luminância linear 0,021 antes, 0,227 com todas as luzes (10,8×).

**Correção** (`Lighting/LocalLightGrid`, `Passes/LightCull.fx`, `Shading.hlsli` `AddLocalLights`):
- Tabela de até 40 luzes por quadro, ranqueadas por grupo (`LocalLightBudget.SelectTable`: 22 lâmpadas, 16
  holofotes, 2 rebatimentos): um mastro nunca tira uma lâmpada do avião (antes da separação, 3 lâmpadas do A320 caíam
  do ranking para holofotes que o limite descartava depois).
- *Culling* na GPU depois do pré-passe de meia resolução: um pixel por *tile* de 32 px faz a faixa de profundidade das
  superfícies do *tile* (com um texel de margem) e as 32 fatias logarítmicas ocupadas (2.5D, Harada 2012); uma luz
  entra na máscara quando a esfera do alcance (onde a iluminância pré-exposta cai abaixo do corte 10⁻⁴ do shader)
  cruza os 4 planos e uma fatia ocupada, o lado aceso do plano de sombra cruza a esfera da fatia e, para um farol, o cone
  também (Wronski 2017). Uma segunda máscara cobre o vidro (câmera até a superfície mais distante, 8 fatias). As duas
  máscaras de 48 bits vão num texel RGBA32F por *tile* (24 bits exatos por float).
- As máscaras ocupam um *slot* de textura em cada efeito aceso (o `Model` já usava os 16): as duas tabelas do céu
  (Rayleigh e Mie) viraram uma textura só (`SkyLut`, uma metade cada, `SKY_RESOURCES(t)`), imagem idêntica no conjunto.
- A tabela continua nas constantes dos efeitos acesos. A primeira versão a guardava numa textura (6 texels RGBA32F por
  luz): com índice uniforme no *tile*, a leitura por textura é uma por pixel nas unidades de textura, e custou mais que
  o sombreamento (cabine do A320 à noite 20,7 ms; com a tabela em constantes 18,2 ms). Regra no README dos shaders.
- Binning só por retângulo de tela (primeira tentativa, na CPU) não serve: à noite toda luz perto da câmera alcança
  todos os *tiles* (cena da deriva 11,7 → 16,7 ms). Com as fatias, 7–8 luzes por *tile* em média (32 na tabela).
- Superfícies de uma parte `interior` do pacote (a cabine de comando, as duas LODs) e vidro visto pelo verso recebem só
  as luzes com mapa de sombra: o casco projeta sombra, o vidro não, então é a luz que entra pelas janelas. Antes, os
  faróis de pouso (na raiz da asa, apontando para a frente) iluminavam o painel de trás para a frente através da
  antepara: o painel aparecia branco à noite. Agora a cabine fica escura, com as próprias luzes (`AuxMap`).

**Números** (GTX 1050 Ti, High, 1600×900, HEAD 520d10a → este *commit*; `tools/parity/compare.py`):

| Cena | Quadro GPU antes → depois | Por seção |
|---|---|---|
| `night` (737, SBGR 21:00) | 10,89 → 11,79 ms | terreno +0,28, pavimento +0,24, avião +0,10, *culling* 0,24 |
| `night-smaa` | 10,61 → 11,45 ms | idem |
| `aircraft-night-close` | 9,85 → 10,77 ms | pavimento +0,24, avião +0,27, terreno +0,15 |
| `lamps` | 12,77 → 13,50 ms | lâmpada pior 0,09 → 0,10 %, cintilação 46 → 46 ppm |
| `local-lights` (A320, deriva) | 11,90 → 12,69 ms | deriva 0,021 → 0,227, variação 1,0 % (antes 1,7 %), 0,14 % de quadro a quadro |
| cabine do A320, SBGR 22:00 | 15,80 → 15,49 ms | avião 3,20 → 2,51, vidro 1,04 → 0,69 |
| `bench-clear` (dia) | 10,69 → 10,82 ms | constantes maiores por *draw* (sem luzes de dia) |

A imagem com *culling* é igual à sem *culling* (todas as máscaras cheias): `aircraft-night-close` média 0,71 de 255,
no nível do ruído do conjunto (0,76), nenhuma borda de *tile*. As seções AO e prédios oscilam entre dois níveis de uma
execução a outra no mesmo binário (1,9/2,7 ms e 0,12/0,6 ms), com ou sem esta mudança.

#### Faróis de pouso na fuselagem e na carenagem (item 7)

**Causa.** No High os faróis do próprio avião (pouso, táxi, *turnoff*) não tinham mapa de sombra: só no Ultra
(`LampShadows`, decisão antiga de custo). Sem mapa um farol ilumina tudo no seu cone, através do avião: o transbordo do
farol de pouso do A320 (feixe de 11°, 1 % de *spill* de 30° até o corte de 60°), montado sob a raiz da asa, pintava uma
mancha de borda dura na fuselagem dianteira, através da carenagem. Isolado desligando cada farol: some sem os faróis de
pouso, fica sem os de táxi. Com mapa, a fuselagem fica atrás da carenagem e a mancha some. Segundo defeito no mesmo
caminho: o mapa de um farol cobria o feixe só até 0,5 % do pico (≈ 15° no de pouso), e fora do mapa a luz passa sem
sombra; agora cobre o cone inteiro até o corte (até 75°).

**Correção.** Faróis com mapa onde há *slot* (Medium e acima); resolução por preset (512² Medium, 768² High, 1024²
Ultra, `LightingSettings.LocalShadowSize`, o texel vai ao shader em `LocalShadowLights.w`); as partes `interior` (a
cabine de comando, milhares de peças) ficam fora dos *casters* dos mapas locais, que veem o casco de fora: 2 mapas de
1024² custavam 1,89 ms com a cabine, 0,91 ms sem ela, 0,64 ms a 768².

**Números** (A320 na pista, 22:00, faróis de pouso, táxi e *turnoff* acesos, 6 vistas, GTX 1050 Ti, High): luminância
linear da mancha (caixa na fuselagem dianteira, vista `landing-lights`) 0,667 → 0,035 (com os faróis de pouso
desligados, 0,037); mapas +0,64 ms, pavimento +0,2–0,3 ms (o PCF dos faróis), quadro 13,0–15,0 → 13,2–16,2 ms nas vistas
próximas. A sombra do trem do nariz aparece na pista. Fica de fora: o Low (sem *slots*), backlog 08 §16 item 7a.

#### Telas apagadas refletem nuvens (item 6)

**Causa.** O IBL é o ambiente de fora (céu, nuvens, chão), e as superfícies dentro da cabine o recebiam inteiro: as telas
apagadas (vidro escuro, rugosidade 0,12) refletiam as nuvens acima do avião, e o chão e o painel recebiam a irradiância do
céu inteiro através do teto.

**Correção** (`Graphics/Models/CabinVisibility`, Model.fx `CABIN_VISIBILITY`, `Shading.hlsli`): na carga, o avião é
desenhado do olho do piloto (`cockpitEye`) em seis vistas de 90° (128², a profundidade dos *casters*: o vidro não é
desenhado, as janelas ficam abertas), e a CPU guarda as direções que saem por uma janela: mapa octaédrico de 64² com três
desfoques (cones de 2°, 8°, 25°) nas linhas 1–64 do `AuxMap` (a textura das lâmpadas da cabine; o Model.fx não tem
*slot* livre) e o SH L2 convolvido com o cosseno. Partes `interior` (e vidro visto pelo verso): especular do ambiente ×
visibilidade ao longo do raio refletido, difusa × visibilidade ponderada pelo cosseno; o que o casco esconde vira a parede
da cabine iluminada pelo que entra (céu médio + sol na direção das janelas, radiosidade de uma parede, ρ 0,35). Na
mesma passada as luzes locais com mapa de sombra são puladas dentro da cabine quando a direção delas não passa por uma
janela, e os faróis do próprio avião só têm mapa de sombra fora da cabine (de dentro eles não iluminam nada); o PCF dos
mapas locais no pavimento usa 4 amostras.

**Números** (A320 sobre São Paulo, 08:00 e 10:30, High): reflexo no PFD apagado, desvio padrão da luminância linear
0,0109 → 0,0002 e 0,0027 → 0,0002 (média 0,049 → 0,0016: tela preta); faixa do FCU 0,079 → 0,010 e 0,080 → 0,037. Mapa:
12,6 % das direções do olho saem por janelas. Custo na vista da cabine: avião +0,26 ms, vidro +0,13 ms. Cabine à noite na
pista: 15,8 ms (HEAD) → 15,8–16,9 ms (a AO alterna entre 2,6 e 3,2 ms de uma execução a outra).

#### Pontos coloridos no carpete da cabine (item 8)

**Causa.** Quadrados rosa, verdes e azuis de 4×4 texels no piso da cabine do A320, ao lado do carpete: somem com
`textureCompression: "none"`, então vêm do codificador BC1 da carga (`BlockCompressor`). Num bloco (quase) de uma cor
só, o ajuste pelo eixo principal dá dois extremos iguais, e o 5:6:5 arredonda o cinza escuro com degraus de 8 níveis
em R e B e de 4 em G: um cinza 30 vira (33, 28, 33), roxo; ao lado, outro bloco vira verde. Não era NaN nem *firefly*.

**Correção.** Para cada bloco também a cor média a 2/3 entre dois extremos escolhidos por canal (tabelas de "cor única
ótima" do stb_dxt, Ryg 2008; com a troca dos extremos quando o 5:6:5 inverte a ordem), e fica a codificação de menor
erro. Teste `BlockCompressionKeepsDarkGreysGrey`: todo cinza 0–255 com ruído de ±1 volta a ±3 níveis e sem matiz.

**Números.** Piso ao lado do carpete (vista da cabine olhando para baixo, 10:30): pixels com canais afastados mais de 6
níveis 27,7 % → 10,2 % (sem compressão, 7,0 %: a cor do próprio painel e a luz azulada), maior afastamento 21 → 16.
Carga do A320 3,43 → 3,62 s.

#### Linha do horizonte do mar na frente dos morros (item 9)

**Causa.** A perspectiva aérea do terreno (`ApplyAtmosphereCurved`) e dos demais (`ApplyAtmosphere`) tirava a luz do
ar da tabela do céu na direção do ponto: o céu inteiro ao longo do raio, com a direção limitada a 0,02 rad abaixo da
horizontal; na linha do mergulho do horizonte a tabela troca de raios para o espaço para raios que terminam no chão ao
nível do mar, e um morro que sobe acima dessa linha recebia a névoa de outro modelo acima e abaixo dela (degrau de
106 → 84 níveis no GL, 96 → 73 no Vulkan, cena `rio-sea-horizon`). Nos dois *backends*.

**Correção.** A mesma marcha do céu (`AtmosphericScattering.AerialPerspectiveSplit`), guardada só até cada distância:
11 fatias de 250 m · 2^k (até 256 km), em pares Rayleigh/Mie como as tabelas, na mesma textura (`SkyLut` ganha as
fatias depois do par do céu: 768 × 64 texels, sem *slot* novo). O shader (`AerialInScatter`, Sky.hlsli) interpola na
distância entre as fatias. Um raio para um morro a 20 km atravessa o mesmo ar dos dois lados do mergulho: a luz do ar
não tem degrau (`AerialPerspectiveTests`: 0,98–1,02 dos dois lados a 5 e 20 km). A transmitância continua analítica (o
mesmo aerossol e a mesma escala de altura). O uniform `SkyLutSize` passou a vir das constantes da tabela, não da largura
da textura (com as fatias, a largura dividida por dois deu uma faixa vertical no céu na primeira tentativa).

**Números.** Visão só da névoa (`--lighting debug-haze`, cena `rio-sea-horizon`): os morros variam com a distância e não
mais com a linha do horizonte. Paridade (HEAD → este): `haze` 0,2 % → 0,2 %, `terrain-pass` diferença média 4,6 (mais
névoa nos morros ao fundo), demais cenas de dia ≤ 1,4; terreno +0,06 ms de dia (duas leituras a mais por pixel).

#### Sol nascente sobre o mar e refração pelo campo 4D (item 11)

**Refração.** O céu usava a fórmula de Sæmundsson (rotulada Bennett): nível do mar, ar padrão, elevações ≥ −2°, e a
Lua e as estrelas sem refração no desenho. Agora `AtmosphericRefraction` traça o raio na coluna do tempo na câmera
(`WeatherSnapshot.Atmosphere`: o campo 4D, ou o METAR com o gradiente padrão; US-1976 acima): refratividade do ar úmido
de Ciddor (1996) com dispersão (550 nm: 2,778·10⁻⁴ a 15 °C e 1013 hPa; o vapor refrata 14 % menos que o ar seco que
desloca), dR = −tan z dn/n integrado na altura com h − h_base = s² (sem a singularidade 1/√Δh do raio rasante),
Gauss–Legendre em três faixas; um raio enviado abaixo da horizontal desce ao perigeu e volta; perigeu abaixo do mar ou
dentro de um duto = abaixo do horizonte aparente. `RefractionTable` por altura da câmera (96 amostras densas no
horizonte, inversão verdadeira → aparente, achatamento do disco pelos limbos), refeita quando a coluna muda ou a altura
varia mais de 1 % (20 m no mínimo), < 2 ms. Fora da *thread* de render (`RefractionCache`): só a primeira tabela é
traçada no quadro que a pede; as seguintes (subida, coluna nova) vão ao *thread pool*, uma por vez, e o quadro usa a
anterior até a troca atômica da referência no início de um quadro seguinte (o mesmo esquema das tabelas do céu). Teste
`RefractionCacheTests`: subida de 0 a 12 km em 800 quadros com troca de coluna no meio, 1 traçado síncrono no total, e a
tabela final igual à traçada direto para a coluna nova. `sunrise-sea`, `dusk` e `night-colour` iguais (diferença média
0,28; 1,05; EV100 iguais).

| Referência (1010 hPa, 10 °C, nível do mar) | Tabela | Traçado |
|---|---|---|
| 45° | 58,1″ (16,27″·P/T) | 58,1″ |
| 5° | 9,88′ (Bennett/Pulkovo) | 9,85′ |
| 1° | 24,3′ | 24,1′ |
| horizonte | 34,5′ (Suplemento Explicativo) | 33,9′ |
| escala P/T a 45° (900 hPa, −10 °C) | 0,958 | 0,958 |
| achatamento do sol com o limbo inferior no horizonte | ≈ 0,8 | 0,84 |
| de 10 km: horizonte aparente | dip geométrico −3,21° | −3,01° (refração rasante 62,8′) |
| inversão sobre água fria (+5 K em 50 m) | Sampson et al. 2003: 25′–49′ medidos | 63,7′ |

**Uso.** O sol é posto na elevação aparente da tabela (a almanaque de nascer e pôr do sol continua com Sæmundsson); o
disco é uma elipse com o eixo vertical dividido pelo achatamento (`SunDiscAspect`, Sky.fx); a Lua é levantada pela
refração; as estrelas por vértice (32 amostras de R na elevação verdadeira, Celestial.fx).

**Disco branco.** Com a visibilidade da cena (38 km), o disco a 1,5° tem 5,6·10⁷ cd/m² (transmitância 0,076, 0,019,
0,0013 em R, G, B) contra o branco de 7,7·10³ cd/m² na exposição da cena (EV100 12,6): 7 000 vezes acima, satura nos três
canais e fica branco, como numa fotografia exposta para a paisagem. A 0,3° ainda são 4·10⁶ cd/m². O sol laranja das
fotos pede bem menos luz: o disco tocando um horizonte com névoa marinha (backlog 11a).

***Glitter*.** Cox–Munk com a variância de inclinação mínima da calmaria (0,003, vento 0 na cena): coluna estreita; com
`--wind 090/12` (6,2 m/s, inclinação rms 0,110) a coluna fica larga e texturizada pelas ondas. A regressão GL → Vulkan do
A2 era a mesma calmaria nas duas (o GL antigo usava outro modelo de água).

**Cena `sunrise-sea`** (737 ao largo do Rio, 05:35, sem nuvens): diferença média 3,5 contra o HEAD (sol achatado, mais
névoa laranja das fatias aéreas no mar), EV100 12,69 → 12,64; terreno +0,11 ms.

#### Bordas das nuvens em degraus e grão (item 4)

**Medidas** (`tools/parity/cloudedges.py`, na caixa de nuvem de cada cena; cenas novas na paridade: `cumulus-still`, os
cúmulos do SBGR com o avião parado e despejo de quadros, e os gêmeos `broken-cruise-smaa` e `scattered-approach-smaa`,
as mesmas nuvens sem o TAA, porque elas são compostas antes do anti-serrilhado):
- **degraus** (`stairs`): quanto as bordas grudam nos eixos dos pixels, cos 4θ do gradiente local menos o do curso da
  borda (tensor de estrutura em σ = 3 px), ponderado pelo gradiente. Uma escada transforma a borda inclinada em degraus e
  espelhos alinhados aos eixos, qualquer que seja o período. Sintético: borda amostrada por ponto em ¼ e ampliada
  bilinear 0,22, filtrada por área 0,02. O valor depende da cena (o rumo das bordas): compara-se a mesma cena entre builds,
  ou com a referência. Antes tentei a amplitude dos degraus e uma regressão travada na grade de 2 e 4 px: o detalhe do
  contorno da nuvem afogava as duas (a referência em resolução cheia "tinha mais degraus" que o jogo);
- **largura** da borda (10–90 %, px), guarda contra esconder os degraus com borrão;
- **grão**: RMS do passa-alta (imagem menos gaussiana σ = 1,5 px) nos pixels planos da nuvem; **temporal**: RMS da
  diferença entre quadros consecutivos nos pixels planos da câmera parada;
- **erro de borda / erro plano** contra uma **referência supersampled** das mesmas cenas: `--cloud-reference 225` (a
  marcha em todo pixel e a cada quadro, com o nível de detalhe do ruído escolhido para as 225 linhas da marcha do jogo, para
  desenhar as mesmas nuvens; sem histórico, que atrasaria no movimento; `225:history` para a câmera parada) a 3200×1800
  com SMAA, reduzida 2×2. Sem fixar o nível de detalhe a referência desenha outra nuvem (a erosão some com a pegada de ¼
  e os buracos do deck enchem: é a pré-filtragem de propósito, fora deste item). A mesma build varia ±0,2 no erro de
  borda do cruzeiro entre execuções: médias de duas ou três.

**Causas encontradas** (cada uma medida isolada contra a referência):
1. **O TAA do quadro.** As nuvens chegam ao TAA já reconstruídas no tempo, mas o TAA dava a elas o peso de repouso
   (0,04, memória de 25 quadros) e as reprojetava pela profundidade média ponderada pela transmitância, um palpite: a
   deriva de frações de pixel por quadro virou atraso. No cruzeiro o erro de borda com TAA era 15,0 contra 8,5 com SMAA,
   o deck borrado e deslocado. Correção (`PostTemporal.fx`): pixels de nuvem que se movem ≥ 0,05 px/quadro levam ao menos
   0,4 do quadro atual (`CloudCurrentWeight`), sumindo entre 1 e 3 px/quadro (mais rápido, a reconstrução é nova e
   ruidosa, e o peso do próprio TAA já cresce; mantido ali, o `ghosts-fog` subiu para 1,6 / 21). Peso 0,5 alargava as
   bordas da aproximação 0,1 px; 0,3 deixava o cruzeiro em 9,9; 1,0 cintilava (84 ppm). Ler as nuvens na posição do
   jitter (para o TAA poder confiar nelas inteiras) zerou a cintilação mas subiu o `ghosts-cloud` (77–81): descartado.
2. **A decisão "nuvem ou fundo" do movimento e da profundidade do TAA era de meia resolução.** O texel da reconstrução
   decidia (nuvem esconde mais da metade) e a fronteira era uma escada de 2 px que o TAA, reprojetando um lado com o
   movimento da nuvem e o outro com o do fundo, imprimia em toda borda em movimento. Agora o movimento das nuvens é
   misturado ao do fundo pela opacidade de resolução cheia da própria composição (de 0,2 a 0,8), e a fusão de
   profundidade usa a mesma opacidade. Com o limiar em 0,5 de resolução cheia ficavam degraus de 1 px; em 0,05 o chão
   visto pelos buracos do deck levava o movimento da nuvem e borrava.
3. **O histórico da reconstrução lido bilinear.** Reprojetado a cada quadro por frações de texel, borrava um pouco mais a
   cada quadro: bordas moles em degraus da grade de ½. Agora Catmull-Rom (5 leituras), limitado aos quatro texels em
   volta e só onde a cobertura ou o sombreado mudam entre eles (dentro da nuvem e no céu limpo continua bilinear: ali o
   cúbico só afiava o ruído, grão 0,66 → 0,70 na aproximação). Mitchell-Netravali no lugar dele manteve o grão, mas deixou
   os degraus e o borrão (degraus −0,061).
4. **Buracos do deck reprojetados como horizonte.** Um raio pelo buraco não tinha nuvem para pesar a profundidade e ia ao
   limite da marcha: o histórico do buraco andava como céu infinito e enchia de nuvem. Cada camada agora soma a sua
   distância de cruzamento com peso 10⁻³ (`AnchorWeight`).
5. **Pontos azuis na silhueta do avião** (vistos no `ghosts-cloud`): a amostra da marcha ao lado da silhueta era casada
   pela profundidade do centro do texel (céu), mas o raio, deslocado pelo jitter, parava no avião e trazia ar limpo.
   Agora o casamento lê a profundidade onde o raio foi (`MarchJitter`). E os pixels de silhueta sem texel casado no 2×2
   pegam os texels casados do bloco 4×4 em volta (`EdgeFill`) em vez da marcha de 8 passos sem histórico.
6. **Caixa de recorte só à direita e abaixo.** As estatísticas vinham do 2×2 que começa no texel do pixel; agora do 3×3
   em volta do mais próximo, com o intervalo dos texels casados: com o 2×2 o `ghosts-cloud` dava 75 contra 67 e o
   temporal 3,0 contra 2,8.
- Descartados (medidos): Catmull-Rom também no *upsample* da composição (o `ghosts-cloud` foi a 92–152, porque a métrica
  conta bordas nítidas da base como fantasma); o pixel central sem o filtro gaussiano do TAA para as nuvens (fantasmas 84).

**Resultado** (GTX 1050 Ti, High, 1600×900; base = `main` 9c05232, duas execuções de cada lado):

| Cena | Métrica | Base | Agora | Referência |
|---|---|---|---|---|
| broken-cruise | degraus | −0,014 | −0,024 / −0,023 | −0,034 |
| | largura (px) | 6,27 | 6,29 / 6,28 | 5,71 |
| | grão | 0,56 | 0,49 | 0,52 |
| | erro de borda / plano | 14,95 / 3,42 | 9,34 / 2,19, 9,22 / 2,38 | — |
| broken-cruise-smaa | erro de borda | 8,50 | 7,51 / 7,34 | — |
| scattered-approach | degraus | −0,100 / −0,096 | −0,120 / −0,119 | −0,266 |
| | largura (px) | 4,79 / 4,82 | 4,78 / 4,77 | 3,94 |
| | grão | 0,664 / 0,663 | 0,674 / 0,673 | (referência sem histórico: ruidosa) |
| | erro de borda / plano | 7,48 / 2,77, 7,28 / 2,73 | 6,97 / 2,70, 6,84 / 2,69 | — |
| cumulus-still | degraus | −0,095 | −0,093 | −0,143 |
| | largura (px) | 5,20 | 5,20 | 3,97 |
| | grão / temporal | 0,72 / 0,77 | 0,68 / 0,77 | 0,73 |
| | erro de borda | 5,28 | 5,14 / 5,13 | — |
| rain, overcast, bench-fog | grão | 0,54, 0,52, 0,48 | 0,51, 0,49, 0,48 | — |
| ghosts-cloud | fantasmas (média) / grão / temporal | 75,5, 74,9 / 0,64 / 2,91 | 68,9, 68,2 / 0,60 / 2,77 | — |

- Degraus: melhores no cruzeiro e na aproximação (rumo à referência); na câmera parada −0,095 → −0,093, 0,002 numa escala
  em que a referência está a 0,05. O DesktopGL (outras nuvens) dá −0,005 no cruzeiro e −0,076 na aproximação.
- Grão: melhor em todas as cenas menos a aproximação, +0,01 (1,5 %, as duas execuções), onde o erro plano contra a
  referência caiu (2,75 → 2,70). Largura igual.
- Checagens da paridade (contra a base): cintilação 46 → 44 ppm; `lamps` 0,04 %, 48 → 44 ppm; fantasmas 0 / 0;
  `ghosts-fog` 0,5 / 5 → 0,4 / 6 (base em cinco execuções: 0,5–1,3 / 5–10); night-colour 2870 → 2869 K; `terrain-pass`
  hachura 0,94 / 0,80 → 0,98–1,00 / 0,82–0,85 (≤ 1,0; a mesma build já mediu 0,91–0,98 entre execuções); EV iguais (o overcast alterna 13,35 / 13,50 entre execuções da mesma build).
- GPU: seção Clouds +0,17 a +0,23 ms nas cenas com nuvem (reconstrução +0,08 a +0,12: o 3×3 e o cúbico; composição
  +0,07 a +0,10: o movimento misturado e a profundidade do TAA por pixel; fusão de profundidade +0,05 no nevoeiro); quadro
  +0,13 a +0,20 ms (broken-cruise 10,42 → 10,60, scattered-approach 13,33 → 13,46, rain 12,62 → 12,82), dentro dos
  16,7 ms. Sem nuvem, igual.
- Fotos de referência: as do §"Fotos de referência das nuvens" não têm bordas em degrau nem grão; a medida de
  aparência delas (contraste e cor) não muda com este item. A referência supersampled é a medida para degraus e grão.
- Em aberto (backlog 08 §16, 4a e 4b): a pré-filtragem pela pegada de ¼ enche os buracos pequenos do deck (a nuvem
  desenhada não é a da resolução cheia); a métrica de fantasmas conta nitidez de borda como fantasma.

### R2.0: o fork do MonoGame em `monogame/` (2026-10-15)

Primeira fase da frente de ray tracing ([spec R2](14-specs/R2-ray-tracing.md) §3 e §5): o fork passa a ter as duas
metades do MonoGame, com o fonte versionado no repositório (sem submódulo nem NuGet do framework; binários nunca).

- **Movido:** `native/mgruntime` → `monogame/runtime` (build, patch, CI e repro iguais, só os caminhos); as notas para o
  dono → `monogame/upstream`; a licença → `monogame/LICENSE-MonoGame.txt`. As menções a `native/mgruntime` nas seções
  acima são o histórico e valem para os novos caminhos.
- **Framework em C# a partir do fonte** (`monogame/framework`, issue 001): os 479 arquivos que o
  `MonoGame.Framework.Native.csproj` da tag v3.8.6 (`c610a529`) compila, StbImageSharp e StbImageWriteSharp nos commits
  da tag. Compilado sem mudança, o assembly tem o tamanho exato do pacote (762 880 bytes). O Engine, o Game e os testes
  referenciam o projeto; o Game não usa mais os pacotes `MonoGame.Runtime.*` e copia o runtime do fork ao lado do
  executável. Os 27 avisos do código do MonoGame foram corrigidos na causa (o framework compila com avisos como erro).
- **API pública em vez de reflexão** (issues 002–004): o runtime informa a versão da interface
  (`MGG_WingSim_RuntimeVersion`, hoje 2) e o framework recusa uma biblioteca de outra versão antes de tudo (a do
  checkout principal, versão 0, foi recusada com a mensagem); a captura assíncrona
  (`GraphicsDevice.BeginFrameCapture`/`TryPopFrame`) e os *timestamps* (`GpuTimestampPool`) são do framework, e
  `AsyncFrameCapture`/`GpuTimestamps` do Engine foram apagados. `bench-clear`: GPU 10,896 contra 10,86 ms;
  `setup-zoom-737` sem *glitch* em 600 quadros.
- **Processador de efeitos do fonte** (`monogame/pipeline`, issue 007): o compilador de efeitos Vulkan da tag e o
  `EffectProcessor` como `SpirvEffectProcessor`, que o `Content.mgcb` carrega. Os 28 efeitos do jogo, 142 shaders,
  saem idênticos ao processador oficial (SPIR-V, cabeçalho de *bindings*, samplers, cbuffers, atributos, parâmetros,
  técnicas; `tools/parity/mgfx_compare.py`); só a versão do MGFX muda (11 → 12). Os `.xnb` dos shaders caíram de
  5 247 750 para 2 628 787 bytes: o upstream gravava a capacidade livre do `MemoryStream` (`GetBuffer`) como zeros.
- **Compute e imagens de armazenamento** (issue 005): `Dispatch`/`DispatchIndirect` no command buffer do quadro entre
  uma barreira de tudo o que o quadro escreveu e outra para tudo o que lê depois, com os *layouts* das imagens
  (`GENERAL` durante o *dispatch*); `RWTexture2D` em u0–u7; `Texture2D` com `TextureShaderAccess.ReadWrite`.
- **Buffers estruturados** (issue 006): `StructuredBuffer` (leitura em t, RW em u, argumentos de `DispatchIndirect`).
  O envio por outra *thread* fazia o `Present` esperar 37 ms (o `vmaCreateBuffer` de 64 MB criava um bloco novo,
  35–40 ms de `vkAllocateMemory`, sob a trava da lista de blocos que a *thread* de render usa para os seus *staging*):
  agora a *thread* que envia faz tudo com uma alocação dedicada, num *pool* de comandos próprio, e espera a cópia.
- **SM 6.5** (issue 008): `vs/ps/cs_6_5` com `-fspv-target-env=vulkan1.2` (SPIR-V 1.5); o `RayQuery` fica registrado
  no shader e o framework o recusa ao carregar até a R2.4. O DXC 1.9 aceita `RayQuery` em `cs_6_0` gerando SPIR-V 1.0:
  o compilador recusa.
- **Aceite no jogo** (`--check-compute`, GTX 1050 Ti, 1600×900 High, SBGL com o 737, vsync):
  - depois da cena opaca, uma cópia da profundidade linear por *raster*, um *dispatch* que a lê junto com um
    `StructuredBuffer<uint>` de 64 MB e escreve uma `RWTexture2D` RGBA32F, e um *draw* que amostra a imagem:
    1 166 400 pixels idênticos bit a bit, três vezes (padrões enviados pela *thread* de render, por outra *thread*
    e de novo pela de render); o buffer inteiro lido de volta confere;
  - 16 envios seguidos de 64 MB por outra *thread* (33 ms em média cada): intervalo dos 32 quadros mediana 16,3 ms,
    máx. 31,1 ms (antes: 16,9 / 25,0 ms); GPU por quadro 11,47 contra 11,42 ms; nenhum quadro acima do limite de
    travada (2 × a mediana e o maior de antes);
  - o mesmo envio pela *thread* de render: 40,9 ms nela e um quadro de 60,9 ms;
  - o `ComputeProbe` custa 2,08 ms de GPU (três passes em resolução cheia), só nesse modo.
- **Verificação por extensão** (`monogame/runtime/repro/ComputeRepro`): imagem e amostragem, mip 1, buffers RW,
  `DispatchIndirect` com argumentos escritos na GPU, ordem de envios e *dispatches* no quadro, envio por outra
  *thread*, constantes de 300 *dispatches* em quadros em voo, recusa do `RayQuery`: tudo passa. Com
  `VK_LAYER_KHRONOS_validation` e validação de sincronização (confirmada ativa pela mensagem de estado da camada):
  nenhuma mensagem, no repro e no `--check-compute`. `StateCacheRepro`: 2000 quadros, 0 falhas.
- **Paridade** (34 cenas, a base sendo o `HEAD` antes das extensões compilado à parte): todas as imagens dentro do
  ruído de cada cena. As maiores diferenças contra a base (`terrain-pass` 1,34, `scattered-approach` 1,23,
  `broken-cruise` 1,08 níveis de média) são as da candidata contra ela mesma numa segunda execução (1,61, 1,23, 1,08);
  o `overcast` mudou de EV 13,35 para 13,50, a alternância conhecida entre execuções da mesma *build*. Métricas iguais: cintilação 46 → 44 ppm, `lamps` 0,04 %, fantasmas 0 / 0,
  `ghosts-cloud` 68,9 → 67,7, `ghosts-fog` 0,6 → 0,5, névoa 0,2 %, 2869 K, ColorChecker ΔE00 1,16 / 2,54,
  `terrain-pass` hachura 0,99 / 0,84. GPU por quadro igual a ±0,1 ms nas cenas do *benchmark* (`bench-clear`
  10,86 → 10,83, `bench-fog` 13,49 → 13,46), menor em `local-lights` (−0,59) e `rain` (−0,27). Duas cenas de *dump*
  de quadros variam com o *clock* da GPU: `cumulus-still` 48,6 ms na primeira execução e 12,75 na repetição (base
  12,74); `lamps` 14,1–48,3 ms nas quatro execuções da candidata e 14,3–31,8 ms nas três da base (mesmo *clock*:
  14,07 contra 14,30). `--check-glitches`: `setup-zoom-737` (600 quadros) e `flight-cockpit-a320` (300) sem *glitch*.
- **Integração no `main`** (merge da R2.0, build do runtime refeito em `monogame/runtime/bin`): Debug e Release sem
  avisos, 1498/1498 testes. `--check-compute` passou: os três padrões bit a bit e os buffers lidos de volta sem erro;
  16 envios pela outra *thread* de 36,0 ms em média, intervalo dos 31 quadros mediana 18,5, máx. 25,8 ms contra o
  limite de 34,6 (antes: mediana 17,3, máx. 21,2); o envio pela *thread* de render levou 3,1 ms nela (um quadro de
  30,0 ms), contra 40,9 ms na execução do agente: o custo depende de o VMA já ter um bloco livre para o *staging*.
  Paridade das 34 cenas contra a mesma base: as mesmas diferenças dentro do ruído e as mesmas métricas (cintilação
  46 → 46 ppm, `ghosts-cloud` 68,9 → 68,8, 2870 K, ΔE00 1,16 / 2,54, *benchmark* ±0,04 ms). A `lamps` deu 43,7 e
  49,2 ms de GPU contra 31,8 da base, com todas as seções crescendo juntas: o log térmico mostra a GPU a 708 MHz e 30 %
  de uso durante a cena (1746 MHz nas outras), e a mesma cena com o código anterior deu 14,3 ms mais cedo na sessão.
- **Em aberto** (backlog 08 §17): CI do Windows escrito e não executado; fila de transferência para as cópias;
  escrita RW fora do compute; macOS; tempo de GPU das cenas de *dump* dependente do *clock*.
