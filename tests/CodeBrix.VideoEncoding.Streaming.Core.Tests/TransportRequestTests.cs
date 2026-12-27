using CodeBrix.VideoEncoding.Streaming.Core.Rtsp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class TransportRequestTests
{
    [Theory]
    [InlineData("RTP/AVP;unicast;client_port=50000-50001", 50000, 50001)]
    [InlineData("rtp/avp/udp; unicast; client_port=50000", 50000, 50001)]
    [InlineData("RTP/AVP;unicast;destination=10.9.8.7;client_port=6000-6007;mode=\"PLAY\"", 6000, 6007)]
    [InlineData("RTP/AVP;multicast,RTP/AVP;unicast;client_port=5000-5001", 5000, 5001)]
    public void Choose_reads_udp_ports(string header, int media, int control)
    {
        //Act
        TransportRequest request = TransportRequest.Choose(header, allowUdp: true);

        //Assert
        request.IsTcp.Should().BeFalse();
        request.MediaPort.Should().Be(media);
        request.ControlPort.Should().Be(control);
    }

    [Theory]
    [InlineData("RTP/AVP/TCP;unicast;interleaved=2-3", 2, 3)]
    [InlineData("RTP/AVP/TCP;interleaved=254", 254, 255)]
    [InlineData("RTP/AVP/TCP;unicast", -1, -1)]
    [InlineData("RTP/AVP;unicast;client_port=5000-5001,RTP/AVP/TCP;unicast;interleaved=0-1", 0, 1)]
    public void Choose_reads_tcp_channels(string header, int media, int control)
    {
        //Act
        TransportRequest request = TransportRequest.Choose(header, allowUdp: false);

        //Assert
        request.IsTcp.Should().BeTrue();
        request.MediaChannel.Should().Be(media);
        request.ControlChannel.Should().Be(control);
    }

    [Theory]
    [InlineData("")]
    [InlineData(",;,")]
    [InlineData("RTP/AVP")]
    [InlineData("RTP/AVP;multicast;client_port=5000-5001")]
    [InlineData("RTP/AVP;unicast;client_port=53-54")]
    [InlineData("RTP/AVP;unicast;client_port=0-1")]
    [InlineData("RTP/AVP;unicast;client_port=65535")]
    [InlineData("RTP/AVP;unicast;client_port=70000-70001")]
    [InlineData("RTP/AVP;unicast;client_port=-5000")]
    [InlineData("RTP/AVP;unicast;client_port=abc")]
    [InlineData("RTP/AVP/TCP;interleaved=255-256")]
    [InlineData("RTP/AVP/TCP;interleaved=1-1")]
    [InlineData("RTP/SAVP;unicast;client_port=5000-5001")]
    public void Choose_refuses_what_cannot_be_served(string header)
        => TransportRequest.Choose(header, allowUdp: true).Should().BeNull();
}
