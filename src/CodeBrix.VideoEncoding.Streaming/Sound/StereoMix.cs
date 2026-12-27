using System;

namespace CodeBrix.VideoEncoding.Streaming.Sound;

/// <summary>Mixes sound of one to eight channels down to two.</summary>
internal sealed class StereoMix
{
    private const float Middle = 0.7071f;

    // Where each channel goes: L and R alone, C to both, l and r = beside or behind the listener, c = behind in the
    // middle, X = low frequencies, which two ordinary loudspeakers do better without.
    private static readonly string[] VorbisOrder = { "C", "LR", "LCR", "LRlr", "LCRlr", "LCRlrX", "LCRlrcX", "LCRlrlrX" };
    private static readonly string[] FlacOrder = { "C", "LR", "LRC", "LRlr", "LRClr", "LRCXlr", "LRCXclr", "LRCXlrlr" };

    private readonly float[] left;
    private readonly float[] right;

    /// <summary>Creates a mix.</summary>
    /// <param name="channels">1 to 8.</param>
    /// <param name="isFlac">True for the channel order of FLAC, false for that of Vorbis and Opus.</param>
    public StereoMix(int channels, bool isFlac)
    {
        if (channels < 1 || channels > 8) throw new NotSupportedException($"Sound with {channels} channels cannot be streamed.");

        Channels = channels;
        left = new float[channels];
        right = new float[channels];
        string order = (isFlac ? FlacOrder : VorbisOrder)[channels - 1];
        float sum = 0;
        for (int c = 0; c < channels; c++)
        {
            (left[c], right[c]) = order[c] switch
            {
                'L' => (1f, 0f),
                'R' => (0f, 1f),
                'C' => channels == 1 ? (1f, 1f) : (Middle, Middle),
                'l' => (Middle, 0f),
                'r' => (0f, Middle),
                'c' => (0.5f, 0.5f),
                _ => (0f, 0f),
            };
            sum += left[c];
        }

        // Loud in all channels at once must not become too loud in two.
        for (int c = 0; c < channels; c++)
        {
            left[c] /= sum;
            right[c] /= sum;
        }
    }

    public int Channels { get; }

    /// <summary>Mixes interleaved samples to interleaved stereo.</summary>
    public void Mix(ReadOnlySpan<float> source, Span<float> stereo)
    {
        if (Channels == 2)
        {
            source.CopyTo(stereo);
            return;
        }

        int frames = source.Length / Channels;
        for (int i = 0; i < frames; i++)
        {
            float l = 0;
            float r = 0;
            for (int c = 0; c < left.Length; c++)
            {
                float sample = source[(i * left.Length) + c];
                l += sample * left[c];
                r += sample * right[c];
            }

            stereo[2 * i] = l;
            stereo[(2 * i) + 1] = r;
        }
    }
}
