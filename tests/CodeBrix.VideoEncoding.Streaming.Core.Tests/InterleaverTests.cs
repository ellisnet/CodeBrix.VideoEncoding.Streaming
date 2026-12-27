using System;
using System.Collections.Generic;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Timing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class InterleaverTests
{
    private readonly Interleaver interleaver = new Interleaver(TestMedia.Ms(150));

    [Fact]
    public void packets_leave_in_time_order_when_the_other_track_has_caught_up()
    {
        //Act
        List<string> first = AddAndTake(Video(0), 0);
        List<string> second = AddAndTake(Video(33), 33);
        List<string> third = AddAndTake(Audio(10), 40);
        List<string> fourth = AddAndTake(Audio(33), 60);

        //Assert - at equal times the picture goes first, so a cluster starts with its key frame
        first.Should().BeEmpty();
        second.Should().BeEmpty();
        third.Should().Equal("V0", "A10");
        fourth.Should().Equal("V33", "A33");
    }

    [Fact]
    public void a_silent_track_holds_nothing_longer_than_the_limit()
    {
        //Arrange
        interleaver.Add(Video(0), TestMedia.Ms(0));

        //Act
        List<string> early = Take(149);
        TimeSpan deadline = interleaver.NextDeadline();
        List<string> late = Take(150);

        //Assert
        early.Should().BeEmpty();
        deadline.Should().Be(TestMedia.Ms(150));
        late.Should().Equal("V0");
        interleaver.IsEmpty.Should().BeTrue();
    }

    [Fact]
    public void TryTake_tells_how_early_a_later_packet_can_be()
    {
        //Arrange
        interleaver.Add(Audio(500), TestMedia.Ms(500));
        interleaver.TryTake(TestMedia.Ms(500), flush: true, out _, out _);
        interleaver.Add(Video(700), TestMedia.Ms(700));

        //Act
        interleaver.TryTake(TestMedia.Ms(700), flush: true, out _, out TimeSpan behind);
        interleaver.Add(Video(9000), TestMedia.Ms(9000));
        interleaver.TryTake(TestMedia.Ms(9000), flush: true, out _, out TimeSpan silent);

        //Assert - a track that has been silent for long is not waited for
        behind.Should().Be(TestMedia.Ms(500));
        silent.Should().Be(TestMedia.Ms(9000));
    }

    private static MediaPacket Video(double ms) => MediaPacket.Video(new byte[1], TestMedia.Ms(ms), false, 0);

    private static MediaPacket Audio(double ms) => MediaPacket.Audio(new byte[1], TestMedia.Ms(ms), 0, false);

    private List<string> AddAndTake(MediaPacket packet, double now)
    {
        interleaver.Add(packet, TestMedia.Ms(now));
        return Take(now);
    }

    private List<string> Take(double now)
    {
        List<string> taken = new List<string>();
        while (interleaver.TryTake(TestMedia.Ms(now), false, out MediaPacket packet, out _))
            taken.Add((packet.IsVideo ? "V" : "A") + packet.Time.TotalMilliseconds);
        return taken;
    }
}
