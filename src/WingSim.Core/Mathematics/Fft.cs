using System.Numerics;

namespace WingSim.Core.Mathematics;

/// <summary>
/// In-place radix-2 complex FFT (iterative Cooley–Tukey with bit reversal) on split real/imaginary spans, and
/// the 2-D transform of a square grid by rows and columns. Allocation-free after construction: twiddles and
/// the bit-reversal table are precomputed for one size. Used for the ocean wave field (Tessendorf 2001).
/// <para>Sign convention: <see cref="Inverse"/> computes x[n] = Σ_k X[k] e^{+2πi kn/N} without the 1/N factor
/// (a sum of modes with given amplitudes); <see cref="Forward"/> uses e^{−2πi kn/N}.</para>
/// </summary>
public sealed class Fft
{
    private readonly int _n;
    private readonly int[] _reverse;
    private readonly double[] _cos, _sin;
    private readonly double[] _columnRe, _columnIm;

    /// <summary>Precomputes twiddles and the bit-reversal table for transforms of size <paramref name="n"/> (a power of two).</summary>
    public Fft(int n)
    {
        if (n < 2 || (n & (n - 1)) != 0)
            throw new ArgumentException("FFT size must be a power of two ≥ 2.", nameof(n));
        _n = n;
        int bits = BitOperations.Log2((uint)n);
        _reverse = new int[n];
        for (int i = 0; i < n; i++)
            _reverse[i] = (int)(ReverseBits((uint)i) >> (32 - bits));
        _cos = new double[n / 2];
        _sin = new double[n / 2];
        for (int k = 0; k < n / 2; k++)
        {
            _cos[k] = Math.Cos(2 * Math.PI * k / n);
            _sin[k] = Math.Sin(2 * Math.PI * k / n);
        }
        _columnRe = new double[n];
        _columnIm = new double[n];
    }

    /// <summary>Transform length N.</summary>
    public int Size => _n;

    /// <summary>In-place forward transform (e^{−2πi kn/N}) of N complex samples.</summary>
    public void Forward(Span<double> re, Span<double> im) => Transform(re, im, -1);

    /// <summary>In-place inverse transform (e^{+2πi kn/N}, no 1/N factor) of N complex samples.</summary>
    public void Inverse(Span<double> re, Span<double> im) => Transform(re, im, +1);

    /// <summary>2-D inverse transform of an N × N row-major grid (rows, then columns).</summary>
    public void Inverse2D(Span<double> re, Span<double> im)
    {
        for (int row = 0; row < _n; row++)
            Transform(re.Slice(row * _n, _n), im.Slice(row * _n, _n), +1);
        for (int col = 0; col < _n; col++)
        {
            for (int row = 0; row < _n; row++)
            {
                _columnRe[row] = re[row * _n + col];
                _columnIm[row] = im[row * _n + col];
            }
            Transform(_columnRe, _columnIm, +1);
            for (int row = 0; row < _n; row++)
            {
                re[row * _n + col] = _columnRe[row];
                im[row * _n + col] = _columnIm[row];
            }
        }
    }

    private void Transform(Span<double> re, Span<double> im, int sign)
    {
        int n = _n;
        for (int i = 0; i < n; i++)
        {
            int j = _reverse[i];
            if (j > i)
            {
                (re[i], re[j]) = (re[j], re[i]);
                (im[i], im[j]) = (im[j], im[i]);
            }
        }
        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1, step = n / size;
            for (int start = 0; start < n; start += size)
            {
                for (int k = 0; k < half; k++)
                {
                    double wr = _cos[k * step], wi = sign * _sin[k * step];
                    int a = start + k, b = a + half;
                    double tr = re[b] * wr - im[b] * wi;
                    double ti = re[b] * wi + im[b] * wr;
                    re[b] = re[a] - tr;
                    im[b] = im[a] - ti;
                    re[a] += tr;
                    im[a] += ti;
                }
            }
        }
    }

    private static uint ReverseBits(uint v)
    {
        v = ((v >> 1) & 0x55555555u) | ((v & 0x55555555u) << 1);
        v = ((v >> 2) & 0x33333333u) | ((v & 0x33333333u) << 2);
        v = ((v >> 4) & 0x0F0F0F0Fu) | ((v & 0x0F0F0F0Fu) << 4);
        v = ((v >> 8) & 0x00FF00FFu) | ((v & 0x00FF00FFu) << 8);
        return (v >> 16) | (v << 16);
    }
}
