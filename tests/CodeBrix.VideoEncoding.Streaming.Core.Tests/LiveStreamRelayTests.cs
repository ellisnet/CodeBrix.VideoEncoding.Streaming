using System;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Rtsp;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class LiveStreamRelayTests
{
    [Fact]
    public async Task the_stream_exists_from_the_first_key_frame()
    {
        //Arrange
        using LiveStreamRelay relay = new LiveStreamRelay(Description());
        Task<LiveStream> ready = relay.WaitUntilReadyAsync(TestContext.Current.CancellationToken);

        //Act
        relay.Write(Video(0, false));
        relay.Write(new LivePacket(false, TestMedia.Audio(0), default, false, false));
        LiveStream before = relay.Stream;
        relay.Write(Video(1, true));
        LiveStream stream = await Wait.For(ready);

        //Assert
        before.Should().BeNull();
        stream.Should().BeSameAs(relay.Stream);
        (stream.Options.Width, stream.Options.Height).Should().Be((320, 180));
        stream.Options.HasAudio.Should().BeTrue();
        stream.Options.Name.Should().Be("Aquarium");
        relay.BytesReceived.Should().Be(604);
    }

    [Fact]
    public async Task Complete_releases_everybody_who_waits()
    {
        //Arrange
        LiveStreamRelay relay = new LiveStreamRelay(Description());
        Task<LiveStream> ready = relay.WaitUntilReadyAsync(TestContext.Current.CancellationToken);

        //Act
        relay.Complete();
        relay.Write(Video(0, true));

        //Assert
        (await Wait.For(ready)).Should().BeNull();
        await Wait.For(relay.Completion);
        relay.Stream.Should().BeNull();
    }

    [Fact]
    public void Write_refuses_another_picture_size()
    {
        //Arrange
        using LiveStreamRelay relay = new LiveStreamRelay(Description());
        relay.Write(Video(0, true));
        Action write = () => relay.Write(new LivePacket(true, TestMedia.Vp8(1, true, 300, 640, 360).Data, default, true, false));

        //Assert
        write.Should().Throw<NotSupportedException>().WithMessage("*320x180 to 640x360*");
    }

    [Fact]
    public async Task no_picture_is_left_out_when_the_clock_is_set_back_at_the_start()
    {
        //Arrange
        using LiveStreamRelay relay = new LiveStreamRelay(Description());
        LivePacket At(int index, bool isKeyFrame, double milliseconds) =>
            new LivePacket(true, TestMedia.Vp8(index, isKeyFrame).Data, TestMedia.Ms(milliseconds), isKeyFrame, false);

        //Act
        relay.Write(At(0, true, -80));
        using CollectingStream destination = new CollectingStream();
        Task viewer = relay.Stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);
        relay.Write(At(1, true, -40));
        relay.Write(At(2, false, -200));
        relay.Write(At(3, false, -160));
        relay.Write(At(4, false, 40));
        relay.Complete();
        await Wait.For(viewer);

        //Assert
        destination.Document().Video.Select(block => (int)block.Data[1]).Should().Equal(2, 3, 4, 5);
        destination.Document().Video.Select(block => block.Milliseconds).Should().BeInAscendingOrder();
    }

    [Fact]
    public async Task a_new_relay_goes_on_with_the_viewers_of_the_old_one()
    {
        //Arrange
        LiveStreamRelay first = new LiveStreamRelay(Description()) { KeepStreamOpen = true };
        first.Write(Video(0, true));
        LiveStream stream = first.Stream;
        using CollectingStream destination = new CollectingStream();
        Task viewer = stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);
        first.Write(Video(50, true));
        first.Write(Video(51, false));
        long interrupted = Stopwatch.GetTimestamp();

        //Act - the new connection counts time from its own start
        first.Complete();
        bool stayedOpen = !stream.IsCompleted;
        LiveStreamRelay second = new LiveStreamRelay(Description(), null, first);
        LiveStream meanwhile = second.Stream;
        await Task.Delay(100, TestContext.Current.CancellationToken);
        second.Write(Video(1, false));
        double pause = Stopwatch.GetElapsedTime(interrupted).TotalMilliseconds;
        second.Write(Video(2, true));
        second.Write(Video(3, false));
        second.Complete();
        await Wait.For(viewer);

        //Assert
        stayedOpen.Should().BeTrue();
        meanwhile.Should().BeSameAs(stream);
        second.Stream.Should().BeSameAs(stream);
        long[] times = destination.Document().Video.Select(block => block.Milliseconds).ToArray();
        times.Should().HaveCount(4);
        (times[2] - times[1]).Should().BeInRange((long)pause - 1, (long)pause + 500);
        (times[3] - times[2]).Should().BeInRange(39, 41);
    }

    [Fact]
    public void another_picture_size_ends_the_old_stream_and_begins_a_new_one()
    {
        //Arrange
        LiveStreamRelay first = new LiveStreamRelay(Description()) { KeepStreamOpen = true };
        first.Write(Video(0, true));
        LiveStream old = first.Stream;
        using LiveStreamRelay second = new LiveStreamRelay(Description(), null, first);

        //Act
        second.Write(new LivePacket(true, TestMedia.Vp8(1, true, 300, 640, 360).Data, default, true, false));

        //Assert
        old.IsCompleted.Should().BeTrue();
        second.Stream.Should().NotBeSameAs(old);
        second.Stream.Options.Width.Should().Be(640);
    }

    [Fact]
    public void EndStream_ends_a_stream_that_nobody_continues()
    {
        //Arrange
        LiveStreamRelay relay = new LiveStreamRelay(Description()) { KeepStreamOpen = true };
        relay.Write(Video(0, true));
        relay.Complete();

        //Act
        relay.EndStream();

        //Assert
        relay.Stream.IsCompleted.Should().BeTrue();
    }

    private static LivePacket Video(int index, bool isKeyFrame) =>
        new LivePacket(true, TestMedia.Vp8(index, isKeyFrame).Data, TestMedia.Ms(index * 40), isKeyFrame, false);

    private static LiveMediaDescription Description() => SessionDescriptionReader.Read(Encoding.UTF8.GetBytes(
        "s=Aquarium\nm=video 0 RTP/AVP 96\na=rtpmap:96 VP8/90000\nm=audio 0 RTP/AVP 97\na=rtpmap:97 opus/48000/2\n")).Description;
}
