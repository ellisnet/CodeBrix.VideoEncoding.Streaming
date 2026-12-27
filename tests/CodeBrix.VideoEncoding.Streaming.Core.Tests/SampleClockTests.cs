using System;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class SampleClockTests
{
    [Fact]
    public void GetCaptureTime_uses_the_block_that_holds_the_sample()
    {
        //Arrange
        SampleClock clock = new SampleClock(48000);
        clock.AddCaptured(TestMedia.Ms(1000), 480);
        clock.AddCaptured(TestMedia.Ms(1012), 480);

        //Assert
        clock.GetCaptureTime(0, 48000).Should().Be(TestMedia.Ms(1000));
        clock.GetCaptureTime(240, 48000).Should().Be(TestMedia.Ms(1005));
        clock.GetCaptureTime(480, 48000).Should().Be(TestMedia.Ms(1012));
        clock.GetCaptureTime(960, 48000).Should().Be(TestMedia.Ms(1022));
        clock.GetCaptureTime(-480, 48000).Should().Be(TestMedia.Ms(990));
    }

    [Fact]
    public void GetCaptureTime_converts_between_rates()
    {
        //Arrange
        SampleClock clock = new SampleClock(44100);
        clock.AddCaptured(TestMedia.Ms(0), 44100);
        clock.AddCaptured(TestMedia.Ms(1500), 44100);

        //Assert
        clock.GetCaptureTime(24000, 48000).Should().Be(TestMedia.Ms(500));
        clock.GetCaptureTime(48000, 48000).Should().Be(TestMedia.Ms(1500));
    }

    [Fact]
    public void GetCaptureTime_stays_exact_after_days_of_small_blocks()
    {
        //Arrange
        SampleClock clock = new SampleClock(48000);
        const int blocks = 200_000;

        //Act
        for (int i = 0; i < blocks; i++) clock.AddCaptured(TestMedia.Ms(i * 10.0), 480);

        //Assert - also for a position older than what it remembers
        clock.GetCaptureTime((blocks - 3) * 480L, 48000).Should().Be(TestMedia.Ms((blocks - 3) * 10.0));
        clock.GetCaptureTime(0, 48000).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void misuse_is_refused()
    {
        //Arrange
        SampleClock clock = new SampleClock(48000);
        Action zeroRate = () => new SampleClock(0);
        Action negativeCount = () => clock.AddCaptured(TimeSpan.Zero, -1);
        Action nothingYet = () => clock.GetCaptureTime(0, 48000);
        Action zeroPositionRate = () => clock.GetCaptureTime(0, 0);

        //Assert
        zeroRate.Should().Throw<ArgumentOutOfRangeException>();
        negativeCount.Should().Throw<ArgumentOutOfRangeException>();
        nothingYet.Should().Throw<InvalidOperationException>();
        zeroPositionRate.Should().Throw<ArgumentOutOfRangeException>();
    }
}
