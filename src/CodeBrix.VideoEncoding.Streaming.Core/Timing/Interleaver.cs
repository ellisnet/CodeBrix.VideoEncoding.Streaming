using System;
using System.Collections.Generic;
using CodeBrix.VideoEncoding.Streaming.Core.Packets;

namespace CodeBrix.VideoEncoding.Streaming.Core.Timing;

/// <summary>
/// Puts sound and video into one time order. A packet is held until the other track has reached its time, but never
/// longer than the allowed delay, so a silent track cannot stop the stream. Not thread-safe; the stream's lock
/// protects it.
/// </summary>
internal sealed class Interleaver
{
    // A track that has been quiet for longer than this is not expected to continue where it stopped.
    private static readonly TimeSpan LongestLag = TimeSpan.FromSeconds(4);

    private readonly Track video = new Track();
    private readonly Track audio = new Track();
    public Interleaver(TimeSpan maxDelay)
    {
        MaxDelay = maxDelay;
    }

    /// <summary>The longest time a packet is held.</summary>
    public TimeSpan MaxDelay { get; set; }

    public bool IsEmpty => video.Waiting.Count == 0 && audio.Waiting.Count == 0;

    /// <summary>Adds a packet that arrived at <paramref name="now" /> (time on any steady clock).</summary>
    public void Add(MediaPacket packet, TimeSpan now)
    {
        Track track = packet.IsVideo ? video : audio;
        track.Waiting.Enqueue((packet, now));
        track.HasArrived = true;
        track.LastArrived = packet.Time;
    }

    /// <summary>Takes the next packet that may leave now.</summary>
    /// <param name="now">The time on the clock <see cref="Add" /> was given.</param>
    /// <param name="flush">True to let everything go without waiting.</param>
    /// <param name="packet">The packet.</param>
    /// <param name="floor">The earliest time a packet that comes later can have.</param>
    public bool TryTake(TimeSpan now, bool flush, out MediaPacket packet, out TimeSpan floor)
    {
        packet = null;
        floor = default;
        if (IsEmpty) return false;

        bool takeVideo = audio.Waiting.Count == 0
            || (video.Waiting.Count > 0 && video.Waiting.Peek().Packet.Time <= audio.Waiting.Peek().Packet.Time);
        Track track = takeVideo ? video : audio;
        Track other = takeVideo ? audio : video;

        (MediaPacket first, TimeSpan arrived) = track.Waiting.Peek();
        bool inOrder = other.HasArrived && other.LastArrived >= first.Time;
        if (!inOrder && !flush && now - arrived < MaxDelay) return false;

        track.Waiting.Dequeue();
        packet = first;
        floor = first.Time;
        if (!inOrder && other.HasArrived && first.Time - other.LastArrived <= LongestLag) floor = other.LastArrived;
        return true;
    }

    /// <summary>When the packet that waits longest must leave. Only meaningful when something is waiting.</summary>
    public TimeSpan NextDeadline()
    {
        TimeSpan deadline = TimeSpan.MaxValue;
        if (video.Waiting.Count > 0) deadline = video.Waiting.Peek().Arrived + MaxDelay;
        if (audio.Waiting.Count > 0)
        {
            TimeSpan audioDeadline = audio.Waiting.Peek().Arrived + MaxDelay;
            if (audioDeadline < deadline) deadline = audioDeadline;
        }

        return deadline;
    }

    private sealed class Track
    {
        public Queue<(MediaPacket Packet, TimeSpan Arrived)> Waiting { get; } = new Queue<(MediaPacket Packet, TimeSpan Arrived)>();

        public bool HasArrived { get; set; }

        public TimeSpan LastArrived { get; set; }
    }
}
