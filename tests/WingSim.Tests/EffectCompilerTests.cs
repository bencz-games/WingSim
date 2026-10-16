using System.Text.Json;
using MonoGame.Effect;
using Xunit;

namespace WingSim.Tests;

/// <summary>
/// The effect compiler of WingSim's MonoGame fork (monogame/pipeline; research 14 R2 §3, phase R2.0;
/// monogame/issues/005–008): compute passes, the storage resources of SM 6 and the SM 6.5 profiles, compiled by the
/// dotnet-mgcb tool's DXC exactly as MGCB compiles the game's effects. Each test compiles a small effect (or the game's
/// <c>Passes/ComputeCheck.fx</c>) and checks the records the framework reads at load time: the stage, the storage
/// resources with their registers, strides and formats, the thread group size and the device requirements. The mistakes
/// the runtime could not bind correctly are compile errors.
/// </summary>
public sealed class EffectCompilerTests : IDisposable
{
    private readonly string _work = Path.Combine(Path.GetTempPath(), "wingsim-effect-tests-" + Guid.NewGuid().ToString("N"));

    public EffectCompilerTests() => Directory.CreateDirectory(_work);

    public void Dispose() => Directory.Delete(_work, recursive: true);

    private sealed class Output : IEffectCompilerOutput
    {
        public List<string> Messages { get; } = [];

        public void WriteWarning(string file, int line, int column, string message) => Messages.Add($"warning {file}({line},{column}): {message}");

        public void WriteError(string file, int line, int column, string message) => Messages.Add($"error {file}({line},{column}): {message}");
    }

    private EffectObject Compile(string source, out string messages, string? path = null)
    {
        if (path is null)
        {
            path = Path.Combine(_work, "Test.fx");
            File.WriteAllText(path, source);
        }
        var options = EffectCompiler.VulkanOptions(path, Path.Combine(_work, "Test.mgfx"), debug: false, defines: null);
        var parsed = EffectCompiler.Parse(options, new Output());
        return EffectObject.CompileEffect(parsed, out messages);
    }

    private static ShaderData PassShader(EffectObject effect, string technique, EffectObject.STATE_CLASS stage)
    {
        var pass = effect.Techniques.Single(t => t.name == technique).pass_handles[0];
        int index = EffectObject.GetShaderIndex(stage, pass.states);
        Assert.True(index >= 0, $"{technique} has no {stage} shader");
        return effect.Shaders[index];
    }

    // OpCapability (opcode 17, two words) RayQueryKHR (4472), as DXC writes it for SPV_KHR_ray_query.
    private static bool HasCapability(byte[] spirv, uint capability)
    {
        for (int i = 20; i + 8 <= spirv.Length; i += 4)
        {
            if (BitConverter.ToUInt32(spirv, i) == ((2u << 16) | 17u) && BitConverter.ToUInt32(spirv, i + 4) == capability)
                return true;
        }
        return false;
    }

    /// <summary>
    /// The game's check effect: a compute pass (8 × 8 groups) with a StructuredBuffer&lt;uint&gt; on t1 and an RGBA32F
    /// RWTexture2D on u0, beside two graphics passes without storage; written as MGFX 12.
    /// </summary>
    [Fact]
    public void ComputeCheckEffectHasAComputePassWithItsStorage()
    {
        string path = Path.Combine(ShaderSources.Passes(), "ComputeCheck.fx");
        var effect = Compile("", out string messages, path);
        Assert.True(string.IsNullOrWhiteSpace(messages), messages);

        var probe = PassShader(effect, "Probe", EffectObject.STATE_CLASS.COMPUTESHADER);
        Assert.Equal(MgfxShaderStage.Compute, probe.Stage);
        Assert.Equal((8, 8, 1), (probe.ThreadGroupX, probe.ThreadGroupY, probe.ThreadGroupZ));
        Assert.Equal(MgfxShaderRequirements.None, probe.Requirements);
        var pattern = Assert.Single(probe._storage, s => s.name == "Pattern");
        Assert.Equal((MgfxStorageKind.StructuredBuffer, 1, 4), (pattern.kind, pattern.slot, pattern.stride));
        var output = Assert.Single(probe._storage, s => s.name == "Output");
        Assert.Equal((MgfxStorageKind.RWTexture2D, 0, (int)Microsoft.Xna.Framework.Graphics.SurfaceFormat.Vector4), (output.kind, output.slot, output.format));
        Assert.Contains(probe._samplers, s => s.parameterName == "LinearDepth" && s.textureSlot == 0);
        Assert.Equal(-1, EffectObject.GetShaderIndex(EffectObject.STATE_CLASS.VERTEXSHADER, effect.Techniques.Single(t => t.name == "Probe").pass_handles[0].states));

        foreach (var technique in new[] { "CopyDepth", "Sample" })
        {
            var pixel = PassShader(effect, technique, EffectObject.STATE_CLASS.PIXELSHADER);
            Assert.Equal(MgfxShaderStage.Pixel, pixel.Stage);
            Assert.Empty(pixel._storage);
            Assert.Equal((0, 0, 0), (pixel.ThreadGroupX, pixel.ThreadGroupY, pixel.ThreadGroupZ));
        }

        var options = EffectCompiler.VulkanOptions(path, Path.Combine(_work, "ComputeCheck.mgfx"), debug: false, defines: null);
        byte[] mgfx = EffectCompiler.Compile(EffectCompiler.Parse(options, new Output()), options, out _);
        Assert.Equal("MGFX"u8.ToArray(), mgfx[..4]);
        Assert.Equal(12, mgfx[4]);
        Assert.Equal(EffectCompiler.MgfxVersion, mgfx[4]);
    }

