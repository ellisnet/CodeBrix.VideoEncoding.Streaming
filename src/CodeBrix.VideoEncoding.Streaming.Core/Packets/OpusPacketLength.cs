using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Packets;

/// <summary>Reads how much sound an Opus packet holds from its first bytes (RFC 6716 section 3.1).</summary>
internal static class OpusPacketLength
{
    /// <summary>The rate every Opus length and position is counted in, whatever rate was encoded.</summary>
    public const int Rate = 48000;

    private const int LongestPacket = Rate * 120 / 1000;

    /// <summary>Reads the length in 48 kHz samples per channel.</summary>
    /// <returns>False when the bytes cannot be an Opus packet.</returns>
    public static bool TryRead(ReadOnlySpan<byte> packet, out int samples)
    {
        samples = 0;
        if (packet.IsEmpty) return false;

        int frames;
        switch (packet[0] & 3)
        {
            case 0:
                frames = 1;
                break;
            case 1:
            case 2:
                frames = 2;
                break;
            default:
                if (packet.Length < 2) return false;
                frames = packet[1] & 0x3F;
                break;
        }

        int total = frames * FrameSamples(packet[0] >> 3);
        if (total == 0 || total > LongestPacket) return false;
        samples = total;
        return true;
    }

    private static int FrameSamples(int configuration)
    {
        // SILK: 10, 20, 40, 60 ms; hybrid: 10, 20 ms; CELT: 2.5, 5, 10, 20 ms.
        if (configuration < 12)
        {
            int step = configuration & 3;
            return step == 3 ? 2880 : 480 << step;
        }

        return configuration < 16 ? 480 << (configuration & 1) : 120 << (configuration & 3);
    }
}
