using System;
using CodeBrix.VideoEncoding.Streaming.Core.WebM;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class EbmlBufferTests
{
    [Theory]
    [InlineData(0, "80")]
    [InlineData(126, "FE")]
    [InlineData(127, "407F")]
    [InlineData(16382, "7FFE")]
    [InlineData(16383, "203FFF")]
    [InlineData(2097150, "3FFFFE")]
    [InlineData(2097151, "101FFFFF")]
    public void WriteSize_never_writes_the_value_that_means_unknown(long size, string expected)
    {
        //Arrange
        byte[] target = new byte[8];

        //Act
        int length = EbmlBuffer.WriteSize(target, size);

        //Assert
        Convert.ToHexString(target, 0, length).Should().Be(expected);
    }

    [Fact]
    public void Unsigned_uses_as_few_bytes_as_the_value_needs()
    {
        //Arrange
        EbmlBuffer buffer = new EbmlBuffer();

        //Act
        buffer.Unsigned(0xD7, 0);
        buffer.Unsigned(0x73C5, 256);
        buffer.Unsigned(0xD7, ulong.MaxValue);

        //Assert
        Convert.ToHexString(buffer.ToArray()).Should().Be("D7810073C5820100D788FFFFFFFFFFFFFFFF");
    }
}
