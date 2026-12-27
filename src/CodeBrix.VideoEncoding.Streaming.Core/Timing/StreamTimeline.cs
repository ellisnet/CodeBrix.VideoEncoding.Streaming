using System;

namespace CodeBrix.VideoEncoding.Streaming.Core.Timing;

/// <summary>
/// Turns capture times into the stream's own timeline, which starts at zero with the first packet. Not thread-safe;
/// the stream's lock protects it.
/// </summary>
internal sealed class StreamTimeline
{
    // WebM counts milliseconds, so a smaller step could give two pictures the same time there.
    private static readonly TimeSpan SmallestVideoStep = TimeSpan.FromMilliseconds(1);

    private readonly AudioTimeline audio = new AudioTimeline();

    private bool started;
    private bool hasVideo;
    private TimeSpan zero;
    private TimeSpan lastVideo;

    /// <summary>The wall-clock time of the stream's zero.</summary>
    public DateTime StartedAtUtc { get; private set; }

    /// <summary>The sound has been moved on purpose; the next packet follows at once.</summary>
    public void MoveAudio() => audio.Move();

    /// <summary>Places a video packet. False: it was captured before the stream began.</summary>
    public bool TryPlaceVideo(TimeSpan captureTime, DateTime utcNow, out TimeSpan time)
    {
        time = FromZero(captureTime, utcNow);
        if (time < TimeSpan.Zero) return false;

        if (hasVideo && time < lastVideo + SmallestVideoStep) time = lastVideo + SmallestVideoStep;
        hasVideo = true;
        lastVideo = time;
        return true;
    }

    /// <summary>Places a sound packet. False: it was captured before the stream began, or its time is taken.</summary>
    public bool TryPlaceAudio(
        TimeSpan captureTime, int samples, DateTime utcNow, out TimeSpan time, out long position, out bool followsGap)
    {
        time = FromZero(captureTime, utcNow);
        position = 0;
        followsGap = false;
        return time >= TimeSpan.Zero && audio.TryPlace(time, samples, out time, out position, out followsGap);
    }

    private TimeSpan FromZero(TimeSpan captureTime, DateTime utcNow)
    {
        if (!started)
        {
            started = true;
            zero = captureTime;
            StartedAtUtc = utcNow;
        }

        return captureTime - zero;
    }
}
