namespace WingSim.World.Airports;

/// <summary>How the aerodrome lighting is switched.</summary>
public enum AirportLightingMode
{
    /// <summary>On between dusk and dawn, with the brightness step chosen from the daylight.</summary>
    Automatic,
    On,
    Off,
}

/// <summary>
/// The tower's lighting panel: lights on from sunset to sunrise (and in twilight) at a brightness step
/// that suits the ambient light. Approach and runway lights have five steps (100, 25, 5, 1.5 and 0.5 %
/// for ALS/HIRL, FAA AC 150/5340-30 Table 2-1 style); at night the controller selects a low step so the
/// lights are not dazzling, in twilight a higher one. The override modes force the panel on or off.
/// </summary>
public static class AirportLightingControl
{
    private const double Deg = Math.PI / 180;

    /// <summary>Sun elevation above which the lights are switched off in automatic mode, rad.</summary>
    public const double SwitchOffElevation = 2 * Deg;

    /// <summary>Night brightness step (fraction of the peak intensity).</summary>
    public const double NightStep = 0.25;

    /// <summary>
    /// Brightness factor (0 = off, 1 = 100 %) for a sun elevation (rad). Automatic: 100 % at the
    /// switch-on point, easing to the night step by the end of civil twilight (−6°).
    /// </summary>
    public static double Brightness(AirportLightingMode mode, double sunElevation)
    {
        switch (mode)
        {
            case AirportLightingMode.Off:
                return 0;
            case AirportLightingMode.On when sunElevation > SwitchOffElevation:
                return 1; // daytime test or low-visibility operations
            case AirportLightingMode.Automatic when sunElevation > SwitchOffElevation:
                return 0;
        }
        double t = Math.Clamp((SwitchOffElevation - sunElevation) / (SwitchOffElevation + 6 * Deg), 0, 1);
        return 1 + (NightStep - 1) * t * t * (3 - 2 * t);
    }
}
