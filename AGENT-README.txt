================================================================================
AGENT-README: CodeBrix.VideoEncoding.Streaming
A Guide for AI Coding Agents - CONSUMING the CodeBrix.VideoEncoding.Streaming.MitLicenseForever NuGet package
================================================================================

OVERVIEW
========
CodeBrix.VideoEncoding.Streaming adds two things to the live streams of
CodeBrix.VideoEncoding.Streaming.Core, which it brings along:

    OverlayCompositor    draws bitmaps - logos, banners, animated captions -
                         onto pictures before they are encoded
    VideoFileStreamer    plays video files into a live stream in real time, one
                         after another or in a loop

    camera or own pictures --> OverlayCompositor --> encoder --> LiveStream
    video files --> VideoFileStreamer (overlay, encoder and LiveStream inside)

LiveStream, HttpLiveServer, RtspLiveServer, RtspPublisher and SampleClock are in
the Core package. THIS FILE DOES NOT DESCRIBE THEM: read the AGENT-README.txt of
the package CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever for serving,
publishing, receiving, security, and for feeding a LiveStream from a camera and
a microphone.

Target framework: .NET 10 or later.

INSTALLATION
============
    dotnet add package CodeBrix.VideoEncoding.Streaming.MitLicenseForever

PackageId:  CodeBrix.VideoEncoding.Streaming.MitLicenseForever
Assembly:   CodeBrix.VideoEncoding.Streaming
License:    MIT

Dependencies (arrive automatically):
    CodeBrix.VideoEncoding.Streaming.Core.MitLicenseForever   streams, servers
    CodeBrix.VideoProcessing.Core.MitLicenseForever           shared video types
    CodeBrix.Imaging.ApacheLicenseForever                     Image<Rgba32>, Color
    CodeBrix.VideoPlayback.MitLicenseForever                  containers
    CodeBrix.VideoPlayback.Dav1d.BsdLicenseForever            AV1 decoder (native
                                                              libraries included)
    CodeBrix.Audio.Opus.BsdLicenseForever                     Opus

A VIDEO ENCODER IS NOT INCLUDED. Add one that implements IVideoEncoder:
    CodeBrix.VideoEncoding.Vpx.BsdLicenseForever              VP8 and VP9

To draw overlays, add AT MOST ONE of these (they share type names):
    CodeBrix.Imaging.Drawing.ApacheLicenseForever
    CodeBrix.Imaging.Drawing.NoSkia.ApacheLicenseForever
    CodeBrix.Imaging.Drawing.GraphicsCore.ApacheLicenseForever
Any other library that gives RGBA pixels works as well.

KEY NAMESPACES / USINGS
=======================
    using CodeBrix.VideoEncoding.Streaming;        // everything in this package
    using CodeBrix.VideoEncoding.Streaming.Core;   // LiveStream, servers, ...
    using CodeBrix.VideoProcessing.Core.Encoding;  // VideoEncoderRequest,
                                                   // IVideoEncoder, VideoCodecIds
    using CodeBrix.VideoProcessing.Core.Frames;    // VideoFrameData, VideoPlane
    using CodeBrix.VideoProcessing.Core.Media;     // FrameRate, VideoColorMatrix
    using CodeBrix.Imaging;                        // Image, Color
    using CodeBrix.Imaging.PixelFormats;           // Rgba32

CORE API REFERENCE
==================

OverlayCompositor : IDisposable
-------------------------------
    OverlayCompositor(VideoColorMatrix colorMatrix = VideoColorMatrix.Bt601)
        The matrix of the PICTURES. Bt601 for VP8, always; Bt709 is the only
        other one accepted.
    VideoColorMatrix ColorMatrix { get; }
    OverlayLayer AddLayer(int order = 0)
    bool RemoveLayer(OverlayLayer layer)      false = not one of its layers
    IReadOnlyList<OverlayLayer> Layers        lowest first; a snapshot
    VideoFrameData Compose(in VideoFrameData frame, TimeSpan streamTime)
        For encoder.Encode(...). The frame given in is not changed. The result
        lies in memory of the compositor and is valid UNTIL THE NEXT CALL. When
        no layer shows anything, the same frame comes back without a copy.
    void Compose(Span<byte> y, int yStride, Span<byte> u, int uStride,
                 Span<byte> v, int vStride, int width, int height,
                 TimeSpan streamTime)
        The same in the caller's own writable planes, in place.
    void Dispose()                            removes the layers, ends animations

    Pictures are 8-bit I420, limited range; odd widths and heights are fine.
    Anything else is refused with ArgumentException. Convert NV12 or YUY2 before.
    streamTime goes to animation callbacks; use the picture's capture time.
    Call Compose from one thread at a time. One compositor per stream.

