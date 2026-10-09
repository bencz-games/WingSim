namespace WingSim.Aircraft.Structures;

/// <summary>
/// Small dense symmetric linear algebra on row-major <c>n×n</c> spans (n ≈ 30 for a 10-element beam).
/// Everything works in caller-provided buffers so that modal rebuilds during flight (fuel burn) do not
/// allocate. Algorithms: Cholesky factorisation and cyclic Jacobi rotations for the symmetric
/// eigenproblem (Golub &amp; Van Loan, <i>Matrix Computations</i>, §4.2 and §8.5). Jacobi is slower than
/// tred2/tql2 but simpler, unconditionally convergent and accurate to machine precision on the small
/// matrices used here (~0.1 ms for 30×30).
/// </summary>
internal static class DenseLinearAlgebra
{
    /// <summary>In-place lower Cholesky factor <c>A = L·Lᵀ</c> (upper triangle zeroed). False if not positive definite.</summary>
    public static bool Cholesky(Span<double> a, int n)
    {
        for (int j = 0; j < n; j++)
        {
            double d = a[j * n + j];
            for (int k = 0; k < j; k++)
                d -= a[j * n + k] * a[j * n + k];
            if (!(d > 0))
                return false;
            double ljj = Math.Sqrt(d);
            a[j * n + j] = ljj;
            for (int i = j + 1; i < n; i++)
            {
                double s = a[i * n + j];
                for (int k = 0; k < j; k++)
                    s -= a[i * n + k] * a[j * n + k];
                a[i * n + j] = s / ljj;
            }
            for (int i = 0; i < j; i++)
                a[i * n + j] = 0;
        }
        return true;
    }

    /// <summary>Solves <c>L·y = b</c> in place (forward substitution), L lower triangular.</summary>
    public static void ForwardSubstitute(ReadOnlySpan<double> l, int n, Span<double> b)
    {
        for (int i = 0; i < n; i++)
        {
            double s = b[i];
            for (int k = 0; k < i; k++)
                s -= l[i * n + k] * b[k];
            b[i] = s / l[i * n + i];
        }
    }

    /// <summary>Solves <c>Lᵀ·x = y</c> in place (back substitution), L lower triangular.</summary>
    public static void BackSubstituteTransposed(ReadOnlySpan<double> l, int n, Span<double> y)
    {
        for (int i = n - 1; i >= 0; i--)
        {
            double s = y[i];
            for (int k = i + 1; k < n; k++)
                s -= l[k * n + i] * y[k];
            y[i] = s / l[i * n + i];
        }
    }

    /// <summary>
    /// Symmetric eigen-decomposition by cyclic Jacobi rotations. <paramref name="a"/> is destroyed (its
    /// diagonal ends up holding the eigenvalues, also copied to <paramref name="values"/>);
    /// <paramref name="vectors"/> receives the orthonormal eigenvectors as columns (row-major n×n).
    /// Deterministic: the sweep order is fixed.
    /// </summary>
    public static void JacobiEigen(Span<double> a, int n, Span<double> vectors, Span<double> values)
    {
        vectors[..(n * n)].Clear();
        for (int i = 0; i < n; i++)
            vectors[i * n + i] = 1;

        double scale = 0;
        for (int i = 0; i < n * n; i++)
            scale += a[i] * a[i];
        double tolerance = 1e-30 * scale;

        for (int sweep = 0; sweep < 100; sweep++)
        {
            double off = 0;
            for (int p = 0; p < n; p++)
            {
                for (int q = p + 1; q < n; q++)
                    off += a[p * n + q] * a[p * n + q];
            }
            if (off <= tolerance)
                break;

            for (int p = 0; p < n - 1; p++)
            {
                for (int q = p + 1; q < n; q++)
                {
                    double apq = a[p * n + q];
                    if (apq == 0)
                        continue;
                    double app = a[p * n + p], aqq = a[q * n + q];
                    double theta = (aqq - app) / (2 * apq);
                    double t = Math.Sign(theta) / (Math.Abs(theta) + Math.Sqrt(theta * theta + 1));
                    if (theta == 0)
                        t = 1;
                    double c = 1 / Math.Sqrt(t * t + 1);
                    double s = t * c;

                    for (int k = 0; k < n; k++)
                    {
                        double akp = a[k * n + p], akq = a[k * n + q];
                        a[k * n + p] = c * akp - s * akq;
                        a[k * n + q] = s * akp + c * akq;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double apk = a[p * n + k], aqk = a[q * n + k];
                        a[p * n + k] = c * apk - s * aqk;
                        a[q * n + k] = s * apk + c * aqk;
                    }
                    for (int k = 0; k < n; k++)
                    {
                        double vkp = vectors[k * n + p], vkq = vectors[k * n + q];
                        vectors[k * n + p] = c * vkp - s * vkq;
                        vectors[k * n + q] = s * vkp + c * vkq;
                    }
                }
            }
        }

        for (int i = 0; i < n; i++)
            values[i] = a[i * n + i];
    }
}
