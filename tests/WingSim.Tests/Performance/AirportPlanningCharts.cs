namespace WingSim.Tests.Performance;

/// <summary>
/// FAR take-off field lengths read from Boeing D6-38A004 Rev K (July 2025), <i>737 MAX Airplane Characteristics
/// for Airport Planning</i>, figures 3.3.13–3.3.16: 737-8 with LEAP-1B28B1, dry runway, zero wind, zero
/// gradient, air conditioning off, optimum flaps. Values were digitised from the published charts (200 dpi,
/// pixel-traced curves; reading uncertainty ≈ ±50 ft) at the weights below.
/// </summary>
public static class AirportPlanningCharts
{
    /// <summary>One chart point: pressure altitude (ft), ISA deviation (K), weight (kg), FAR field length (ft).</summary>
    public readonly record struct Point(double PressureAltitudeFt, double IsaDeviation, double MassKg, double FieldLengthFt)
    {
        public double FieldLengthM => FieldLengthFt * 0.3048;
    }

    public static readonly Point[] Points =
    [
        // Standard day (figure 3.3.13). 82 644 kg / 6 660 ft at sea level; the chart prints 1 799 m at 77 564 kg.
        new(0, 0, 65000, 4330), new(0, 0, 70000, 4900), new(0, 0, 75000, 5540), new(0, 0, 82600, 6660),
        new(2000, 0, 70000, 5350), new(2000, 0, 82600, 7700),
        new(4000, 0, 65000, 5180), new(4000, 0, 75000, 6750), new(4000, 0, 82600, 9130),
        new(8000, 0, 65000, 6400), new(8000, 0, 70000, 7690), new(8000, 0, 75000, 9420),

        // ISA + 15 °C (figure 3.3.14): the flat-rating corner — only a few per cent longer than ISA.
        new(0, 15, 65000, 4520), new(0, 15, 75000, 5810), new(0, 15, 82600, 7000),
        new(4000, 15, 65000, 5400), new(4000, 15, 75000, 7080), new(4000, 15, 82600, 9600),
        new(8000, 15, 65000, 6700), new(8000, 15, 75000, 9910),

        // ISA + 25 °C (figure 3.3.15): above the corner, the thrust lapses.
        new(0, 25, 70000, 5630), new(0, 25, 75000, 6410), new(0, 25, 82600, 8320),
        new(4000, 25, 70000, 6700), new(4000, 25, 75000, 8000),
        new(8000, 25, 70000, 8820),

        // ISA + 35 °C (figure 3.3.16).
        new(0, 35, 65000, 5780), new(0, 35, 70000, 6960), new(0, 35, 75000, 8450),
        new(4000, 35, 65000, 6940), new(4000, 35, 70000, 8850),
        new(8000, 35, 65000, 9210),
    ];
}
