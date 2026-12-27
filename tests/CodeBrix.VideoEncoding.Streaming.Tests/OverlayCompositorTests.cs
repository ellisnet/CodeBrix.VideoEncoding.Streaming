using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CodeBrix.VideoProcessing.Core.Frames;
using CodeBrix.VideoProcessing.Core.Media;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

public class OverlayCompositorTests
{
    [Theory]
    [InlineData(255, 0, 0)]
    [InlineData(0, 255, 0)]
    [InlineData(0, 0, 255)]
    [InlineData(255, 255, 255)]
    [InlineData(0, 0, 0)]
    [InlineData(37, 190, 111)]
    public void Compose_gives_the_right_colours_for_both_matrices(byte r, byte g, byte b)
    {
        foreach (VideoColorMatrix matrix in new[] { VideoColorMatrix.Bt601, VideoColorMatrix.Bt709 })
        {
            //Arrange
            using OverlayCompositor overlay = new OverlayCompositor(matrix);
            overlay.AddLayer().Update(TestPicture.Bitmap(100, 20, r, g, b, 255), 100, 20);
            TestPicture picture = new TestPicture(100, 20);
            (double y, double u, double v) = RgbReference.ToLimited(r, g, b, matrix == VideoColorMatrix.Bt709);

            //Act
            picture.Compose(overlay);

            //Assert
            ((double)picture.LumaAt(50, 10)).Should().BeApproximately(y, 1.5);
            ((double)picture.ChromaAt(25, 5).U).Should().BeApproximately(u, 1.5);
            ((double)picture.ChromaAt(25, 5).V).Should().BeApproximately(v, 1.5);
        }
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(0.6f)]
    public void Compose_blends_every_pixel_like_the_textbook_formula(float opacity)
    {
        //Arrange - an odd size and an odd position, so that vectors, tails and chroma cells are all covered
        const int Width = 131;
        const int Height = 67;
        const int X = 3;
        const int Y = 5;
        Random random = new Random(7);
        byte[] rgba = new byte[Width * Height * 4];
        random.NextBytes(rgba);
        for (int i = 3; i < rgba.Length; i += 4)
        {
            if (random.Next(3) == 0) rgba[i] = (byte)(random.Next(2) * 255);
        }

        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.Update(rgba, Width, Height);
        layer.MoveTo(X, Y);
        layer.Opacity = opacity;
        TestPicture picture = new TestPicture(160, 90, 90, 100, 150);

        //Act
        picture.Compose(overlay);

        //Assert
        (double Y, double U, double V, double A) Pixel(int px, int py)
        {
            int bx = px - X;
            int by = py - Y;
            if (bx < 0 || by < 0 || bx >= Width || by >= Height) return default;
            int at = ((by * Width) + bx) * 4;
            (double y, double u, double v) = RgbReference.ToLimited(rgba[at], rgba[at + 1], rgba[at + 2]);
            return (y, u, v, rgba[at + 3] / 255.0 * opacity);
        }

        double worstLuma = 0;
        double worstChroma = 0;
        for (int py = 0; py < 90; py++)
        {
            for (int px = 0; px < 160; px++)
            {
                (double y, _, _, double a) = Pixel(px, py);
                worstLuma = Math.Max(worstLuma, Math.Abs(picture.LumaAt(px, py) - ((90 * (1 - a)) + (y * a))));
            }
        }

        for (int cy = 0; cy < 45; cy++)
        {
            for (int cx = 0; cx < 80; cx++)
            {
                var cell = new[] { Pixel(2 * cx, 2 * cy), Pixel((2 * cx) + 1, 2 * cy), Pixel(2 * cx, (2 * cy) + 1), Pixel((2 * cx) + 1, (2 * cy) + 1) };
                double a = cell.Average(p => p.A);
                worstChroma = Math.Max(worstChroma, Math.Abs(picture.ChromaAt(cx, cy).U - ((100 * (1 - a)) + cell.Average(p => p.U * p.A))));
                worstChroma = Math.Max(worstChroma, Math.Abs(picture.ChromaAt(cx, cy).V - ((150 * (1 - a)) + cell.Average(p => p.V * p.A))));
            }
        }

        worstLuma.Should().BeLessThan(2.5);
        worstChroma.Should().BeLessThan(3);
        picture.IsBorderIntact().Should().BeTrue();
    }

