================================================================================
EXTRAS-README: CodeBrix.VideoEncoding.Streaming
Samples, tools and other content in this repository that is not part of a NuGet
package
================================================================================

This repository ships no sample applications, demos or command-line tools.
The two projects under src/ are packable, and everything else listed below exists
only to test or document them. None of it is included in a package.

For runnable, compilable usage of the libraries, read the test projects: the
"WORKING EXAMPLES ON GITHUB" section of each AGENT-README.txt maps each feature
area to the test file that exercises it. A complete server application with this
library's Core package is the StreamServerDemo sample of
https://github.com/ellisnet/CodeBrix.VideoEncoding.StreamServer


TEST PROJECTS
=============
xUnit v3; run them as described in MAINTAINER-README.txt (TESTING). They need no
camera, no microphone and no other program, and use the loopback network only.

    tests/CodeBrix.VideoEncoding.Streaming.Core.Tests/
        WebMDocument.cs     a small, strict reader for the live WebM the library
                            writes
        RtpReceiver.cs      puts VP8 pictures and Opus packets together again
                            from RTP packets, and reads the sender reports
        RtspTestClient.cs   an RTSP client: log-in, UDP and TCP, receiver reports
        TestHandler.cs      an ILiveServerHandler made of functions
        RawClient.cs        a TCP client that sends exactly the bytes it is given
        ManualTime.cs       a clock that moves only when a test says so

    tests/CodeBrix.VideoEncoding.Streaming.Tests/
        TestFiles.cs        makes video files with known pictures and sound
        StreamViewer.cs     watches a stream; ReceivedStream.cs and
                            DecodedPicture.cs look at what arrived

    tests/CodeBrix.VideoEncoding.Streaming.Drawing.Tests/
    tests/CodeBrix.VideoEncoding.Streaming.Drawing.NoSkia.Tests/
    tests/CodeBrix.VideoEncoding.Streaming.Drawing.GraphicsCore.Tests/
        The tests in tests/Shared/Drawing/, with one Drawing package each.
        AnimatedBanner.cs there is a complete animated overlay.
================================================================================
