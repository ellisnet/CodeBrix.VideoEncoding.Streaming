using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace CodeBrix.VideoEncoding.Streaming.Pictures;

/// <summary>
/// Converts rows of samples from one YUV format to 8 bits of another without going through RGB: between two matrices
/// luma changes by a little of each chroma, and the two chroma values mix.
/// </summary>
internal sealed class YuvConversion
{
    // The weights are whole numbers in units of 2^-shift. More bits of input need a larger shift, so the weights
    // stay about 2^14 and a sum of three products always fits 32 bits.
    private readonly int shift;
    private readonly int lumaGain;
    private readonly int lumaFromCb;
    private readonly int lumaFromCr;
    private readonly int lumaBias;
    private readonly int cbFromCb;
    private readonly int cbFromCr;
    private readonly int crFromCb;
    private readonly int crFromCr;
    private readonly int cbBias;
    private readonly int crBias;

    public YuvConversion(YuvFormat from, YuvFormat to)
    {
        shift = 14 + from.BitDepth - 8;
        double one = 1 << shift;

        // R - Y and B - Y of the source, for one unit of each chroma; the target's luma and chroma follow from them.
        double redPerCr = 2 * (1 - from.RedWeight);
        double bluePerCb = 2 * (1 - from.BlueWeight);
        double greenPerCb = -from.BlueWeight * bluePerCb / from.GreenWeight;
        double greenPerCr = -from.RedWeight * redPerCr / from.GreenWeight;
        double yPerCb = (to.GreenWeight * greenPerCb) + (to.BlueWeight * bluePerCb);
        double yPerCr = (to.GreenWeight * greenPerCr) + (to.RedWeight * redPerCr);
        double cbScale = 2 * (1 - to.BlueWeight);
        double crScale = 2 * (1 - to.RedWeight);

        double toLuma = to.LumaScale / from.LumaScale;
        double chromaToLuma = to.LumaScale / from.ChromaScale;
        double toChroma = to.ChromaScale / from.ChromaScale;

        lumaGain = Whole(toLuma * one);
        lumaFromCb = Whole(yPerCb * chromaToLuma * one);
        lumaFromCr = Whole(yPerCr * chromaToLuma * one);
        cbFromCb = Whole((bluePerCb - yPerCb) / cbScale * toChroma * one);
        cbFromCr = Whole(-yPerCr / cbScale * toChroma * one);
        crFromCb = Whole(-yPerCb / crScale * toChroma * one);
        crFromCr = Whole((redPerCr - yPerCr) / crScale * toChroma * one);

        int half = 1 << (shift - 1);
        int neutral = (int)from.ChromaOffset;
        lumaBias = ((int)to.LumaOffset << shift) + half - (lumaGain * (int)from.LumaOffset);
        cbBias = ((int)to.ChromaOffset << shift) + half - ((cbFromCb + cbFromCr) * neutral);
        crBias = ((int)to.ChromaOffset << shift) + half - ((crFromCb + crFromCr) * neutral);
        LumaNeedsChroma = lumaFromCb != 0 || lumaFromCr != 0;
        IsIdentity = from == to;
        Neutral = neutral;
    }

    /// <summary>True when both formats are the same, so that samples can be copied.</summary>
    public bool IsIdentity { get; }

    /// <summary>True when the matrices differ, so that luma needs <see cref="LumaShift" />.</summary>
    public bool LumaNeedsChroma { get; }

    private int Neutral { get; }

    /// <summary>What a row of chroma adds to the luma of the same place, in the unit that <see cref="Luma" /> takes.</summary>
    public void LumaShift<T>(ReadOnlySpan<T> cb, ReadOnlySpan<T> cr, Span<int> added)
        where T : unmanaged, IBinaryInteger<T>
    {
        int offset = -(lumaFromCb + lumaFromCr) * Neutral;
        Vector<int> bias = new Vector<int>(offset);
        int part = Vector<int>.Count;
        int step = 4 * part;
        int x = 0;
        for (; x <= added.Length - step; x += step)
        {
            Load(cb, x, out Vector<int> b0, out Vector<int> b1, out Vector<int> b2, out Vector<int> b3);
            Load(cr, x, out Vector<int> r0, out Vector<int> r1, out Vector<int> r2, out Vector<int> r3);
            Span<int> target = added.Slice(x, step);
            ((b0 * lumaFromCb) + (r0 * lumaFromCr) + bias).CopyTo(target);
            ((b1 * lumaFromCb) + (r1 * lumaFromCr) + bias).CopyTo(target[part..]);
            ((b2 * lumaFromCb) + (r2 * lumaFromCr) + bias).CopyTo(target[(2 * part)..]);
            ((b3 * lumaFromCb) + (r3 * lumaFromCr) + bias).CopyTo(target[(3 * part)..]);
        }

        for (; x < added.Length; x++)
        {
            added[x] = (int.CreateTruncating(cb[x]) * lumaFromCb) + (int.CreateTruncating(cr[x]) * lumaFromCr) + offset;
        }
    }

