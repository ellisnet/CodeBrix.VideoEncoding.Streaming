using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>Puts RTP packets together again, made from the specifications alone. Strict: it accepts no loss.</summary>
internal sealed class RtpReceiver
{
    private readonly List<byte> picture = new List<byte>();
    private int nextSequence = -1;

    /// <summary>The complete video pictures or sound packets, in order.</summary>
    public List<Unit> Units { get; } = new List<Unit>();

    public List<Report> Reports { get; } = new List<Report>();

    /// <summary>True when the first packet of all was a report.</summary>
    public bool StartedWithReport { get; private set; }

    public int PacketCount { get; private set; }

    public int PayloadBytes { get; private set; }

    public int LargestPacket { get; private set; }

    public uint Ssrc { get; private set; }

    public bool HasGoodbye => Reports.Any(report => report.IsGoodbye);

    public void AddMedia(ReadOnlySpan<byte> packet)
    {
        if (packet[0] != 0x80) throw new InvalidDataException("The RTP version, padding, extension and source count must be 2, 0, 0, 0.");
        bool marker = (packet[1] & 0x80) != 0;
        int type = packet[1] & 0x7F;
        int sequence = BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(2));
        if (nextSequence >= 0 && sequence != nextSequence) throw new InvalidDataException($"Packet {nextSequence} is missing.");
        nextSequence = (sequence + 1) & 0xFFFF;
        uint timestamp = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(4));
        Ssrc = BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(8));
        PacketCount++;
        PayloadBytes += packet.Length - 12;
        LargestPacket = Math.Max(LargestPacket, packet.Length);

        if (type == 97)
        {
            Units.Add(new Unit(timestamp, marker, 0, packet.Slice(12).ToArray()));
            return;
        }

        if (type != 96) throw new InvalidDataException("Unknown payload type.");
        ReadOnlySpan<byte> payload = packet.Slice(12);
        bool starts = payload[0] == 0x90;
        if (!starts && payload[0] != 0x80) throw new InvalidDataException("Unexpected VP8 descriptor.");
        if (payload[1] != 0x80 || (payload[2] & 0x80) == 0) throw new InvalidDataException("The 15-bit picture number is missing.");
        if (starts != (picture.Count == 0)) throw new InvalidDataException("A picture starts in the wrong place.");
        picture.AddRange(payload.Slice(4));
        if (!marker) return;
        Units.Add(new Unit(timestamp, true, ((payload[2] & 0x7F) << 8) | payload[3], picture.ToArray()));
        picture.Clear();
    }

    public void AddControl(ReadOnlySpan<byte> packet)
    {
        if (PacketCount == 0 && Reports.Count == 0) StartedWithReport = true;
        if (packet[0] != 0x80 || packet[1] != 200) throw new InvalidDataException("A compound packet starts with a sender report.");
        ulong ntp = BinaryPrimitives.ReadUInt64BigEndian(packet.Slice(8));
        Report report = new Report(
            BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(4)),
            new DateTime(1900, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds((ntp >> 32) + ((ntp & 0xFFFFFFFF) / 4294967296.0)),
            BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(16)),
            BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(20)),
            BinaryPrimitives.ReadUInt32BigEndian(packet.Slice(24)));

        for (int position = 0; position < packet.Length;)
        {
            if (packet[position + 1] == 202)
                report.Name = Encoding.ASCII.GetString(packet.Slice(position + 10, packet[position + 9]));
            if (packet[position + 1] == 203) report.IsGoodbye = true;
            position += (BinaryPrimitives.ReadUInt16BigEndian(packet.Slice(position + 2)) + 1) * 4;
            if (position > packet.Length) throw new InvalidDataException("An RTCP length is wrong.");
        }

        Reports.Add(report);
    }

    public sealed record Unit(uint Timestamp, bool Marker, int PictureNumber, byte[] Data);

    public sealed record Report(uint Ssrc, DateTime Time, uint Timestamp, uint Packets, uint Bytes)
    {
        public string Name { get; set; }

        public bool IsGoodbye { get; set; }
    }
}
