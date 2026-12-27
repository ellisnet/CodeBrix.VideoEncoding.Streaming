using System;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class OpusHeaderInfoTests
{
    [Fact]
    public void TryRead_reads_channels_and_pre_skip()
    {
        //Act
        bool read = OpusHeaderInfo.TryRead(TestMedia.OpusHead(2, 3840), out OpusHeaderInfo info);

        //Assert
        read.Should().BeTrue();
        info.Channels.Should().Be(2);
        info.PreSkip.Should().Be(3840);
        info.MappingFamily.Should().Be(0);
    }

    [Theory]
    [InlineData(0, 0x20)]
    [InlineData(8, 16)]
    [InlineData(9, 0)]
    [InlineData(9, 3)]
    [InlineData(18, 1)]
    public void TryRead_refuses_a_wrong_field(int offset, byte value)
    {
        //Arrange
        byte[] header = TestMedia.OpusHead();
        header[offset] = value;

        //Act
        bool read = OpusHeaderInfo.TryRead(header, out _);

        //Assert
        read.Should().BeFalse();
    }

    [Fact]
    public void TryRead_refuses_a_short_header()
        => OpusHeaderInfo.TryRead(TestMedia.OpusHead().AsSpan(0, 18), out _).Should().BeFalse();
}
