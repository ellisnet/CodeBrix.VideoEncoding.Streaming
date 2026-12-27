using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public sealed class HttpLiveServerTests : IAsyncDisposable
{
    private readonly LiveServerOptions options = new LiveServerOptions { Port = 0 };
    private readonly LiveStream stream = TestMedia.Stream(sound: false);
    private HttpLiveServer server;

    public async ValueTask DisposeAsync()
    {
        stream.Dispose();
        if (server != null) await Wait.For(server.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task viewers_join_at_different_times_and_each_starts_at_zero()
    {
        //Arrange
        Start();

        //Act
        using RawClient first = await WatchAsync();
        string head = await first.ReadHeadAsync();
        await Wait.Until(() => stream.ViewerCount == 1, "the first viewer");
        for (int i = 0; i < 10; i++) stream.WriteVideo(TestMedia.Video(i, i == 0, 5000), TestMedia.Ms(i * 33));
        using RawClient second = await WatchAsync();
        await second.ReadHeadAsync();
        await Wait.Until(() => stream.ViewerCount == 2, "the second viewer");
        bool asked = stream.TakeKeyFrameRequest();
        for (int i = 10; i < 20; i++) stream.WriteVideo(TestMedia.Video(i, i == 12, 5000), TestMedia.Ms(i * 33));
        WebMDocument all = await first.ReadWebMAsync(document => document.Video.Count() == 20);
        WebMDocument late = await second.ReadWebMAsync(document => document.Video.Count() == 8);

        //Assert
        head.Should().StartWith("HTTP/1.1 200 OK\r\n");
        head.Should().Contain("Content-Type: video/webm\r\n").And.Contain("Cache-Control: no-store\r\n")
            .And.Contain("Accept-Ranges: none\r\n").And.Contain("Connection: close\r\n").And.NotContain("Content-Length");
        asked.Should().BeTrue();
        all.Video.Select(block => block.Milliseconds).Should().Equal(Enumerable.Range(0, 20).Select(i => i * 33L));
        all.Video.Last().Data.Should().Equal(TestMedia.Video(19, false, 5000).Data.ToArray());
        late.Video.First().IsKeyFrame.Should().BeTrue();
        late.Video.Select(block => block.Milliseconds).Should().Equal(Enumerable.Range(0, 8).Select(i => i * 33L));
        StreamViewer viewer = stream.GetViewers()[0];
        viewer.Transport.Should().Be(ViewerTransport.Http);
        viewer.Path.Should().Be("/webcam");
        viewer.RemoteEndPoint.Address.Should().Be(IPAddress.Loopback);
    }

    [Theory]
    [InlineData("GET /nothing HTTP/1.1\r\n\r\n", 404)]
    [InlineData("GET /WEBCAM HTTP/1.1\r\n\r\n", 404)]
    [InlineData("GET /%zz HTTP/1.1\r\n\r\n", 404)]
    [InlineData("POST /webcam HTTP/1.1\r\nContent-Length: 5\r\n\r\nhello", 405)]
    [InlineData("GET /webcam RTSP/1.0\r\n\r\n", 505)]
    [InlineData("GET /webcam\r\n\r\n", 400)]
    [InlineData("\u0016\u0003\u0001\n\n", 400)]
    [InlineData("HEAD /webcam HTTP/1.1\r\n\r\n", 200)]
    public async Task other_requests_get_a_short_answer(string request, int statusCode)
    {
        //Arrange
        Start();
        using RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);

        //Act
        await client.SendAsync(request);
        string answer = Encoding.ASCII.GetString(await client.ReadToEndAsync());

        //Assert
        answer.Should().StartWith($"HTTP/1.1 {statusCode} ");
        answer.Length.Should().BeLessThan(400);
        stream.HasViewers.Should().BeFalse();
    }

    [Fact]
    public async Task a_request_that_is_too_large_is_refused()
    {
        //Arrange
        Start();
        using RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);

        //Act
        await client.SendAsync("GET /webcam HTTP/1.1\r\nX: " + new string('a', 16 * 1024));
        string head = await client.ReadHeadAsync();

        //Assert
        head.Should().StartWith("HTTP/1.1 431 ");
    }

    [Fact]
    public async Task a_client_that_never_finishes_its_request_is_cut_off()
    {
        //Arrange
        options.RequestTimeout = TestMedia.Ms(200);
        Start();
        using RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);

        //Act
        await client.SendAsync("GET /webcam HTTP/1.1\r\n");
        byte[] answer = await client.ReadToEndAsync();

        //Assert
        answer.Should().BeEmpty();
    }

    [Fact]
    public async Task the_password_is_required_when_there_is_one()
    {
        //Arrange
        (options.UserName, options.Password) = ("me", "secret");
        Start();
        using RawClient without = await RawClient.ConnectAsync(server.LocalEndPoint);
        using RawClient wrong = await RawClient.ConnectAsync(server.LocalEndPoint);
        using RawClient right = await RawClient.ConnectAsync(server.LocalEndPoint);

        //Act
        await without.SendAsync("GET /nothing HTTP/1.1\r\n\r\n");
        await wrong.SendAsync($"GET /webcam HTTP/1.1\r\nAuthorization: {Basic("me:secreT")}\r\n\r\n");
        await right.SendAsync($"GET /webcam HTTP/1.1\r\nAuthorization: {Basic("me:secret")}\r\n\r\n");

        //Assert - a stranger is not even told which paths exist
        (await without.ReadHeadAsync()).Should().StartWith("HTTP/1.1 401 ")
            .And.Contain("WWW-Authenticate: Basic realm=\"Live video\", charset=\"UTF-8\"\r\n");
        (await wrong.ReadHeadAsync()).Should().StartWith("HTTP/1.1 401 ");
        (await right.ReadHeadAsync()).Should().StartWith("HTTP/1.1 200 ");
    }

    [Fact]
    public async Task AllowConnection_decides_and_an_exception_means_no()
    {
        //Arrange
        List<StreamAccessRequest> requests = new List<StreamAccessRequest>();
        options.AllowConnection = request =>
        {
            lock (requests) requests.Add(request);
            if (request.Query == "throw") throw new InvalidOperationException();
            return request.Query == "key=1";
        };
        Start();

        //Act
        List<string> heads = new List<string>();
        foreach (string query in new[] { "", "?throw", "?key=1" })
        {
            using RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);
            await client.SendAsync($"GET /webcam{query} HTTP/1.1\r\nUser-Agent: test\r\n\r\n");
            heads.Add((await client.ReadHeadAsync()).Substring(9, 3));
        }

        //Assert
        heads.Should().Equal("403", "403", "200");
        requests.Should().OnlyContain(request => request.Path == "/webcam" && request.UserAgent == "test"
            && request.RemoteEndPoint.Address.Equals(IPAddress.Loopback));
    }

    [Fact]
    public async Task a_full_server_turns_viewers_away_until_one_leaves()
    {
        //Arrange
        options.MaxViewers = 1;
        Start();
        RawClient first = await WatchAsync();
        await first.ReadHeadAsync();
        using RawClient second = await WatchAsync();

        //Act
        string full = await second.ReadHeadAsync();
        first.Dispose();
        await Wait.Until(() => stream.ViewerCount == 0, "the first viewer's end");
        string free = string.Empty;
        for (int attempt = 0; attempt < 100 && !free.StartsWith("HTTP/1.1 200"); attempt++)
        {
            using RawClient third = await WatchAsync();
            free = await third.ReadHeadAsync();
        }

        //Assert
        full.Should().StartWith("HTTP/1.1 503 ");
        free.Should().StartWith("HTTP/1.1 200 ");
    }

    [Fact]
    public async Task connections_without_a_request_are_limited()
    {
        //Arrange
        Start();
        List<RawClient> idle = new List<RawClient>();
        for (int i = 0; i < ServerLimits.MaxPendingPerAddress; i++) idle.Add(await RawClient.ConnectAsync(server.LocalEndPoint));

        //Act
        using RawClient tooMany = await RawClient.ConnectAsync(server.LocalEndPoint);
        byte[] answer = await tooMany.ReadToEndAsync();
        idle.ForEach(client => client.Dispose());

        //Assert
        answer.Should().BeEmpty();
    }

    [Fact]
    public async Task Complete_delivers_what_is_queued_and_closes()
    {
        //Arrange
        Start();
        using RawClient client = await WatchAsync();
        await client.ReadHeadAsync();
        await Wait.Until(() => stream.HasViewers, "the viewer");

        //Act
        for (int i = 0; i < 50; i++) stream.WriteVideo(TestMedia.Video(i, i == 0, 20_000), TestMedia.Ms(i * 33));
        stream.Complete();
        WebMDocument document = WebMDocument.Read(await client.ReadToEndAsync());
        using RawClient after = await WatchAsync();
        string late = await after.ReadHeadAsync();

        //Assert
        document.Video.Should().HaveCount(50);
        late.Should().StartWith("HTTP/1.1 404 ");
    }

    [Fact]
    public async Task RemoveStream_ends_only_its_own_viewers()
    {
        //Arrange
        using LiveStream other = TestMedia.Stream(sound: false);
        Start();
        server.AddStream("other", other);
        using RawClient client = await WatchAsync();
        using RawClient otherClient = await WatchAsync("/other");
        await Wait.Until(() => stream.HasViewers && other.HasViewers, "both viewers");

        //Act
        bool removed = server.RemoveStream("webcam/");
        bool again = server.RemoveStream("/webcam");
        await client.ReadToEndAsync();
        await Wait.Until(() => !stream.HasViewers, "the viewer's end");

        //Assert
        removed.Should().BeTrue();
        again.Should().BeFalse();
        other.ViewerCount.Should().Be(1);
        stream.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task StopAsync_ends_idle_and_stalled_viewers_and_the_server_can_start_again()
    {
        //Arrange
        Start();
        IPEndPoint endPoint = server.LocalEndPoint;
        using RawClient idle = await WatchAsync();
        using RawClient stalled = await WatchAsync();
        using RawClient silent = await RawClient.ConnectAsync(endPoint);
        await Wait.Until(() => stream.ViewerCount == 2, "the viewers");
        for (int i = 0; i < 40; i++) stream.WriteVideo(TestMedia.Video(i, i == 0, 500_000), TestMedia.Ms(i * 33));

        //Act
        await Wait.For(Task.WhenAll(server.StopAsync(), server.StopAsync()));
        bool running = server.IsRunning;
        IPEndPoint stopped = server.LocalEndPoint;
        server.Start();
        using RawClient again = await WatchAsync();
        string head = await again.ReadHeadAsync();

        //Assert
        running.Should().BeFalse();
        stopped.Should().BeNull();
        endPoint.Port.Should().BeGreaterThan(0);
        head.Should().StartWith("HTTP/1.1 200 ");
        await Wait.Until(() => stream.ViewerCount == 1, "only the new viewer");
    }

    [Fact]
    public async Task Dispose_inside_an_event_handler_does_not_hang()
    {
        //Arrange
        Start();
        stream.ViewerConnected += (_, _) => server.Dispose();

        //Act
        using RawClient client = await WatchAsync();
        await client.ReadToEndAsync();
        await Wait.For(server.StopAsync());
        Action start = () => server.Start();

        //Assert
        start.Should().Throw<ObjectDisposedException>();
        stream.HasViewers.Should().BeFalse();
    }

    [Fact]
    public async Task IPv6Any_serves_both_kinds_of_address()
    {
        //Arrange
        Assert.SkipUnless(Socket.OSSupportsIPv6, "This computer has no IPv6.");
        options.ListenAddress = IPAddress.IPv6Any;
        Start();
        int port = server.LocalEndPoint.Port;

        //Act
        List<string> addresses = new List<string>();
        foreach (IPAddress address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            using RawClient client = await RawClient.ConnectAsync(new IPEndPoint(address, port));
            await client.SendAsync("GET /webcam HTTP/1.1\r\n\r\n");
            await client.ReadHeadAsync();
            await Wait.Until(() => stream.ViewerCount == 1, "the viewer");
            addresses.Add(stream.GetViewers()[0].RemoteEndPoint.Address.ToString());
            client.Dispose();
            await Wait.Until(() => stream.ViewerCount == 0, "the viewer's end");
        }

        //Assert
        addresses.Should().Equal("127.0.0.1", "::1");
    }

    [Fact]
    public void AddStream_and_Start_refuse_misuse()
    {
        //Arrange
        Start();
        Action samePath = () => server.AddStream("webcam", stream);
        Action query = () => server.AddStream("/a?b", stream);
        Action empty = () => server.AddStream(" ", stream);
        Action noStream = () => server.AddStream("/b", null);
        Action startAgain = () => server.Start();
        using HttpLiveServer second = new HttpLiveServer(new LiveServerOptions { Port = server.LocalEndPoint.Port });
        Action portTaken = () => second.Start();

        //Assert
        samePath.Should().Throw<ArgumentException>();
        query.Should().Throw<ArgumentException>();
        empty.Should().Throw<ArgumentException>();
        noStream.Should().Throw<ArgumentNullException>();
        startAgain.Should().Throw<InvalidOperationException>();
        portTaken.Should().Throw<SocketException>();
        second.IsRunning.Should().BeFalse();
    }

    private static string Basic(string pair) => "Basic " + Convert.ToBase64String(Encoding.UTF8.GetBytes(pair));

    private void Start()
    {
        server = new HttpLiveServer(options);
        server.AddStream("/webcam", stream);
        server.Start();
    }

    private async Task<RawClient> WatchAsync(string path = "/webcam")
    {
        RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);
        await client.SendAsync($"GET {path} HTTP/1.1\r\nHost: localhost\r\nRange: bytes=0-\r\n\r\n");
        return client;
    }
}
