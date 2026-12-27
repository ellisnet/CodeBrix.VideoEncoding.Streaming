using System;
using CodeBrix.VideoProcessing.Core.Media;

namespace CodeBrix.VideoEncoding.Streaming.Overlay;

/// <summary>
/// The whole-number weights (in 256ths) that turn 8-bit RGB into limited-range YUV for one matrix. Each chroma row
/// adds up to zero, so grey has no colour, and the luma row to 220, so white is exactly 235.
/// </summary>
internal sealed class RgbWeights
{
    private static readonly RgbWeights Bt601 = new RgbWeights(66, 129, 25, 38, 74, 112, 112, 94, 18);
    private static readonly RgbWeights Bt709 = new RgbWeights(47, 157, 16, 26, 86, 112, 112, 102, 10);

    private RgbWeights(int yr, int yg, int yb, int ur, int ug, int ub, int vr, int vg, int vb)
    {
        YRed = (ushort)yr;
        YGreen = (ushort)yg;
        YBlue = (ushort)yb;
        URed = (short)ur;
        UGreen = (short)ug;
        UBlue = (short)ub;
        VRed = (short)vr;
        VGreen = (short)vg;
        VBlue = (short)vb;
    }

    public ushort YRed { get; }

    public ushort YGreen { get; }

    public ushort YBlue { get; }

    /// <summary>Subtracted.</summary>
    public short URed { get; }

    /// <summary>Subtracted.</summary>
    public short UGreen { get; }

    public short UBlue { get; }

    public short VRed { get; }

    /// <summary>Subtracted.</summary>
    public short VGreen { get; }

    /// <summary>Subtracted.</summary>
    public short VBlue { get; }

    public static bool IsSupported(VideoColorMatrix matrix) => matrix is VideoColorMatrix.Bt601 or VideoColorMatrix.Bt709;

    public static RgbWeights For(VideoColorMatrix matrix) => matrix switch
    {
        VideoColorMatrix.Bt601 => Bt601,
        VideoColorMatrix.Bt709 => Bt709,
        _ => throw new ArgumentOutOfRangeException(nameof(matrix), matrix, "Only VideoColorMatrix.Bt601 and VideoColorMatrix.Bt709 are supported."),
    };

    public byte Y(int r, int g, int b) => (byte)((((YRed * r) + (YGreen * g) + (YBlue * b) + 128) >> 8) + 16);

    public byte U(int r, int g, int b) => (byte)((((UBlue * b) - (URed * r) - (UGreen * g) + 128) >> 8) + 128);

    public byte V(int r, int g, int b) => (byte)((((VRed * r) - (VGreen * g) - (VBlue * b) + 128) >> 8) + 128);
}
