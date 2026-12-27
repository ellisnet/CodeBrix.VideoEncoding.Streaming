using System;
using System.Buffers.Binary;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core.WebM;

/// <summary>
/// One packet as a WebM SimpleBlock. The bytes are the same for every viewer; only the time of a cluster, which a
/// viewer writes itself, differs.
/// </summary>
internal sealed class WebMBlock : IStreamItem
{
    private readonly byte[] header;

    public WebMBlock(MediaPacket packet, bool startsCluster, long clusterMilliseconds, int relativeMilliseconds)
    {
        Packet = packet;
        StartsCluster = startsCluster;
        ClusterMilliseconds = clusterMilliseconds;

        Span<byte> bytes = stackalloc byte[16];
        int length = EbmlBuffer.WriteId(bytes, WebMIds.SimpleBlock);
        length += EbmlBuffer.WriteSize(bytes.Slice(length), 4 + packet.Data.Length);
        bytes[length++] = (byte)(0x80 | (packet.IsVideo ? WebMHeader.VideoTrack : WebMHeader.AudioTrack));
        BinaryPrimitives.WriteInt16BigEndian(bytes.Slice(length), (short)relativeMilliseconds);
        length += 2;

        // Every sound packet can be decoded by itself, which WebM also expresses with the key frame flag.
        bytes[length++] = !packet.IsVideo || packet.IsVideoKeyFrame ? (byte)0x80 : (byte)0;
        header = bytes.Slice(0, length).ToArray();
    }

    public MediaPacket Packet { get; }

    public ReadOnlyMemory<byte> Header => header;

    public bool StartsCluster { get; }

    /// <summary>The cluster's time on the stream's timeline.</summary>
    public long ClusterMilliseconds { get; }

    public TimeSpan Time => Packet.Time;

    public bool IsVideoKeyFrame => Packet.IsVideoKeyFrame;
}
