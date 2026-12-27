using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Rtsp;
using CodeBrix.VideoProcessing.Core.Media;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class SessionDescriptionReaderTests
{
    [Fact]
    public void Read_picks_vp8_and_opus_out_of_everything_offered()
    {
        //Act
        SessionDescriptionReader reader = Read(
            "v=0\r\no=- 0 0 IN IP4 127.0.0.1\r\ns=Aquarium\r\na=control:rtsp://server/cam/\r\n"
            + "m=video 0 RTP/AVP 97\r\na=rtpmap:97 H264/90000\r\na=control:trackID=0\r\n"
            + "m=video 0 RTP/AVP 98 99\r\na=rtpmap:98 VP9/90000\r\na=rtpmap:99 vp8/90000\r\na=framerate:29.97\r\na=control:trackID=1\r\n"
            + "m=audio 0 RTP/AVP 111\r\na=rtpmap:111 opus/48000/2\r\na=fmtp:111 minptime=10; sprop-stereo=1\r\na=control:trackID=2\r\n");

        //Assert
        (reader.Video.PayloadType, reader.Video.Control).Should().Be((99, "trackID=1"));
        (reader.Audio.PayloadType, reader.Audio.Control).Should().Be((111, "trackID=2"));
        reader.Control.Should().Be("rtsp://server/cam/");
        reader.OtherFormats.Should().Be("H264");
        reader.Description.Name.Should().Be("Aquarium");
        reader.Description.AudioChannels.Should().Be(2);
        reader.Description.FrameRate.Should().Be(new FrameRate(29970, 1000));
    }

    [Theory]
    [InlineData("")]
    [InlineData("nonsense")]
    [InlineData("m=\na=rtpmap:\na=:\nm=video\nm=video 0 RTP/AVP 300\na=rtpmap:300 VP8/90000")]
    [InlineData("m=video 0 RTP/AVP 96\na=rtpmap:96 VP8/8000")]
    public void Read_finds_nothing_in_what_makes_no_sense(string text)
    {
        //Act
        SessionDescriptionReader reader = Read(text);

        //Assert
        reader.Video.Should().BeNull();
        reader.Audio.Should().BeNull();
        reader.Description.HasVideo.Should().BeFalse();
    }

    [Fact]
    public void Read_takes_sound_without_the_stereo_note_for_mono()
        => Read("m=audio 0 RTP/AVP 97\na=rtpmap:97 opus/48000/2\n").Description.AudioChannels.Should().Be(1);

    private static SessionDescriptionReader Read(string text) => SessionDescriptionReader.Read(Encoding.UTF8.GetBytes(text));
}
