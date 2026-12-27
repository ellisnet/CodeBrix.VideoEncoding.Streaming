using System;
using System.Numerics;
using System.Runtime.InteropServices;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>
/// Turns decoded pictures of any size and format into the stream's: 8-bit I420 of one size, limited range, one
/// matrix. The whole picture is always shown, in its own proportions, with the background colour beside it.
/// </summary>
/// <remarks>One thread at a time. It keeps its scalers and working memory for the next picture.</remarks>
internal sealed class PictureConverter
{
    private readonly int width;
    private readonly int height;
    private readonly YuvFormat target;
    private readonly byte red;
    private readonly byte green;
    private readonly byte blue;
    private readonly AlphaFlattener flattener = new AlphaFlattener();

    private YuvConversion conversion;
    private YuvFormat conversionSource;
    private PlaneResizer lumaScaler;
    private PlaneResizer chromaScaler;
    private byte[] scaledY = Array.Empty<byte>();
    private byte[] scaledU = Array.Empty<byte>();
    private byte[] scaledV = Array.Empty<byte>();
    private int[] nearRow = Array.Empty<int>();
    private int[] farRow = Array.Empty<int>();
    private int[] addedRow = Array.Empty<int>();

    public PictureConverter(int width, int height, YuvFormat target, byte red, byte green, byte blue)
    {
        this.width = width;
        this.height = height;
        this.target = target;
        this.red = red;
        this.green = green;
        this.blue = blue;
    }

    /// <summary>Makes a picture of nothing but the background colour.</summary>
    public void Clear(StreamPicture picture)
    {
        (int y, int u, int v) = target.FromRgb(red, green, blue);
        picture.Fill((byte)y, (byte)u, (byte)v);
    }

    /// <summary>Converts a picture.</summary>
    /// <exception cref="NotSupportedException">The picture has a format that cannot be converted.</exception>
    public void Convert(VideoFrame frame, StreamPicture picture)
    {
        YuvFormat source = YuvFormat.Of(frame.Color, frame.Height, frame.BitDepth);
        FramePlanes planes = frame.HasAlpha
            ? flattener.Flatten(frame, source, source.FromRgb(red, green, blue))
            : FramePlanes.Of(frame);

        PictureBox box = PictureBox.Fit(frame.DisplayWidth, frame.DisplayHeight, width, height);
        if (!box.Covers(width, height)) Clear(picture);

        if (conversion == null || conversionSource != source)
        {
            conversion = new YuvConversion(source, target);
            conversionSource = source;
        }

        int bytes = frame.Y.BytesPerSample;
        bool isGray = frame.Layout == VideoPixelLayout.Gray;
        planes = Scale(planes, frame, box, bytes, source.MaxValue, isGray);
        if (bytes == 1) ConvertPlanes<byte>(planes, box, picture, isGray);
        else ConvertPlanes<ushort>(planes, box, picture, isGray);
    }

    // Every plane goes straight to its final size, at the source's bit depth. That also turns 4:2:2 and 4:4:4 into
    // 4:2:0, which is nothing but a smaller chroma plane.
    private FramePlanes Scale(FramePlanes planes, VideoFrame frame, PictureBox box, int bytes, int maximum, bool isGray)
    {
        ReadOnlySpan<byte> y = planes.Y;
        ReadOnlySpan<byte> u = planes.U;
        ReadOnlySpan<byte> v = planes.V;
        int yStride = planes.YStride;
        int uStride = planes.UStride;
        int vStride = planes.VStride;

        PlaneResizer luma = ScalerFor(ref lumaScaler, frame.Y.Width, frame.Y.Height, box.Width, box.Height);
        if (!luma.IsIdentity)
        {
            y = Scale(luma, y, yStride, ref scaledY, bytes, maximum);
            yStride = box.Width * bytes;
        }

        if (!isGray)
        {
            PlaneResizer chroma = ScalerFor(ref chromaScaler, frame.U.Width, frame.U.Height, box.ChromaWidth, box.ChromaHeight);
            if (!chroma.IsIdentity)
            {
                u = Scale(chroma, u, uStride, ref scaledU, bytes, maximum);
                v = Scale(chroma, v, vStride, ref scaledV, bytes, maximum);
                uStride = box.ChromaWidth * bytes;
                vStride = uStride;
            }
        }

        return new FramePlanes { Y = y, U = u, V = v, YStride = yStride, UStride = uStride, VStride = vStride };
    }

    private static ReadOnlySpan<byte> Scale(
        PlaneResizer scaler, ReadOnlySpan<byte> source, int sourceStride, ref byte[] result, int bytes, int maximum)
    {
        int stride = scaler.Width * bytes;
        int length = stride * scaler.Height;
        if (result.Length < length) result = GC.AllocateUninitializedArray<byte>(length);
        if (bytes == 1) scaler.Resize<byte>(source, sourceStride, result.AsSpan(0, length), maximum);
        else scaler.Resize<ushort>(source, sourceStride, result.AsSpan(0, length), maximum);
        return result.AsSpan(0, length);
    }