OverlayLayer (from AddLayer)
----------------------------
    void Update(ReadOnlySpan<byte> rgba, int width, int height)
        4 bytes per pixel R, G, B, A; STRAIGHT alpha; rows top to bottom, tightly
        packed. Prepared inside the call; afterwards the buffer is yours again.
    void Update(Image<Rgba32> image)          the same from CodeBrix.Imaging
    void Animate(int width, int height, OverlayDraw draw)
    void Clear()                              shows nothing, ends an animation
    int X, int Y                              top left corner in picture pixels;
                                              may be negative or outside
    void MoveTo(int x, int y)                 both at once, never half a move
    float Opacity = 1                         0 .. 1
    bool IsVisible = true
    int Order                                 higher = on top; equal = the later
                                              added one on top
    int Width, int Height                     of the bitmap shown; 0 = none
    Exception LastDrawError                   null after a successful frame
    event EventHandler<OverlayDrawFailedEventArgs> DrawFailed
                                              { Exception Error; TimeSpan StreamTime }
    Bitmaps are 1 to 16384 pixels wide and high.

    delegate void OverlayDraw(Span<byte> rgba, int width, int height,
                              TimeSpan streamTime)

VideoFileStreamer : IDisposable, IAsyncDisposable
-------------------------------------------------
    VideoFileStreamer(string file, VideoFileStreamerOptions options)
    VideoFileStreamer(IEnumerable<string> files, VideoFileStreamerOptions options)
        Opens the first file (its size, rate and sound shape the stream) and
        creates the encoder. Throws when that file cannot be opened.
    LiveStream Stream { get; }                give it to servers and publishers
    void Start()                              from the first file
    void Pause(), void Resume()               still picture and silence; viewers
                                              stay, overlays stay alive
    Task StopAsync()                          the stream stays open; Start()
                                              begins again from the first file
    VideoFileStreamerState State              Stopped, Playing, Paused, Ended,
                                              Failed
    Task Completion                           the last file has ended, or disposed;
                                              faults when the stream has Failed
    Exception Error                           when Failed
    string CurrentFile                        opened last; seen up to 1 s later
    long PicturesEncoded, long PicturesDropped
    event EventHandler<VideoFileFailedEventArgs> FileFailed
                                              { string File; Exception Error }
    void Dispose(), ValueTask DisposeAsync()  end the stream, dispose the encoder

VideoFileStreamerOptions
------------------------
    Func<VideoEncoderRequest, IVideoEncoder> CreateEncoder         REQUIRED
    string VideoCodecId = VideoCodecIds.Vp8   what that encoder makes
    OverlayCompositor Overlay                 same ColorMatrix as below; not
                                              disposed by the streamer
    bool Loop = false
    string Name = "Live"
    int Width, int Height = 0                 0 = as the first file; set both
    FrameRate FrameRate                       unspecified = as the first file
    VideoColorMatrix ColorMatrix = Bt601      or Bt709 (not for VP8)
    Color BackgroundColor = Color.Black       beside and behind the picture
    StreamSoundMode Sound = Auto              Auto   = if the first file has sound
                                              Always = silence where there is none
                                              Never
    int SoundBitrate = 96000                  6000 .. 510000; always stereo Opus

OVERLAYS
========
Threads. Every member of OverlayLayer may be used from any thread at any time. A
picture shows the old bitmap or the new one, never parts of both.

Animation. The callback runs on one background thread per layer, always the same
one, so drawing objects that belong to a thread (a graphics context) can be
created in the first call and kept. The buffer is transparent at the start of
each call and must not be kept. Each composed picture asks for a frame; it is
seen on the next picture after it is finished. A slow callback leaves out times
and never delays the video: until it is done, the last frame stays. An exception
is reported by DrawFailed and LastDrawError, and the callback is called again for
the next picture. Update, Clear, RemoveLayer and Dispose end an animation and
WAIT for a running callback; what it draws with may be disposed afterwards.

