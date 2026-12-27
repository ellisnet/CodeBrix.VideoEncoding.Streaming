using System;
using CodeBrix.VideoPlayback.Decoding;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>What the numbers of a YUV picture mean: its matrix, its range and its bit depth.</summary>
internal readonly record struct YuvFormat(double RedWeight, double BlueWeight, bool IsFullRange, int BitDepth)
{
    public double GreenWeight => 1 - RedWeight - BlueWeight;

    /// <summary>The value of black.</summary>
    public double LumaOffset => IsFullRange ? 0 : 16 << (BitDepth - 8);

    /// <summary>The distance from black to white.</summary>
    public double LumaScale => IsFullRange ? MaxValue : 219 << (BitDepth - 8);

    /// <summary>The value of "no colour".</summary>
    public double ChromaOffset => 1 << (BitDepth - 1);

    /// <summary>The distance from the lowest to the highest chroma value.</summary>
    public double ChromaScale => IsFullRange ? MaxValue : 224 << (BitDepth - 8);

    public int MaxValue => (1 << BitDepth) - 1;

    /// <summary>The format of a decoded picture; what the file leaves open follows the usual rule for its height.</summary>
    /// <exception cref="NotSupportedException">The matrix is one that this library cannot convert.</exception>
    public static YuvFormat Of(VideoColorInfo color, int height, int bitDepth)
    {
        VideoColorInfo known = color.Resolve(height);
        (double red, double blue) = known.Matrix switch
        {
            VideoMatrixCoefficients.Bt709 => (0.2126, 0.0722),
            VideoMatrixCoefficients.Bt470Bg or VideoMatrixCoefficients.Smpte170M => (0.299, 0.114),
            VideoMatrixCoefficients.Fcc => (0.30, 0.11),
            VideoMatrixCoefficients.Smpte240M => (0.212, 0.087),
            VideoMatrixCoefficients.Bt2020NonConstantLuminance or VideoMatrixCoefficients.Bt2020ConstantLuminance => (0.2627, 0.0593),
            _ => throw new NotSupportedException($"Pictures with the colour matrix {known.Matrix} cannot be streamed."),
        };
        return new YuvFormat(red, blue, known.Range == VideoColorRange.Full, bitDepth);
    }

    /// <summary>The samples of an RGB colour.</summary>
    public (int Y, int U, int V) FromRgb(byte red, byte green, byte blue)
    {
        double r = red / 255.0;
        double g = green / 255.0;
        double b = blue / 255.0;
        double y = (RedWeight * r) + (GreenWeight * g) + (BlueWeight * b);
        double cb = (b - y) / (2 * (1 - BlueWeight));
        double cr = (r - y) / (2 * (1 - RedWeight));
        return (Round(LumaOffset + (LumaScale * y)), Round(ChromaOffset + (ChromaScale * cb)), Round(ChromaOffset + (ChromaScale * cr)));
    }

    private int Round(double value) => (int)Math.Clamp(Math.Round(value), 0, MaxValue);
}
