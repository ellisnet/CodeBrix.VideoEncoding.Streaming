using System;
using System.Net;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class LiveServerOptionsTests
{
    public static TheoryData<string, Action<LiveServerOptions>> WrongOptions() => new TheoryData<string, Action<LiveServerOptions>>
    {
        { "ListenAddress", options => options.ListenAddress = null },
        { "Port", options => options.Port = 65536 },
        { "Port", options => options.Port = -1 },
        { "MaxViewers", options => options.MaxViewers = 0 },
        { "Password", options => options.UserName = "me" },
        { "UserName", options => options.Password = "secret" },
        { "UserName", options => (options.UserName, options.Password) = ("a:b", "secret") },
        { "UserName", options => (options.UserName, options.Password) = (string.Empty, "secret") },
        { "Password", options => (options.UserName, options.Password) = ("me", "a\r\nb") },
        { "Realm", options => options.Realm = "a\"b" },
        { "Realm", options => options.Realm = "a\r\nb" },
        { "MaxPacketSize", options => options.MaxPacketSize = 100 },
        { "UdpPort", options => options.UdpPort = 5001 }
    };

    [Theory]
    [MemberData(nameof(WrongOptions), DisableDiscoveryEnumeration = true)]
    public void a_wrong_option_is_named(string name, Action<LiveServerOptions> change)
    {
        //Arrange
        LiveServerOptions options = new LiveServerOptions();
        change(options);

        //Act
        Action create = () => new HttpLiveServer(options);

        //Assert
        create.Should().Throw<ArgumentException>().Which.ParamName.Should().Be(name);
    }

    [Fact]
    public void nobody_outside_is_let_in_by_default()
        => new LiveServerOptions().ListenAddress.Should().Be(IPAddress.Loopback);
}