An animation gets frames only while pictures are composed and the layer is
visible.

VIDEO FILES
===========
Files: WebM (AV1 + Opus), .cbv (AV1 + Vorbis), .cbvmaster (AV1 + FLAC or silent,
optionally with an alpha plane), 8, 10 or 12 bits, 4:2:0, 4:2:2, 4:4:4 or grey.
Nothing has to be registered and no audio device is opened.

Colours are converted from the file's matrix and range to the stream's. High
dynamic range is not tone-mapped. Pictures keep their proportions; what they do
not fill has the background colour, which also shows through transparent parts.

Several files. All become one stream with one size. Each begins exactly where the
one before ended, to the sample, so nothing drifts and time never goes back. The
IEnumerable is read about a second ahead and anew for each round of a loop: an
iterator can decide what comes next, or go on for ever.

    IEnumerable<string> Playlist()
    {
        while (true) yield return schedule.NextFile();
    }

Falling behind. Pictures are left out before encoding and counted in
PicturesDropped; sound never is. While nobody watches, nothing is converted or
encoded, and the files go on.

Failures. A file that cannot be read raises FileFailed, and the next one follows.
When a whole round gives nothing, or the encoder throws, the stream ends:
State = Failed, Error, and Completion faults.

COMPLETE EXAMPLES
=================

Files in a loop, with a logo, over HTTP
---------------------------------------
    using System;
    using CodeBrix.Imaging;
    using CodeBrix.Imaging.PixelFormats;
    using CodeBrix.VideoEncoding.Streaming;
    using CodeBrix.VideoEncoding.Streaming.Core;
    using CodeBrix.VideoEncoding.Vpx;

    using var overlay = new OverlayCompositor();
    OverlayLayer logo = overlay.AddLayer(order: 10);
    using (Image<Rgba32> image = Image.Load<Rgba32>("logo.png")) logo.Update(image);
    logo.MoveTo(24, 24);

    await using var streamer = new VideoFileStreamer(new[] { "a.webm", "b.cbv" }, new VideoFileStreamerOptions
    {
        Loop = true,
        Overlay = overlay,
        Sound = StreamSoundMode.Always,
        Width = 1280,
        Height = 720,
        CreateEncoder = request => new Vp8Encoder(request, new Vp8EncoderOptions
        {
            Deadline = VpxDeadline.Realtime,
            RateMode = VpxRateMode.ConstantBitrate,
            TargetBitrateKbps = 2500,
        }),
    });
    streamer.FileFailed += (_, e) => Console.WriteLine($"{e.File}: {e.Error.Message}");

    await using var http = new HttpLiveServer();
    http.AddStream("/show", streamer.Stream);      // http://localhost:8080/show
    http.Start();
    streamer.Start();
    Console.ReadLine();

An animated banner with CodeBrix.Imaging.Drawing
------------------------------------------------
    using CodeBrix.Imaging;
    using CodeBrix.Imaging.Drawing;
    using CodeBrix.VideoEncoding.Streaming;

    var session = new DrawingSession(new DrawingSessionOptions
    {
        CalibrationSize = new Size(1280, 200),
        LayerOpacity = 255,
    });
    var shapes = session.AddLayer("Banner", Color.White);

    OverlayLayer banner = overlay.AddLayer();
    banner.Y = 520;
    banner.Animate(1280, 200, (rgba, width, height, time) =>
    {
        shapes.Clear();
        session.DrawRectangle(0, 0, 1280, 200, filled: true,
            color: Color.FromRgba(20, 60, 160, 160));
        session.DrawCircle(100 + (float)(time.TotalSeconds % 10 * 108), 100, 40,
            filled: true, color: Color.White);

        // includeBackground: false is ESSENTIAL. The default, true, fills the
        // drawing's background first; the banner is then opaque everywhere and
        // hides the video.
        session.ExportPixels(rgba, new Size(width, height), includeBackground: false);
    });

    // At the end, in this order:
    overlay.RemoveLayer(banner);                    // waits for the callback
    session.Dispose();

