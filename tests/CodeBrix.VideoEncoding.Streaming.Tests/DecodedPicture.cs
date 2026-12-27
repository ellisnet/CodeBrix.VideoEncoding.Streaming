using System;
using CodeBrix.VideoPlayback.Decoding;
using CodeBrix.VideoPlayback.Frames;

namespace CodeBrix.VideoEncoding.Streaming.Tests;

/// <summary>Makes pictures as a decoder would, from a function that gives the colour of every place.</summary>
internal static class DecodedPicture
{
    /// <summary>A colour from 0 to 1 at a place from 0 to 1.</summary>
    public delegate (double Red, double Green, double Blue) Paint(double x, double y);

    public static VideoFrame Create(
        PinnedFrameBufferPool pool, int width, int height, VideoPixelLayout layout, int bitDepth,
        VideoMatrixCoefficients matrix, VideoColorRange range, Paint paint, bool premultiply = false, Func<double, double, double> alpha = null)
    {
        (double kr, double kb) = matrix switch
        {
            VideoMatrixCoefficients.Bt709 => (0.2126, 0.0722),
            VideoMatrixCoefficients.Bt2020NonConstantLuminance => (0.2627, 0.0593),
            _ => (0.299, 0.114),
        };
        bool isFull = range == VideoColorRange.Full;
        double scale = 1 << (bitDepth - 8);
        double most = (1 << bitDepth) - 1;
        (double Y, double U, double V) Sample(double x, double y)
        {
            (double r, double g, double b) = paint(x, y);
            double a = premultiply ? alpha(x, y) : 1;
            double luma = ((kr * r) + ((1 - kr - kb) * g) + (kb * b)) * a;
            double cb = ((b * a) - luma) / (2 * (1 - kb));
            double cr = ((r * a) - luma) / (2 * (1 - kr));
            double middle = 128 * scale;
            return isFull
                ? (luma * most, middle + (cb * most), middle + (cr * most))
                : ((16 + (219 * luma)) * scale, middle + (224 * scale * cb), middle + (224 * scale * cr));
        }

        VideoFrame frame = Empty(pool, width, height, layout, bitDepth, new VideoColorInfo(
            VideoColorPrimaries.Unspecified, VideoTransferCharacteristics.Unspecified, matrix, range, VideoChromaSiting.Unknown));
        Fill(frame.Y, (x, y) => Sample(x, y).Y);
        if (layout != VideoPixelLayout.Gray)
        {
            Fill(frame.U, (x, y) => Sample(x, y).U);
            Fill(frame.V, (x, y) => Sample(x, y).V);
        }

        if (alpha != null)
        {
            VideoFrame plane = Empty(pool, width, height, VideoPixelLayout.Gray, bitDepth, VideoColorInfo.Unspecified);
            Fill(plane.Y, (x, y) => alpha(x, y) * most);
            frame.AttachAlpha(plane, premultiply);
        }

        return frame;
    }

    private static VideoFrame Empty(PinnedFrameBufferPool pool, int width, int height, VideoPixelLayout layout, int bitDepth, VideoColorInfo color)
    {
        VideoFrameBuffer buffer = pool.Rent(new VideoFrameBufferDescriptor(width, height, layout, bitDepth));
        VideoFrameInfo info = new VideoFrameInfo(width, height, width, height, layout, bitDepth, TimeSpan.Zero, 0, 0, true, color, null);
        return VideoFrame.Create(buffer, info, pool);
    }

    private static unsafe void Fill(VideoFramePlane plane, Func<double, double, double> value)
    {
        for (int row = 0; row < plane.Height; row++)
        {
            byte* line = (byte*)plane.Data + (row * plane.Stride);
            for (int column = 0; column < plane.Width; column++)
            {
                int sample = (int)Math.Round(value((column + 0.5) / plane.Width, (row + 0.5) / plane.Height));
                if (plane.BytesPerSample == 1) line[column] = (byte)sample;
                else ((ushort*)line)[column] = (ushort)sample;
            }
        }
    }
}
