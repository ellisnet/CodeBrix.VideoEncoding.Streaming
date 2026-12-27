using System;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core.WebM;

/// <summary>
/// Divides the interleaved packets into clusters, the same ones for every viewer: a new one at each video key frame,
/// where viewers can join, and at least every five seconds. Not thread-safe; the stream's lock protects it.
/// </summary>
internal sealed class WebMBlockMaker
{
    private const long MaxClusterMilliseconds = 5000;

    private bool hasCluster;
    private long clusterStart;
    private long clusterBase;

    /// <summary>Makes the block for a packet.</summary>
    /// <param name="packet">The next packet.</param>
    /// <param name="floor">The earliest time a later packet can have.</param>
    /// <returns>The block, or null when nobody could use it: before the first key frame, or sound that is too late.</returns>
    public WebMBlock Make(MediaPacket packet, TimeSpan floor)
    {
        long time = ToMilliseconds(packet.Time);
        bool starts = packet.IsVideoKeyFrame || (hasCluster && time - clusterStart >= MaxClusterMilliseconds);
        if (!hasCluster && !starts) return null;

        if (starts)
        {
            // Block times are written relative to their cluster and must not be negative, so when the other track
            // is behind, the cluster's time is set back far enough for what is still to come.
            long earliest = Math.Min(time, ToMilliseconds(floor));
            clusterBase = hasCluster ? Math.Max(clusterBase, earliest) : earliest;
            clusterStart = time;
            hasCluster = true;
        }

        long relative = time - clusterBase;
        if (relative < 0)
        {
            if (!packet.IsVideo) return null;
            relative = 0;
        }

        return new WebMBlock(packet, starts, clusterBase, (int)Math.Min(relative, short.MaxValue));
    }

    private static long ToMilliseconds(TimeSpan time) => time.Ticks / TimeSpan.TicksPerMillisecond;
}
