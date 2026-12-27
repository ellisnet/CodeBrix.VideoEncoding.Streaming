using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Tests.Client;
using CodeBrix.VideoProcessing.Core.Encoding;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public sealed class RtspPublisherTests : IAsyncDisposable
{
    private readonly RtspPublisherOptions options = new RtspPublisherOptions
    {
        ReconnectDelay = TimeSpan.FromMilliseconds(20),
        MaxReconnectDelay = TimeSpan.FromMilliseconds(100)
    };

    private readonly List<RtspPublisherState> states = new List<RtspPublisherState>();
    private readonly TestRelay relay = new TestRelay();
    private readonly LiveStream stream = TestMedia.Stream();
    private RtspPublisher publisher;
    private int written;

    public async ValueTask DisposeAsync()
    {
        if (publisher != null) await Wait.For(publisher.DisposeAsync().AsTask());
        stream.Dispose();
        await relay.DisposeAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task the_server_gets_the_whole_stream_from_a_key_frame(bool udp)
    {
        //Arrange
        options.UseUdp = udp;
        await StartAndConnectAsync();
        StreamViewer viewer = stream.GetViewers()[0];
        bool asked = stream.TakeKeyFrameRequest();

        //Act
        Write(50, keyFrameAt: 3);
        await Wait.Until(() => relay.VideoCount == 22 && relay.AudioCount == 44, "the stream");
        stream.Complete();
        await Wait.Until(() => publisher.State == RtspPublisherState.Stopped, "the end");

        //Assert
        asked.Should().BeTrue();
        relay.Failure.Should().BeNull();
        relay.Description.Should().Contain("a=rtpmap:96 VP8/90000\r\n").And.Contain("a=rtpmap:97 opus/48000/2\r\n");
        relay.Requests.Select(request => request.Method).Where(method => method != "OPTIONS")
            .Should().Equal("ANNOUNCE", "SETUP", "SETUP", "RECORD", "TEARDOWN");
        relay.Requests.Last()["Session"].Should().Be("abc123");
        if (!udp) relay.Video.StartedWithReport.Should().BeTrue("over UDP the two come through different sockets, in any order");
        relay.Video.Units[0].Data.Should().Equal(TestMedia.Video(3, true, 5000).Data.ToArray());
        relay.Audio.Units.Last().Data.Should().Equal(TestMedia.Audio(49));
        relay.Video.Reports.Should().HaveCountGreaterThan(1);
        viewer.Transport.Should().Be(ViewerTransport.RtspPublish);
        viewer.Path.Should().Be("/webcam");
        viewer.RemoteEndPoint.Port.Should().Be(relay.Port);
        viewer.BytesSent.Should().BeGreaterThan(22 * 5000);
        stream.HasViewers.Should().BeFalse();
        states.Should().Equal(RtspPublisherState.Connecting, RtspPublisherState.Publishing, RtspPublisherState.Stopped);
        publisher.LastError.Should().BeNull();
    }

    [Fact]
    public async Task each_track_has_udp_ports_of_its_own_and_lost_video_leads_to_a_key_frame_request()
    {
        //Arrange
        options.UseUdp = true;
        await StartAndConnectAsync();
        Write(2, keyFrameAt: 0);
        await Wait.Until(() => relay.VideoCount == 1, "the first picture");
        bool before = stream.TakeKeyFrameRequest();

        //Act
        await relay.ReportLossAsync(2);

        //Assert
        before.Should().BeFalse();
        relay.ClientPorts.Should().HaveCount(2).And.OnlyHaveUniqueItems();
        await Wait.Until(stream.TakeKeyFrameRequest, "the key frame request");
    }

    [Fact]
    public async Task a_lost_connection_is_made_again()
    {
        //Arrange
        await StartAndConnectAsync();
        Write(10, keyFrameAt: 0);
        await Wait.Until(() => relay.VideoCount == 5, "the stream");

        //Act
        relay.Drop();
        await Wait.Until(() => relay.ConnectionCount == 2 && relay.IsRecording && stream.HasViewers, "the second connection");
        Write(10, keyFrameAt: 1);
        await Wait.Until(() => relay.VideoCount == 4, "the stream after the loss");

        //Assert
        states.Should().Contain(RtspPublisherState.Waiting);
        relay.Video.Units[0].Data.Should().Equal(TestMedia.Video(1, true, 5000).Data.ToArray());
        publisher.State.Should().Be(RtspPublisherState.Publishing);
        publisher.LastError.Should().BeNull();
    }

    [Fact]
    public async Task a_server_that_is_not_there_yet_is_waited_for()
    {
        //Arrange - a port that was free a moment ago
        TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();

        //Act
        Start($"rtsp://127.0.0.1:{port}/webcam");
        await Wait.Until(() => publisher.LastError != null, "the failure");
        RtspConnectionException error = publisher.LastError;
        await Wait.For(publisher.StopAsync());

        //Assert
        error.Message.Should().StartWith($"The server 127.0.0.1:{port} cannot be reached");
        error.InnerException.Should().BeOfType<SocketException>();
        publisher.State.Should().Be(RtspPublisherState.Stopped);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task the_login_is_answered_and_a_refusal_is_final(bool isRight)
    {
        //Arrange
        relay.Answer = request => request["Authorization"] == $"Basic {Convert.ToBase64String("me:se/cret"u8)}"
            ? null
            : "401 Unauthorized\r\nCSEQ\r\nWWW-Authenticate: Basic realm=\"relay\"";

        //Act
        Start(relay.Url().Replace("://", isRight ? "://me:se%2Fcret@" : "://me:guess@", StringComparison.Ordinal));
        await Wait.Until(() => publisher.State is RtspPublisherState.Publishing or RtspPublisherState.Failed, "the outcome");

        //Assert
        publisher.State.Should().Be(isRight ? RtspPublisherState.Publishing : RtspPublisherState.Failed);
        publisher.Address.Should().Be(relay.Url());
        if (isRight) return;
        publisher.LastError.StatusCode.Should().Be(401);
        relay.ConnectionCount.Should().Be(1);
        await Wait.For(publisher.StopAsync());
        publisher.State.Should().Be(RtspPublisherState.Failed);
    }

    [Theory]
    [InlineData("404 Not Found", 404, "404 Not Found (ANNOUNCE)")]
    [InlineData("461 Unsupported Transport", 461, "Try UseUdp")]
    [InlineData("403 Forbidden", 403, "does not allow publishing")]
    public async Task a_refusal_is_explained(string answer, int statusCode, string explanation)
    {
        //Arrange
        options.AutoReconnect = false;
        relay.Answer = _ => $"{answer}\r\nCSEQ";

        //Act
        Start();
        await Wait.Until(() => publisher.State == RtspPublisherState.Failed, "the refusal");

        //Assert
        publisher.LastError.StatusCode.Should().Be(statusCode);
        publisher.LastError.Message.Should().Contain(explanation);
        stream.HasViewers.Should().BeFalse();
    }

    [Fact]
    public async Task a_silent_server_runs_into_the_time_limit()
    {
        //Arrange
        options.AutoReconnect = false;
        options.ConnectTimeout = TimeSpan.FromMilliseconds(100);
        relay.Answer = _ => string.Empty;

        //Act
        Start();
        await Wait.Until(() => publisher.State == RtspPublisherState.Failed, "the time limit");

        //Assert
        publisher.LastError.Message.Should().EndWith("was not ready within 0.1 seconds.");
    }

    [Fact]
    public async Task the_session_is_kept_alive_and_its_end_noticed()
    {
        //Arrange
        options.MaxKeepAliveInterval = TimeSpan.FromMilliseconds(20);
        await StartAndConnectAsync();
        await Wait.Until(() => relay.Requests.Count(request => request.Method == "OPTIONS") >= 3, "the signs of life");

        //Act
        relay.Answer = request => request.Method == "OPTIONS" ? "454 Session Not Found\r\nCSEQ" : null;
        await Wait.Until(() => relay.ConnectionCount >= 2, "a new connection");

        //Assert
        relay.Requests.Where(request => request.Method == "OPTIONS").Should().OnlyContain(request => request["Session"] == "abc123");
    }

    [Fact]
    public async Task rtsps_encrypts_and_checks_the_certificate()
    {
        //Arrange
        using RSA key = RSA.Create(2048);
        CertificateRequest certificateRequest = new CertificateRequest("CN=relay", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using X509Certificate2 certificate = certificateRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(1));
        using X509Certificate2 usable = X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
        relay.Certificate = usable;
        options.AutoReconnect = false;

        //Act
        Start();
        await Wait.Until(() => publisher.State == RtspPublisherState.Failed, "the refusal");
        RtspConnectionException refusal = publisher.LastError;
        await Wait.For(publisher.DisposeAsync().AsTask());
        options.ServerCertificateCheck = (_, given, _, _) => given.GetCertHashString() == usable.GetCertHashString();
        await StartAndConnectAsync();
        Write(10, keyFrameAt: 0);
        await Wait.Until(() => relay.VideoCount == 5, "the stream");

        //Assert
        refusal.Message.Should().StartWith("No encrypted connection with 127.0.0.1");
        publisher.Address.Should().StartWith("rtsps://");
    }

    [Fact]
    public async Task our_own_server_and_a_publisher_can_share_a_stream()
    {
        //Arrange
        await using RtspLiveServer server = new RtspLiveServer(new LiveServerOptions { Port = 0 });
        server.AddStream("/webcam", stream);
        server.Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);
        await client.PlayTcpAsync();
        await StartAndConnectAsync(viewers: 2);

        //Act
        Write(20, keyFrameAt: 0);
        await client.ReceiveTcpAsync(() => client.Video.Units.Count == 10);
        await Wait.Until(() => relay.VideoCount == 10, "the published stream");

        //Assert
        relay.Video.Units.Select(unit => Convert.ToHexString(unit.Data))
            .Should().Equal(client.Video.Units.Select(unit => Convert.ToHexString(unit.Data)));
    }

    [Fact]
    public async Task Start_works_again_after_StopAsync()
    {
        //Arrange
        await StartAndConnectAsync();
        Action twice = () => publisher.Start();

        //Act
        twice.Should().Throw<InvalidOperationException>();
        await Wait.For(publisher.StopAsync());
        RtspPublisherState stopped = publisher.State;
        publisher.Start();
        await Wait.Until(() => publisher.State == RtspPublisherState.Publishing, "the second start");
        await Wait.For(publisher.DisposeAsync().AsTask());

        //Assert
        stopped.Should().Be(RtspPublisherState.Stopped);
        twice.Should().Throw<ObjectDisposedException>();
        relay.Requests.Count(request => request.Method == "TEARDOWN").Should().Be(2);
    }

    [Fact]
    public void a_stream_or_option_that_cannot_work_is_refused_at_once()
    {
        //Arrange
        LiveStreamOptions vp9 = TestMedia.Options();
        vp9.VideoCodecId = VideoCodecIds.Vp9;
        using LiveStream vp9Stream = new LiveStream(vp9);

        //Act
        Action wrongCodec = () => _ = new RtspPublisher(vp9Stream, relay.Url());
        Action udpWithTls = () => _ = new RtspPublisher(stream, "rtsps://relay/webcam", new RtspPublisherOptions { UseUdp = true });
        Action onlyPassword = () => _ = new RtspPublisher(stream, relay.Url(), new RtspPublisherOptions { Password = "x" });
        Action noTime = () => _ = new RtspPublisher(stream, relay.Url(), new RtspPublisherOptions { ConnectTimeout = TimeSpan.Zero });

        //Assert
        wrongCodec.Should().Throw<NotSupportedException>();
        udpWithTls.Should().Throw<ArgumentException>();
        onlyPassword.Should().Throw<ArgumentException>();
        noTime.Should().Throw<ArgumentOutOfRangeException>();
    }

    private void Start(string address = null)
    {
        publisher = new RtspPublisher(stream, address ?? relay.Url(), options);
        publisher.StateChanged += (_, _) => states.Add(publisher.State);
        publisher.Start();
    }

    private async Task StartAndConnectAsync(int viewers = 1)
    {
        Start();
        await Wait.Until(() => stream.ViewerCount == viewers && publisher.State == RtspPublisherState.Publishing, "the connection");
    }

    /// <summary>Writes sound every 20 ms and a picture every 40 ms.</summary>
    private void Write(int soundPackets, int keyFrameAt)
    {
        for (int i = 0; i < soundPackets; i++)
        {
            TimeSpan time = TestMedia.Ms((written + i) * 20);
            if (i % 2 == 0) stream.WriteVideo(TestMedia.Video(i / 2, i / 2 == keyFrameAt, 5000), time);
            stream.WriteAudio(TestMedia.Audio(i), time);
        }

        written += soundPackets;
    }
}
