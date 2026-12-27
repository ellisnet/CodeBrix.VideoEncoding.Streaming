using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

namespace CodeBrix.VideoEncoding.Streaming.Core.Client;

/// <summary>One connection to an RTSP server from which a stream is received (DESCRIBE, SETUP, PLAY). It is used once.</summary>
internal sealed class ReceiveConnection : RtspClientConnection
{
    private const int FrameLength = 4;

    // Packets of a key frame come in a burst; the system's usual buffer for UDP is too small for it.
    private const int UdpReceiveBuffer = 2 * 1024 * 1024;

    private readonly object sync = new object();
    private readonly RtspReceiverOptions options;
    private readonly string name = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly ReceiveClock clock = new ReceiveClock(RtpTrack.VideoClockRate, Packets.OpusPacketLength.Rate);
    private readonly List<Track> tracks = new List<Track>();
    private readonly List<LivePacket> early = new List<LivePacket>();
    private readonly TaskCompletionSource ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    private Action<LivePacket> onPacket;
    private string playUrl;
    private long lastMedia;

    public ReceiveConnection(RtspAddress address, RtspReceiverOptions options)
        : base(address, options.UserName, options.Password, options.ConnectTimeout, options.MaxKeepAliveInterval, options.CertificateCheck())
    {
        this.options = options;
    }

    public LiveMediaDescription Description { get; private set; }

    public IPEndPoint RemoteEndPoint => Server;

    public long BytesReceived => Sum(static receiver => receiver.BytesReceived);

    public long PacketsLost => Sum(static receiver => receiver.PacketsLost);

    /// <summary>
    /// Passes the packets on, one after the other. Returns when the server says that the stream has ended.
    /// </summary>
    /// <exception cref="OperationCanceledException">The caller has cancelled.</exception>
    /// <exception cref="RtspConnectionException">The connection was lost, or nothing has come for too long.</exception>
    public async Task ReceiveAsync(Action<LivePacket> handler, CancellationToken stop)
    {
        lock (sync)
        {
            onPacket = handler;
            foreach (LivePacket packet in early) handler(packet);
            early.Clear();
        }

        Volatile.Write(ref lastMedia, Environment.TickCount64);
        TaskCompletionSource stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using CancellationTokenRegistration stopping = stop.UnsafeRegister(static state => ((TaskCompletionSource)state).TrySetResult(), stopped);
        List<Task> tasks = new List<Task> { ReadAsync(), KeepAliveAsync(checksAnswers: options.UseUdp), WatchAsync(), ReportAsync() };
        foreach (Track track in tracks)
        {
            if (track.Ports == null) continue;
            tasks.Add(ReceiveUdpAsync(track, isControl: false));
            tasks.Add(ReceiveUdpAsync(track, isControl: true));
        }

        try
        {
            Task first = await Task.WhenAny([.. tasks, ended.Task, stopped.Task]).ConfigureAwait(false);
            if (first == ended.Task || first == stopped.Task) await TakeLeaveAsync().ConfigureAwait(false);

            // A server may close right after its farewell; that is no loss.
            else if (!ended.Task.IsCompleted) await first.ConfigureAwait(false);
        }
        finally
        {
            await Lifetime.CancelAsync().ConfigureAwait(false);
            foreach (Task task in tasks) await ObserveAsync(task).ConfigureAwait(false);
        }

        if (!ended.Task.IsCompleted) stop.ThrowIfCancellationRequested();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync().ConfigureAwait(false);
        foreach (Track track in tracks) track.Ports?.Dispose();
    }

    protected override async Task PrepareAsync()
    {
        ResponseHead answer = await AskAsync("DESCRIBE", Address.Url, "Accept: application/sdp\r\n").ConfigureAwait(false);
        SessionDescriptionReader session = SessionDescriptionReader.Read(answer.Body);
        if (session.Video == null)
            throw new RtspConnectionException(415, $"The stream has no VP8 video. It holds: {session.OtherFormats}.");

        Description = session.Description;
        string found = answer["Content-Base"];
        if (found.Length == 0) found = answer["Content-Location"];
        if (!found.Contains("://", StringComparison.Ordinal)) found = Address.Url;
        playUrl = Combine(found, session.Control);

        await SetupAsync(session.Video).ConfigureAwait(false);
        if (session.Audio != null) await SetupAsync(session.Audio).ConfigureAwait(false);
        await AskAsync("PLAY", playUrl, "Range: npt=0.000-\r\n").ConfigureAwait(false);
        foreach (Track track in tracks) await OpenWayBackAsync(track).ConfigureAwait(false);
    }

