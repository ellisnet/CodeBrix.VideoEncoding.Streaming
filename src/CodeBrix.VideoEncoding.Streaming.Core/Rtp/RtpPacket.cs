using System;
using System.Buffers.Binary;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>Writes the fixed RTP header (RFC 3550 section 5.1).</summary>
internal static class RtpPacket
{
    public const int HeaderLength = 12;

    public static void WriteHeader(Span<byte> target, byte payloadType, bool marker, ushort sequence, uint timestamp, uint ssrc)
    {
        target[0] = 0x80;
        target[1] = (byte)((marker ? 0x80 : 0) | payloadType);
        BinaryPrimitives.WriteUInt16BigEndian(target.Slice(2), sequence);
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(4), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(8), ssrc);
    }
}
