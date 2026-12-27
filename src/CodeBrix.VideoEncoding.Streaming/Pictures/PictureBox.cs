using System;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>Where a picture lies in the stream's picture. Left and top are even, so that chroma lies right too.</summary>
internal readonly record struct PictureBox(int Left, int Top, int Width, int Height)
{
    public int ChromaWidth => (Width + 1) / 2;

    public int ChromaHeight => (Height + 1) / 2;

    /// <summary>The largest box with a picture's proportions, in the middle.</summary>
    public static PictureBox Fit(int pictureWidth, int pictureHeight, int width, int height)
    {
        double scale = Math.Min((double)width / pictureWidth, (double)height / pictureHeight);
        int fittedWidth = Fitted(pictureWidth * scale, width);
        int fittedHeight = Fitted(pictureHeight * scale, height);
        return new PictureBox(((width - fittedWidth) / 2) & ~1, ((height - fittedHeight) / 2) & ~1, fittedWidth, fittedHeight);
    }

    public bool Covers(int width, int height) => Width == width && Height == height;

    // A rounding difference of one pixel is not worth a border. Otherwise the size is even, because the last chroma
    // sample of an odd one would also colour the border beside it.
    private static int Fitted(double size, int available)
    {
        int rounded = (int)Math.Round(size);
        return rounded >= available - 1 ? available : Math.Max(2, rounded & ~1);
    }
}