    protected override string Explain(string method, ResponseHead answer) => answer.StatusCode switch
    {
        401 when !HasLogin => "The server asks for a user name and password.",
        401 => "The server did not accept the user name and password.",
        403 => $"The server does not allow watching {Address.SafeUrl}.",
        404 => $"There is no stream at {Address.SafeUrl}.",
        461 when options.UseUdp => "The server does not send media over UDP. Switch UseUdp off.",
        461 => "The server does not send media over TCP. Try UseUdp.",
        _ => $"The server refused to send the stream: {answer.StatusCode} {answer.Reason} ({method})."
    };

    protected override void OnInterleaved(int channel, ReadOnlySpan<byte> packet)
    {
        foreach (Track track in tracks)
        {
            if (channel == track.MediaChannel) Take(track, isControl: false, packet);
            else if (channel == track.ControlChannel) Take(track, isControl: true, packet);
        }
    }

    /// <summary>
    /// The address of a part. RTSP programs simply put the two together, whatever the general rules for addresses say.
    /// </summary>
    private static string Combine(string start, string control)
    {
        if (control.Length == 0 || control == "*") return start;
        if (control.Contains("://", StringComparison.Ordinal)) return control;
        return start.EndsWith('/') || control.StartsWith('/') ? start + control : $"{start}/{control}";
    }

    private async Task SetupAsync(MediaTrackInfo info)
    {
        int channel = tracks.Count * 2;
        Track track = new Track(new RtpTrackReceiver(info.IsVideo, info.PayloadType, clock, options.UseUdp, Deliver))
        {
            MediaChannel = options.UseUdp ? -1 : channel,
            ControlChannel = options.UseUdp ? -1 : channel + 1
        };

        string way = $"RTP/AVP/TCP;unicast;interleaved={channel}-{channel + 1}";
        if (options.UseUdp)
        {
            IPAddress any = Server.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any;
            track.Ports = UdpPortPair.Open(any, 0);
            track.Ports.Media.ReceiveBufferSize = UdpReceiveBuffer;
            way = $"RTP/AVP;unicast;client_port={track.Ports.Port}-{track.Ports.Port + 1}";
        }

        // Known before the server is asked, so that nothing it sends early is lost.
        tracks.Add(track);
        ResponseHead answer = await AskAsync("SETUP", Combine(playUrl, info.Control), $"Transport: {way}\r\n").ConfigureAwait(false);
        TakeSession(answer);
        string transport = answer["Transport"];
        if (!options.UseUdp)
        {
            if (!TransportAnswer.TryReadPair(transport, "interleaved", byte.MaxValue, out int media, out int control)) return;
            track.MediaChannel = media;
            track.ControlChannel = control;
        }
        else if (TransportAnswer.TryReadPair(transport, "server_port", ushort.MaxValue, out int mediaPort, out int controlPort))
        {
            track.ServerMedia = new IPEndPoint(Server.Address, mediaPort);
            track.ServerControl = new IPEndPoint(Server.Address, controlPort);
        }
        else
        {
            throw new RtspConnectionException("The server did not say from which UDP ports it sends. Try without UseUdp.");
        }
    }

    /// <summary>Firewalls let UDP packets in only from where something has been sent to.</summary>
    private async Task OpenWayBackAsync(Track track)
    {
        if (track.Ports == null) return;
        byte[] nothing = [0x80, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];
        await SendUdpAsync(track.Ports.Media, nothing, track.ServerMedia).ConfigureAwait(false);
        await SendUdpAsync(track.Ports.Control, nothing.AsMemory(0, 8), track.ServerControl).ConfigureAwait(false);
    }

    private async Task SendUdpAsync(Socket socket, ReadOnlyMemory<byte> packet, IPEndPoint target)
    {
        try
        {
            await socket.SendToAsync(packet, SocketFlags.None, target, Lifetime.Token).ConfigureAwait(false);
        }
        catch (SocketException)
        {
            // UDP promises nothing. If it matters, no media comes, and that is noticed.
        }
    }

