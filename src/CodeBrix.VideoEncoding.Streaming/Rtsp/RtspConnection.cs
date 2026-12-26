using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Packets;
using CodeBrix.VideoEncoding.Streaming.Rtp;
using CodeBrix.VideoEncoding.Streaming.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Rtsp;

/// <summary>
/// One RTSP connection (RFC 2326) and the single session it may have. The session ends with its connection, over UDP
/// too, so media never flows to somebody who has gone.
/// </summary>
internal sealed class RtspConnection : ClientConnection
{
    private const string Methods = "OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN, GET_PARAMETER, SET_PARAMETER";
    private const int LargestControlPacket = 2048;

    // A connection may stay open without playing for a while: somebody may be typing a password.
    private const int SetupTimeFactor = 2;

    private readonly RtspServerHost host;
    private readonly SemaphoreSlim sending = new SemaphoreSlim(1, 1);
    private readonly string nonce = Credentials.NewNonce();
    private readonly long setupDeadline;

    private TimedWriter writer;
    private bool isLoggedIn;
    private int failedLogins;
    private StreamRegistration allowed;

    private string sessionId;
    private bool isTcp;
    private RtpTrack video;
    private RtpTrack audio;
    private StreamViewer viewer;
    private volatile bool isPlaying;
    private volatile bool isTornDown;
    private Task media = Task.CompletedTask;

    public RtspConnection(RtspServerHost host, Socket socket)
        : base(host, socket)
    {
        this.host = host;
        setupDeadline = Environment.TickCount64 + (SetupTimeFactor * (long)host.Options.SessionTimeout.TotalMilliseconds);
    }

    public bool IsFrom(IPAddress address) => PeerAddress.Equals(address);

    /// <summary>Takes a receiver report: a sign of life, and a reason for a key frame when video was lost.</summary>
    public void OnReport(ReceptionReport report)
    {
        if (!isPlaying) return;

        KeepAlive();
        if (report.Ssrc == video?.Ssrc && video.NoteLoss(report.PacketsLost)) allowed.Stream.RequestKeyFrame();
        else if (report.Ssrc == audio?.Ssrc) audio.NoteLoss(report.PacketsLost);
    }

    protected override async Task ServeAsync()
    {
        SetDeadline(Host.Options.RequestTimeout);
        using TimedWriter connectionWriter = new TimedWriter(Stream, Host.Options.RequestTimeout, Token);
        writer = connectionWriter;
        try
        {
            await ServeRequestsAsync().ConfigureAwait(false);
        }
        catch (RequestFormatException failure)
        {
            await RespondAsync(null, failure.StatusCode).ConfigureAwait(false);
        }
        finally
        {
            // Here the client has gone, taken the session down, or sent nonsense. Or the stream has ended, in which
            // case there is nothing left to end.
            viewer?.End(discard: true, isTornDown ? ServerLimits.EndGrace : TimeSpan.Zero);
            await media.ConfigureAwait(false);
            if (video != null) host.RemoveSource(video.Ssrc);
            if (audio != null) host.RemoveSource(audio.Ssrc);
        }

        FinishSending();
        await IgnoreInputAsync().ConfigureAwait(false);
    }

    private async Task ServeRequestsAsync()
    {
        byte[] control = new byte[LargestControlPacket];
        List<ReceptionReport> reports = new List<ReceptionReport>();
        while (true)
        {
            int next = await Reader.PeekAsync(Token).ConfigureAwait(false);
            if (next < 0) return;

            if (next == '$')
            {
                if (!await ReadInterleavedAsync(control, reports).ConfigureAwait(false)) return;
                continue;
            }

            RequestHead request = await Reader.ReadHeadAsync(Token).ConfigureAwait(false);
            if (request == null) return;

            // No request that is understood here needs its body.
            if (!await Reader.SkipAsync(request.ContentLength(), Token).ConfigureAwait(false)) return;
            KeepAlive();
            if (!await AnswerAsync(request).ConfigureAwait(false)) return;
        }
    }

    /// <summary>Reads a packet the player sends inside the connection: "$", a channel, a length and the data.</summary>
    private async Task<bool> ReadInterleavedAsync(byte[] control, List<ReceptionReport> reports)
    {
        if (!await Reader.ReadAsync(control.AsMemory(0, 4), Token).ConfigureAwait(false)) return false;

        int length = BinaryPrimitives.ReadUInt16BigEndian(control.AsSpan(2));
        if (!isPlaying || length > control.Length) return await Reader.SkipAsync(length, Token).ConfigureAwait(false);
        if (!await Reader.ReadAsync(control.AsMemory(0, length), Token).ConfigureAwait(false)) return false;

        reports.Clear();
        RtcpReader.Read(control.AsSpan(0, length), reports);
        foreach (ReceptionReport report in reports) OnReport(report);
        return true;
    }

