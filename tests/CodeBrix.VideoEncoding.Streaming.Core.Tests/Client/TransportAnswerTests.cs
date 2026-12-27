using CodeBrix.VideoEncoding.Streaming.Core.Client;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests.Client;

public class TransportAnswerTests
{
    [Theory]
    [InlineData("RTP/AVP;unicast;client_port=5000-5001;server_port=8000-8001;ssrc=AB", "server_port", 65535, 8000, 8001)]
    [InlineData("RTP/AVP; unicast; server_port=8000", "server_port", 65535, 8000, 8001)]
    [InlineData("RTP/AVP/TCP;interleaved=4-5", "interleaved", 255, 4, 5)]
    public void TryReadPair_finds_the_numbers(string transport, string name, int largest, int first, int second)
    {
        //Act
        bool found = TransportAnswer.TryReadPair(transport, name, largest, out int one, out int two);

        //Assert
        found.Should().BeTrue();
        (one, two).Should().Be((first, second));
    }

    [Theory]
    [InlineData("RTP/AVP/TCP;unicast")]
    [InlineData("RTP/AVP/TCP;interleaved=255")]
    [InlineData("RTP/AVP/TCP;interleaved=a-b")]
    public void TryReadPair_refuses_what_is_missing_or_wrong(string transport) =>
        TransportAnswer.TryReadPair(transport, "interleaved", 255, out _, out _).Should().BeFalse();
}
