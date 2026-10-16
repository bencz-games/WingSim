// The cloud column map (N1 §3.2; Engine/Graphics/Clouds/CloudColumn.cs): the diffuse light inside and under the cloud
// layers, solved per column cell around the camera by Clouds.fx PS_Column with the two-stream equations of
// Environment/Weather/CloudColumnTransport.cs, and read here by everything that needs the light the clouds pass down:
// the clouds' own diffuse light and the environment (image-based lighting) seen from the camera.
// Requires FRAME_CONSTANTS, SKY_CONSTANTS, CLOUD_COLUMN_CONSTANTS and CLOUD_COLUMN_RESOURCES, Atmosphere/Sky.hlsli and
// Atmosphere/Transmittance.hlsli. Radiances and fluxes are pre-exposed like the rest of the frame.
#ifndef WINGSIM_ATMOSPHERE_CLOUDCOLUMN
#define WINGSIM_ATMOSPHERE_CLOUDCOLUMN

static const float ColumnEarthRadius = 6360000.0;
static const float ColumnDropletAsymmetry = 0.85;   // CloudColumnTransport.DropletAsymmetry

// The conservative δ-Eddington slab (CloudColumnTransport.Slab): x beam reflectance, y beam turned diffuse and
// transmitted, z direct transmittance, w diffuse reflectance (the diffuse transmittance is 1 − w).
float4 ColumnSlab(float tau, float mu0)
{
    mu0 = clamp(mu0, 1e-3, 1.0);
    const float g = ColumnDropletAsymmetry;
    float tauScaled = (1.0 - g * g) * max(tau, 0.0);
    float gScaled = g / (1.0 + g);
    float a = 0.75 * (1.0 - gScaled) * tauScaled;
    float direct = exp(-tauScaled / mu0);
    float reflect = saturate((a + (0.5 - 0.75 * mu0) * (1.0 - direct)) / (1.0 + a));
    return float4(reflect, max(1.0 - reflect - direct, 0.0), direct, a / (1.0 + a));
}

// Camera-relative render x/z of the centre of map cell `cell`.
float2 ColumnCellCentre(float2 cell)
{
    return ColumnOrigin.xy + cell / ColumnParams.x;
}

// The map's coordinate of a camera-relative point for a layer: bilinear between cells within the layer's band.
float2 ColumnUv(float3 p, uint layer)
{
    float n = ColumnParams.y;
    float2 cell = clamp((p.xz - ColumnOrigin.xy) * ColumnParams.x, 0.0, n - 1.0) + 0.5;
    return float2(cell.x / n, (layer * n + cell.y) / (n * ColumnParams.z));
}

struct ColumnLight
{
    float3 DownTop;        // diffuse light falling onto the layer top (area mean)
    float BeamAbove;       // share of the beam the layers above let through (area mean)
    float3 UpTopCloud;     // diffuse light leaving the cloud top upwards (cloudy part)
    float3 DownBaseCloud;  // diffuse light leaving the cloud base downwards (cloudy part)
    float3 UpBase;         // diffuse light rising onto the base (area mean)
    float Coverage;        // local coverage of the layer
};

ColumnLight ColumnAt(float3 p, uint layer)
{
    float2 uv = ColumnUv(p, layer);
    float4 down = ColumnDownTexture.SampleLevel(ColumnDownSampler, uv, 0);
    float4 up = ColumnUpTexture.SampleLevel(ColumnUpSampler, uv, 0);
    float4 base = ColumnBaseTexture.SampleLevel(ColumnBaseSampler, uv, 0);
    ColumnLight c;
    c.DownTop = down.rgb;
    c.BeamAbove = down.a;
    c.UpTopCloud = up.rgb;
    c.DownBaseCloud = base.rgb;
    // What rises onto the base is stored as a luminance; it has the colour of the light the base sends down (the
    // ground below reflects it).
    c.UpBase = base.rgb * (up.a / max(dot(base.rgb, float3(0.2126, 0.7152, 0.0722)), 1e-6));
    c.Coverage = base.a;
    return c;
}

// The diffuse radiance a ray of direction rd meets at height fraction hn of a cloud: the downward and upward fluxes
// interpolated over the height, the downward hemisphere's F/π towards a ray looking up and the upward one's towards a
// ray looking down.
float3 ColumnDiffuse(ColumnLight c, float hn, float3 rd)
{
    float h = saturate(hn);
    float3 fluxDown = lerp(c.DownBaseCloud, c.DownTop, h);
    float3 fluxUp = lerp(c.UpBase, c.UpTopCloud, h);
    float mu = clamp(rd.y, -1.0, 1.0);
    return (fluxDown * (1.0 + mu) + fluxUp * (1.0 - mu)) * (0.5 / PI);
}

