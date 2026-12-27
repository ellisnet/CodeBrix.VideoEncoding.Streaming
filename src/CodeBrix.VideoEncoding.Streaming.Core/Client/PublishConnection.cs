using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using CodeBrix.VideoEncoding.Streaming.Core.Rtsp;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>
/// One connection to an RTSP server that takes streams in (ANNOUNCE, SETUP, RECORD). It is used once; the publisher makes
/// a new one for every attempt.
/// </summary>
internal sealed class PublishConnection : RtspClientConnection
{
    private readonly LiveStream stream;
    private readonly RtspPublisherOptions options;

    private ClientUdpTransport udp;
    private RtpTrack video;
    private RtpTrack audio;
    private StreamViewer viewer;

    public PublishConnection(LiveStream stream, RtspAddress address, RtspPublisherOptions options)
        : base(address, options.UserName, options.Password, options.ConnectTimeout, options.MaxKeepAliveInterval, options.ServerCertificateCheck)
    {
        this.stream = stream;
        this.options = options;
    }

    /// <summary>The addresses for viewers, as the server gave them; empty when it gave none.</summary>
    public IReadOnlyList<string> ViewerAddresses { get; private set; } = [];

    /// <summary>
    /// Sends the stream. Returns when the stream has ended, <paramref name="stop" /> is cancelled, or the application
    /// has disconnected the viewer that stands for the server.
    /// </summary>
    /// <exception cref="RtspConnectionException">The server has ended the connection.</exception>
    public async Task PublishAsync(CancellationToken stop)
    {
        viewer = new StreamViewer(ViewerTransport.RtspPublish, Server, Address.Path) { IsSecure = Address.IsSecure };
        ViewerQueue<MediaPacket> queue = stream.JoinPackets(viewer);
        if (queue == null) return;

        Writer.Timeout = stream.Options.ViewerTimeout;
        List<Task> tasks = new List<Task>();
        try
        {
            using CancellationTokenRegistration end = viewer.Token.UnsafeRegister(static state => ((CancellationTokenSource)state).Cancel(), Lifetime);
            using CancellationTokenRegistration stopping = stop.UnsafeRegister(static state => ((StreamViewer)state).End(discard: true, ServerLimits.EndGrace), viewer);
            stream.Announce(viewer);
            udp?.Start(viewer, Lifetime.Token);
            tasks.Add(Task.Run(() => SendMediaAsync(queue)));
            tasks.Add(ReadAsync());

            // Over TCP a dead server shows in the media that it no longer takes, whatever it thinks of the signs of life.
            tasks.Add(KeepAliveAsync(checksAnswers: udp != null));
            if (udp != null) _ = ObserveAsync(udp.ReceiveAsync(OnReport, Lifetime.Token));
            await (await Task.WhenAny(tasks).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception) when (viewer.IsEnding)
        {
            // It did not finish in the time it was given, or the server closed first. Over is over.
        }
        finally
        {
            await Lifetime.CancelAsync().ConfigureAwait(false);
            foreach (Task task in tasks) await ObserveAsync(task).ConfigureAwait(false);
            stream.Leave(viewer);
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        udp?.Dispose();
    }

    protected override async Task PrepareAsync()
    {
        bool hasAudio = stream.Options.HasAudio;
        byte[] description = Encoding.UTF8.GetBytes(SessionDescription.Build(stream.Options, OwnAddress));
        string access = options.ViewerAccess == null ? string.Empty : options.ViewerAccess.ToHeaders();
        ResponseHead answer = await AskAsync("ANNOUNCE", Address.Url, "Content-Type: application/sdp\r\n" + access, description).ConfigureAwait(false);
        ViewerAddresses = [.. answer.All(ViewerAccess.AddressHeader)];
        if (options.ViewerAccess != null && answer[ViewerAccess.AccessHeader].Length == 0)
            throw new RtspConnectionException(403, "The server does not let publishers decide who may watch. Leave ViewerAccess unset to use the server's own rules.");
        if (options.UseUdp) udp = new ClientUdpTransport(Server.Address, hasAudio);
        video = await SetupAsync(isVideo: true).ConfigureAwait(false);
        if (hasAudio) audio = await SetupAsync(isVideo: false).ConfigureAwait(false);
        await AskAsync("RECORD", Address.Url, "Range: npt=0.000-\r\n").ConfigureAwait(false);
    }

    protected override string Explain(string method, ResponseHead answer) => answer.StatusCode switch
    {
        401 when !HasLogin => "The server asks for a user name and password.",
        401 => "The server did not accept the user name and password.",
        403 => $"The server does not allow publishing to {Address.SafeUrl}.",
        409 => $"Somebody else is already publishing to {Address.SafeUrl}.",
        461 when options.UseUdp => "The server does not take media over UDP. Switch UseUdp off.",
        461 => "The server does not take media over TCP. Try UseUdp.",
        _ => $"The server refused the stream: {answer.StatusCode} {answer.Reason} ({method})."
    };

    private async Task<RtpTrack> SetupAsync(bool isVideo)
    {
        int channel = isVideo ? 0 : 2;
        string way = udp == null
            ? $"RTP/AVP/TCP;unicast;interleaved={channel}-{channel + 1};mode=record"
            : $"RTP/AVP;unicast;client_port={udp.PortOf(isVideo)}-{udp.PortOf(isVideo) + 1};mode=record";
        string url = $"{Address.Url}/{SessionDescription.TrackPrefix}{(isVideo ? 0 : 1)}";
        ResponseHead answer = await AskAsync("SETUP", url, $"Transport: {way}\r\n").ConfigureAwait(false);
        TakeSession(answer);

        uint ssrc = BinaryPrimitives.ReadUInt32BigEndian(RandomNumberGenerator.GetBytes(4));
        string transport = answer["Transport"];
        if (udp == null)
        {
            // A server may insist on other channel numbers.
            bool isGiven = TransportAnswer.TryReadPair(transport, "interleaved", byte.MaxValue, out int media, out int control);
            return new RtpTrack(isVideo, ssrc)
            {
                MediaChannel = (byte)(isGiven ? media : channel),
                ControlChannel = (byte)(isGiven ? control : channel + 1)
            };
        }

        if (!TransportAnswer.TryReadPair(transport, "server_port", ushort.MaxValue, out int mediaPort, out int controlPort))
            throw new RtspConnectionException("The server did not say to which UDP ports to send. Try without UseUdp.");
        return new RtpTrack(isVideo, ssrc)
        {
            MediaAddress = new IPEndPoint(Server.Address, mediaPort).Serialize(),
            ControlAddress = new IPEndPoint(Server.Address, controlPort).Serialize()
        };
    }

    private void OnReport(ReceptionReport report)
    {
        if (report.Ssrc == video.Ssrc && video.NoteLoss(report.PacketsLost)) stream.RequestKeyFrame();
    }

    private async Task SendMediaAsync(ViewerQueue<MediaPacket> queue)
    {
        OpusHeaderInfo.TryRead(stream.Options.OpusHeader.Span, out OpusHeaderInfo opus);
        IRtpTransport transport = udp != null ? udp : new InterleavedTransport(SendCountedAsync);
        RtpSender sender = new RtpSender(
            video,
            audio,
            transport,
            () => stream.StartedAtUtc,
            opus.PreSkip,
            options.MaxPacketSize,
            options.ReportInterval,
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)));
        await sender.RunAsync(queue, Lifetime.Token).ConfigureAwait(false);

        // The stream has ended, or the publisher stops: take leave properly, so that the path is free at once.
        await sender.SendGoodbyeAsync().ConfigureAwait(false);
        await RequestAsync("TEARDOWN", Address.Url).ConfigureAwait(false);
        await Task.WhenAny(GoodbyeAnswered.Task, Task.Delay(ServerLimits.CloseGrace, Lifetime.Token)).ConfigureAwait(false);
    }

    private async ValueTask SendCountedAsync(ReadOnlyMemory<byte> data)
    {
        await SendInterleavedAsync(data).ConfigureAwait(false);
        viewer.AddBytesSent(data.Length);
    }
}