    /// <summary>Converts a row of luma.</summary>
    /// <param name="source">The samples.</param>
    /// <param name="added">The row from <see cref="LumaShift" />, one value per sample, or empty.</param>
    /// <param name="target">The converted samples.</param>
    public void Luma<T>(ReadOnlySpan<T> source, ReadOnlySpan<int> added, Span<byte> target)
        where T : unmanaged, IBinaryInteger<T>
    {
        Vector<int> bias = new Vector<int>(lumaBias);
        int part = Vector<int>.Count;
        int step = 4 * part;
        int x = 0;
        for (; x <= target.Length - step; x += step)
        {
            Load(source, x, out Vector<int> v0, out Vector<int> v1, out Vector<int> v2, out Vector<int> v3);
            v0 = (v0 * lumaGain) + bias;
            v1 = (v1 * lumaGain) + bias;
            v2 = (v2 * lumaGain) + bias;
            v3 = (v3 * lumaGain) + bias;
            if (!added.IsEmpty)
            {
                ReadOnlySpan<int> more = added.Slice(x, step);
                v0 += new Vector<int>(more);
                v1 += new Vector<int>(more[part..]);
                v2 += new Vector<int>(more[(2 * part)..]);
                v3 += new Vector<int>(more[(3 * part)..]);
            }

            Store(v0, v1, v2, v3, target[x..]);
        }

        for (; x < target.Length; x++)
        {
            int value = (int.CreateTruncating(source[x]) * lumaGain) + lumaBias + (added.IsEmpty ? 0 : added[x]);
            target[x] = (byte)Math.Clamp(value >> shift, 0, 255);
        }
    }

    /// <summary>Converts a row of both chroma planes.</summary>
    public void Chroma<T>(ReadOnlySpan<T> cb, ReadOnlySpan<T> cr, Span<byte> targetCb, Span<byte> targetCr)
        where T : unmanaged, IBinaryInteger<T>
    {
        Mix(cb, cr, cbFromCb, cbFromCr, cbBias, targetCb);
        Mix(cb, cr, crFromCb, crFromCr, crBias, targetCr);
    }

    private void Mix<T>(ReadOnlySpan<T> cb, ReadOnlySpan<T> cr, int fromCb, int fromCr, int offset, Span<byte> target)
        where T : unmanaged, IBinaryInteger<T>
    {
        Vector<int> bias = new Vector<int>(offset);
        int step = 4 * Vector<int>.Count;
        int x = 0;
        for (; x <= target.Length - step; x += step)
        {
            Load(cb, x, out Vector<int> b0, out Vector<int> b1, out Vector<int> b2, out Vector<int> b3);
            Load(cr, x, out Vector<int> r0, out Vector<int> r1, out Vector<int> r2, out Vector<int> r3);
            Store(
                (b0 * fromCb) + (r0 * fromCr) + bias, (b1 * fromCb) + (r1 * fromCr) + bias,
                (b2 * fromCb) + (r2 * fromCr) + bias, (b3 * fromCb) + (r3 * fromCr) + bias, target[x..]);
        }

        for (; x < target.Length; x++)
        {
            int value = (int.CreateTruncating(cb[x]) * fromCb) + (int.CreateTruncating(cr[x]) * fromCr) + offset;
            target[x] = (byte)Math.Clamp(value >> shift, 0, 255);
        }
    }

    private void Store(Vector<int> a, Vector<int> b, Vector<int> c, Vector<int> d, Span<byte> target)
    {
        Vector<short> low = Vector.Narrow(Limit(a), Limit(b));
        Vector<short> high = Vector.Narrow(Limit(c), Limit(d));
        Vector.Narrow(Vector.AsVectorUInt16(low), Vector.AsVectorUInt16(high)).CopyTo(target);
    }

    private Vector<int> Limit(Vector<int> value) => Vector.Min(Vector.Max(value >> shift, Vector<int>.Zero), new Vector<int>(255));

    // Four vectors of whole numbers, from as many samples as fit a vector of bytes.
    private static void Load<T>(
        ReadOnlySpan<T> samples, int at, out Vector<int> v0, out Vector<int> v1, out Vector<int> v2, out Vector<int> v3)
        where T : unmanaged, IBinaryInteger<T>
    {
        ReadOnlySpan<T> part = samples.Slice(at, Vector<byte>.Count);
        Vector<ushort> low;
        Vector<ushort> high;
        if (typeof(T) == typeof(byte))
        {
            Vector.Widen(new Vector<byte>(MemoryMarshal.AsBytes(part)), out low, out high);
        }
        else
        {
            ReadOnlySpan<ushort> words = MemoryMarshal.Cast<T, ushort>(part);
            low = new Vector<ushort>(words);
            high = new Vector<ushort>(words[Vector<ushort>.Count..]);
        }

        Vector.Widen(low, out Vector<uint> u0, out Vector<uint> u1);
        Vector.Widen(high, out Vector<uint> u2, out Vector<uint> u3);
        v0 = Vector.AsVectorInt32(u0);
        v1 = Vector.AsVectorInt32(u1);
        v2 = Vector.AsVectorInt32(u2);
        v3 = Vector.AsVectorInt32(u3);
    }

    private static int Whole(double value) => (int)Math.Round(value);
}
