using System;
using System.Threading;
using SilverAssertions;
using Xunit;

namespace CodeBrix.VideoEncoding.Streaming.Drawing.Tests;

/// <summary>The same expectations for the banner of every Drawing package.</summary>
public class DrawnOverlayTests
{
    private const int Width = 400;
    private const int Height = 120;
    private const int Left = 31;
    private const int Top = 45;
    private const byte Grey = 90;
    private const double Tolerance = 3;

    [Theory]
    [InlineData(0)]
    [InlineData(1.5)]
    [InlineData(3)]
    public void Update_shows_what_was_drawn(double seconds)
    {
        //Arrange
        DrawingPackage.SkipIfUnavailable();
        TimeSpan time = TimeSpan.FromSeconds(seconds);
        using AnimatedBanner banner = new AnimatedBanner();
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.MoveTo(Left, Top);
        byte[] rgba = new byte[AnimatedBanner.Width * AnimatedBanner.Height * 4];

        //Act
        banner.Draw(rgba, AnimatedBanner.Width, AnimatedBanner.Height, time);
        layer.Update(rgba, AnimatedBanner.Width, AnimatedBanner.Height);
        Picture picture = Compose(overlay, time);

        //Assert
        AssertBanner(picture, time);
    }

    [Fact]
    public void Animate_shows_what_the_callback_draws()
    {
        //Arrange
        DrawingPackage.SkipIfUnavailable();
        TimeSpan time = TimeSpan.FromSeconds(2);
        using AnimatedBanner banner = new AnimatedBanner();
        using OverlayCompositor overlay = new OverlayCompositor();
        OverlayLayer layer = overlay.AddLayer();
        layer.MoveTo(Left, Top);
        layer.Animate(AnimatedBanner.Width, AnimatedBanner.Height, banner.Draw);

        //Act
        Compose(overlay, time);
        bool isDrawn = SpinWait.SpinUntil(() => layer.Width > 0 || layer.LastDrawError != null, TimeSpan.FromSeconds(30));
        Picture picture = Compose(overlay, time);

        //Assert
        layer.LastDrawError.Should().BeNull();
        isDrawn.Should().BeTrue();
        AssertBanner(picture, time);

        // The callback must have ended before what it draws with is disposed.
        layer.Clear();
    }

    private static void AssertBanner(Picture picture, TimeSpan time)
    {
        int ball = AnimatedBanner.BallCentre(time);
        int middle = AnimatedBanner.Height / 2;
        double alpha = AnimatedBanner.Panel.A / 255.0;

        // The empty border of the banner and everything beside it.
        AssertColor(picture, 4, 4, 0, default);
        AssertColor(picture, -20, middle, 0, default);
        AssertColor(picture, 4, middle, 0, default);

        // The panel left and right of the ball, and near its corners.
        (byte, byte, byte) panel = (AnimatedBanner.Panel.R, AnimatedBanner.Panel.G, AnimatedBanner.Panel.B);
        AssertColor(picture, 14, 9, alpha, panel);
        AssertColor(picture, ball - 18, middle, alpha, panel);
        AssertColor(picture, ball + 18, middle, alpha, panel);
        AssertColor(picture, AnimatedBanner.Width - 15, AnimatedBanner.Height - 10, alpha, panel);

        // The ball covers the panel.
        AssertColor(picture, ball, middle, 1, AnimatedBanner.Ball);
        AssertColor(picture, ball - 7, middle, 1, AnimatedBanner.Ball);
        AssertColor(picture, ball + 7, middle, 1, AnimatedBanner.Ball);
    }

    // Compares one place of the banner with the colour it should have over the grey picture.
    private static void AssertColor(Picture picture, int x, int y, double alpha, (byte R, byte G, byte B) color)
    {
        double red = color.R / 255.0;
        double green = color.G / 255.0;
        double blue = color.B / 255.0;
        double luma = (0.299 * red) + (0.587 * green) + (0.114 * blue);
        double cb = (blue - luma) / 1.772;
        double cr = (red - luma) / 1.402;
        int column = Left + x;
        int row = Top + y;
        int chroma = ((row / 2) * (Width / 2)) + (column / 2);

        ((double)picture.Y[(row * Width) + column]).Should().BeApproximately((Grey * (1 - alpha)) + ((16 + (219 * luma)) * alpha), Tolerance);
        ((double)picture.U[chroma]).Should().BeApproximately(128 + (224 * cb * alpha), Tolerance);
        ((double)picture.V[chroma]).Should().BeApproximately(128 + (224 * cr * alpha), Tolerance);
    }

    private static Picture Compose(OverlayCompositor overlay, TimeSpan time)
    {
        Picture picture = new Picture(new byte[Width * Height], new byte[Width * Height / 4], new byte[Width * Height / 4]);
        picture.Y.AsSpan().Fill(Grey);
        picture.U.AsSpan().Fill(128);
        picture.V.AsSpan().Fill(128);
        overlay.Compose(picture.Y, Width, picture.U, Width / 2, picture.V, Width / 2, Width, Height, time);
        return picture;
    }

    private sealed record Picture(byte[] Y, byte[] U, byte[] V);
}
