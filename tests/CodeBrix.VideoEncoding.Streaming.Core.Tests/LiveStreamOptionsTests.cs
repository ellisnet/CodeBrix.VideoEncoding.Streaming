using System;
using CodeBrix.VideoProcessing.Core.Encoding;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class LiveStreamOptionsTests
{
    public static TheoryData<string, Action<LiveStreamOptions>> WrongOptions() => new TheoryData<string, Action<LiveStreamOptions>>
    {
        { "Name", options => options.Name = " " },
        { "VideoCodecId", options => options.VideoCodecId = VideoCodecIds.H264 },
        { "VideoCodecId", options => options.VideoCodecId = null },
        { "Width", options => options.Width = 0 },
        { "Width", options => options.Width = 16384 },
        { "Height", options => options.Height = -1 },
        { "OpusHeader", options => options.OpusHeader = new byte[19] },
        { "MinKeyFrameRequestInterval", options => options.MinKeyFrameRequestInterval = TimeSpan.FromSeconds(-1) },
        { "MaxViewerBacklog", options => options.MaxViewerBacklog = TimeSpan.Zero },
        { "ViewerTimeout", options => options.ViewerTimeout = TimeSpan.Zero },
        { "InterleaveDelay", options => options.InterleaveDelay = TimeSpan.FromSeconds(6) }
    };

    [Theory]
    [MemberData(nameof(WrongOptions), DisableDiscoveryEnumeration = true)]
    public void a_wrong_option_is_named(string name, Action<LiveStreamOptions> change)
    {
        //Arrange
        LiveStreamOptions options = TestMedia.Options();
        change(options);

        //Act
        Action create = () => new LiveStream(options);

        //Assert
        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be(name);
    }

    [Fact]
    public void CheckedCopy_is_independent_of_the_original()
    {
        //Arrange
        byte[] header = TestMedia.OpusHead();
        LiveStreamOptions options = TestMedia.Options();
        options.OpusHeader = header;

        //Act
        LiveStreamOptions copy = options.CheckedCopy();
        options.Width = 9;
        header[9] = 9;

        //Assert
        copy.Width.Should().Be(320);
        copy.OpusHeader.Span[9].Should().Be(1);
    }
}
