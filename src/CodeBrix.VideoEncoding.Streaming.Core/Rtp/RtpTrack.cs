using System;
using System.Net;
using System.Security.Cryptography;
using System.Threading;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>
/// The sound or the video of one RTSP viewer: where it goes, and its running numbers. The sending task owns the
/// numbers; only the loss count is touched from elsewhere.
/// </summary>
internal sealed class RtpTrack
{
    public const byte VideoPayloadType = 96;
    public const byte AudioPayloadType = 97;
    public const int VideoClockRate = 90000;

    private readonly uint timestampBase;

    private int packetsLost;

    public RtpTrack(bool isVideo, uint ssrc)
        : this(isVideo, ssrc, (ushort)RandomNumberGenerator.GetInt32(65536), (uint)RandomNumberGenerator.GetInt32(int.MaxValue))
    {
    }

    internal RtpTrack(bool isVideo, uint ssrc, ushort firstSequence, uint timestampBase)
    {
        IsVideo = isVideo;
        Ssrc = ssrc;
        NextSequence = firstSequence;
        this.timestampBase = timestampBase;
    }

    public bool IsVideo { get; }

    public uint Ssrc { get; }

    public byte PayloadType => IsVideo ? VideoPayloadType : AudioPayloadType;

    /// <summary>UDP only: where the media goes.</summary>
    public SocketAddress MediaAddress { get; init; }

    /// <summary>UDP only: where the reports go.</summary>
    public SocketAddress ControlAddress { get; init; }

    /// <summary>TCP only: the channel number of the media inside the RTSP connection.</summary>
    public byte MediaChannel { get; init; }

    /// <summary>TCP only: the channel number of the reports.</summary>
    public byte ControlChannel { get; init; }

    public ushort NextSequence { get; private set; }

    public uint PacketCount { get; private set; }

    public uint ByteCount { get; private set; }

    public bool HasReported { get; private set; }

    /// <summary>When the last report was sent, in milliseconds of the system's uptime.</summary>
    public long ReportedAt { get; private set; }

    /// <summary>Where the last packet stands: in RTP time, and on the stream's timeline.</summary>
    public uint LastTimestamp { get; private set; }

    public TimeSpan LastTime { get; private set; }

    /// <summary>
    /// The RTP time of a packet. Video follows the timeline. Sound counts its samples exactly, as RFC 7587 demands;
    /// the reports then tell how the two relate, which is how a receiver learns about clock drift.
    /// </summary>
    public uint TimestampOf(MediaPacket packet)
    {
        long position = packet.IsVideo
            ? (long)Math.Round((decimal)packet.Time.Ticks * VideoClockRate / TimeSpan.TicksPerSecond)
            : packet.SamplePosition;
        return unchecked(timestampBase + (uint)position);
    }

    public ushort TakeSequence()
    {
        ushort sequence = NextSequence;
        NextSequence = unchecked((ushort)(sequence + 1));
        return sequence;
    }

    public void CountPacket(int payloadLength)
    {
        PacketCount = unchecked(PacketCount + 1);
        ByteCount = unchecked(ByteCount + (uint)payloadLength);
    }

    public void MoveTo(uint timestamp, TimeSpan time)
    {
        LastTimestamp = timestamp;
        LastTime = time;
    }

    public void CountReport(long now)
    {
        HasReported = true;
        ReportedAt = now;
    }

    /// <summary>Takes note of a receiver's loss count. True when packets have been lost since the last one.</summary>
    public bool NoteLoss(int total) => total > Interlocked.Exchange(ref packetsLost, total);
}
