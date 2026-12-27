using System;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class RtcpWriterTests
{
    [Fact]
    public void ToNtp_counts_from_1900_with_a_binary_fraction()
        => RtcpWriter.ToNtp(new DateTime(1970, 1, 1, 0, 0, 0, 500, DateTimeKind.Utc)).Should().Be((2208988800UL << 32) | 0x80000000);

    [Theory]
    [InlineData("a")]
    [InlineData("ab")]
    [InlineData("abc")]
    [InlineData("abcd")]
    [InlineData("0123456789abcdef01234567")]
    public void WriteReport_writes_whole_words_and_ends_the_name_with_a_zero(string name)
    {
        //Arrange
        byte[] target = new byte[RtcpWriter.MaxLength];
        Array.Fill(target, (byte)0xEE);
        RtpReceiver receiver = new RtpReceiver();

        //Act
        int length = RtcpWriter.WriteReport(target, 7, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), 8, 9, 10, name, goodbye: true);
        receiver.AddControl(target.AsSpan(0, length));

        //Assert
        (length % 4).Should().Be(0);
        target[28 + 10 + name.Length].Should().Be(0);
        receiver.Reports[0].Should().Be(new RtpReceiver.Report(7, new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc), 8, 9, 10) { Name = name, IsGoodbye = true });
    }
}
