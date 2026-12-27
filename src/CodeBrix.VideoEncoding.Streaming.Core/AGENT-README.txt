================================================================================
AGENT-README: CodeBrix.VideoEncoding.Streaming.Core
A Guide for AI Coding Agents - CONSUMING the CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever NuGet package
================================================================================

OVERVIEW
========
CodeBrix.VideoEncoding.Streaming.Core sends live video and sound to many
viewers, and takes live streams in from other computers. All packets are ALREADY
ENCODED (VP8 or VP9 video, Opus sound). Viewers open an address in VLC, a web
browser or another player:
    http(s)://host:8080/path     live WebM over HTTP (HttpLiveServer)
    rtsp(s)://host:8554/path     RTSP / RTP, VP8 only (RtspLiveServer)

SENDING
    encoder --> LiveStream --+--> HttpLiveServer   many streams, many viewers
                (one per     +--> RtspLiveServer   the same
                 programme)  +--> RtspPublisher    to somebody else's server
                             +--> LiveStream.WriteWebMAsync(Stream), for an
                                  application with its own web server
One LiveStream can take several of these ways at once; it is encoded once.

RECEIVING (RTSP, VP8 and Opus)
    RtspReceiver            fetches from a server: LivePacket by LivePacket
    LiveStreamRelay         makes a LiveStream of such packets, not decoding them
    ILiveServerHandler      the application decides about every request to a
                            server, and may let others publish to it

Related packages: CodeBrix.VideoEncoding.Streaming.MitLicenseForever adds
overlays and the streaming of video files. For a complete relay server with
users, paths and settings use
CodeBrix.VideoEncoding.StreamServer.MitLicenseForever instead of writing a
handler.

The library never touches a camera, a microphone or an encoder. It is fully
managed and uses plain sockets: no web framework, no native code, no
administrator rights.

Target framework: .NET 10 or later.

INSTALLATION
============
    dotnet add package CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever

PackageId:  CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever
Assembly:   CodeBrix.VideoEncoding.Streaming.Core
License:    MIT

Dependency (arrives automatically): CodeBrix.VideoProcessing.Core.MitLicenseForever
(EncodedVideoPacket, VideoCodecIds, FrameRate, the colour enums).

Encoders that produce exactly what this package takes, added separately:
    CodeBrix.VideoEncoding.Vpx.BsdLicenseForever     VP8 and VP9
    CodeBrix.Audio.Opus.BsdLicenseForever            Opus (OpusPacketEncoder)

KEY NAMESPACES / USINGS
=======================
    using CodeBrix.VideoEncoding.Streaming.Core;           // everything in this
                                                      // package
    using CodeBrix.VideoProcessing.Core.Encoding;     // EncodedVideoPacket,
                                                      // VideoCodecIds
    using CodeBrix.VideoProcessing.Core.Media;        // FrameRate, colour enums
    using System.Net;                                 // IPAddress, IPEndPoint

CORE API REFERENCE
==================

LiveStreamOptions
-----------------
    string Name = "Live"                  title shown by players
    string VideoCodecId = VideoCodecIds.Vp8      or VideoCodecIds.Vp9
    int Width, int Height                 REQUIRED; fixed for the stream's life
    FrameRate FrameRate                   information for players only
    VideoColorMatrix ColorMatrix; VideoColorRange ColorRange;
    VideoColorPrimaries ColorPrimaries; VideoColorTransfer ColorTransfer
                                          written to WebM; Unspecified = left out.
                                          See COLOURS
    ReadOnlyMemory<byte> OpusHeader       the "OpusHead" bytes of the sound
                                          (OpusPacketEncoder.IdentificationHeader)
                                          empty = the stream has NO sound
    TimeSpan MinKeyFrameRequestInterval   1 s    (0 .. 1 h)
    TimeSpan MaxViewerBacklog             5 s    (100 ms .. 1 h)
    TimeSpan ViewerTimeout                15 s   (100 ms .. 1 h)
    TimeSpan InterleaveDelay              150 ms (0 .. 5 s)
    Checked and copied by the LiveStream constructor.

