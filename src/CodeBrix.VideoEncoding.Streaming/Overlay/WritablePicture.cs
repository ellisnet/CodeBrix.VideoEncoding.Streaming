using System;

namespace CodeBrix.VideoEncoding.Streaming.Overlay;

/// <summary>The planes of an 8-bit I420 picture that can be written to, checked against its size.</summary>
internal readonly ref struct WritablePicture
{
    public WritablePicture(
        Span<byte> y, int yStride, Span<byte> u, int uStride, Span<byte> v, int vStride, int width, int height)
    {
        if (width <= 0) throw new ArgumentOutOfRangeException(nameof(width), width, "The width must be greater than zero.");
        if (height <= 0) throw new ArgumentOutOfRangeException(nameof(height), height, "The height must be greater than zero.");
        Check(y.Length, yStride, width, height, nameof(y), nameof(yStride));
        Check(u.Length, uStride, (width + 1) / 2, (height + 1) / 2, nameof(u), nameof(uStride));
        Check(v.Length, vStride, (width + 1) / 2, (height + 1) / 2, nameof(v), nameof(vStride));

        Y = y;
        U = u;
        V = v;
        YStride = yStride;
        UStride = uStride;
        VStride = vStride;
        Width = width;
        Height = height;
    }

    public Span<byte> Y { get; }

    public Span<byte> U { get; }

    public Span<byte> V { get; }

    public int YStride { get; }

    public int UStride { get; }

    public int VStride { get; }

    public int Width { get; }

    public int Height { get; }

    private static void Check(int length, int stride, int rowLength, int rows, string plane, string strideName)
    {
        if (stride < rowLength) throw new ArgumentOutOfRangeException(strideName, stride, $"The stride must be at least the row length ({rowLength}).");
        long required = ((long)stride * (rows - 1)) + rowLength;
        if (length < required) throw new ArgumentException($"The {plane} plane has {length} bytes; {rows} rows of {rowLength} with stride {stride} need {required}.", plane);
    }
}
