# CodeBrix.VideoEncoding.Streaming

A fully managed, cross-platform live video streaming library for .NET: an application hands in video and sound that are already encoded (VP8 or VP9, with Opus), and any number of people watch live in VLC, a web browser or another player, over HTTP as live WebM or over RTSP. It can also send the stream to a media server that passes it on.
CodeBrix.VideoEncoding.Streaming is provided as a .NET 10 library and associated `CodeBrix.VideoEncoding.Streaming.MitLicenseForever` NuGet package.

CodeBrix.VideoEncoding.Streaming supports applications and assemblies that target Microsoft .NET version 10.0 and later.
Microsoft .NET version 10.0 is a Long-Term Supported (LTS) version of .NET, and was released on Nov 11, 2025; and will be actively supported by Microsoft until Nov 14, 2028.
Please update your C#/.NET code and projects to the latest LTS version of Microsoft .NET.

## Installation

```
dotnet add package CodeBrix.VideoEncoding.Streaming.MitLicenseForever
```

Note that the NuGet package ID and the namespace are different - there is no package named plain `CodeBrix.VideoEncoding.Streaming`:

* NuGet package ID: `CodeBrix.VideoEncoding.Streaming.MitLicenseForever`
* Assembly and primary namespace: `CodeBrix.VideoEncoding.Streaming` - i.e. `using CodeBrix.VideoEncoding.Streaming;`

XML documentation (IntelliSense) ships alongside the assembly.

The package pulls in the following automatically; no version pinning is needed in the consuming project:

* `CodeBrix.VideoProcessing.Core.MitLicenseForever` - the shared video types (encoded packets, codec ids, frame rates, colour tags).

The encoders are the application's choice. [CodeBrix.VideoEncoding.Vpx](https://github.com/ellisnet/CodeBrix.VideoEncoding.Vpx) makes VP8 and VP9 packets, and [CodeBrix.Audio.Opus](https://github.com/ellisnet/CodeBrix.Audio.Opus) makes Opus packets, in exactly the form this library takes.

## CodeBrix.VideoEncoding.Streaming supports:

* Live WebM over HTTP (`HttpLiveServer`): VP8 or VP9 video with Opus sound, opened as `http://host:8080/path` in VLC or a web browser that plays WebM
* RTSP (`RtspLiveServer`): VP8 video with Opus sound in RTP packets over UDP or inside the RTSP connection, opened as `rtsp://host:8554/path`
* Publishing to another RTSP server (`RtspPublisher`), such as a media relay with many viewers: this computer sends the stream once and need not be reachable from outside. Encrypted with `rtsps://`, with log-in, and connecting again by itself after a loss
* Many streams per server, many viewers per stream, and one stream on several servers at once - everything is encoded only once
* `LiveStream.WriteWebMAsync`, for an application that already has a web server of its own
* Viewers who join at any time: each one causes a key frame request, and starts with the newest picture instead of old video
* Slow viewers who never hold up the camera, the encoder or another viewer: they skip ahead to a later key frame, and a dead connection is closed
* Sound that stays in step with the picture for days, although the clocks of a microphone and a computer never run at quite the same speed
* User name and password, a callback that decides who may connect, a limit on the number of viewers, and a list of who is watching
* IPv4, IPv6, or both at once
* Plain sockets: no web framework, no native code, no administrator rights

## Who can connect

By default a server listens on the computer it runs on, and nobody else can reach it. Setting `LiveServerOptions.ListenAddress` opens it to a network.

**What the servers send is not encrypted, and neither is the HTTP password.** A user name and password (HTTP Basic, RTSP Digest) keep out people who only have the address; they do not stop somebody who can listen in on the network. On anything but a network you trust, put a proxy or tunnel that adds TLS in front of the HTTP server, and leave the server itself on the default address.

RTSP over UDP needs an opening in the firewall for the TCP port and for two UDP ports; set `LiveServerOptions.UdpPort` to choose them. A player that cannot use UDP asks for everything over the one TCP port.

