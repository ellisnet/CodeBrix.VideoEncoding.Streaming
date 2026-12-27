using System;
using System.Collections.Generic;
using System.Net;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class LiveServerRequestTests
{
    [Theory]
    [InlineData("Basic bWU6YTpi", "me", "a:b", null)]
    [InlineData("basic OnRva2Vu", "", "token", null)]
    [InlineData("Bearer abc.def", null, null, "abc.def")]
    [InlineData("Basic !!!", null, null, null)]
    [InlineData("Basic bWU=", null, null, null)]
    [InlineData("", null, null, null)]
    public void the_login_is_read_from_the_header(string authorization, string userName, string password, string token)
    {
        //Act
        LiveServerRequest request = Request(authorization);

        //Assert
        request.UserName.Should().Be(userName);
        request.Password.Should().Be(password);
        request.BearerToken.Should().Be(token);
        request.HasLogin.Should().Be(userName != null || token != null);
        request.CheckDigest("me", "a:b").Should().BeFalse();
    }

    [Theory]
    [InlineData("token=a%2Bb&x=1", "a+b")]
    [InlineData("x=1&token=a+b", "a b")]
    [InlineData("token", "")]
    [InlineData("tokens=1", null)]
    [InlineData("", null)]
    public void GetQueryValue_decodes(string query, string expected)
        => Request(string.Empty, query).GetQueryValue("token").Should().Be(expected);

    [Theory]
    [InlineData("server.example.com:8080", "server.example.com")]
    [InlineData("server.example.com", "server.example.com")]
    [InlineData("[::1]:8080", "[::1]")]
    [InlineData("[::1]", "[::1]")]
    public void Host_has_no_port(string header, string expected)
        => Request(string.Empty, host: header).Host.Should().Be(expected);

    private static LiveServerRequest Request(string authorization, string query = "", string host = "x")
    {
        Dictionary<string, string> headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Authorization"] = authorization, ["Host"] = host };
        return new LiveServerRequest("GET", "/a", query, headers, default, new IPEndPoint(IPAddress.Loopback, 1), true);
    }
}