    private async Task ReceiveUdpAsync(Track track, bool isControl)
    {
        Socket socket = isControl ? track.Ports.Control : track.Ports.Media;
        byte[] packet = new byte[65535];
        EndPoint anybody = new IPEndPoint(socket.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Any : IPAddress.Any, 0);
        while (true)
        {
            SocketReceiveFromResult received;
            try
            {
                received = await socket.ReceiveFromAsync(packet, SocketFlags.None, anybody, Lifetime.Token).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // The answer to something sent earlier, not the end of the socket.
                await Task.Delay(1, Lifetime.Token).ConfigureAwait(false);
                continue;
            }

            if (((IPEndPoint)received.RemoteEndPoint).Address.Equals(Server.Address)) Take(track, isControl, packet.AsSpan(0, received.ReceivedBytes));
        }
    }

    private void Take(Track track, bool isControl, ReadOnlySpan<byte> packet)
    {
        TimeSpan now = Stopwatch.GetElapsedTime(started);
        lock (sync)
        {
            if (!isControl)
            {
                Volatile.Write(ref lastMedia, Environment.TickCount64);
                track.Receiver.OnMedia(packet, now);
                return;
            }

            track.Receiver.OnControl(packet, now);
            if (!RtcpReader.HasGoodbye(packet)) return;
            track.HasEnded = true;
            if (tracks.TrueForAll(static one => one.HasEnded)) ended.TrySetResult();
        }
    }

    // Called with the lock held, through the track's receiver.
    private void Deliver(LivePacket packet)
    {
        if (onPacket == null) early.Add(packet);
        else onPacket(packet);
    }

    private async Task WatchAsync()
    {
        TimeSpan step = TimeSpan.FromMilliseconds(Math.Clamp(options.ReceiveTimeout.TotalMilliseconds / 4, 10, 1000));
        while (true)
        {
            await Task.Delay(step, Lifetime.Token).ConfigureAwait(false);
            if (Environment.TickCount64 - Volatile.Read(ref lastMedia) >= options.ReceiveTimeout.TotalMilliseconds)
                throw new RtspConnectionException($"The server has sent nothing for {options.ReceiveTimeout.TotalSeconds:0.#} seconds.");
        }
    }

    /// <summary>Tells the server regularly what has arrived; a server may then ask its encoder for a key frame.</summary>
    private async Task ReportAsync()
    {
        byte[] buffer = new byte[FrameLength + RtcpWriter.MaxLength];
        while (true)
        {
            await Task.Delay(options.ReportInterval, Lifetime.Token).ConfigureAwait(false);
            foreach (Track track in tracks)
            {
                int length;
                lock (sync) length = track.Receiver.WriteReport(buffer.AsSpan(FrameLength), name, Stopwatch.GetElapsedTime(started));
                if (length == 0) continue;
                if (track.Ports != null)
                {
                    await SendUdpAsync(track.Ports.Control, buffer.AsMemory(FrameLength, length), track.ServerControl).ConfigureAwait(false);
                    continue;
                }

                buffer[0] = (byte)'$';
                buffer[1] = (byte)track.ControlChannel;
                BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(2), (ushort)length);
                await SendInterleavedAsync(buffer.AsMemory(0, FrameLength + length)).ConfigureAwait(false);
            }
        }
    }

    private async Task TakeLeaveAsync()
    {
        try
        {
            await RequestAsync("TEARDOWN", playUrl).ConfigureAwait(false);
            await Task.WhenAny(GoodbyeAnswered.Task, Task.Delay(ServerLimits.CloseGrace, Lifetime.Token)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The server was faster, or has gone.
        }
    }

    private long Sum(Func<RtpTrackReceiver, long> value)
    {
        long sum = 0;
        foreach (Track track in tracks.ToArray()) sum += value(track.Receiver);
        return sum;
    }

    private sealed class Track
    {
        public Track(RtpTrackReceiver receiver)
        {
            Receiver = receiver;
        }

        public RtpTrackReceiver Receiver { get; }

        public int MediaChannel { get; set; }

        public int ControlChannel { get; set; }

        /// <summary>UDP only, null otherwise.</summary>
        public UdpPortPair Ports { get; set; }

        public IPEndPoint ServerMedia { get; set; }

        public IPEndPoint ServerControl { get; set; }

        public bool HasEnded { get; set; }
    }
}
