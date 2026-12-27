using System;

namespace CodeBrix.VideoEncoding.Streaming.Overlay;

/// <summary>
/// A bitmap turned into what blending needs: Y, U and V multiplied by the alpha, and 255 minus the alpha, for the
/// rectangle that is not fully transparent. It does not change while anybody uses it; the layer counts the users.
/// </summary>
/// <remarks>
/// Chroma is kept at full size. A chroma sample of the picture covers two by two pixels, and which four pixels of
/// the bitmap those are depends on whether the bitmap lies at an odd or an even position. The four possible chroma
/// planes are made when first needed, so a bitmap can move freely without its colour moving against its shape.
/// </remarks>
internal sealed class PreparedBitmap
{
    private readonly object chromaSync = new object();
    private readonly ChromaPlanes[] chroma = new ChromaPlanes[4];

    private byte[] y = Array.Empty<byte>();
    private byte[] u = Array.Empty<byte>();
    private byte[] v = Array.Empty<byte>();
    private byte[] clear = Array.Empty<byte>();
    private int[] rowStart = Array.Empty<int>();
    private int[] rowEnd = Array.Empty<int>();
    private byte[] outsideRow = Array.Empty<byte>();
    private byte[] outsideClear = Array.Empty<byte>();
    private int fullWidth;
    private int fullHeight;
    private int left;
    private int top;
    private int width;
    private int height;

    /// <summary>How many pictures are being composed with it. Protected by the layer's lock.</summary>
    public int Users { get; set; }

    /// <summary>The width of the bitmap it was made from.</summary>
    public int BitmapWidth => fullWidth;

    /// <summary>The height of the bitmap it was made from.</summary>
    public int BitmapHeight => fullHeight;

    /// <summary>True when every pixel is fully transparent.</summary>
    public bool IsEmpty => height == 0;

    /// <summary>Takes a new bitmap. Only for one that nobody uses.</summary>
    public void Prepare(ReadOnlySpan<byte> rgba, int bitmapWidth, int bitmapHeight, RgbWeights weights)
    {
        fullWidth = bitmapWidth;
        fullHeight = bitmapHeight;
        foreach (ChromaPlanes planes in chroma)
        {
            if (planes != null) planes.IsReady = false;
        }

        FindBox(rgba);
        if (IsEmpty) return;

        // As large as the whole bitmap, so that an animation whose covered part grows does not allocate again.
        Grow(ref y, fullWidth * fullHeight);
        Grow(ref u, fullWidth * fullHeight);
        Grow(ref v, fullWidth * fullHeight);
        Grow(ref clear, fullWidth * fullHeight);

        for (int row = 0; row < height; row++)
        {
            int offset = row * width;
            Span<byte> yRow = y.AsSpan(offset, width);
            Span<byte> uRow = u.AsSpan(offset, width);
            Span<byte> vRow = v.AsSpan(offset, width);
            Span<byte> clearRow = clear.AsSpan(offset, width);

            // The arrays hold an older bitmap, so what this row does not cover must be cleared.
            int start = rowStart[row];
            int end = rowEnd[row];
            Outside(yRow, uRow, vRow, clearRow, 0, start);
            Outside(yRow, uRow, vRow, clearRow, end, width);
            if (start == end) continue;

            int first = ((((top + row) * fullWidth) + left + start) * 4);
            BitmapRows.Convert(rgba.Slice(first, (end - start) * 4), weights, yRow[start..end], uRow[start..end], vRow[start..end], clearRow[start..end]);
        }
    }

    /// <summary>Blends the part that lies inside the picture.</summary>
    /// <param name="picture">The picture to change.</param>
    /// <param name="x">Where the bitmap's left edge lies in the picture.</param>
    /// <param name="y0">Where its top edge lies.</param>
    /// <param name="opacity">1 to <see cref="BlendRows.FullOpacity" />.</param>
    public void Blend(in WritablePicture picture, int x, int y0, int opacity)
    {
        if (IsEmpty) return;

        // Any whole number is a valid position, so the sums need more than 32 bits.
        long boxLeft = (long)x + left;
        long boxTop = (long)y0 + top;
        if (boxLeft >= picture.Width || boxTop >= picture.Height || boxLeft + width <= 0 || boxTop + height <= 0) return;

        BlendLuma(picture, (int)boxLeft, (int)boxTop, opacity);
        BlendChroma(picture, (int)boxLeft, (int)boxTop, opacity);
    }

    private void BlendLuma(in WritablePicture picture, int boxLeft, int boxTop, int opacity)
    {
        int firstRow = Math.Max(0, -boxTop);
        int lastRow = Math.Min(height, picture.Height - boxTop);
        int firstColumn = Math.Max(0, -boxLeft);
        int lastColumn = Math.Min(width, picture.Width - boxLeft);

        for (int row = firstRow; row < lastRow; row++)
        {
            int start = Math.Max(firstColumn, rowStart[row]);
            int end = Math.Min(lastColumn, rowEnd[row]);
            if (start >= end) continue;

            int offset = (row * width) + start;
            BlendRows.Blend(
                picture.Y.Slice(((boxTop + row) * picture.YStride) + boxLeft + start, end - start),
                y.AsSpan(offset), clear.AsSpan(offset), opacity);
        }
    }