// Distance along a unit direction d from the camera to the sphere of altitude h, the near root ahead (or -1).
float ColumnSphereDistance(float3 d, float h)
{
    float r0 = ColumnEarthRadius + CameraAltitude;
    float r = ColumnEarthRadius + h;
    float b = d.y * r0;
    float c = (CameraAltitude - h) * (r0 + r);
    float disc = b * b - c;
    if (disc < 0.0)
        return -1.0;
    float s = sqrt(disc);
    float t0 = -b - s, t1 = -b + s;
    return t0 > 0.0 ? t0 : (t1 > 0.0 ? t1 : -1.0);
}

// The share of a slant ray's view a broken layer hides: a ray crossing a layer of thickness H at cosine μ from the
// vertical runs H·tan θ across it and meets 1 + H·tan θ / ℓ cloud elements of size ℓ, so it sees through only where all
// of them leave a gap: c_eff = 1 − (1 − c)^(1 + H·tan θ / ℓ). Seen from below near the horizon a scattered or broken
// layer closes up, as photographs of cumulus fields show (the sky between them is visible only overhead).
float ColumnSlantCoverage(float c, float thickness, float size, float mu)
{
    float across = thickness * sqrt(max(1.0 - mu * mu, 0.0)) / max(mu, 1e-3);
    return 1.0 - pow(saturate(1.0 - c), 1.0 + across / max(size, 1.0));
}

// The cloud layers seen from the camera along d, front to back, over the background behind them: returns the clouds'
// radiance with the haze in front of them, and in `transmittance` what is left of the background (the clear sky above,
// the ground below). Each layer is its cloudy part (coverage from the map where the ray meets the layer, closed up
// along slant rays: ColumnSlantCoverage) and clear air; the cloudy part shows its base (looking up) or its top (looking
// down) with the column's emergent light, and lets its direct transmittance of the background through. The haze between
// the camera and the first layer is relit for the whole direction, its gaps included: `nearClear` is the clear sky's
// in-scatter over that stretch, which the background (the clear sky table) holds and the caller takes out. Through the
// gaps of a broken Cb deck the environment showed the clear table's sunlit horizon haze, and a wet runway reflected it
// four times as bright as the deck (FECHA 4.12, storm at low sun). That haze is lit by the sun as far as `cameraBeam` (the
// cloud shadow at the camera), the rule of the scene's own aerial perspective and of the clouds' haze in the frame
// (AerialPerspective.hlsli, Clouds.fx HazeSource): the reflection shows the sky the frame shows.
float3 CloudColumnEnvironment(float3 d, float cameraBeam, out float transmittance, out float3 nearClear)
{
    transmittance = 1.0;
    nearClear = 0.0;
    float3 radiance = 0.0;
    if (ColumnOrigin.z < 0.5)
        return radiance;
    bool first = true;
    uint count = (uint)min(ColumnParams.w, (float)CLOUD_COLUMN_LAYERS);
    bool up = d.y >= 0.0;
    float mu = max(abs(d.y), 0.05);
    [unroll] for (uint m = 0; m < CLOUD_COLUMN_LAYERS; m++)
    {
        if (m >= count)
            break;
        uint k = up ? m : count - 1 - m;
        float4 geom = ColumnLayerGeom[k];
        bool inside = CameraAltitude >= geom.x && CameraAltitude <= geom.y;
        if (!inside && (up ? geom.y < CameraAltitude : geom.x > CameraAltitude))
            continue;   // behind the ray
        float t = inside ? 0.0 : ColumnSphereDistance(d, up ? geom.x : geom.y);
        if (t < 0.0)
            continue;
        float3 p = d * t;
        ColumnLight c = ColumnAt(p, k);
        float hn = inside ? (CameraAltitude - geom.x) / max(geom.y - geom.x, 1.0) : (up ? 0.0 : 1.0);
        float3 cloud = inside ? ColumnDiffuse(c, hn, d) : (up ? c.DownBaseCloud : c.UpTopCloud) * (1.0 / PI);
        float direct = exp(-(1.0 - ColumnDropletAsymmetry * ColumnDropletAsymmetry) * geom.z / mu);
        float coverage = inside ? c.Coverage : ColumnSlantCoverage(c.Coverage, geom.y - geom.x, geom.w, abs(d.y));
        // The haze between the camera and the cloud (the scene's aerial perspective), lit by the diffuse light at the
        // camera and by the sun only as much as the beam reaches it: under a layer, the share the column lets through it
        // (AerialPerspective.hlsli applies the same rule with the cloud shadow at the camera).
        float beam = up ? c.BeamAbove * (1.0 - coverage + coverage * direct) : c.BeamAbove;
        float3 haze = exp(-AerialOpticalDepth(d, t, max(CameraAltitude, 0.0)));
        [branch] if (first)
        {
            // In front of the first layer: the same air whether the ray then meets cloud or a gap.
            first = false;
            nearClear = AerialInScatter(d, t);
            radiance += RelitInScatter(d, t, haze, cameraBeam);
            cloud *= haze;
        }
        else
            cloud = cloud * haze + RelitInScatter(d, t, haze, beam);
        radiance += transmittance * coverage * cloud;
        transmittance *= 1.0 - coverage + coverage * direct;
    }
    return radiance;
}

#endif
