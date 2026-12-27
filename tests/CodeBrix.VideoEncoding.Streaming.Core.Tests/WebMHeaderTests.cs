using System;
using System.Buffers.Binary;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.WebM;
using CodeBrix.VideoProcessing.Core.Encoding;
using CodeBrix.VideoProcessing.Core.Media;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class WebMHeaderTests
{
    [Fact]
    public void Build_describes_video_and_sound()
    {
        //Arrange
        LiveStreamOptions options = TestMedia.Options();
        options.Name = "Küche";
        options.FrameRate = new FrameRate(25, 1);

        //Act
        WebMDocument header = WebMDocument.Read(WebMHeader.Build(options));

        //Assert
        Encoding.UTF8.GetString(header.Value("1A45DFA3/4282")).Should().Be("webm");
        header.Number("1549A966/2AD7B1").Should().Be(1_000_000);
        Encoding.UTF8.GetString(header.Value("1549A966/7BA9")).Should().Be("Küche");
        Encoding.ASCII.GetString(header.Value("1654AE6B/AE1/86")).Should().Be("V_VP8");
        header.Number("1654AE6B/AE1/23E383").Should().Be(40_000_000);
        header.Number("1654AE6B/AE1/E0/B0").Should().Be(320);
        header.Number("1654AE6B/AE1/E0/BA").Should().Be(180);
        header.Has("1654AE6B/AE1/E0/55B0/55B1").Should().BeFalse();
        Encoding.ASCII.GetString(header.Value("1654AE6B/AE2/86")).Should().Be("A_OPUS");
        header.Value("1654AE6B/AE2/63A2").Should().Equal(TestMedia.OpusHead());
        header.Number("1654AE6B/AE2/56AA").Should().Be(6_500_000);
        header.Number("1654AE6B/AE2/56BB").Should().Be(80_000_000);
        BinaryPrimitives.ReadDoubleBigEndian(header.Value("1654AE6B/AE2/E1/B5")).Should().Be(48000);
        header.Number("1654AE6B/AE2/E1/9F").Should().Be(1);
    }

    [Fact]
    public void Build_writes_vp9_without_sound_and_the_colours_it_is_told()
    {
        //Arrange
        LiveStreamOptions options = TestMedia.Options(sound: false);
        options.VideoCodecId = VideoCodecIds.Vp9;
        options.ColorMatrix = VideoColorMatrix.Bt601;
        options.ColorRange = VideoColorRange.Limited;
        options.ColorPrimaries = VideoColorPrimaries.Bt2020;
        options.ColorTransfer = VideoColorTransfer.Srgb;

        //Act
        WebMDocument header = WebMDocument.Read(WebMHeader.Build(options));

        //Assert
        Encoding.ASCII.GetString(header.Value("1654AE6B/AE1/86")).Should().Be("V_VP9");
        header.Number("1654AE6B/AE1/E0/55B0/55B1").Should().Be(6);
        header.Number("1654AE6B/AE1/E0/55B0/55B9").Should().Be(1);
        header.Number("1654AE6B/AE1/E0/55B0/55BA").Should().Be(13);
        header.Number("1654AE6B/AE1/E0/55B0/55BB").Should().Be(9);
        header.Has("1654AE6B/AE2/86").Should().BeFalse();
    }
}
