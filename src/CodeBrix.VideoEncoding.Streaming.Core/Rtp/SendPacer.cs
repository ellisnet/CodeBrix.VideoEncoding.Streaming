using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>
/// Spreads a large picture over a few milliseconds. A key frame sent in one burst would overrun the small buffers of
/// receivers and network devices, and losing any part of it loses all of it.
/// </summary>
internal sealed class SendPacer
{
    /// <summary>What may go out at once: an ordinary picture passes without any delay.</summary>
    public const int Burst = 48 * 1024;

    /// <summary>After that, 40 Mbit/s: far more than a stream needs, slow enough for a receiver to keep up.</summary>
    public const int BytesPerMillisecond = 5000;

    private double available = Burst;
    private TimeSpan last;

    /// <summary>Counts a packet and tells how long to wait before it is sent.</summary>
    /// <param name="length">Its bytes.</param>
    /// <param name="now">The time on any steady clock.</param>
    /// <returns>The time to wait, or zero.</returns>
    public TimeSpan Take(int length, TimeSpan now)
    {
        available = Math.Min(Burst, available + ((now - last).TotalMilliseconds * BytesPerMillisecond));
        last = now;
        available -= length;
        return available >= 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(-available / BytesPerMillisecond);
    }
}