Camera pictures with an overlay
-------------------------------
    // For every captured picture, 8-bit I420, BT.601, limited range:
    encoder.Encode(overlay.Compose(frame, captureTime),
        forceKeyFrame: stream.TakeKeyFrameRequest());
    while (encoder.TryReadPacket(out EncodedVideoPacket packet))
        stream.WriteVideo(packet, captureTime);

MINIMUM VIABLE PROJECT TEMPLATE
===============================
    <Project Sdk="Microsoft.NET.Sdk">
      <PropertyGroup>
        <OutputType>Exe</OutputType>
        <TargetFramework>net10.0</TargetFramework>
      </PropertyGroup>
      <ItemGroup>
        <!-- use the latest version of each -->
        <PackageReference Include="CodeBrix.VideoEncoding.Streaming.MitLicenseForever" Version="..." />
        <PackageReference Include="CodeBrix.VideoEncoding.Vpx.BsdLicenseForever" Version="..." />
      </ItemGroup>
    </Project>

Program.cs: the first example above.

PERFORMANCE TIPS
================
- Update prepares the bitmap; Compose then touches only the rows and columns it
  covers. Call Update when the content changes, not for every picture.
- To move, fade or hide a bitmap, set X, Y, Opacity or IsVisible. That costs
  nothing; a new bitmap with the same content does.
- Give a small caption a small bitmap and place it, instead of a bitmap as large
  as the picture. Drawing it is usually the largest cost.
- Set up the encoder for live use (for VP8: VpxDeadline.Realtime and a constant
  bit rate).
- Files that already have the stream's size need no scaling.

COMMON PITFALLS TO AVOID
========================
- ExportPixels without includeBackground: false: the banner hides the video.
- Premultiplied alpha given to Update: edges get dark. Straight alpha is needed.
- An overlay for Bt709 with a VP8 stream, or the other way round: colours are
  slightly wrong. VP8 is always Bt601. VideoFileStreamer refuses a mismatch.
- Keeping the result of Compose: it is overwritten by the next call.
- Calling Compose for two streams with one compositor: use one for each.
- Waiting for StopAsync inside FileFailed: it can never complete there. Call it
  without waiting.
- Disposing the overlay before the streamer: the overlay disappears from the last
  pictures. Dispose the streamer first.
- Making a LiveStream for VideoFileStreamer: it makes its own; use Stream.
- An encoder with other sizes than the request: refused. Use the request as it
  is, and change only what concerns quality and speed.
- A list whose FIRST file has no sound, with Sound = Auto: the stream has no
  sound at all. Set StreamSoundMode.Always for mixed lists.

WHAT THIS PACKAGE DOES NOT DO
=============================
- No video encoder, no camera, no microphone.
- No drawing and no text: overlays come as pixels.
- No MP4, H.264, H.265 or AAC files. No seeking inside a file.
- No tone mapping of high dynamic range, no surround sound.
- No overlay on NV12, YUY2 or deep-colour pictures.
- Servers, publishing and receiving are described in the Core package.

WORKING EXAMPLES ON GITHUB
==========================
https://github.com/ellisnet/CodeBrix.VideoEncoding.Streaming/tree/main/tests
    CodeBrix.VideoEncoding.Streaming.Tests/
        OverlayCompositorTests.cs, OverlayLayerTests.cs     overlays, animation
        VideoFileStreamerTests.cs                           files, loops, pause
    Shared/Drawing/AnimatedBanner.cs                        one banner for all three
                                                            Drawing packages

QUICK REFERENCE CARD
====================
    using var overlay = new OverlayCompositor();            // Bt601
    OverlayLayer layer = overlay.AddLayer(order);
    layer.Update(rgba, w, h);  layer.Update(image);
    layer.MoveTo(x, y);  layer.Opacity = 0.5f;  layer.IsVisible = false;
    layer.Animate(w, h, (rgba, w, h, time) => { ... });  layer.Clear();
    encoder.Encode(overlay.Compose(frame, time), stream.TakeKeyFrameRequest());

    await using var s = new VideoFileStreamer(files, new VideoFileStreamerOptions
        { CreateEncoder = r => new Vp8Encoder(r, ...), Loop = true, Overlay = overlay });
    server.AddStream("/path", s.Stream);
    s.Start();  s.Pause();  s.Resume();  await s.StopAsync();  await s.Completion;
