using System;
using System.Collections.Generic;
using System.IO;
using CodeBrix.VideoPlayback.Containers;

namespace CodeBrix.VideoEncoding.Streaming.Files;

/// <summary>
/// Reads one file and hands out the packets of each wanted track separately. Packets of other tracks that come up on
/// the way are kept until they are asked for.
/// </summary>
internal sealed class PacketSource : IDisposable
{
    // Files are interleaved, so only a moment of the other tracks is ever kept. This is for one that is not.
    private const long MostKeptBytes = 256L * 1024 * 1024;

    private readonly IMediaContainerReader reader;
    private readonly Dictionary<int, Queue<MediaPacket>> kept = new Dictionary<int, Queue<MediaPacket>>();
    private long keptBytes;

    public PacketSource(string path)
    {
        reader = MediaContainers.Open(path);
    }

    public IReadOnlyList<MediaTrackInfo> Tracks => reader.Tracks;

    /// <summary>Starts keeping the packets of a track. To be called before the first read.</summary>
    public void Select(MediaTrackInfo track) => kept[track.Id] = new Queue<MediaPacket>();

    /// <summary>Takes the next packet of a selected track; its data belongs to the caller. False at the end.</summary>
    public bool TryRead(MediaTrackInfo track, out MediaPacket packet)
    {
        Queue<MediaPacket> own = kept[track.Id];
        if (own.TryDequeue(out packet))
        {
            keptBytes -= packet.Data.Length;
            return true;
        }

        while (reader.TryReadPacket(out MediaPacket read))
        {
            if (!kept.TryGetValue(read.TrackId, out Queue<MediaPacket> queue)) continue;

            // The reader uses its memory again for the next packet.
            packet = new MediaPacket(read.TrackId, read.Data.ToArray(), read.Timestamp, read.Duration, read.IsKeyFrame, read.DiscardPadding);
            if (queue == own) return true;

            queue.Enqueue(packet);
            keptBytes += packet.Data.Length;
            if (keptBytes > MostKeptBytes) throw new InvalidDataException("The tracks of the file are not interleaved, so it cannot be streamed.");
        }

        packet = default;
        return false;
    }

    public void Dispose() => reader.Dispose();
}
