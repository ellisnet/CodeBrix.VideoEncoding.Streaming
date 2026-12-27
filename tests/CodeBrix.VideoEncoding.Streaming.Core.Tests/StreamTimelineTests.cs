using System;
using CodeBrix.VideoEncoding.Streaming.Core.Timing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class StreamTimelineTests
{
    private static readonly DateTime Now = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void the_first_packet_is_zero_and_earlier_ones_are_dropped()
    {
        //Arrange
        StreamTimeline timeline = new StreamTimeline();

        //Act
        bool audio = timeline.TryPlaceAudio(TestMedia.Ms(50_000), 960, Now, out TimeSpan audioTime, out _, out _);
        bool early = timeline.TryPlaceVideo(TestMedia.Ms(49_999), Now.AddSeconds(1), out _);
        bool video = timeline.TryPlaceVideo(TestMedia.Ms(50_010), Now.AddSeconds(1), out TimeSpan videoTime);

        //Assert
        audio.Should().BeTrue();
        audioTime.Should().Be(TimeSpan.Zero);
        early.Should().BeFalse();
        video.Should().BeTrue();
        videoTime.Should().Be(TestMedia.Ms(10));
        timeline.StartedAtUtc.Should().Be(Now);
    }

    [Fact]
    public void TryPlaceVideo_makes_every_time_later_than_the_one_before()
    {
        //Arrange
        StreamTimeline timeline = new StreamTimeline();
        timeline.TryPlaceVideo(TestMedia.Ms(100), Now, out _);

        //Act
        timeline.TryPlaceVideo(TestMedia.Ms(100), Now, out TimeSpan same);
        timeline.TryPlaceVideo(TestMedia.Ms(100.5), Now, out TimeSpan close);
        timeline.TryPlaceVideo(TestMedia.Ms(133), Now, out TimeSpan normal);

        //Assert
        same.Should().Be(TestMedia.Ms(1));
        close.Should().Be(TestMedia.Ms(2));
        normal.Should().Be(TestMedia.Ms(33));
    }
}
