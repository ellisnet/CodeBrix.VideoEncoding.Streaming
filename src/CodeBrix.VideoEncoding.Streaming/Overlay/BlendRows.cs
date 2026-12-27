using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace CodeBrix.VideoEncoding.Streaming.Overlay;

/// <summary>Puts prepared rows (multiplied by their alpha) over picture rows, in place.</summary>
/// <remarks>
/// The sum cannot pass 255: a prepared sample is never larger than its alpha, and every rounding step here and in
/// <see cref="BitmapRows" /> keeps it so. A sample the bitmap does not cover is left exactly as it was.
/// </remarks>
internal static class BlendRows
{
    /// <summary>The opacity that means "as it is".</summary>
    public const int FullOpacity = 256;

    /// <summary>Blends one row.</summary>
    /// <param name="picture">The picture's samples; as many are changed as it has.</param>
    /// <param name="samples">The prepared samples.</param>
    /// <param name="clear">255 minus the alpha of each sample.</param>
    /// <param name="opacity">1 to <see cref="FullOpacity" />.</param>
    public static void Blend(Span<byte> picture, ReadOnlySpan<byte> samples, ReadOnlySpan<byte> clear, int opacity)
    {
        if (opacity >= FullOpacity) Blend(picture, samples, clear);
        else BlendFaded(picture, samples, clear, opacity);
    }

    private static void Blend(Span<byte> picture, ReadOnlySpan<byte> samples, ReadOnlySpan<byte> clear)
    {
        // The slices check the lengths once, for the unchecked loads below.
        int length = picture.Length;
        ref byte p = ref MemoryMarshal.GetReference(picture);
        ref byte s = ref MemoryMarshal.GetReference(samples[..length]);
        ref byte c = ref MemoryMarshal.GetReference(clear[..length]);
        Vector<ushort> half = new Vector<ushort>(128);
        int step = Vector<byte>.Count;

        int x = 0;
        for (; x <= length - step; x += step)
        {
            Vector.Widen(Vector.LoadUnsafe(ref p, (nuint)x), out Vector<ushort> p0, out Vector<ushort> p1);
            Vector.Widen(Vector.LoadUnsafe(ref c, (nuint)x), out Vector<ushort> c0, out Vector<ushort> c1);
            Vector<ushort> t0 = (p0 * c0) + half;
            Vector<ushort> t1 = (p1 * c1) + half;
            Vector<byte> under = Vector.Narrow((t0 + (t0 >>> 8)) >>> 8, (t1 + (t1 >>> 8)) >>> 8);
            (under + Vector.LoadUnsafe(ref s, (nuint)x)).StoreUnsafe(ref p, (nuint)x);
        }

        for (; x < length; x++)
        {
            int t = (picture[x] * clear[x]) + 128;
            picture[x] = (byte)(((t + (t >> 8)) >> 8) + samples[x]);
        }
    }

    private static void BlendFaded(Span<byte> picture, ReadOnlySpan<byte> samples, ReadOnlySpan<byte> clear, int opacity)
    {
        int length = picture.Length;
        ref byte p = ref MemoryMarshal.GetReference(picture);
        ref byte s = ref MemoryMarshal.GetReference(samples[..length]);
        ref byte c = ref MemoryMarshal.GetReference(clear[..length]);
        Vector<ushort> half = new Vector<ushort>(128);
        Vector<ushort> full = new Vector<ushort>(255);
        ushort factor = (ushort)opacity;
        int step = Vector<byte>.Count;

        int x = 0;
        for (; x <= length - step; x += step)
        {
            Vector.Widen(Vector.LoadUnsafe(ref p, (nuint)x), out Vector<ushort> p0, out Vector<ushort> p1);
            Vector.Widen(Vector.LoadUnsafe(ref s, (nuint)x), out Vector<ushort> s0, out Vector<ushort> s1);
            Vector.Widen(Vector.LoadUnsafe(ref c, (nuint)x), out Vector<ushort> c0, out Vector<ushort> c1);
            Vector<ushort> t0 = (p0 * (full - (((full - c0) * factor) >>> 8))) + half;
            Vector<ushort> t1 = (p1 * (full - (((full - c1) * factor) >>> 8))) + half;
            Vector<ushort> r0 = ((t0 + (t0 >>> 8)) >>> 8) + ((s0 * factor) >>> 8);
            Vector<ushort> r1 = ((t1 + (t1 >>> 8)) >>> 8) + ((s1 * factor) >>> 8);
            Vector.Narrow(r0, r1).StoreUnsafe(ref p, (nuint)x);
        }

        for (; x < length; x++)
        {
            int t = (picture[x] * (255 - (((255 - clear[x]) * opacity) >> 8))) + 128;
            picture[x] = (byte)(((t + (t >> 8)) >> 8) + ((samples[x] * opacity) >> 8));
        }
    }
}