    private void BlendChroma(in WritablePicture picture, int boxLeft, int boxTop, int opacity)
    {
        int oddX = boxLeft & 1;
        int oddY = boxTop & 1;
        ChromaPlanes planes = ChromaFor(oddX, oddY);

        // Shifting right rounds down for negative numbers too, which is what a cell needs.
        int cellLeft = boxLeft >> 1;
        int cellTop = boxTop >> 1;
        int firstRow = Math.Max(0, -cellTop);
        int lastRow = Math.Min(planes.Height, ((picture.Height + 1) / 2) - cellTop);
        int firstColumn = Math.Max(0, -cellLeft);
        int lastColumn = Math.Min(planes.Width, ((picture.Width + 1) / 2) - cellLeft);

        for (int row = firstRow; row < lastRow; row++)
        {
            CoveredCells(row, oddX, oddY, out int start, out int end);
            start = Math.Max(start, firstColumn);
            end = Math.Min(end, lastColumn);
            if (start >= end) continue;

            int offset = (row * planes.Width) + start;
            int at = cellLeft + start;
            BlendRows.Blend(picture.U.Slice(((cellTop + row) * picture.UStride) + at, end - start), planes.U.AsSpan(offset), planes.Clear.AsSpan(offset), opacity);
            BlendRows.Blend(picture.V.Slice(((cellTop + row) * picture.VStride) + at, end - start), planes.V.AsSpan(offset), planes.Clear.AsSpan(offset), opacity);
        }
    }

    private void CoveredCells(int cellRow, int oddX, int oddY, out int start, out int end)
    {
        int upper = (2 * cellRow) - oddY;
        int lower = upper + 1;
        start = int.MaxValue;
        end = 0;
        if (upper >= 0 && rowEnd[upper] > 0)
        {
            start = rowStart[upper];
            end = rowEnd[upper];
        }

        if (lower < height && rowEnd[lower] > 0)
        {
            start = Math.Min(start, rowStart[lower]);
            end = Math.Max(end, rowEnd[lower]);
        }

        if (end == 0) return;
        start = (start + oddX) >> 1;
        end = ((end - 1 + oddX) >> 1) + 1;
    }

    private ChromaPlanes ChromaFor(int oddX, int oddY)
    {
        lock (chromaSync)
        {
            ref ChromaPlanes planes = ref chroma[(oddY * 2) + oddX];
            planes ??= new ChromaPlanes();
            if (!planes.IsReady) BuildChroma(planes, oddX, oddY);
            return planes;
        }
    }

    private void BuildChroma(ChromaPlanes planes, int oddX, int oddY)
    {
        planes.Width = (width + oddX + 1) / 2;
        planes.Height = (height + oddY + 1) / 2;
        int capacity = ((fullWidth + 2) / 2) * ((fullHeight + 2) / 2);
        Grow(ref planes.U, capacity);
        Grow(ref planes.V, capacity);
        Grow(ref planes.Clear, capacity);
        if (outsideRow.Length < width)
        {
            outsideRow = new byte[fullWidth];
            outsideClear = new byte[fullWidth];
            outsideClear.AsSpan().Fill(255);
        }

        for (int row = 0; row < planes.Height; row++)
        {
            int upper = (2 * row) - oddY;
            int lower = upper + 1;
            int offset = row * planes.Width;

            // Rounded so that no colour sample can end up larger than its alpha: see BlendRows.
            BitmapRows.Halve(Row(u, upper, outsideRow), Row(u, lower, outsideRow), oddX != 0, 0, 2, planes.U.AsSpan(offset, planes.Width));
            BitmapRows.Halve(Row(v, upper, outsideRow), Row(v, lower, outsideRow), oddX != 0, 0, 2, planes.V.AsSpan(offset, planes.Width));
            BitmapRows.Halve(Row(clear, upper, outsideClear), Row(clear, lower, outsideClear), oddX != 0, 255, 1, planes.Clear.AsSpan(offset, planes.Width));
        }

        planes.IsReady = true;
    }

    private ReadOnlySpan<byte> Row(byte[] plane, int row, byte[] outside) =>
        row >= 0 && row < height ? plane.AsSpan(row * width, width) : outside.AsSpan(0, width);

    private void FindBox(ReadOnlySpan<byte> rgba)
    {
        if (rowStart.Length < fullHeight)
        {
            rowStart = new int[fullHeight];
            rowEnd = new int[fullHeight];
        }

        int firstRow = -1;
        int lastRow = -1;
        int minimum = fullWidth;
        int maximum = 0;
        for (int row = 0; row < fullHeight; row++)
        {
            BitmapRows.FindCovered(rgba.Slice(row * fullWidth * 4, fullWidth * 4), out int start, out int end);
            rowStart[row] = start;
            rowEnd[row] = end;
            if (end == 0) continue;

            if (firstRow < 0) firstRow = row;
            lastRow = row;
            minimum = Math.Min(minimum, start);
            maximum = Math.Max(maximum, end);
        }

        if (firstRow < 0)
        {
            width = 0;
            height = 0;
            return;
        }

        left = minimum;
        top = firstRow;
        width = maximum - minimum;
        height = lastRow - firstRow + 1;

        // From here on the rows count from the box.
        for (int row = 0; row < height; row++)
        {
            int end = rowEnd[firstRow + row];
            rowStart[row] = end == 0 ? 0 : rowStart[firstRow + row] - left;
            rowEnd[row] = end == 0 ? 0 : end - left;
        }
    }

    private static void Outside(Span<byte> yRow, Span<byte> uRow, Span<byte> vRow, Span<byte> clearRow, int start, int end)
    {
        if (start >= end) return;
        yRow[start..end].Clear();
        uRow[start..end].Clear();
        vRow[start..end].Clear();
        clearRow[start..end].Fill(255);
    }

    private static void Grow(ref byte[] array, int length)
    {
        if (array.Length < length) array = GC.AllocateUninitializedArray<byte>(length);
    }

    private sealed class ChromaPlanes
    {
        public byte[] U = Array.Empty<byte>();
        public byte[] V = Array.Empty<byte>();
        public byte[] Clear = Array.Empty<byte>();

        public bool IsReady { get; set; }

        public int Width { get; set; }

        public int Height { get; set; }
    }
}
