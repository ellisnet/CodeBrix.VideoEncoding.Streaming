using System;
using CodeBrix.VideoEncoding.Streaming.Publishing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests.Publishing;

public class PublishAddressTests
{
    [Theory]
    [InlineData("rtsp://relay.example.com:8554/webcam", "relay.example.com", 8554, "rtsp://relay.example.com:8554/webcam")]
    [InlineData("rtsp://relay.example.com/live/cam/", "relay.example.com", 554, "rtsp://relay.example.com/live/cam")]
    [InlineData("rtsps://relay.example.com/webcam", "relay.example.com", 322, "rtsps://relay.example.com/webcam")]
    [InlineData("RTSP://127.0.0.1:1/a b?key=1", "127.0.0.1", 1, "rtsp://127.0.0.1:1/a%20b?key=1")]
    [InlineData("rtsp://[::1]:8554/webcam", "::1", 8554, "rtsp://[::1]:8554/webcam")]
    public void Parse_takes_an_address_apart(string address, string host, int port, string url)
    {
        //Act
        PublishAddress parsed = PublishAddress.Parse(address);

        //Assert
        parsed.Host.Should().Be(host);
        parsed.Port.Should().Be(port);
        parsed.Url.Should().Be(url);
        parsed.UserName.Should().BeNull();
    }

    [Fact]
    public void Parse_keeps_the_login_out_of_the_url()
    {
        //Act
        PublishAddress parsed = PublishAddress.Parse("rtsp://me:p%40ss%3Aword@relay:8554/webcam");

        //Assert
        parsed.UserName.Should().Be("me");
        parsed.Password.Should().Be("p@ss:word");
        parsed.Url.Should().Be("rtsp://relay:8554/webcam");
    }

    [Theory]
    [InlineData("http://me:secret@relay/webcam")]
    [InlineData("rtsp:///webcam")]
    [InlineData("me:secret@relay/webcam")]
    public void Parse_refuses_other_addresses_without_repeating_them(string address)
    {
        //Act
        Action parse = () => PublishAddress.Parse(address);

        //Assert
        parse.Should().Throw<ArgumentException>().Which.Message.Should().NotContain("secret");
    }
}
