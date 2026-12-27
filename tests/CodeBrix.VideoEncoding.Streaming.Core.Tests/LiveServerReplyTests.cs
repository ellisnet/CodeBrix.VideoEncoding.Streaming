using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class LiveServerReplyTests
{
    private readonly TestHandler handler = new TestHandler();

    [Fact]
    public async Task WriteBodyAsync_serves_a_stream_for_another_web_server()
    {
        //Arrange
        using LiveStream stream = TestMedia.Stream(sound: false);
        using CollectingStream destination = new CollectingStream();
        object tag = new object();
        LiveServerReply reply = LiveServerReply.Watch(stream, handler.Lease(), tag);

        //Act
        Task writing = reply.WriteBodyAsync(Request("GET"), destination, TestContext.Current.CancellationToken);
        await Wait.Until(() => stream.HasViewers, "the viewer");
        StreamViewer viewer = stream.GetViewers()[0];
        stream.WriteVideo(TestMedia.Video(0, true), default);
        stream.Complete();
        await Wait.For(writing);

        //Assert
        reply.Headers["Content-Type"].Should().Be("video/webm");
        destination.Document().Video.Count().Should().Be(1);
        viewer.Tag.Should().BeSameAs(tag);
        viewer.IsSecure.Should().BeTrue();
        viewer.Path.Should().Be("/a");
        handler.OpenLeases.Should().Be(0);
    }

    [Fact]
    public async Task WriteBodyAsync_ends_quietly_when_the_client_goes()
    {
        //Arrange
        using LiveStream stream = TestMedia.Stream(sound: false);
        using CollectingStream destination = new CollectingStream();
        using CancellationTokenSource gone = new CancellationTokenSource();
        Task writing = LiveServerReply.Watch(stream, handler.Lease()).WriteBodyAsync(Request("GET"), destination, gone.Token);
        await Wait.Until(() => stream.HasViewers, "the viewer");

        //Act
        await gone.CancelAsync();
        await Wait.For(writing);

        //Assert
        stream.HasViewers.Should().BeFalse();
        handler.OpenLeases.Should().Be(0);
    }

    [Theory]
    [InlineData("GET", "Not Found\n")]
    [InlineData("HEAD", "")]
    public async Task WriteBodyAsync_writes_a_body_unless_only_the_head_was_asked_for(string method, string expected)
    {
        //Arrange
        using MemoryStream destination = new MemoryStream();

        //Act
        await LiveServerReply.Refuse(404).WriteBodyAsync(Request(method), destination, TestContext.Current.CancellationToken);

        //Assert
        Encoding.UTF8.GetString(destination.ToArray()).Should().Be(expected);
    }

    [Fact]
    public void AskLogin_challenges()
        => LiveServerReply.AskLogin("My cameras").Headers["WWW-Authenticate"].Should().Be("Basic realm=\"My cameras\", charset=\"UTF-8\"");

    [Fact]
    public void what_would_break_the_answer_is_refused()
    {
        //Act
        Action lineBreak = () => LiveServerReply.Redirect("https://a/\r\nSet-Cookie: x");
        Action name = () => LiveServerReply.Refuse(400).WithHeader("a b", "c");
        Action realm = () => LiveServerReply.AskLogin("a\"b");
        Action status = () => LiveServerReply.Refuse(200);

        //Assert
        lineBreak.Should().Throw<ArgumentException>();
        name.Should().Throw<ArgumentException>();
        realm.Should().Throw<ArgumentException>();
        status.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static LiveServerRequest Request(string method) =>
        new LiveServerRequest(method, "/a", string.Empty, new Dictionary<string, string>(), default, new IPEndPoint(IPAddress.Loopback, 1), true);
}