    /// <summary>A structured buffer of a 16-byte struct and a raw RW buffer: strides and registers as declared.</summary>
    [Fact]
    public void StructuredAndRawBuffersKeepTheirStridesAndRegisters()
    {
        var effect = Compile("""
            struct Node { float3 Min; uint Child; };
            StructuredBuffer<Node> Nodes : register(t3);
            ByteAddressBuffer Raw : register(t4);
            RWByteAddressBuffer Out : register(u2);
            RWStructuredBuffer<float2> Pairs : register(u5);
            [numthreads(64, 1, 1)]
            void CS(uint3 id : SV_DispatchThreadID)
            {
                Node n = Nodes[id.x];
                Out.Store(id.x * 4, n.Child + Raw.Load(id.x * 4));
                Pairs[id.x] = n.Min.xy;
            }
            technique T { pass P { ComputeShader = compile cs_6_0 CS(); } }
            """, out string messages);
        Assert.True(string.IsNullOrWhiteSpace(messages), messages);
        var cs = PassShader(effect, "T", EffectObject.STATE_CLASS.COMPUTESHADER);
        Assert.Equal((64, 1, 1), (cs.ThreadGroupX, cs.ThreadGroupY, cs.ThreadGroupZ));
        var storage = cs._storage.ToDictionary(s => s.name);
        Assert.Equal((MgfxStorageKind.StructuredBuffer, 3, 16), (storage["Nodes"].kind, storage["Nodes"].slot, storage["Nodes"].stride));
        Assert.Equal((MgfxStorageKind.ByteAddressBuffer, 4, 4), (storage["Raw"].kind, storage["Raw"].slot, storage["Raw"].stride));
        Assert.Equal((MgfxStorageKind.RWByteAddressBuffer, 2, 4), (storage["Out"].kind, storage["Out"].slot, storage["Out"].stride));
        Assert.Equal((MgfxStorageKind.RWStructuredBuffer, 5, 8), (storage["Pairs"].kind, storage["Pairs"].slot, storage["Pairs"].stride));
    }

    /// <summary>
    /// SM 6.5: a ray query against an acceleration structure compiles for Vulkan 1.2 with SPV_KHR_ray_query, and the
    /// shader records that it needs ray queries (the framework refuses it before phase R2.4); in cs_6_0 the compiler refuses it (DXC alone would emit SPIR-V 1.0 with the capability).
    /// </summary>
    [Fact]
    public void RayQueryNeedsShaderModel65AndIsRecorded()
    {
        const string body = """
            RaytracingAccelerationStructure Scene : register(t0);
            [[vk::image_format("r32f")]] RWTexture2D<float> Hit : register(u0);
            [numthreads(8, 8, 1)]
            void CS(uint3 id : SV_DispatchThreadID)
            {
                RayDesc ray;
                ray.Origin = float3(id.xy, 0.0);
                ray.Direction = float3(0.0, 0.0, 1.0);
                ray.TMin = 0.0;
                ray.TMax = 1000.0;
                RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
                q.TraceRayInline(Scene, RAY_FLAG_NONE, 0xFF, ray);
                q.Proceed();
                Hit[id.xy] = q.CommittedStatus() == COMMITTED_TRIANGLE_HIT ? q.CommittedRayT() : -1.0;
            }
            """;
        var effect = Compile(body + "\ntechnique T { pass P { ComputeShader = compile cs_6_5 CS(); } }", out string messages);
        Assert.True(string.IsNullOrWhiteSpace(messages), messages);
        var cs = PassShader(effect, "T", EffectObject.STATE_CLASS.COMPUTESHADER);
        Assert.Equal(MgfxShaderRequirements.RayQuery, cs.Requirements);
        var scene = Assert.Single(cs._storage, s => s.name == "Scene");
        Assert.Equal((MgfxStorageKind.AccelerationStructure, 0), (scene.kind, scene.slot));
        Assert.True(HasCapability(cs.Bytecode, 4472), "no OpCapability RayQueryKHR in the SPIR-V");
        // SPIR-V 1.5 (the Vulkan 1.2 environment): version word 0x00010500.
        Assert.Equal(0x00010500u, BitConverter.ToUInt32(cs.Bytecode, 4));

        string errors = "";
        Assert.Throws<ShaderCompilerException>(() => Compile(body + "\ntechnique T { pass P { ComputeShader = compile cs_6_0 CS(); } }", out errors));
        Assert.Contains("need a shader model 6.5 profile", errors, StringComparison.Ordinal);
    }

