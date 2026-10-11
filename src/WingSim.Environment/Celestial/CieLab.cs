namespace WingSim.Environment.Celestial;

/// <summary>CIE 1976 L*a*b* colour with its cylindrical form (chroma, hue angle).</summary>
public readonly record struct Lab(double L, double A, double B)
{
    /// <summary>Chroma C*ab.</summary>
    public double Chroma => Math.Sqrt(A * A + B * B);

    /// <summary>Hue angle h_ab, degrees in [0, 360).</summary>
    public double Hue => (Math.Atan2(B, A) * 180 / Math.PI + 360) % 360;
}

/// <summary>
/// Colour encodings and colour differences used to validate the display pipeline against measured
/// references (ColorChecker, albedo tables): the sRGB transfer function (IEC 61966-2-1), CIELAB relative
/// to D65 white, and the CIEDE2000 colour difference (CIE 142-2001; implementation notes and test data of
/// Sharma, Wu &amp; Dalal 2005, "The CIEDE2000 color-difference formula", Color Res. Appl. 30(1)).
/// The pipeline outputs sRGB, whose white is D65, so Lab is taken against D65 (no chromatic adaptation).
/// </summary>
public static class CieLab
{
    /// <summary>Exact sRGB OETF: linear [0, 1] → encoded [0, 1] (clamped).</summary>
    public static double SrgbEncode(double linear)
    {
        double c = Math.Clamp(linear, 0, 1);
        return c <= 0.0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
    }

    /// <summary>Exact sRGB EOTF: encoded [0, 1] → linear.</summary>
    public static double SrgbDecode(double encoded) =>
        encoded <= 0.04045 ? encoded / 12.92 : Math.Pow((encoded + 0.055) / 1.055, 2.4);

    /// <summary>Linear sRGB of an 8-bit sRGB triplet.</summary>
    public static Rgb FromSrgb8(int r, int g, int b) => new(SrgbDecode(r / 255.0), SrgbDecode(g / 255.0), SrgbDecode(b / 255.0));

    /// <summary>Linear sRGB → 8-bit sRGB code values (rounded, clamped), as a display pipeline would store them.</summary>
    public static (int R, int G, int B) ToSrgb8(Rgb linear) =>
        ((int)Math.Round(SrgbEncode(linear.R) * 255), (int)Math.Round(SrgbEncode(linear.G) * 255), (int)Math.Round(SrgbEncode(linear.B) * 255));

    /// <summary>CIELAB of a linear sRGB colour, reference white D65 (Y = 1).</summary>
    public static Lab FromLinearSrgb(Rgb c)
    {
        var m = Colorimetry.SrgbToXyz;
        double x = m.M11 * c.R + m.M12 * c.G + m.M13 * c.B;
        double y = m.M21 * c.R + m.M22 * c.G + m.M23 * c.B;
        double z = m.M31 * c.R + m.M32 * c.G + m.M33 * c.B;
        // White = SrgbToXyz · (1, 1, 1): exactly the D65 of the matrix.
        double xn = m.M11 + m.M12 + m.M13, yn = m.M21 + m.M22 + m.M23, zn = m.M31 + m.M32 + m.M33;
        double fx = F(x / xn), fy = F(y / yn), fz = F(z / zn);
        return new Lab(116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    private static double F(double t)
    {
        const double Delta = 6.0 / 29;
        return t > Delta * Delta * Delta ? Math.Cbrt(t) : t / (3 * Delta * Delta) + 4.0 / 29;
    }

    /// <summary>CIEDE2000 colour difference ΔE00 (k_L = k_C = k_H = 1).</summary>
    public static double DeltaE2000(Lab reference, Lab sample)
    {
        static double Rad(double deg) => deg * Math.PI / 180;
        double c1 = reference.Chroma, c2 = sample.Chroma;
        double cMean = (c1 + c2) / 2;
        double c7 = Math.Pow(cMean, 7);
        double g = 0.5 * (1 - Math.Sqrt(c7 / (c7 + Math.Pow(25, 7))));
        double a1 = (1 + g) * reference.A, a2 = (1 + g) * sample.A;
        double c1p = Math.Sqrt(a1 * a1 + reference.B * reference.B);
        double c2p = Math.Sqrt(a2 * a2 + sample.B * sample.B);
        double h1p = c1p == 0 ? 0 : (Math.Atan2(reference.B, a1) * 180 / Math.PI + 360) % 360;
        double h2p = c2p == 0 ? 0 : (Math.Atan2(sample.B, a2) * 180 / Math.PI + 360) % 360;

        double dL = sample.L - reference.L;
        double dC = c2p - c1p;
        double dh = 0;
        if (c1p * c2p != 0)
        {
            dh = h2p - h1p;
            if (dh > 180)
                dh -= 360;
            else if (dh < -180)
                dh += 360;
        }
        double dH = 2 * Math.Sqrt(c1p * c2p) * Math.Sin(Rad(dh / 2));

        double lMean = (reference.L + sample.L) / 2;
        double cpMean = (c1p + c2p) / 2;
        double hMean = h1p + h2p;
        if (c1p * c2p != 0)
        {
            if (Math.Abs(h1p - h2p) <= 180)
                hMean /= 2;
            else
                hMean = hMean < 360 ? (hMean + 360) / 2 : (hMean - 360) / 2;
        }
        double t = 1 - 0.17 * Math.Cos(Rad(hMean - 30)) + 0.24 * Math.Cos(Rad(2 * hMean))
                   + 0.32 * Math.Cos(Rad(3 * hMean + 6)) - 0.20 * Math.Cos(Rad(4 * hMean - 63));
        double dTheta = 30 * Math.Exp(-Math.Pow((hMean - 275) / 25, 2));
        double cp7 = Math.Pow(cpMean, 7);
        double rc = 2 * Math.Sqrt(cp7 / (cp7 + Math.Pow(25, 7)));
        double l50 = (lMean - 50) * (lMean - 50);
        double sl = 1 + 0.015 * l50 / Math.Sqrt(20 + l50);
        double sc = 1 + 0.045 * cpMean;
        double sh = 1 + 0.015 * cpMean * t;
        double rt = -Math.Sin(Rad(2 * dTheta)) * rc;
        double vl = dL / sl, vc = dC / sc, vh = dH / sh;
        return Math.Sqrt(vl * vl + vc * vc + vh * vh + rt * vc * vh);
    }

    /// <summary>Signed hue difference sample − reference, degrees in (−180, 180].</summary>
    public static double HueDifference(Lab reference, Lab sample)
    {
        double d = sample.Hue - reference.Hue;
        return d > 180 ? d - 360 : d <= -180 ? d + 360 : d;
    }
}