LiveStream : IDisposable
------------------------
    LiveStream(LiveStreamOptions options)
        ArgumentNullException / ArgumentException (ParamName = the option)
    void WriteVideo(in EncodedVideoPacket packet, TimeSpan captureTime)
        Every packet of the encoder, in order, none left out. The packet's own
        Timestamp is NOT used. ArgumentException for an empty packet.
    void WriteAudio(ReadOnlyMemory<byte> opusPacket, TimeSpan captureTime)
        captureTime = capture time of the packet's first sample; see SampleClock.
        InvalidOperationException when OpusHeader was empty; ArgumentException
        when the bytes are not an Opus packet.
    bool TakeKeyFrameRequest()
        Call once per frame; pass the result to Encode(frame, forceKeyFrame).
        Asking takes the request away.
    void RequestKeyFrame()                as if a viewer had joined
    int ViewerCount; bool HasViewers; bool IsCompleted
    IReadOnlyList<StreamViewer> GetViewers()      a snapshot
    string Name, VideoCodecId; int Width, Height; bool HasAudio
    TimeSpan AudioOffset = 0              moves the sound against the picture, to
                                          correct a device that is slower than the
                                          other: positive = sound later. Any time,
                                          any thread; up to MaxAudioOffset (2 s)
                                          either way
    event EventHandler<StreamViewerEventArgs> ViewerConnected, ViewerDisconnected
        Background thread, never under a lock; exceptions are ignored. The
        viewer gets nothing until the ViewerConnected handlers have returned.
    Task WriteWebMAsync(Stream destination, CancellationToken cancellationToken)
        One viewer on a stream of yours; content type video/webm. Ends normally
        when the stream completes or the viewer is disconnected. Throws
        OperationCanceledException (your token), TimeoutException (destination
        accepted nothing for ViewerTimeout), InvalidOperationException (stream
        already completed), or what the destination throws. Flushes after every
        write; does not close the destination.
    void Complete()
        Viewers get what is queued, then their connections close. Returns at
        once. Later WriteVideo / WriteAudio calls are ignored, so capture
        threads may still be running.
    void Dispose()                        the same as Complete()

    Threads: every member may be called from any thread. WriteVideo and
    WriteAudio never wait for a viewer or for the network.
    Memory: packet bytes are shared by all viewers and NOT copied. Do not change
    or reuse them after the call.

SampleClock
-----------
    SampleClock(int sampleRate)           the CAPTURE rate
    void AddCaptured(TimeSpan firstSampleTime, int frameCount)
        for every block given to the audio encoder, in order; frameCount =
        samples per channel
    TimeSpan GetCaptureTime(long position, int positionRate)
        e.g. GetCaptureTime(opusPacket.FirstSample, 48000). Opus positions
        always count at 48000, whatever the capture rate.
        InvalidOperationException before the first AddCaptured.
    One clock per audio encoder: both must count from the same first sample.

LiveServerOptions
-----------------
    IPAddress ListenAddress = IPAddress.Loopback    THIS COMPUTER ONLY.
                                          Any = all IPv4 networks; IPv6Any = all
                                          IPv6 and IPv4 networks
    int? Port                             null = 8080 (HTTP) / 8554 (RTSP);
                                          0 = any free port (read LocalEndPoint)
    int MaxViewers = 16                   per server, over all its streams
    string UserName, Password             both or neither; null = open. HTTP
                                          Basic, RTSP Digest
    ServerCertificate Certificate = null  with one, the server speaks https:// or
                                          rtsps:// ONLY; for both forms run two
                                          servers with the same streams
    string Realm = "Live video"
    Func<StreamAccessRequest, bool> AllowConnection
                                          asked after the log-in; an exception
                                          means no. Background thread, possibly
                                          several at once. RTSP asks once per
                                          connection and stream
    RTSP only:
    int MaxPacketSize = 1200              whole RTP packet, 256..65000 bytes
    int UdpPort = 0                       even; the next port is used too;
                                          0 = any free pair
    bool AllowUdp = true                  false: players use TCP
    RtspLoginMethods RtspLogin = Basic    with an ILiveServerHandler: Basic,
                                          Digest or both. Digest needs the
                                          readable password on the server; tokens
                                          need Basic
    TimeSpan PublisherTimeout = 10 s      how long a publisher may send nothing
    Checked and copied by the server constructor (ArgumentException names the
    option).

StreamAccessRequest
-------------------
    IPEndPoint RemoteEndPoint; string Path; string Query (raw, "" when none);
    string UserAgent ("" when none)

