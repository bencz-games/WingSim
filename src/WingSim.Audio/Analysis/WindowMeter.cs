using WingSim.Audio.Dsp;
using WingSim.Core.Mathematics;

namespace WingSim.Audio.Analysis;

/// <summary>
/// Measures a stream of mixer blocks in 100 ms windows (the camera sweeps of <c>--audio-capture</c>, research 14 E2):
/// the A-weighted level, the spectral centroid, the frequency of the strongest peak in a band (a fan tone, to read its
/// Doppler shift) and the largest level step between consecutive 10 ms blocks, which a smooth source and listener keep
/// small: an instant filter swap, a clamp or a pitch jump shows as a step. Levels in dB re digital full scale (the
/// caller adds the package's full-scale SPL). Spectrum: 8 192-point FFT of the window (Hann, zero-padded).
/// </summary>
public sealed class WindowMeter
{
    /// <summary>One 100 ms window.</summary>
    /// <param name="LaeqDbfs">A-weighted level, dB re full scale (a full-scale sine reads −3 dB).</param>
    /// <param name="CentroidHz">Power-weighted mean frequency, Hz.</param>
    /// <param name="ToneHz">Frequency of the strongest peak in the tone band, Hz (parabolic interpolation).</param>
    /// <param name="MaxStepDb">Largest change of the 10 ms block level within the window, dB.</param>
    public readonly record struct Window(double LaeqDbfs, double CentroidHz, double ToneHz, double MaxStepDb);

    private const int FftSize = 8192;
    private readonly int _windowFrames;
    private readonly double _toneLow, _toneHigh;
    private readonly Fft _fft = new(FftSize);
    private readonly double[] _re = new double[FftSize], _im = new double[FftSize];
    private readonly double[] _mono;
    private readonly double[] _aWeight = new double[FftSize / 2 + 1];
    private int _filled;
    private double _maxStep, _lastBlockDb = double.NaN;

    /// <summary>Creates a meter.</summary>
    /// <param name="toneLowHz">Lower edge of the tone band, Hz.</param>
    /// <param name="toneHighHz">Upper edge of the tone band, Hz.</param>
    public WindowMeter(double toneLowHz, double toneHighHz)
    {
        _windowFrames = AudioFormat.SampleRate / 10;
        _mono = new double[_windowFrames];
        _toneLow = toneLowHz;
        _toneHigh = toneHighHz;
        for (int k = 0; k < _aWeight.Length; k++)
        {
            double f = (double)k * AudioFormat.SampleRate / FftSize;
            _aWeight[k] = f < 10 ? 0 : Math.Pow(10, ThirdOctave.AWeightingDb(f) / 10);
        }
    }

    /// <summary>Adds an interleaved stereo block; returns a window when one completes.</summary>
    /// <param name="block">Interleaved stereo samples.</param>
    /// <param name="window">The completed window.</param>
    /// <returns>Whether a window completed.</returns>
    public bool Add(ReadOnlySpan<float> block, out Window window)
    {
        window = default;
        int frames = block.Length / 2;
        double sum = 0;
        bool completed = false;
        for (int i = 0; i < frames; i++)
        {
            double m = 0.5 * (block[2 * i] + block[2 * i + 1]);
            sum += block[2 * i] * block[2 * i] + block[2 * i + 1] * block[2 * i + 1];
            _mono[_filled++] = m;
            if (_filled == _windowFrames)
            {
                window = Analyse();
                _filled = 0;
                completed = true;
            }
        }
        double db = 10 * Math.Log10(Math.Max(sum / Math.Max(1, frames) / 2, 1e-20));
        if (!double.IsNaN(_lastBlockDb))
            _maxStep = Math.Max(_maxStep, Math.Abs(db - _lastBlockDb));
        _lastBlockDb = db;
        if (completed)
        {
            window = window with { MaxStepDb = _maxStep };
            _maxStep = 0;
        }
        return completed;
    }

    private Window Analyse()
    {
        Array.Clear(_re);
        Array.Clear(_im);
        double windowPower = 0;
        for (int i = 0; i < _windowFrames; i++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (_windowFrames - 1));
            _re[i] = _mono[i] * w;
            windowPower += w * w;
        }
        _fft.Forward(_re, _im);
        double total = 0, weighted = 0, centroid = 0;
        int peak = -1;
        double peakPower = 0;
        double binHz = (double)AudioFormat.SampleRate / FftSize;
        for (int k = 1; k <= FftSize / 2; k++)
        {
            double p = _re[k] * _re[k] + _im[k] * _im[k];
            double f = k * binHz;
            total += p;
            weighted += p * _aWeight[k];
            centroid += p * f;
            if (f >= _toneLow && f <= _toneHigh && p > peakPower)
            {
                peakPower = p;
                peak = k;
            }
        }
        // Parseval: Σ|X|² over the half spectrum ×2 = N_fft·Σ(x·w)² ≈ N_fft·Σw²·mean square.
        double laeq = 10 * Math.Log10(Math.Max(weighted * 2.0 / (FftSize * windowPower), 1e-20));
        double tone = double.NaN;
        if (peak > 1 && peak < FftSize / 2)
        {
            double a = Math.Log(_re[peak - 1] * _re[peak - 1] + _im[peak - 1] * _im[peak - 1] + 1e-30);
            double b = Math.Log(peakPower + 1e-30);
            double c = Math.Log(_re[peak + 1] * _re[peak + 1] + _im[peak + 1] * _im[peak + 1] + 1e-30);
            double offset = 0.5 * (a - c) / (a - 2 * b + c);
            tone = (peak + (double.IsFinite(offset) ? Math.Clamp(offset, -0.5, 0.5) : 0)) * binHz;
        }
        return new Window(laeq, total > 0 ? centroid / total : 0, tone, 0);
    }
}
