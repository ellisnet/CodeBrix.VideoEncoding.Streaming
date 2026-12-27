using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Rtp;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtsp;

/// <summary>
/// Sends RTP and RTCP inside an RTSP connection, each packet behind "$", a channel number and its length. Packets are
/// collected, so that they leave in few network writes.
/// </summary>
internal sealed class InterleavedTransport : IRtpTransport
{
    private const int FrameLength = 4;

    private readonly byte[] buffer = new byte[16 * 1024];
    private readonly Func<ReadOnlyMemory<byte>, ValueTask> send;

    private int buffered;

    /// <param name="send">Writes to the connection. Finished with the memory when its task ends.</param>
    public InterleavedTransport(Func<ReadOnlyMemory<byte>, ValueTask> send)
    {
        this.send = send;
    }

    /// <inheritdoc />
    public async ValueTask SendAsync(RtpTrack track, bool isControl, ReadOnlyMemory<byte> packet)
    {
        int length = FrameLength + packet.Length;
        if (length > buffer.Length - buffered) await FlushAsync().ConfigureAwait(false);

        bool isLarge = length > buffer.Length;
        Memory<byte> target = isLarge ? new byte[length] : buffer.AsMemory(buffered, length);
        target.Span[0] = (byte)'$';
        target.Span[1] = isControl ? track.ControlChannel : track.MediaChannel;
        BinaryPrimitives.WriteUInt16BigEndian(target.Span.Slice(2), (ushort)packet.Length);
        packet.CopyTo(target.Slice(FrameLength));
        if (isLarge) await send(target).ConfigureAwait(false);
        else buffered += length;
    }

    /// <inheritdoc />
    public async ValueTask FlushAsync()
    {
        if (buffered == 0) return;
        await send(buffer.AsMemory(0, buffered)).ConfigureAwait(false);
        buffered = 0;
    }
}
