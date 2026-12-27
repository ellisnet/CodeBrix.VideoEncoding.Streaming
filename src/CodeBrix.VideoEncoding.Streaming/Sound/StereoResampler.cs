using System;
using System.Numerics;

namespace CodeBrix.VideoEncoding.Streaming.Sound;

/// <summary>
/// Changes the sample rate of stereo sound with a windowed-sinc filter. The result begins exactly where the input
/// begins, and is exactly as long.
/// </summary>
internal sealed class StereoResampler
{
    private const int BaseTaps = 32;
    private const int MostPhases = 1024;
    private const double KaiserBeta = 8;

    private readonly int fromRate;
    private readonly int toRate;
    private readonly int phases;
    private readonly int taps;
    private readonly float[] filter;

    private float[] left = new float[8192];
    private float[] right = new float[8192];
    private int count;
    private long inputTotal;
    private long outputTotal;
    private int remainder;
    private int skip;

    public StereoResampler(int fromRate, int toRate)
    {
        this.fromRate = fromRate;
        this.toRate = toRate;

        // Between the usual rates the positions repeat after few steps, and every one has its own exact filter.
        // An odd rate takes the nearest of many instead.
        int exact = toRate / Gcd(fromRate, toRate);
        phases = Math.Min(exact, MostPhases);

        double cutoff = Math.Min(1.0, (double)toRate / fromRate) * 0.94;
        taps = (int)Math.Ceiling(BaseTaps * Math.Max(1.0, (double)fromRate / toRate) / 8) * 8;
        filter = new float[(phases + 1) * taps];
        for (int phase = 0; phase <= phases; phase++) BuildFilter(phase, cutoff);

        // Silence before the first sample, so that the filter has its left half there too.
        count = (taps / 2) - 1;
    }

    /// <summary>Converts samples and appends what is finished.</summary>
    public void Process(ReadOnlySpan<float> stereo, StereoBuffer output)
    {
        Append(stereo);
        inputTotal += stereo.Length / 2;
        Produce(output, long.MaxValue);
    }

    /// <summary>Appends the rest. Nothing may follow.</summary>
    public void Finish(StereoBuffer output)
    {
        Append(new float[taps * 2]);
        Produce(output, ((inputTotal * toRate) + fromRate - 1) / fromRate);
    }

    private void Append(ReadOnlySpan<float> stereo)
    {
        int added = stereo.Length / 2;
        if (count + added > left.Length)
        {
            Array.Resize(ref left, Math.Max(left.Length * 2, count + added));
            Array.Resize(ref right, left.Length);
        }

        for (int i = 0; i < added; i++)
        {
            left[count + i] = stereo[2 * i];
            right[count + i] = stereo[(2 * i) + 1];
        }

        count += added;
    }

    private void Produce(StereoBuffer output, long limit)
    {
        int position = skip;
        while (position + taps <= count && outputTotal < limit)
        {
            int phase = (int)((((long)remainder * phases) + (toRate / 2)) / toRate);
            ReadOnlySpan<float> weights = filter.AsSpan(phase * taps, taps);
            Span<float> sample = output.Extend(1);
            sample[0] = Dot(left.AsSpan(position, taps), weights);
            sample[1] = Dot(right.AsSpan(position, taps), weights);
            outputTotal++;

            remainder += fromRate;
            position += remainder / toRate;
            remainder %= toRate;
        }

        // When the rate falls, the next position can lie beyond what has arrived.
        int used = Math.Min(position, count);
        left.AsSpan(used, count - used).CopyTo(left);
        right.AsSpan(used, count - used).CopyTo(right);
        count -= used;
        skip = position - used;
    }

    private static float Dot(ReadOnlySpan<float> samples, ReadOnlySpan<float> weights)
    {
        Vector<float> sum = Vector<float>.Zero;
        int step = Vector<float>.Count;
        int x = 0;
        for (; x <= weights.Length - step; x += step) sum += new Vector<float>(samples[x..]) * new Vector<float>(weights[x..]);
        float result = Vector.Sum(sum);
        for (; x < weights.Length; x++) result += samples[x] * weights[x];
        return result;
    }

    private void BuildFilter(int phase, double cutoff)
    {
        Span<float> weights = filter.AsSpan(phase * taps, taps);
        double centre = (taps / 2) - 1 + ((double)phase / phases);
        double half = taps / 2.0;
        double sum = 0;
        Span<double> exact = stackalloc double[taps];
        for (int i = 0; i < taps; i++)
        {
            double distance = i - centre;
            double window = Math.Abs(distance) >= half ? 0 : Bessel(KaiserBeta * Math.Sqrt(1 - (distance * distance / (half * half)))) / Bessel(KaiserBeta);
            double angle = Math.PI * distance * cutoff;
            exact[i] = window * (Math.Abs(angle) < 1e-9 ? 1 : Math.Sin(angle) / angle);
            sum += exact[i];
        }

        for (int i = 0; i < taps; i++) weights[i] = (float)(exact[i] / sum);
    }

    // The modified Bessel function of order zero, which the Kaiser window is made of.
    private static double Bessel(double x)
    {
        double sum = 1;
        double term = 1;
        for (int k = 1; k < 40; k++)
        {
            term *= x / (2 * k) * (x / (2 * k));
            sum += term;
        }

        return sum;
    }

    private static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
}
