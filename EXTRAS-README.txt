================================================================================
EXTRAS-README: CodeBrix.VideoEncoding.Streaming
Samples, tools and other content in this repository that is not part of a NuGet
package
================================================================================

This repository ships no sample applications, demos or command-line tools.
Exactly one project is packable - src/CodeBrix.VideoEncoding.Streaming - and
everything else listed below exists only to test or document it. None of it is
included in the CodeBrix.VideoEncoding.Streaming.MitLicenseForever package.

For runnable, compilable usage of the library, read the test project: the
"WORKING EXAMPLES ON GITHUB" section of AGENT-README.txt maps each feature area
to the test file that exercises it.


TEST PROJECT
============
    tests/CodeBrix.VideoEncoding.Streaming.Tests/

The only non-package project in the solution. xUnit v3; run it as described in
MAINTAINER-README.txt (TESTING). It needs no camera, no microphone, no media
files and no other program, and it uses the loopback network only.

Helpers in it that are useful for trying things out:
    WebMDocument.cs     a small, strict reader for the live WebM the library
                        writes
    RtpReceiver.cs      puts VP8 pictures and Opus packets together again from
                        RTP packets, and reads the sender reports
    RtspTestClient.cs   an RTSP client: log-in, UDP and TCP, receiver reports
    Publishing/TestRelay.cs   an RTSP server that takes a stream in
    RawClient.cs        a TCP client that sends exactly the bytes it is given
    ManualTime.cs       a clock that moves only when a test says so
