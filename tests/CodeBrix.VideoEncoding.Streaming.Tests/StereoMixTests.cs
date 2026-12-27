using System;
using CodeBrix.VideoEncoding.Streaming.Sound;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public class StereoMixTests
{
    [Fact]
    public void Mix_gives_one_channel_to_both_sides()
    {
        Mixed(1, false, 0).Should().Be((1f, 1f));
    }

    [Theory]
    [InlineData(3, false, 1)]
    [InlineData(3, true, 2)]
    [InlineData(6, false, 1)]
    [InlineData(6, true, 2)]
    public void Mix_puts_the_centre_in_the_middle(int channels, bool isFlac, int centre)
    {
        (float left, float right) = Mixed(channels, isFlac, centre);

        left.Should().BeGreaterThan(0.2f);
        right.Should().Be(left);
    }

    [Theory]
    [InlineData(6, false, 5)]
    [InlineData(6, true, 3)]
    [InlineData(8, false, 7)]
    [InlineData(8, true, 3)]
    public void Mix_leaves_out_the_low_frequency_channel(int channels, bool isFlac, int low)
    {
        Mixed(channels, isFlac, low).Should().Be((0f, 0f));
    }

    [Fact]
    public void Mix_never_gets_louder_than_its_input()
    {
        for (int channels = 1; channels <= 8; channels++)
        {
            foreach (bool isFlac in new[] { false, true })
            {
                float[] source = new float[channels];
                source.AsSpan().Fill(1);
                float[] stereo = new float[2];

                new StereoMix(channels, isFlac).Mix(source, stereo);

                stereo[0].Should().BeApproximately(1, 0.0001f);
                stereo[1].Should().BeApproximately(1, 0.0001f);
            }
        }
    }

    private static (float Left, float Right) Mixed(int channels, bool isFlac, int loud)
    {
        float[] source = new float[channels];
        source[loud] = 1;
        float[] stereo = new float[2];
        new StereoMix(channels, isFlac).Mix(source, stereo);
        return (stereo[0], stereo[1]);
    }
}
