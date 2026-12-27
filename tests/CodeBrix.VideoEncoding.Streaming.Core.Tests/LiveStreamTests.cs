using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Core.Tests;

public class LiveStreamTests
{
    private readonly ManualTime time = new ManualTime();

    [Fact]
    public async Task WriteWebMAsync_sends_the_header_at_once_and_starts_at_a_key_frame()
    {
        //Arrange
        using LiveStream stream = new LiveStream(TestMedia.Options(), time);
        using CollectingStream destination = new CollectingStream();
        stream.WriteVideo(TestMedia.Video(0, true), TestMedia.Ms(10_000));
        stream.WriteVideo(TestMedia.Video(1, false), TestMedia.Ms(10_033));

        //Act
        Task viewer = stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);
        stream.HasViewers.Should().BeTrue();
        await Wait.Until(() => destination.Document().Has("1654AE6B/AE2/86"), "the header");
        stream.WriteVideo(TestMedia.Video(2, false), TestMedia.Ms(10_066));
        stream.WriteAudio(TestMedia.Audio(1), TestMedia.Ms(10_070));
        stream.WriteVideo(TestMedia.Video(3, true), TestMedia.Ms(10_100));
        stream.WriteAudio(TestMedia.Audio(2), TestMedia.Ms(10_090));
        stream.WriteAudio(TestMedia.Audio(3), TestMedia.Ms(10_110));
        stream.WriteVideo(TestMedia.Video(4, false), TestMedia.Ms(10_133));
        stream.Complete();
        await Wait.For(viewer);

