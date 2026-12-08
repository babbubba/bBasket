namespace bBasket.Infrastructure.Imaging;

/// <summary>
/// A 3×3 projective transform in double precision, row-major: (x', y', w') = M · (x, y, 1), point = (x'/w', y'/w').
/// Managed on purpose (ADR-37): the coordinate chain must be exact, deterministic and independent of the native library.
/// </summary>
public sealed class Homography : IEquatable<Homography>
{
    private readonly double[] m;

    private Homography(double[] values) => m = values;

    public static Homography Identity { get; } = new([1, 0, 0, 0, 1, 0, 0, 0, 1]);

    /// <summary>Row-major copy of the nine coefficients, normalized so that the last one is 1 when it is not zero.</summary>
    public double[] ToArray() => (double[])m.Clone();

    public double this[int row, int column] => m[row * 3 + column];

    public static Homography FromArray(IReadOnlyList<double> values)
    {
        if (values.Count != 9 || values.Any(value => !double.IsFinite(value)))
            throw new ArgumentException("A homography needs nine finite coefficients.", nameof(values));
        return Normalize(values.ToArray());
    }

    public static Homography Translation(double dx, double dy) => new([1, 0, dx, 0, 1, dy, 0, 0, 1]);

    public static Homography Scale(double sx, double sy) => new([sx, 0, 0, 0, sy, 0, 0, 0, 1]);

    /// <summary>Maps the unit square of a <paramref name="width"/>×<paramref name="height"/> image to its pixel space.</summary>
    public static Homography UnitToPixels(int width, int height) => Scale(width, height);

    /// <summary><c>this · other</c>: applies <paramref name="other"/> first, then this transform.</summary>
    public Homography Then(Homography next) => next.Multiply(this);

    public Homography Multiply(Homography other)
    {
        var result = new double[9];
        for (var row = 0; row < 3; row++)
        for (var column = 0; column < 3; column++)
            result[row * 3 + column] = m[row * 3] * other.m[column] + m[row * 3 + 1] * other.m[3 + column] +
                                       m[row * 3 + 2] * other.m[6 + column];
        return Normalize(result);
    }

    public Homography Inverse()
    {
        var a = m;
        var c00 = a[4] * a[8] - a[5] * a[7];
        var c01 = a[5] * a[6] - a[3] * a[8];
        var c02 = a[3] * a[7] - a[4] * a[6];
        var determinant = a[0] * c00 + a[1] * c01 + a[2] * c02;
        if (!double.IsFinite(determinant) || Math.Abs(determinant) < 1e-12)
            throw new InvalidOperationException("The homography is not invertible.");
        var inverse = new[]
        {
            c00, a[2] * a[7] - a[1] * a[8], a[1] * a[5] - a[2] * a[4],
            c01, a[0] * a[8] - a[2] * a[6], a[2] * a[3] - a[0] * a[5],
            c02, a[1] * a[6] - a[0] * a[7], a[0] * a[4] - a[1] * a[3]
        };
        for (var index = 0; index < 9; index++) inverse[index] /= determinant;
        return Normalize(inverse);
    }

    /// <summary>The homogeneous denominator at (x, y); a valid mapping keeps it strictly positive over the mapped region.</summary>
    public double Denominator(double x, double y) => m[6] * x + m[7] * y + m[8];

    public (double X, double Y) Map(double x, double y)
    {
        var w = Denominator(x, y);
        return ((m[0] * x + m[1] * y + m[2]) / w, (m[3] * x + m[4] * y + m[5]) / w);
    }

    /// <summary>Largest singular value of the Jacobian at (x, y): the largest local linear scale factor of the mapping there.</summary>
    public double LocalScale(double x, double y)
    {
        var w = Denominator(x, y);
        var u = m[0] * x + m[1] * y + m[2];
        var v = m[3] * x + m[4] * y + m[5];
        var a = (m[0] * w - m[6] * u) / (w * w);
        var b = (m[1] * w - m[7] * u) / (w * w);
        var c = (m[3] * w - m[6] * v) / (w * w);
        var d = (m[4] * w - m[7] * v) / (w * w);
        // Singular values of [[a, b], [c, d]]: sqrt of the eigenvalues of JᵀJ.
        var p = a * a + b * b + c * c + d * d;
        var q = a * d - b * c;
        var root = Math.Sqrt(Math.Max(0, p * p / 4 - q * q));
        return Math.Sqrt(p / 2 + root);
    }

    /// <summary>
    /// The transform that maps the four <paramref name="source"/> points onto the four <paramref name="target"/> points
    /// (direct linear solve with partial pivoting). Throws when the points are degenerate.
    /// </summary>
    public static Homography FromQuad(IReadOnlyList<(double X, double Y)> source, IReadOnlyList<(double X, double Y)> target)
    {
        if (source.Count != 4 || target.Count != 4) throw new ArgumentException("Four point pairs are required.");
        var a = new double[8, 9];
        for (var i = 0; i < 4; i++)
        {
            var (x, y) = source[i];
            var (u, v) = target[i];
            a[2 * i, 0] = x; a[2 * i, 1] = y; a[2 * i, 2] = 1; a[2 * i, 6] = -u * x; a[2 * i, 7] = -u * y; a[2 * i, 8] = u;
            a[2 * i + 1, 3] = x; a[2 * i + 1, 4] = y; a[2 * i + 1, 5] = 1; a[2 * i + 1, 6] = -v * x; a[2 * i + 1, 7] = -v * y;
            a[2 * i + 1, 8] = v;
        }
        for (var column = 0; column < 8; column++)
        {
            var pivot = column;
            for (var row = column + 1; row < 8; row++)
                if (Math.Abs(a[row, column]) > Math.Abs(a[pivot, column])) pivot = row;
            if (Math.Abs(a[pivot, column]) < 1e-12) throw new InvalidOperationException("Degenerate quadrilateral.");
            if (pivot != column)
                for (var k = 0; k < 9; k++) (a[column, k], a[pivot, k]) = (a[pivot, k], a[column, k]);
            for (var row = 0; row < 8; row++)
            {
                if (row == column) continue;
                var factor = a[row, column] / a[column, column];
                if (factor == 0) continue;
                for (var k = column; k < 9; k++) a[row, k] -= factor * a[column, k];
            }
        }
        var values = new double[9];
        for (var i = 0; i < 8; i++) values[i] = a[i, 8] / a[i, i];
        values[8] = 1;
        if (values.Any(value => !double.IsFinite(value))) throw new InvalidOperationException("Degenerate quadrilateral.");
        return new Homography(values);
    }

    private static Homography Normalize(double[] values)
    {
        if (Math.Abs(values[8]) > 1e-15)
        {
            var scale = values[8];
            for (var index = 0; index < 9; index++) values[index] /= scale;
        }
        return new Homography(values);
    }

    public bool Equals(Homography? other) => other is not null && m.AsSpan().SequenceEqual(other.m);

    public override bool Equals(object? obj) => Equals(obj as Homography);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var value in m) hash.Add(value);
        return hash.ToHashCode();
    }
}
