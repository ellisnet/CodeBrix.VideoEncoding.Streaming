using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.Imaging;
using CodeBrix.VideoPlayback.Authoring;
using CodeBrix.VideoProcessing.Core.Media;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public sealed class VideoFileStreamerTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(60);

    private readonly TestFolder folder = new TestFolder();
    private RecordingEncoder encoder;

    public void Dispose() => folder.Dispose();

    [Theory]
    [InlineData(VideoAuthoringFlavour.WebMProfile, "a.webm", 48000, 2)]
    [InlineData(VideoAuthoringFlavour.Bespoke, "a.cbv", 44100, 1)]
    [InlineData(VideoAuthoringFlavour.Master, "a.cbvmaster", 44100, 2)]
    public async Task Start_streams_every_kind_of_file_with_sound_and_picture_in_step(
        VideoAuthoringFlavour flavour, string name, int sampleRate, int channels)
    {
        //Arrange
        string file = TestFiles.Create(folder.File(name), flavour, o =>
        {
            o.SampleRate = sampleRate;
            o.Channels = channels;
        });

        //Act - three rounds
        ReceivedStream received = await StreamAsync(new[] { file, file, file });

        //Assert
        TimeSpan[] flashes = encoder.Flashes();
        (TimeSpan[] tones, TimeSpan end) = received.FindTones();
        flashes.Should().HaveCount(3);
        tones.Should().HaveCount(3);
        for (int i = 0; i < 3; i++)
        {
            flashes[i].Should().BeCloseTo(TimeSpan.FromSeconds(i + 0.4), TimeSpan.FromMilliseconds(40));
            tones[i].Should().BeCloseTo(flashes[i], TimeSpan.FromMilliseconds(45));
        }

        end.Should().BeCloseTo(TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(80));
        AssertTimesGoForward(received);
    }

    [Fact]
    public async Task Start_repeats_without_drifting()
    {
        //Arrange - a length that fits neither the pictures of the stream nor the packets of the sound
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o =>
        {
            o.Pictures = 11;
            o.Rate = new FrameRate(25, 1);
            o.FlashStart = TimeSpan.FromSeconds(0.2);
        });

        //Act
        ReceivedStream received = await StreamAsync(
            Enumerable.Repeat(file, 12), o => o.FrameRate = new FrameRate(30, 1));

        //Assert
        TimeSpan[] flashes = encoder.Flashes();
        (TimeSpan[] tones, _) = received.FindTones();
        flashes.Should().HaveCount(12);
        tones.Should().HaveCount(12);
        for (int i = 0; i < 12; i++)
        {
            TimeSpan expected = TimeSpan.FromSeconds((i * 0.44) + 0.2);
            flashes[i].Should().BeCloseTo(expected, TimeSpan.FromMilliseconds(40));
            tones[i].Should().BeCloseTo(expected, TimeSpan.FromMilliseconds(15));
        }
    }

    [Fact]
    public async Task Start_loops_until_stopped()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o =>
        {
            o.Pictures = 12;
            o.FlashStart = TimeSpan.FromSeconds(0.1);
        });
        await using VideoFileStreamer streamer = Create(new[] { file }, o => o.Loop = true);
        StreamViewer viewer = Watch(streamer);

        //Act
        streamer.Start();
        await Until(() => encoder.Flashes().Length >= 4);
        await streamer.StopAsync();

        //Assert
        streamer.State.Should().Be(VideoFileStreamerState.Stopped);
        streamer.Stream.IsCompleted.Should().BeFalse();
        streamer.Completion.IsCompleted.Should().BeFalse();
        await streamer.DisposeAsync();
        await viewer.FinishAsync();
        encoder.IsDisposed.Should().BeTrue();
        streamer.Stream.IsCompleted.Should().BeTrue();
        streamer.Completion.IsCompletedSuccessfully.Should().BeTrue();
    }

    [Fact]
    public async Task Start_after_a_stop_begins_again_in_the_same_stream()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile);
        await using VideoFileStreamer streamer = Create(new[] { file });
        StreamViewer viewer = Watch(streamer);

        //Act
        streamer.Start();
        await Until(() => encoder.Flashes().Length == 1);
        await streamer.StopAsync();
        streamer.Start();
        await streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);
        ReceivedStream received = await viewer.FinishAsync();

        //Assert
        encoder.Flashes().Should().HaveCount(2);
        streamer.State.Should().Be(VideoFileStreamerState.Ended);
        AssertTimesGoForward(received);
    }

    [Fact]
    public async Task Pause_lets_the_picture_stand_still_in_silence()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 45);
        await using VideoFileStreamer streamer = Create(new[] { file });
        StreamViewer viewer = Watch(streamer);
        int drawn = 0;

        //Act - stopped in the middle of the flash
        streamer.Start();
        await Until(() => encoder.Flashes().Length == 1);
        streamer.Pause();
        VideoFileStreamerState paused = streamer.State;
        int before = encoder.Pictures.Length;
        await Until(() => encoder.Pictures.Length >= before + 20);
        drawn = encoder.Pictures.Skip(before + 1).Take(18).Count(p => p.Y > 200);
        streamer.Resume();
        await streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);
        ReceivedStream received = await viewer.FinishAsync();

        //Assert - the tone is interrupted, the picture is not
        paused.Should().Be(VideoFileStreamerState.Paused);
        drawn.Should().Be(18);
        encoder.Flashes().Should().HaveCount(1);
        received.FindTones().Starts.Should().HaveCount(2);
        encoder.Pictures[^1].Time.Should().BeGreaterThan(TimeSpan.FromSeconds(1.5 + 0.6));
        AssertTimesGoForward(received);
    }

    [Fact]
    public async Task Start_mixes_files_with_and_without_sound_of_different_sizes_and_rates()
    {
        //Arrange
        string silent = TestFiles.Create(folder.File("silent.cbvmaster"), VideoAuthoringFlavour.Master, o =>
        {
            o.HasSound = false;
            o.Width = 64;
            o.Height = 64;
            o.Rate = new FrameRate(24, 1);
            o.Pictures = 24;
        });
        string loud = TestFiles.Create(folder.File("loud.webm"), VideoAuthoringFlavour.WebMProfile);

        //Act
        ReceivedStream received = await StreamAsync(
            new[] { silent, loud, silent }, o => o.Sound = StreamSoundMode.Always);

        //Assert
        (TimeSpan[] tones, TimeSpan end) = received.FindTones();
        tones.Should().HaveCount(1);
        tones[0].Should().BeCloseTo(TimeSpan.FromSeconds(1.4), TimeSpan.FromMilliseconds(15));
        TimeSpan[] flashes = encoder.Flashes();
        flashes.Should().HaveCount(3);
        for (int i = 0; i < 3; i++) flashes[i].Should().BeCloseTo(TimeSpan.FromSeconds(i + (i == 1 ? 0.4 : 0.4167)), TimeSpan.FromMilliseconds(45));
        end.Should().BeCloseTo(TimeSpan.FromSeconds(3), TimeSpan.FromMilliseconds(80));
        encoder.Request.Width.Should().Be(64);
        encoder.Request.FrameRate.Should().Be(new FrameRate(24, 1));
    }

    [Fact]
    public async Task Start_streams_a_file_without_sound_as_video_only()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("silent.cbvmaster"), VideoAuthoringFlavour.Master, o => o.HasSound = false);

        //Act
        ReceivedStream received = await StreamAsync(new[] { file });

        //Assert
        received.HasSound.Should().BeFalse();
        received.Video.Should().NotBeEmpty();
        encoder.Flashes().Should().HaveCount(1);
    }

    [Fact]
    public async Task Start_converts_a_transparent_10_bit_BT709_master_to_the_streams_colours()
    {
        //Arrange - a strong red in BT.709, on the left half only
        (double y, double u, double v) = RgbReference.ToLimited(200, 40, 40, isBt709: true);
        string file = TestFiles.Create(folder.File("a.cbvmaster"), VideoAuthoringFlavour.Master, o =>
        {
            o.BitDepth = 10;
            o.HasAlpha = true;
            o.Matrix = VideoColorMatrix.Bt709;
            o.Color = ((int)Math.Round(y), (int)Math.Round(u), (int)Math.Round(v));
            o.Pictures = 10;
        });

        //Act
        await StreamAsync(new[] { file }, o => o.BackgroundColor = Color.White);

        //Assert
        (double red, double cb, double cr) = RgbReference.ToLimited(200, 40, 40);
        RecordingEncoder.RecordedPicture picture = encoder.Pictures[^1];
        ((double)picture.Y).Should().BeApproximately(red, 4);
        ((double)picture.U).Should().BeApproximately(cb, 4);
        ((double)picture.V).Should().BeApproximately(cr, 4);
        ((double)picture.RightY).Should().BeApproximately(235, 4);
    }

    [Fact]
    public async Task Start_draws_the_overlay()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 10);
        using OverlayCompositor overlay = new OverlayCompositor();
        overlay.AddLayer().Update(TestPicture.Bitmap(48, 64, 255, 255, 255, 255), 48, 64);

        //Act
        await StreamAsync(new[] { file }, o => o.Overlay = overlay);

        //Assert
        encoder.Pictures.Should().OnlyContain(p => p.Y == 235 && p.RightY < 60);
    }

    [Fact]
    public async Task Start_leaves_out_pictures_but_no_sound_when_the_encoder_is_too_slow()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 60);
        await using VideoFileStreamer streamer = Create(new[] { file });
        encoder.BeforeEncode = _ => Thread.Sleep(80);
        StreamViewer viewer = Watch(streamer);

        //Act
        streamer.Start();
        await streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);
        ReceivedStream received = await viewer.FinishAsync();

        //Assert
        streamer.PicturesDropped.Should().BeGreaterThan(20);
        (TimeSpan[] tones, TimeSpan end) = received.FindTones();
        tones.Should().HaveCount(1);
        end.Should().BeCloseTo(TimeSpan.FromSeconds(2), TimeSpan.FromMilliseconds(80));
        ReceivedStream.Packet[] sound = received.Sound;
        for (int i = 1; i < sound.Length; i++) (sound[i].Time - sound[i - 1].Time).Should().BeCloseTo(TimeSpan.FromMilliseconds(20), TimeSpan.FromMilliseconds(2));
    }

    [Fact]
    public async Task Start_encodes_nothing_while_nobody_watches()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 40);
        await using VideoFileStreamer streamer = Create(new[] { file });

        //Act - the viewer comes after the flash
        streamer.Start();
        await Task.Delay(700, TestContext.Current.CancellationToken);
        long encodedAlone = streamer.PicturesEncoded;
        StreamViewer viewer = Watch(streamer);
        await streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);
        ReceivedStream received = await viewer.FinishAsync();

        //Assert
        encodedAlone.Should().Be(0);
        streamer.PicturesEncoded.Should().BeGreaterThan(0);
        streamer.PicturesDropped.Should().Be(0);
        encoder.Flashes().Should().BeEmpty();
        received.Video.Should().NotBeEmpty();
    }

    [Fact]
    public async Task Start_reports_a_broken_file_and_goes_on_with_the_next()
    {
        //Arrange
        string good = TestFiles.Create(folder.File("good.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 20);
        string broken = folder.File("broken.webm");
        await File.WriteAllBytesAsync(broken, new byte[5000], TestContext.Current.CancellationToken);
        string missing = folder.File("missing.webm");
        await using VideoFileStreamer streamer = Create(new[] { good, broken, missing, good });
        List<string> failed = new List<string>();
        streamer.FileFailed += (_, e) =>
        {
            failed.Add(e.File);
            throw new InvalidOperationException("a bad handler");
        };
        StreamViewer viewer = Watch(streamer);

        //Act
        streamer.Start();
        await streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);
        await viewer.FinishAsync();

        //Assert
        failed.Should().Equal(broken, missing);
        streamer.State.Should().Be(VideoFileStreamerState.Ended);
        encoder.Flashes().Should().HaveCount(2);
    }

    [Fact]
    public async Task Start_fails_when_a_whole_round_fails()
    {
        //Arrange - the file disappears after it has been looked at
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 5);
        await using VideoFileStreamer streamer = Create(new[] { file }, o => o.Loop = true);
        File.Delete(file);

        //Act
        streamer.Start();
        Func<Task> completion = () => streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);

        //Assert
        await completion.Should().ThrowAsync<Exception>();
        streamer.State.Should().Be(VideoFileStreamerState.Failed);
        streamer.Error.Should().NotBeNull();
        streamer.Stream.IsCompleted.Should().BeTrue();
        Action start = streamer.Start;
        start.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public async Task Start_fails_when_the_encoder_fails()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 20);
        await using VideoFileStreamer streamer = Create(new[] { file });
        InvalidOperationException problem = new InvalidOperationException("no more");
        encoder.BeforeEncode = count =>
        {
            if (count == 5) throw problem;
        };
        StreamViewer viewer = Watch(streamer);

        //Act
        streamer.Start();
        await viewer.FinishAsync();
        await Until(() => streamer.State == VideoFileStreamerState.Failed);

        //Assert
        streamer.Error.Should().BeSameAs(problem);
    }

    [Fact]
    public async Task Dispose_may_be_called_from_an_event_and_more_than_once()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 5);
        VideoFileStreamer streamer = Create(new[] { file, folder.File("missing.webm") });
        streamer.FileFailed += (_, _) => streamer.Dispose();

        //Act
        streamer.Start();
        await streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);
        streamer.Dispose();
        Action start = streamer.Start;

        //Assert
        encoder.IsDisposed.Should().BeTrue();
        start.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void Constructor_checks_its_arguments()
    {
        //Arrange
        string file = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Pictures = 5);
        using OverlayCompositor overlay = new OverlayCompositor(VideoColorMatrix.Bt709);

        //Act
        Action noFile = () => new VideoFileStreamer((string)null, new VideoFileStreamerOptions());
        Action noOptions = () => new VideoFileStreamer(file, null);
        Action noEncoder = () => new VideoFileStreamer(file, new VideoFileStreamerOptions());
        Action noFiles = () => Create(Array.Empty<string>());
        Action missing = () => Create(new[] { folder.File("missing.webm") });
        Action onlyWidth = () => Create(new[] { file }, o => o.Width = 640);
        Action otherMatrix = () => Create(new[] { file }, o => o.Overlay = overlay);
        Action noResult = () => Create(new[] { file }, o => o.CreateEncoder = _ => null);

        //Assert
        noFile.Should().Throw<ArgumentNullException>();
        noOptions.Should().Throw<ArgumentNullException>();
        noEncoder.Should().Throw<ArgumentException>();
        noFiles.Should().Throw<ArgumentException>();
        missing.Should().Throw<IOException>();
        onlyWidth.Should().Throw<ArgumentException>();
        otherMatrix.Should().Throw<ArgumentException>();
        noResult.Should().Throw<InvalidOperationException>();
    }

    private VideoFileStreamer Create(IEnumerable<string> files, Action<VideoFileStreamerOptions> configure = null)
    {
        VideoFileStreamerOptions options = new VideoFileStreamerOptions
        {
            CreateEncoder = request => encoder = new RecordingEncoder(request),
        };
        configure?.Invoke(options);
        return new VideoFileStreamer(files, options);
    }

    private StreamViewer Watch(VideoFileStreamer streamer) =>
        new StreamViewer(streamer.Stream, TestContext.Current.CancellationToken);

    private async Task<ReceivedStream> StreamAsync(
        IEnumerable<string> files, Action<VideoFileStreamerOptions> configure = null)
    {
        await using VideoFileStreamer streamer = Create(files, configure);
        StreamViewer viewer = Watch(streamer);
        streamer.Start();
        await streamer.Completion.WaitAsync(Patience, TestContext.Current.CancellationToken);
        streamer.State.Should().Be(VideoFileStreamerState.Ended);
        return await viewer.FinishAsync();
    }

    private static async Task Until(Func<bool> condition)
    {
        using CancellationTokenSource limit = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        limit.CancelAfter(Patience);
        while (!condition()) await Task.Delay(5, limit.Token);
    }

    private static void AssertTimesGoForward(ReceivedStream received)
    {
        foreach (ReceivedStream.Packet[] track in new[] { received.Video, received.Sound })
        {
            track.Zip(track.Skip(1)).Should().OnlyContain(pair => pair.Second.Time > pair.First.Time);
        }
    }
}
