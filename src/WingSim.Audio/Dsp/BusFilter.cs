using WingSim.Core.Mathematics;

namespace WingSim.Audio.Dsp;

/// <summary>
/// The path filter of one emitter's stereo bus: air absorption over the emitter–listener distance (ISO 9613-1) and,
/// with the listener inside the emitter, the airframe's transmission loss. The absorption grows roughly with f² and
/// reaches 50–80 dB per octave at kilometres, far beyond what low-order IIR sections can follow, so it is a linear-phase
/// FIR of <see cref="Taps"/> taps designed by frequency sampling (Blackman–Harris window) and applied by overlap-save
/// FFT convolution, both channels in one complex transform. The transmission loss is an IIR part (the leakage floor in
/// parallel with the mass law of the whole wall from its ~20 Hz corner and, for a double wall, the second-order decoupling
/// above the mass–air–mass resonance: slopes and corners no FIR of this length resolves at low frequency), and the FIR
/// adds the rest of the wall's curve and corrects the IIR's bilinear warping near Nyquist. The FIR delays the bus by <see cref="Latency"/> frames, which the sound
/// model subtracts from the propagation delay. Allocation-free after construction; the design runs on the audio thread.
/// </summary>
internal sealed class BusFilter
{
    /// <summary>FFT length.</summary>
    public const int FftSize = 2048;

    /// <summary>FIR length (odd: integer group delay).</summary>
    public const int Taps = 1535;

    /// <summary>Group delay of the FIR, frames.</summary>
    public const int Latency = (Taps - 1) / 2;

    /// <summary>Attenuation floor, dB (below the 16-bit noise floor and the window's sidelobes).</summary>
    public const double FloorDb = 110;

    private const int Bins = FftSize / 2 + 1;

    private readonly Fft _fft = new(FftSize);
    private readonly double[] _hRe = new double[FftSize], _hIm = new double[FftSize];
    private readonly double[] _wRe = new double[FftSize], _wIm = new double[FftSize];
    // The previous design and the spectrum of the block it filters while the new design fades in: a redesign (the path
    // grew 0.2 %, the ground comb moved) is crossfaded over the next block instead of swapped, so the spectrum glides.
    private readonly double[] _oldHRe = new double[FftSize], _oldHIm = new double[FftSize];
    private readonly double[] _xRe = new double[FftSize], _xIm = new double[FftSize];
    private bool _designed, _fade;

    /// <summary>Crossfade a new design in over a block (true) or swap it at the block's start (the tests' reference).</summary>
    internal bool Crossfade { get; set; } = true;
    private readonly double[] _histL = new double[FftSize], _histR = new double[FftSize];
    private readonly double[] _window = new double[Taps];
    private readonly double[] _target = new double[Bins];                         // amplitude per bin
    private readonly double[] _wallAmplitude = new double[Bins];                  // the FIR's share of the wall, per bin
    private readonly System.Numerics.Complex[] _impedance = new System.Numerics.Complex[Bins];
    private FuselageTransmission? _wallOfAmplitude;
    private double _impedanceSigma = double.NaN;
    private readonly double[] _alpha;
    // The wall's IIR part: y = g·x + (1 − g)·LP₂(LP₁(x)): the leakage floor g in parallel with the mass law of the whole
    // wall (first-order low-pass at its corner) and, for a double wall, the decoupling above the mass–air–mass resonance
    // (second-order low-pass, Q = 0.5): 18 dB per octave above it, which an FIR of this length cannot follow near 150 Hz.
    private double _g = 1;
    private double _p1B, _p1A;                          // LP₁: y = b·(x + x₁) − a·y₁
    private double _p2B0, _p2B1, _p2B2, _p2A1, _p2A2;   // LP₂, normalised biquad
    private double _x1L, _y1L, _x1R, _y1R;
    private double _u1L, _u2L, _v1L, _v2L, _u1R, _u2R, _v1R, _v2R;
    private bool _shelf, _second;