    private static PlaneResizer ScalerFor(ref PlaneResizer scaler, int fromWidth, int fromHeight, int toWidth, int toHeight)
    {
        if (scaler == null || scaler.SourceWidth != fromWidth || scaler.SourceHeight != fromHeight
            || scaler.Width != toWidth || scaler.Height != toHeight)
        {
            scaler = new PlaneResizer(fromWidth, fromHeight, toWidth, toHeight);
        }

        return scaler;
    }

    private void ConvertPlanes<T>(FramePlanes planes, PictureBox box, StreamPicture picture, bool isGray)
        where T : unmanaged, IBinaryInteger<T>
    {
        bool shiftLuma = conversion.LumaNeedsChroma && !isGray;
        if (shiftLuma && nearRow.Length < box.ChromaWidth + 1)
        {
            nearRow = new int[box.ChromaWidth + 1];
            farRow = new int[box.ChromaWidth + 1];
            addedRow = new int[(box.ChromaWidth * 2) + 1];
        }

        for (int row = 0; row < box.Height; row++)
        {
            ReadOnlySpan<T> source = Row<T>(planes.Y, planes.YStride, row, box.Width);
            Span<byte> result = picture.Y.AsSpan(((box.Top + row) * picture.Width) + box.Left, box.Width);
            if (conversion.IsIdentity) MemoryMarshal.AsBytes(source).CopyTo(result);
            else conversion.Luma(source, shiftLuma ? AddedToLuma<T>(planes, box, row) : default, result);
        }

        int chromaLeft = box.Left / 2;
        int chromaTop = box.Top / 2;
        for (int row = 0; row < box.ChromaHeight; row++)
        {
            int at = ((chromaTop + row) * picture.ChromaWidth) + chromaLeft;
            Span<byte> cb = picture.U.AsSpan(at, box.ChromaWidth);
            Span<byte> cr = picture.V.AsSpan(at, box.ChromaWidth);
            if (isGray)
            {
                cb.Fill((byte)target.ChromaOffset);
                cr.Fill((byte)target.ChromaOffset);
                continue;
            }

            ReadOnlySpan<T> u = Row<T>(planes.U, planes.UStride, row, box.ChromaWidth);
            ReadOnlySpan<T> v = Row<T>(planes.V, planes.VStride, row, box.ChromaWidth);
            if (conversion.IsIdentity)
            {
                MemoryMarshal.AsBytes(u).CopyTo(cb);
                MemoryMarshal.AsBytes(v).CopyTo(cr);
            }
            else
            {
                conversion.Chroma(u, v, cb, cr);
            }
        }
    }

    // Each luma sample lies between two chroma rows and two chroma columns, three times as close to one as to the
    // other. What is spread out is the finished sum, so that only one plane has to be, not two.
    private ReadOnlySpan<int> AddedToLuma<T>(FramePlanes planes, PictureBox box, int row)
        where T : unmanaged, IBinaryInteger<T>
    {
        int columns = box.ChromaWidth;
        int near = row / 2;
        int far = Math.Clamp((row & 1) == 0 ? near - 1 : near + 1, 0, box.ChromaHeight - 1);
        Span<int> nearSum = nearRow.AsSpan(0, columns);
        Span<int> farSum = farRow.AsSpan(0, columns);
        conversion.LumaShift(Row<T>(planes.U, planes.UStride, near, columns), Row<T>(planes.V, planes.VStride, near, columns), nearSum);
        conversion.LumaShift(Row<T>(planes.U, planes.UStride, far, columns), Row<T>(planes.V, planes.VStride, far, columns), farSum);

        Vector<int> three = new Vector<int>(3);
        int step = Vector<int>.Count;
        int x = 0;
        for (; x <= columns - step; x += step)
        {
            (((new Vector<int>(nearSum[x..]) * three) + new Vector<int>(farSum[x..])) >> 2).CopyTo(nearSum[x..]);
        }

        for (; x < columns; x++) nearSum[x] = ((nearSum[x] * 3) + farSum[x]) >> 2;

        Span<int> added = addedRow.AsSpan(0, columns * 2);
        int before = nearSum[0];
        int current = before;
        for (x = 0; x < columns; x++)
        {
            int after = x + 1 < columns ? nearSum[x + 1] : current;
            added[2 * x] = ((current * 3) + before) >> 2;
            added[(2 * x) + 1] = ((current * 3) + after) >> 2;
            before = current;
            current = after;
        }

        return added[..box.Width];
    }

    private static ReadOnlySpan<T> Row<T>(ReadOnlySpan<byte> plane, int stride, int row, int length)
        where T : unmanaged =>
        MemoryMarshal.Cast<byte, T>(plane[(row * stride)..])[..length];
}
