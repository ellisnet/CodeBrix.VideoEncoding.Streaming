using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class RtpTrackReceiverTests
{
    private readonly List<LivePacket> packets = new List<LivePacket>();
    private readonly RtpTrackReceiver receiver;

    public RtpTrackReceiverTests()
    {
        receiver = new RtpTrackReceiver(false, 111, new ReceiveClock(90000, 48000), true, packets.Add);
    }

    [Fact]
    public void padding_extensions_and_sources_are_skipped()
    {
        //Arrange - version 2 with padding, an extension of one word and one contributing source
        byte[] packet = Convert.FromHexString("B16F0001000003E800000007" + "0000000A" + "BEDE0001AABBCCDD" + "F8010203" + "0002");

        //Act
        receiver.OnMedia(packet, default);

        //Assert
        packets.Should().ContainSingle().Which.Data.ToArray().Should().Equal(0xF8, 1, 2, 3);
    }

    [Theory]
    [InlineData("")]
    [InlineData("806F0001000003E8000000")]
    [InlineData("406F0001000003E800000007F8")]
    [InlineData("80600001000003E800000007F8")]
    [InlineData("A06F0001000003E800000007F8FF")]
    [InlineData("8F6F0001000003E800000007F8FF")]
    [InlineData("906F0001000003E800000007BEDEFFFF")]
    public void what_is_not_a_packet_of_the_track_is_ignored(string hex)
    {
        //Act
        receiver.OnMedia(Convert.FromHexString(hex), default);

        //Assert
        packets.Should().BeEmpty();
    }

    [Fact]
    public void a_loss_is_counted_reported_and_passed_on()
    {
        //Arrange
        foreach (int i in new[] { 1, 2, 4, 5 }) receiver.OnMedia(Sound(i), TestMedia.Ms(i * 20));
        receiver.OnMedia(Sound(6), TestMedia.Ms(4 * 20 + ReorderBuffer.MaxWait));
        byte[] report = new byte[RtcpWriter.MaxLength];

        //Act
        int length = receiver.WriteReport(report, "me", TestMedia.Ms(300));
        List<ReceptionReport> read = new List<ReceptionReport>();
        RtcpReader.Read(report.AsSpan(0, length), read);

        //Assert
        packets.Select(packet => packet.FollowsLoss).Should().Equal(false, false, true, false, false);
        receiver.PacketsLost.Should().Be(1);
        report[1].Should().Be(201);
        read.Should().ContainSingle();
        read[0].Ssrc.Should().Be(7);
        read[0].PacketsLost.Should().Be(1);
        BinaryPrimitives.ReadUInt32BigEndian(report.AsSpan(16)).Should().Be(6, "the highest number seen");
    }

    [Fact]
    public void nothing_is_reported_before_something_has_come()
        => receiver.WriteReport(new byte[RtcpWriter.MaxLength], "me", default).Should().Be(0);

    [Fact]
    public void a_sender_that_starts_again_is_placed_anew()
    {
        //Act
        receiver.OnMedia(Sound(1), TestMedia.Ms(0));
        byte[] other = Sound(30000);
        other[11] = 8;
        receiver.OnMedia(other, TestMedia.Ms(5000));

        //Assert
        packets.Should().HaveCount(2);
        packets[1].Time.TotalMilliseconds.Should().BeApproximately(5000, 0.01);
        receiver.PacketsLost.Should().Be(0);
    }

    private static byte[] Sound(int sequence)
    {
        byte[] packet = Convert.FromHexString("806F0000000000000000000700000000");
        BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(2), (ushort)sequence);
        BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), (uint)sequence * 960);
        TestMedia.Audio(sequence).CopyTo(packet, 12);
        return packet;
    }
}