        //Assert - the viewer's own time starts at zero, and the sound before its first picture is left out
        WebMDocument document = destination.Document();
        document.Clusters.Should().HaveCount(1);
        document.Clusters[0].Milliseconds.Should().Be(0);
        document.Blocks.Select(block => (block.Track, block.Milliseconds)).Should().Equal((1, 0L), (2, 10L), (1, 33L));
        document.Video.First().IsKeyFrame.Should().BeTrue();
        document.Video.First().Data.Should().Equal(TestMedia.Video(3, true).Data.ToArray());
        stream.HasViewers.Should().BeFalse();
    }

    [Fact]
    public async Task WriteWebMAsync_puts_sound_and_video_in_time_order_with_exact_sound_times()
    {
        //Arrange
        using LiveStream stream = new LiveStream(TestMedia.Options(), time);
        using CollectingStream destination = new CollectingStream();
        Task viewer = stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);

        //Act - sound arrives 60 ms late, and its capture times jitter
        for (int ms = 0; ms < 4000; ms++)
        {
            if (ms % 40 == 0) stream.WriteVideo(TestMedia.Video(ms / 40, ms % 2000 == 0), TestMedia.Ms(ms));
            int soundMs = ms - 60;
            if (soundMs >= 0 && soundMs % 20 == 0)
                stream.WriteAudio(TestMedia.Audio(soundMs / 20), TestMedia.Ms(soundMs + (soundMs % 60 == 0 ? 0 : 4)));
            time.Advance(1);
        }

        stream.Complete();
        await Wait.For(viewer);

        //Assert
        WebMDocument document = destination.Document();
        document.Blocks.Select(block => block.Milliseconds).Should().BeInAscendingOrder();
        document.Video.Select(block => block.Milliseconds).Should().Equal(Enumerable.Range(0, 100).Select(i => i * 40L));
        document.Clusters.Select(cluster => cluster.Milliseconds).Should().Equal(0, 2000);
        document.Clusters.Should().OnlyContain(cluster => cluster.Blocks[0].Track == 1 && cluster.Blocks[0].IsKeyFrame);
        document.Blocks.Should().OnlyContain(block => block.Relative >= 0);
        long[] sound = document.Audio.Select(block => block.Milliseconds).ToArray();
        sound.Should().HaveCount(197);
        for (int i = 0; i < sound.Length; i++) sound[i].Should().BeInRange((i * 20) - 1, (i * 20) + 3);
    }

    [Fact]
    public async Task a_silent_microphone_does_not_stop_the_picture()
    {
        //Arrange
        using LiveStream stream = new LiveStream(TestMedia.Options(), time);
        using CollectingStream destination = new CollectingStream();
        Task viewer = stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);

        //Act - no further packet comes, so only the timer can let this one go
        stream.WriteVideo(TestMedia.Video(0, true), TestMedia.Ms(0));
        time.Advance(149);
        bool early = destination.Document().Blocks.Any();
        time.Advance(2);
        await Wait.Until(() => destination.Document().Blocks.Any(), "the picture");
        stream.Complete();
        await Wait.For(viewer);

        //Assert
        early.Should().BeFalse();
    }

    [Fact]
    public void TakeKeyFrameRequest_merges_and_limits_requests()
    {
        //Arrange
        using LiveStream stream = new LiveStream(TestMedia.Options(), time);

        //Act
        bool none = stream.TakeKeyFrameRequest();
        stream.RequestKeyFrame();
        stream.RequestKeyFrame();
        bool first = stream.TakeKeyFrameRequest();
        bool merged = stream.TakeKeyFrameRequest();
        stream.RequestKeyFrame();
        time.Advance(999);
        bool tooSoon = stream.TakeKeyFrameRequest();
        time.Advance(1);
        bool kept = stream.TakeKeyFrameRequest();

        //Assert
        none.Should().BeFalse();
        first.Should().BeTrue();
        merged.Should().BeFalse();
        tooSoon.Should().BeFalse();
        kept.Should().BeTrue();
    }

    [Fact]
    public async Task a_key_frame_is_asked_for_until_a_waiting_viewer_has_one()
    {
        //Arrange
        using LiveStream stream = new LiveStream(TestMedia.Options(sound: false), time);
        using CollectingStream destination = new CollectingStream();
        Task viewer = stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);

        //Act - the encoder ignores the first request
        bool first = stream.TakeKeyFrameRequest();
        time.Advance(1500);
        stream.WriteVideo(TestMedia.Video(0, false), TestMedia.Ms(0));
        bool again = stream.TakeKeyFrameRequest();
        time.Advance(1500);
        stream.WriteVideo(TestMedia.Video(1, true), TestMedia.Ms(33));
        stream.WriteVideo(TestMedia.Video(2, false), TestMedia.Ms(66));
        bool afterKeyFrame = stream.TakeKeyFrameRequest();
        stream.Complete();
        await Wait.For(viewer);

        //Assert
        first.Should().BeTrue();
        again.Should().BeTrue();
        afterKeyFrame.Should().BeFalse();
    }

    [Fact]
    public async Task a_slow_viewer_skips_to_a_key_frame_and_holds_nobody_up()
    {
        //Arrange
        LiveStreamOptions options = TestMedia.Options(sound: false);
        options.MaxViewerBacklog = TimeSpan.FromSeconds(1);
        using LiveStream stream = new LiveStream(options, time);
        using CollectingStream slow = new CollectingStream();
        using CollectingStream fast = new CollectingStream();
        Task slowViewer = stream.WriteWebMAsync(slow, TestContext.Current.CancellationToken);
        Task fastViewer = stream.WriteWebMAsync(fast, TestContext.Current.CancellationToken);
        await Wait.Until(() => slow.Document().Has("1654AE6B/AE1/86"), "the header");
        slow.Stall();

        //Act - three seconds of video while the slow one accepts nothing
        for (int i = 0; i < 90; i++)
        {
            stream.WriteVideo(TestMedia.Video(i, i % 40 == 0), TestMedia.Ms(i * 100 / 3.0));
            if (i == 0) await Wait.Until(() => slow.IsHoldingAWrite, "the held write");

            // The test writes faster than life; the fast viewer must not fall behind only because of that.
            int written = i + 1;
            if (written % 10 == 0) await Wait.Until(() => fast.Document().Video.Count() == written, "the fast viewer");
        }

        StreamViewer viewer = stream.GetViewers().Single(candidate => candidate.SkipCount > 0);
        slow.Resume();
        stream.Complete();
        await Wait.For(Task.WhenAll(slowViewer, fastViewer));

        //Assert
        fast.Document().Video.Should().HaveCount(90);
        WebMDocument document = slow.Document();
        List<WebMDocument.Block> blocks = document.Video.ToList();
        blocks.Count.Should().BeLessThan(40);
        blocks.Skip(1).First().IsKeyFrame.Should().BeTrue();
        blocks.Last().Milliseconds.Should().Be(2966);
        viewer.BytesSent.Should().BeGreaterThan(0);
    }

    [Fact]
    public async Task a_viewer_that_accepts_nothing_is_given_up()
    {
        //Arrange
        LiveStreamOptions options = TestMedia.Options(sound: false);
        options.ViewerTimeout = TestMedia.Ms(200);
        using LiveStream stream = new LiveStream(options);
        using CollectingStream destination = new CollectingStream();
        destination.Stall();

        //Act
        Func<Task> viewer = () => Wait.For(stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken));

        //Assert
        (await viewer.Should().ThrowAsync<TimeoutException>()).Which.Message.Should().Contain("accepted no data");
        stream.ViewerCount.Should().Be(0);
    }

    [Fact]
    public async Task events_tell_who_came_and_went_whatever_a_handler_does()
    {
        //Arrange
        using LiveStream stream = new LiveStream(TestMedia.Options());
        using CollectingStream destination = new CollectingStream();
        List<string> events = new List<string>();
        stream.ViewerConnected += (_, _) => throw new InvalidOperationException("the application's problem");
        stream.ViewerConnected += (_, args) =>
        {
            // Not under a lock: another thread can use the stream meanwhile.
            Task.Run(() => stream.GetViewers().Count, CancellationToken.None).Wait(Wait.Limit, CancellationToken.None).Should().BeTrue();
            events.Add("in " + args.Viewer.Id);
            args.Viewer.Disconnect();
        };
        stream.ViewerDisconnected += (_, args) => events.Add("out " + args.Viewer.Id);

        //Act
        Task viewer = stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);
        long id = stream.GetViewers().Single().Id;
        await Wait.For(viewer);

        //Assert
        events.Should().Equal("in " + id, "out " + id);
        stream.GetViewers().Should().BeEmpty();
    }

    [Fact]
    public async Task WriteWebMAsync_ends_with_its_token()
    {
        //Arrange
        using LiveStream stream = TestMedia.Stream();
        using CollectingStream destination = new CollectingStream();
        using CancellationTokenSource source = new CancellationTokenSource();
        Task viewer = stream.WriteWebMAsync(destination, source.Token);

        //Act
        await source.CancelAsync();
        Func<Task> wait = () => Wait.For(viewer);

        //Assert
        await wait.Should().ThrowAsync<OperationCanceledException>();
        stream.HasViewers.Should().BeFalse();
    }

    [Fact]
    public async Task Complete_ends_everything_and_later_packets_are_ignored()
    {
        //Arrange
        LiveStream stream = TestMedia.Stream();
        using CollectingStream destination = new CollectingStream();

        //Act
        stream.Complete();
        stream.Dispose();
        stream.WriteVideo(TestMedia.Video(0, true), TimeSpan.Zero);
        stream.WriteAudio(TestMedia.Audio(0), TimeSpan.Zero);
        Func<Task> watch = () => stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);

        //Assert
        stream.IsCompleted.Should().BeTrue();
        await watch.Should().ThrowAsync<InvalidOperationException>();
    }

    [Fact]
    public void wrong_packets_are_refused()
    {
        //Arrange
        using LiveStream stream = TestMedia.Stream();
        using LiveStream silent = TestMedia.Stream(sound: false);
        Action noOptions = () => new LiveStream(null);
        Action emptyVideo = () => stream.WriteVideo(default, TimeSpan.Zero);
        Action emptyAudio = () => stream.WriteAudio(default, TimeSpan.Zero);
        Action noSound = () => silent.WriteAudio(TestMedia.Audio(0), TimeSpan.Zero);

        //Assert
        noOptions.Should().Throw<ArgumentNullException>();
        emptyVideo.Should().Throw<ArgumentException>();
        emptyAudio.Should().Throw<ArgumentException>();
        noSound.Should().Throw<InvalidOperationException>();
    }
    [Theory]
    [InlineData(300)]
    [InlineData(-300)]
    public async Task AudioOffset_moves_the_sound_while_streaming(int offset)
    {
        //Arrange
        using LiveStream stream = new LiveStream(TestMedia.Options(), time);
        using CollectingStream destination = new CollectingStream();
        Task viewer = stream.WriteWebMAsync(destination, TestContext.Current.CancellationToken);

        //Act - two seconds in step, then two seconds with the offset
        for (int i = 0; i < 200; i++)
        {
            if (i == 100) stream.AudioOffset = TestMedia.Ms(offset);
            stream.WriteVideo(TestMedia.Video(i, i % 50 == 0), TestMedia.Ms(i * 20));
            stream.WriteAudio(TestMedia.Audio(i), TestMedia.Ms(i * 20));
            time.Advance(20);
        }

        stream.Complete();
        await Wait.For(viewer);

        //Assert
        WebMDocument document = destination.Document();
        Dictionary<int, long> times = document.Audio.ToDictionary(block => block.Data[1] | (block.Data[2] << 8), block => block.Milliseconds);
        times[99].Should().Be(1980);
        times[199].Should().BeInRange(3980 + offset - 1, 3980 + offset + 1);
        times.ContainsKey(105).Should().Be(offset > 0, "sound that is moved earlier has to lose a little");
        document.Blocks.Select(block => block.Milliseconds).Should().BeInAscendingOrder();
        document.Video.Select(block => block.Milliseconds).Should().Equal(Enumerable.Range(0, 200).Select(i => i * 20L));
    }

    [Fact]
    public void AudioOffset_has_a_limit()
    {
        //Arrange
        using LiveStream stream = TestMedia.Stream();
        Action tooMuch = () => stream.AudioOffset = TestMedia.Ms(-2001);

        //Assert
        tooMuch.Should().Throw<ArgumentOutOfRangeException>();
        stream.AudioOffset.Should().Be(TimeSpan.Zero);
    }

}