HttpLiveServer, RtspLiveServer : IDisposable, IAsyncDisposable
--------------------------------------------------------------
    HttpLiveServer(LiveServerOptions options = null)
    RtspLiveServer(LiveServerOptions options = null)
    HttpLiveServer(ILiveServerHandler handler, LiveServerOptions options = null)
    RtspLiveServer(ILiveServerHandler handler, LiveServerOptions options = null)
        The handler decides instead of AddStream, UserName and AllowConnection;
        see DECIDING YOURSELF.
    void AddStream(string path, LiveStream stream)
        Before or after Start. Leading slash optional; case matters; one stream
        per path (ArgumentException). RtspLiveServer: NotSupportedException for
        VP9 video and for Opus with more than two channels.
    bool RemoveStream(string path)        disconnects its viewers on this
                                          server; the stream itself goes on
    void Start()                          SocketException when a port is in use;
                                          InvalidOperationException when running
    Task StopAsync()                      orderly end of all connections; the
                                          server can be started again
    IPEndPoint LocalEndPoint              null while not running
    bool IsRunning
    void Dispose()                        cuts everything, does not wait
    ValueTask DisposeAsync()              StopAsync, then disposed
    A server never disposes or completes a stream.

ServerCertificate
-----------------
    static FromPemFiles(string certificatePath, string keyPath)
        The first file may hold the intermediate certificates too (the
        "fullchain.pem" of most tools).
    static FromPfxFile(string path, string password = null)
    static FromCertificate(X509Certificate2 certificate,
                           X509Certificate2Collection intermediates = null)
    DateTime ExpiresAt; Exception LastError
    Files are read again when they change: a renewed certificate needs no
    restart. If that fails, the old one stays and LastError says why. One object
    can serve several servers.

StreamViewer
------------
    long Id; ViewerTransport Transport; IPEndPoint RemoteEndPoint (null for
    WriteWebMAsync); string Path (null for WriteWebMAsync);
    DateTimeOffset ConnectedAt; long BytesSent; bool IsSecure
    object Tag                            from LiveServerReply.Watch
    int SkipCount                         how often it fell too far behind
    void Disconnect()

ViewerTransport:  ApplicationStream, Http, RtspUdp, RtspTcp, RtspPublish
StreamViewerEventArgs:  StreamViewer Viewer

RtspPublisher : IDisposable, IAsyncDisposable
---------------------------------------------
    RtspPublisher(LiveStream stream, string address,
                  RtspPublisherOptions options = null)
        address: rtsp://host:port/path, or rtsps:// for TLS. Default ports 554
        and 322. A user name and password may be in it (percent-encoded).
        NotSupportedException for VP9 video and for Opus with more than two
        channels; ArgumentException for an address or option that cannot work.
    void Start()                          connects in the background, and again
                                          after every loss.
                                          InvalidOperationException when running
    Task StopAsync()                      says goodbye to the server and closes;
                                          can be started again
    RtspPublisherState State              Stopped, Connecting, Publishing,
                                          Waiting (before the next attempt),
                                          Failed (given up)
    RtspConnectionException LastError        why the last attempt failed or the
                                          connection was lost; null once the
                                          server takes the stream. Message is
                                          fit for a user; int StatusCode = the
                                          server's RTSP code, or 0; bool IsLoginRefused
    IReadOnlyList<string> ViewerAddresses  where to watch, as the server said:
                                          complete addresses, the best first, with
                                          {password} in place of the password.
                                          Empty until Publishing, and when the
                                          server does not tell
    event EventHandler StateChanged       background thread
    string Address                        without user name and password
    void Dispose()                        does not wait
    ValueTask DisposeAsync()              StopAsync, then disposed

    To the stream the server is one viewer (ViewerTransport.RtspPublish) while
    the connection lasts: HasViewers is true, a key frame is requested, and
    MaxViewerBacklog and ViewerTimeout apply. The publisher stops by itself when
    the stream completes. It never disposes the stream.
    Failed follows a refused log-in or path (401, 403), or any failure when
    AutoReconnect is false.

RtspPublisherOptions
--------------------
    string UserName, Password             win over those in the address
    ViewerAccess ViewerAccess = null      who may watch, for servers that let the
                                          publisher decide (StreamServer does):
                                          ViewerAccess.Anonymous, or
                                          ViewerAccess.Login(user, password)
    bool AllowUnencryptedViewerPassword = false
                                          true is needed to send that password
                                          over rtsp:// instead of rtsps://
    bool UseUdp = false                   media inside the RTSP connection; true
                                          is for local networks only and not
                                          possible with rtsps://
    int MaxPacketSize = 1200              256..65000 bytes
    TimeSpan ConnectTimeout               10 s, until the server is ready
    bool AutoReconnect = true
    TimeSpan ReconnectDelay               1 s, doubled after every failure in a
                                          row, up to ...
    TimeSpan MaxReconnectDelay            30 s
    RemoteCertificateValidationCallback ServerCertificateCheck
                                          rtsps:// only; null = what the
                                          operating system trusts