    [Fact]
    public void Compose_never_overflows_with_the_brightest_bitmap_over_the_brightest_picture()
    {
        //Arrange - every alpha there is, with colours that have the largest samples
        byte[] rgba = new byte[256 * 6 * 4];
        byte[][] colors = { new byte[] { 255, 255, 255 }, new byte[] { 0, 0, 255 }, new byte[] { 255, 0, 0 } };
        for (int i = 0; i < 256 * 6; i++)
        {
            colors[i / 256 / 2].CopyTo(rgba, i * 4);
            rgba[(i * 4) + 3] = (byte)i;
        }

        foreach (float opacity in new[] { 1f, 0.99f, 0.5f, 0.01f })
        {
            for (int position = 0; position < 4; position++)
            {
                using OverlayCompositor overlay = new OverlayCompositor();
                OverlayLayer layer = overlay.AddLayer();
                layer.Update(rgba, 256, 6);
                layer.MoveTo(position & 1, position >> 1);
                layer.Opacity = opacity;
                TestPicture picture = new TestPicture(258, 8, 255, 255, 255);

                //Act
                picture.Compose(overlay);

                //Assert - blue has the smallest luma, 41, and red the smallest U, 90; an overflow would give much less
                Enumerable.Range(0, 258 * 8).Min(i => picture.LumaAt(i % 258, i / 258)).Should().BeGreaterThan(39);
                Enumerable.Range(0, 129 * 2).Min(i => picture.ChromaAt(i % 129, i / 129).U).Should().BeGreaterThan(88);
            }
        }
    }

    [Theory]
    [InlineData(-37, -11)]
    [InlineData(90, 45)]
    [InlineData(99, 59)]
    [InlineData(-49, 59)]
    [InlineData(-50, -50)]
    [InlineData(100, 0)]
    [InlineData(int.MinValue, int.MaxValue)]
    [InlineData(int.MaxValue, int.MinValue)]
    public void Compose_draws_only_what_lies_inside_the_picture(int x, int y)
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.Update(TestPicture.Bitmap(50, 50, 255, 255, 255, 255), 50, 50);
        layer.MoveTo(x, y);
        TestPicture picture = new TestPicture(101, 61, 60);

        //Act
        picture.Compose(overlay);

        //Assert
        for (int row = 0; row < 61; row++)
        {
            for (int column = 0; column < 101; column++)
            {
                bool isInside = column >= x && row >= y && column < (long)x + 50 && row < (long)y + 50;
                if (picture.LumaAt(column, row) != (isInside ? 235 : 60)) Assert.Fail($"The pixel at {column}, {row} is {picture.LumaAt(column, row)}.");
            }
        }

