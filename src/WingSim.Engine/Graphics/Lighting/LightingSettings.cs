namespace WingSim.Engine.Graphics.Lighting;

/// <summary>
/// Quality and tuning switches of <see cref="SceneLighting"/>. The defaults fit the frame budget of a
/// GTX 1050 Ti class GPU at 1600×900 (about 2 ms for shadows, IBL and AO together).
/// </summary>
public sealed class LightingSettings
{
    /// <summary>Sun shadow maps. When off the direct light is unshadowed (debugging).</summary>
    public bool Shadows { get; set; } = true;

    /// <summary>Resolution of the cascade fitted around the shadow focus (the aircraft): ≈2 cm texels.</summary>
    public int FocusMapSize { get; set; } = 2048;

    /// <summary>
    /// Render the view cascades. A scene whose only caster is the focus object (today's flat airfield)
    /// turns them off and saves their clears; terrain, buildings and other aircraft need them.
    /// </summary>
    public bool ViewCascades { get; set; } = true;

    /// <summary>Resolution of each view cascade tile.</summary>
    public int ViewMapSize { get; set; } = 1024;

    /// <summary>View distance covered by the view cascades, m.</summary>
    public double ShadowDistance { get; set; } = 1_500;

    /// <summary>Weight of the logarithmic split in the practical split scheme (1 = logarithmic).</summary>
    public double SplitLambda { get; set; } = 0.8;

    /// <summary>How far towards the light the view cascades accept casters beyond their sphere, m.</summary>
    public double CasterReach { get; set; } = 300;

    /// <summary>Largest soft-shadow filter radius, texels of the focus map.</summary>
    public float MaxFilterTexels { get; set; } = 40;

    /// <summary>Image-based lighting from the sky; off = black environment (debugging).</summary>
    public bool ImageBasedLighting { get; set; } = true;

    /// <summary>Rebuild the environment map when the sun moved more than this, rad.</summary>
    public double IblSunThreshold { get; set; } = 0.25 * Math.PI / 180;

    /// <summary>Screen-space ambient occlusion (GTAO).</summary>
    public bool AmbientOcclusion { get; set; } = true;

    /// <summary>GTAO world-space radius, m (aircraft details: wing root, pylons, wheel wells).</summary>
    public float AoRadius { get; set; } = 2.5f;

    /// <summary>GTAO screen-space radius cap, half-resolution pixels.</summary>
    public float AoMaxPixels { get; set; } = 60;

    /// <summary>Surface lighting from local lights (aircraft landing/taxi/logo lights, strobes); off = sprites only.</summary>
    public bool LocalLights { get; set; } = true;

    /// <summary>
    /// The IBL's night layer for the aircraft: pools of the local lights on the ground and the airport's lights seen from
    /// the aircraft, reflected by its skin (EnvironmentLighting).
    /// </summary>
    public bool EnvironmentLightLayer { get; set; } = true;

    /// <summary>The airport's lights within 60 m of the aircraft light it as local lights (AirportScenery.AddNearLights).</summary>
    public bool NearAirportLights { get; set; } = true;

    /// <summary>
    /// The aircraft's own spot lamps (landing, turnoff, taxi) may get shadow maps too, not only the apron floodlights.
    /// Without a map a lamp lights everything in its cone, through the airframe: the A320 landing lights' spill painted
    /// the forward fuselage through the wing-body fairing (R-FIX item 7). From Medium up.
    /// </summary>
    public bool LampShadows { get; set; }

    /// <summary>
    /// Resolution of one local light's shadow map (<see cref="LocalShadows"/>): the cost is the airframe's fill, ≈ 0.45 ms
    /// for two 1024² maps on the GTX 1050 Ti with the flight deck left out.
    /// </summary>
    public int LocalShadowSize { get; set; } = 1024;

    /// <summary>Local lights with a shadow map of the aircraft each frame (0–2; <see cref="LocalShadows"/>).</summary>
    public int LocalShadowSlots { get; set; } = LocalShadows.MaxSlots;

    /// <summary>Shows one lighting term on grey surfaces instead of the shaded image.</summary>
    public LightingDebugView Debug { get; set; }

    /// <summary>
    /// Applies a comma-separated switch list (command line <c>--lighting</c>): <c>noshadows</c>,
    /// <c>noibl</c>, <c>noao</c>, <c>nolocal</c>, <c>nolocalshadows</c>, <c>nolightlayer</c>, <c>nonearlights</c> turn a feature off (A/B comparisons, frame-cost breakdowns);
    /// <c>debug-ao</c>, <c>debug-visibility</c>, <c>debug-environment</c>, <c>debug-haze</c> select a debug view.
    /// </summary>
    public void Apply(string switches)
    {
        ArgumentNullException.ThrowIfNull(switches);
        foreach (var item in switches.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            switch (item.ToUpperInvariant())
            {
                case "NOSHADOWS": Shadows = false; break;
                case "NOIBL": ImageBasedLighting = false; break;
                case "NOAO": AmbientOcclusion = false; break;
                case "NOLOCAL": LocalLights = false; break;
                case "NOLOCALSHADOWS": LocalShadowSlots = 0; break;
                case "NOLIGHTLAYER": EnvironmentLightLayer = false; break;
                case "NONEARLIGHTS": NearAirportLights = false; break;
                case "LAMPSHADOWS": LampShadows = true; break;
                case "DEBUG-AO": Debug = LightingDebugView.AmbientOcclusion; break;
                case "DEBUG-VISIBILITY": Debug = LightingDebugView.DirectVisibility; break;
                case "DEBUG-ENVIRONMENT": Debug = LightingDebugView.EnvironmentOnly; break;
                case "DEBUG-HAZE": Debug = LightingDebugView.AerialPerspective; break;
                default: throw new ArgumentException($"Unknown lighting switch '{item}'.", nameof(switches));
            }
        }
    }
}

/// <summary>Debug views of <see cref="LightingSettings.Debug"/> (values match <c>LightingDebug</c> in Lighting.fxh).</summary>
public enum LightingDebugView
{
    None = 0,
    AmbientOcclusion = 1,
    DirectVisibility = 2,
    EnvironmentOnly = 3,

    /// <summary>
    /// <c>debug-haze</c>: lit surfaces replaced by one grey before the aerial perspective, so only the haze
    /// (in-scatter and extinction) shows; a near object must look the same above and below the horizon.
    /// </summary>
    AerialPerspective = 4,
}