RtspReceiver : IAsyncDisposable
-------------------------------
    RtspReceiver(string address, RtspReceiverOptions options = null)
        rtsp:// or rtsps://, with a user name and password in it if you like.
    Task<LiveMediaDescription> ConnectAsync(CancellationToken cancellationToken)
        Connects and says what the stream contains.
    Task ReceiveAsync(Action<LivePacket> onPacket, CancellationToken)
        Runs until the stream ends (returns) or breaks off (throws). onPacket is
        called for one packet after the other; it must be quick.
    Both throw RtspConnectionException { Message, StatusCode, IsLoginRefused }.
    One object is ONE connection: to connect again, create another one.
    string Address (safe to show); IPEndPoint RemoteEndPoint;
    long BytesReceived, PacketsLost

RtspReceiverOptions:  UserName, Password; bool UseUdp = false;
    TimeSpan ConnectTimeout = 20 s, ReceiveTimeout = 10 s;
    ServerCertificateCheck (as for publishing); string
    ServerCertificateFingerprint = SHA-256 in hexadecimal, for a server with a
    certificate of its own making

LiveMediaDescription:  string Name; bool HasVideo, HasAudio; int AudioChannels;
    FrameRate FrameRate
LivePacket (readonly struct)
    LivePacket(bool isVideo, ReadOnlyMemory<byte> data, TimeSpan time,
               bool isKeyFrame, bool followsLoss)
    Time: since the start of the stream, one clock for picture and sound. It can
    be slightly negative, or step back, when the sender corrects its clock.
    FollowsLoss: something before this packet is missing. Pictures from here to
    the next key frame may show damage.

LiveStreamRelay : IDisposable
-----------------------------
    LiveStreamRelay(LiveMediaDescription description,
                    LiveStreamOptions options = null)
    LiveStreamRelay(description, options, LiveStreamRelay previous)
        Goes on with the previous one's stream, so that its viewers stay; the
        previous one needs KeepStreamOpen = true. If size or sound differ, a new
        stream begins.
    void Write(LivePacket packet)
    Task<LiveStream> WaitUntilReadyAsync(CancellationToken cancellationToken)
        Waits for the first key frame, which tells the picture size. Null when the
        relay was completed before one came.
    LiveStream Stream                     null before that
    bool KeepStreamOpen = false           the stream outlives Complete()
    void Complete(), Dispose()            ends the relay (and its stream, unless
                                          KeepStreamOpen)
    void EndStream()                      ends both in any case
    void Disconnect()                     ends both and cuts the publisher off
    Task Completion; bool IsCompleted; bool WasEndedByPublisher
    long BytesReceived, PacketsLost; IPEndPoint RemoteEndPoint; bool IsSecure,
    IsUdp                                 about the publisher's connection

DECIDING YOURSELF
=================
    interface ILiveServerHandler
        ValueTask<LiveServerReply> AnswerAsync(LiveServerRequest request,
                                               CancellationToken cancellationToken)

It is asked for every HTTP request, and over RTSP once for each connection and
path, and again after each log-in. Several calls run at the same time. It may
take its time. An exception counts as a refusal with status 500.

LiveServerRequest
    LiveServerAction Action               Watch (RTSP), Publish (RTSP), Http
    string Method, Path, Query, Host, UserAgent; ReadOnlyMemory<byte> Body
    string GetHeader(name)                "" when missing
    string GetQueryValue(name)            decoded; null when missing
    IPEndPoint RemoteEndPoint; bool IsSecure
    LiveMediaDescription Description      what a publisher brings, else null
    string UserName, Password, BearerToken; bool HasLogin
    bool IsDigest                         then Password is null: ask
    bool CheckDigest(userName, password)
    new LiveServerRequest(method, path, query, headers, body, remoteEndPoint,
                          isSecure)       for a request to your own web server

LiveServerReply (static methods)
    Watch(LiveStream stream, IDisposable lease = null, object tag = null)
        lease is disposed when the viewer has gone, however it went.
    Publish(LiveStreamRelay relay, IDisposable lease = null)
    AskLogin(string realm = "Live video")     wait a moment first when a login
                                              was wrong
    Refuse(int statusCode, string message = null)     403, 404, 503 ...
    Redirect(string address)
    Content(int statusCode, string contentType, ReadOnlyMemory<byte> body)
    and for all: WithHeader(name, value); StatusCode, Headers, Stream, Body
    Task WriteBodyAsync(LiveServerRequest request, Stream destination,
                        CancellationToken)
        For your own web server: sends the stream or the body, and disposes the
        lease. Call it for EVERY reply, after status code and headers.

