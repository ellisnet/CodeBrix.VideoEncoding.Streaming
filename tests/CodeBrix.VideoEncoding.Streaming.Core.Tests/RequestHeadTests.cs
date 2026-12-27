using System;
using System.Linq;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class RequestHeadTests
{
    [Fact]
    public void Parse_reads_line_and_headers()
    {
        //Act
        RequestHead head = Parse("GET /web%20cam/?a=1&b HTTP/1.1\r\nHost: x\r\nuser-agent:  VLC/3 \r\nHost: second\r\n\r\n");

        //Assert
        head.Method.Should().Be("GET");
        head.Protocol.Should().Be("HTTP/1.1");
        head.Path.Should().Be("/web cam");
        head.Query.Should().Be("a=1&b");
        head["User-Agent"].Should().Be("VLC/3");
        head["host"].Should().Be("x");
        head["Range"].Should().BeEmpty();
        head.ContentLength().Should().Be(0);
    }

    [Theory]
    [InlineData("rtsp://10.0.0.1:8554/webcam/trackID=1", "/webcam/trackID=1")]
    [InlineData("rtsp://user:pass@host/webcam", "/webcam")]
    [InlineData("rtsp://host:8554", "/")]
    [InlineData("/K%C3%BCche", "/Küche")]
    [InlineData("*", "/*")]
    [InlineData("/%", null)]
    [InlineData("/a%4", null)]
    [InlineData("/a%zz", null)]
    [InlineData("/a%0D%0Ab", null)]
    [InlineData("/a%41", "/aA")]
    public void Path_is_taken_from_every_form_of_address(string target, string path)
        => Parse($"DESCRIBE {target} RTSP/1.0\r\n\r\n").Path.Should().Be(path);

    [Theory]
    [InlineData("GET /\r\n\r\n")]
    [InlineData("GET  / HTTP/1.1\r\n\r\n")]
    [InlineData("G\u0001T / HTTP/1.1\r\n\r\n")]
    [InlineData("GET /\u00FF HTTP/1.1\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\nno colon\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\n: no name\r\n\r\n")]
    [InlineData("GET / HTTP/1.1\r\nbad name: x\r\n\r\n")]
    public void Parse_refuses_malformed_requests(string text)
    {
        //Act
        Action parse = () => Parse(text);

        //Assert
        parse.Should().Throw<RequestFormatException>().Which.StatusCode.Should().Be(400);
    }

    [Fact]
    public void Parse_limits_the_number_of_headers()
    {
        //Arrange
        string headers = string.Concat(Enumerable.Range(0, 101).Select(i => $"h{i}: x\r\n"));

        //Act
        Action parse = () => Parse($"GET / HTTP/1.1\r\n{headers}\r\n");

        //Assert
        parse.Should().Throw<RequestFormatException>().Which.StatusCode.Should().Be(431);
    }

    [Theory]
    [InlineData("-1", 400)]
    [InlineData("12x", 400)]
    [InlineData("99999999999999999999", 400)]
    [InlineData("16385", 413)]
    public void ContentLength_is_not_trusted(string length, int statusCode)
    {
        //Arrange
        RequestHead head = Parse($"SET_PARAMETER / RTSP/1.0\r\nContent-Length: {length}\r\n\r\n");

        //Act
        Action read = () => head.ContentLength();

        //Assert
        read.Should().Throw<RequestFormatException>().Which.StatusCode.Should().Be(statusCode);
    }

    private static RequestHead Parse(string text) => RequestHead.Parse(Encoding.Latin1.GetBytes(text));
}
