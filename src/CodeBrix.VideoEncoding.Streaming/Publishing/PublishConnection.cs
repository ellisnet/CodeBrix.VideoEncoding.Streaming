using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Packets;
using CodeBrix.VideoEncoding.Streaming.Rtp;
using CodeBrix.VideoEncoding.Streaming.Rtsp;
using CodeBrix.VideoEncoding.Streaming.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Publishing;

/// <summary>
/// One connection to an RTSP server that takes streams in (RFC 2326: ANNOUNCE, SETUP, RECORD). It is used once; the
/// publisher makes a new one for every attempt.
/// </summary>
internal sealed class PublishConnection : IAsyncDisposable
{
    private const int LargestControlPacket = 2048;

    private readonly LiveStream stream;
    private readonly PublishAddress address;
    private readonly RtspPublisherOptions options;
    private readonly LoginAnswer login;
    private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
    private readonly SemaphoreSlim sending = new SemaphoreSlim(1, 1);
    private readonly TaskCompletionSource goodbyeAnswered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    private Stream connection;
    private ConnectionReader reader;
    private TimedWriter writer;
    private IPEndPoint server;
    private IPAddress ownAddress;
    private PublisherUdpTransport udp;
    private RtpTrack video;
    private RtpTrack audio;
    private StreamViewer viewer;
    private string session;
    private TimeSpan keepAliveInterval;
    private int lastRequest;
    private int goodbyeRequest = -1;
    private int answeredRequest;

    public PublishConnection(LiveStream stream, PublishAddress address, RtspPublisherOptions options)
    {
        this.stream = stream;
        this.address = address;
        this.options = options;
        keepAliveInterval = options.MaxKeepAliveInterval;
        string userName = options.UserName ?? address.UserName;
        if (userName != null) login = new LoginAnswer(userName, options.UserName != null ? options.Password : address.Password);
    }