ViewerAccess
    static Anonymous; static Login(userName, password); bool IsAnonymous;
    string UserName, Password
    static FromRequest(LiveServerRequest request)
        What a publisher asks for; null = nothing. FormatException: refuse with
        400.
    static AddTo(LiveServerReply reply, bool accepted, params string[] addresses)
        Tells the publisher the addresses for its viewers (ViewerAddresses there).
        Put {password} where the password belongs, never the password.

TIME
====
captureTime may come from any clock that never goes backwards - Stopwatch time,
for example - as long as video and sound use THE SAME ONE. The first packet
written becomes the stream's zero.

Do not use "frame number / frame rate" as the capture time of a real camera: it
does not keep its nominal rate, and sound and picture would drift apart. That is
also why the encoder's own packet timestamps are ignored.

Sound times are smoothed: they run on by the exact length of each packet and are
steered, unnoticeably, toward the capture times. So jitter in capture times does
no harm, and the different speeds of the microphone's and the computer's clocks
are taken care of. A real gap in the sound (a device that restarted) is followed
after three packets.

The encoder's warm-up (pre-skip in the Opus header) is accounted for by the
library. Do not subtract it.

COLOURS
=======
VP8 knows one colour matrix, BT.601, and one ordinary range, limited. Encode VP8
from frames in that form (and set ColorMatrix = Bt601, ColorRange = Limited).
Over HTTP a WebM tag can announce another matrix; over RTSP nothing can, and
players then show slightly wrong colours. VP9 carries its own matrix: Bt709 is
usual for HD.

KEY FRAMES AND VIEWERS
======================
* A viewer gets nothing but the header until the next key frame, then
  everything. Its joining causes a key frame request; with an encoder that obeys
  TakeKeyFrameRequest it starts about one frame later.
* People watching a PUBLISHED stream join at the other server, which does not ask
  for key frames. They wait for the next regular one: set the encoder to at
  least one key frame every 2 to 4 seconds.
* An encoder that cannot force key frames works too: give it a regular key frame
  interval; viewers wait for the next one.
* However many viewers join, a key frame is asked for at most once per
  MinKeyFrameRequestInterval.
* Over RTSP, a player's report of lost packets causes a request as well, so the
  picture repairs itself.
* A viewer more than MaxViewerBacklog behind loses what is queued and goes on
  from the next key frame (SkipCount goes up). It sees a jump, not a growing
  delay.

SECURITY
========
* The default listens on this computer only. Opening it is one explicit setting.
* WITHOUT LiveServerOptions.Certificate NOTHING THE SERVERS SEND IS ENCRYPTED.
  HTTP Basic also shows the password to anybody who can listen in; RTSP Digest
  does not, but the video is still in the clear. Beyond a trusted network, set a
  certificate, or keep the server on the loopback address and put a TLS proxy or
  tunnel in front of the HTTP server.
* RtspPublisher encrypts with rtsps:// addresses only. Many servers ask for the
  password in the Basic form, which plain rtsp:// shows to anybody on the way.
  For a server with a self-made certificate, compare its hash in
  ServerCertificateCheck; do not simply return true.
* Behind a proxy, RemoteEndPoint is the proxy's address, and one proxy address
  shares the limit on connections that are not watching yet.
* RTSP media over UDP only goes to the address the RTSP connection came from.

COMPLETE EXAMPLES
=================

