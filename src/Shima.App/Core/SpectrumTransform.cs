using System.Numerics;

namespace Shima.Core;

/// <summary>Fixed-size transform shared by the compact bars and the rose dial.</summary>
internal static class SpectrumTransform
{
    internal const int Size = 1024;

    private static readonly double[] Window = new double[Size];
    private static readonly int[] Reverse = new int[Size];
    private static readonly double[] Cos = new double[Size];
    private static readonly double[] Sin = new double[Size];

    static SpectrumTransform()
    {
        for (var i = 0; i < Size; i++)
        {
            Window[i] = 0.5 * (1 - Math.Cos(2 * Math.PI * i / (Size - 1)));
            Reverse[i] = (Reverse[i >> 1] >> 1) | ((i & 1) * (Size >> 1));
        }

        // Stage h owns [h, 2h). Use the original recurrence, including its rounding.
        for (var h = 1; h < Size; h *= 2)
        {
            var angle = -2 * Math.PI / (2 * h);
            var cos = Math.Cos(angle);
            var sin = Math.Sin(angle);
            double re = 1, im = 0;
            for (var j = 0; j < h; j++)
            {
                Cos[h + j] = re;
                Sin[h + j] = im;
                (re, im) = (re * cos - im * sin, re * sin + im * cos);
            }
        }
    }

    // The capture thread owns three distinct, fixed-size buffers. No state is shared across frames.
    internal static void Apply(double[] samples, double[] re, double[] im)
    {
        // Fuse bit reversal, Hann window and the first (real-only) butterfly.
        for (var i = 0; i < Size; i += 2)
        {
            var a = Reverse[i];
            var b = a + Size / 2;
            var x = samples[a] * Window[a];
            var y = samples[b] * Window[b];
            re[i] = x + y;
            re[i + 1] = x - y;
        }
        Array.Clear(im);
        for (var h = 2; h < Size; h *= 2)
        {
            for (var offset = 0; offset < Size; offset += 2 * h)
            {
                var j = 0;
                if (Vector.IsHardwareAccelerated)
                {
                    // Each lane reads and writes a disjoint pair. Short stages use the scalar loop.
                    for (; j <= h - Vector<double>.Count; j += Vector<double>.Count)
                    {
                        var a = offset + j;
                        var b = a + h;
                        var cos = new Vector<double>(Cos, h + j);
                        var sin = new Vector<double>(Sin, h + j);
                        var ar = new Vector<double>(re, a);
                        var ai = new Vector<double>(im, a);
                        var br = new Vector<double>(re, b);
                        var bi = new Vector<double>(im, b);
                        var x = br * cos - bi * sin;
                        var y = br * sin + bi * cos;
                        (ar - x).CopyTo(re, b);
                        (ai - y).CopyTo(im, b);
                        (ar + x).CopyTo(re, a);
                        (ai + y).CopyTo(im, a);
                    }
                }
                for (; j < h; j++)
                {
                    var a = offset + j;
                    var b = a + h;
                    var cos = Cos[h + j];
                    var sin = Sin[h + j];
                    var x = re[b] * cos - im[b] * sin;
                    var y = re[b] * sin + im[b] * cos;
                    re[b] = re[a] - x;
                    im[b] = im[a] - y;
                    re[a] += x;
                    im[a] += y;
                }
            }
        }
    }
}
