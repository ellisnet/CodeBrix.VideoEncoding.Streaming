using System;
using CodeBrix.VideoEncoding.Streaming.Files;
using CodeBrix.VideoEncoding.Streaming.Sound;
using CodeBrix.VideoPlayback.Authoring;
using CodeBrix.VideoPlayback.Frames;
using CodeBrix.VideoProcessing.Core.Media;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public sealed class MediaFileTests : IDisposable
{
    private readonly TestFolder folder = new TestFolder();
    private readonly PinnedFrameBufferPool pool = new PinnedFrameBufferPool();

    public void Dispose()
    {
        pool.Dispose();
        folder.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SkipToKeyFrame_goes_on_at_the_next_key_frame(bool hasAlpha)
    {
        //Arrange - a key frame every 15 pictures
        string path = TestFiles.Create(folder.File("a.cbvmaster"), VideoAuthoringFlavour.Master, o => o.HasAlpha = hasAlpha);
        using MediaFile file = new MediaFile(path, pool, 0);
        file.TryReadPicture(out VideoFrame first, out TimeSpan start, out _).Should().BeTrue();
        first.Dispose();

        //Act - decoding has already begun with some of the pictures that follow
        file.SkipToKeyFrame();
        bool found = file.TryReadPicture(out VideoFrame next, out TimeSpan time, out _);

        //Assert
        start.Should().Be(TimeSpan.Zero);
        found.Should().BeTrue();
        time.Should().BeCloseTo(TimeSpan.FromSeconds(0.5), TimeSpan.FromMilliseconds(1));
        next.HasAlpha.Should().Be(hasAlpha);
        next.Dispose();
    }

    [Theory]
    [InlineData(VideoAuthoringFlavour.WebMProfile, "a.webm", 48000)]
    [InlineData(VideoAuthoringFlavour.Bespoke, "a.cbv", 44100)]
    [InlineData(VideoAuthoringFlavour.Master, "a.cbvmaster", 44100)]
    public void ReadSound_gives_exactly_as_much_as_was_written(VideoAuthoringFlavour flavour, string name, int sampleRate)
    {
        //Arrange - one second
        string path = TestFiles.Create(folder.File(name), flavour, o => o.SampleRate = sampleRate);
        using MediaFile file = new MediaFile(path, pool, 48000);
        StereoBuffer sound = new StereoBuffer();

        //Act
        while (file.ReadSound(sound))
        {
        }

        //Assert
        sound.Count.Should().BeCloseTo(48000, 2);
        int start = 0;
        while (Math.Abs(sound.Content[2 * start]) < 0.15f) start++;
        ((double)start / 48000).Should().BeApproximately(0.4, 0.004);
    }

    [Fact]
    public void Probe_reads_size_rate_and_sound()
    {
        //Arrange
        string path = TestFiles.Create(folder.File("a.webm"), VideoAuthoringFlavour.WebMProfile, o => o.Rate = new FrameRate(30000, 1001));

        //Act
        FileProperties properties = MediaFile.Probe(path);

        //Assert
        properties.Should().Be(new FileProperties(96, 64, new FrameRate(30000, 1001), true));
    }

    [Theory]
    [InlineData(333333, 30, 1)]
    [InlineData(333667, 30000, 1001)]
    [InlineData(417083, 24000, 1001)]
    [InlineData(400000, 25, 1)]
    [InlineData(166833, 60000, 1001)]
    [InlineData(83333, 120, 1)]
    [InlineData(800000, 12500, 1000)]
    [InlineData(0, 30, 1)]
    public void RateOf_recognizes_the_usual_rates(long ticks, int numerator, int denominator)
    {
        MediaFile.RateOf(TimeSpan.FromTicks(ticks)).Should().Be(new FrameRate(numerator, denominator));
    }
}
