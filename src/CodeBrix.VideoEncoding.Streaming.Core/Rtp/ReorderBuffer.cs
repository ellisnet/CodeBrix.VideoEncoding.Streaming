using System;
using System.Collections.Generic;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>
/// Puts packets that overtook each other on the way back into order. A packet that does not come is given up when enough
/// later ones have arrived, or the first of them has waited long enough.
/// </summary>
internal sealed class ReorderBuffer
{
    /// <summary>More than a key frame's worth of packets behind a missing one means that it is lost.</summary>
    public const int MaxWaiting = 64;

    /// <summary>The longest wait for a missing packet, in milliseconds.</summary>
    public const long MaxWait = 100;

    // A sender that starts again may take any number. Further away than this is a new start, not a late packet.
    private const int LargestJump = 3000;

    private readonly SortedList<int, (byte[] Packet, long ArrivedAt)> waiting = new SortedList<int, (byte[] Packet, long ArrivedAt)>();

    private bool started;
    private ushort next;

    /// <summary>Takes a packet in.</summary>
    /// <returns>True when it is the next one and can be used at once; it has not been kept then.</returns>
    public bool Accept(ushort sequence, ReadOnlySpan<byte> packet, long now)
    {
        int distance = started ? (short)(sequence - next) : 0;
        if (Math.Abs(distance) > LargestJump)
        {
            waiting.Clear();
            distance = 0;
            next = sequence;
        }

        if (distance == 0)
        {
            started = true;
            if (waiting.Count == 0 || waiting.GetKeyAtIndex(0) != 0)
            {
                next = unchecked((ushort)(sequence + 1));
                Shift(1);
                return true;
            }
        }

        // Older than what has been used already, or a duplicate: of no use.
        if (distance > 0) waiting.TryAdd(distance, (packet.ToArray(), now));
        return false;
    }

    /// <summary>Gives out the packets that can be used now, one per call.</summary>
    public bool TryTake(long now, out byte[] packet)
    {
        packet = null;
        if (waiting.Count == 0) return false;

        int distance = waiting.GetKeyAtIndex(0);
        (byte[] first, long arrivedAt) = waiting.GetValueAtIndex(0);
        if (distance > 0 && waiting.Count < MaxWaiting && now - arrivedAt < MaxWait) return false;

        packet = first;
        waiting.RemoveAt(0);
        next = unchecked((ushort)(next + distance + 1));
        Shift(distance + 1);
        return true;
    }

    // The keys are distances from the next expected packet, so they never wrap around.
    private void Shift(int by)
    {
        if (waiting.Count == 0) return;
        (int Key, (byte[] Packet, long ArrivedAt) Value)[] all = new (int, (byte[], long))[waiting.Count];
        for (int i = 0; i < all.Length; i++) all[i] = (waiting.GetKeyAtIndex(i) - by, waiting.GetValueAtIndex(i));
        waiting.Clear();
        foreach ((int key, (byte[] Packet, long ArrivedAt) value) in all)
        {
            if (key >= 0) waiting.Add(key, value);
        }
    }
}
