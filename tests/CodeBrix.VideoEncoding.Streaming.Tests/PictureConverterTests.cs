using System;
using CodeBrix.VideoEncoding.Streaming.Pictures;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public class PictureConverterTests
{
    private static readonly YuvFormat Bt601 = new YuvFormat(0.299, 0.114, false, 8);

    [Theory]
    [InlineData(VideoPixelLayout.I420, 8, VideoMatrixCoefficients.Smpte170M, VideoColorRange.Limited)]
    [InlineData(VideoPixelLayout.I420, 8, VideoMatrixCoefficients.Bt709, VideoColorRange.Limited)]
    [InlineData(VideoPixelLayout.I420, 8, VideoMatrixCoefficients.Bt709, VideoColorRange.Full)]
    [InlineData(VideoPixelLayout.I420, 10, VideoMatrixCoefficients.Smpte170M, VideoColorRange.Limited)]
    [InlineData(VideoPixelLayout.I420, 10, VideoMatrixCoefficients.Bt709, VideoColorRange.Limited)]
    [InlineData(VideoPixelLayout.I420, 12, VideoMatrixCoefficients.Bt2020NonConstantLuminance, VideoColorRange.Limited)]
    [InlineData(VideoPixelLayout.I422, 8, VideoMatrixCoefficients.Bt709, VideoColorRange.Limited)]
    [InlineData(VideoPixelLayout.I422, 10, VideoMatrixCoefficients.Bt709, VideoColorRange.Full)]
    [InlineData(VideoPixelLayout.I444, 8, VideoMatrixCoefficients.Smpte170M, VideoColorRange.Limited)]
    [InlineData(VideoPixelLayout.I444, 12, VideoMatrixCoefficients.Bt709, VideoColorRange.Full)]
    public void Convert_gives_the_same_colours_from_every_format(
        VideoPixelLayout layout, int bitDepth, VideoMatrixCoefficients matrix, VideoColorRange range)
    {
        foreach ((int width, int height) in new[] { (163, 91), (128, 72), (240, 134) })
        {
            //Arrange - soft gradients in all three colours
            using PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
            using VideoFrame frame = DecodedPicture.Create(pool, 163, 91, layout, bitDepth, matrix, range, Gradient);
            PictureConverter converter = new PictureConverter(width, height, Bt601, 0, 0, 0);
            StreamPicture picture = new StreamPicture(width, height);

            //Act
            converter.Convert(frame, picture);

            //Assert - the outermost pixels are left out, where scaling cannot know how the gradient goes on
            (double luma, double chroma) = WorstErrors(picture, new PictureBox(0, 0, width, height), Gradient);
            luma.Should().BeLessThan(2.6);
            chroma.Should().BeLessThan(2.6);
        }
    }

    [Fact]
    public void Convert_copies_what_already_fits()
    {
        //Arrange
        using PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
        Random random = new Random(3);
        using VideoFrame frame = DecodedPicture.Create(
            pool, 77, 45, VideoPixelLayout.I420, 8, VideoMatrixCoefficients.Smpte170M, VideoColorRange.Limited,
            (_, _) => (random.NextDouble(), random.NextDouble(), random.NextDouble()));
        StreamPicture picture = new StreamPicture(77, 45);

        //Act
        new PictureConverter(77, 45, Bt601, 0, 0, 0).Convert(frame, picture);

        //Assert
        for (int row = 0; row < 45; row++) picture.Y.AsSpan(row * 77, 77).SequenceEqual(frame.Y.GetRowBytes(row)).Should().BeTrue();
        for (int row = 0; row < 23; row++) picture.V.AsSpan(row * 39, 39).SequenceEqual(frame.V.GetRowBytes(row)).Should().BeTrue();
    }

    [Fact]
    public void Convert_centres_a_picture_with_other_proportions_on_the_background()
    {
        //Arrange
        using PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
        using VideoFrame frame = DecodedPicture.Create(
            pool, 100, 100, VideoPixelLayout.I420, 8, VideoMatrixCoefficients.Bt709, VideoColorRange.Limited, (_, _) => (1, 1, 1));
        StreamPicture picture = new StreamPicture(200, 100);
        (double y, double u, double v) = RgbReference.ToLimited(255, 0, 0);

        //Act
        new PictureConverter(200, 100, Bt601, 255, 0, 0).Convert(frame, picture);

        //Assert
        foreach (int column in new[] { 0, 49, 150, 199 })
        {
            ((double)picture.Y[(50 * 200) + column]).Should().BeApproximately(y, 1);
            ((double)picture.U[(25 * 100) + (column / 2)]).Should().BeApproximately(u, 1);
            ((double)picture.V[(25 * 100) + (column / 2)]).Should().BeApproximately(v, 1);
        }

        foreach (int column in new[] { 50, 149 })
        {
            picture.Y[(50 * 200) + column].Should().Be(235);
            picture.U[(25 * 100) + (column / 2)].Should().Be(128);
        }
    }

    [Theory]
    [InlineData(8, false, 160, 90)]
    [InlineData(8, true, 160, 90)]
    [InlineData(10, false, 160, 90)]
    [InlineData(10, true, 80, 45)]
    [InlineData(8, false, 80, 45)]
    public void Convert_puts_transparent_pictures_over_the_background(int bitDepth, bool premultiplied, int width, int height)
    {
        //Arrange - a soft edge in the middle; what is transparent has a glaring colour that must not be seen
        using PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
        static double Alpha(double x, double y) => Math.Clamp((x - 0.3) / 0.4, 0, 1);
        static (double, double, double) Color(double x, double y) => Alpha(x, y) == 0 ? (0, 1, 0) : (0.8, 0.3, 0.5);
        static (double, double, double) Expected(double x, double y)
        {
            double a = Alpha(x, y);
            return ((0.8 * a) + (0.2 * (1 - a)), (0.3 * a) + (0.4 * (1 - a)), (0.5 * a) + (0.8 * (1 - a)));
        }

        using VideoFrame frame = DecodedPicture.Create(
            pool, 160, 90, VideoPixelLayout.I420, bitDepth, VideoMatrixCoefficients.Bt709, VideoColorRange.Limited, Color, premultiplied, Alpha);
        StreamPicture picture = new StreamPicture(width, height);

        //Act
        new PictureConverter(width, height, Bt601, 51, 102, 204).Convert(frame, picture);

        //Assert
        (double luma, double chroma) = WorstErrors(picture, new PictureBox(0, 0, width, height), Expected);
        luma.Should().BeLessThan(3);
        chroma.Should().BeLessThan(3);
    }

    [Fact]
    public void Convert_gives_grey_pictures_no_colour()
    {
        //Arrange
        using PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
        using VideoFrame frame = DecodedPicture.Create(
            pool, 64, 64, VideoPixelLayout.Gray, 10, VideoMatrixCoefficients.Bt709, VideoColorRange.Full, (_, _) => (0.5, 0.5, 0.5));
        StreamPicture picture = new StreamPicture(64, 64);

        //Act
        new PictureConverter(64, 64, Bt601, 0, 0, 0).Convert(frame, picture);

        //Assert
        ((double)picture.Y[2000]).Should().BeApproximately(125.5, 1);
        picture.U.Should().OnlyContain(sample => sample == 128);
    }

    [Fact]
    public void Convert_refuses_matrices_it_does_not_know()
    {
        //Arrange
        using PinnedFrameBufferPool pool = new PinnedFrameBufferPool();
        using VideoFrame frame = DecodedPicture.Create(
            pool, 64, 64, VideoPixelLayout.I444, 8, VideoMatrixCoefficients.Identity, VideoColorRange.Full, (_, _) => (0.5, 0.5, 0.5));

        //Act
        Action convert = () => new PictureConverter(64, 64, Bt601, 0, 0, 0).Convert(frame, new StreamPicture(64, 64));

        //Assert
        convert.Should().Throw<NotSupportedException>();
    }

    [Theory]
    [InlineData(1920, 1080, 1280, 720, 0, 0, 1280, 720)]
    [InlineData(1440, 1080, 1280, 720, 160, 0, 960, 720)]
    [InlineData(1080, 1920, 1280, 720, 438, 0, 404, 720)]
    [InlineData(853, 480, 1280, 720, 0, 0, 1280, 720)]
    [InlineData(1921, 1081, 1921, 1081, 0, 0, 1921, 1081)]
    [InlineData(10000, 10, 100, 100, 0, 48, 100, 2)]
    public void Fit_keeps_the_proportions(int pictureWidth, int pictureHeight, int width, int height, int left, int top, int boxWidth, int boxHeight)
    {
        PictureBox.Fit(pictureWidth, pictureHeight, width, height).Should().Be(new PictureBox(left, top, boxWidth, boxHeight));
    }

    private static (double Red, double Green, double Blue) Gradient(double x, double y) => (x, y, 1 - (0.5 * (x + y)));

    private static (double Luma, double Chroma) WorstErrors(StreamPicture picture, PictureBox box, DecodedPicture.Paint paint)
    {
        double luma = 0;
        double chroma = 0;
        for (int row = 3; row < box.Height - 3; row++)
        {
            for (int column = 3; column < box.Width - 3; column++)
            {
                (double r, double g, double b) = paint((column + 0.5) / box.Width, (row + 0.5) / box.Height);
                luma = Math.Max(luma, Math.Abs(picture.Y[(row * picture.Width) + column] - RgbReference.ToLimited(r * 255, g * 255, b * 255).Y));
            }
        }

        for (int row = 2; row < box.ChromaHeight - 2; row++)
        {
            for (int column = 2; column < box.ChromaWidth - 2; column++)
            {
                (double r, double g, double b) = paint((column + 0.5) / box.ChromaWidth, (row + 0.5) / box.ChromaHeight);
                (_, double u, double v) = RgbReference.ToLimited(r * 255, g * 255, b * 255);
                int at = (row * picture.ChromaWidth) + column;
                chroma = Math.Max(chroma, Math.Max(Math.Abs(picture.U[at] - u), Math.Abs(picture.V[at] - v)));
            }
        }

        return (luma, chroma);
    }
}
