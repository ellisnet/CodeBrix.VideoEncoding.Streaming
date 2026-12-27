================================================================================
MAINTAINER-README: CodeBrix.VideoEncoding.Streaming
Notes for people and agents MAINTAINING this repository - not for package
consumers
================================================================================

If you are CONSUMING a NuGet package, stop reading and open README-INDEX.txt
instead. Everything below is about the repository itself: how it is laid out,
how it builds, how it is tested, how it is packaged, how it works inside, and
the conventions the source follows.


PURPOSE AND SCOPE
=================
Two packages, both net10.0 and MIT, that are always published together:

CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever
    Project:       src/CodeBrix.VideoEncoding.Streaming.Core/
    Consumer doc:  src/CodeBrix.VideoEncoding.Streaming.Core/AGENT-README.txt
    The protocols: live WebM over HTTP(S), RTSP(S) and RTP in both directions, for
    already-encoded VP8 / VP9 and Opus packets. Fully managed. One package
    dependency, CodeBrix.VideoProcessing.Core, for the packet type and codec ids.

CodeBrix.VideoEncoding.Streaming.MitLicenseForever
    Project:       src/CodeBrix.VideoEncoding.Streaming/
    Consumer doc:  AGENT-README.txt
    Overlays, and video files as live streams. Uses Core (a project reference;
    the package gets a dependency on the same version), CodeBrix.Imaging,
    CodeBrix.VideoPlayback with its Dav1d decoder, and CodeBrix.Audio.Opus.

Other repositories build on Core alone (StreamServer, VideoPlayback.Streaming), so
it must stay small: nothing that decodes, encodes or draws belongs there.
Packages of other repositories are nuget.org references, never project references.

No ASP.NET Core reference (it would shut out Android) and no HttpListener (it
needs administrator set-up on Windows): plain sockets.


REPOSITORY LAYOUT
=================
src/CodeBrix.VideoEncoding.Streaming.Core/
    LiveStream.cs, LiveStreamOptions.cs    the programme; distributes packets
    HttpLiveServer.cs, RtspLiveServer.cs   public faces of the two hosts
    LiveServerOptions.cs, StreamAccessRequest.cs, ServerCertificate.cs
    ILiveServerHandler.cs, LiveServerRequest.cs, LiveServerReply.cs,
    LiveServerAction.cs, ViewerAccess.cs   an application decides itself
    RtspPublisher*.cs                      sends a stream to another server
    RtspReceiver*.cs, LivePacket.cs, LiveMediaDescription.cs   fetches one
    LiveStreamRelay.cs                     incoming packets -> LiveStream
    RtspConnectionException.cs             for both directions
    StreamViewer.cs, StreamViewerEventArgs.cs, ViewerTransport.cs
    SampleClock.cs                         sample position -> capture time
    ServerLimits.cs                        every fixed limit on a connection
    Packets/     MediaPacket (one packet on the timeline), ViewerQueue (one per
                 viewer), Opus header and packet length readers
    Timing/      StreamTimeline, AudioTimeline (drift, gaps), Interleaver
    WebM/        EbmlBuffer, WebMHeader, WebMBlockMaker (clusters), WebMBlock,
                 WebMViewerWriter
    Servers/     LiveServerHost (listening, limits, lifetime), ClientConnection,
                 HttpServerHost, HttpConnection, RequestHead, ConnectionReader,
                 Credentials, StreamRegistration (what AddStream does, as a
                 handler), TimedWriter, ViewerOutput
    Rtp/         out: RtpSender, RtpTrack, Vp8Payload, RtpPacket, RtcpWriter,
                 SendPacer, RtpSupport (which streams RTP can carry);
                 in: RtpHeader, RtpTrackReceiver, ReorderBuffer, Vp8Assembler,
                 ReceiveClock; both: RtcpReader, UdpPortPair, UdpTransport
    Rtsp/        RtspServerHost, RtspConnection, TransportRequest,
                 SessionDescription, SessionDescriptionReader,
                 InterleavedTransport (RTP inside TCP), PublisherSession and
                 PublisherTrack (somebody sends a stream in)
    Client/      RtspClientConnection with PublishConnection and
                 ReceiveConnection (one attempt each), RtspAddress, LoginAnswer,
                 ResponseHead, TransportAnswer, ClientUdpTransport
