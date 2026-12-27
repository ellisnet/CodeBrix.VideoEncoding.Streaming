using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Rtp;

/// <summary>
/// Places the packets of a received stream on one timeline. Each track counts time in its own way, from a random number;
/// the sender's reports tell how the counts relate to the sender's clock, and so to each other. Until a report comes, a
/// track is placed by the time its first packet arrived.
/// </summary>
internal sealed class ReceiveClock
{
    // Reports do not differ this much from each other unless the sender's clock has been set.
    private const long ClockStep = TimeSpan.TicksPerSecond;

    // A first report that puts a track this far from where it arrives is nonsense, for example a clock that was never set.
    private const long LargestCorrection = 30 * TimeSpan.TicksPerSecond;

    private readonly Track video;
    private readonly Track audio;

    private bool hasOffset;
    private long offset;

    public ReceiveClock(int videoRate, int audioRate)
    {
        video = new Track(videoRate);
        audio = new Track(audioRate);
    }

    /// <summary>The time of a packet.</summary>
    /// <param name="isVideo">Its track.</param>
    /// <param name="timestamp">Its RTP time.</param>
    /// <param name="now">The time on any steady clock.</param>
    public TimeSpan TimeOf(bool isVideo, uint timestamp, TimeSpan now)
    {
        Track track = isVideo ? video : audio;
        if (!track.IsPlaced) track.Place(timestamp, now.Ticks, byReport: false);
        return TimeSpan.FromTicks(track.TimeOf(timestamp));
    }

    /// <summary>Takes a sender report: its clock showed <paramref name="ntp" /> at the RTP time given.</summary>
    public void OnReport(bool isVideo, ulong ntp, uint timestamp, TimeSpan now)
    {
        if (ntp == 0) return;

        Track track = isVideo ? video : audio;
        long clock = ToTicks(ntp);
        long expected = track.IsPlaced ? track.TimeOf(timestamp) : now.Ticks;
        if (!hasOffset)
        {
            offset = expected - clock;
            hasOffset = true;
        }

        long difference = Math.Abs(clock + offset - expected);
        if (track.IsPlaced && track.IsPlacedByReport && difference > ClockStep) offset = expected - clock;
        else if (difference > LargestCorrection) return;
        track.Place(timestamp, clock + offset, byReport: true);
    }

    /// <summary>Forgets a track, because its sender has started a new count.</summary>
    public void Reset(bool isVideo) => (isVideo ? video : audio).IsPlaced = false;

    private static long ToTicks(ulong ntp) =>
        ((long)(ntp >> 32) * TimeSpan.TicksPerSecond) + (long)(((ntp & 0xFFFFFFFF) * TimeSpan.TicksPerSecond) >> 32);

    private sealed class Track
    {
        private readonly int rate;

        private uint anchorTimestamp;
        private long anchorTime;

        public Track(int rate)
        {
            this.rate = rate;
        }

        public bool IsPlaced { get; set; }

        public bool IsPlacedByReport { get; private set; }

        public void Place(uint timestamp, long time, bool byReport)
        {
            anchorTimestamp = timestamp;
            anchorTime = time;
            IsPlaced = true;
            IsPlacedByReport = byReport;
        }

        public long TimeOf(uint timestamp)
        {
            // The count wraps around after hours. Moving the anchor along keeps the distance to it short.
            int distance = unchecked((int)(timestamp - anchorTimestamp));
            long time = anchorTime + (long)Math.Round((decimal)distance * TimeSpan.TicksPerSecond / rate);
            if (Math.Abs((long)distance) > int.MaxValue / 4)
            {
                anchorTimestamp = timestamp;
                anchorTime = time;
            }

            return time;
        }
    }
}
