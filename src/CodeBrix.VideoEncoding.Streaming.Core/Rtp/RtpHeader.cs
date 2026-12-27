using System;
using System.Buffers.Binary;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>The header of a received RTP packet (RFC 3550 section 5.1), and where its payload lies.</summary>
internal readonly struct RtpHeader
{
    private RtpHeader(bool marker, int payloadType, ushort sequence, uint timestamp, uint ssrc, Range payload)
    {
        Marker = marker;
        PayloadType = payloadType;
        Sequence = sequence;
        Timestamp = timestamp;
        Ssrc = ssrc;
        Payload = payload;
    }

    public bool Marker { get; }

    public int PayloadType { get; }

    public ushort Sequence { get; }

    public uint Timestamp { get; }

    public uint Ssrc { get; }

    /// <summary>The place of the payload in the packet: behind sources and extensions, before the padding.</summary>
    public Range Payload { get; }

    /// <summary>Reads a header. False when the bytes are not an RTP packet.</summary>
    public static bool TryRead(ReadOnlySpan<byte> packet, out RtpHeader header)
    {
        header = default;
        if (packet.Length < RtpPacket.HeaderLength || packet[0] >> 6 != 2) return false;

        int start = RtpPacket.HeaderLength + ((packet[0] & 0x0F) * 4);
        if ((packet[0] & 0x10) != 0)
        {
            if (packet.Length < start + 4) return false;
            start += 4 + (BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(start + 2)) * 4);
        }

        int end = packet.Length;
        if ((packet[0] & 0x20) != 0) end -= packet[^1];
        if (start > end) return false;

        header = new RtpHeader(
            (packet[1] & 0x80) != 0,
            packet[1] & 0x7F,
            BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2)),
            BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(4)),
            BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(8)),
            start..end);
        return true;
    }
}
