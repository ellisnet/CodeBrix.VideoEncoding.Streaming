using System;

namespace CodeBrix.VideoEncoding.Streaming.Sound;

/// <summary>Interleaved stereo samples, first in, first out. Grows when it must.</summary>
internal sealed class StereoBuffer
{
    private float[] samples = new float[8192];
    private int start;

    /// <summary>How many samples per channel it holds.</summary>
    public int Count { get; private set; }

    /// <summary>What it holds, oldest first; valid until the next change.</summary>
    public ReadOnlySpan<float> Content => samples.AsSpan(start * 2, Count * 2);

    public void Write(ReadOnlySpan<float> stereo) => stereo.CopyTo(Extend(stereo.Length / 2));

    /// <summary>Adds room for samples and returns it to be filled.</summary>
    public Span<float> Extend(int count)
    {
        if ((start + Count + count) * 2 > samples.Length)
        {
            float[] target = (Count + count) * 2 > samples.Length ? new float[Math.Max(samples.Length * 2, (Count + count) * 2)] : samples;
            Content.CopyTo(target);
            samples = target;
            start = 0;
        }

        Span<float> room = samples.AsSpan((start + Count) * 2, count * 2);
        Count += count;
        return room;
    }

    public void Remove(int count)
    {
        start += count;
        Count -= count;
        if (Count == 0) start = 0;
    }

    public void Clear() => Remove(Count);
}
