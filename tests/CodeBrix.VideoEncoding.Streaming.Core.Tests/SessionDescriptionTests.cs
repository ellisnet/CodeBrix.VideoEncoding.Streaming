using System.Net;
using CodeBrix.VideoEncoding.Streaming.Core.Rtsp;
using CodeBrix.VideoProcessing.Core.Media;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class SessionDescriptionTests
{
    [Fact]
    public void Build_describes_both_tracks()
    {
        //Arrange
        LiveStreamOptions options = TestMedia.Options();
        options.OpusHeader = TestMedia.OpusHead(channels: 2);
        options.Name = "Two\r\na=lines";
        options.FrameRate = new FrameRate(30000, 1001);

        //Act
        string text = SessionDescription.Build(options, IPAddress.Parse("192.168.1.5"));

        //Assert
        text.Should().Be(
            "v=0\r\no=- 1 1 IN IP4 192.168.1.5\r\ns=Two  a=lines\r\nc=IN IP4 0.0.0.0\r\nt=0 0\r\na=control:*\r\na=range:npt=now-\r\n"
            + "m=video 0 RTP/AVP 96\r\na=rtpmap:96 VP8/90000\r\na=framerate:29.97\r\na=control:trackID=0\r\n"
            + "m=audio 0 RTP/AVP 97\r\na=rtpmap:97 opus/48000/2\r\na=fmtp:97 sprop-stereo=1\r\na=control:trackID=1\r\n");
    }

    [Fact]
    public void Build_writes_ipv6_and_leaves_out_missing_sound()
    {
        //Act
        string text = SessionDescription.Build(TestMedia.Options(sound: false), IPAddress.Parse("fe80::1%3"));

        //Assert
        text.Should().Contain("o=- 1 1 IN IP6 fe80::1\r\n").And.Contain("c=IN IP6 ::\r\n").And.NotContain("m=audio");
    }
}
