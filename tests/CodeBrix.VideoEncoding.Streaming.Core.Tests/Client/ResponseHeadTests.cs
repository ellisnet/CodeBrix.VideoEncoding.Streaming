using System;
using System.Linq;
using System.Text;
using CodeBrix.VideoEncoding.Streaming.Core.Client;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests.Client;

public class ResponseHeadTests
{
    [Fact]
    public void Parse_reads_status_and_repeated_headers()
    {
        //Act
        ResponseHead head = Parse("RTSP/1.0 401 Not Authorized Here\r\nCSeq: 3\r\nWWW-Authenticate: Digest a\r\nwww-authenticate: Basic b\r\nContent-Length: 7\r\n\r\n");

        //Assert
        head.StatusCode.Should().Be(401);
        head.Reason.Should().Be("Not Authorized Here");
        head["cseq"].Should().Be("3");
        head["Session"].Should().BeEmpty();
        head.All("WWW-Authenticate").ToArray().Should().Equal("Digest a", "Basic b");
        head.ContentLength().Should().Be(7);
    }

    [Fact]
    public void Parse_marks_a_request_from_the_server() =>
        Parse("OPTIONS * RTSP/1.0\r\nCSeq: 1\r\n\r\n").StatusCode.Should().Be(0);

    [Fact]
    public void Parse_refuses_other_protocols()
    {
        //Act
        Action parse = () => Parse("HTTP/1.1 400 Bad Request\r\n\r\n");

        //Assert
        parse.Should().Throw<RequestFormatException>();
    }

    private static ResponseHead Parse(string text) => ResponseHead.Parse(Encoding.Latin1.GetBytes(text));
}
