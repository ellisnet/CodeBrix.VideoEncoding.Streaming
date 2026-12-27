using System;
using CodeBrix.VideoEncoding.Streaming.Sound;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public class StereoResamplerTests
{
    [Theory]
    [InlineData(8000)]
    [InlineData(11025)]
    [InlineData(22050)]
    [InlineData(32000)]
    [InlineData(44100)]
    [InlineData(44056)]
    [InlineData(88200)]
    [InlineData(96000)]
    [InlineData(192000)]
    public void Process_keeps_a_tone_in_place_and_the_length_exact(int fromRate)
    {
        //Arrange - half a second in pieces of uneven length
        const int ToRate = 48000;
        int length = fromRate / 2;
        StereoResampler resampler = new StereoResampler(fromRate, ToRate);
        StereoBuffer output = new StereoBuffer();

        //Act
        for (int done = 0, piece = 1; done < length; piece = ((piece * 7) % 1500) + 1)
        {
            int count = Math.Min(piece, length - done);
            float[] input = new float[count * 2];
            for (int i = 0; i < count; i++)
            {
                input[2 * i] = Tone(done + i, fromRate);
                input[(2 * i) + 1] = -input[2 * i];
            }

            resampler.Process(input, output);
            done += count;
        }

        resampler.Finish(output);

        //Assert
        ((long)output.Count).Should().Be((((long)length * ToRate) + fromRate - 1) / fromRate);
        double worst = 0;
        for (int i = 500; i < output.Count - 500; i++)
        {
            worst = Math.Max(worst, Math.Abs(output.Content[2 * i] - Tone(i, ToRate)));
            worst = Math.Max(worst, Math.Abs(output.Content[(2 * i) + 1] + Tone(i, ToRate)));
        }

        worst.Should().BeLessThan(0.002);
    }

    [Fact]
    public void Process_removes_what_the_lower_rate_cannot_hold()
    {
        //Arrange - 30 kHz would come out as 18 kHz
        StereoResampler resampler = new StereoResampler(96000, 48000);
        StereoBuffer output = new StereoBuffer();
        float[] input = new float[96000];
        for (int i = 0; i < 48000; i++) input[2 * i] = (float)Math.Sin(2 * Math.PI * 30000 * i / 96000);

        //Act
        resampler.Process(input, output);

        //Assert
        float loudest = 0;
        for (int i = 500; i < output.Count; i++) loudest = Math.Max(loudest, Math.Abs(output.Content[2 * i]));
        loudest.Should().BeLessThan(0.001f);
    }

    private static float Tone(long sample, int rate) => (float)(0.5 * Math.Sin(2 * Math.PI * 1000 * sample / rate));
}
