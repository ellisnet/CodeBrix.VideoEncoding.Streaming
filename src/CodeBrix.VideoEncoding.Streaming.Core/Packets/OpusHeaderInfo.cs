using System;
using System.Buffers.Binary;

namespace CodeBrix.VideoEncoding.Streaming.Core.Packets;

/// <summary>The fields of an Opus identification header (RFC 7845 section 5.1) that streaming needs.</summary>
internal readonly struct OpusHeaderInfo
{
    private const int FixedLength = 19;

    private OpusHeaderInfo(int channels, int preSkip, int mappingFamily)
    {
        Channels = channels;
        PreSkip = preSkip;
        MappingFamily = mappingFamily;
    }

    public int Channels { get; }

    /// <summary>The 48 kHz samples of encoder warm-up at the start of the sound.</summary>
    public int PreSkip { get; }

    public int MappingFamily { get; }

    public static bool TryRead(ReadOnlySpan<byte> header, out OpusHeaderInfo info)
    {
        info = default;
        if (header.Length < FixedLength || !header.StartsWith("OpusHead"u8)) return false;

        // Versions 0 to 15 are compatible with version 1; the upper half changes only with an incompatible format.
        if (header[8] > 15) return false;

        int channels = header[9];
        int family = header[18];
        if (channels == 0) return false;
        if (family == 0 && channels > 2) return false;
        if (family != 0 && header.Length < FixedLength + 2 + channels) return false;

        info = new OpusHeaderInfo(channels, BinaryPrimitives.ReadUInt16LittleEndian(header.Slice(10)), family);
        return true;
    }
}
