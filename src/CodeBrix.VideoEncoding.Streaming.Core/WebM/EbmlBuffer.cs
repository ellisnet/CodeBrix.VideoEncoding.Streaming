using System;
using System.Buffers;
using System.Buffers.Binary;
using System.Text;

namespace CodeBrix.VideoEncoding.Streaming.Core.WebM;

/// <summary>Writes EBML elements (RFC 8794) into memory.</summary>
internal sealed class EbmlBuffer
{
    private readonly ArrayBufferWriter<byte> output = new ArrayBufferWriter<byte>();

    public byte[] ToArray() => output.WrittenSpan.ToArray();

    public void Unsigned(uint id, ulong value)
    {
        int length = 1;
        while (length < 8 && value >> (8 * length) != 0) length++;

        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(bytes, value);
        Binary(id, bytes.Slice(8 - length));
    }

    public void Float(uint id, double value)
    {
        Span<byte> bytes = stackalloc byte[8];
        BinaryPrimitives.WriteDoubleBigEndian(bytes, value);
        Binary(id, bytes);
    }

    public void Text(uint id, string value) => Binary(id, Encoding.UTF8.GetBytes(value));

    public void Binary(uint id, ReadOnlySpan<byte> value)
    {
        Span<byte> start = stackalloc byte[12];
        int length = WriteId(start, id);
        length += WriteSize(start.Slice(length), value.Length);
        output.Write(start.Slice(0, length));
        output.Write(value);
    }

    /// <summary>Writes an element that holds other elements.</summary>
    public void Master(uint id, Action<EbmlBuffer> content)
    {
        EbmlBuffer inner = new EbmlBuffer();
        content(inner);
        Binary(id, inner.output.WrittenSpan);
    }

    /// <summary>Starts an element whose end is not known: it lasts until its parent, or the stream, ends.</summary>
    public void OpenMaster(uint id)
    {
        Span<byte> start = stackalloc byte[12];
        int length = WriteId(start, id);
        length += WriteUnknownSize(start.Slice(length));
        output.Write(start.Slice(0, length));
    }

    /// <summary>Writes an element ID (its length marker is part of the ID) and returns its length.</summary>
    public static int WriteId(Span<byte> target, uint id)
    {
        int length = id > 0xFFFFFF ? 4 : id > 0xFFFF ? 3 : id > 0xFF ? 2 : 1;
        for (int i = 0; i < length; i++) target[i] = (byte)(id >> (8 * (length - 1 - i)));
        return length;
    }

    /// <summary>Writes a data size in as few bytes as it takes and returns that number.</summary>
    public static int WriteSize(Span<byte> target, long size)
    {
        // All ones means "unknown", so each length holds one value less than its bits could.
        int length = 1;
        while (size >= (1L << (7 * length)) - 1) length++;

        for (int i = 0; i < length; i++) target[i] = (byte)(size >> (8 * (length - 1 - i)));
        target[0] |= (byte)(0x80 >> (length - 1));
        return length;
    }

    /// <summary>Writes the eight-byte "unknown size" and returns its length.</summary>
    public static int WriteUnknownSize(Span<byte> target)
    {
        target[0] = 0x01;
        target.Slice(1, 7).Fill(0xFF);
        return 8;
    }
}
