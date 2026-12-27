using System;
using System.Collections.Generic;
using System.Net;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class ViewerAccessTests
{
    [Fact]
    public void FromRequest_reads_what_ToHeaders_writes()
    {
        //Arrange
        ViewerAccess login = ViewerAccess.Login("Jürgen", "a:b\"c d");

        //Act
        ViewerAccess read = ViewerAccess.FromRequest(Request(login.ToHeaders()));
        ViewerAccess anonymous = ViewerAccess.FromRequest(Request(ViewerAccess.Anonymous.ToHeaders()));
        ViewerAccess none = ViewerAccess.FromRequest(Request(string.Empty));

        //Assert
        (read.UserName, read.Password).Should().Be(("Jürgen", "a:b\"c d"));
        anonymous.IsAnonymous.Should().BeTrue();
        none.Should().BeNull();
    }

    [Theory]
    [InlineData("X-CodeBrix-Viewer-Access: everybody\r\n")]
    [InlineData("X-CodeBrix-Viewer-Access: login\r\n")]
    [InlineData("X-CodeBrix-Viewer-Access: login\r\nX-CodeBrix-Viewer-User: YQ==\r\nX-CodeBrix-Viewer-Password: secret!\r\n")]
    public void FromRequest_refuses_what_it_does_not_understand(string headers)
    {
        //Arrange
        Action read = () => ViewerAccess.FromRequest(Request(headers));

        //Assert - anything else could let everybody watch by mistake
        read.Should().Throw<FormatException>().Which.Message.Should().NotContain("secret");
    }

    [Theory]
    [InlineData("a:b", "c")]
    [InlineData("a\n", "c")]
    [InlineData("a", "c\r")]
    [InlineData("a", "")]
    [InlineData("", "c")]
    public void Login_refuses_what_cannot_be_sent(string userName, string password)
    {
        //Arrange
        Action create = () => ViewerAccess.Login(userName, password);

        //Assert
        create.Should().Throw<ArgumentException>();
    }

    [Theory]
    [InlineData("https://server/a b")]
    [InlineData("https://server/\r\nX: y")]
    public void AddTo_refuses_an_address_that_would_break_the_answer(string address)
    {
        //Arrange
        Action add = () => ViewerAccess.AddTo(LiveServerReply.Refuse(400), true, address);

        //Assert
        add.Should().Throw<ArgumentException>();
    }

    private static LiveServerRequest Request(string lines)
    {
        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (string line in lines.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split(": ", 2);
            headers[parts[0]] = parts[1];
        }

        return new LiveServerRequest("GET", "/a", string.Empty, headers, default, new IPEndPoint(IPAddress.Loopback, 1), true);
    }
}
