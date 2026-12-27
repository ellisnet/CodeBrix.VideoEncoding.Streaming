using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using CodeBrix.VideoProcessing.Core.Encoding;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public sealed class RtspLiveServerTests : IAsyncDisposable
{
    private readonly LiveServerOptions options = new LiveServerOptions { Port = 0 };
    private readonly LiveStream stream = TestMedia.Stream();
    private RtspLiveServer server;
    private TimeSpan written;

    public async ValueTask DisposeAsync()
    {
        stream.Dispose();
        if (server != null) await Wait.For(server.DisposeAsync().AsTask());
    }

    [Fact]
    public async Task DESCRIBE_gives_the_description_and_its_base_address()
    {
        //Arrange
        Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);

        //Act
        string methods = await client.AskAsync("OPTIONS");
        string answer = await client.AskAsync("DESCRIBE", headers: "Accept: application/sdp\r\n");

        //Assert
        methods.Should().StartWith("RTSP/1.0 200 OK\r\nCSeq: 1\r\n").And.Contain("Public: OPTIONS, DESCRIBE, SETUP, PLAY, TEARDOWN");
        answer.Should().Contain("CSeq: 2\r\n").And.Contain($"Content-Base: {client.Url}/\r\n")
            .And.Contain("Content-Type: application/sdp\r\n").And.Contain("a=rtpmap:97 opus/48000/2\r\n");
    }

    [Fact]
    public async Task a_tcp_viewer_gets_reports_first_then_sound_and_video_from_a_key_frame()
    {
        //Arrange
        Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);

        //Act
        string play = await client.PlayTcpAsync();
        await Wait.Until(() => stream.HasViewers, "the viewer");
        StreamViewer viewer = stream.GetViewers()[0];
        bool asked = stream.TakeKeyFrameRequest();
        WriteSeconds(2, keyFrameAt: 5);
        await client.ReceiveTcpAsync(() => client.Video.Units.Count == 45 && client.Audio.Units.Count == 90);

        //Assert
        play.Should().StartWith("RTSP/1.0 200 OK\r\n").And.Contain("Range: npt=now-\r\n").And.Contain("/trackID=1;seq=");
        asked.Should().BeTrue();
        viewer.Transport.Should().Be(ViewerTransport.RtspTcp);
        client.Video.StartedWithReport.Should().BeTrue();
        client.Audio.StartedWithReport.Should().BeTrue();
        client.Video.Units[0].Data.Should().Equal(TestMedia.Video(5, true, 5000).Data.ToArray());
        client.Audio.Units[0].Data.Should().Equal(TestMedia.Audio(10));
        double difference = (client.Video.Reports[0].Time - client.Audio.Reports[0].Time).TotalMilliseconds;
        difference.Should().BeApproximately(6.5, 0.01);
        Steps(client.Video).Should().OnlyContain(step => step == 3600);
        Steps(client.Audio).Should().OnlyContain(step => step == 960);
    }

    [Fact]
    public async Task a_udp_viewer_gets_everything_from_one_pair_of_ports()
    {
        //Arrange
        Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);

        //Act
        string setup = await client.PlayUdpAsync(IPAddress.Loopback);
        await Wait.Until(() => stream.HasViewers, "the viewer");
        ViewerTransport transport = stream.GetViewers()[0].Transport;
        WriteSeconds(1, keyFrameAt: 0);
        await client.ReceiveUdpAsync(() => client.Video.Units.Count == 25 && client.Audio.Units.Count == 50
            && client.Video.Reports.Count > 0 && client.Audio.Reports.Count > 0);
        stream.Complete();
        await client.ReceiveUdpAsync(() => client.Video.HasGoodbye && client.Audio.HasGoodbye);

        //Assert
        Match ports = Regex.Match(setup, "Transport: RTP/AVP;unicast;client_port=[0-9]+-[0-9]+;server_port=([0-9]+)-([0-9]+);ssrc=[0-9A-F]{8}");
        ports.Success.Should().BeTrue();
        (int.Parse(ports.Groups[1].Value, CultureInfo.InvariantCulture) % 2).Should().Be(0);
        transport.Should().Be(ViewerTransport.RtspUdp);
        client.Video.LargestPacket.Should().BeLessThanOrEqualTo(1200);
        client.Video.Units.Last().Data.Should().Equal(TestMedia.Video(24, false, 5000).Data.ToArray());
        client.Video.Reports.Last().Packets.Should().Be((uint)client.Video.PacketCount);
        await Wait.Until(() => !stream.HasViewers, "the viewer's end");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task lost_video_leads_to_a_key_frame_request(bool udp)
    {
        //Arrange
        Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);
        IPEndPoint control = null;
        if (udp)
        {
            string setup = await client.PlayUdpAsync(IPAddress.Loopback);
            control = new IPEndPoint(IPAddress.Loopback, int.Parse(Regex.Match(setup, "server_port=[0-9]+-([0-9]+)").Groups[1].Value, CultureInfo.InvariantCulture));
        }
        else
        {
            await client.PlayTcpAsync();
        }

        await Wait.Until(() => stream.HasViewers, "the viewer");
        WriteSeconds(0.04, keyFrameAt: 0);
        if (udp) await client.ReceiveUdpAsync(() => client.Video.Units.Count == 1);
        else await client.ReceiveTcpAsync(() => client.Video.Units.Count == 1);

        //Act
        await client.ReportAsync(0, control);
        bool before = stream.TakeKeyFrameRequest();
        await client.ReportAsync(2, control);

        //Assert
        before.Should().BeFalse();
        await Wait.Until(stream.TakeKeyFrameRequest, "the key frame request");
    }

    [Fact]
    public async Task a_player_falls_back_to_tcp_where_udp_is_switched_off()
    {
        //Arrange
        options.AllowUdp = false;
        Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);

        //Act
        string udp = await client.AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP;unicast;client_port=50000-50001\r\n");
        string tcp = await client.AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP/TCP;unicast\r\n");
        string mixed = await client.AskAsync("SETUP", "/trackID=1", "Transport: RTP/AVP/TCP;unicast;interleaved=0-1\r\n");

        //Assert - channels that are already taken are replaced
        udp.Should().StartWith("RTSP/1.0 461 ");
        tcp.Should().StartWith("RTSP/1.0 200 ").And.Contain("interleaved=0-1;");
        mixed.Should().StartWith("RTSP/1.0 200 ").And.Contain("interleaved=2-3;");
    }

    [Fact]
    public async Task the_password_is_asked_for_with_digest()
    {
        //Arrange
        (options.UserName, options.Password) = ("me", "secret");
        Start();
        using RtspTestClient right = await RtspTestClient.ConnectAsync(server);
        using RtspTestClient wrong = await RtspTestClient.ConnectAsync(server);
        right.Login = ("me", "secret");
        wrong.Login = ("me", "guess");

        //Act
        string open = await right.AskAsync("OPTIONS");
        string first = await right.AskAsync("DESCRIBE");
        string second = await right.AskAsync("DESCRIBE");
        string play = await right.PlayTcpAsync();
        List<string> refused = new List<string>();
        for (int i = 0; i < 6; i++) refused.Add((await wrong.AskAsync("DESCRIBE")).Substring(9, 3));
        byte[] afterwards = await wrong.Connection.ReadToEndAsync();

        //Assert - guessing ends the connection
        open.Should().StartWith("RTSP/1.0 200 ");
        first.Should().StartWith("RTSP/1.0 401 ").And.Contain("WWW-Authenticate: Digest realm=\"Live video\", nonce=\"");
        second.Should().StartWith("RTSP/1.0 200 ");
        play.Should().StartWith("RTSP/1.0 200 ");
        refused.Should().OnlyContain(status => status == "401");
        afterwards.Should().BeEmpty();
        wrong.Nonce.Should().NotBe(right.Nonce);
    }

    [Fact]
    public async Task requests_that_make_no_sense_get_the_right_refusal()
    {
        //Arrange
        Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);
        using RtspTestClient lost = await RtspTestClient.ConnectAsync(server, "/nothing");
        const string tcp = "Transport: RTP/AVP/TCP;unicast\r\n";

        //Act
        List<string> answers = new List<string>
        {
            await lost.AskAsync("DESCRIBE"),
            await lost.AskAsync("SETUP", "/trackID=0", tcp),
            await client.AskAsync("SETUP", "/trackID=2", tcp),
            await client.AskAsync("SETUP", "/trackID=x", tcp),
            await client.AskAsync("SETUP", string.Empty, tcp),
            await client.AskAsync("SETUP", "/trackID=0"),
            await client.AskAsync("PLAY"),
            await client.AskAsync("PAUSE"),
            await client.AskAsync("GET_PARAMETER"),
            await client.AskAsync("SETUP", "/trackID=0", tcp),
            await client.AskAsync("SET_PARAMETER", body: "volume: 11\r\n"),
            await client.AskAsync("GET_PARAMETER", body: "volume\r\n"),
            await client.AskAsync("PLAY"),
            await client.AskAsync("SETUP", "/trackID=1", tcp),
            await client.AskAsync("PLAY", headers: "Range: npt=0-\r\n")
        };

        //Assert
        answers.Select(answer => answer.Substring(9, 3)).Should().Equal(
            "404", "404", "404", "404", "459", "461", "454", "405", "200", "200", "451", "200", "200", "455", "200");
    }

    [Fact]
    public async Task another_session_number_is_not_accepted()
    {
        //Arrange
        Start();
        using RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);
        string url = $"rtsp://{server.LocalEndPoint}/webcam";

        //Act
        await client.SendAsync($"SETUP {url}/trackID=0 RTSP/1.0\r\nCSeq: 1\r\nTransport: RTP/AVP/TCP\r\n\r\n");
        await client.ReadHeadAsync();
        await client.SendAsync($"PLAY {url} RTSP/1.0\r\nCSeq: 2\r\nSession: 0123456789abcdef01234567\r\n\r\n");
        string answer = await client.ReadHeadAsync();

        //Assert
        answer.Should().StartWith("RTSP/1.0 454 ");
    }

    [Theory]
    [InlineData("nonsense\r\n\r\n", "RTSP/1.0 400 ")]
    [InlineData("OPTIONS * HTTP/1.1\r\nCSeq: 1\r\n\r\n", "RTSP/1.0 505 ")]
    [InlineData("OPTIONS * RTSP/1.0\r\n\r\n", "RTSP/1.0 400 ")]
    [InlineData("OPTIONS * RTSP/1.0\r\nCSeq: 1 x\r\n\r\n", "RTSP/1.0 400 ")]
    [InlineData("OPTIONS * RTSP/1.0\r\nCSeq: 1\r\nContent-Length: 999999\r\n\r\n", "RTSP/1.0 413 ")]
    [InlineData("$\u0001\u00FF\u00FFabc", "")]
    [InlineData("OPTIONS * RTSP/1.0\r\nCSeq: 1\r\nContent-Length: 10\r\n\r\nshort", "")]
    public async Task malformed_input_ends_the_connection_only(string input, string expected)
    {
        //Arrange
        Start();
        using RawClient client = await RawClient.ConnectAsync(server.LocalEndPoint);

        //Act
        await client.SendAsync(input);
        client.Stream.Socket.Shutdown(SocketShutdown.Send);
        string answer = Encoding.ASCII.GetString(await client.ReadToEndAsync());
        using RtspTestClient next = await RtspTestClient.ConnectAsync(server);
        string healthy = await next.AskAsync("DESCRIBE");

        //Assert
        answer.Should().StartWith(expected);
        healthy.Should().StartWith("RTSP/1.0 200 ");
    }

    [Fact]
    public async Task a_udp_viewer_without_a_sign_of_life_is_dropped_and_one_that_reports_is_not()
    {
        //Arrange
        options.SessionTimeout = TestMedia.Ms(600);
        Start();
        using RtspTestClient silent = await RtspTestClient.ConnectAsync(server);
        using RtspTestClient alive = await RtspTestClient.ConnectAsync(server);
        await silent.PlayUdpAsync(IPAddress.Loopback);
        string setup = await alive.PlayUdpAsync(IPAddress.Loopback);
        IPEndPoint control = new IPEndPoint(IPAddress.Loopback, int.Parse(Regex.Match(setup, "server_port=[0-9]+-([0-9]+)").Groups[1].Value, CultureInfo.InvariantCulture));
        await Wait.Until(() => stream.ViewerCount == 2, "both viewers");
        WriteSeconds(0.04, keyFrameAt: 0);
        await alive.ReceiveUdpAsync(() => alive.Video.Units.Count == 1);
        IPEndPoint aliveEndPoint = (IPEndPoint)alive.Connection.Stream.Socket.LocalEndPoint;

        //Act
        long until = Environment.TickCount64 + 1500;
        while (Environment.TickCount64 < until)
        {
            await alive.ReportAsync(0, control);
            await Task.Delay(50, TestContext.Current.CancellationToken);
        }

        //Assert
        stream.GetViewers().Select(viewer => viewer.RemoteEndPoint).Should().Equal(aliveEndPoint);
    }

    [Fact]
    public async Task TEARDOWN_ends_the_session_and_frees_the_place()
    {
        //Arrange
        options.MaxViewers = 1;
        Start();
        using RtspTestClient first = await RtspTestClient.ConnectAsync(server);
        using RtspTestClient second = await RtspTestClient.ConnectAsync(server);
        await first.PlayTcpAsync();

        //Act
        string full = await second.AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP/TCP\r\n");
        string teardown = await first.AskAsync("TEARDOWN");
        await first.Connection.ReadToEndAsync();
        await Wait.Until(() => !stream.HasViewers, "the first viewer's end");
        first.Dispose();
        string free = full;
        for (int attempt = 0; attempt < 200 && !free.StartsWith("RTSP/1.0 200", StringComparison.Ordinal); attempt++)
        {
            await Task.Delay(10, TestContext.Current.CancellationToken);
            free = await second.AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP/TCP\r\n");
        }

        //Assert
        full.Should().StartWith("RTSP/1.0 503 ");
        teardown.Should().StartWith("RTSP/1.0 200 ");
        free.Should().StartWith("RTSP/1.0 200 ");
    }

    [Fact]
    public async Task RemoveStream_says_goodbye_and_closes()
    {
        //Arrange
        Start();
        using RtspTestClient client = await RtspTestClient.ConnectAsync(server);
        await client.PlayTcpAsync();
        using RtspTestClient waiting = await RtspTestClient.ConnectAsync(server);
        await Wait.Until(() => stream.HasViewers, "the viewer");
        WriteSeconds(0.2, keyFrameAt: 0);
        await client.ReceiveTcpAsync(() => client.Video.Units.Count == 5 && client.Audio.Units.Count == 10);
        await waiting.PlayTcpAsync();
        await Wait.Until(() => stream.ViewerCount == 2, "the viewer without a picture");

        //Act
        server.RemoveStream("/webcam");
        await client.ReceiveTcpAsync(() => client.Video.HasGoodbye && client.Audio.HasGoodbye);
        byte[] rest = await client.Connection.ReadToEndAsync();
        byte[] nothing = await waiting.Connection.ReadToEndAsync();

        //Assert - who has received nothing is not told goodbye, only disconnected
        rest.Should().BeEmpty();
        nothing.Should().BeEmpty();
        stream.IsCompleted.Should().BeFalse();
    }

    [Fact]
    public async Task StopAsync_ends_every_kind_of_connection()
    {
        //Arrange
        Start();
        using RtspTestClient tcp = await RtspTestClient.ConnectAsync(server);
        using RtspTestClient udp = await RtspTestClient.ConnectAsync(server);
        using RtspTestClient ready = await RtspTestClient.ConnectAsync(server);
        await tcp.PlayTcpAsync();
        await udp.PlayUdpAsync(IPAddress.Loopback);
        await ready.AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP/TCP\r\n");
        await Wait.Until(() => stream.ViewerCount == 2, "the viewers");

        // The TCP viewer reads nothing of this: far more than the network buffers hold.
        for (int i = 0; i < 40; i++) stream.WriteVideo(TestMedia.Video(i, i == 0, 500_000), TestMedia.Ms(i * 40));

        //Act
        await Wait.For(server.StopAsync());

        //Assert
        stream.HasViewers.Should().BeFalse();
        server.IsRunning.Should().BeFalse();
        server.Start();
        server.IsRunning.Should().BeTrue();
    }

    [Fact]
    public async Task AllowConnection_is_asked_once_per_connection()
    {
        //Arrange
        int asked = 0;
        options.AllowConnection = request =>
        {
            asked++;
            return request.Path == "/webcam";
        };
        Start();
        server.AddStream("/other", stream);
        using RtspTestClient yes = await RtspTestClient.ConnectAsync(server);
        using RtspTestClient no = await RtspTestClient.ConnectAsync(server, "/other");

        //Act
        await yes.AskAsync("DESCRIBE");
        string play = await yes.PlayTcpAsync();
        int askedForOne = asked;
        string setup = await no.AskAsync("SETUP", "/trackID=0", "Transport: RTP/AVP/TCP\r\n");

        //Assert
        play.Should().StartWith("RTSP/1.0 200 ");
        askedForOne.Should().Be(1);
        setup.Should().StartWith("RTSP/1.0 403 ");
    }

    [Fact]
    public async Task IPv6Any_sends_udp_to_both_kinds_of_address()
    {
        //Arrange
        Assert.SkipUnless(Socket.OSSupportsIPv6, "This computer has no IPv6.");
        options.ListenAddress = IPAddress.IPv6Any;
        Start();
        IPEndPoint any = server.LocalEndPoint;

        //Act and assert
        foreach (IPAddress address in new[] { IPAddress.Loopback, IPAddress.IPv6Loopback })
        {
            using RtspTestClient client = await RtspTestClient.ConnectAsync(new IPEndPoint(address, any.Port));
            await client.PlayUdpAsync(address);
            await Wait.Until(() => stream.ViewerCount == 1, "the viewer");
            WriteSeconds(0.2, keyFrameAt: 0);
            await client.ReceiveUdpAsync(() => client.Video.Units.Count == 5);
            client.Dispose();
            await Wait.Until(() => stream.ViewerCount == 0, "the viewer's end");
        }
    }

    [Fact]
    public async Task one_stream_is_served_by_both_servers_at_once()
    {
        //Arrange
        Start();
        await using HttpLiveServer http = new HttpLiveServer(new LiveServerOptions { Port = 0 });
        http.AddStream("/webcam", stream);
        http.Start();
        using RtspTestClient rtsp = await RtspTestClient.ConnectAsync(server);
        await rtsp.PlayTcpAsync();
        using RawClient web = await RawClient.ConnectAsync(http.LocalEndPoint);
        await web.SendAsync("GET /webcam HTTP/1.1\r\n\r\n");
        await web.ReadHeadAsync();
        await Wait.Until(() => stream.ViewerCount == 2, "both viewers");

        //Act
        WriteSeconds(1, keyFrameAt: 0);
        await rtsp.ReceiveTcpAsync(() => rtsp.Video.Units.Count == 25);
        WebMDocument document = await web.ReadWebMAsync(read => read.Video.Count() == 25);

        //Assert
        document.Video.Select(block => Convert.ToHexString(block.Data))
            .Should().Equal(rtsp.Video.Units.Select(unit => Convert.ToHexString(unit.Data)));
        stream.GetViewers().Select(viewer => viewer.Transport)
            .Should().BeEquivalentTo(new[] { ViewerTransport.Http, ViewerTransport.RtspTcp });
    }

    [Fact]
    public void AddStream_refuses_what_players_cannot_read()
    {
        //Arrange
        Start();
        LiveStreamOptions vp9 = TestMedia.Options();
        vp9.VideoCodecId = VideoCodecIds.Vp9;
        using LiveStream vp9Stream = new LiveStream(vp9);
        byte[] surroundHeader = new byte[19 + 2 + 6];
        TestMedia.OpusHead().CopyTo(surroundHeader, 0);
        surroundHeader[9] = 6;
        surroundHeader[18] = 1;
        LiveStreamOptions surround = TestMedia.Options();
        surround.OpusHeader = surroundHeader;
        using LiveStream surroundStream = new LiveStream(surround);
        Action addVp9 = () => server.AddStream("/vp9", vp9Stream);
        Action addSurround = () => server.AddStream("/surround", surroundStream);
        Action addNull = () => server.AddStream("/null", null);

        //Assert
        addVp9.Should().Throw<NotSupportedException>().Which.Message.Should().Contain("VP9");
        addSurround.Should().Throw<NotSupportedException>();
        addNull.Should().Throw<ArgumentNullException>();
    }

    private static IEnumerable<uint> Steps(RtpReceiver receiver) =>
        receiver.Units.Zip(receiver.Units.Skip(1), (first, second) => unchecked(second.Timestamp - first.Timestamp));

    private void Start()
    {
        server = new RtspLiveServer(options);
        server.AddStream("/webcam", stream);
        server.Start();
    }

    /// <summary>Writes 25 pictures and 50 sound packets a second, each second in no time.</summary>
    private void WriteSeconds(double seconds, int keyFrameAt)
    {
        for (int i = 0; i < seconds * 50; i++)
        {
            if (i % 2 == 0) stream.WriteVideo(TestMedia.Video(i / 2, i / 2 == keyFrameAt, 5000), written + TestMedia.Ms(i * 20));
            stream.WriteAudio(TestMedia.Audio(i), written + TestMedia.Ms(i * 20));
        }

        written += TimeSpan.FromSeconds(seconds);
    }
}
