using System;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class ReceiveClockTests
{
    private static readonly DateTime Start = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private readonly ReceiveClock clock = new ReceiveClock(90000, 48000);

    [Fact]
    public void reports_bring_picture_and_sound_together()
    {
        //Arrange - the sound arrives 300 ms later than the picture of the same moment
        clock.TimeOf(true, 1000, TestMedia.Ms(0));
        clock.TimeOf(false, 5000, TestMedia.Ms(300));

        //Act
        clock.OnReport(true, Ntp(0), 1000, TestMedia.Ms(400));
        clock.OnReport(false, Ntp(0), 5000, TestMedia.Ms(700));
        TimeSpan video = clock.TimeOf(true, 1000 + 90000, TestMedia.Ms(1000));
        TimeSpan audio = clock.TimeOf(false, 5000 + 48000, TestMedia.Ms(1300));

        //Assert
        video.TotalMilliseconds.Should().BeApproximately(1000, 0.01);
        audio.TotalMilliseconds.Should().BeApproximately(1000, 0.01);
    }

    [Fact]
    public void the_count_may_wrap_around()
    {
        //Arrange
        uint first = uint.MaxValue - 45000;
        clock.TimeOf(true, first, TestMedia.Ms(50));

        //Act
        TimeSpan after = clock.TimeOf(true, unchecked(first + 90000), TestMedia.Ms(0));
        TimeSpan last = default;
        for (long i = 1; i <= 100; i++) last = clock.TimeOf(true, unchecked((uint)(first + (i * 90000 * 3600))), default);

        //Assert - a hundred hours, in which the count wraps many times
        after.TotalMilliseconds.Should().BeApproximately(1050, 0.01);
        last.TotalHours.Should().BeApproximately(100, 0.0001);
    }

    [Fact]
    public void a_step_of_the_senders_clock_does_not_move_the_stream()
    {
        //Arrange
        clock.OnReport(true, Ntp(0), 0, TestMedia.Ms(0));
        clock.OnReport(false, Ntp(0), 0, TestMedia.Ms(0));

        //Act - the sender's clock is set an hour ahead
        clock.OnReport(true, Ntp(3_605_000), 5 * 90000, TestMedia.Ms(5000));
        clock.OnReport(false, Ntp(3_605_000), 5 * 48000, TestMedia.Ms(5000));

        //Assert
        clock.TimeOf(true, 6 * 90000, default).TotalMilliseconds.Should().BeApproximately(6000, 0.01);
        clock.TimeOf(false, 6 * 48000, default).TotalMilliseconds.Should().BeApproximately(6000, 0.01);
    }

    [Fact]
    public void a_report_without_a_time_is_ignored()
    {
        //Arrange
        clock.TimeOf(true, 0, TestMedia.Ms(100));

        //Act
        clock.OnReport(true, 0, 90000, TestMedia.Ms(200));

        //Assert
        clock.TimeOf(true, 90000, default).TotalMilliseconds.Should().BeApproximately(1100, 0.01);
    }

    private static ulong Ntp(double milliseconds) => RtcpWriter.ToNtp(Start.AddMilliseconds(milliseconds));
}
