using System;
using System.Buffers.Binary;
using System.Threading.Tasks;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;
using CodeBrix.VideoEncoding.Streaming.Core.Servers;

namespace CodeBrix.VideoEncoding.Streaming.Core.WebM;

/// <summary>Sends one viewer its WebM stream, on a timeline of its own that starts at zero.</summary>
internal static class WebMViewerWriter
{
    /// <summary>Runs until the queue ends or the connection fails.</summary>
    public static async Task RunAsync(ReadOnlyMemory<byte> streamHeader, ViewerQueue<WebMBlock> queue, ViewerOutput output)
    {
        byte[] clusterHeader = new byte[24];
        long zero = -1;

        await output.WriteAsync(streamHeader).ConfigureAwait(false);
        await output.FlushAsync().ConfigureAwait(false);

        while (await queue.WaitAsync(output.Token).ConfigureAwait(false))
        {
            while (queue.TryDequeue(out WebMBlock block))
            {
                if (block.StartsCluster)
                {
                    if (zero < 0) zero = block.ClusterMilliseconds;
                    int length = WriteClusterHeader(clusterHeader, block.ClusterMilliseconds - zero);
                    await output.WriteAsync(clusterHeader.AsMemory(0, length)).ConfigureAwait(false);
                }

                await output.WriteAsync(block.Header).ConfigureAwait(false);
                await output.WriteAsync(block.Packet.Data).ConfigureAwait(false);
            }

            await output.FlushAsync().ConfigureAwait(false);
        }
    }

    private static int WriteClusterHeader(Span<byte> target, long milliseconds)
    {
        int length = EbmlBuffer.WriteId(target, WebMIds.Cluster);
        length += EbmlBuffer.WriteUnknownSize(target.Slice(length));
        length += EbmlBuffer.WriteId(target.Slice(length), WebMIds.Timestamp);
        length += EbmlBuffer.WriteSize(target.Slice(length), 8);
        BinaryPrimitives.WriteInt64BigEndian(target.Slice(length), milliseconds);
        return length + 8;
    }
}
