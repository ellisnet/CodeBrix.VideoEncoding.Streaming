using System;
using System.Collections.Generic;
using System.Linq;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class RtcpReaderTests
{
    private const string Block1 = "00000001" + "10000005" + "00000000" + "00000000" + "00000000" + "00000000";
    private const string Block2 = "00000002" + "00FFFFFE" + "00000000" + "00000000" + "00000000" + "00000000";

    [Fact]
    public void Read_finds_the_reports_of_receivers_and_of_receivers_that_send()
    {
        //Arrange
        string receiver = "82C9000D" + "99999999" + Block1 + Block2;
        string sender = "81C8000C" + "99999999" + new string('0', 40) + Block1;
        string description = "81CA0002" + "99999999" + "01000000";

        //Act
        List<ReceptionReport> reports = Read(receiver + description + sender);

        //Assert
        reports.Select(report => (report.Ssrc, report.PacketsLost)).Should().Equal((1u, 5), (2u, -2), (1u, 5));
    }

    [Theory]
    [InlineData("")]
    [InlineData("81C9")]
    [InlineData("81C9FFFF99999999")]
    [InlineData("41C9000799999999" + Block1)]
    [InlineData("9FC9000199999999")]
    [InlineData("81C8000199999999")]
    [InlineData("80C9000000000000")]
    public void Read_does_not_trust_lengths_and_counts(string packet)
        => Read(packet).Should().BeEmpty();

    [Fact]
    public void Read_survives_anything()
    {
        //Arrange
        Random random = new Random(3);

        //Act
        for (int i = 0; i < 20_000; i++)
        {
            byte[] packet = new byte[random.Next(200)];
            random.NextBytes(packet);
            if (packet.Length > 3)
            {
                packet[0] = (byte)(0x80 | (packet[0] & 0x3F));
                packet[1] = (byte)(200 + (packet[1] & 1));
                packet[2] = 0;
                packet[3] &= 0x3F;
            }

            //Assert - no exception, and no more than fits
            List<ReceptionReport> reports = new List<ReceptionReport>();
            RtcpReader.Read(packet, reports);
            reports.Count.Should().BeLessThanOrEqualTo(packet.Length / 24);
        }
    }

    private static List<ReceptionReport> Read(string hexadecimal)
    {
        List<ReceptionReport> reports = new List<ReceptionReport>();
        RtcpReader.Read(Convert.FromHexString(hexadecimal), reports);
        return reports;
    }
}
