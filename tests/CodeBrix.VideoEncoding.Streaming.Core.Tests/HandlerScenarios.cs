using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading.Tasks;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

/// <summary>Both servers with a handler, and streams that come in and go out again.</summary>
public sealed class HandlerScenarios : IAsyncDisposable
{
    private readonly LiveServerOptions options = new LiveServerOptions { Port = 0 };
    private readonly RtspPublisherOptions publisherOptions = new RtspPublisherOptions { AutoReconnect = false };
    private readonly TestHandler handler = new TestHandler();
    private readonly LiveStream source = TestMedia.Stream();
    private RtspLiveServer rtsp;
    private HttpLiveServer http;
    private RtspPublisher publisher;
    private volatile LiveStreamRelay relay;

    public async ValueTask DisposeAsync()
    {
        if (publisher != null) await Wait.For(publisher.DisposeAsync().AsTask());
        source.Dispose();
        if (rtsp != null) await Wait.For(rtsp.DisposeAsync().AsTask());
        if (http != null) await Wait.For(http.DisposeAsync().AsTask());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task a_published_stream_reaches_viewers_over_http_and_rtsp(bool udp, bool secure)
    {
        //Arrange
        using X509Certificate2 certificate = TestCertificate.Create();
        if (secure) options.Certificate = ServerCertificate.FromCertificate(certificate);
        if (secure) publisherOptions.ServerCertificateCheck = (_, given, _, _) => given.GetCertHashString() == certificate.GetCertHashString();
        publisherOptions.UseUdp = udp;
        handler.Answer = AcceptAll;
        StartRtsp();
        http = new HttpLiveServer(handler, new LiveServerOptions { Port = 0 });
        http.Start();
        await PublishAsync();

        //Act
        Write(0, 4);
        LiveStream arrived = await Wait.For(relay.WaitUntilReadyAsync(TestContext.Current.CancellationToken));
        using RawClient web = await RawClient.ConnectAsync(http.LocalEndPoint);
        await web.SendAsync("GET /cam HTTP/1.1\r\nHost: x\r\n\r\n");
        string head = await web.ReadHeadAsync();
        await using RtspReceiver player = new RtspReceiver(Address(), new RtspReceiverOptions
        {
            ServerCertificateFingerprint = secure ? TestCertificate.Fingerprint(certificate) : null
        });
        List<LivePacket> played = new List<LivePacket>();
        await Wait.For(player.ConnectAsync(TestContext.Current.CancellationToken));
        Task playing = player.ReceiveAsync(played.Add, TestContext.Current.CancellationToken);
        await Wait.Until(() => arrived.ViewerCount == 2, "both viewers");
        bool isSecureViewer = arrived.GetViewers().Any(viewer => viewer.IsSecure);
        Write(4, 54);
        WebMDocument document = await web.ReadWebMAsync(all => all.Video.Count() == 25 && all.Audio.Count() >= 48);
        await Wait.For(publisher.StopAsync());
        await Wait.For(playing);

        //Assert
        head.Should().StartWith("HTTP/1.1 200 OK\r\n").And.Contain("Content-Type: video/webm\r\n");
        string[] expected = Enumerable.Range(2, 25).Select(i => Convert.ToHexString(TestMedia.Vp8(i, i % 10 == 0 || i == 2, 5000).Data.Span)).ToArray();
        document.Video.Select(block => Convert.ToHexString(block.Data)).Should().Equal(expected);
        played.Where(packet => packet.IsVideo).Select(packet => Convert.ToHexString(packet.Data.Span)).Should().Equal(expected);
        relay.IsCompleted.Should().BeTrue();
        relay.IsUdp.Should().Be(udp);
        relay.IsSecure.Should().Be(secure);
        relay.WasEndedByPublisher.Should().BeTrue();
        relay.PacketsLost.Should().Be(0);
        isSecureViewer.Should().Be(secure);
        arrived.IsCompleted.Should().BeTrue();
        await Wait.Until(() => handler.OpenLeases == 0, "every lease to be given back");
    }

    [Fact]
    public async Task the_publisher_learns_where_to_watch()
    {
        //Arrange
        using X509Certificate2 certificate = TestCertificate.Create();
        options.Certificate = ServerCertificate.FromCertificate(certificate);
        publisherOptions.ServerCertificateCheck = (_, _, _, _) => true;
        publisherOptions.ViewerAccess = ViewerAccess.Login("vïewer", "pässword");
        ViewerAccess wanted = null;
        handler.Answer = request =>
        {
            wanted = ViewerAccess.FromRequest(request);
            return ViewerAccess.AddTo(AcceptAll(request), true, "https://v:{password}@server/cam", "rtsps://v:{password}@server/cam");
        };
        StartRtsp();

        //Act
        await PublishAsync();

        //Assert
        wanted.UserName.Should().Be("vïewer");
        wanted.Password.Should().Be("pässword");
        publisher.ViewerAddresses.Should().Equal("https://v:{password}@server/cam", "rtsps://v:{password}@server/cam");
        handler.Requests.First().Host.Should().Be("127.0.0.1");
    }

    [Fact]
    public async Task a_server_that_ignores_the_wish_about_viewers_is_a_refusal()
    {
        //Arrange
        publisherOptions.ViewerAccess = ViewerAccess.Anonymous;
        handler.Answer = AcceptAll;
        StartRtsp();

        //Act
        StartPublisher();
        await Wait.Until(() => publisher.State == RtspPublisherState.Failed, "the refusal");

        //Assert
        publisher.LastError.StatusCode.Should().Be(403);
        source.HasViewers.Should().BeFalse();
    }

    [Fact]
    public void a_viewer_password_needs_encryption_or_consent()
    {
        //Arrange
        publisherOptions.ViewerAccess = ViewerAccess.Login("a", "b");
        Action create = () => _ = new RtspPublisher(source, "rtsp://server/cam", publisherOptions);

        //Assert
        create.Should().Throw<ArgumentException>();
        publisherOptions.AllowUnencryptedViewerPassword = true;
        create.Should().NotThrow();
    }

    [Theory]
    [InlineData(RtspLoginMethods.Basic)]
    [InlineData(RtspLoginMethods.Digest)]
    [InlineData(RtspLoginMethods.Basic | RtspLoginMethods.Digest)]
    public async Task the_handler_checks_the_login(RtspLoginMethods methods)
    {
        //Arrange
        options.RtspLogin = methods;
        publisherOptions.UserName = "me";
        publisherOptions.Password = "secret";
        handler.Answer = request =>
        {
            bool isRight = request.IsDigest ? request.CheckDigest("me", "secret") : request.UserName == "me" && request.Password == "secret";
            return isRight ? AcceptAll(request) : LiveServerReply.AskLogin();
        };
        StartRtsp();

        //Act
        await PublishAsync();

        //Assert
        handler.Requests.Should().HaveCount(2);
        handler.Requests.Last().IsDigest.Should().Be(methods != RtspLoginMethods.Basic);
        handler.Requests.Last().CheckDigest("me", "guess").Should().BeFalse();
    }

    [Fact]
    public async Task a_token_can_be_in_the_address()
    {
        //Arrange
        handler.Answer = request => request.GetQueryValue("token") == "a.b/c" ? AcceptAll(request) : LiveServerReply.AskLogin();
        StartRtsp();
        await PublishAsync("/cam?token=a.b%2Fc");
        Write(0, 4);
        await Wait.For(relay.WaitUntilReadyAsync(TestContext.Current.CancellationToken));

        //Act
        await using RtspReceiver player = new RtspReceiver(Address("/cam?token=a.b%2Fc"));
        LiveMediaDescription description = await Wait.For(player.ConnectAsync(TestContext.Current.CancellationToken));
        using RtspTestClient direct = await RtspTestClient.ConnectAsync(rtsp.LocalEndPoint, "/cam?token=a.b%2Fc");
        string setup = await direct.AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n");

        //Assert
        setup.Should().StartWith("RTSP/1.0 200", "a player may leave DESCRIBE out");
        description.HasAudio.Should().BeTrue();
        // The server answers first, and begins to send after that.
        await Wait.Until(() => relay.Stream.ViewerCount == 1, "the one player that has asked for the media");
    }

    [Fact]
    public async Task a_publisher_that_falls_silent_is_disconnected()
    {
        //Arrange
        options.PublisherTimeout = TimeSpan.FromMilliseconds(200);
        handler.Answer = AcceptAll;
        StartRtsp();
        await PublishAsync();

        //Act
        await Wait.Until(() => relay.IsCompleted, "the time limit");

        //Assert
        await Wait.Until(() => publisher.State == RtspPublisherState.Failed && handler.OpenLeases == 0, "the end of the connection");
    }

    [Fact]
    public async Task the_application_can_disconnect_a_publisher()
    {
        //Arrange
        handler.Answer = AcceptAll;
        StartRtsp();
        await PublishAsync();

        //Act
        relay.Disconnect();

        //Assert
        await Wait.Until(() => publisher.State == RtspPublisherState.Failed && handler.OpenLeases == 0, "the end of the connection");
    }

    [Fact]
    public async Task a_new_picture_size_ends_the_connection()
    {
        //Arrange
        handler.Answer = AcceptAll;
        StartRtsp();
        await PublishAsync();
        Write(0, 4);
        await Wait.For(relay.WaitUntilReadyAsync(TestContext.Current.CancellationToken));

        //Act
        source.WriteVideo(TestMedia.Vp8(3, true, 300, 640, 360), TestMedia.Ms(200));

        //Assert
        await Wait.Until(() => relay.IsCompleted, "the end");
    }

    [Theory]
    [InlineData("/missing", 404)]
    [InlineData("/broken", 500)]
    [InlineData("/vp9", 415)]
    public async Task rtsp_refusals_have_a_status(string path, int statusCode)
    {
        //Arrange
        LiveStreamOptions vp9 = TestMedia.Options(sound: false);
        vp9.VideoCodecId = CodeBrix.VideoProcessing.Core.Encoding.VideoCodecIds.Vp9;
        using LiveStream unsupported = new LiveStream(vp9);
        handler.Answer = request => request.Path switch
        {
            "/broken" => throw new InvalidOperationException(),
            "/vp9" => LiveServerReply.Watch(unsupported, handler.Lease()),
            _ => null
        };
        StartRtsp();
        await using RtspReceiver player = new RtspReceiver(Address(path));

        //Act
        Func<Task> connect = () => Wait.For(player.ConnectAsync(TestContext.Current.CancellationToken));

        //Assert
        (await connect.Should().ThrowAsync<RtspConnectionException>()).Which.StatusCode.Should().Be(statusCode);
        await Wait.Until(() => handler.OpenLeases == 0, "every lease to be given back");
    }

    [Fact]
    public async Task http_passes_everything_to_the_handler()
    {
        //Arrange
        handler.Answer = request => LiveServerReply.Content(202, "application/json", Encoding.UTF8.GetBytes($"{request.Method} {request.Path} {request.Query} {Encoding.UTF8.GetString(request.Body.Span)}"));
        http = new HttpLiveServer(handler, new LiveServerOptions { Port = 0 });
        http.Start();
        using RawClient client = await RawClient.ConnectAsync(http.LocalEndPoint);

        //Act
        await client.SendAsync("PATCH /v3/config/a%20b?x=1 HTTP/1.1\r\nHost: server:8080\r\nAuthorization: Bearer abc\r\nContent-Length: 4\r\n\r\nbody");
        string answer = Encoding.UTF8.GetString(await client.ReadToEndAsync());

        //Assert
        answer.Should().StartWith("HTTP/1.1 202 Accepted\r\n").And.Contain("Content-Type: application/json\r\n").And.EndWith("\r\n\r\nPATCH /v3/config/a b x=1 body");
        handler.Requests.Single().BearerToken.Should().Be("abc");
        handler.Requests.Single().Host.Should().Be("server");
    }

    [Theory]
    [InlineData("POST /a HTTP/1.1\r\nTransfer-Encoding: chunked\r\n\r\n", 411)]
    [InlineData("POST /a HTTP/1.1\r\nContent-Length: 2000000\r\n\r\n", 413)]
    [InlineData("GET /a HTTP/1.1\r\n\r\n", 404)]
    public async Task http_refusals_have_a_status(string request, int statusCode)
    {
        //Arrange
        http = new HttpLiveServer(handler, new LiveServerOptions { Port = 0 });
        http.Start();
        using RawClient client = await RawClient.ConnectAsync(http.LocalEndPoint);

        //Act
        await client.SendAsync(request);
        string answer = Encoding.UTF8.GetString(await client.ReadToEndAsync());

        //Assert
        answer.Should().StartWith($"HTTP/1.1 {statusCode} ");
    }

    [Fact]
    public async Task https_serves_the_stream()
    {
        //Arrange
        using X509Certificate2 certificate = TestCertificate.Create();
        http = new HttpLiveServer(new LiveServerOptions { Port = 0, Certificate = ServerCertificate.FromCertificate(certificate) });
        http.AddStream("/cam", source);
        http.Start();
        using TcpClient client = new TcpClient();
        await client.ConnectAsync(http.LocalEndPoint, TestContext.Current.CancellationToken);
        await using SslStream secure = new SslStream(client.GetStream(), false, (_, given, _, _) => given.GetCertHashString() == certificate.GetCertHashString());
        await Wait.For(secure.AuthenticateAsClientAsync("localhost"));

        //Act
        await secure.WriteAsync(Encoding.ASCII.GetBytes("GET /cam HTTP/1.1\r\nHost: x\r\n\r\n"), TestContext.Current.CancellationToken);
        await Wait.Until(() => source.HasViewers, "the viewer");
        Write(0, 10);
        source.Complete();
        using MemoryStream all = new MemoryStream();
        await Wait.For(secure.CopyToAsync(all, TestContext.Current.CancellationToken));

        //Assert
        byte[] bytes = all.ToArray();
        int body = bytes.AsSpan().IndexOf("\r\n\r\n"u8) + 4;
        Encoding.ASCII.GetString(bytes, 0, body).Should().StartWith("HTTP/1.1 200 OK\r\n");
        WebMDocument.Read(bytes[body..]).Video.Count().Should().Be(5);
    }

    [Fact]
    public void a_handler_excludes_fixed_streams_and_logins()
    {
        //Act
        Action login = () => _ = new HttpLiveServer(handler, new LiveServerOptions { UserName = "a", Password = "b" });
        Action add = () => new RtspLiveServer(handler).AddStream("/cam", source);

        //Assert
        login.Should().Throw<ArgumentException>();
        add.Should().Throw<InvalidOperationException>();
    }

    private LiveServerReply AcceptAll(LiveServerRequest request)
    {
        if (request.Action != LiveServerAction.Publish)
            return relay?.Stream == null ? LiveServerReply.Refuse(404) : LiveServerReply.Watch(relay.Stream, handler.Lease());
        relay = new LiveStreamRelay(request.Description);
        return LiveServerReply.Publish(relay, handler.Lease());
    }

    private void StartRtsp()
    {
        rtsp = new RtspLiveServer(handler, options);
        rtsp.Start();
    }

    private string Address(string path = "/cam") => $"{(options.Certificate == null ? "rtsp" : "rtsps")}://127.0.0.1:{rtsp.LocalEndPoint.Port}{path}";

    private void StartPublisher(string path = "/cam")
    {
        publisher = new RtspPublisher(source, Address(path), publisherOptions);
        publisher.Start();
    }

    private async Task PublishAsync(string path = "/cam")
    {
        StartPublisher(path);
        await Wait.Until(() => publisher.State is RtspPublisherState.Publishing or RtspPublisherState.Failed, "the connection");
        publisher.LastError.Should().BeNull();
        await Wait.Until(() => source.HasViewers, "the publisher");
    }

    private void Write(int first, int end)
    {
        for (int i = first; i < end; i++)
        {
            int picture = i / 2;
            if (i % 2 == 0) source.WriteVideo(TestMedia.Vp8(picture, picture % 10 == 0 || picture == 2, 5000), TestMedia.Ms(i * 20));
            source.WriteAudio(TestMedia.Audio(i), TestMedia.Ms(i * 20));
        }
    }
}
