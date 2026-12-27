using System;
using System.Buffers.Binary;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>
/// Puts VP8 pictures together from the payloads of RTP packets (RFC 7741). A picture of which any part is missing is
/// thrown away.
/// </summary>
internal sealed class Vp8Assembler
{
    // Even a key frame of a 16 megapixel picture is smaller. The limit keeps nonsense from filling the memory.
    private const int LargestPicture = 16 * 1024 * 1024;

    private byte[] buffer = new byte[64 * 1024];
    private int length;
    private uint timestamp;
    private bool isCollecting;
    private bool isDamaged;

    /// <summary>True when a picture, or part of one, has been lost since the last complete one.</summary>
    public bool HasLoss { get; private set; }

    /// <summary>Notes that packets are missing before the next one.</summary>
    public void NoteLoss()
    {
        HasLoss = true;
        isDamaged = isCollecting;
    }

    /// <summary>Adds a packet's payload.</summary>
    /// <param name="payload">The payload, with the VP8 descriptor in front.</param>
    /// <param name="time">The RTP time of the packet.</param>
    /// <param name="marker">Whether the packet is marked as the last one of a picture.</param>
    /// <param name="picture">The complete picture. Valid until the next call.</param>
    /// <returns>True when the packet completed a picture.</returns>
    public bool TryAdd(ReadOnlySpan<byte> payload, uint time, bool marker, out ReadOnlySpan<byte> picture)
    {
        picture = default;
        int start = DescriptorLength(payload);
        if (start < 0) return false;

        // The first partition starts a picture; the others may be marked as starts too.
        bool startsPicture = (payload[0] & 0x10) != 0 && (payload[0] & 0x07) == 0;
        if (isCollecting && time != timestamp)
        {
            // The end of the picture before never came.
            HasLoss = true;
            isCollecting = false;
        }

        if (!isCollecting)
        {
            if (!startsPicture)
            {
                HasLoss = true;
                return false;
            }

            isCollecting = true;
            isDamaged = false;
            timestamp = time;
            length = 0;
        }

        ReadOnlySpan<byte> part = payload.Slice(start);
        if (length + part.Length > LargestPicture) isDamaged = true;
        if (!isDamaged)
        {
            if (length + part.Length > buffer.Length) Array.Resize(ref buffer, Math.Max(buffer.Length * 2, length + part.Length));
            part.CopyTo(buffer.AsSpan(length));
            length += part.Length;
        }

        if (!marker) return false;

        isCollecting = false;
        if (isDamaged || length == 0)
        {
            HasLoss = true;
            return false;
        }

        picture = buffer.AsSpan(0, length);
        return true;
    }

    /// <summary>Forgets the loss, once it has been passed on with a picture.</summary>
    public void ClearLoss() => HasLoss = false;

    /// <summary>
    /// Reads from the picture itself (RFC 6386 section 9.1) whether it is a key frame, and if so its size.
    /// </summary>
    public static bool TryReadKeyFrame(ReadOnlySpan<byte> picture, out int width, out int height)
    {
        width = 0;
        height = 0;
        if (picture.Length < 10 || (picture[0] & 1) != 0) return false;
        if (picture[3] != 0x9D || picture[4] != 0x01 || picture[5] != 0x2A) return false;
        width = BinaryPrimitives.ReadUInt16LittleEndian(picture.Slice(6)) & 0x3FFF;
        height = BinaryPrimitives.ReadUInt16LittleEndian(picture.Slice(8)) & 0x3FFF;
        return width > 0 && height > 0;
    }

    private static int DescriptorLength(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty) return -1;
        int position = 1;
        if ((payload[0] & 0x80) != 0)
        {
            if (payload.Length < 2) return -1;
            byte extensions = payload[1];
            position = 2;
            if ((extensions & 0x80) != 0)
            {
                if (payload.Length <= position) return -1;
                position += (payload[position] & 0x80) != 0 ? 2 : 1;
            }

            if ((extensions & 0x40) != 0) position++;
            if ((extensions & 0x30) != 0) position++;
        }

        return position < payload.Length ? position : -1;
    }
}
