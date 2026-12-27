using System;
using CodeBrix.VideoProcessing.Core.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>An 8-bit I420 picture, tightly packed, in memory that is used again and again.</summary>
internal sealed class StreamPicture
{
    public StreamPicture(int width, int height)
    {
        Width = width;
        Height = height;
        ChromaWidth = (width + 1) / 2;
        ChromaHeight = (height + 1) / 2;
        Y = new byte[width * height];
        U = new byte[ChromaWidth * ChromaHeight];
        V = new byte[ChromaWidth * ChromaHeight];
    }

    public int Width { get; }

    public int Height { get; }

    public int ChromaWidth { get; }

    public int ChromaHeight { get; }

    public byte[] Y { get; }

    public byte[] U { get; }

    public byte[] V { get; }

    public void Fill(byte y, byte u, byte v)
    {
        Y.AsSpan().Fill(y);
        U.AsSpan().Fill(u);
        V.AsSpan().Fill(v);
    }

    public VideoFrameData ToFrame(TimeSpan timestamp, long frameIndex) => VideoFrameData.CreateI420(
        Width,
        Height,
        VideoPlane.FromArray(Y, Width, Height),
        VideoPlane.FromArray(U, ChromaWidth, ChromaHeight),
        VideoPlane.FromArray(V, ChromaWidth, ChromaHeight),
        timestamp,
        frameIndex);
}
