using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>
/// Divides a VP8 picture over RTP packets (RFC 7741). Every packet starts with a four-byte descriptor that carries a
/// 15-bit picture number; the first packet of a picture is marked as its start.
/// </summary>
internal static class Vp8Payload
{
    public const int DescriptorLength = 4;

    /// <summary>The number of packets a picture takes when each may hold so many bytes of it.</summary>
    public static int PacketCount(int pictureLength, int largestPart) => (pictureLength + largestPart - 1) / largestPart;

    /// <summary>
    /// Where a packet's part of the picture lies. The parts are of nearly equal size: a small last packet would cost
    /// as much overhead as a full one.
    /// </summary>
    public static Range Part(int pictureLength, int packetCount, int index) =>
        (int)((long)pictureLength * index / packetCount)..(int)((long)pictureLength * (index + 1) / packetCount);

    public static void WriteDescriptor(Span<byte> target, bool startsPicture, int pictureNumber)
    {
        target[0] = (byte)(0x80 | (startsPicture ? 0x10 : 0));
        target[1] = 0x80;
        target[2] = (byte)(0x80 | ((pictureNumber >> 8) & 0x7F));
        target[3] = (byte)pictureNumber;
    }
}