        picture.IsBorderIntact().Should().BeTrue();
    }

    [Fact]
    public void Compose_does_not_let_the_colour_of_transparent_pixels_bleed_into_edges()
    {
        //Arrange - bright green everywhere, but only one grey pixel can be seen
        byte[] rgba = TestPicture.Bitmap(8, 8, 0, 255, 0, 0);
        new byte[] { 128, 128, 128, 255 }.CopyTo(rgba, ((3 * 8) + 3) * 4);
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.Update(rgba, 8, 8);

        for (int position = 0; position < 4; position++)
        {
            layer.MoveTo(position & 1, position >> 1);
            TestPicture picture = new TestPicture(16, 16);

            //Act
            picture.Compose(overlay);

            //Assert
            Enumerable.Range(0, 64).Should().OnlyContain(i =>
                Math.Abs(picture.ChromaAt(i % 8, i / 8).U - 128) <= 1 && Math.Abs(picture.ChromaAt(i % 8, i / 8).V - 128) <= 1);
        }
    }

    [Fact]
    public void Compose_puts_higher_layers_on_top()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer white = overlay.AddLayer();
        OverlayLayer black = overlay.AddLayer();
        white.Update(TestPicture.Bitmap(8, 8, 255, 255, 255, 255), 8, 8);
        black.Update(TestPicture.Bitmap(8, 8, 0, 0, 0, 255), 8, 8);

        //Act
        TestPicture first = new TestPicture(8, 8);
        first.Compose(overlay);
        white.Order = 1;
        TestPicture second = new TestPicture(8, 8);
        second.Compose(overlay);

        //Assert
        first.LumaAt(4, 4).Should().Be(16);
        second.LumaAt(4, 4).Should().Be(235);
        overlay.Layers.Should().Equal(black, white);
    }

    [Fact]
    public void Compose_returns_the_same_frame_when_there_is_nothing_to_draw()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.Update(TestPicture.Bitmap(8, 8, 255, 255, 255, 0), 8, 8);
        VideoFrameData frame = TestPicture.Frame(16, 16);

        //Act
        VideoFrameData transparent = overlay.Compose(frame, TimeSpan.Zero);
        layer.Update(TestPicture.Bitmap(8, 8, 255, 255, 255, 255), 8, 8);
        layer.IsVisible = false;
        VideoFrameData hidden = overlay.Compose(frame, TimeSpan.Zero);
        layer.IsVisible = true;
        layer.Opacity = 0;
        VideoFrameData faded = overlay.Compose(frame, TimeSpan.Zero);

        //Assert
        transparent.Y.Data.Equals(frame.Y.Data).Should().BeTrue();
        hidden.Y.Data.Equals(frame.Y.Data).Should().BeTrue();
        faded.Y.Data.Equals(frame.Y.Data).Should().BeTrue();
    }

    [Fact]
    public void Compose_leaves_the_frame_it_was_given_unchanged()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        overlay.AddLayer().Update(TestPicture.Bitmap(9, 9, 255, 255, 255, 255), 9, 9);
        VideoFrameData frame = TestPicture.Frame(17, 15);

        //Act
        VideoFrameData composed = overlay.Compose(frame, TimeSpan.Zero);

        //Assert
        frame.Y.Data.Span[0].Should().Be(60);
        composed.Y.Data.Span[0].Should().Be(235);
        composed.Width.Should().Be(17);
        composed.Height.Should().Be(15);
        composed.Timestamp.Should().Be(frame.Timestamp);
        composed.FrameIndex.Should().Be(42);
    }

    [Fact]
    public void Compose_allocates_nothing_after_the_first_pictures()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        byte[] rgba = TestPicture.Bitmap(64, 32, 200, 100, 50, 128);
        VideoFrameData frame = TestPicture.Frame(128, 72);
        void Run(int pictures)
        {
            for (int i = 0; i < pictures; i++)
            {
                layer.Update(rgba, 64, 32);
                layer.X = i % 5;
                overlay.Compose(frame, TimeSpan.Zero);
            }
        }

        Run(50);
        long before = GC.GetAllocatedBytesForCurrentThread();

        //Act
        Run(100);

        //Assert
        (GC.GetAllocatedBytesForCurrentThread() - before).Should().BeLessThan(1024);
    }

    [Fact]
    public async Task Compose_never_shows_parts_of_two_bitmaps()
    {
        //Arrange - two threads that swap plain bitmaps of different sizes as fast as they can
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.Update(TestPicture.Bitmap(200, 100, 0, 0, 0, 255), 200, 100);
        using CancellationTokenSource stop = new CancellationTokenSource();
        Task[] writers = Enumerable.Range(0, 2).Select(n => Task.Run(() =>
        {
            byte[] bitmap = TestPicture.Bitmap(200, 100 + (n * 20), (byte)(n * 255), (byte)(n * 255), (byte)(n * 255), 255);
            while (!stop.IsCancellationRequested) layer.Update(bitmap, 200, 100 + (n * 20));
        }, TestContext.Current.CancellationToken)).ToArray();

        //Act
        int mixed = 0;
        for (int i = 0; i < 2000; i++)
        {
            TestPicture picture = new TestPicture(200, 100);
            picture.Compose(overlay);
            byte first = picture.LumaAt(0, 0);
            if (picture.LumaAt(199, 50) != first || picture.LumaAt(100, 99) != first) mixed++;
        }

        stop.Cancel();
        await Task.WhenAll(writers);

        //Assert
        mixed.Should().Be(0);
    }

    [Fact]
    public void Compose_refuses_pictures_that_are_not_8_bit_I420()
    {
        //Arrange
        using OverlayCompositor overlay = new OverlayCompositor();
        byte[] plane = new byte[16 * 16 * 2];
        VideoFrameData deep = VideoFrameData.CreateI420(
            16, 16, VideoPlane.FromArray(plane, 32, 16), VideoPlane.FromArray(plane, 16, 8), VideoPlane.FromArray(plane, 16, 8),
            TimeSpan.Zero, 0, default, 10);

        //Act
        Action empty = () => overlay.Compose(default, TimeSpan.Zero);
        Action tooDeep = () => overlay.Compose(deep, TimeSpan.Zero);
        Action tooShort = () => overlay.Compose(new byte[255], 16, new byte[64], 8, new byte[64], 8, 16, 16, TimeSpan.Zero);
        Action narrowStride = () => overlay.Compose(new byte[256], 15, new byte[64], 8, new byte[64], 8, 16, 16, TimeSpan.Zero);

        //Assert
        empty.Should().Throw<ArgumentException>();
        tooDeep.Should().Throw<ArgumentException>();
        tooShort.Should().Throw<ArgumentException>();
        narrowStride.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Constructor_refuses_other_matrices()
    {
        //Act
        Action create = () => new OverlayCompositor(VideoColorMatrix.Bt2020NonConstant);

        //Assert
        create.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Dispose_removes_the_layers_and_passes_pictures_through()
    {
        //Arrange
        OverlayCompositor overlay = new OverlayCompositor();
        overlay.AddLayer().Update(TestPicture.Bitmap(8, 8, 255, 255, 255, 255), 8, 8);

        //Act
        overlay.Dispose();
        TestPicture picture = new TestPicture(8, 8);
        picture.Compose(overlay);
        Action add = () => overlay.AddLayer();

        //Assert
        picture.LumaAt(0, 0).Should().Be(60);
        add.Should().Throw<ObjectDisposedException>();
    }
}
