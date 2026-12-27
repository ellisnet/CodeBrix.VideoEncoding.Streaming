using System;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class SendPacerTests
{
    [Fact]
    public void Take_lets_an_ordinary_picture_pass_and_spreads_a_large_one()
    {
        //Arrange
        SendPacer pacer = new SendPacer();
        TimeSpan now = TimeSpan.Zero;

        //Act
        TimeSpan ordinary = pacer.Take(SendPacer.Burst, now);
        TimeSpan more = pacer.Take(10 * SendPacer.BytesPerMillisecond, now);
        TimeSpan rested = pacer.Take(SendPacer.Burst, now + TimeSpan.FromSeconds(60));
        TimeSpan again = pacer.Take(SendPacer.BytesPerMillisecond, now + TimeSpan.FromSeconds(60));

        //Assert - a long rest does not save up more than one burst
        ordinary.Should().Be(TimeSpan.Zero);
        more.Should().Be(TimeSpan.FromMilliseconds(10));
        rested.Should().Be(TimeSpan.Zero);
        again.Should().Be(TimeSpan.FromMilliseconds(1));
    }
}
