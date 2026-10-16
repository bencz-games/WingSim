using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace WingSim.Core.Mathematics;

/// <summary>
/// In-place radix-2 complex FFT (iterative Cooley–Tukey with bit reversal) on split real/imaginary spans, and
/// the 2-D transform of a square grid by rows and columns. Allocation-free after construction: twiddles and
/// the bit-reversal table are precomputed for one size, the twiddles stage by stage in order, and the butterflies run
/// <see cref="Vector{T}"/> lanes at a time (AVX2, NEON) with the scalar loop's arithmetic, so both give the same bits.
/// Used for the ocean wave field (Tessendorf 2001) and the audio path filters (overlap-save convolution).
/// <para>Sign convention: <see cref="Inverse"/> computes x[n] = Σ_k X[k] e^{+2πi kn/N} without the 1/N factor
/// (a sum of modes with given amplitudes); <see cref="Forward"/> uses e^{−2πi kn/N}.</para>
/// </summary>
public sealed class Fft
{
    private readonly int _n;
    private readonly int[] _reverse;
    // Twiddles stage by stage, contiguous: stage of size s (half h = s/2) at offset h − 1, entries k = 0 … h − 1 hold
    // cos(2πk/s) and ±sin(2πk/s) (the same values as cos/sin(2π·k·(N/s)/N)), so a butterfly loop reads them in order and
    // the vector loop loads them as vectors. Forward and inverse keep their own sine table (a sign flip is exact).
    private readonly double[] _cos, _sinForward, _sinInverse;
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
        var cos = new double[n / 2];
        var sin = new double[n / 2];
        for (int k = 0; k < n / 2; k++)
        {
            cos[k] = Math.Cos(2 * Math.PI * k / n);
            sin[k] = Math.Sin(2 * Math.PI * k / n);
        }
        _cos = new double[n - 1];
        _sinForward = new double[n - 1];
        _sinInverse = new double[n - 1];
        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1, step = n / size;
            for (int k = 0; k < half; k++)
            {
                _cos[half - 1 + k] = cos[k * step];
                _sinForward[half - 1 + k] = -sin[k * step];
                _sinInverse[half - 1 + k] = sin[k * step];
            }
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
        if (re.Length < n || im.Length < n)
            throw new ArgumentException($"The transform needs {n} samples.");
        ref double r = ref MemoryMarshal.GetReference(re);
        ref double m = ref MemoryMarshal.GetReference(im);
        ref int rev = ref MemoryMarshal.GetArrayDataReference(_reverse);
        for (int i = 0; i < n; i++)
        {
            int j = Unsafe.Add(ref rev, i);
            if (j > i)
            {
                (Unsafe.Add(ref r, i), Unsafe.Add(ref r, j)) = (Unsafe.Add(ref r, j), Unsafe.Add(ref r, i));
                (Unsafe.Add(ref m, i), Unsafe.Add(ref m, j)) = (Unsafe.Add(ref m, j), Unsafe.Add(ref m, i));
            }
        }
        ref double cos = ref MemoryMarshal.GetArrayDataReference(_cos);
        ref double sin = ref MemoryMarshal.GetArrayDataReference(sign < 0 ? _sinForward : _sinInverse);
        int lanes = Vector<double>.Count;
        for (int size = 2; size <= n; size <<= 1)
        {
            int half = size >> 1;
            ref double wc = ref Unsafe.Add(ref cos, half - 1);
            ref double ws = ref Unsafe.Add(ref sin, half - 1);
            // The same operations in the same order lane by lane, so the vector path gives the scalar path's bits.
            bool vector = Vector.IsHardwareAccelerated && half >= lanes;
            for (int start = 0; start < n; start += size)
            {
                ref double ra = ref Unsafe.Add(ref r, start);
                ref double ia = ref Unsafe.Add(ref m, start);
                ref double rb = ref Unsafe.Add(ref ra, half);
                ref double ib = ref Unsafe.Add(ref ia, half);
                int k = 0;
                if (vector)
                {
                    for (; k <= half - lanes; k += lanes)
                    {
                        var wr = Vector.LoadUnsafe(ref wc, (nuint)k);
                        var wi = Vector.LoadUnsafe(ref ws, (nuint)k);
                        var br = Vector.LoadUnsafe(ref rb, (nuint)k);
                        var bi = Vector.LoadUnsafe(ref ib, (nuint)k);
                        var ar = Vector.LoadUnsafe(ref ra, (nuint)k);
                        var ai = Vector.LoadUnsafe(ref ia, (nuint)k);
                        var tr = br * wr - bi * wi;
                        var ti = br * wi + bi * wr;
                        (ar - tr).StoreUnsafe(ref rb, (nuint)k);
                        (ai - ti).StoreUnsafe(ref ib, (nuint)k);
                        (ar + tr).StoreUnsafe(ref ra, (nuint)k);
                        (ai + ti).StoreUnsafe(ref ia, (nuint)k);
                    }
                }
                for (; k < half; k++)
                {
                    double wr = Unsafe.Add(ref wc, k), wi = Unsafe.Add(ref ws, k);
                    double br = Unsafe.Add(ref rb, k), bi = Unsafe.Add(ref ib, k);
                    double tr = br * wr - bi * wi;
                    double ti = br * wi + bi * wr;
                    Unsafe.Add(ref rb, k) = Unsafe.Add(ref ra, k) - tr;
                    Unsafe.Add(ref ib, k) = Unsafe.Add(ref ia, k) - ti;
                    Unsafe.Add(ref ra, k) += tr;
                    Unsafe.Add(ref ia, k) += ti;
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
