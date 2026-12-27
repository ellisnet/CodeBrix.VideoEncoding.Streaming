using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography.X509Certificates;
using System.Threading;
using System.Threading.Tasks;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public sealed class RtspReceiverTests : IAsyncDisposable
{
    private readonly LiveServerOptions serverOptions = new LiveServerOptions { Port = 0 };
    private readonly RtspReceiverOptions options = new RtspReceiverOptions();
    private readonly LiveStream stream = TestMedia.Stream();
    private readonly List<LivePacket> packets = new List<LivePacket>();
    private readonly CancellationTokenSource stop = new CancellationTokenSource();
    private RtspLiveServer server;
    private RtspReceiver receiver;

    public async ValueTask DisposeAsync()
    {
        if (receiver != null) await Wait.For(receiver.DisposeAsync().AsTask());
        stream.Dispose();
        if (server != null) await Wait.For(server.DisposeAsync().AsTask());
        stop.Dispose();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task the_stream_arrives_as_it_was_sent(bool udp, bool secure)
    {
        //Arrange
        using X509Certificate2 certificate = TestCertificate.Create();
        if (secure) serverOptions.Certificate = ServerCertificate.FromCertificate(certificate);
        if (secure) options.ServerCertificateFingerprint = TestCertificate.Fingerprint(certificate);
        options.UseUdp = udp;
        StartServer();
        receiver = new RtspReceiver(Address(), options);

        //Act
        LiveMediaDescription description = await Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));
        Task receiving = receiver.ReceiveAsync(Take, stop.Token);
        await Wait.Until(() => stream.HasViewers, "the viewer");
        Write(50);
        await Wait.Until(() => Count(true) == 25 && Count(false) == 50, "the stream");
        stream.Complete();
        await Wait.For(receiving);

        //Assert
        description.HasVideo.Should().BeTrue();
        description.AudioChannels.Should().Be(1);
        packets.Where(packet => packet.IsVideo).Select(packet => Convert.ToHexString(packet.Data.Span))
            .Should().Equal(Enumerable.Range(0, 25).Select(i => Convert.ToHexString(TestMedia.Vp8(i, i == 0, 5000).Data.Span)));
        packets.Where(packet => !packet.IsVideo).Select(packet => Convert.ToHexString(packet.Data.Span))
            .Should().Equal(Enumerable.Range(0, 50).Select(i => Convert.ToHexString(TestMedia.Audio(i))));
        packets.First(packet => packet.IsVideo).IsKeyFrame.Should().BeTrue();
        packets.Count(packet => packet.IsKeyFrame).Should().Be(1);
        packets.Should().OnlyContain(packet => !packet.FollowsLoss);
        TimeSpan[] video = packets.Where(packet => packet.IsVideo).Select(packet => packet.Time).ToArray();
        TimeSpan[] audio = packets.Where(packet => !packet.IsVideo).Select(packet => packet.Time).ToArray();
        (video[24] - video[4]).TotalMilliseconds.Should().BeApproximately(800, 1);
        (audio[48] - video[24]).TotalMilliseconds.Should().BeApproximately(-6.5, 1, "the 312 samples a decoder needs to warm up come before the moment they belong to");
        receiver.PacketsLost.Should().Be(0);
        receiver.BytesReceived.Should().BeGreaterThan(25 * 5000);
    }

    [Theory]
    [InlineData("me", "se/cret", null)]
    [InlineData("me", "guess", 401)]
    [InlineData(null, null, 401)]
    public async Task the_login_is_answered(string user, string password, int? refusal)
    {
        //Arrange
        serverOptions.UserName = "me";
        serverOptions.Password = "se/cret";
        options.UserName = user;
        options.Password = password;
        StartServer();
        receiver = new RtspReceiver(Address(), options);

        //Act
        Func<Task> connect = () => Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));

        //Assert
        if (refusal == null)
        {
            await connect.Should().NotThrowAsync();
            return;
        }

        RtspConnectionException failure = (await connect.Should().ThrowAsync<RtspConnectionException>()).Which;
        failure.StatusCode.Should().Be(refusal);
        failure.IsLoginRefused.Should().BeTrue();
    }

    [Fact]
    public async Task a_missing_stream_is_explained_without_secrets()
    {
        //Arrange
        StartServer();
        receiver = new RtspReceiver(Address("/nothing?token=secret"));

        //Act
        Func<Task> connect = () => Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));

        //Assert
        RtspConnectionException failure = (await connect.Should().ThrowAsync<RtspConnectionException>()).Which;
        failure.StatusCode.Should().Be(404);
        failure.Message.Should().Contain("/nothing").And.NotContain("secret");
        receiver.Address.Should().NotContain("secret");
    }

    [Fact]
    public async Task an_unknown_certificate_is_refused()
    {
        //Arrange
        using X509Certificate2 certificate = TestCertificate.Create();
        serverOptions.Certificate = ServerCertificate.FromCertificate(certificate);
        options.ServerCertificateFingerprint = new string('0', 64);
        StartServer();
        receiver = new RtspReceiver(Address(), options);

        //Act
        Func<Task> connect = () => Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));

        //Assert
        (await connect.Should().ThrowAsync<RtspConnectionException>()).Which.Message.Should().StartWith("No encrypted connection");
    }

    [Fact]
    public async Task silence_counts_as_a_loss()
    {
        //Arrange
        options.ReceiveTimeout = TimeSpan.FromMilliseconds(200);
        StartServer();
        receiver = new RtspReceiver(Address(), options);
        await Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));

        //Act
        Func<Task> receive = () => Wait.For(receiver.ReceiveAsync(Take, stop.Token));

        //Assert
        (await receive.Should().ThrowAsync<RtspConnectionException>()).Which.Message.Should().Contain("nothing for 0.2 seconds");
    }

    [Fact]
    public async Task cancelling_says_goodbye_to_the_server()
    {
        //Arrange
        StartServer();
        receiver = new RtspReceiver(Address());
        await Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));
        Task receiving = receiver.ReceiveAsync(Take, stop.Token);
        await Wait.Until(() => stream.HasViewers, "the viewer");

        //Act
        await stop.CancelAsync();
        Func<Task> end = () => Wait.For(receiving);

        //Assert
        await end.Should().ThrowAsync<OperationCanceledException>();
        await Wait.Until(() => !stream.HasViewers, "the viewer to go");
    }

    [Fact]
    public async Task an_exception_from_the_handler_reaches_the_caller()
    {
        //Arrange
        StartServer();
        receiver = new RtspReceiver(Address());
        await Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));
        Task receiving = receiver.ReceiveAsync(_ => throw new InvalidOperationException("enough"), stop.Token);
        await Wait.Until(() => stream.HasViewers, "the viewer");

        //Act
        Write(2);
        Func<Task> end = () => Wait.For(receiving);

        //Assert
        (await end.Should().ThrowAsync<InvalidOperationException>()).Which.Message.Should().Be("enough");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task a_redirect_is_followed_but_never_out_of_encryption(bool fromSecure)
    {
        //Arrange
        using X509Certificate2 certificate = TestCertificate.Create();
        StartServer();
        TestHandler handler = new TestHandler { Answer = _ => LiveServerReply.Redirect(Address()) };
        LiveServerOptions first = new LiveServerOptions { Port = 0 };
        if (fromSecure) first.Certificate = ServerCertificate.FromCertificate(certificate);
        if (fromSecure) options.ServerCertificateFingerprint = TestCertificate.Fingerprint(certificate);
        await using RtspLiveServer redirecting = new RtspLiveServer(handler, first);
        redirecting.Start();
        receiver = new RtspReceiver($"{(fromSecure ? "rtsps" : "rtsp")}://127.0.0.1:{redirecting.LocalEndPoint.Port}/there", options);

        //Act
        Func<Task> connect = () => Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));

        //Assert
        if (fromSecure)
        {
            (await connect.Should().ThrowAsync<RtspConnectionException>()).Which.Message.Should().Contain("without encryption");
            return;
        }

        await connect.Should().NotThrowAsync();
        receiver.RemoteEndPoint.Port.Should().Be(server.LocalEndPoint.Port);
    }

    [Fact]
    public async Task it_works_once_only()
    {
        //Arrange
        StartServer();
        receiver = new RtspReceiver(Address());
        Func<Task> tooEarly = () => receiver.ReceiveAsync(Take, stop.Token);
        Func<Task> connect = () => Wait.For(receiver.ConnectAsync(TestContext.Current.CancellationToken));

        //Assert
        await tooEarly.Should().ThrowAsync<InvalidOperationException>();
        await connect.Should().NotThrowAsync();
        await connect.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void an_option_that_cannot_work_is_refused_at_once()
    {
        //Act
        Action udpWithTls = () => _ = new RtspReceiver("rtsps://server/a", new RtspReceiverOptions { UseUdp = true });
        Action onlyPassword = () => _ = new RtspReceiver("rtsp://server/a", new RtspReceiverOptions { Password = "x" });
        Action shortFingerprint = () => _ = new RtspReceiver("rtsps://server/a", new RtspReceiverOptions { ServerCertificateFingerprint = "AB:CD" });
        Action noTime = () => _ = new RtspReceiver("rtsp://server/a", new RtspReceiverOptions { ReceiveTimeout = TimeSpan.Zero });

        //Assert
        udpWithTls.Should().Throw<ArgumentException>();
        onlyPassword.Should().Throw<ArgumentException>();
        shortFingerprint.Should().Throw<ArgumentException>();
        noTime.Should().Throw<ArgumentOutOfRangeException>();
    }

    private void StartServer()
    {
        server = new RtspLiveServer(serverOptions);
        server.AddStream("/webcam", stream);
        server.Start();
    }

    private string Address(string path = "/webcam") =>
        $"{(serverOptions.Certificate == null ? "rtsp" : "rtsps")}://127.0.0.1:{server.LocalEndPoint.Port}{path}";

    private void Take(LivePacket packet)
    {
        lock (packets) packets.Add(packet);
    }

    private int Count(bool isVideo)
    {
        lock (packets) return packets.Count(packet => packet.IsVideo == isVideo);
    }

    private void Write(int soundPackets)
    {
        for (int i = 0; i < soundPackets; i++)
        {
            if (i % 2 == 0) stream.WriteVideo(TestMedia.Vp8(i / 2, i == 0, 5000), TestMedia.Ms(i * 20));
            stream.WriteAudio(TestMedia.Audio(i), TestMedia.Ms(i * 20));
        }
    }
}