    /// <summary>A vs_6_0/ps_6_0 shader compiles with upstream MonoGame's DXC arguments (plus the u-register shift).</summary>
    [Fact]
    public void GraphicsShadersKeepUpstreamArguments()
    {
        Assert.Equal("-nologo -spirv -fvk-use-dx-layout -fvk-invert-y -fvk-use-dx-position-w -fvk-t-shift 32 all -fvk-s-shift 32 all -fvk-u-shift 64 all -T vs_6_0 -E main ",
            VulkanShaderProfile.DxcArguments(MgfxShaderStage.Vertex, "vs_6_0"));
        Assert.Equal("-nologo -spirv -fvk-use-dx-layout -auto-binding-space 1 -fvk-t-shift 32 all -fvk-s-shift 32 all -fvk-u-shift 64 all -T ps_6_0 -E main ",
            VulkanShaderProfile.DxcArguments(MgfxShaderStage.Pixel, "ps_6_0"));
        Assert.Equal("-nologo -spirv -fvk-use-dx-layout -fvk-t-shift 32 all -fvk-s-shift 32 all -fvk-u-shift 64 all -fspv-target-env=vulkan1.2 -T cs_6_5 -E main ",
            VulkanShaderProfile.DxcArguments(MgfxShaderStage.Compute, "cs_6_5"));
    }

    /// <summary>What the runtime cannot bind is a compile error, with a message that says why.</summary>
    [Theory]
    [InlineData("rw-in-pixel", "allowed in compute shaders only", """
        [[vk::image_format("rgba32f")]] RWTexture2D<float4> Out : register(u0);
        float4 VS(float4 p : POSITION0) : SV_Position { return p; }
        float4 PS(float4 p : SV_Position) : SV_Target0 { Out[uint2(p.xy)] = 1.0; return 0.0; }
        technique T { pass P { VertexShader = compile vs_6_0 VS(); PixelShader = compile ps_6_0 PS(); } }
        """)]
    [InlineData("unsupported-format", "storage format 'R32ui'", """
        RWTexture2D<uint> Out : register(u0);
        [numthreads(8, 8, 1)] void CS(uint3 id : SV_DispatchThreadID) { Out[id.xy] = 1u; }
        technique T { pass P { ComputeShader = compile cs_6_0 CS(); } }
        """)]
    [InlineData("uav-counter", "UAV counters", """
        RWStructuredBuffer<uint> Items : register(u0);
        [numthreads(64, 1, 1)] void CS(uint3 id : SV_DispatchThreadID) { Items[Items.IncrementCounter()] = id.x; }
        technique T { pass P { ComputeShader = compile cs_6_0 CS(); } }
        """)]
    [InlineData("texture3d", "not supported", """
        [[vk::image_format("r32f")]] RWTexture3D<float> Volume : register(u0);
        [numthreads(4, 4, 4)] void CS(uint3 id : SV_DispatchThreadID) { Volume[id] = 1.0; }
        technique T { pass P { ComputeShader = compile cs_6_0 CS(); } }
        """)]
    [InlineData("uav-register", "u0-u7", """
        RWByteAddressBuffer Out : register(u9);
        [numthreads(64, 1, 1)] void CS(uint3 id : SV_DispatchThreadID) { Out.Store(id.x * 4, id.x); }
        technique T { pass P { ComputeShader = compile cs_6_0 CS(); } }
        """)]
    public void UnsupportedStorageIsACompileError(string name, string expected, string source)
    {
        string errors = "";
        Assert.Throws<ShaderCompilerException>(() => Compile(source, out errors));
        Assert.True(errors.Contains(expected, StringComparison.Ordinal), $"{name}: '{expected}' not in:\n{errors}");
    }

    /// <summary>A compute shader cannot share a pass with a vertex or pixel shader.</summary>
    [Fact]
    public void ComputePassesHoldOnlyTheComputeShader()
    {
        var ex = Assert.ThrowsAny<Exception>(() => Compile("""
            float4 VS(float4 p : POSITION0) : SV_Position { return p; }
            [numthreads(8, 8, 1)] void CS(uint3 id : SV_DispatchThreadID) { }
            technique T { pass P { VertexShader = compile vs_6_0 VS(); ComputeShader = compile cs_6_0 CS(); } }
            """, out _));
        Assert.Contains("mixes a compute shader", ex.Message, StringComparison.Ordinal);
    }

    /// <summary>
    /// The compiler runs the DXC of the dotnet-mgcb tool at the version of the repository's tool manifest, and builds the
    /// processor against the same tool's assemblies (monogame/pipeline/Directory.Build.props).
    /// </summary>
    [Fact]
    public void MgcbToolVersionMatchesTheManifest()
    {
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(ShaderSources.Root(), ".config", "dotnet-tools.json")));
        string version = manifest.RootElement.GetProperty("tools").GetProperty("dotnet-mgcb").GetProperty("version").GetString()!;
        Assert.Equal(Dxc.MgcbToolVersion, version);
        string props = File.ReadAllText(Path.Combine(ShaderSources.Root(), "monogame", "pipeline", "Directory.Build.props"));
        Assert.Contains($"<WingSimMgcbVersion>{version}</WingSimMgcbVersion>", props, StringComparison.Ordinal);
    }
}