Live video and sound, over HTTP and RTSP
----------------------------------------
    using System;
    using System.Net;
    using System.Threading.Tasks;
    using CodeBrix.Audio.Opus;
    using CodeBrix.VideoEncoding.Streaming.Core;
    using CodeBrix.VideoEncoding.Vpx;
    using CodeBrix.VideoProcessing.Core.Encoding;
    using CodeBrix.VideoProcessing.Core.Frames;
    using CodeBrix.VideoProcessing.Core.Media;

    public sealed class Broadcaster : IAsyncDisposable
    {
        private readonly OpusPacketEncoder opus = new OpusPacketEncoder(
            1, 48000, new OpusEncoderOptions { Bitrate = 64_000, Profile = OpusEncodingProfile.Voice });
        private readonly SampleClock sampleClock = new SampleClock(48000);
        private readonly Vp8Encoder encoder;
        private readonly LiveStream stream;
        private readonly HttpLiveServer http;
        private readonly RtspLiveServer rtsp;

        public Broadcaster(int width, int height)
        {
            var rate = new FrameRate(30, 1);
            encoder = new Vp8Encoder(
                new VideoEncoderRequest { Width = width, Height = height, FrameRate = rate, MaxKeyFrameInterval = 120 },
                new Vp8EncoderOptions
                {
                    Deadline = VpxDeadline.Realtime,
                    RateMode = VpxRateMode.ConstantBitrate,
                    TargetBitrateKbps = 2500,
                    BufferSizeMs = 1000, BufferInitialMs = 500, BufferOptimalMs = 600,
                });
            stream = new LiveStream(new LiveStreamOptions
            {
                Name = "Workshop",
                Width = width, Height = height, FrameRate = rate,
                ColorMatrix = VideoColorMatrix.Bt601, ColorRange = VideoColorRange.Limited,
                OpusHeader = opus.IdentificationHeader,
            });
            http = new HttpLiveServer(new LiveServerOptions { ListenAddress = IPAddress.Any });
            rtsp = new RtspLiveServer(new LiveServerOptions { ListenAddress = IPAddress.Any });
            http.AddStream("/workshop", stream);
            rtsp.AddStream("/workshop", stream);
            http.Start();
            rtsp.Start();
        }

        // Camera thread.
        public void OnPicture(in VideoFrameData frame, TimeSpan captureTime)
        {
            encoder.Encode(frame, forceKeyFrame: stream.TakeKeyFrameRequest());
            while (encoder.TryReadPacket(out EncodedVideoPacket packet)) stream.WriteVideo(packet, captureTime);
        }

        // Microphone thread. firstSampleTime is on the same clock as captureTime.
        public void OnSound(float[] monoSamples, TimeSpan firstSampleTime)
        {
            sampleClock.AddCaptured(firstSampleTime, monoSamples.Length);
            opus.Encode(monoSamples);
            while (opus.TryReadPacket(out OpusPacket packet))
                stream.WriteAudio(packet.Data, sampleClock.GetCaptureTime(packet.FirstSample, 48000));
        }

        // Call it after the camera and the microphone have stopped.
        public async ValueTask DisposeAsync()
        {
            stream.Complete();
            await http.DisposeAsync();
            await rtsp.DisposeAsync();
            encoder.Dispose();
            opus.Dispose();
        }
    }

With a web server of your own (ASP.NET Core)
--------------------------------------------
    app.MapGet("/live", async (HttpContext context) =>
    {
        context.Response.ContentType = "video/webm";
        context.Response.Headers.CacheControl = "no-store";
        await stream.WriteWebMAsync(context.Response.Body, context.RequestAborted);
    });

Sending the stream to a media relay
-----------------------------------
    await using var publisher = new RtspPublisher(
        stream,
        "rtsps://relay.example.com/workshop",
        new RtspPublisherOptions { UserName = "camera", Password = password });
    publisher.StateChanged += (_, _) =>
        Console.WriteLine($"{publisher.State} {publisher.LastError?.Message}");
    publisher.Start();

Passing on a stream from another server
---------------------------------------
    await using var receiver = new RtspReceiver("rtsp://camera.example.com:8554/yard");
    LiveMediaDescription description = await receiver.ConnectAsync(cancel);
    using var relay = new LiveStreamRelay(description);
    Task receiving = receiver.ReceiveAsync(relay.Write, cancel);
    LiveStream yard = await relay.WaitUntilReadyAsync(cancel);
    if (yard != null) http.AddStream("/yard", yard);
    await receiving;

Letting others publish, with a password
---------------------------------------
    sealed class Doorman : ILiveServerHandler
    {
        private readonly ConcurrentDictionary<string, LiveStreamRelay> relays = new();

        public ValueTask<LiveServerReply> AnswerAsync(LiveServerRequest request, CancellationToken cancellationToken)
        {
            if (request.Action == LiveServerAction.Publish)
            {
                if (request.UserName != "camera" || request.Password != "a long password")
                    return ValueTask.FromResult(LiveServerReply.AskLogin());
                var relay = new LiveStreamRelay(request.Description);
                relays[request.Path] = relay;
                return ValueTask.FromResult(LiveServerReply.Publish(relay));
            }
            LiveStream stream = relays.TryGetValue(request.Path, out LiveStreamRelay found) && !found.IsCompleted ? found.Stream : null;
            return ValueTask.FromResult(stream == null ? LiveServerReply.Refuse(404) : LiveServerReply.Watch(stream));
        }
    }

    var doorman = new Doorman();
    await using var rtsp = new RtspLiveServer(doorman, new LiveServerOptions { ListenAddress = IPAddress.Any });
    await using var http = new HttpLiveServer(doorman, new LiveServerOptions { ListenAddress = IPAddress.Any });
    rtsp.Start();
    http.Start();

