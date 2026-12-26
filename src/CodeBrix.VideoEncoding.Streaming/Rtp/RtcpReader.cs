using System;
using System.Buffers.Binary;
using System.Collections.Generic;

namespace CodeBrix.VideoEncoding.Streaming.Rtp;

/// <summary>Reads the reception reports out of what a receiver sends (RFC 3550 section 6.4).</summary>
internal static class RtcpReader
{
    private const int BlockLength = 24;

    /// <summary>Adds the reports in a compound packet. Stops quietly at the first thing that is not RTCP.</summary>
    public static void Read(ReadOnlySpan<byte> packet, List<ReceptionReport> reports)
    {
        while (packet.Length >= 8)
        {
            int length = (BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2)) + 1) * 4;
            if (packet[0] >> 6 != 2 || length > packet.Length) return;

            // A receiver that also sends puts its reports behind its own sender information.
            int first = packet[1] == 201 ? 8 : packet[1] == 200 ? 28 : 0;
            if (first != 0)
            {
                int count = packet[0] & 0x1F;
                for (int i = 0; i < count && first + ((i + 1) * BlockLength) <= length; i++)
                {
                    ReadOnlySpan<byte> block = packet.Slice(first + (i * BlockLength));

                    // 24 bits with a sign, behind the byte with the fraction lost.
                    int lost = BinaryPrimitives.ReadInt32BigEndian(block.Slice(4)) << 8 >> 8;
                    reports.Add(new ReceptionReport(BinaryPrimitives.ReadUInt32BigEndian(block), lost));
                }
            }

            packet = packet.Slice(length);
        }
    }
}
