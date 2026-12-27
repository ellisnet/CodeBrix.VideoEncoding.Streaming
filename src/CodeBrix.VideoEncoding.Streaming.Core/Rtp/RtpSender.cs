using System;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>Sends one viewer its sound and video as RTP packets, with the reports that keep the two in step.</summary>
internal sealed class RtpSender
{
    private readonly RtpTrack video;
    private readonly RtpTrack audio;
    private readonly IRtpTransport transport;
    private readonly Func<DateTime> startedAtUtc;
    private readonly TimeSpan audioDelay;
    private readonly long reportInterval;
    private readonly int maxPacketSize;
    private readonly string name;

    private byte[] buffer;

    /// <summary>Creates a sender for the tracks a viewer has asked for; the other one is null.</summary>
    /// <param name="video">The video track or null.</param>
    /// <param name="audio">The sound track or null.</param>
    /// <param name="transport">Where the packets go.</param>
    /// <param name="startedAtUtc">Gives the wall-clock time of the stream's zero.</param>
    /// <param name="audioPreSkip">
    /// The 48 kHz samples of warm-up in front of the sound. WebM has a field for it; RTP has none, so the reports
    /// place the sound that much earlier.
    /// </param>
    /// <param name="maxPacketSize">The largest RTP packet, header included.</param>
    /// <param name="reportInterval">The time between two reports of a track.</param>
    /// <param name="name">The sender's name in the reports, the same for both tracks.</param>
    public RtpSender(
        RtpTrack video,
        RtpTrack audio,
        IRtpTransport transport,
        Func<DateTime> startedAtUtc,
        int audioPreSkip,
        int maxPacketSize,
        TimeSpan reportInterval,
        string name)
    {
        this.video = video;
        this.audio = audio;
        this.transport = transport;
        this.startedAtUtc = startedAtUtc;
        this.maxPacketSize = maxPacketSize;
        this.reportInterval = (long)reportInterval.TotalMilliseconds;
        this.name = name;
        audioDelay = TimeSpan.FromTicks(audioPreSkip * TimeSpan.TicksPerSecond / OpusPacketLength.Rate);
        buffer = new byte[Math.Max(maxPacketSize, RtcpWriter.MaxLength)];
    }

    /// <summary>Sends until the queue ends.</summary>
    public async Task RunAsync(ViewerQueue<MediaPacket> queue, CancellationToken cancellationToken)
    {
        while (await queue.WaitAsync(cancellationToken).ConfigureAwait(false))
        {
            while (queue.TryDequeue(out MediaPacket packet)) await SendAsync(packet).ConfigureAwait(false);
            await transport.FlushAsync().ConfigureAwait(false);
        }
    }

    public async ValueTask SendAsync(MediaPacket packet)
    {
        RtpTrack track = packet.IsVideo ? video : audio;
        if (track == null) return;

        uint timestamp = track.TimestampOf(packet);
        track.MoveTo(timestamp, packet.Time);

        // The first report goes out before the first packet, so a player is in step from the first picture and does
        // not jump when a later report arrives.
        long now = Environment.TickCount64;
        if (!track.HasReported || now - track.ReportedAt >= reportInterval)
        {
            await SendReportAsync(track, goodbye: false).ConfigureAwait(false);
            track.CountReport(now);
        }

        if (packet.IsVideo) await SendVideoAsync(packet, timestamp).ConfigureAwait(false);
        else await SendAudioAsync(packet, timestamp).ConfigureAwait(false);
    }

    /// <summary>
    /// Tells the viewer that nothing more comes. A track that has sent nothing says no goodbye (RFC 3550 section
    /// 6.3.7); then the end of the connection has to do.
    /// </summary>
    public async ValueTask SendGoodbyeAsync()
    {
        if (video != null && video.HasReported) await SendReportAsync(video, goodbye: true).ConfigureAwait(false);
        if (audio != null && audio.HasReported) await SendReportAsync(audio, goodbye: true).ConfigureAwait(false);
        await transport.FlushAsync().ConfigureAwait(false);
    }

    private async ValueTask SendVideoAsync(MediaPacket packet, uint timestamp)
    {
        const int start = RtpPacket.HeaderLength + Vp8Payload.DescriptorLength;
        int count = Vp8Payload.PacketCount(packet.Data.Length, maxPacketSize - start);
        for (int i = 0; i < count; i++)
        {
            ReadOnlyMemory<byte> part = packet.Data[Vp8Payload.Part(packet.Data.Length, count, i)];
            RtpPacket.WriteHeader(buffer, video.PayloadType, marker: i == count - 1, video.TakeSequence(), timestamp, video.Ssrc);
            Vp8Payload.WriteDescriptor(buffer.AsSpan(RtpPacket.HeaderLength), startsPicture: i == 0, packet.PictureNumber);
            part.CopyTo(buffer.AsMemory(start));
            video.CountPacket(Vp8Payload.DescriptorLength + part.Length);
            await transport.SendAsync(video, isControl: false, buffer.AsMemory(0, start + part.Length)).ConfigureAwait(false);
        }
    }

    private async ValueTask SendAudioAsync(MediaPacket packet, uint timestamp)
    {
        // An Opus packet cannot be divided. One that is larger than the limit (only extreme bitrates and lengths
        // make such) is left to the IP layer.
        int length = RtpPacket.HeaderLength + packet.Data.Length;
        if (length > ushort.MaxValue - 100) return;
        if (length > buffer.Length) buffer = new byte[length];

        RtpPacket.WriteHeader(buffer, audio.PayloadType, marker: packet.FollowsGap, audio.TakeSequence(), timestamp, audio.Ssrc);
        packet.Data.CopyTo(buffer.AsMemory(RtpPacket.HeaderLength));
        audio.CountPacket(packet.Data.Length);
        await transport.SendAsync(audio, isControl: false, buffer.AsMemory(0, length)).ConfigureAwait(false);
    }

    private async ValueTask SendReportAsync(RtpTrack track, bool goodbye)
    {
        // Both times are those of the track's latest packet, which makes the relation between them exact.
        TimeSpan heardOrSeen = track.IsVideo ? track.LastTime : track.LastTime - audioDelay;
        int length = RtcpWriter.WriteReport(
            buffer, track.Ssrc, startedAtUtc() + heardOrSeen, track.LastTimestamp, track.PacketCount, track.ByteCount, name, goodbye);
        await transport.SendAsync(track, isControl: true, buffer.AsMemory(0, length)).ConfigureAwait(false);
    }
}
