using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class OpusPacketLengthTests
{
    [Theory]
    [InlineData(0, 480)]
    [InlineData(1, 960)]
    [InlineData(2, 1920)]
    [InlineData(3, 2880)]
    [InlineData(4, 480)]
    [InlineData(7, 2880)]
    [InlineData(8, 480)]
    [InlineData(11, 2880)]
    [InlineData(12, 480)]
    [InlineData(13, 960)]
    [InlineData(14, 480)]
    [InlineData(15, 960)]
    [InlineData(16, 120)]
    [InlineData(17, 240)]
    [InlineData(18, 480)]
    [InlineData(19, 960)]
    [InlineData(28, 120)]
    [InlineData(31, 960)]
    public void TryRead_knows_every_kind_of_frame(int configuration, int samples)
    {
        //Arrange
        byte first = (byte)(configuration << 3);

        //Act
        bool one = OpusPacketLength.TryRead(new[] { first }, out int oneFrame);
        bool two = OpusPacketLength.TryRead(new[] { (byte)(first | 1) }, out int twoEqual);
        bool unequal = OpusPacketLength.TryRead(new[] { (byte)(first | 2), (byte)1 }, out int twoUnequal);

        //Assert
        (one && two && unequal).Should().BeTrue();
        oneFrame.Should().Be(samples);
        twoEqual.Should().Be(2 * samples);
        twoUnequal.Should().Be(2 * samples);
    }

    [Theory]
    [InlineData(31, 6, 5760)]
    [InlineData(16, 48, 5760)]
    [InlineData(1, 3, 2880)]
    public void TryRead_multiplies_by_the_frame_count(int configuration, int frames, int samples)
    {
        //Act - the upper bits of the second byte announce padding and variable sizes, not frames
        bool read = OpusPacketLength.TryRead(new[] { (byte)((configuration << 3) | 3), (byte)(frames | 0xC0) }, out int actual);

        //Assert
        read.Should().BeTrue();
        actual.Should().Be(samples);
    }

    [Theory]
    [InlineData(new byte[0])]
    [InlineData(new byte[] { 0xFB })]
    [InlineData(new byte[] { 0xFB, 0 })]
    [InlineData(new byte[] { 0xFB, 7 })]
    [InlineData(new byte[] { 0x83, 49 })]
    public void TryRead_refuses_what_is_not_a_packet(byte[] packet)
        => OpusPacketLength.TryRead(packet, out _).Should().BeFalse();
}
