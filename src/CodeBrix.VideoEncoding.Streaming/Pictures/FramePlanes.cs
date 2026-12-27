using System;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>The planes of a decoded picture as spans, wherever they lie. U and V are empty for a grey picture.</summary>
internal readonly ref struct FramePlanes
{
    public ReadOnlySpan<byte> Y { get; init; }

    public ReadOnlySpan<byte> U { get; init; }

    public ReadOnlySpan<byte> V { get; init; }

    public int YStride { get; init; }

    public int UStride { get; init; }

    public int VStride { get; init; }

    public static FramePlanes Of(VideoFrame frame) => new FramePlanes
    {
        Y = Bytes(frame.Y),
        U = Bytes(frame.U),
        V = Bytes(frame.V),
        YStride = frame.Y.Stride,
        UStride = frame.U.Stride,
        VStride = frame.V.Stride,
    };

    public static unsafe ReadOnlySpan<byte> Bytes(VideoFramePlane plane) => plane.IsEmpty || plane.Height == 0
        ? default
        : new ReadOnlySpan<byte>((void*)plane.Data, checked((plane.Stride * (plane.Height - 1)) + (plane.Width * plane.BytesPerSample)));
}
