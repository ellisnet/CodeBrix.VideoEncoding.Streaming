using System;
using CodeBrix.Imaging;
using CodeBrix.Imaging.Drawing;
using CodeBrix.Imaging.Drawing.Models;

namespace CodeBrix.VideoEncoding.Streaming.Drawing.Tests;

/// <summary>A translucent panel with a ball that rolls to the right, drawn with whichever Drawing package the project has.</summary>
internal sealed class AnimatedBanner : IDisposable
{
    public const int Width = 320;
    public const int Height = 60;
    public const int BallRadius = 12;

    public static readonly (byte R, byte G, byte B, byte A) Panel = (20, 60, 160, 128);
    public static readonly (byte R, byte G, byte B) Ball = (250, 200, 30);

    private DrawingSession session;
    private DrawingLayer layer;

    /// <summary>Where the ball's middle is at a time.</summary>
    public static int BallCentre(TimeSpan time) => 40 + (int)Math.Round(time.TotalSeconds * 60);

    /// <summary>Draws a frame; made to be given to <see cref="OverlayLayer.Animate" />.</summary>
    public void Draw(Span<byte> rgba, int width, int height, TimeSpan time)
    {
        // Created here, so that everything happens on the thread that draws.
        if (session == null)
        {
            session = new DrawingSession(new DrawingSessionOptions { CalibrationSize = new Size(Width, Height), LayerOpacity = 255 });
            layer = session.AddLayer("Banner", Color.White);
        }

        layer.Clear();
        session.DrawRectangle(10, 5, Width - 20, Height - 10, filled: true, color: Color.FromRgba(Panel.R, Panel.G, Panel.B, Panel.A));
        session.DrawCircle(BallCentre(time), Height / 2, BallRadius, filled: true, color: Color.FromRgb(Ball.R, Ball.G, Ball.B));

        // With the background, the banner would be opaque and hide the picture.
        session.ExportPixels(rgba, new Size(width, height), includeBackground: false);
    }

    public void Dispose() => session?.Dispose();
}