    /// <summary>Connects and gets the server ready to take the stream.</summary>
    /// <exception cref="RtspPublishException">The server did not answer in time, or refused.</exception>
    public async Task ConnectAsync(CancellationToken stop)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(stop);
        using CancellationTokenRegistration end = limit.Token.UnsafeRegister(static state => ((CancellationTokenSource)state).Cancel(), lifetime);
        limit.CancelAfter(options.ConnectTimeout);
        try
        {
            await OpenAsync().ConfigureAwait(false);
            await AnnounceAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw new RtspPublishException($"The server {address.Host}:{address.Port} was not ready within {options.ConnectTimeout.TotalSeconds:0.#} seconds.");
        }
    }

    /// <summary>
    /// Sends the stream. Returns when the stream has ended, <paramref name="stop" /> is cancelled, or the application
    /// has disconnected the viewer that stands for the server.
    /// </summary>
    /// <exception cref="RtspPublishException">The server has ended the connection.</exception>
    public async Task PublishAsync(CancellationToken stop)
    {
        viewer = new StreamViewer(ViewerTransport.RtspPublish, server, address.Path);
        ViewerQueue<MediaPacket> queue = stream.JoinPackets(viewer);
        if (queue == null) return;

        writer.Timeout = stream.Options.ViewerTimeout;
        List<Task> tasks = new List<Task>();
        try
        {
            using CancellationTokenRegistration end = viewer.Token.UnsafeRegister(static state => ((CancellationTokenSource)state).Cancel(), lifetime);
            using CancellationTokenRegistration stopping = stop.UnsafeRegister(static state => ((StreamViewer)state).End(discard: true, ServerLimits.EndGrace), viewer);
            stream.Announce(viewer);
            udp?.Start(viewer, lifetime.Token);
            tasks.Add(Task.Run(() => SendMediaAsync(queue)));
            tasks.Add(ReadAsync());
            tasks.Add(KeepAliveAsync());
            if (udp != null) _ = ObserveAsync(udp.ReceiveAsync(OnReport, lifetime.Token));
            await (await Task.WhenAny(tasks).ConfigureAwait(false)).ConfigureAwait(false);
        }
        catch (Exception) when (viewer.IsEnding)
        {
            // It did not finish in the time it was given, or the server closed first. Over is over.
        }
        finally
        {
            await lifetime.CancelAsync().ConfigureAwait(false);
            foreach (Task task in tasks) await ObserveAsync(task).ConfigureAwait(false);
            stream.Leave(viewer);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await lifetime.CancelAsync().ConfigureAwait(false);
        if (connection != null) await connection.DisposeAsync().ConfigureAwait(false);
        udp?.Dispose();
        writer?.Dispose();
    }

    private static async Task ObserveAsync(Task task)
    {
        try
        {
            await task.ConfigureAwait(false);
        }
        catch (Exception)
        {
            // What ended the connection has been reported by the task that saw it first.
        }
    }

    private async Task OpenAsync()
    {
        Socket socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        try
        {
            socket.NoDelay = true;
            socket.SendBufferSize = ServerLimits.SendBufferSize;
            await socket.ConnectAsync(address.Host, address.Port, lifetime.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            socket.Dispose();
            throw;
        }

        connection = new NetworkStream(socket, ownsSocket: true);
        server = (IPEndPoint)socket.RemoteEndPoint;
        if (server.Address.IsIPv4MappedToIPv6) server = new IPEndPoint(server.Address.MapToIPv4(), server.Port);
        ownAddress = ((IPEndPoint)socket.LocalEndPoint).Address;
        if (ownAddress.IsIPv4MappedToIPv6) ownAddress = ownAddress.MapToIPv4();
        if (address.IsSecure)
        {
            SslStream secure = new SslStream(connection);
            connection = secure;
            await secure.AuthenticateAsClientAsync(
                new SslClientAuthenticationOptions
                {
                    TargetHost = address.Host,
                    RemoteCertificateValidationCallback = options.ServerCertificateCheck
                },
                lifetime.Token).ConfigureAwait(false);
        }

        reader = new ConnectionReader(connection);
        writer = new TimedWriter(connection, options.ConnectTimeout, lifetime.Token);
    }

    private async Task AnnounceAsync()
    {
        bool hasAudio = stream.Options.HasAudio;
        byte[] description = Encoding.UTF8.GetBytes(SessionDescription.Build(stream.Options, ownAddress));
        await AskAsync("ANNOUNCE", address.Url, "Content-Type: application/sdp\r\n", description).ConfigureAwait(false);
        if (options.UseUdp) udp = new PublisherUdpTransport(server.Address, hasAudio);
        video = await SetupAsync(isVideo: true).ConfigureAwait(false);
        if (hasAudio) audio = await SetupAsync(isVideo: false).ConfigureAwait(false);
        await AskAsync("RECORD", address.Url, "Range: npt=0.000-\r\n").ConfigureAwait(false);
    }

    private async Task<RtpTrack> SetupAsync(bool isVideo)
    {
        int channel = isVideo ? 0 : 2;
        string way = udp == null
            ? $"RTP/AVP/TCP;unicast;interleaved={channel}-{channel + 1};mode=record"
            : $"RTP/AVP;unicast;client_port={udp.PortOf(isVideo)}-{udp.PortOf(isVideo) + 1};mode=record";
        string url = $"{address.Url}/{SessionDescription.TrackPrefix}{(isVideo ? 0 : 1)}";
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
            throw new RtspPublishException("The server did not say to which UDP ports to send. Try without UseUdp.");
        return new RtpTrack(isVideo, ssrc)
        {
            MediaAddress = new IPEndPoint(server.Address, mediaPort).Serialize(),
            ControlAddress = new IPEndPoint(server.Address, controlPort).Serialize()
        };
    }

    private void TakeSession(ResponseHead answer)
    {
        string[] fields = answer["Session"].Split(';');
        if (fields[0].Trim().Length > 0) session = fields[0].Trim();
        foreach (string field in fields)
        {
            string text = field.Trim();
            if (!text.StartsWith("timeout=", StringComparison.OrdinalIgnoreCase)) continue;
            if (!int.TryParse(text.AsSpan(8), NumberStyles.None, CultureInfo.InvariantCulture, out int seconds) || seconds < 1) continue;
            TimeSpan half = TimeSpan.FromSeconds(seconds / 2.0);
            if (half < keepAliveInterval) keepAliveInterval = half;
        }
    }

    /// <summary>Sends a request and waits for its answer. Only while nothing else reads from the connection.</summary>
    private async Task<ResponseHead> AskAsync(string method, string url, string headers, byte[] body = null)
    {
        for (int attempt = 1; ; attempt++)
        {
            await RequestAsync(method, url, headers, body).ConfigureAwait(false);
            ResponseHead answer;
            do answer = await ReadAnswerAsync(null).ConfigureAwait(false);
            while (answer == null);

            if (answer.StatusCode is >= 200 and < 300) return answer;
            if (answer.StatusCode == 401 && attempt == 1 && login != null && login.TryAccept(answer.All("WWW-Authenticate"))) continue;
            throw new RtspPublishException(answer.StatusCode, Explain(method, answer));
        }
    }

    private string Explain(string method, ResponseHead answer) => answer.StatusCode switch
    {
        401 when login == null => "The server asks for a user name and password.",
        401 => "The server did not accept the user name and password.",
        403 => $"The server does not allow publishing to {address.Url}.",
        461 when options.UseUdp => "The server does not take media over UDP. Switch UseUdp off.",
        461 => "The server does not take media over TCP. Try UseUdp.",
        _ => $"The server refused the stream: {answer.StatusCode} {answer.Reason} ({method})."
    };

    private async ValueTask<int> RequestAsync(string method, string url, string headers = "", byte[] body = null)
    {
        await sending.WaitAsync(lifetime.Token).ConfigureAwait(false);
        try
        {
            int number = ++lastRequest;
            if (method == "TEARDOWN") Volatile.Write(ref goodbyeRequest, number);
            StringBuilder text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"{method} {url} RTSP/1.0\r\nCSeq: {number}\r\nUser-Agent: CodeBrix.VideoEncoding.Streaming\r\n");
            if (session != null) text.Append("Session: ").Append(session).Append("\r\n");
            if (login != null)
            {
                lock (login) text.Append(login.HeaderFor(method, url));
            }

            text.Append(headers);
            if (body != null) text.Append(CultureInfo.InvariantCulture, $"Content-Length: {body.Length}\r\n");
            byte[] head = Encoding.Latin1.GetBytes(text.Append("\r\n").ToString());
            byte[] request = new byte[head.Length + (body?.Length ?? 0)];
            head.CopyTo(request, 0);
            body?.CopyTo(request, head.Length);
            await writer.WriteAsync(request).ConfigureAwait(false);
            return number;
        }
        finally
        {
            sending.Release();
        }
    }

    /// <summary>Reads the next thing the server sends. Null when it was not an answer.</summary>
    private async ValueTask<ResponseHead> ReadAnswerAsync(byte[] control)
    {
        int next = await reader.PeekAsync(lifetime.Token).ConfigureAwait(false);
        if (next == '$')
        {
            await ReadInterleavedAsync(control ?? new byte[LargestControlPacket]).ConfigureAwait(false);
            return null;
        }

        ResponseHead head = next < 0
            ? null
            : await reader.ReadHeadAsync(static bytes => ResponseHead.Parse(bytes), lifetime.Token).ConfigureAwait(false);
        if (head == null || !await reader.SkipAsync(head.ContentLength(), lifetime.Token).ConfigureAwait(false)) throw Closed();
        return head.StatusCode == 0 ? null : head;
    }

    private async ValueTask ReadInterleavedAsync(byte[] control)
    {
        if (!await reader.ReadAsync(control.AsMemory(0, 4), lifetime.Token).ConfigureAwait(false)) throw Closed();
        int length = BinaryPrimitives.ReadUInt16BigEndian(control.AsSpan(2));
        bool isComplete = length > control.Length
            ? await reader.SkipAsync(length, lifetime.Token).ConfigureAwait(false)
            : await reader.ReadAsync(control.AsMemory(0, length), lifetime.Token).ConfigureAwait(false);
        if (!isComplete) throw Closed();

        // What it says about losses is of no interest here: inside a TCP connection nothing is lost.
    }

    private async Task ReadAsync()
    {
        byte[] control = new byte[LargestControlPacket];
        while (true)
        {
            ResponseHead answer = await ReadAnswerAsync(control).ConfigureAwait(false);
            if (answer == null) continue;

            _ = int.TryParse(answer["CSeq"], NumberStyles.None, CultureInfo.InvariantCulture, out int number);
            Volatile.Write(ref answeredRequest, number);
            if (number == Volatile.Read(ref goodbyeRequest)) goodbyeAnswered.TrySetResult();
            else if (answer.StatusCode == 454) throw new RtspPublishException(454, "The server has ended the session.");
            else if (answer.StatusCode == 401 && login != null)
            {
                // The question has a time limit on some servers. The next sign of life answers the new one.
                lock (login) login.TryAccept(answer.All("WWW-Authenticate"));
            }
        }
    }

    /// <summary>Shows the server regularly that the publisher is alive, and over UDP finds out whether the server is.</summary>
    private async Task KeepAliveAsync()
    {
        while (true)
        {
            int number = await RequestAsync("OPTIONS", address.Url).ConfigureAwait(false);
            await Task.Delay(keepAliveInterval, lifetime.Token).ConfigureAwait(false);

            // Over TCP a dead server shows in the media that it no longer takes, whatever it thinks of this request.
            if (udp != null && Volatile.Read(ref answeredRequest) < number)
                throw new RtspPublishException($"The server has not answered for {keepAliveInterval.TotalSeconds:0.#} seconds.");
        }
    }

    private void OnReport(ReceptionReport report)
    {
        if (report.Ssrc == video.Ssrc && video.NoteLoss(report.PacketsLost)) stream.RequestKeyFrame();
    }

    private async Task SendMediaAsync(ViewerQueue<MediaPacket> queue)
    {
        OpusHeaderInfo.TryRead(stream.Options.OpusHeader.Span, out OpusHeaderInfo opus);
        IRtpTransport transport = udp != null ? udp : new InterleavedTransport(SendInterleavedAsync);
        RtpSender sender = new RtpSender(
            video,
            audio,
            transport,
            () => stream.StartedAtUtc,
            opus.PreSkip,
            options.MaxPacketSize,
            options.ReportInterval,
            Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12)));
        await sender.RunAsync(queue, lifetime.Token).ConfigureAwait(false);

        // The stream has ended, or the publisher stops: take leave properly, so that the path is free at once.
        await sender.SendGoodbyeAsync().ConfigureAwait(false);
        await RequestAsync("TEARDOWN", address.Url).ConfigureAwait(false);
        await Task.WhenAny(goodbyeAnswered.Task, Task.Delay(ServerLimits.CloseGrace, lifetime.Token)).ConfigureAwait(false);
    }

    private async ValueTask SendInterleavedAsync(ReadOnlyMemory<byte> data)
    {
        await sending.WaitAsync(lifetime.Token).ConfigureAwait(false);
        try
        {
            await writer.WriteAsync(data).ConfigureAwait(false);
            viewer.AddBytesSent(data.Length);
        }
        finally
        {
            sending.Release();
        }
    }

    private static RtspPublishException Closed() => new RtspPublishException("The server closed the connection.");
}
