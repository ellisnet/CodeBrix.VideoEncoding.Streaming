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
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>
/// One RTSP connection (RFC 2326) and the single session it may have. The session ends with its connection, over UDP
/// too, so media never flows to somebody who has gone.
/// </summary>
internal sealed class RtspConnection : ClientConnection
{
    private const string WatchMethods = "OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN, GET_PARAMETER, SET_PARAMETER";
    private const string AllMethods = "OPTIONS, DESCRIBE, ANNOUNCE, SETUP, PLAY, RECORD, TEARDOWN, GET_PARAMETER, SET_PARAMETER";
    private const int FrameLength = 4;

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
    private LiveServerReply reply;
    private string realm = string.Empty;
    private PublisherSession publisher;
    private volatile bool isRecording;
    private readonly CancellationTokenSource reporting = new CancellationTokenSource();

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
            publisher?.Relay.Complete();
            isRecording = false;
            if (publisher != null)
            {
                await reporting.CancelAsync().ConfigureAwait(false);
                foreach (PublisherTrack track in publisher.Tracks)
                {
                    if (track.MediaAddress != null) host.RemovePublisher(track);
                }
            }

            await media.ConfigureAwait(false);
            reply?.Lease?.Dispose();
            if (video != null) host.RemoveSource(video.Ssrc);
            if (audio != null) host.RemoveSource(audio.Ssrc);
        }

        await SayEndAsync().ConfigureAwait(false);
        await IgnoreInputAsync().ConfigureAwait(false);
    }

    /// <summary>Takes a packet of a stream that is sent in over UDP.</summary>
    public void OnPublished(PublisherTrack track, bool isControl, ReadOnlySpan<byte> packet)
    {
        if (!isRecording) return;
        try
        {
            if (!isControl) SetDeadline(Host.Options.PublisherTimeout);
            publisher.Take(track, isControl, packet);
        }
        catch (Exception)
        {
            // It cannot go on. The next connection starts afresh.
            Abort();
        }
    }

    private async Task ServeRequestsAsync()
    {
        byte[] packet = new byte[65535];
        List<ReceptionReport> reports = new List<ReceptionReport>();
        while (true)
        {
            int next = await Reader.PeekAsync(Token).ConfigureAwait(false);
            if (next < 0) return;

            if (next == '$')
            {
                if (!await ReadInterleavedAsync(packet, reports).ConfigureAwait(false)) return;
                continue;
            }

            RequestHead request = await Reader.ReadHeadAsync(Token).ConfigureAwait(false);
            if (request == null) return;

            // Only the description of a stream that is sent in is of interest.
            bool isAnnounce = request.Method == "ANNOUNCE" && host.Handler != null;
            byte[] body = new byte[isAnnounce ? request.ContentLength(ServerLimits.MaxDescription) : 0];
            bool isComplete = isAnnounce
                ? await Reader.ReadAsync(body, Token).ConfigureAwait(false)
                : await Reader.SkipAsync(request.ContentLength(), Token).ConfigureAwait(false);
            if (!isComplete) return;
            KeepAlive();
            if (!await AnswerAsync(request, body).ConfigureAwait(false)) return;
        }
    }

    /// <summary>Reads a packet the player sends inside the connection: "$", a channel, a length and the data.</summary>
    private async Task<bool> ReadInterleavedAsync(byte[] packet, List<ReceptionReport> reports)
    {
        if (!await Reader.ReadAsync(packet.AsMemory(0, FrameLength), Token).ConfigureAwait(false)) return false;

        int channel = packet[1];
        int length = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(2));
        if (!isPlaying && !isRecording) return await Reader.SkipAsync(length, Token).ConfigureAwait(false);
        if (!await Reader.ReadAsync(packet.AsMemory(0, length), Token).ConfigureAwait(false)) return false;

        if (isRecording)
        {
            foreach (PublisherTrack track in publisher.Tracks)
            {
                if (channel == track.MediaChannel) SetDeadline(Host.Options.PublisherTimeout);
                if (channel == track.MediaChannel || channel == track.ControlChannel)
                    publisher.Take(track, channel == track.ControlChannel, packet.AsSpan(0, length));
            }

            return true;
        }

        reports.Clear();
        RtcpReader.Read(packet.AsSpan(0, length), reports);
        foreach (ReceptionReport report in reports) OnReport(report);
        return true;
    }

    /// <summary>Answers a request. False when the connection is to be closed afterwards.</summary>
    private async Task<bool> AnswerAsync(RequestHead request, byte[] body)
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

        string methods = host.Handler == null ? WatchMethods : AllMethods;
        switch (request.Method)
        {
            case "OPTIONS":
                await RespondAsync(request, 200, $"Public: {methods}\r\n").ConfigureAwait(false);
                return true;
            case "ANNOUNCE" when host.Handler != null:
            case "RECORD" when host.Handler != null:
            case "DESCRIBE":
            case "SETUP":
            case "PLAY":
            case "TEARDOWN":
            case "GET_PARAMETER":
            case "SET_PARAMETER":
                break;
            default:
                await RespondAsync(request, 405, $"Allow: {methods}\r\n").ConfigureAwait(false);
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
        if (request.Method == "ANNOUNCE") return await AnnounceAsync(request, body).ConfigureAwait(false);
        if (request.Method == "SETUP") return await (publisher == null ? SetupAsync(request) : SetupPublisherAsync(request)).ConfigureAwait(false);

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
            case "PLAY" when publisher == null:
                return await PlayAsync(request).ConfigureAwait(false);
            case "RECORD" when publisher != null:
                return await RecordAsync(request).ConfigureAwait(false);
            case "PLAY":
            case "RECORD":
                await RespondAsync(request, 455).ConfigureAwait(false);
                return true;
            case "TEARDOWN":
                isTornDown = true;
                if (publisher != null) publisher.Relay.WasEndedByPublisher = true;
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
        StreamRegistration registration = await FindAsync(request, request.Path).ConfigureAwait(false);
        if (registration == null) return failedLogins < ServerLimits.MaxFailedLogins;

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

        SplitTrack(request, out string path, out int trackNumber);
        if (isPlaying || (sessionId != null && path != allowed.Path))
        {
            await RespondAsync(request, 455).ConfigureAwait(false);
            return true;
        }

        StreamRegistration registration = await FindAsync(request, path).ConfigureAwait(false);
        if (registration == null) return failedLogins < ServerLimits.MaxFailedLogins;
        int trackCount = registration.Stream.Options.HasAudio ? 2 : 1;
        if (trackNumber < 0 && trackCount == 1) trackNumber = 0;

        int refusal = 0;
        if (trackNumber >= trackCount) refusal = 404;
        else if (trackNumber < 0) refusal = 459;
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

        viewer = new StreamViewer(isTcp ? ViewerTransport.RtspTcp : ViewerTransport.RtspUdp, RemoteEndPoint, allowed.Path) { IsSecure = IsSecure, Tag = reply?.Tag };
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
            await SayEndAsync().ConfigureAwait(false);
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
        head.Append(CultureInfo.InvariantCulture, $"RTSP/1.0 {statusCode} {StatusText.Of(statusCode)}\r\n");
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

    /// <summary>Ends this side of the connection, but never in the middle of something else that is being sent.</summary>
    private async Task SayEndAsync()
    {
        bool isOurs = await sending.WaitAsync(ServerLimits.CloseGrace).ConfigureAwait(false);
        try
        {
            if (isOurs) await FinishSendingAsync().ConfigureAwait(false);
            else Abort();
        }
        finally
        {
            if (isOurs) sending.Release();
        }
    }

    /// <summary>
    /// The stream at a path, if this client may watch it. Asked once per connection and stream, not for every request
    /// about it. Null when it was refused; the answer has been sent then.
    /// </summary>
    private async Task<StreamRegistration> FindAsync(RequestHead request, string path)
    {
        if (host.Handler == null)
        {
            StreamRegistration registration = host.Find(path);
            if (registration != null && (allowed == registration || host.IsAllowed(this, registration.Path, request))) return allowed = registration;
            await RespondAsync(request, registration == null ? 404 : 403).ConfigureAwait(false);
            return null;
        }

        if (allowed != null && allowed.Path == path) return allowed;
        LiveServerReply answer = await AskHandlerAsync(request, LiveServerAction.Watch, path, null).ConfigureAwait(false);
        if (answer == null) return null;
        if (answer.Stream == null || !RtpSupport.IsSupported(answer.Stream.Options))
        {
            answer.Lease?.Dispose();
            await RespondAsync(request, answer.Stream == null ? 500 : 415).ConfigureAwait(false);
            return null;
        }

        Keep(answer);
        return allowed = new StreamRegistration(path, answer.Stream);
    }

    /// <summary>Remembers the answer that counts for this connection, and gives back what an earlier one held.</summary>
    private void Keep(LiveServerReply answer)
    {
        reply?.Lease?.Dispose();
        reply = answer;
    }

    /// <summary>Asks the application. Null when it refused; the client has been told then.</summary>
    private async Task<LiveServerReply> AskHandlerAsync(RequestHead request, LiveServerAction action, string path, LiveMediaDescription description)
    {
        if (path == null)
        {
            await RespondAsync(request, 400).ConfigureAwait(false);
            return null;
        }

        string authorization = request["Authorization"];
        LiveServerRequest question = new LiveServerRequest(
            action,
            request.Method,
            path,
            WithoutTrack(request.Query),
            request.Headers,
            RemoteEndPoint,
            IsSecure,
            (userName, password) => (host.Options.RtspLogin & RtspLoginMethods.Digest) != 0 && realm.Length > 0
                && new Credentials(userName, password, realm).IsDigestValid(authorization, request.Method, nonce))
        {
            Description = description,
            Host = HostOf(request.Target)
        };

        LiveServerReply answer;
        ClearDeadline();
        try
        {
            answer = await host.Handler.AnswerAsync(question, Token).ConfigureAwait(false) ?? LiveServerReply.Refuse(404);
        }
        catch (Exception) when (!Token.IsCancellationRequested)
        {
            answer = LiveServerReply.Refuse(500);
        }

        KeepAlive();
        if (answer.StatusCode == 200) return answer;

        answer.Lease?.Dispose();
        string headers = string.Empty;
        if (answer.StatusCode == 401)
        {
            if (authorization.Length > 0) failedLogins++;
            realm = answer.Realm ?? "Live video";
            Credentials challenge = new Credentials(string.Empty, string.Empty, realm);
            if ((host.Options.RtspLogin & RtspLoginMethods.Digest) != 0) headers += $"WWW-Authenticate: {challenge.DigestChallenge(nonce)}\r\n";
            if ((host.Options.RtspLogin & RtspLoginMethods.Basic) != 0) headers += $"WWW-Authenticate: {challenge.BasicChallenge}\r\n";
        }
        else if (answer.Headers.TryGetValue("Location", out string location))
        {
            headers = $"Location: {location}\r\n";
        }

        await RespondAsync(request, answer.StatusCode, headers).ConfigureAwait(false);
        return null;
    }

    private async Task<bool> AnnounceAsync(RequestHead request, byte[] body)
    {
        if (sessionId != null || publisher != null || allowed != null)
        {
            await RespondAsync(request, 455).ConfigureAwait(false);
            return true;
        }

        SessionDescriptionReader description = SessionDescriptionReader.Read(body);
        if (description.Video == null)
        {
            await RespondAsync(request, 415).ConfigureAwait(false);
            return true;
        }

        LiveServerReply answer = await AskHandlerAsync(request, LiveServerAction.Publish, request.Path, description.Description).ConfigureAwait(false);
        if (answer == null) return failedLogins < ServerLimits.MaxFailedLogins;
        Keep(answer);
        if (answer.Relay == null)
        {
            await RespondAsync(request, 500).ConfigureAwait(false);
            return false;
        }

        publisher = new PublisherSession(description, answer.Relay, request.Path);
        host.MakePublisher(this);
        StringBuilder headers = new StringBuilder();
        foreach (KeyValuePair<string, string> header in answer.Headers)
        {
            if (header.Key.StartsWith("X-", StringComparison.OrdinalIgnoreCase)) headers.Append(header.Key).Append(": ").Append(header.Value).Append("\r\n");
        }

        foreach (string address in answer.ViewerAddresses ?? []) headers.Append(ViewerAccess.AddressHeader).Append(": ").Append(address).Append("\r\n");
        await RespondAsync(request, 200, headers.ToString()).ConfigureAwait(false);
        return true;
    }

    private async Task<bool> SetupPublisherAsync(RequestHead request)
    {
        if (sessionId != null && SessionOf(request) != sessionId)
        {
            await RespondAsync(request, 454).ConfigureAwait(false);
            return true;
        }

        MediaTrackInfo info = isRecording ? null : publisher.Find(request.Target);
        if (info == null)
        {
            await RespondAsync(request, isRecording ? 455 : 404).ConfigureAwait(false);
            return true;
        }

        TransportRequest transport = TransportRequest.Choose(request["Transport"], host.UdpPorts != null);
        if (transport == null || (publisher.Tracks.Count > 0 && transport.IsTcp != isTcp))
        {
            await RespondAsync(request, 461).ConfigureAwait(false);
            return true;
        }

        isTcp = transport.IsTcp;
        sessionId ??= NewName();
        PublisherTrack track = publisher.Add(info, isUdp: !isTcp);
        string way;
        if (isTcp)
        {
            int first = transport.MediaChannel < 0 ? (publisher.Tracks.Count - 1) * 2 : transport.MediaChannel;
            track.MediaChannel = first;
            track.ControlChannel = transport.MediaChannel < 0 ? first + 1 : transport.ControlChannel;
            way = $"RTP/AVP/TCP;unicast;interleaved={track.MediaChannel}-{track.ControlChannel}";
        }
        else
        {
            track.MediaAddress = new IPEndPoint(PeerAddress, transport.MediaPort).Serialize();
            track.ControlAddress = new IPEndPoint(PeerAddress, transport.ControlPort).Serialize();
            if (!host.TryAddPublisher(this, track)) throw new RequestFormatException(461, "The ports are in use.");
            way = $"RTP/AVP;unicast;client_port={transport.MediaPort}-{transport.ControlPort};server_port={host.UdpPorts.Port}-{host.UdpPorts.Port + 1}";
        }

        await RespondAsync(request, 200, $"Transport: {way};mode=record\r\n").ConfigureAwait(false);
        return true;
    }

    private async Task<bool> RecordAsync(RequestHead request)
    {
        if (isRecording || !publisher.HasVideo)
        {
            await RespondAsync(request, isRecording ? 200 : 455).ConfigureAwait(false);
            return true;
        }

        // Before the answer: the media may follow it at once.
        isRecording = true;
        PublisherSession session = publisher;
        session.Relay.Attach(RemoteEndPoint, IsSecure, !isTcp, Abort, () => session.PacketsLost);
        SetDeadline(Host.Options.PublisherTimeout);
        await RespondAsync(request, 200).ConfigureAwait(false);
        media = Task.Run(SendReportsAsync);
        return true;
    }

    /// <summary>Tells a client that sends a stream in what has arrived of it, so that it can react to losses.</summary>
    private async Task SendReportsAsync()
    {
        byte[] buffer = new byte[FrameLength + RtcpWriter.MaxLength];
        try
        {
            while (true)
            {
                await Task.Delay(Host.Options.ReportInterval, reporting.Token).ConfigureAwait(false);
                foreach (PublisherTrack track in publisher.Tracks)
                {
                    int length = publisher.WriteReport(track, buffer.AsSpan(FrameLength));
                    if (length == 0) continue;
                    if (!isTcp)
                    {
                        await host.UdpPorts.Control.SendToAsync(buffer.AsMemory(FrameLength, length), SocketFlags.None, track.ControlAddress, reporting.Token).ConfigureAwait(false);
                        continue;
                    }

                    buffer[0] = (byte)'$';
                    buffer[1] = (byte)track.ControlChannel;
                    BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), (ushort)length);
                    await SendAsync(buffer.AsMemory(0, FrameLength + length)).ConfigureAwait(false);
                }
            }
        }
        catch (Exception)
        {
            // The connection has ended, or is about to be found dead by the time limit.
        }
    }

    private void KeepAlive()
    {
        // Somebody who sends a stream in shows signs of life with the stream itself.
        if (isRecording) return;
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

    /// <summary>The host name or address the client used for this server, without the port.</summary>
    private static string HostOf(string target) => Uri.TryCreate(target, UriKind.Absolute, out Uri uri) ? uri.Host : string.Empty;

    // Some programs put the track behind the query: "/webcam?token=x/trackID=0".
    private static string WithoutTrack(string query)
    {
        int track = query.LastIndexOf("/" + SessionDescription.TrackPrefix, StringComparison.OrdinalIgnoreCase);
        return track < 0 ? query : query.Substring(0, track);
    }

    private static void SplitTrack(RequestHead request, out string path, out int trackNumber)
    {
        string address = request.Path;
        path = address;
        trackNumber = -1;
        if (address == null) return;

        address += request.Query.Substring(WithoutTrack(request.Query).Length);

        int slash = address.LastIndexOf('/');
        string last = address.Substring(slash + 1);
        if (!last.StartsWith(SessionDescription.TrackPrefix, StringComparison.OrdinalIgnoreCase)) return;
        if (!int.TryParse(last.AsSpan(SessionDescription.TrackPrefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out trackNumber))
        {
            trackNumber = int.MaxValue;
        }

        path = slash == 0 ? "/" : address.Substring(0, slash);
    }
}
