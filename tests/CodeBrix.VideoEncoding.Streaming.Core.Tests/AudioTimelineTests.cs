using System;
using CodeBrix.VideoEncoding.Streaming.Core.Timing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class AudioTimelineTests
{
    private const int Samples = 960;

    [Theory]
    [InlineData(100)]
    [InlineData(-100)]
    [InlineData(0)]
    public void time_follows_a_drifting_jittering_microphone_smoothly(int partsPerMillion)
    {
        //Arrange - an hour of 20 ms packets whose capture times jitter by up to 10 ms
        AudioTimeline timeline = new AudioTimeline();
        Random random = new Random(5);
        double packetMs = 20 * (1 + (partsPerMillion / 1e6));
        double worstError = 0;
        double worstStep = 0;
        double previous = -20;

        //Act
        for (int i = 0; i < 180_000; i++)
        {
            double heard = i * packetMs;
            double jitter = i == 0 ? 0 : random.NextDouble() * 10;
            timeline.TryPlace(TestMedia.Ms(heard + jitter), Samples, out TimeSpan time, out long position, out bool gap).Should().BeTrue();

            gap.Should().BeFalse();
            position.Should().Be((long)i * Samples);
            worstError = Math.Max(worstError, Math.Abs(time.TotalMilliseconds - heard));
            worstStep = Math.Max(worstStep, Math.Abs(time.TotalMilliseconds - previous - 20));
            previous = time.TotalMilliseconds;
        }

        //Assert - in step within the size of the jitter, and never more than 0.5 ms per second of correction
        worstError.Should().BeLessThan(10);
        worstStep.Should().BeLessThan(0.0102);
    }

    [Fact]
    public void a_real_gap_is_followed_on_the_third_packet()
    {
        //Arrange
        AudioTimeline timeline = new AudioTimeline();
        for (int i = 0; i < 10; i++) timeline.TryPlace(TestMedia.Ms(i * 20), Samples, out _, out _, out _);

        //Act - one second is missing
        timeline.TryPlace(TestMedia.Ms(1200), Samples, out TimeSpan first, out _, out bool firstGap);
        timeline.TryPlace(TestMedia.Ms(1220), Samples, out TimeSpan second, out _, out _);
        timeline.TryPlace(TestMedia.Ms(1240), Samples, out TimeSpan third, out long position, out bool thirdGap);
        timeline.TryPlace(TestMedia.Ms(1260), Samples, out TimeSpan fourth, out long next, out bool fourthGap);

        //Assert
        first.TotalMilliseconds.Should().BeApproximately(200, 1);
        second.TotalMilliseconds.Should().BeApproximately(220, 1);
        firstGap.Should().BeFalse();
        third.TotalMilliseconds.Should().BeApproximately(1240, 0.1);
        thirdGap.Should().BeTrue();
        position.Should().Be(1240 * 48);
        fourth.TotalMilliseconds.Should().BeApproximately(1260, 0.1);
        next.Should().Be(1260 * 48);
        fourthGap.Should().BeFalse();
    }

    [Fact]
    public void single_wild_capture_times_change_nothing()
    {
        //Arrange
        AudioTimeline timeline = new AudioTimeline();

        //Act
        for (int i = 0; i < 100; i++)
        {
            double wild = i % 5 == 3 ? 700 : 0;
            timeline.TryPlace(TestMedia.Ms((i * 20) + wild), Samples, out TimeSpan time, out _, out bool gap).Should().BeTrue();

            //Assert
            time.TotalMilliseconds.Should().BeApproximately(i * 20, 0.01);
            gap.Should().BeFalse();
        }
    }

    [Fact]
    public void surplus_sound_is_dropped_and_time_never_runs_back()
    {
        //Arrange - 300 ms too much sound arrives at once, after half a second
        AudioTimeline timeline = new AudioTimeline();
        TimeSpan last = TestMedia.Ms(-20);
        long lastPosition = -Samples;
        int dropped = 0;

        //Act
        for (int i = 0; i < 100; i++)
        {
            double heard = i < 25 ? i * 20 : i < 40 ? 500 : 500 + ((i - 40) * 20);
            if (!timeline.TryPlace(TestMedia.Ms(heard), Samples, out TimeSpan time, out long position, out _))
            {
                dropped++;
                continue;
            }

            time.Should().BeGreaterThan(last);
            position.Should().Be(lastPosition + Samples);
            last = time;
            lastPosition = position;
        }

        //Assert
        dropped.Should().BeInRange(13, 16);
        last.TotalMilliseconds.Should().BeApproximately(500 + (59 * 20), 12);
    }
}
