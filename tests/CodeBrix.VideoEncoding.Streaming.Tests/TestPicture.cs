using System;
using CodeBrix.VideoProcessing.Core.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>An I420 picture with a border around every plane, to notice writes that go astray.</summary>
internal sealed class TestPicture
{
    private const byte Guard = 0xA5;
    private const int Border = 7;

    public TestPicture(int width, int height, byte y = 60, byte u = 128, byte v = 128)
    {
        Width = width;
        Height = height;
        ChromaWidth = (width + 1) / 2;
        ChromaHeight = (height + 1) / 2;
        Y = Plane(Width, Height, y);
        U = Plane(ChromaWidth, ChromaHeight, u);
        V = Plane(ChromaWidth, ChromaHeight, v);
    }

    public int Width { get; }

    public int Height { get; }

    public int ChromaWidth { get; }

    public int ChromaHeight { get; }

    public byte[] Y { get; }

    public byte[] U { get; }

    public byte[] V { get; }

    public void Compose(OverlayCompositor overlay, TimeSpan time = default) =>
        overlay.Compose(Y, Width + Border, U, ChromaWidth + Border, V, ChromaWidth + Border, Width, Height, time);

    public byte LumaAt(int x, int y) => Y[(y * (Width + Border)) + x];

    public (byte U, byte V) ChromaAt(int x, int y)
    {
        int at = (y * (ChromaWidth + Border)) + x;
        return (U[at], V[at]);
    }

    public bool IsBorderIntact() => IsBorderIntact(Y, Width) && IsBorderIntact(U, ChromaWidth) && IsBorderIntact(V, ChromaWidth);

    public static VideoFrameData Frame(int width, int height, byte y = 60, byte u = 128, byte v = 128)
    {
        int chroma = ((width + 1) / 2) * ((height + 1) / 2);
        return VideoFrameData.CreateI420(
            width, height,
            VideoPlane.FromArray(Filled(width * height, y), width, height),
            VideoPlane.FromArray(Filled(chroma, u), (width + 1) / 2, (height + 1) / 2),
            VideoPlane.FromArray(Filled(chroma, v), (width + 1) / 2, (height + 1) / 2),
            TimeSpan.FromSeconds(3), 42);
    }

    public static byte[] Bitmap(int width, int height, byte r, byte g, byte b, byte a)
    {
        byte[] rgba = new byte[width * height * 4];
        for (int i = 0; i < rgba.Length; i += 4)
        {
            rgba[i] = r;
            rgba[i + 1] = g;
            rgba[i + 2] = b;
            rgba[i + 3] = a;
        }

        return rgba;
    }

    private static byte[] Filled(int length, byte value)
    {
        byte[] plane = new byte[length];
        plane.AsSpan().Fill(value);
        return plane;
    }

    private static byte[] Plane(int width, int height, byte value)
    {
        byte[] plane = new byte[(width + Border) * height];
        for (int row = 0; row < height; row++)
        {
            Span<byte> line = plane.AsSpan(row * (width + Border), width + Border);
            line.Fill(Guard);
            line[..width].Fill(value);
        }

        return plane;
    }

    private static bool IsBorderIntact(byte[] plane, int width)
    {
        for (int i = 0; i < plane.Length; i++)
        {
            if (i % (width + Border) >= width && plane[i] != Guard) return false;
        }

        return true;
    }
}
