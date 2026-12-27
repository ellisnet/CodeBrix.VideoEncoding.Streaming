using System;
using System.Threading;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>
/// Turns the RTP packets of one received track back into pictures or Opus packets, and writes the reports the sender
/// wants to see. Not thread-safe.
/// </summary>
internal sealed class RtpTrackReceiver
{
    private readonly int payloadType;
    private readonly ReceiveClock clock;
    private readonly Action<LivePacket> deliver;
    private readonly ReorderBuffer reorder;
    private readonly Vp8Assembler assembler;

    private uint senderSsrc;
    private bool hasSender;
    private ushort highest;
    private uint cycles;
    private uint firstSequence;
    private uint received;
    private uint expectedBefore;
    private uint receivedBefore;
    private int expectedNext = -1;
    private bool audioLoss;
    private uint lastReportNtp;
    private long lastReportAt;
    private long bytesReceived;
    private long packetsLost;

    /// <param name="isVideo">True for VP8, false for Opus.</param>
    /// <param name="payloadType">The number the sender uses for the format.</param>
    /// <param name="clock">The clock shared with the other track.</param>
    /// <param name="mayReorder">True for UDP, where packets may overtake each other.</param>
    /// <param name="deliver">Gets every complete packet.</param>
    public RtpTrackReceiver(bool isVideo, int payloadType, ReceiveClock clock, bool mayReorder, Action<LivePacket> deliver)
    {
        IsVideo = isVideo;
        this.payloadType = payloadType;
        this.clock = clock;
        this.deliver = deliver;
        if (mayReorder) reorder = new ReorderBuffer();
        if (isVideo) assembler = new Vp8Assembler();
    }

    public bool IsVideo { get; }

    /// <summary>The own number in the reports.</summary>
    public uint Ssrc { get; } = (uint)Random.Shared.Next(1, int.MaxValue);

    public long BytesReceived => Interlocked.Read(ref bytesReceived);

    public long PacketsLost => Interlocked.Read(ref packetsLost);

    /// <summary>Takes an RTP packet. What is not one is ignored.</summary>
    /// <param name="packet">The packet; it is copied when it has to be kept.</param>
    /// <param name="now">The time on any steady clock.</param>
    public void OnMedia(ReadOnlySpan<byte> packet, TimeSpan now)
    {
        if (!RtpHeader.TryRead(packet, out RtpHeader header) || header.PayloadType != payloadType) return;

        Interlocked.Add(ref bytesReceived, packet.Length);
        if (!hasSender || header.Ssrc != senderSsrc) StartSender(header);
        Count(header.Sequence);

        long milliseconds = (long)now.TotalMilliseconds;
        if (reorder == null)
        {
            Use(packet, header, now);
            return;
        }

        if (reorder.Accept(header.Sequence, packet, milliseconds)) Use(packet, header, now);
        while (reorder.TryTake(milliseconds, out byte[] waiting))
        {
            if (RtpHeader.TryRead(waiting, out RtpHeader waitingHeader)) Use(waiting, waitingHeader, now);
        }
    }

    /// <summary>Takes an RTCP packet: the sender's report, if there is one in it.</summary>
    public void OnControl(ReadOnlySpan<byte> packet, TimeSpan now)
    {
        if (!RtcpReader.TryReadSenderReport(packet, out ulong ntp, out uint timestamp)) return;
        clock.OnReport(IsVideo, ntp, timestamp, now);
        lastReportNtp = (uint)(ntp >> 16);
        lastReportAt = (long)now.TotalMilliseconds;
    }

    /// <summary>Writes a receiver report. Returns 0 when nothing has been received yet.</summary>
    public int WriteReport(Span<byte> target, string name, TimeSpan now)
    {
        if (!hasSender) return 0;

        uint highestExtended = cycles + highest;
        uint expected = highestExtended - firstSequence + 1;
        int lost = unchecked((int)(expected - received));
        uint expectedNow = expected - expectedBefore;
        uint receivedNow = received - receivedBefore;
        expectedBefore = expected;
        receivedBefore = received;
        int fraction = expectedNow == 0 || expectedNow <= receivedNow ? 0 : (int)(((long)(expectedNow - receivedNow) << 8) / expectedNow);
        uint delay = lastReportNtp == 0 ? 0 : (uint)Math.Max(0, ((long)now.TotalMilliseconds - lastReportAt) * 65536 / 1000);
        return RtcpWriter.WriteReceiverReport(
            target, Ssrc, senderSsrc, Math.Min(fraction, 255), Math.Clamp(lost, -0x800000, 0x7FFFFF), highestExtended, lastReportNtp, delay, name);
    }

    private void StartSender(in RtpHeader header)
    {
        if (hasSender)
        {
            clock.Reset(IsVideo);
            expectedNext = -1;
            assembler?.NoteLoss();
        }

        hasSender = true;
        senderSsrc = header.Ssrc;
        highest = header.Sequence;
        cycles = 0;
        firstSequence = header.Sequence;
        received = 0;
        expectedBefore = 0;
        receivedBefore = 0;
        lastReportNtp = 0;
    }

    private void Count(ushort sequence)
    {
        received = unchecked(received + 1);
        if ((short)(sequence - highest) <= 0) return;
        if (sequence < highest) cycles = unchecked(cycles + 65536);
        highest = sequence;
    }

    private void Use(ReadOnlySpan<byte> packet, in RtpHeader header, TimeSpan now)
    {
        if (expectedNext >= 0 && header.Sequence != expectedNext)
        {
            int missing = unchecked((ushort)(header.Sequence - expectedNext));
            if (missing < 32768) Interlocked.Add(ref packetsLost, missing);
            audioLoss = true;
            assembler?.NoteLoss();
        }

        expectedNext = unchecked((ushort)(header.Sequence + 1));
        ReadOnlySpan<byte> payload = packet[header.Payload];
        if (payload.IsEmpty) return;

        if (!IsVideo)
        {
            if (!OpusPacketLength.TryRead(payload, out _)) return;
            TimeSpan heard = clock.TimeOf(false, header.Timestamp, now);
            deliver(new LivePacket(false, payload.ToArray(), heard, false, audioLoss));
            audioLoss = false;
            return;
        }

        if (!assembler.TryAdd(payload, header.Timestamp, header.Marker, out ReadOnlySpan<byte> picture)) return;
        TimeSpan seen = clock.TimeOf(true, header.Timestamp, now);
        bool followsLoss = assembler.HasLoss;
        assembler.ClearLoss();
        deliver(new LivePacket(true, picture.ToArray(), seen, Vp8Assembler.TryReadKeyFrame(picture, out _, out _), followsLoss));
    }
}