Deciding who may watch
----------------------
    var options = new LiveServerOptions
    {
        ListenAddress = IPAddress.Any,
        UserName = "viewer", Password = password,
        MaxViewers = 5,
        AllowConnection = request => request.RemoteEndPoint.Address.ToString().StartsWith("192.168.", StringComparison.Ordinal),
    };

Saving work while nobody watches
--------------------------------
    if (stream.HasViewers)
    {
        encoder.Encode(frame, stream.TakeKeyFrameRequest());
        while (encoder.TryReadPacket(out EncodedVideoPacket packet)) stream.WriteVideo(packet, captureTime);
    }

MINIMUM VIABLE PROJECT TEMPLATE
===============================
    <Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup>
        <OutputType>Exe</OutputType>
        <TargetFramework>net10.0</TargetFramework>
      </PropertyGroup>
      <ItemGroup>
        <PackageReference Include="CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever" Version="*" />
        <PackageReference Include="CodeBrix.VideoEncoding.Vpx.BsdLicenseForever" Version="*" />
      </ItemGroup>
    </Project>

    using System;
    using System.Diagnostics;
    using System.Threading.Tasks;
    using CodeBrix.VideoEncoding.Streaming.Core;
    using CodeBrix.VideoEncoding.Vpx;
    using CodeBrix.VideoProcessing.Core.Encoding;
    using CodeBrix.VideoProcessing.Core.Frames;
    using CodeBrix.VideoProcessing.Core.Media;

    const int width = 320, height = 240;
    var rate = new FrameRate(25, 1);
    using var stream = new LiveStream(new LiveStreamOptions { Width = width, Height = height, FrameRate = rate });
    await using var server = new HttpLiveServer();
    server.AddStream("/test", stream);
    server.Start();
    Console.WriteLine($"Open http://{server.LocalEndPoint}/test in VLC.");

    using var encoder = new Vp8Encoder(
        new VideoEncoderRequest { Width = width, Height = height, FrameRate = rate },
        new Vp8EncoderOptions { Deadline = VpxDeadline.Realtime });
    var clock = Stopwatch.StartNew();
    var grey = new byte[width * height / 4];
    Array.Fill(grey, (byte)128);
    for (int i = 0; i < 25 * 60; i++)
    {
        var luma = new byte[width * height];
        for (int n = 0; n < luma.Length; n++) luma[n] = (byte)(n % width + i * 2);
        TimeSpan captureTime = clock.Elapsed;
        encoder.Encode(
            VideoFrameData.CreateI420(
                width, height,
                VideoPlane.FromArray(luma, width, height),
                VideoPlane.FromArray(grey, width / 2, height / 2),
                VideoPlane.FromArray(grey, width / 2, height / 2),
                captureTime, i),
            stream.TakeKeyFrameRequest());
        while (encoder.TryReadPacket(out EncodedVideoPacket packet)) stream.WriteVideo(packet, captureTime);
        await Task.Delay(40);
    }

PERFORMANCE TIPS
================
* Encoding is the expensive part; another viewer costs only network bandwidth:
  bitrate x viewers. Set MaxViewers to what the upload can carry.
* Encode for real time (no look-ahead, constant bitrate, a rate buffer of about
  a second): packets then come out at once, and key frames do not cause bursts.
* A key frame at least every few seconds helps viewers that lost data; viewers
  joining here do not need it, viewers of a published stream do.
* With many viewers and a small upload, publish to a relay: the upload then
  carries the stream once.
* Use HasViewers to stop encoding while nobody watches.
* Lower MaxViewerBacklog for less worst-case delay, at the price of more jumps
  on bad connections.
* Most of the delay a viewer sees is the player's own buffer (in VLC: network
  caching), not this library.

COMMON PITFALLS TO AVOID
========================
* Expecting other computers to connect with default options - set ListenAddress,
  and open the firewall.
* Different clocks for video and sound, or the encoder's packet times as capture
  times - use one Stopwatch-like clock for both. Sound whose times lie before
  the stream's start is dropped entirely.
