using System;
using System.Linq;
using System.Runtime.InteropServices;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoPlayback.Processing;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public class PlaneResizerTests
{
    [Theory]
    [InlineData(192, 108, 128, 72)]
    [InlineData(101, 57, 33, 99)]
    [InlineData(64, 48, 201, 151)]
    [InlineData(300, 20, 16, 16)]
    [InlineData(2, 2, 40, 30)]
    [InlineData(90, 1, 45, 2)]
    public void Resize_agrees_with_the_scaler_used_for_playback(int sourceWidth, int sourceHeight, int width, int height)
    {
        //Arrange - noise that stays away from the limits, because the other one also cuts off between its two passes
        Random random = new Random(11);
        byte[] bytes = Enumerable.Range(0, sourceWidth * sourceHeight).Select(_ => (byte)random.Next(90, 166)).ToArray();
        ushort[] words = bytes.Select(b => (ushort)((b << 2) | 1)).ToArray();
        PlaneScaler reference = new PlaneScaler(
            sourceWidth, sourceHeight, width, height, PlaneScaler.ChooseDefault(sourceWidth, sourceHeight, width, height));
        PlaneResizer resizer = new PlaneResizer(sourceWidth, sourceHeight, width, height);
        byte[] expected = new byte[width * height];
        byte[] actual = new byte[width * height];
        ushort[] expectedWords = new ushort[width * height];
        ushort[] actualWords = new ushort[width * height];
        reference.Scale(bytes, sourceWidth, expected, width, 1, 1, 255);
        reference.Scale(MemoryMarshal.AsBytes<ushort>(words), sourceWidth * 2, MemoryMarshal.AsBytes(expectedWords.AsSpan()), width * 2, 2, 1, 1023);

        //Act
        resizer.Resize<byte>(bytes, sourceWidth, actual, 255);
        resizer.Resize<ushort>(MemoryMarshal.AsBytes<ushort>(words), sourceWidth * 2, MemoryMarshal.AsBytes(actualWords.AsSpan()), 1023);

        //Assert
        bool isMixed = (width < sourceWidth) != (height < sourceHeight);
        if (!isMixed)
        {
            expected.Zip(actual).Max(pair => Math.Abs(pair.First - pair.Second)).Should().BeLessThanOrEqualTo(1);
            expectedWords.Zip(actualWords).Max(pair => Math.Abs(pair.First - pair.Second)).Should().BeLessThanOrEqualTo(3);
        }

        actual.Average(b => b).Should().BeApproximately(expected.Average(b => b), 3);
    }

    [Fact]
    public void Resize_keeps_a_plain_plane_plain()
    {
        //Arrange
        byte[] source = new byte[50 * 40];
        source.AsSpan().Fill(200);
        byte[] target = new byte[33 * 77];

        //Act
        new PlaneResizer(50, 40, 33, 77).Resize<byte>(source, 50, target, 255);

        //Assert
        target.Should().OnlyContain(sample => sample == 200);
    }
}