    /// <summary>Creates a flat (pass-through, delayed) filter.</summary>
    /// <param name="alphaPerBin">α (dB/m) at each FFT bin frequency k·fs/N, shared with the mixer's other buses.</param>
    public BusFilter(double[] alphaPerBin)
    {
        _alpha = alphaPerBin;
        for (int n = 0; n < Taps; n++)
        {
            double x = 2 * Math.PI * n / (Taps - 1);
            _window[n] = 0.35875 - 0.48829 * Math.Cos(x) + 0.14128 * Math.Cos(2 * x) - 0.01168 * Math.Cos(3 * x);
        }
        Design(0, null);
    }

    /// <summary>Distance of the last design, m.</summary>
    public double Distance { get; private set; } = -1;

    /// <summary>Transmission loss of the last design (null = listener outside).</summary>
    public FuselageTransmission? Transmission { get; private set; }

    /// <summary>Ground reflection of the last design (null = none).</summary>
    public GroundReflection? Ground { get; private set; }

    /// <summary>Frequency resolution of the design, Hz (the finest interference comb it represents is twice this).</summary>
    public const double ResolutionHz = 2.0 * AudioFormat.SampleRate / FftSize;

    /// <summary>
    /// Designs the response for a path of <paramref name="distance"/> metres, through the airframe wall when
    /// <paramref name="wall"/> is given, with the ground's reflection when <paramref name="ground"/> is given. Two FFTs
    /// and an exponential per bin (the wall's curve and the ground's impedance are kept while they do not change).
    /// </summary>
    /// <param name="distance">Emitter–listener distance, m.</param>
    /// <param name="wall">The wall between them, or null.</param>
    /// <param name="ground">The ground reflection at an outside listener, or null.</param>
    /// <param name="speedOfSound">Speed of sound along the paths, m/s.</param>
    public void Design(double distance, FuselageTransmission? wall, GroundReflection? ground = null, double speedOfSound = 340.294)
    {
        if (_designed && Crossfade)
        {
            Array.Copy(_hRe, _oldHRe, FftSize);
            Array.Copy(_hIm, _oldHIm, FftSize);
            _fade = true;
        }
        _designed = true;
        Distance = distance;
        Transmission = wall;
        Ground = ground;
        // The wall's IIR part (see the fields), bilinear with pre-warping at the corners.
        _shelf = wall is not null;
        _second = false;
        if (wall is { } w)
        {
            _g = Math.Sqrt(Math.Clamp(w.ApertureFraction, 1e-12, 1));
            double k = Math.Tan(Math.PI * Math.Min(w.CornerHz, 0.45 * AudioFormat.SampleRate) / AudioFormat.SampleRate);
            _p1B = k / (1 + k);
            _p1A = (k - 1) / (k + 1);
            if (w.IsDouble && w.ResonanceHz < 0.4 * AudioFormat.SampleRate)
            {
                _second = true;
                double w0 = 2 * Math.PI * w.ResonanceHz / AudioFormat.SampleRate, cos = Math.Cos(w0), alpha = Math.Sin(w0) / (2 * FuselageTransmission.ResonanceQ);
                double a0 = 1 + alpha;
                _p2B0 = (1 - cos) / 2 / a0;
                _p2B1 = (1 - cos) / a0;
                _p2B2 = (1 - cos) / 2 / a0;
                _p2A1 = -2 * cos / a0;
                _p2A2 = (1 - alpha) / a0;
            }
        }
        // The target amplitude per bin: absorption × the wall's FIR share (kept per wall) × the ground's interference (the
        // impedance kept per ground), clamped to [−FloorDb, +20 dB].
        const double binHz = (double)AudioFormat.SampleRate / FftSize;
        if (wall is { } wl && _wallOfAmplitude != wall)
        {
            for (int b = 0; b < Bins; b++)
            {
                double f = b * binHz;
                _wallAmplitude[b] = Math.Pow(10, -(wl.LossDb(f) - ShelfLossDb(f)) / 20); // what the shelf misses (warping, the energy sum)
            }
            _wallOfAmplitude = wall;
        }
        double toNeper = -distance * Math.Log(10) / 20;
        for (int b = 0; b < Bins; b++)
            _target[b] = Math.Exp(_alpha[b] * toNeper) * (wall is null ? 1 : _wallAmplitude[b]);
        if (ground is { } gr)
        {
            if (gr.FlowResistivity != _impedanceSigma)
            {
                GroundReflection.ImpedanceSpectrum(_impedance, gr.FlowResistivity, binHz);
                _impedanceSigma = gr.FlowResistivity;
            }
            gr.GainSpectrum(_target, _impedance, binHz, speedOfSound);
        }
        double floor = Math.Pow(10, -FloorDb / 20);
        for (int b = 0; b < Bins; b++)
            _target[b] = Math.Clamp(_target[b], floor, 10);
        // Zero-phase spectrum → impulse response (real, even), windowed, delayed by Latency.
        for (int b = 0; b < FftSize; b++)
        {
            _wRe[b] = _target[b <= FftSize / 2 ? b : FftSize - b];
            _wIm[b] = 0;
        }
        _fft.Inverse(_wRe, _wIm);
        Array.Clear(_hRe);
        Array.Clear(_hIm);
        for (int n = -Latency; n <= Latency; n++)
        {
            int src = (n + FftSize) % FftSize;
            _hRe[n + Latency] = _wRe[src] / FftSize * _window[n + Latency];
        }
        _fft.Forward(_hRe, _hIm);
    }

