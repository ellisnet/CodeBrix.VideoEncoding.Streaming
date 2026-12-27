using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace CodeBrix.VideoEncoding.Streaming.Overlay;

/// <summary>
/// The work of preparing a bitmap, one row at a time: finding what it covers, and turning RGBA into YUV that is
/// already multiplied by its alpha.
/// </summary>
/// <remarks>
/// Vector&lt;T&gt; is as wide as the processor's registers, on Arm as well as on x64. Every loop has a plain tail
/// that gives the same bytes as the vector part.
/// </remarks>
internal static class BitmapRows
{
    private const int BytesPerPixel = 4;

    /// <summary>Finds the first covered pixel, and the one after the last. Both are 0 for an empty row.</summary>
    public static void FindCovered(ReadOnlySpan<byte> rgba, out int start, out int end)
    {
        ReadOnlySpan<uint> pixels = MemoryMarshal.Cast<byte, uint>(rgba);
        ref uint first = ref MemoryMarshal.GetReference(pixels);
        Vector<uint> alphaBits = new Vector<uint>(0xFF000000u);
        int width = Vector<uint>.Count;

        int x = 0;
        while (x <= pixels.Length - width && Vector.EqualsAll(Vector.LoadUnsafe(ref first, (nuint)x) & alphaBits, Vector<uint>.Zero)) x += width;
        while (x < pixels.Length && rgba[(x * BytesPerPixel) + 3] == 0) x++;
        start = x;
        if (x == pixels.Length)
        {
            start = 0;
            end = 0;
            return;
        }

        x = pixels.Length;
        while (x >= width && Vector.EqualsAll(Vector.LoadUnsafe(ref first, (nuint)(x - width)) & alphaBits, Vector<uint>.Zero)) x -= width;
        while (rgba[(x * BytesPerPixel) - 1] == 0) x--;
        end = x;
    }

    /// <summary>
    /// Converts pixels. All results are multiplied by the pixel's alpha; <paramref name="clear" /> is 255 minus the
    /// alpha, which is what the picture underneath is multiplied by later.
    /// </summary>
    public static void Convert(
        ReadOnlySpan<byte> rgba, RgbWeights weights, Span<byte> y, Span<byte> u, Span<byte> v, Span<byte> clear)
    {
        int count = rgba.Length / BytesPerPixel;
        int step = Vector<byte>.Count;
        int quarter = Vector<uint>.Count;
        ref uint source = ref MemoryMarshal.GetReference(MemoryMarshal.Cast<byte, uint>(rgba));
        ref byte yRow = ref MemoryMarshal.GetReference(y);
        ref byte uRow = ref MemoryMarshal.GetReference(u);
        ref byte vRow = ref MemoryMarshal.GetReference(v);
        ref byte clearRow = ref MemoryMarshal.GetReference(clear);

        int x = 0;
        for (; x <= count - step; x += step)
        {
            ConvertHalf(
                Vector.LoadUnsafe(ref source, (nuint)x),
                Vector.LoadUnsafe(ref source, (nuint)(x + quarter)),
                weights, out Vector<ushort> y0, out Vector<ushort> u0, out Vector<ushort> v0, out Vector<ushort> a0);
            ConvertHalf(
                Vector.LoadUnsafe(ref source, (nuint)(x + (2 * quarter))),
                Vector.LoadUnsafe(ref source, (nuint)(x + (3 * quarter))),
                weights, out Vector<ushort> y1, out Vector<ushort> u1, out Vector<ushort> v1, out Vector<ushort> a1);

            Vector.Narrow(y0, y1).StoreUnsafe(ref yRow, (nuint)x);
            Vector.Narrow(u0, u1).StoreUnsafe(ref uRow, (nuint)x);
            Vector.Narrow(v0, v1).StoreUnsafe(ref vRow, (nuint)x);
            (~Vector.Narrow(a0, a1)).StoreUnsafe(ref clearRow, (nuint)x);
        }

        for (; x < count; x++)
        {
            int at = x * BytesPerPixel;
            int r = rgba[at];
            int g = rgba[at + 1];
            int b = rgba[at + 2];
            int a = rgba[at + 3];
            y[x] = DivideBy255(weights.Y(r, g, b) * a);
            u[x] = DivideBy255(weights.U(r, g, b) * a);
            v[x] = DivideBy255(weights.V(r, g, b) * a);
            clear[x] = (byte)(255 - a);
        }
    }