* Not passing TakeKeyFrameRequest to the encoder - new viewers then wait for the
  next regular key frame, and with none coming see nothing.
* Calling TakeKeyFrameRequest more than once per frame - the second answer is
  false, and the request is lost if only that one reaches the encoder.
* Leaving out video packets ("nobody will notice") - every later picture depends
  on them until the next key frame.
* Reusing the packet's array after WriteVideo or WriteAudio.
* Changing the picture size in mid-stream - complete the stream and start a new
  one.
* VP9 with RtspLiveServer or RtspPublisher - NotSupportedException; use VP8, or
  HTTP.
* A publisher that stays in Waiting - read LastError. Typical: the server does
  not run, the path is not configured there, or somebody else publishes to it.
* BT.709 frames in a VP8 encoder - see COLOURS.
* A player that cannot open rtsp:// at all - some VLC builds come without RTSP
  support; use the HTTP address.
* Long work or a blocking dialog in ViewerConnected or AllowConnection - it holds
  up that viewer.
* Waiting for StopAsync inside a ViewerConnected handler with .Wait() - it waits
  for the very connection that is waiting. Do not block, or call Dispose().
* More than about 40 Mbit/s over RTSP with UDP - a viewer is not sent more than
  that, so it would keep skipping; use HTTP or RTSP over TCP.

WHAT THIS PACKAGE DOES NOT DO
=============================
* No capture, no encoding, no transcoding, no recording to files, no decoding.
* No user accounts, permissions or settings files: an ILiveServerHandler can add
  them, and the StreamServer package has them.
* No HLS, DASH or WebRTC; no multicast. A media relay may offer them.
* No publishing or receiving over RTMP, SRT or WHIP: RTSP only.
* No AV1, H.264 or H.265; no sound codec but Opus.
* No pause and no rewind: every viewer sees the present.
* No change of picture size within a stream.

WORKING EXAMPLES ON GITHUB
==========================
    https://github.com/ellisnet/CodeBrix.VideoEncoding.Streaming/tree/main/tests/CodeBrix.VideoEncoding.Streaming.Core.Tests

    EndToEndDecode.cs             real VP8, VP9 and Opus encoders to both
                                  servers, received and decoded
    LiveStreamTests.cs            writing, key frame requests, slow viewers,
                                  events, WriteWebMAsync
    HttpLiveServerTests.cs        viewers joining late, passwords, access
                                  callback, limits, stopping
    RtspLiveServerTests.cs        UDP and TCP, log-in, loss, time-outs, both
                                  servers with one stream
    RtspPublisherTests.cs         publishing over TCP, UDP and TLS, log-in,
                                  reconnecting, refusals
    RtspReceiverTests.cs          fetching from a server, log-in, loss
    HandlerScenarios.cs           deciding yourself, publishing to a server,
                                  publishers that set who may watch
    LiveStreamRelayTests.cs       passing on, going on after a break
    ServerCertificateTests.cs     https and rtsps, renewed certificates
    SampleClockTests.cs           sample positions to capture times
    LiveStreamOptionsTests.cs / LiveServerOptionsTests.cs   every refused option

QUICK REFERENCE CARD
====================
    new LiveStream(new LiveStreamOptions { Width, Height, OpusHeader, ... })
    encoder.Encode(frame, stream.TakeKeyFrameRequest())
    stream.WriteVideo(packet, captureTime)
    clock.AddCaptured(firstSampleTime, frameCount)
    stream.WriteAudio(p.Data, clock.GetCaptureTime(p.FirstSample, 48000))
    stream.HasViewers / .ViewerCount / .GetViewers()
    new HttpLiveServer(new LiveServerOptions { ListenAddress = IPAddress.Any })
    new RtspLiveServer(new LiveServerOptions { ListenAddress = IPAddress.Any })
    server.AddStream("/path", stream); server.Start(); server.LocalEndPoint
    stream.WriteWebMAsync(destination, token)      your own web server
    new RtspPublisher(stream, "rtsp://host:8554/path", options).Start()
        .ViewerAddresses                           what to tell the viewers
    new RtspReceiver(address).ConnectAsync / .ReceiveAsync(relay.Write, token)
    new RtspLiveServer(handler, options)           decide yourself
    LiveServerReply.Watch / Publish / AskLogin / Refuse / Redirect / Content
    options.Certificate = ServerCertificate.FromPemFiles(cert, key)
    stream.AudioOffset = TimeSpan.FromMilliseconds(80)      sound later
    stream.Complete(); await server.StopAsync()
================================================================================
