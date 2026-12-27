using System;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>
/// Puts a picture with an alpha plane over a plain colour. Done before scaling, in the picture's own format, so that
/// the meaningless colour of fully transparent pixels never reaches the result.
/// </summary>
internal sealed class AlphaFlattener
{
    private byte[] y = Array.Empty<byte>();
    private byte[] u = Array.Empty<byte>();
    private byte[] v = Array.Empty<byte>();

    /// <summary>Flattens a picture into memory that is valid until the next call.</summary>
    /// <param name="frame">A picture with an alpha plane.</param>
    /// <param name="format">Its format.</param>
    /// <param name="background">The colour, as samples of that format.</param>
    public FramePlanes Flatten(VideoFrame frame, YuvFormat format, (int Y, int U, int V) background)
    {
        if (frame.Y.BytesPerSample == 1) FlattenAll<byte>(frame, format, background);
        else FlattenAll<ushort>(frame, format, background);

        int bytes = frame.Y.BytesPerSample;
        return new FramePlanes
        {
            Y = y.AsSpan(0, frame.Y.Width * frame.Y.Height * bytes),
            U = u.AsSpan(0, frame.U.Width * frame.U.Height * bytes),
            V = v.AsSpan(0, frame.V.Width * frame.V.Height * bytes),
            YStride = frame.Y.Width * bytes,
            UStride = frame.U.Width * bytes,
            VStride = frame.V.Width * bytes,
        };
    }

    private void FlattenAll<T>(VideoFrame frame, YuvFormat format, (int Y, int U, int V) background)
        where T : unmanaged, IBinaryInteger<T>
    {
        // A premultiplied sample already holds its share of the colour above black and above "no colour".
        bool premultiplied = frame.IsAlphaPremultiplied;
        int chroma = (int)format.ChromaOffset;
        FlattenPlane<T>(frame.Y, ref y, frame.A, 0, 0, background.Y, premultiplied, (int)format.LumaOffset, format.MaxValue);
        FlattenPlane<T>(frame.U, ref u, frame.A, frame.ChromaShiftX, frame.ChromaShiftY, background.U, premultiplied, chroma, format.MaxValue);
        FlattenPlane<T>(frame.V, ref v, frame.A, frame.ChromaShiftX, frame.ChromaShiftY, background.V, premultiplied, chroma, format.MaxValue);
    }

    private static void FlattenPlane<T>(
        VideoFramePlane plane, ref byte[] result, VideoFramePlane alpha, int shiftX, int shiftY,
        int background, bool premultiplied, int zero, int maximum)
        where T : unmanaged, IBinaryInteger<T>
    {
        if (plane.IsEmpty) return;
        int rowBytes = plane.Width * plane.BytesPerSample;
        if (result.Length < rowBytes * plane.Height) result = GC.AllocateUninitializedArray<byte>(rowBytes * plane.Height);

        for (int row = 0; row < plane.Height; row++)
        {
            ReadOnlySpan<T> source = MemoryMarshal.Cast<byte, T>(plane.GetRowBytes(row));
            Span<T> target = MemoryMarshal.Cast<byte, T>(result.AsSpan(row * rowBytes, rowBytes));
            ReadOnlySpan<T> upper = MemoryMarshal.Cast<byte, T>(alpha.GetRowBytes(row << shiftY));
            ReadOnlySpan<T> lower = MemoryMarshal.Cast<byte, T>(alpha.GetRowBytes(Math.Min(((row + 1) << shiftY) - 1, alpha.Height - 1)));
            for (int x = 0; x < target.Length; x++)
            {
                int opacity = int.CreateTruncating(upper[x]);
                if (shiftX != 0)
                {
                    int left = x * 2;
                    int right = Math.Min(left + 1, upper.Length - 1);
                    opacity = (int.CreateTruncating(upper[left]) + int.CreateTruncating(upper[right])
                        + int.CreateTruncating(lower[left]) + int.CreateTruncating(lower[right]) + 2) >> 2;
                }

                int sample = int.CreateTruncating(source[x]);
                int rest = maximum - opacity;
                int value = premultiplied
                    ? sample + ((((background - zero) * rest) + (maximum / 2)) / maximum)
                    : ((sample * opacity) + (background * rest) + (maximum / 2)) / maximum;
                target[x] = T.CreateTruncating(Math.Clamp(value, 0, maximum));
            }
        }
    }
}