    /// <summary>
    /// Averages two rows down to chroma size: every cell is the mean of two by two samples. When
    /// <paramref name="odd" />, the first cell has only the first column, and what lies outside counts as
    /// <paramref name="outside" />.
    /// </summary>
    /// <param name="upper">The upper row.</param>
    /// <param name="lower">The lower row, as long as the upper one.</param>
    /// <param name="odd">Whether the bitmap starts in the second column of a cell.</param>
    /// <param name="outside">The value of a sample outside the bitmap.</param>
    /// <param name="bias">What is added before dividing by four.</param>
    /// <param name="cells">The result: <c>(length + odd + 1) / 2</c> cells.</param>
    public static void Halve(
        ReadOnlySpan<byte> upper, ReadOnlySpan<byte> lower, bool odd, byte outside, int bias, Span<byte> cells)
    {
        int cell = 0;
        int x = 0;
        if (odd)
        {
            cells[cell++] = (byte)(((2 * outside) + upper[0] + lower[0] + bias) >> 2);
            x = 1;
        }

        ref byte a = ref MemoryMarshal.GetReference(upper);
        ref byte b = ref MemoryMarshal.GetReference(lower);
        ref byte target = ref MemoryMarshal.GetReference(cells);
        int step = Vector<byte>.Count;
        Vector<ushort> biasVector = new Vector<ushort>((ushort)bias);
        for (; x <= upper.Length - (2 * step); x += 2 * step, cell += step)
        {
            Vector<ushort> low = AddPairs(ref a, ref b, x) + biasVector;
            Vector<ushort> high = AddPairs(ref a, ref b, x + step) + biasVector;
            Vector.Narrow(low >>> 2, high >>> 2).StoreUnsafe(ref target, (nuint)cell);
        }

        for (; x + 1 < upper.Length; x += 2) cells[cell++] = (byte)((upper[x] + upper[x + 1] + lower[x] + lower[x + 1] + bias) >> 2);
        if (x < upper.Length) cells[cell] = (byte)(((2 * outside) + upper[x] + lower[x] + bias) >> 2);
    }

    private static Vector<ushort> AddPairs(ref byte upper, ref byte lower, int x)
    {
        Vector<ushort> evenMask = new Vector<ushort>(0x00FF);
        Vector<ushort> a = Vector.AsVectorUInt16(Vector.LoadUnsafe(ref upper, (nuint)x));
        Vector<ushort> b = Vector.AsVectorUInt16(Vector.LoadUnsafe(ref lower, (nuint)x));
        return (a & evenMask) + (a >>> 8) + (b & evenMask) + (b >>> 8);
    }

    private static void ConvertHalf(
        Vector<uint> first, Vector<uint> second, RgbWeights weights,
        out Vector<ushort> y, out Vector<ushort> u, out Vector<ushort> v, out Vector<ushort> a)
    {
        Vector<uint> low = new Vector<uint>(0xFF);
        Vector<ushort> r = Vector.Narrow(first & low, second & low);
        Vector<ushort> g = Vector.Narrow((first >>> 8) & low, (second >>> 8) & low);
        Vector<ushort> b = Vector.Narrow((first >>> 16) & low, (second >>> 16) & low);
        a = Vector.Narrow(first >>> 24, second >>> 24);

        // Luma fits 16 bits without a sign, chroma 16 bits with one.
        Vector<ushort> luma = (r * weights.YRed) + (g * weights.YGreen) + (b * weights.YBlue) + new Vector<ushort>(128);
        y = DivideBy255(((luma >>> 8) + new Vector<ushort>(16)) * a);

        Vector<short> rs = Vector.AsVectorInt16(r);
        Vector<short> gs = Vector.AsVectorInt16(g);
        Vector<short> bs = Vector.AsVectorInt16(b);
        Vector<short> half = new Vector<short>(128);
        Vector<short> cb = (((bs * weights.UBlue) - (rs * weights.URed) - (gs * weights.UGreen) + half) >> 8) + half;
        Vector<short> cr = (((rs * weights.VRed) - (gs * weights.VGreen) - (bs * weights.VBlue) + half) >> 8) + half;
        u = DivideBy255(Vector.AsVectorUInt16(cb) * a);
        v = DivideBy255(Vector.AsVectorUInt16(cr) * a);
    }

    // The exact rounded quotient for every product of two bytes.
    private static Vector<ushort> DivideBy255(Vector<ushort> product)
    {
        Vector<ushort> t = product + new Vector<ushort>(128);
        return (t + (t >>> 8)) >>> 8;
    }

    private static byte DivideBy255(int product)
    {
        int t = product + 128;
        return (byte)((t + (t >> 8)) >> 8);
    }
}