    /// <summary>Answers a request. False when the connection is to be closed afterwards.</summary>
    private async Task<bool> AnswerAsync(RequestHead request)
    {
        if (request.Protocol != "RTSP/1.0")
        {
            await RespondAsync(request, 505).ConfigureAwait(false);
            return false;
        }

        if (!uint.TryParse(request["CSeq"], NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            await RespondAsync(null, 400).ConfigureAwait(false);
            return false;
        }

        switch (request.Method)
        {
            case "OPTIONS":
                await RespondAsync(request, 200, $"Public: {Methods}\r\n").ConfigureAwait(false);
                return true;
            case "DESCRIBE":
            case "SETUP":
            case "PLAY":
            case "TEARDOWN":
            case "GET_PARAMETER":
            case "SET_PARAMETER":
                break;
            default:
                await RespondAsync(request, 405, $"Allow: {Methods}\r\n").ConfigureAwait(false);
                return true;
        }

        if (!isLoggedIn && host.Credentials != null)
        {
            string authorization = request["Authorization"];
            isLoggedIn = host.Credentials.IsDigestValid(authorization, request.Method, nonce);
            if (!isLoggedIn)
            {
                if (authorization.Length > 0) failedLogins++;
                await RespondAsync(request, 401, $"WWW-Authenticate: {host.Credentials.DigestChallenge(nonce)}\r\n").ConfigureAwait(false);
                return failedLogins < ServerLimits.MaxFailedLogins;
            }
        }

        if (request.Method == "DESCRIBE") return await DescribeAsync(request).ConfigureAwait(false);
        if (request.Method == "SETUP") return await SetupAsync(request).ConfigureAwait(false);

        // Players may ping before they have a session; everything else needs the right one.
        bool isPing = request.Method is "GET_PARAMETER" or "SET_PARAMETER";
        string session = SessionOf(request);
        if (sessionId == null ? !isPing || session.Length > 0 : session != sessionId && !(isPing && session.Length == 0))
        {
            await RespondAsync(request, 454).ConfigureAwait(false);
            return true;
        }

        switch (request.Method)
        {
            case "PLAY":
                return await PlayAsync(request).ConfigureAwait(false);
            case "TEARDOWN":
                isTornDown = true;
                await RespondAsync(request, 200).ConfigureAwait(false);
                return false;
            case "SET_PARAMETER" when request.ContentLength() > 0:
                await RespondAsync(request, 451).ConfigureAwait(false);
                return true;
            default:
                await RespondAsync(request, 200).ConfigureAwait(false);
                return true;
        }
    }

    private async Task<bool> DescribeAsync(RequestHead request)
    {
        StreamRegistration registration = host.Find(request.Path);
        if (registration == null || !IsAllowed(registration, request))
        {
            await RespondAsync(request, registration == null ? 404 : 403).ConfigureAwait(false);
            return true;
        }

        string description = SessionDescription.Build(registration.Stream.Options, LocalEndPoint.Address);
        await RespondAsync(
            request,
            200,
            $"Content-Base: {AddressOf(request)}/\r\nContent-Type: application/sdp\r\nCache-Control: no-store\r\n",
            description).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> SetupAsync(RequestHead request)
    {
        if (sessionId != null && SessionOf(request) != sessionId)
        {
            await RespondAsync(request, 454).ConfigureAwait(false);
            return true;
        }

        SplitTrack(request.Path, out string path, out int trackNumber);
        StreamRegistration registration = host.Find(path);
        int trackCount = registration != null && registration.Stream.Options.HasAudio ? 2 : 1;
        if (trackNumber < 0 && trackCount == 1) trackNumber = 0;

        int refusal = 0;
        if (registration == null || trackNumber >= trackCount) refusal = 404;
        else if (trackNumber < 0) refusal = 459;
        else if (isPlaying || (sessionId != null && registration != allowed)) refusal = 455;
        else if (!IsAllowed(registration, request)) refusal = 403;
        if (refusal != 0)
        {
            await RespondAsync(request, refusal).ConfigureAwait(false);
            return true;
        }

        TransportRequest transport = TransportRequest.Choose(request["Transport"], host.UdpPorts != null);
        bool isVideo = trackNumber == 0;
        RtpTrack other = isVideo ? audio : video;
        if (transport == null || (other != null && transport.IsTcp != isTcp))
        {
            await RespondAsync(request, 461).ConfigureAwait(false);
            return true;
        }

        if (!host.TryTakeViewerPlace(this))
        {
            await RespondAsync(request, 503, "Retry-After: 10\r\n").ConfigureAwait(false);
            return true;
        }

        sessionId ??= NewName();
        isTcp = transport.IsTcp;
        RtpTrack replaced = isVideo ? video : audio;
        if (replaced != null) host.RemoveSource(replaced.Ssrc);
        RtpTrack track = CreateTrack(isVideo, transport, other);
        if (isVideo) video = track;
        else audio = track;

        string way = isTcp
            ? $"RTP/AVP/TCP;unicast;interleaved={track.MediaChannel}-{track.ControlChannel}"
            : $"RTP/AVP;unicast;client_port={transport.MediaPort}-{transport.ControlPort};server_port={host.UdpPorts.Port}-{host.UdpPorts.Port + 1}";
        await RespondAsync(request, 200, $"Transport: {way};ssrc={track.Ssrc:X8};mode=\"PLAY\"\r\n").ConfigureAwait(false);
        return true;
    }

    private RtpTrack CreateTrack(bool isVideo, TransportRequest transport, RtpTrack other)
    {
        uint ssrc = host.AddSource(this);
        if (!transport.IsTcp)
        {
            return new RtpTrack(isVideo, ssrc)
            {
                MediaAddress = new IPEndPoint(PeerAddress, transport.MediaPort).Serialize(),
                ControlAddress = new IPEndPoint(PeerAddress, transport.ControlPort).Serialize()
            };
        }

        int first = transport.MediaChannel;
        int second = transport.ControlChannel;
        bool isTaken = other != null && (first == other.MediaChannel || first == other.ControlChannel
            || second == other.MediaChannel || second == other.ControlChannel);
        if (first < 0 || isTaken)
        {
            first = isVideo ? 0 : 2;
            if (other != null && other.MediaChannel / 2 == first / 2) first = 4;
            second = first + 1;
        }

        return new RtpTrack(isVideo, ssrc) { MediaChannel = (byte)first, ControlChannel = (byte)second };
    }

    private async Task<bool> PlayAsync(RequestHead request)
    {
        if (isPlaying)
        {
            await RespondAsync(request, 200, "Range: npt=now-\r\n").ConfigureAwait(false);
            return true;
        }

        viewer = new StreamViewer(isTcp ? ViewerTransport.RtspTcp : ViewerTransport.RtspUdp, RemoteEndPoint, allowed.Path);
        Use(allowed, viewer);

        // No RTP time is given: it is that of a key frame which does not exist yet.
        string address = AddressOf(request);
        List<string> tracks = new List<string>();
        if (video != null) tracks.Add($"url={address}/{SessionDescription.TrackPrefix}0;seq={video.NextSequence}");
        if (audio != null) tracks.Add($"url={address}/{SessionDescription.TrackPrefix}1;seq={audio.NextSequence}");
        await RespondAsync(request, 200, $"Range: npt=now-\r\nRTP-Info: {string.Join(',', tracks)}\r\n").ConfigureAwait(false);

        // Only now: some players cannot cope with media that arrives before the answer.
        writer.Timeout = allowed.Stream.Options.ViewerTimeout;
        isPlaying = true;
        KeepAlive();
        media = Task.Run(SendMediaAsync);
        return true;
    }

    private async Task SendMediaAsync()
    {
        LiveStream stream = allowed.Stream;
        ViewerQueue<MediaPacket> queue = stream.JoinPackets(viewer);
        try
        {
            // Whoever ends the viewer must not have to wait for a connection that is stuck.
            using CancellationTokenRegistration end = viewer.Token.UnsafeRegister(static state => ((RtspConnection)state).Abort(), this);
            OpusHeaderInfo.TryRead(stream.Options.OpusHeader.Span, out OpusHeaderInfo opus);
            RtpSender sender = new RtpSender(
                video,
                audio,
                isTcp ? new InterleavedTransport(SendInterleavedAsync) : new UdpTransport(host.UdpPorts, viewer, Token),
                () => stream.StartedAtUtc,
                opus.PreSkip,
                Host.Options.MaxPacketSize,
                Host.Options.ReportInterval,
                NewName());
            if (queue != null)
            {
                stream.Announce(viewer);
                await sender.RunAsync(queue, Token).ConfigureAwait(false);
            }

            if (!isTornDown) await sender.SendGoodbyeAsync().ConfigureAwait(false);

            // This side is done. The request loop ends when the player closes, or a moment later by itself.
            FinishSending();
        }
        catch (Exception)
        {
            Abort();
        }
        finally
        {
            if (queue != null) stream.Leave(viewer);
        }
    }

    private async ValueTask SendInterleavedAsync(ReadOnlyMemory<byte> data)
    {
        await SendAsync(data).ConfigureAwait(false);
        viewer.AddBytesSent(data.Length);

        // A connection that takes the media is alive, whether or not the player says so.
        KeepAlive();
    }

    /// <summary>Sends an answer or some media. Never both at once: they share the connection.</summary>
    private async ValueTask SendAsync(ReadOnlyMemory<byte> data)
    {
        await sending.WaitAsync(Token).ConfigureAwait(false);
        try
        {
            await writer.WriteAsync(data).ConfigureAwait(false);
        }
        finally
        {
            sending.Release();
        }
    }

    private Task RespondAsync(RequestHead request, int statusCode, string headers = "", string body = "")
    {
        byte[] content = Encoding.UTF8.GetBytes(body);
        StringBuilder head = new StringBuilder();
        head.Append(CultureInfo.InvariantCulture, $"RTSP/1.0 {statusCode} {Reason(statusCode)}\r\n");
        if (request != null) head.Append("CSeq: ").Append(request["CSeq"]).Append("\r\n");
        if (sessionId != null)
            head.Append(CultureInfo.InvariantCulture, $"Session: {sessionId};timeout={(int)Math.Max(1, Host.Options.SessionTimeout.TotalSeconds)}\r\n");
        head.Append(headers);
        if (content.Length > 0) head.Append(CultureInfo.InvariantCulture, $"Content-Length: {content.Length}\r\n");
        head.Append("\r\n");

        byte[] start = Encoding.ASCII.GetBytes(head.ToString());
        byte[] answer = new byte[start.Length + content.Length];
        start.CopyTo(answer, 0);
        content.CopyTo(answer, start.Length);
        return SendAsync(answer).AsTask();
    }

    private bool IsAllowed(StreamRegistration registration, RequestHead request)
    {
        // Asked once per connection and stream, not for every request about it.
        if (allowed == registration) return true;
        if (!host.IsAllowed(this, registration.Path, request)) return false;
        allowed = registration;
        return true;
    }

    private void KeepAlive()
    {
        TimeSpan time = Host.Options.SessionTimeout;
        if (!isPlaying)
        {
            TimeSpan left = TimeSpan.FromMilliseconds(Math.Max(0, setupDeadline - Environment.TickCount64));
            if (left < time) time = left;
        }

        SetDeadline(time);
    }

    private static string NewName() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    private static string SessionOf(RequestHead request)
    {
        string session = request["Session"];
        int semicolon = session.IndexOf(';');
        return semicolon < 0 ? session : session.Substring(0, semicolon).Trim();
    }

    /// <summary>The address of the stream as the player wrote it, without a query and without a slash at its end.</summary>
    private static string AddressOf(RequestHead request)
    {
        int question = request.Target.IndexOf('?');
        return (question < 0 ? request.Target : request.Target.Substring(0, question)).TrimEnd('/');
    }

    private static void SplitTrack(string address, out string path, out int trackNumber)
    {
        path = address;
        trackNumber = -1;
        if (address == null) return;

        int slash = address.LastIndexOf('/');
        string last = address.Substring(slash + 1);
        if (!last.StartsWith(SessionDescription.TrackPrefix, StringComparison.OrdinalIgnoreCase)) return;
        if (!int.TryParse(last.AsSpan(SessionDescription.TrackPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out trackNumber))
        {
            trackNumber = int.MaxValue;
        }

        path = slash == 0 ? "/" : address.Substring(0, slash);
    }

    private static string Reason(int statusCode) => statusCode switch
    {
        200 => "OK",
        400 => "Bad Request",
        401 => "Unauthorized",
        403 => "Forbidden",
        404 => "Not Found",
        405 => "Method Not Allowed",
        413 => "Request Entity Too Large",
        431 => "Request Header Fields Too Large",
        451 => "Parameter Not Understood",
        454 => "Session Not Found",
        455 => "Method Not Valid in This State",
        459 => "Aggregate Operation Not Allowed",
        461 => "Unsupported Transport",
        503 => "Service Unavailable",
        505 => "RTSP Version Not Supported",
        _ => "Error"
    };
}
