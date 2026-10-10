using Microsoft.Xna.Framework.Graphics;

namespace WingSim.Engine.Graphics.Terrain;

/// <summary>
/// Device state shared by the ground effects (Ground.fx, Pavement.fx): their material samplers declare no
/// sampler_state (MonoGame would apply it over the device state), so the renderers set anisotropic wrap
/// sampling on every slot before drawing and restore the default afterwards. Anisotropy is what keeps a
/// runway seen at a grazing angle sharp instead of a grey smear.
/// </summary>
internal static class GroundTextures
{
    private const int Slots = 16;

    private static readonly SamplerState Anisotropic = new()
    {
        Name = "GroundAnisotropic",
        Filter = TextureFilter.Anisotropic,
        MaxAnisotropy = 4,
        AddressU = TextureAddressMode.Wrap,
        AddressV = TextureAddressMode.Wrap,
        AddressW = TextureAddressMode.Wrap,
    };

    public static void Begin(GraphicsDevice device)
    {
        for (int i = 0; i < Slots; i++)
            device.SamplerStates[i] = Anisotropic;
    }

    public static void End(GraphicsDevice device)
    {
        for (int i = 0; i < Slots; i++)
            device.SamplerStates[i] = SamplerState.LinearWrap;
    }

    /// <summary>
    /// The value-noise lattice of GroundCommon.fxh: 256² texels of four independent uniform random values
    /// (RGBA8), fixed seed so the world looks the same every run.
    /// </summary>
    public static Texture2D CreateNoise(GraphicsDevice device)
    {
        const int size = 256;
        var data = new byte[size * size * 4];
        // Deterministic content, not security: a seeded PRNG is exactly what is wanted here.
#pragma warning disable CA5394 // Do not use insecure randomness
        new Random(20_261_009).NextBytes(data);
#pragma warning restore CA5394
        var texture = new Texture2D(device, size, size, false, SurfaceFormat.Color);
        texture.SetData(data);
        return texture;
    }

    /// <summary>Binds Content/Textures/Ground/<paramref name="texture"/> to an effect texture parameter (if the compiler kept it).</summary>
    public static void Bind(Effect effect, Func<string, Texture2D> load, string parameter, string texture) =>
        effect.Parameters[parameter]?.SetValue(load(texture));
}
