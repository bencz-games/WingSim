using WingSim.Core.Mathematics;
using WingSim.Environment.Celestial;

namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// What the clouds change in the probe's environment, for the diffuse spherical harmonics: the cloud map
/// (octahedral, rgb = in-scattered radiance, a = transmittance; CloudRenderer.EnvironmentClouds) replaces part
/// of the clear environment of <see cref="SkyRadianceField"/>, so the change along a direction is
/// <c>L_cloud + E·(T − 1)</c>. Projected separately for the sky part (cloud light plus the occluded sky) and
/// the ground part (the ground the clouds hide), and added to the clear-sky SH: a white deck below brightens
/// an aircraft's belly, an overcast above darkens and greys its top, as the specular map already shows.
/// </summary>
public sealed class CloudEnvironmentField : IRadianceField
{
    private float[] _texels = [];
    private int _size;

    /// <summary>The clear environment the clouds sit in (its <see cref="SkyRadianceField.Select"/> is changed while projecting).</summary>
    public SkyRadianceField? Clear { get; set; }

    /// <summary>Scale from the map's pre-exposed radiance to the clear field's units.</summary>
    public double Scale { get; set; } = 1;

    /// <summary>Which part of the change to return (same meaning as for the clear field).</summary>
    public SkyRadianceField.Part Select { get; set; }

    /// <summary>Copies the map: <paramref name="rgba"/> holds <paramref name="size"/>² texels, 4 floats each, top row first.</summary>
    public void SetMap(ReadOnlySpan<float> rgba, int size)
    {
        if (_texels.Length != rgba.Length)
            _texels = new float[rgba.Length];
        rgba.CopyTo(_texels);
        _size = size;
    }

    public bool HasMap => _size > 0;

    public Rgb Radiance(Vec3d direction)
    {
        if (_size == 0 || Clear is null)
            return default;
        var (u, v) = Octahedral.Encode(direction);
        int x = Math.Clamp((int)(u * _size), 0, _size - 1);
        int y = Math.Clamp((int)(v * _size), 0, _size - 1);
        int i = (y * _size + x) * 4;
        double t = _texels[i + 3];
        var previous = Clear.Select;
        Clear.Select = Select;
        var clear = Clear.Radiance(direction);
        Clear.Select = previous;
        var change = clear * (t - 1);
        if (Select == SkyRadianceField.Part.SkyAndHaze)
            change += new Rgb(_texels[i], _texels[i + 1], _texels[i + 2]) * Scale;
        return change;
    }
}