    /// <summary>The digital shelf's loss at <paramref name="frequency"/>, dB (0 without a wall).</summary>
    /// <param name="frequency">Hz.</param>
    /// <returns>dB.</returns>
    public double ShelfLossDb(double frequency)
    {
        if (!_shelf)
            return 0;
        double w = 2 * Math.PI * frequency / AudioFormat.SampleRate;
        var z1 = new System.Numerics.Complex(Math.Cos(w), -Math.Sin(w)); // z⁻¹
        var h = _p1B * (1 + z1) / (1 + _p1A * z1);
        if (_second)
            h *= (_p2B0 + _p2B1 * z1 + _p2B2 * z1 * z1) / (1 + _p2A1 * z1 + _p2A2 * z1 * z1);
        var total = _g + (1 - _g) * h;
        return -20 * Math.Log10(Math.Max(total.Magnitude, 1e-12));
    }

    /// <summary>Filters one block of interleaved stereo in place.</summary>
    /// <param name="block">Interleaved samples, <see cref="AudioFormat.BlockFrames"/> frames.</param>
    public void Process(Span<float> block)
    {
        int frames = block.Length / 2;
        if (_shelf)
        {
            double g = _g, rest = 1 - _g;
            for (int i = 0; i < frames; i++)
            {
                double xl = block[2 * i], xr = block[2 * i + 1];
                double yl = _p1B * (xl + _x1L) - _p1A * _y1L;
                double yr = _p1B * (xr + _x1R) - _p1A * _y1R;
                _x1L = xl;
                _y1L = yl;
                _x1R = xr;
                _y1R = yr;
                if (_second)
                {
                    double vl = _p2B0 * yl + _p2B1 * _u1L + _p2B2 * _u2L - _p2A1 * _v1L - _p2A2 * _v2L;
                    double vr = _p2B0 * yr + _p2B1 * _u1R + _p2B2 * _u2R - _p2A1 * _v1R - _p2A2 * _v2R;
                    _u2L = _u1L;
                    _u1L = yl;
                    _v2L = _v1L;
                    _v1L = vl;
                    _u2R = _u1R;
                    _u1R = yr;
                    _v2R = _v1R;
                    _v1R = vr;
                    yl = vl;
                    yr = vr;
                }
                block[2 * i] = (float)(g * xl + rest * yl);
                block[2 * i + 1] = (float)(g * xr + rest * yr);
            }
            // Denormals: a silent bus decays the filters' state towards zero forever.
            if (Math.Abs(_y1L) < 1e-25) _y1L = 0;
            if (Math.Abs(_y1R) < 1e-25) _y1R = 0;
            if (Math.Abs(_v1L) + Math.Abs(_v2L) < 1e-25) _v1L = _v2L = 0;
            if (Math.Abs(_v1R) + Math.Abs(_v2R) < 1e-25) _v1R = _v2R = 0;
        }
        // Overlap-save: slide the history, append the block, convolve, keep the last `frames` outputs.
        Array.Copy(_histL, frames, _histL, 0, FftSize - frames);
        Array.Copy(_histR, frames, _histR, 0, FftSize - frames);
        for (int i = 0; i < frames; i++)
        {
            _histL[FftSize - frames + i] = block[2 * i];
            _histR[FftSize - frames + i] = block[2 * i + 1];
        }
        Array.Copy(_histL, _wRe, FftSize);
        Array.Copy(_histR, _wIm, FftSize);
        _fft.Forward(_wRe, _wIm);
        bool fade = _fade;
        _fade = false;
        if (fade)
        {
            Array.Copy(_wRe, _xRe, FftSize);
            Array.Copy(_wIm, _xIm, FftSize);
            Multiply(_xRe, _xIm, _oldHRe, _oldHIm);
            _fft.Inverse(_xRe, _xIm);
        }
        Multiply(_wRe, _wIm, _hRe, _hIm);
        _fft.Inverse(_wRe, _wIm);
        const double scale = 1.0 / FftSize;
        for (int i = 0; i < frames; i++)
        {
            double l = _wRe[FftSize - frames + i], r = _wIm[FftSize - frames + i];
            if (fade)
            {
                // Linear crossfade across the block: equal-gain, the two designs filter the same, correlated signal.
                double w = (i + 1.0) / frames;
                l = w * l + (1 - w) * _xRe[FftSize - frames + i];
                r = w * r + (1 - w) * _xIm[FftSize - frames + i];
            }
            block[2 * i] = (float)(l * scale);
            block[2 * i + 1] = (float)(r * scale);
        }
    }