## Which players

* VLC opens both kinds of address. Some builds of VLC, among them the one in Debian's own packages, come without RTSP support; use the HTTP address there.
* Web browsers that play WebM show the HTTP address directly or in a `<video>` element.
* RTSP carries VP8 only. Offering a VP9 stream to an `RtspLiveServer` or an `RtspPublisher` is refused with an exception that says so.
* What viewers of a published stream can use depends on the media server; it has to accept VP8 and Opus over RTSP.

## Sample Code

### Serve a stream

```csharp
using System.Net;
using CodeBrix.VideoEncoding.Streaming;
using CodeBrix.VideoProcessing.Core.Encoding;

using var stream = new LiveStream(new LiveStreamOptions
{
    Name = "Front door",
    VideoCodecId = VideoCodecIds.Vp8,
    Width = 1280,
    Height = 720,
    OpusHeader = opusEncoder.IdentificationHeader,   // leave it out for a stream without sound
});

await using var http = new HttpLiveServer(new LiveServerOptions
{
    ListenAddress = IPAddress.Any,                   // the default is this computer only
    Port = 8080,
    UserName = "viewer",
    Password = password,
});
http.AddStream("/frontdoor", stream);
http.Start();

await using var rtsp = new RtspLiveServer(new LiveServerOptions { ListenAddress = IPAddress.Any });
rtsp.AddStream("/frontdoor", stream);                // the same stream, encoded once
rtsp.Start();
```

### Feed it

```csharp
// For every captured picture. captureTime is on any clock that never goes backwards,
// the same one for video and sound.
videoEncoder.Encode(frame, forceKeyFrame: stream.TakeKeyFrameRequest());
while (videoEncoder.TryReadPacket(out EncodedVideoPacket packet)) stream.WriteVideo(packet, captureTime);

// For every captured block of sound. SampleClock turns the encoder's sample count back into capture time.
sampleClock.AddCaptured(firstSampleTime, frameCount);
opusEncoder.Encode(samples);
while (opusEncoder.TryReadPacket(out OpusPacket packet))
    stream.WriteAudio(packet.Data, sampleClock.GetCaptureTime(packet.FirstSample, 48000));

// At the end:
stream.Complete();
```

### See who is watching

```csharp
stream.ViewerConnected += (_, e) => Console.WriteLine($"{e.Viewer.RemoteEndPoint} joined");
stream.ViewerDisconnected += (_, e) => Console.WriteLine($"{e.Viewer.RemoteEndPoint} left");

foreach (StreamViewer viewer in stream.GetViewers())
    Console.WriteLine($"{viewer.RemoteEndPoint}: {viewer.BytesSent} bytes, fell behind {viewer.SkipCount} times");
```

### Send it to a media server

```csharp
await using var publisher = new RtspPublisher(stream, "rtsps://relay.example.com/frontdoor", new RtspPublisherOptions
{
    UserName = "camera",
    Password = password,
});
publisher.StateChanged += (_, _) => Console.WriteLine($"{publisher.State} {publisher.LastError?.Message}");
publisher.Start();
```

## Documentation

The NuGet package includes `AGENT-README.txt`, a complete API reference and usage guide written for AI coding agents - point your agent at that file when it is writing code against this library.

Additional sample code and usage examples are available in the `CodeBrix.VideoEncoding.Streaming.Tests` project:
https://github.com/ellisnet/CodeBrix.VideoEncoding.Streaming/tree/main/tests/CodeBrix.VideoEncoding.Streaming.Tests

## License

CodeBrix.VideoEncoding.Streaming is licensed under the MIT License - see the
[LICENSE](https://github.com/ellisnet/CodeBrix.VideoEncoding.Streaming/blob/main/LICENSE) file.

For licensing and provenance information about the open source code included in
this package, see [THIRD-PARTY-NOTICES.txt](https://github.com/ellisnet/CodeBrix.VideoEncoding.Streaming/blob/main/THIRD-PARTY-NOTICES.txt).
