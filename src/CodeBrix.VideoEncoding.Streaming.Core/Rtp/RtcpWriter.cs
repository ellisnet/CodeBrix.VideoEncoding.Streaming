using System;
using System.Buffers.Binary;
using System.Text;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>Writes the RTCP packets a sender needs (RFC 3550 section 6).</summary>
internal static class RtcpWriter
{
    /// <summary>Enough for every packet written here.</summary>
    public const int MaxLength = 128;

    /// <summary>
    /// Writes a sender report, the sender's name, and, when the sound or picture has ended, a goodbye.
    /// </summary>
    /// <returns>The length written.</returns>
    public static int WriteReport(
        Span<byte> target, uint ssrc, DateTime utcTime, uint timestamp, uint packetCount, uint byteCount, string name, bool goodbye)
    {
        WriteStart(target, count: 0, type: 200, length: 28, ssrc);
        BinaryPrimitives.WriteUInt64BigEndian(target.Slice(8), ToNtp(utcTime));
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(16), timestamp);
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(20), packetCount);
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(24), byteCount);
        int position = 28 + WriteName(target.Slice(28), ssrc, name);
        if (goodbye)
        {
            WriteStart(target.Slice(position), count: 1, type: 203, length: 8, ssrc);
            position += 8;
        }

        return position;
    }

    /// <summary>Writes what a receiver has to say about one sender, and the receiver's name.</summary>
    /// <returns>The length written.</returns>
    public static int WriteReceiverReport(
        Span<byte> target, uint ssrc, uint senderSsrc, int fractionLost, int packetsLost, uint highestSequence, uint lastReport, uint delay, string name)
    {
        WriteStart(target, count: 1, type: 201, length: 32, ssrc);
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(8), senderSsrc);
        BinaryPrimitives.WriteInt32BigEndian(target.Slice(12), (fractionLost << 24) | (packetsLost & 0xFFFFFF));
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(16), highestSequence);

        // The jitter is left at zero: nobody here or in the common servers makes any use of it.
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(20), 0);
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(24), lastReport);
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(28), delay);
        return 32 + WriteName(target.Slice(32), ssrc, name);
    }

    /// <summary>The 64-bit NTP form: seconds since 1900, and the fraction of a second in the lower half.</summary>
    public static ulong ToNtp(DateTime utcTime)
    {
        long ticks = (utcTime - new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc)).Ticks;
        ulong seconds = (ulong)(ticks / TimeSpan.TicksPerSecond);
        ulong fraction = ((ulong)(ticks % TimeSpan.TicksPerSecond) << 32) / TimeSpan.TicksPerSecond;
        return (seconds << 32) | fraction;
    }

    /// <summary>A source description with one item (CNAME), closed by at least one zero, filled up to a multiple of four.</summary>
    private static int WriteName(Span<byte> target, uint ssrc, string name)
    {
        int nameLength = Encoding.ASCII.GetBytes(name, target.Slice(10));
        int length = (10 + nameLength + 4) & ~3;
        WriteStart(target, count: 1, type: 202, length, ssrc);
        target[8] = 1;
        target[9] = (byte)nameLength;
        target.Slice(10 + nameLength, length - 10 - nameLength).Clear();
        return length;
    }

    private static void WriteStart(Span<byte> target, int count, byte type, int length, uint ssrc)
    {
        target[0] = (byte)(0x80 | count);
        target[1] = type;
        BinaryPrimitives.WriteUInt16BigEndian(target.Slice(2), (ushort)((length / 4) - 1));
        BinaryPrimitives.WriteUInt32BigEndian(target.Slice(4), ssrc);
    }
}