    /// <summary>x ← x·h, bin by bin.</summary>
    private static void Multiply(double[] re, double[] im, double[] hRe, double[] hIm)
    {
        for (int k = 0; k < FftSize; k++)
        {
            double xr = re[k], xi = im[k], hr = hRe[k], hi = hIm[k];
            re[k] = xr * hr - xi * hi;
            im[k] = xr * hi + xi * hr;
        }
    }

    /// <summary>The realised magnitude response at <paramref name="frequency"/>, dB loss (tests): shelf × FIR.</summary>
    /// <param name="frequency">Hz.</param>
    /// <returns>dB.</returns>
    public double ResponseLossDb(double frequency)
    {
        double w = 2 * Math.PI * frequency / AudioFormat.SampleRate;
        double re = 0, im = 0;
        // The FIR's taps are the inverse FFT of the stored spectrum; evaluate the DTFT directly.
        Array.Copy(_hRe, _wRe, FftSize);
        Array.Copy(_hIm, _wIm, FftSize);
        _fft.Inverse(_wRe, _wIm);
        for (int n = 0; n < Taps; n++)
        {
            double h = _wRe[n] / FftSize;
            re += h * Math.Cos(w * n);
            im -= h * Math.Sin(w * n);
        }
        return -10 * Math.Log10(re * re + im * im) + ShelfLossDb(frequency);
    }

    /// <summary>Clears the history (a new session).</summary>
    public void Reset()
    {
        Array.Clear(_histL);
        Array.Clear(_histR);
        _x1L = _y1L = _x1R = _y1R = 0;
        _u1L = _u2L = _v1L = _v2L = _u1R = _u2R = _v1R = _v2R = 0;
    }
}