src/CodeBrix.VideoEncoding.Streaming/
    OverlayCompositor.cs, OverlayLayer.cs, OverlayDraw*.cs     overlays
    VideoFileStreamer*.cs, VideoFileFailedEventArgs.cs, StreamSoundMode.cs
    Overlay/     PreparedBitmap (a bitmap as YUV rows), BlendRows,
                 OverlayAnimator (the callback's thread)
    Files/       FileReader and MediaFile (decoding), MediaQueue (what is decoded
                 and not yet streamed), StreamRun and StreamOutput (the clock)
    Pictures/    scaling, colour conversion, transparency
    Sound/       to stereo, to 48 kHz
Each project has an InternalsVisibleTo.cs for its test projects.
tests/CodeBrix.VideoEncoding.Streaming.Core.Tests/     xUnit v3 test project
tests/CodeBrix.VideoEncoding.Streaming.Tests/          the same
tests/CodeBrix.VideoEncoding.Streaming.Drawing.Tests/
tests/CodeBrix.VideoEncoding.Streaming.Drawing.NoSkia.Tests/
tests/CodeBrix.VideoEncoding.Streaming.Drawing.GraphicsCore.Tests/
    The same tests, from tests/Shared/Drawing/, once with each of the three
    Drawing packages. Three projects, because the packages share type names.

Every public type is in the root namespace, so consumers need one using. The
folders' namespaces hold internal types only.

Root files: .gitignore (family canonical), .gitattributes (eol=lf), LICENSE,
README.md, AGENT-README.txt, MAINTAINER-README.txt, EXTRAS-README.txt,
README-INDEX.txt, THIRD-PARTY-NOTICES.txt, icon-codebrix-128.png, global.json,
CodeBrix.VideoEncoding.Streaming.slnx and the 8 AI-pointer stubs (byte-identical
to CodeBrix.SkiaSvg's). The .slnx Solution Items are the canonical ten files:
.gitignore, AGENT-README.txt, EXTRAS-README.txt, global.json,
icon-codebrix-128.png, LICENSE, MAINTAINER-README.txt, README-INDEX.txt,
README.md, THIRD-PARTY-NOTICES.txt; the Tests folder holds the test projects.
global.json selects the Microsoft.Testing.Platform test runner. Unlike most
CodeBrix repositories it also names a minimum .NET 10 SDK ("rollForward":
"latestFeature", no previews): a machine without a .NET 10 SDK at least that new
gets an error from every dotnet command here.


BUILDING
========
    dotnet build --configuration Release CodeBrix.VideoEncoding.Streaming.slnx

Expect 0 warnings and 0 errors (Debug and Release). GenerateDocumentationFile is
on, so CS1591 is fixed by writing the doc comment, never with NoWarn.


TESTING
=======
xUnit v3 + SilverAssertions. The test runner IS Microsoft.Testing.Platform,
selected by the root global.json - do not delete it; without it `dotnet test`
falls back to the VSTest bridge, which fails on the .NET 10 SDK.

    dotnet test --solution CodeBrix.VideoEncoding.Streaming.slnx
    dotnet test --solution CodeBrix.VideoEncoding.Streaming.slnx -c Release

If `dotnet test --solution` reports zero tests, run the test assembly directly:

    dotnet tests/CodeBrix.VideoEncoding.Streaming.Core.Tests/bin/Debug/net10.0/CodeBrix.VideoEncoding.Streaming.Core.Tests.dll
    (and the same for each other test project)

The tests use the loopback network with ports the system picks, and no camera,
microphone or other program; the video files they need they make themselves
(TestFiles.cs). The Vpx, Authoring and Drawing packages are referenced by test projects
only. No coverage collector is referenced.

The test-side readers (WebMDocument.cs, RtpReceiver.cs) are written from the
specifications, not with the library's own writers, so a mistake in the library
cannot hide in both. Keep them strict.

Tests write faster than real time. A viewer's backlog is measured in stream
time, so a test that writes more than MaxViewerBacklog of video at once makes
every viewer skip.

BY HAND, after a change to WebM/, Rtp/, Rtsp/ or Timing/ in Core: serve a synthetic
stream with a white flash and a beep at every full second and record it with
ffmpeg over HTTP and over RTSP (-rtsp_transport udp and tcp), and with
GStreamer's rtspsrc, also joining late. For the way in, let ffmpeg publish to an
RtspLiveServer with a handler, over TCP and UDP. Decoding must give no message, and flash
and beep must stay together. After a change to Client/, publish to ffmpeg as
the server (ffmpeg -rtsp_flags listen -i rtsp://127.0.0.1:PORT/x -c copy x.mkv),
over TCP and UDP. Then try the players people use: VLC and a browser.


PACKAGING / PUBLISHING
======================
Each csproj carries the family's canonical date-stamped version block
(1.<years since 2026>.<day of year>.<minute of day>, UTC); never hardcode a
<Version>. GeneratePackageOnBuild is on, so every build drops fresh .nupkg files
in src/<project>/bin/<Configuration>/.

Both packages are published from ONE build of the solution. The version is taken
from the clock by each project, so look at the two file names and at the
dependency in the Streaming package: it must name exactly the Core package that is
published with it. If the minute changed in between, build again.

Each nupkg contains: lib/net10.0/<assembly>.dll + .xml, README.md (the same in
both), its own AGENT-README.txt, THIRD-PARTY-NOTICES.txt and
icon-codebrix-128.png. The LICENSE file is NOT packed (the family convention is
the licence expression). Jeremy publishes.


HOW IT WORKS
============
THE WAY OF A PACKET. LiveStream.WriteVideo / WriteAudio, under the stream's one
lock: StreamTimeline gives it a time -> it becomes an immutable MediaPacket ->
RTSP viewers' queues get it directly; for WebM viewers it goes through the
Interleaver, WebMBlockMaker makes the block bytes ONCE, and every queue gets the
same WebMBlock. Each viewer has a task that empties its own queue into its own
connection. Without viewers a packet is only given a time.

LOCKS. The order is server host -> stream -> viewer -> queue, and none of them
is held while something is awaited, while an application's callback or event
handler runs, or while a socket is used for data. Cancellation is always started
through CancelAfter, so that its callbacks run on a timer thread and never on
the thread that ends a viewer.

THE END OF A VIEWER. StreamViewer.End(discard, grace) completes the queue, so
the sending task finishes by itself after what is queued (or being sent), and
cancels it when the grace time is over. Complete uses it without discarding,
everything else with. Only a server's Dispose, a lost or stuck connection, and
connections that are not watching yet are cut at once (ClientConnection.Abort).

TIME. AudioTimeline explains drift correction: the constants there (5 s filter,
gain 1/20 per second, at most 0.5 ms per second, a gap after three packets that
are more than 120 ms off) belong together; AudioTimelineTests covers an hour of
drift and jitter.

WEBM
  - Segment and clusters have unknown sizes; a cluster starts at every video key
    frame and at least every five seconds, at the same packets for every viewer.
    Block times are relative to the cluster, so blocks are shared, and only the
    cluster's time is written per viewer.
  - Block times must not be negative (players may refuse them). When one track
    lags behind, the Interleaver tells how early its next packet can be, and the
    cluster's time is set back that far.
  - CodecDelay carries the Opus pre-skip; block times include it, as Matroska
    defines.
  - The HTTP answer has no length and is not chunked; the end of the connection
    is the end of the stream. ffmpeg reports that as "Stream ends prematurely",
    which is harmless.

RTP / RTSP
  - Video RTP times follow the timeline; sound RTP times count samples exactly
    (RFC 7587). The sender reports relate both to the wall clock. RTP has no
    field for the Opus pre-skip, so the reports place the sound that much
    earlier.
  - Each track's first sender report goes out before its first media packet;
    otherwise players start out of step and jump when a report arrives.
  - No RTP-Info rtptime in the PLAY answer: it would be that of a key frame that
    does not exist yet.
  - Digest is offered without "qop" (the RFC 2069 form), which every RTSP client
    knows. The nonce belongs to one connection.
  - A session lives and dies with its connection, over UDP too. Signs of life:
    any request, a receiver report, or (TCP) media that is accepted.
  - All viewers share one pair of UDP sockets. A receiver report is matched by
    our random SSRC AND the sender's address.
  - SendPacer spreads large pictures over UDP: a burst larger than a receiver's
    socket buffer loses part of the key frame, and so all of it.

PUBLISHING
  - RtspPublisher owns the loop of attempts; a PublishConnection is one attempt.
    It joins the stream as a viewer only after RECORD has been answered, so
    HasViewers says whether anybody really gets the stream.
  - 401 and 403 are final. Repeating a wrong password gets an address banned on
    many servers. Everything else may heal by itself: a server that restarts, or
    one that still holds the session of a connection that broke.
  - Each track has a UDP port pair of its own, unlike in the server: receivers
    tell a publisher's tracks apart by the port they come from.
  - Signs of life are OPTIONS requests with the session's name. An unanswered
    one matters over UDP only; over TCP a dead server shows in the write timeout.
  - Several WWW-Authenticate headers are normal. The strongest that is known
    wins: Digest SHA-256, Digest MD5, Basic.

RECEIVING
  - RtpTrackReceiver puts packets in order (ReorderBuffer), Vp8Assembler puts
    pictures together, ReceiveClock turns RTP times into one clock for both
    tracks with the sender reports. The first report may move times back, even
    below zero; LiveStreamRelay takes care of that, and so must everybody who
    uses LivePacket.
  - After a loss, damaged pictures are left out and the next packet has
    FollowsLoss.
  - A relay's LiveStream begins with the first key frame, because the session
    description does not tell the picture size.
  - A publisher's proper goodbye (TEARDOWN) sets WasEndedByPublisher; a broken
    connection does not. Servers use that to decide whether viewers wait.
  - What a publisher wishes for its viewers, and the addresses it is told, travel
    in "X-CodeBrix-" headers of the RTSP request and its answer. Other software
    ignores them.

OVERLAYS
  - Update converts a bitmap to YUV rows once; Compose only blends the rows and
    columns that are covered. Compose must not allocate, and must not wait for a
    callback.
  - A PreparedBitmap goes back into the small store only when nobody blends it
    any more (Users).

VIDEO FILES
  - The sound is the clock of a file; all times are counted in samples since the
    start of the run, so nothing can drift however often files repeat.
  - The stream is divided into slots, one per picture. A slot that is too late
    loses its picture, never its sound.
  - The size of the queue is a compromise between memory and a computer that is
    busy for a moment.

HOSTILE INPUT. Everything a client can make the server hold or do is bounded in
ServerLimits.cs, or by LiveServerOptions. A new kind of input needs a limit
there and a test. Media never goes anywhere but to the address of the TCP
connection; "destination" in a Transport header is ignored on purpose.

The specifications: RFC 9559 (Matroska), RFC 8794 (EBML), the WebM container
guidelines, RFC 7845 and 6716 (Opus header and packets), RFC 9110 and 9112
(HTTP), RFC 7617, 7616 and 2069 (log-in), RFC 2326 (RTSP), RFC 8866 (SDP), RFC 3550
(RTP and RTCP), RFC 7741 (VP8), RFC 7587 (Opus).


CODING CONVENTIONS
==================
- File layout: usings at the top (System.* first, alphabetical), one blank line,
  file-scoped namespace, one blank line, the type. No global usings, no
  ImplicitUsings, no #nullable.
- Folder = namespace. Public types live at the root namespace.
- NRT is off: no `?` on reference types, no `!`. Value-type nullables are fine.
- XML doc comments on every public and protected member; no NoWarn.
- ConfigureAwait(false) on every await in the library.
- Tests: <Class>Tests.cs (EndToEndDecode.cs, *Scenarios.cs for several classes
  together), snake_case
  method names, //Arrange //Act //Assert in multi-statement bodies,
  expression-bodied single-statement tests, SilverAssertions fluent style. Wait
  for a condition (Wait.cs), never for a fixed time, except where the test is
  about time passing.


PROVENANCE / VENDORED SOURCES
=============================
None. Everything is original to this repository and written from the published
specifications. Do not copy code from other streaming projects, whatever their
licence.


NOTES
=====
- A stream's ViewerTimeout is per piece written (at most 32 KB), so a slow
  connection that moves is not mistaken for a dead one.
- The kernel's send buffer is fixed at a moderate size for every viewer. Left to
  itself it grows by megabytes and hides seconds of delay from the backlog
  limit.
- The options' internal properties (RequestTimeout, SessionTimeout,
  ReportInterval) exist for the tests.


================================================================================
END OF MAINTAINER-README
================================================================================
