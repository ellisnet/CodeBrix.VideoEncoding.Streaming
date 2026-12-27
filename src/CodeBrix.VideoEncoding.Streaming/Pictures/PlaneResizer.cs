using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>
/// Scales a plane of samples: with a three-lobed Lanczos filter to make it smaller, in straight lines between samples
/// to make it larger. Built to keep up with the largest pictures in real time.
/// </summary>
/// <remarks>One thread at a time.</remarks>
internal sealed class PlaneResizer
{
    private readonly Axis horizontal;
    private readonly Axis vertical;
    private readonly float[] row;

    public PlaneResizer(int sourceWidth, int sourceHeight, int width, int height)
    {
        SourceWidth = sourceWidth;
        SourceHeight = sourceHeight;
        Width = width;
        Height = height;
        horizontal = new Axis(sourceWidth, width);
        vertical = new Axis(sourceHeight, height);

        // Filters reach over both ends of a row, which is continued there with its outermost samples.
        row = new float[sourceWidth + (2 * horizontal.Taps)];
    }

    public int SourceWidth { get; }

    public int SourceHeight { get; }

    public int Width { get; }

    public int Height { get; }

    public bool IsIdentity => SourceWidth == Width && SourceHeight == Height;

    /// <summary>Scales a plane.</summary>
    /// <param name="source">The samples.</param>
    /// <param name="sourceStride">The bytes from one row of the source to the next.</param>
    /// <param name="target">The result, tightly packed.</param>
    /// <param name="maximum">The highest value a sample can have.</param>
    public void Resize<T>(ReadOnlySpan<byte> source, int sourceStride, Span<byte> target, int maximum)
        where T : unmanaged, IBinaryInteger<T>
    {
        Span<T> samples = MemoryMarshal.Cast<byte, T>(target);
        int margin = horizontal.Taps;
        Span<float> middle = row.AsSpan(margin, SourceWidth);
        for (int y = 0; y < Height; y++)
        {
            middle.Clear();
            ReadOnlySpan<float> weights = vertical.WeightsOf(y);
            int first = vertical.First[y];
            for (int tap = 0; tap < weights.Length; tap++)
            {
                if (weights[tap] == 0) continue;
                int from = Math.Clamp(first + tap, 0, SourceHeight - 1);
                AddWeighted(MemoryMarshal.Cast<byte, T>(source[(from * sourceStride)..])[..SourceWidth], weights[tap], middle);
            }

            row.AsSpan(0, margin).Fill(middle[0]);
            row.AsSpan(margin + SourceWidth).Fill(middle[^1]);

            Span<T> result = samples.Slice(y * Width, Width);
            for (int x = 0; x < result.Length; x++)
            {
                float value = Dot(row.AsSpan(margin + horizontal.First[x], margin), horizontal.WeightsOf(x));
                result[x] = T.CreateTruncating((int)Math.Clamp(value + 0.5f, 0, maximum));
            }
        }
    }

    private static void AddWeighted<T>(ReadOnlySpan<T> source, float weight, Span<float> sum)
        where T : unmanaged, IBinaryInteger<T>
    {
        int part = Vector<float>.Count;
        int step = 2 * part;
        int x = 0;
        if (typeof(T) == typeof(byte))
        {
            ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(source);
            for (; x <= bytes.Length - (2 * step); x += 2 * step)
            {
                Vector.Widen(new Vector<byte>(bytes[x..]), out Vector<ushort> low, out Vector<ushort> high);
                Add(low, weight, sum.Slice(x, step));
                Add(high, weight, sum.Slice(x + step, step));
            }
        }
        else
        {
            ReadOnlySpan<ushort> words = MemoryMarshal.Cast<T, ushort>(source);
            for (; x <= words.Length - step; x += step) Add(new Vector<ushort>(words[x..]), weight, sum.Slice(x, step));
        }

        for (; x < source.Length; x++) sum[x] += int.CreateTruncating(source[x]) * weight;
    }

    private static void Add(Vector<ushort> samples, float weight, Span<float> sum)
    {
        int part = Vector<float>.Count;
        Vector.Widen(samples, out Vector<uint> low, out Vector<uint> high);
        (new Vector<float>(sum) + (Vector.ConvertToSingle(Vector.AsVectorInt32(low)) * weight)).CopyTo(sum);
        Span<float> second = sum[part..];
        (new Vector<float>(second) + (Vector.ConvertToSingle(Vector.AsVectorInt32(high)) * weight)).CopyTo(second);
    }

    private static float Dot(ReadOnlySpan<float> samples, ReadOnlySpan<float> weights)
    {
        Vector<float> sum = Vector<float>.Zero;
        for (int x = 0; x < weights.Length; x += Vector<float>.Count) sum += new Vector<float>(samples[x..]) * new Vector<float>(weights[x..]);
        return Vector.Sum(sum);
    }

    /// <summary>For every sample of the result: the first sample of the source it is made of, and the weight of each.</summary>
    private sealed class Axis
    {
        private readonly float[] weights;

        public Axis(int from, int to)
        {
            double step = (double)from / to;
            bool isSmaller = to < from;
            double reach = isSmaller ? 3 * step : 1;
            int needed = ((int)Math.Ceiling(reach) * 2) + 1;

            // A whole number of vectors, so that the sums need no loop for the rest.
            Taps = (needed + Vector<float>.Count - 1) / Vector<float>.Count * Vector<float>.Count;
            First = new int[to];
            weights = new float[to * Taps];
            Span<double> exact = new double[Taps];
            for (int i = 0; i < to; i++)
            {
                double centre = ((i + 0.5) * step) - 0.5;
                int first = Math.Clamp((int)Math.Floor(centre - reach) + 1, -Taps, from);
                double sum = 0;
                for (int tap = 0; tap < Taps; tap++)
                {
                    double distance = Math.Abs(first + tap - centre);
                    exact[tap] = isSmaller ? Lanczos(distance / step) : Math.Max(0, 1 - distance);
                    sum += exact[tap];
                }

                First[i] = first;
                for (int tap = 0; tap < Taps; tap++) weights[(i * Taps) + tap] = (float)(exact[tap] / sum);
            }
        }

        public int Taps { get; }

        public int[] First { get; }

        public ReadOnlySpan<float> WeightsOf(int index) => weights.AsSpan(index * Taps, Taps);

        private static double Lanczos(double x)
        {
            if (x < 1e-9) return 1;
            if (x >= 3) return 0;
            double angle = Math.PI * x;
            return 3 * Math.Sin(angle) * Math.Sin(angle / 3) / (angle * angle);
        }
    }
}
